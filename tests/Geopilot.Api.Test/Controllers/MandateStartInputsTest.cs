using Geopilot.Api.Contracts;
using Geopilot.Api.Models;
using Geopilot.Api.Processing;
using Geopilot.Api.Services;
using Geopilot.Pipeline;
using Geopilot.Pipeline.Config;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Mvc;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Options;
using Moq;
using System.Security.Claims;

namespace Geopilot.Api.Controllers;

/// <summary>
/// What <c>GET api/v1/mandate/{id}/startinputs</c> offers a caller to choose, with the real rules for mandates and
/// deliveries against the database.
/// </summary>
[TestClass]
public class MandateStartInputsTest
{
    private const string PipelineId = "diff_pipeline";
    private const string StartInputId = "previous_state";

    private Context context;
    private List<StartInputConfig> startInputs;
    private MandateController controller;
    private Mandate mandate;
    private Organisation own;
    private Organisation other;
    private User caller;
    private User colleague;

    public enum Caller
    {
        Anonymous,
        MachineClient,
        PersonOutsideTheOrganisations,
    }

    [TestInitialize]
    public void Initialize()
    {
        context = AssemblyInitialize.DbFixture.GetTestContext();

        startInputs =
        [
            new StartInputConfig
            {
                Id = StartInputId,
                Type = StartInputType.PreviousDeliveryAssetSelect,
                DisplayName = Localized("Früherer Stand"),
                Config = new PreviousDeliveryAssetSelectConfig { FileExtensions = ["xtf"], DeliveringStep = "matching" },
            },
        ];
        var pipelineService = new Mock<IPipelineService>();
        pipelineService.Setup(s => s.GetById(PipelineId)).Returns(new PipelineConfig
        {
            Id = PipelineId,
            DisplayName = Localized(PipelineId),
            Steps = [],
            StartInputs = startInputs,
        });

        var mandateService = new MandateService(context, Mock.Of<IUploadStore>(), pipelineService.Object);
        controller = new MandateController(Mock.Of<ILogger<MandateController>>(), context, mandateService, pipelineService.Object, Mock.Of<IReactionSetValidator>(), Options.Create(new MachineDeliveryOptions()));

        (mandate, own, other) = context.AddMandateOfTwoOrganisations(new Mandate { Name = Localized(nameof(MandateStartInputsTest)), PipelineId = PipelineId, FileTypes = [".xtf"] });
        caller = context.AddUserIn(own);
        colleague = context.AddUserIn(own);
    }

    [TestCleanup]
    public void Cleanup() => context.Dispose();

    [TestMethod]
    public async Task ACallerMayChooseTheDeliveriesOfTheirOrganisationNewestFirst()
    {
        var older = AddDelivery(colleague, mandate, DateTime.UtcNow.AddDays(-2), ("older.xtf", "matching"));
        var newer = AddDelivery(colleague, mandate, DateTime.UtcNow.AddDays(-1), ("newer.xtf", "matching"));
        var ownDelivery = AddDelivery(caller, mandate, DateTime.UtcNow.AddDays(-3), ("own.xtf", "matching"));
        AddDelivery(context.AddUserIn(other), mandate, DateTime.UtcNow, ("foreign.xtf", "matching"));
        AddDelivery(colleague, AddMandateOf(own), DateTime.UtcNow, ("other_mandate.xtf", "matching"));
        AddDelivery(colleague, mandate, DateTime.UtcNow, ("deleted.xtf", "matching")).Deleted = true;
        context.SaveChanges();
        SignInAs(CreateClaimsPrincipal(caller));

        var startInput = (await GetStartInputsAsync(mandate.Id)).Single();

        Assert.AreEqual(StartInputId, startInput.Id);
        Assert.AreEqual(StartInputType.PreviousDeliveryAssetSelect, startInput.Type);
        Assert.AreEqual("Früherer Stand", startInput.DisplayName["de"]);
        CollectionAssert.AreEqual(new[] { newer.Id, older.Id, ownDelivery.Id }, startInput.Deliveries.Select(d => d.Id).ToList(), "Nothing of another organisation, another mandate or a deleted delivery.");
        var file = startInput.Deliveries[0].Files.Single();
        Assert.AreEqual((newer.Assets[0].Id, "newer.xtf"), (file.AssetId, file.FileName));
    }

    [TestMethod]
    public async Task AStartInputOfATypeTheStartTakesNoAnswerForIsLeftOut()
    {
        // Stands in for a type that geopilot adds later and the start has no rule for yet.
        startInputs.Add(new StartInputConfig { Id = "other_type", Type = (StartInputType)int.MaxValue, DisplayName = Localized("Anderer Typ") });
        SignInAs(CreateClaimsPrincipal(caller));

        var listed = await GetStartInputsAsync(mandate.Id);

        CollectionAssert.AreEqual(new[] { StartInputId }, listed.Select(startInput => startInput.Id).ToList());
    }

    [TestMethod]
    public async Task OnlyFilesTheDeliveringStepDeliveredWithAnAllowedExtensionCanBeChosen()
    {
        // The protocol names the step by its id, so a delivery made with another pipeline counts as well.
        var delivery = AddDelivery(colleague, mandate, DateTime.UtcNow, ("data.xtf", "matching"), ("data_log.xtf", "validation"), ("report.pdf", "matching"));
        AddDelivery(colleague, mandate, DateTime.UtcNow, ("report.pdf", "matching"));
        AddDeliveryWithoutProtocol(colleague, "legacy.xtf");
        SignInAs(CreateClaimsPrincipal(caller));

        var startInput = (await GetStartInputsAsync(mandate.Id)).Single();

        var offered = startInput.Deliveries.Single();
        Assert.AreEqual(delivery.Id, offered.Id, "A delivery without a matching file, and one without protocol, offers nothing.");
        Assert.AreEqual("data.xtf", offered.Files.Single().FileName, "The error log of a validation step and a file of another extension are no choice.");
    }

    [TestMethod]
    public async Task EveryMatchingFileOfADeliveryIsOfferedUnderIt()
    {
        var delivery = AddDelivery(colleague, mandate, DateTime.UtcNow, ("north.xtf", "matching"), ("south.xtf", "matching"));
        SignInAs(CreateClaimsPrincipal(caller));

        var offered = (await GetStartInputsAsync(mandate.Id)).Single().Deliveries.Single();

        Assert.AreEqual(delivery.Id, offered.Id);
        CollectionAssert.AreEqual(
            delivery.Assets.Select(asset => asset.Id).Order().ToList(),
            offered.Files.Select(file => file.AssetId).ToList(),
            "One entry per delivery, with its files in the order of their assets.");
    }

    [TestMethod]
    [DataRow(Caller.Anonymous)]
    [DataRow(Caller.MachineClient)]
    public async Task WithoutSigningInAndForAMachineClientThereIsNothingToChoose(Caller who)
    {
        mandate.IsPublic = true;
        AddDelivery(colleague, mandate, DateTime.UtcNow, ("data.xtf", "matching"));
        SignInAs(PrincipalOf(who));

        var startInput = (await GetStartInputsAsync(mandate.Id)).Single();

        Assert.AreEqual(StartInputId, startInput.Id, "The start inputs are listed, so the wizard can say there is nothing to choose.");
        Assert.IsEmpty(startInput.Deliveries);
    }

    [TestMethod]
    [DataRow(Caller.Anonymous)]
    [DataRow(Caller.MachineClient)]
    [DataRow(Caller.PersonOutsideTheOrganisations)]
    public async Task AMandateTheCallerMayNotStartIsNotFound(Caller who)
    {
        AddDelivery(colleague, mandate, DateTime.UtcNow, ("data.xtf", "matching"));
        SignInAs(PrincipalOf(who));

        var result = await controller.GetStartInputs(mandate.Id, CancellationToken.None) as ObjectResult;

        Assert.AreEqual(StatusCodes.Status404NotFound, result?.StatusCode, "The answer of a mandate that does not exist.");
    }

    private ClaimsPrincipal? PrincipalOf(Caller who) => who switch
    {
        Caller.Anonymous => null,
        Caller.MachineClient => CreateClaimsPrincipal(context.AddClientIn(own)),
        Caller.PersonOutsideTheOrganisations => CreateClaimsPrincipal(context.AddUserIn()),
        _ => throw new ArgumentOutOfRangeException(nameof(who), who, null),
    };

    private void SignInAs(ClaimsPrincipal? principal)
    {
        var httpContext = new Mock<HttpContext>();
        httpContext.SetupGet(c => c.User).Returns(principal ?? new ClaimsPrincipal(new ClaimsIdentity()));
        controller.ControllerContext.HttpContext = httpContext.Object;
    }

    private async Task<List<StartInputResponse>> GetStartInputsAsync(int mandateId)
    {
        var result = await controller.GetStartInputs(mandateId, CancellationToken.None) as OkObjectResult;
        return result?.Value as List<StartInputResponse> ?? throw new AssertFailedException("The start inputs were not listed.");
    }

    private Mandate AddMandateOf(Organisation organisation)
    {
        var otherMandate = new Mandate { Name = Localized("other mandate"), PipelineId = PipelineId };
        otherMandate.Organisations.Add(organisation);
        context.Mandates.Add(otherMandate);
        context.SaveChanges();
        return otherMandate;
    }

    /// <summary>
    /// Adds a delivery of the <paramref name="files"/> with the protocol of its run, which names the step that delivered
    /// each file. The run was of another pipeline than the one of the mandate today.
    /// </summary>
    private Delivery AddDelivery(User deliveredBy, Mandate onMandate, DateTime date, params (string FileName, string StepId)[] files)
    {
        var delivery = context.AddDelivery(onMandate, deliveredBy);
        delivery.Date = date;
        delivery.Assets.AddRange(files.Select(file => new Asset { OriginalFilename = file.FileName, SanitizedFilename = file.FileName, FileHash = [0x01, 0x02] }));
        context.Recordings.Add(new Recording
        {
            JobId = delivery.JobId,
            PipelineId = "pipeline_before_the_diff",
            Definition = "{}",
            AppVersion = "test",
            MandateId = onMandate.Id,
            UploadId = Guid.NewGuid(),
            UploadStorageLocation = "file:///uploads",
            UploadInitiatedAt = date,
            StartedAt = date,
            Steps = files
                .GroupBy(file => file.StepId)
                .Select((step, order) => new RecordingStep
                {
                    Order = order,
                    StepId = step.Key,
                    DisplayName = Localized(step.Key),
                    ProcessImplementation = "Test",
                    State = StepState.Success,
                    Artifacts = step.Select(file => new RecordingArtifact { Kind = ArtifactKind.Delivery, OriginalFileName = file.FileName, PersistedFileName = file.FileName, FromUpload = false }).ToList(),
                })
                .ToList(),
        });
        context.SaveChanges();
        return delivery;
    }

    // Like a delivery from the time before the protocol.
    private void AddDeliveryWithoutProtocol(User deliveredBy, string fileName)
    {
        context.AddDelivery(mandate, deliveredBy).Assets.Add(new Asset { OriginalFilename = fileName, SanitizedFilename = fileName, FileHash = [0x01, 0x02] });
        context.SaveChanges();
    }
}
