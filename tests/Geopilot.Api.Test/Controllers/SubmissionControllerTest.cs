using Geopilot.Api.Contracts;
using Geopilot.Api.Enums;
using Geopilot.Api.Exceptions;
using Geopilot.Api.FileAccess;
using Geopilot.Api.Models;
using Geopilot.Api.Processing;
using Geopilot.Api.Services;
using Geopilot.Pipeline;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Mvc;
using Microsoft.AspNetCore.Mvc.Routing;
using Microsoft.AspNetCore.StaticFiles;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Options;
using Moq;
using System.Collections.Immutable;
using System.Globalization;
using System.Text;
using System.Text.Json;

namespace Geopilot.Api.Controllers;

/// <summary>
/// The machine delivery resource refuses everything it can refuse in the very first call, before a job exists.
/// </summary>
[TestClass]
public class SubmissionControllerTest
{
    private const string MandateKey = "GRUMPYFALCON";

    /// <summary>
    /// What the multipart reader of the controller buffers from the body at once (its private DefaultBufferSize).
    /// </summary>
    private const int MultipartReaderBufferSize = 4 * 1024;

    private Mock<IMandateService> mandateServiceMock;
    private Mock<IProcessingService> processingServiceMock;
    private Mock<IUploadOrchestrationService> orchestrationMock;
    private Context context;
    private User user;
    private Supplier supplier;
    private Mandate mandate;
    private Guid uploadId;
    private string uploadRoot;

    [TestInitialize]
    public void Initialize()
    {
        context = AssemblyInitialize.DbFixture.GetTestContext();
        mandateServiceMock = new Mock<IMandateService>(MockBehavior.Strict);
        processingServiceMock = new Mock<IProcessingService>(MockBehavior.Strict);
        uploadId = Guid.NewGuid();
        uploadRoot = Path.Combine(Path.GetTempPath(), $"geopilot-submission-{Guid.NewGuid()}");

        (user, mandate) = context.AddMandateWithUserOrganisation(new Mandate
        {
            Name = TestHelpers.Localized(nameof(SubmissionControllerTest)),
            Key = MandateKey,
            AllowDelivery = true,
            EvaluateComment = FieldEvaluationType.NotEvaluated,
            EvaluatePartial = FieldEvaluationType.NotEvaluated,
            EvaluatePrecursorDelivery = FieldEvaluationType.NotEvaluated,
        });
        supplier = Supplier.ForUser(user.Id);
    }

    [TestCleanup]
    public void Cleanup()
    {
        context.Dispose();
        if (Directory.Exists(uploadRoot))
            Directory.Delete(uploadRoot, recursive: true);
    }

    [TestMethod]
    public async Task RefusesTheReferencingFormWhereTheFilesBelongInTheRequest()
    {
        var controller = CreateController(UploadBackend.Direct);

        var result = await controller.Create(NewRequest(), CancellationToken.None);

        Assert.IsInstanceOfType<BadRequestObjectResult>(result, "An installation that takes the files with the request must say so instead of accepting a reference.");
    }

    [TestMethod]
    public async Task RefusesAnUnknownMandateKey()
    {
        var controller = CreateController();
        SetupMandateLookup(found: false);

        var result = await controller.Create(NewRequest(), CancellationToken.None);

        Assert.IsInstanceOfType<NotFoundObjectResult>(result);
        processingServiceMock.Verify(p => p.StartJobAsync(It.IsAny<Guid>(), It.IsAny<int>(), It.IsAny<Supplier>(), It.IsAny<DeliveryFields?>(), It.IsAny<IReadOnlyDictionary<string, StartInputAnswerRequest>>()), Times.Never);
    }

    [TestMethod]
    [DataRow(MandateDeliverability.DeliveryNotAllowed, typeof(ConflictObjectResult), DisplayName = "Mandate does not accept deliveries")]
    [DataRow(MandateDeliverability.PipelineNotConfigured, typeof(ConflictObjectResult), DisplayName = "Mandate names no known pipeline")]
    [DataRow(MandateDeliverability.FilesNotAccepted, typeof(BadRequestObjectResult), DisplayName = "Mandate rejects the file types")]
    public async Task RefusesAMandateThatCannotTakeTheDelivery(MandateDeliverability deliverability, Type expected)
    {
        var controller = CreateController();
        SetupMandateLookup();
        SetupDeliverability(deliverability);

        var result = await controller.Create(NewRequest(), CancellationToken.None);

        Assert.IsInstanceOfType(result, expected);
        processingServiceMock.Verify(p => p.StartJobAsync(It.IsAny<Guid>(), It.IsAny<int>(), It.IsAny<Supplier>(), It.IsAny<DeliveryFields?>(), It.IsAny<IReadOnlyDictionary<string, StartInputAnswerRequest>>()), Times.Never);
    }

    [TestMethod]
    public async Task RefusesAnUnknownUpload()
    {
        var controller = CreateController();
        SetupMandateLookup();
        mandateServiceMock
            .Setup(m => m.GetDeliverabilityAsync(mandate, uploadId))
            .ThrowsAsync(new ArgumentException("unknown upload", "uploadId"));

        var result = await controller.Create(NewRequest(), CancellationToken.None);

        Assert.IsInstanceOfType<NotFoundObjectResult>(result, "An upload this installation does not know must not surface as a server error.");
    }

    [TestMethod]
    public async Task RefusesAnUploadWhoseFilesHaveNoExtension()
    {
        var controller = CreateController();
        SetupMandateLookup();
        mandateServiceMock
            .Setup(m => m.GetDeliverabilityAsync(mandate, uploadId))
            .ThrowsAsync(new InvalidOperationException("no file extension"));

        var result = await controller.Create(NewRequest(), CancellationToken.None);

        Assert.IsInstanceOfType<BadRequestObjectResult>(result, "Files without an extension cannot be checked against a mandate; that is a fault of the request, not of the installation.");
    }

    [TestMethod]
    public async Task RefusesDeliveryDetailsTheMandateDoesNotAllow()
    {
        mandate.EvaluateComment = FieldEvaluationType.Required;
        context.SaveChanges();

        var controller = CreateController();
        SetupMandateLookup();
        SetupDeliverability(MandateDeliverability.Deliverable);

        var result = await controller.Create(NewRequest(), CancellationToken.None);

        var problem = Assert.IsInstanceOfType<ObjectResult>(result).Value as ValidationProblemDetails;
        Assert.IsNotNull(problem, "A violated field rule must be reported per field.");
        Assert.IsTrue(problem.Errors.ContainsKey(nameof(SubmissionRequest.Comment)));
        processingServiceMock.Verify(p => p.StartJobAsync(It.IsAny<Guid>(), It.IsAny<int>(), It.IsAny<Supplier>(), It.IsAny<DeliveryFields?>(), It.IsAny<IReadOnlyDictionary<string, StartInputAnswerRequest>>()), Times.Never);
    }

    [TestMethod]
    public async Task TakesAPrecursorOnlyFromTheOrganisationsOfTheClient()
    {
        const string sharedKey = "SHAREDHARBOUR";
        var (shared, a, b) = context.AddMandateOfTwoOrganisations(new Mandate
        {
            Name = TestHelpers.Localized(nameof(TakesAPrecursorOnlyFromTheOrganisationsOfTheClient)),
            Key = sharedKey,
            AllowDelivery = true,
            EvaluateComment = FieldEvaluationType.NotEvaluated,
            EvaluatePartial = FieldEvaluationType.NotEvaluated,
            EvaluatePrecursorDelivery = FieldEvaluationType.Optional,
        });
        var ofOwnOrganisation = context.AddDelivery(shared, context.AddUserIn(a));
        var ofOtherOrganisation = context.AddDelivery(shared, context.AddUserIn(b));
        var client = context.AddClientIn(a);
        var clientSupplier = Supplier.ForClient(client.Id);

        var controller = CreateController(withUrlHelper: true);
        controller.ControllerContext.HttpContext.User = TestHelpers.CreateClaimsPrincipal(client);
        mandateServiceMock.Setup(m => m.GetMandateByKeyAsync(sharedKey, clientSupplier)).ReturnsAsync(shared);
        mandateServiceMock.Setup(m => m.GetDeliverabilityAsync(shared, uploadId)).ReturnsAsync(MandateDeliverability.Deliverable);
        processingServiceMock
            .Setup(p => p.StartJobAsync(uploadId, shared.Id, clientSupplier, It.IsAny<DeliveryFields?>(), It.IsAny<IReadOnlyDictionary<string, StartInputAnswerRequest>>()))
            .Returns(() => StartAttemptAsync(Guid.NewGuid(), uploadId));

        var withOtherOrganisation = await controller.Create(new SubmissionRequest { MandateKey = sharedKey, UploadId = uploadId, PrecursorDeliveryId = ofOtherOrganisation.Id }, CancellationToken.None);
        controller.ModelState.Clear();
        var withOwnOrganisation = await controller.Create(new SubmissionRequest { MandateKey = sharedKey, UploadId = uploadId, PrecursorDeliveryId = ofOwnOrganisation.Id }, CancellationToken.None);

        var problem = Assert.IsInstanceOfType<ValidationProblemDetails>(Assert.IsInstanceOfType<ObjectResult>(withOtherOrganisation).Value);
        CollectionAssert.AreEqual(new[] { "Precursor delivery not found." }, problem.Errors[nameof(SubmissionRequest.PrecursorDeliveryId)], "The answer must not tell that the delivery exists.");
        Assert.IsInstanceOfType<AcceptedResult>(withOwnOrganisation);
    }

    [TestMethod]
    public async Task AcceptsAnAttemptAndStartsItsJobWithTheDeliveryFields()
    {
        var controller = CreateController(withUrlHelper: true);
        SetupMandateLookup();
        SetupDeliverability(MandateDeliverability.Deliverable);

        // The delivery fields are what makes the job an attempt whose delivery geopilot creates itself.
        var jobId = Guid.NewGuid();
        var fields = new DeliveryFields(null, null, null);
        processingServiceMock
            .Setup(p => p.StartJobAsync(uploadId, mandate.Id, supplier, fields, It.IsAny<IReadOnlyDictionary<string, StartInputAnswerRequest>>()))
            .Returns(() => StartAttemptAsync(jobId, uploadId));

        var result = await controller.Create(NewRequest(), CancellationToken.None);

        var accepted = Assert.IsInstanceOfType<AcceptedResult>(result);
        var response = Assert.IsInstanceOfType<SubmissionResponse>(accepted.Value);
        Assert.AreEqual(jobId, response.Id, "The attempt is addressed by the id of its job.");
        Assert.AreEqual(SubmissionState.Processing, response.State);
        Assert.AreEqual(MandateKey, response.MandateKey);
    }

    [TestMethod]
    public async Task AcceptsAnAttemptWithTheStateOfItsJobWhenItsStartRecordCannotBeRead()
    {
        var controller = CreateController(withUrlHelper: true);
        SetupMandateLookup();
        SetupDeliverability(MandateDeliverability.Deliverable);

        // The protocol has no start record, as when reading it fails right after the start.
        var job = new ProcessingJob(Guid.NewGuid(), uploadId, mandate.Id, DateTime.UtcNow)
        {
            DeliveryIntent = new DeliveryIntent(supplier, MandateKey, new DeliveryFields(null, null, null, ClientReference: "AV-2026-0042")),
        };
        processingServiceMock
            .Setup(p => p.StartJobAsync(uploadId, mandate.Id, supplier, It.IsAny<DeliveryFields?>(), It.IsAny<IReadOnlyDictionary<string, StartInputAnswerRequest>>()))
            .ReturnsAsync(job);

        var result = await controller.Create(NewRequest("AV-2026-0042"), CancellationToken.None);

        var accepted = Assert.IsInstanceOfType<AcceptedResult>(result, "The attempt runs regardless, so its client still gets its id.");
        var response = Assert.IsInstanceOfType<SubmissionResponse>(accepted.Value);
        Assert.AreEqual(job.Id, response.Id);
        Assert.AreEqual(SubmissionState.Processing, response.State);
        Assert.AreEqual(MandateKey, response.MandateKey);
        Assert.AreEqual("AV-2026-0042", response.ClientReference);
    }

    [TestMethod]
    public async Task PassesTheTrimmedClientReferenceToTheJob()
    {
        var controller = CreateController(withUrlHelper: true);
        SetupMandateLookup();
        SetupDeliverability(MandateDeliverability.Deliverable);

        // Strict: a reference that reached the job untrimmed would match no setup.
        var jobId = Guid.NewGuid();
        processingServiceMock
            .Setup(p => p.StartJobAsync(uploadId, mandate.Id, supplier, It.Is<DeliveryFields?>(fields => fields != null && fields.ClientReference == "AV-2026-0042"), It.IsAny<IReadOnlyDictionary<string, StartInputAnswerRequest>>()))
            .Returns(() => StartAttemptAsync(jobId, uploadId, clientReference: "AV-2026-0042"));

        var result = await controller.Create(NewRequest("  AV-2026-0042  "), CancellationToken.None);

        var response = Assert.IsInstanceOfType<SubmissionResponse>(Assert.IsInstanceOfType<AcceptedResult>(result).Value);
        Assert.AreEqual("AV-2026-0042", response.ClientReference, "The status echoes the reference the attempt carries.");
    }

    [TestMethod]
    public async Task TakesAClientReferenceOfOnlySpacesAsNone()
    {
        var controller = CreateController(withUrlHelper: true);
        SetupMandateLookup();
        SetupDeliverability(MandateDeliverability.Deliverable);
        processingServiceMock
            .Setup(p => p.StartJobAsync(uploadId, mandate.Id, supplier, It.Is<DeliveryFields?>(fields => fields != null && fields.ClientReference == null), It.IsAny<IReadOnlyDictionary<string, StartInputAnswerRequest>>()))
            .Returns(() => StartAttemptAsync(Guid.NewGuid(), uploadId));

        var result = await controller.Create(NewRequest("   "), CancellationToken.None);

        Assert.IsInstanceOfType<AcceptedResult>(result, "Spaces alone are no reference: the attempt stands on its own, not in a group of empty references.");
    }

    [TestMethod]
    [DataRow("AV\u00072026", DisplayName = "Control character")]
    [DataRow("AV\u200B2026", DisplayName = "Zero-width space")]
    [DataRow("AV\u202E2026", DisplayName = "Bidi override")]
    [DataRow("AV\u20282026", DisplayName = "Line separator")]
    public async Task RefusesAClientReferenceWithAnInvisibleCharacter(string clientReference)
    {
        // An invisible character would make two references that look the same form two deliveries.
        var controller = CreateController();
        SetupMandateLookup();
        SetupDeliverability(MandateDeliverability.Deliverable);

        var result = await controller.Create(NewRequest(clientReference), CancellationToken.None);

        var problem = Assert.IsInstanceOfType<ObjectResult>(result).Value as ValidationProblemDetails;
        Assert.IsNotNull(problem, "A reference the protocol cannot keep must be reported like a violated field rule.");
        Assert.IsTrue(problem.Errors.ContainsKey(nameof(SubmissionRequest.ClientReference)));
        processingServiceMock.Verify(p => p.StartJobAsync(It.IsAny<Guid>(), It.IsAny<int>(), It.IsAny<Supplier>(), It.IsAny<DeliveryFields?>(), It.IsAny<IReadOnlyDictionary<string, StartInputAnswerRequest>>()), Times.Never);
    }

    [TestMethod]
    public async Task RefusesAnUploadAnEarlierAttemptIsStillProcessing()
    {
        var controller = CreateController();
        SetupMandateLookup();
        SetupDeliverability(MandateDeliverability.Deliverable);
        processingServiceMock
            .Setup(p => p.StartJobAsync(uploadId, mandate.Id, supplier, It.IsAny<DeliveryFields?>(), It.IsAny<IReadOnlyDictionary<string, StartInputAnswerRequest>>()))
            .ThrowsAsync(new JobAlreadyActiveException(uploadId));

        var result = await controller.Create(NewRequest(), CancellationToken.None);

        Assert.IsInstanceOfType<ConflictObjectResult>(result, "A caller that repeats its attempt must learn to retry later, not see a server error.");
    }

    [TestMethod]
    public async Task RefusesTheInlineFormWhereTheFilesBelongInTheStorage()
    {
        var controller = CreateController();
        SetMultipartBody(controller, MandateKey, [("data.xtf", "content")]);

        var result = await controller.CreateWithFiles(CancellationToken.None);

        Assert.IsInstanceOfType<BadRequestObjectResult>(result, "An installation whose uploads live outside the API must not take the files from the request.");
    }

    [TestMethod]
    public async Task RefusesAnUnknownMandateKeyBeforeReadingTheFiles()
    {
        var controller = CreateController(UploadBackend.Direct);
        mandateServiceMock
            .Setup(m => m.GetMandateByKeyAsync("NOSUCHKEY", supplier))
            .ReturnsAsync(default(Mandate?));
        SetMultipartBody(controller, "NOSUCHKEY", [("data.xtf", "content")]);

        var result = await controller.CreateWithFiles(CancellationToken.None);

        Assert.IsInstanceOfType<NotFoundObjectResult>(result);
        Assert.IsFalse(
            Directory.Exists(Path.Combine(uploadRoot, "uploads")),
            "A refused attempt must not leave any file content behind, because the fields are checked before the files are read.");
    }

    [TestMethod]
    public async Task AcceptsFilesSentWithTheRequest()
    {
        var controller = CreateController(UploadBackend.Direct, withUrlHelper: true);
        SetupMandateLookup();
        mandateServiceMock.Setup(m => m.GetDeliverabilityAsync(mandate, null)).ReturnsAsync(MandateDeliverability.Deliverable);
        mandateServiceMock.Setup(m => m.AcceptsFileExtensionAsync(mandate.Id, ".xtf")).ReturnsAsync(true);

        var jobId = Guid.NewGuid();
        processingServiceMock
            .Setup(p => p.StartJobAsync(It.IsAny<Guid>(), mandate.Id, supplier, It.IsNotNull<DeliveryFields?>(), It.IsAny<IReadOnlyDictionary<string, StartInputAnswerRequest>>()))
            .Returns((Guid upload, int mandateId, Supplier supplier, DeliveryFields? fields, IReadOnlyDictionary<string, StartInputAnswerRequest> _) => StartAttemptAsync(jobId, upload));

        SetMultipartBody(controller, MandateKey, [("data.xtf", "transfer content")]);

        var result = await controller.CreateWithFiles(CancellationToken.None);

        var accepted = Assert.IsInstanceOfType<AcceptedResult>(result);
        var response = Assert.IsInstanceOfType<SubmissionResponse>(accepted.Value);
        Assert.AreEqual(jobId, response.Id);
        Assert.AreEqual(MandateKey, response.MandateKey);

        var stored = Directory.GetFiles(uploadRoot, "data.xtf", SearchOption.AllDirectories).SingleOrDefault();
        Assert.IsNotNull(stored, "The file sent with the request must be stored under the upload of the attempt.");
        Assert.AreEqual("transfer content", await File.ReadAllTextAsync(stored));
    }

    [TestMethod]
    public async Task RefusesTheAttemptWhileTheInstallationRunsAllTheUploadsItTakes()
    {
        var uploadStore = new UploadStore(context);
        await uploadStore.CreateUploadAsync(Guid.NewGuid(), ImmutableList<UploadedFileInfo>.Empty);
        var controller = CreateController(UploadBackend.Direct, uploadStore: uploadStore, maxActiveJobs: 1);
        SetMultipartBody(controller, MandateKey, [("data.xtf", "content")]);

        var result = await controller.CreateWithFiles(CancellationToken.None);

        var refused = Assert.IsInstanceOfType<ObjectResult>(result);
        Assert.AreEqual(StatusCodes.Status503ServiceUnavailable, refused.StatusCode, "An exhausted installation is not a wrong request: the caller retries it unchanged.");
        Assert.AreEqual("60", controller.Response.Headers.RetryAfter.ToString(), "A caller told to come back later needs to know when.");
    }

    [TestMethod]
    public async Task RefusesTheAttemptWhileTheInstallationHoldsAllTheUploadsItTakes()
    {
        var controller = CreateController(UploadBackend.Direct, maxGlobalActiveSizeMB: 0);
        SetMultipartBody(controller, MandateKey, [("data.xtf", "content")]);

        var result = await controller.CreateWithFiles(CancellationToken.None);

        var refused = Assert.IsInstanceOfType<ObjectResult>(result);
        Assert.AreEqual(StatusCodes.Status503ServiceUnavailable, refused.StatusCode);
    }

    [TestMethod]
    public async Task RefusesAFormFieldLongerThanADeliveryDetail()
    {
        var controller = CreateController(UploadBackend.Direct);
        SetMultipartBody(controller, new string('x', 9 * 1024), [("data.xtf", "content")]);

        var result = await controller.CreateWithFiles(CancellationToken.None);

        Assert.IsInstanceOfType<BadRequestObjectResult>(result, "A form field must not be read into memory without a bound of its own.");
    }

    [TestMethod]
    public async Task RefusesTheSameFileTwice()
    {
        var controller = CreateController(UploadBackend.Direct);
        SetupDirectMandate();
        SetMultipartBody(controller, MandateKey, [("data.xtf", "first"), ("data.xtf", "second")]);

        var result = await controller.CreateWithFiles(CancellationToken.None);

        Assert.IsInstanceOfType<BadRequestObjectResult>(result, "Two parts of the same name would overwrite each other in the storage.");
    }

    [TestMethod]
    public async Task RefusesMoreFilesThanTheInstallationTakes()
    {
        var controller = CreateController(UploadBackend.Direct, maxFilesPerJob: 1);
        SetupDirectMandate();
        SetMultipartBody(controller, MandateKey, [("first.xtf", "content"), ("second.xtf", "content")]);

        var result = await controller.CreateWithFiles(CancellationToken.None);

        Assert.IsInstanceOfType<BadRequestObjectResult>(result);
    }

    [TestMethod]
    public async Task RefusesAFileLargerThanTheInstallationAccepts()
    {
        var store = new UploadStore(context);
        var controller = CreateController(UploadBackend.Direct, uploadStore: store, maxFileSizeMB: 0);
        SetupDirectMandate();
        SetMultipartBody(controller, MandateKey, [("data.xtf", "content")]);

        var result = await controller.CreateWithFiles(CancellationToken.None);

        var refused = Assert.IsInstanceOfType<ObjectResult>(result);
        Assert.AreEqual(StatusCodes.Status413PayloadTooLarge, refused.StatusCode);
        await AssertLeftNeitherSessionNorFilesAsync(store);
    }

    [TestMethod]
    public async Task RefusesTheDeliveryDetailsBeforeReadingTheFiles()
    {
        mandate.EvaluateComment = FieldEvaluationType.Required;
        context.SaveChanges();

        var store = new UploadStore(context);
        var controller = CreateController(UploadBackend.Direct, uploadStore: store);
        SetupDirectMandate();
        SetMultipartBody(controller, MandateKey, [("data.xtf", "content")]);

        var result = await controller.CreateWithFiles(CancellationToken.None);

        var problem = Assert.IsInstanceOfType<ObjectResult>(result).Value as ValidationProblemDetails;
        Assert.IsNotNull(problem, "A violated field rule must be reported per field here too.");
        await AssertLeftNeitherSessionNorFilesAsync(store);
    }

    [TestMethod]
    public async Task RefusesAClientReferenceLongerThanTheProtocolKeeps()
    {
        var controller = CreateController(UploadBackend.Direct);
        SetupDirectMandate();
        SetMultipartBody(controller, MandateKey, [("data.xtf", "content")], fieldsBeforeTheFiles: [("clientReference", new string('x', 129))]);

        var result = await controller.CreateWithFiles(CancellationToken.None);

        var problem = Assert.IsInstanceOfType<ObjectResult>(result).Value as ValidationProblemDetails;
        Assert.IsNotNull(problem);
        Assert.IsTrue(problem.Errors.ContainsKey("clientReference"));
        Assert.IsEmpty(
            Directory.GetFiles(uploadRoot, "*", SearchOption.AllDirectories),
            "The reference is a field like the others, so it is checked before any file is written.");
    }

    [TestMethod]
    public async Task PassesTheClientReferenceOfTheFormToTheJob()
    {
        var controller = CreateController(UploadBackend.Direct, withUrlHelper: true);
        SetupDirectMandate();

        // The longest reference the protocol keeps; strict, so any other value would match no setup.
        var reference = new string('x', 128);
        processingServiceMock
            .Setup(p => p.StartJobAsync(It.IsAny<Guid>(), mandate.Id, supplier, It.Is<DeliveryFields?>(fields => fields != null && fields.ClientReference == reference), It.IsAny<IReadOnlyDictionary<string, StartInputAnswerRequest>>()))
            .Returns((Guid upload, int mandateId, Supplier supplier, DeliveryFields? fields, IReadOnlyDictionary<string, StartInputAnswerRequest> _)
                => StartAttemptAsync(Guid.NewGuid(), upload, clientReference: fields?.ClientReference));
        SetMultipartBody(controller, MandateKey, [("data.xtf", "content")], fieldsBeforeTheFiles: [("clientReference", reference)]);

        var result = await controller.CreateWithFiles(CancellationToken.None);

        Assert.IsInstanceOfType<AcceptedResult>(result);
    }

    [TestMethod]
    public async Task EchoesTheClientReferenceInTheStatus()
    {
        var controller = CreateController();
        var jobId = await AddAttemptAsync(ProcessingState.Running, clientReference: "AV-2026-0042");

        var result = await controller.GetSubmissionStatus(jobId, CancellationToken.None);

        var response = Assert.IsInstanceOfType<SubmissionResponse>(Assert.IsInstanceOfType<OkObjectResult>(result).Value);
        Assert.AreEqual("AV-2026-0042", response.ClientReference);
    }

    [TestMethod]
    public async Task AttemptStatusFromAnotherInstance()
    {
        // The strict processing service has no GetJob set up: the attempt lives only in the protocol.
        var controller = CreateController(withUrlHelper: true);
        var jobId = await AddAttemptAsync(null, withStep: StepState.Warning);

        var result = await controller.GetSubmissionStatus(jobId, CancellationToken.None);

        var response = Assert.IsInstanceOfType<SubmissionResponse>(Assert.IsInstanceOfType<OkObjectResult>(result).Value);
        Assert.AreEqual(jobId, response.Id);
        Assert.AreEqual(SubmissionState.Processing, response.State);
        Assert.AreEqual(MandateKey, response.MandateKey);
        var messages = response.Messages.Where(m => m.Step == "validation").ToList();
        Assert.HasCount(2, messages);
        Assert.IsTrue(messages.All(m => m.Severity == SubmissionMessageSeverity.Warning));
        var download = response.Downloads.Single();
        Assert.AreEqual("validation", download.Step);
        Assert.AreEqual("errorLog.log", download.Name);
    }

    [TestMethod]
    public async Task ReportsTheFailureNoticeOfAStepThatThrew()
    {
        var controller = CreateController(withUrlHelper: true);
        var jobId = await AddAttemptAsync(ProcessingState.Failed, withStep: StepState.Error, stepError: "Could not find /srv/geopilot/jobs/upload.xtf.");

        var result = await controller.GetSubmissionStatus(jobId, CancellationToken.None);

        var response = Assert.IsInstanceOfType<SubmissionResponse>(Assert.IsInstanceOfType<OkObjectResult>(result).Value);
        var message = Assert.ContainsSingle(response.Messages.Where(m => m.Step == "validation"));
        Assert.AreEqual(SubmissionMessageSeverity.Error, message.Severity);
        Assert.AreEqual($"An error occurred in this step. Please contact support. Reference for support: {jobId}.", message.Text["en"]);
        Assert.DoesNotContain("/srv/geopilot", JsonSerializer.Serialize(response), "The text of an exception stays in the protocol.");
    }

    [TestMethod]
    public async Task ReportsTheFailureNoticeOfAProcessingThatCrashedAfterItsSteps()
    {
        var controller = CreateController(withUrlHelper: true);
        var jobId = await AddAttemptAsync(ProcessingState.Failed, withStep: StepState.Success, runOutcome: RunOutcomeKind.Crashed, failureReason: "Could not create /srv/geopilot/assets/staging.");

        var result = await controller.GetSubmissionStatus(jobId, CancellationToken.None);

        var response = Assert.IsInstanceOfType<SubmissionResponse>(Assert.IsInstanceOfType<OkObjectResult>(result).Value);
        Assert.AreEqual(SubmissionState.Failed, response.State);
        var message = response.Messages[^1];
        Assert.AreEqual("processing", message.Step, "The notice follows the messages of the steps.");
        Assert.AreEqual(SubmissionMessageSeverity.Error, message.Severity);
        Assert.AreEqual($"A technical error occurred during the processing. Please contact support. Reference for support: {jobId}.", message.Text["en"]);
        Assert.DoesNotContain("/srv/geopilot", JsonSerializer.Serialize(response), "The text of an exception stays in the protocol.");
    }

    [TestMethod]
    public async Task AcceptsAnAttemptWhosePipelineCouldNotBeCreatedAsFailed()
    {
        var controller = CreateController(withUrlHelper: true);
        SetupMandateLookup();
        SetupDeliverability(MandateDeliverability.Deliverable);

        // As the start records a pipeline that could not be created: failed with Crashed and the cause, without steps.
        var jobId = Guid.NewGuid();
        processingServiceMock
            .Setup(p => p.StartJobAsync(uploadId, mandate.Id, supplier, It.IsAny<DeliveryFields?>(), It.IsAny<IReadOnlyDictionary<string, StartInputAnswerRequest>>()))
            .Returns(async () =>
            {
                await AddAttemptAsync(ProcessingState.Failed, runOutcome: RunOutcomeKind.Crashed, failureReason: "The pipeline <pipe_a> could not be created: Access to /srv/geopilot/pipelines is denied.", jobId: jobId, queued: false);
                return new ProcessingJob(jobId, uploadId, mandate.Id, DateTime.UtcNow) { State = ProcessingState.Failed };
            });

        var result = await controller.Create(NewRequest(), CancellationToken.None);

        var response = Assert.IsInstanceOfType<SubmissionResponse>(Assert.IsInstanceOfType<AcceptedResult>(result).Value);
        Assert.AreEqual(jobId, response.Id);
        Assert.AreEqual(SubmissionState.Failed, response.State, "A technical error is no fault of the data: the client retries rather than corrects.");
        var message = Assert.ContainsSingle(response.Messages);
        Assert.AreEqual("processing", message.Step, "A failed preflight would blame the files.");
        Assert.AreEqual($"A technical error occurred during the processing. Please contact support. Reference for support: {jobId}.", message.Text["en"]);
        Assert.DoesNotContain("/srv/geopilot", JsonSerializer.Serialize(response), "The text of an exception stays in the protocol.");

        var status = Assert.IsInstanceOfType<OkObjectResult>(await controller.GetSubmissionStatus(jobId, CancellationToken.None)).Value;
        Assert.AreEqual(JsonSerializer.Serialize(status), JsonSerializer.Serialize(response), "The start answers like the status.");
    }

    [TestMethod]
    public async Task AttemptOfAnotherSupplierIsNotFound()
    {
        var controller = CreateController();
        var jobId = await AddAttemptAsync(ProcessingState.Failed, startedBy: await AddOtherSupplierAsync());

        var result = await controller.GetSubmissionStatus(jobId, CancellationToken.None);

        Assert.IsInstanceOfType<NotFoundObjectResult>(result, "An attempt of another caller must be indistinguishable from one that does not exist.");
    }

    [TestMethod]
    public async Task HidesTheDownloadsOfAnAttemptOfAnotherCaller()
    {
        var downloadStoreMock = new Mock<IDownloadFileStore>(MockBehavior.Strict);
        var controller = CreateController(downloadFileStore: downloadStoreMock.Object);
        var jobId = await AddAttemptAsync(ProcessingState.Failed, startedBy: await AddOtherSupplierAsync());

        var result = await controller.GetDownload(jobId, "validation_errorLog.log", CancellationToken.None);

        Assert.IsInstanceOfType<NotFoundObjectResult>(result);
        downloadStoreMock.Verify(s => s.Exists(It.IsAny<Guid>(), It.IsAny<string>()), Times.Never, "A foreign attempt must be refused before its files are even looked for.");
    }

    [TestMethod]
    public async Task WebRunIsNoAttempt()
    {
        var downloadStoreMock = new Mock<IDownloadFileStore>(MockBehavior.Strict);
        var controller = CreateController(downloadFileStore: downloadStoreMock.Object);

        // A run started from the web interface carries no mandate key of a delivery intent, so it is no attempt of anybody.
        var jobId = await AddAttemptAsync(ProcessingState.Success, mandateKey: null);

        Assert.IsInstanceOfType<NotFoundObjectResult>(await controller.GetSubmissionStatus(jobId, CancellationToken.None));
        Assert.IsInstanceOfType<NotFoundObjectResult>(await controller.GetDownload(jobId, "validation_errorLog.log", CancellationToken.None));
        downloadStoreMock.Verify(s => s.Exists(It.IsAny<Guid>(), It.IsAny<string>()), Times.Never, "A run that is no attempt must be refused before its files are even looked for.");
    }

    [TestMethod]
    public async Task ADeadAttemptFails()
    {
        var controller = CreateController(withUrlHelper: true);
        var jobId = await AddAttemptAsync(null, heartbeatAgo: TimeSpan.FromMinutes(10), withStep: StepState.Success);

        var result = await controller.GetSubmissionStatus(jobId, CancellationToken.None);

        var response = Assert.IsInstanceOfType<SubmissionResponse>(Assert.IsInstanceOfType<OkObjectResult>(result).Value);
        Assert.AreEqual(SubmissionState.Failed, response.State);
        var message = response.Messages[^1];
        Assert.AreEqual("processing", message.Step, "The failure notice of the processing follows the messages of the steps.");
        Assert.AreEqual(SubmissionMessageSeverity.Error, message.Severity);
        Assert.AreEqual($"The processing was interrupted and its result is unknown. Please try again. If this happens again, contact support. Reference for support: {jobId}.", message.Text["en"]);
        Assert.IsFalse(response.Messages.Any(m => m.Step == "delivery"), "A run without a result has no delivery that could fail.");
    }

    [TestMethod]
    public async Task ADeadAttemptAfterADeliverableRunFails()
    {
        // The instance died between the end of the run and the delivery: neither a delivery nor a failure was recorded.
        var controller = CreateController();
        var jobId = await AddAttemptAsync(ProcessingState.Success, heartbeatAgo: TimeSpan.FromMinutes(10));

        var result = await controller.GetSubmissionStatus(jobId, CancellationToken.None);

        var response = Assert.IsInstanceOfType<SubmissionResponse>(Assert.IsInstanceOfType<OkObjectResult>(result).Value);
        Assert.AreEqual(SubmissionState.Failed, response.State);
        var message = Assert.ContainsSingle(response.Messages.Where(m => m.Step == "delivery"));
        Assert.AreEqual(SubmissionMessageSeverity.Error, message.Severity);
        Assert.AreEqual("The processing was interrupted before geopilot created the delivery.", message.Text["en"]);
        Assert.IsFalse(response.Messages.Any(m => m.Step == "processing"), "The run ended, only its delivery is missing.");
    }

    [TestMethod]
    public async Task ADeadAttemptOfAnotherCallerIsNotFound()
    {
        var downloadStoreMock = new Mock<IDownloadFileStore>(MockBehavior.Strict);
        var controller = CreateController(downloadFileStore: downloadStoreMock.Object);
        var jobId = await AddAttemptAsync(null, heartbeatAgo: TimeSpan.FromMinutes(10), startedBy: await AddOtherSupplierAsync());

        Assert.IsInstanceOfType<NotFoundObjectResult>(
            await controller.GetSubmissionStatus(jobId, CancellationToken.None),
            "A dead attempt of another caller must stay indistinguishable from one that does not exist.");
        Assert.IsInstanceOfType<NotFoundObjectResult>(await controller.GetDownload(jobId, "validation_errorLog.log", CancellationToken.None));
    }

    [TestMethod]
    public async Task TheDownloadsOfADeadAttemptStayAvailable()
    {
        var downloadStoreMock = new Mock<IDownloadFileStore>();
        downloadStoreMock.Setup(s => s.Exists(It.IsAny<Guid>(), "validation_errorLog.log")).Returns(true);
        downloadStoreMock.Setup(s => s.OpenFile(It.IsAny<Guid>(), "validation_errorLog.log")).Returns(new MemoryStream(Encoding.UTF8.GetBytes("log")));
        var controller = CreateController(downloadFileStore: downloadStoreMock.Object);
        var jobId = await AddAttemptAsync(null, heartbeatAgo: TimeSpan.FromMinutes(10), withStep: StepState.Success);

        var result = await controller.GetDownload(jobId, "validation_errorLog.log", CancellationToken.None);

        Assert.IsInstanceOfType<FileStreamResult>(result, "The status of the attempt lists the download, so its URL answers as long as the status does.");
    }

    [TestMethod]
    public async Task RefusesAFormFieldThatArrivesAfterAFile()
    {
        var controller = CreateController(UploadBackend.Direct);
        SetupDirectMandate();
        SetMultipartBody(controller, MandateKey, [("data.xtf", "content")], fieldAfterTheFiles: ("comment", "Nachlieferung"));

        var result = await controller.CreateWithFiles(CancellationToken.None);

        Assert.IsInstanceOfType<BadRequestObjectResult>(
            result,
            "The fields are checked before the first file, so a later one would be dropped without the caller noticing.");
        processingServiceMock.Verify(p => p.StartJobAsync(It.IsAny<Guid>(), It.IsAny<int>(), It.IsAny<Supplier>(), It.IsAny<DeliveryFields?>(), It.IsAny<IReadOnlyDictionary<string, StartInputAnswerRequest>>()), Times.Never);
    }

    [TestMethod]
    public async Task RefusesABodyThatEndsBeforeItSaidItWould()
    {
        var store = new UploadStore(context);
        var controller = CreateController(UploadBackend.Direct, uploadStore: store);
        SetupDirectMandate();
        SetMultipartBody(controller, MandateKey, [("data.xtf", "content")]);

        // A client whose multipart serializer is off sends fewer bytes than its Content-Length declares. The
        // body then simply ends inside a part, and the multipart reader raises the fault itself while looking
        // for a boundary that never comes.
        var request = controller.ControllerContext.HttpContext.Request;
        var full = ((MemoryStream)request.Body).ToArray();
        request.Body = new MemoryStream(full, 0, full.Length - 10);

        var result = await controller.CreateWithFiles(CancellationToken.None);

        Assert.IsInstanceOfType<BadRequestObjectResult>(
            result,
            "What the caller sent wrong must not be reported as a server error; a server error is for what the installation can fix.");
        await AssertLeftNeitherSessionNorFilesAsync(store);
    }

    [TestMethod]
    public async Task ReleasesTheUploadWhenTheJobCannotBeStarted()
    {
        var store = new UploadStore(context);
        var controller = CreateController(UploadBackend.Direct, uploadStore: store);
        SetupDirectMandate();
        processingServiceMock
            .Setup(p => p.StartJobAsync(It.IsAny<Guid>(), mandate.Id, supplier, It.IsAny<DeliveryFields?>(), It.IsAny<IReadOnlyDictionary<string, StartInputAnswerRequest>>()))
            .ThrowsAsync(new InvalidOperationException("The pipeline could not be built."));
        SetMultipartBody(controller, MandateKey, [("data.xtf", "content")]);

        await Assert.ThrowsAsync<InvalidOperationException>(() => controller.CreateWithFiles(CancellationToken.None));

        await AssertLeftNeitherSessionNorFilesAsync(store);
    }

    [TestMethod]
    public async Task KeepsTheFilesOfATransferTheSweepRunsInto()
    {
        var store = new UploadStore(context);
        var controller = CreateController(UploadBackend.Direct, withUrlHelper: true, uploadStore: store);
        SetupDirectMandate();
        processingServiceMock
            .Setup(p => p.StartJobAsync(It.IsAny<Guid>(), mandate.Id, supplier, It.IsAny<DeliveryFields?>(), It.IsAny<IReadOnlyDictionary<string, StartInputAnswerRequest>>()))
            .Returns((Guid upload, int mandateId, Supplier supplier, DeliveryFields? fields, IReadOnlyDictionary<string, StartInputAnswerRequest> _) => StartAttemptAsync(Guid.NewGuid(), upload));

        // The multipart reader buffers a chunk of the body at once and asks for more only once it has drained it.
        // With a second file larger than a chunk, the first chunk holds the whole first file, so the sweep runs
        // when the first file is stored and closed and the second is being written.
        var first = "first";
        var second = new string('x', 3 * MultipartReaderBufferSize);
        SetMultipartBody(controller, MandateKey, [("first.xtf", first), ("second.xtf", second)]);
        var request = controller.ControllerContext.HttpContext.Request;

        // A file without a session, which the sweep has to delete: proof that it got past a fault it swallows. Written
        // right before the sweep, so the capacity check at the start of the request does not count it.
        var orphanDirectory = Path.Combine(uploadRoot, Guid.NewGuid().ToString());
        var orphan = Path.Combine(orphanDirectory, "orphan.xtf");

        // The sweep reads the sessions through the store of the controller, whose context holds the uncommitted rows of the test.
        using var services = new ServiceCollection().AddSingleton<IUploadStore>(store).BuildServiceProvider();
        using var cleanup = CreateCleanupService(services.GetRequiredService<IServiceScopeFactory>());
        var body = new SweepingBody(((MemoryStream)request.Body).ToArray(), sweepAt: MultipartReaderBufferSize, async () =>
        {
            Directory.CreateDirectory(orphanDirectory);
            await File.WriteAllTextAsync(orphan, "orphan");
            await cleanup.RunCleanupAsync();
        });
        request.Body = body;

        var result = await controller.CreateWithFiles(CancellationToken.None);

        Assert.IsInstanceOfType<AcceptedResult>(result);
        Assert.IsTrue(body.HasSwept, "The sweep has to run while the second file is being received, otherwise this proves nothing.");
        foreach (var (fileName, content) in new[] { ("first.xtf", first), ("second.xtf", second) })
        {
            var stored = Directory.GetFiles(uploadRoot, fileName, SearchOption.AllDirectories).SingleOrDefault();
            Assert.IsNotNull(stored, $"The sweep must not take <{fileName}> from a transfer that is still running.");
            Assert.AreEqual(content, await File.ReadAllTextAsync(stored));
        }

        Assert.IsFalse(File.Exists(orphan), "The sweep has to reach the files without a session, otherwise keeping the others proves nothing.");

        // The job is a mock here; the real one reads its files from the session.
        var acceptedUploadId = (Guid)processingServiceMock.Invocations.Single(i => i.Method.Name == nameof(IProcessingService.StartJobAsync)).Arguments[0];
        var upload = await store.GetUploadAsync(acceptedUploadId);
        Assert.IsNotNull(upload);
        CollectionAssert.AreEqual(
            new[]
            {
                new UploadedFileInfo("first.xtf", $"uploads/{acceptedUploadId}/first.xtf", first.Length, "application/octet-stream"),
                new UploadedFileInfo("second.xtf", $"uploads/{acceptedUploadId}/second.xtf", second.Length, "application/octet-stream"),
            },
            upload.Files,
            "The session has to list every stored file with its key and size, in the order received.");
    }

    [TestMethod]
    [DataRow(null, false, null, SubmissionState.Processing, DisplayName = "Still running")]
    [DataRow(ProcessingState.Success, false, null, SubmissionState.Processing, DisplayName = "Run finished, delivery not written yet")]
    [DataRow(ProcessingState.Success, true, null, SubmissionState.Delivered, DisplayName = "Delivered")]
    [DataRow(ProcessingState.Warning, true, null, SubmissionState.Delivered, DisplayName = "Delivered despite warnings")]
    [DataRow(ProcessingState.DeliveryRestriction, false, null, SubmissionState.Rejected, DisplayName = "The data did not pass")]
    [DataRow(ProcessingState.Failed, false, null, SubmissionState.Failed, DisplayName = "Run failed")]
    [DataRow(ProcessingState.Cancelled, false, null, SubmissionState.Failed, DisplayName = "Run cancelled")]
    [DataRow(ProcessingState.Success, false, "the database went away", SubmissionState.Failed, DisplayName = "Delivery failed after a run that passed")]
    [DataRow(ProcessingState.Success, true, "the database went away", SubmissionState.Delivered, DisplayName = "Created by hand after geopilot could not")]
    public async Task ReportsWhereTheAttemptStands(ProcessingState? terminalState, bool delivered, string? deliveryFailure, SubmissionState expected)
    {
        var controller = CreateController();
        var jobId = await AddAttemptAsync(terminalState, delivered, deliveryFailure);

        var result = await controller.GetSubmissionStatus(jobId, CancellationToken.None);

        var response = Assert.IsInstanceOfType<SubmissionResponse>(Assert.IsInstanceOfType<OkObjectResult>(result).Value);
        Assert.AreEqual(expected, response.State);
        Assert.AreEqual(
            context.Deliveries.Where(d => d.JobId == jobId).Select(d => (int?)d.Id).SingleOrDefault(),
            response.DeliveryId,
            "The delivery is the durable handle and must be reported as soon as it exists.");
        Assert.AreEqual(delivered, response.DeliveryId is not null);
        Assert.AreEqual(MandateKey, response.MandateKey);
    }

    [TestMethod]
    public async Task SaysWhyTheDeliveryFailed()
    {
        var controller = CreateController();
        var jobId = await AddAttemptAsync(ProcessingState.Success, deliveryFailure: "the database went away");

        var result = await controller.GetSubmissionStatus(jobId, CancellationToken.None);

        var response = Assert.IsInstanceOfType<SubmissionResponse>(Assert.IsInstanceOfType<OkObjectResult>(result).Value);
        var message = response.Messages.SingleOrDefault(m => m.Step == "delivery");
        Assert.IsNotNull(message, "A failed delivery is the one thing no pipeline step reports, so the attempt has to.");
        Assert.AreEqual(SubmissionMessageSeverity.Error, message.Severity);
        Assert.AreEqual("the database went away", message.Text["en"]);
    }

    [TestMethod]
    [DataRow(0, DisplayName = "Heartbeat fresh")]
    [DataRow(4, DisplayName = "Heartbeat stale")]
    public async Task SaysThatNobodyMayDeliverAnAttemptWhoseStarterMayNot(int heartbeatMinutesAgo)
    {
        var controller = CreateController();
        var jobId = await AddAttemptAsync(ProcessingState.Success, heartbeatAgo: TimeSpan.FromMinutes(heartbeatMinutesAgo), permission: PermissionToDeliver.NotPermitted);

        var result = await controller.GetSubmissionStatus(jobId, CancellationToken.None);

        // The protocol keeps no failure for such a run, so the attempt reports what the creation answers for it.
        var response = Assert.IsInstanceOfType<SubmissionResponse>(Assert.IsInstanceOfType<OkObjectResult>(result).Value);
        Assert.AreEqual(SubmissionState.Failed, response.State);
        var message = Assert.ContainsSingle(response.Messages.Where(m => m.Step == "delivery"));
        Assert.AreEqual(SubmissionMessageSeverity.Error, message.Severity);
        Assert.AreEqual($"Job with id <{jobId}> cannot become a delivery: whoever started it may not deliver to its mandate, or the mandate takes no deliveries.", message.Text["en"]);
    }

    [TestMethod]
    public async Task DropsTheFailureOnceTheCallerCreatedTheDeliveryItself()
    {
        var controller = CreateController();
        var jobId = await AddAttemptAsync(ProcessingState.Success, delivered: true, deliveryFailure: "the database went away");

        var result = await controller.GetSubmissionStatus(jobId, CancellationToken.None);

        var response = Assert.IsInstanceOfType<SubmissionResponse>(Assert.IsInstanceOfType<OkObjectResult>(result).Value);
        Assert.IsFalse(response.Messages.Any(m => m.Step == "delivery"), "A delivery that exists contradicts its failure.");
    }

    [TestMethod]
    public async Task StaysDeliveredOnceItsDeliveryIsDeleted()
    {
        var controller = CreateController();
        var jobId = await AddAttemptAsync(ProcessingState.Success, delivered: true);
        var delivery = context.Deliveries.Single(d => d.JobId == jobId);
        delivery.Deleted = true;
        context.SaveChanges();

        var result = await controller.GetSubmissionStatus(jobId, CancellationToken.None);

        var response = Assert.IsInstanceOfType<SubmissionResponse>(Assert.IsInstanceOfType<OkObjectResult>(result).Value);
        Assert.AreEqual(SubmissionState.Delivered, response.State, "A delivery deleted later must not send the attempt back to processing.");
        Assert.AreEqual(delivery.Id, response.DeliveryId);
    }

    [TestMethod]
    [DataRow(StepState.Error, SubmissionMessageSeverity.Error, DisplayName = "Error")]
    [DataRow(StepState.Cancelled, SubmissionMessageSeverity.Error, DisplayName = "Cancelled")]
    [DataRow(StepState.Warning, SubmissionMessageSeverity.Warning, DisplayName = "Warning")]
    [DataRow(StepState.DeliveryRestriction, SubmissionMessageSeverity.Warning, DisplayName = "Delivery restricted")]
    [DataRow(StepState.Success, SubmissionMessageSeverity.Info, DisplayName = "Success")]
    public async Task ReportsWhatAStepSaidWithItsOwnSeverity(StepState stepState, SubmissionMessageSeverity expected)
    {
        var controller = CreateController(withUrlHelper: true);
        var jobId = await AddAttemptAsync(null, withStep: stepState);

        var result = await controller.GetSubmissionStatus(jobId, CancellationToken.None);

        var response = Assert.IsInstanceOfType<SubmissionResponse>(Assert.IsInstanceOfType<OkObjectResult>(result).Value);
        var messages = response.Messages.Where(m => m.Step == "validation").ToList();
        Assert.HasCount(2, messages, "A step reports its own status message and the condition that put it into this state.");
        Assert.IsTrue(messages.All(m => m.Severity == expected));

        var download = response.Downloads.Single();
        Assert.AreEqual("validation", download.Step);
        Assert.AreEqual("errorLog.log", download.Name, "The name is the one the step gave the file, not the one it is stored under.");
    }

    [TestMethod]
    public async Task DownloadKeepsItsOriginalNameFromTheProtocol()
    {
        var downloadStoreMock = new Mock<IDownloadFileStore>();
        downloadStoreMock.Setup(s => s.Exists(It.IsAny<Guid>(), "validation_errorLog.log")).Returns(true);
        downloadStoreMock.Setup(s => s.OpenFile(It.IsAny<Guid>(), "validation_errorLog.log")).Returns(new MemoryStream(Encoding.UTF8.GetBytes("log")));

        var controller = CreateController(downloadFileStore: downloadStoreMock.Object);
        var jobId = await AddAttemptAsync(ProcessingState.Success, deliveryFailure: "no delivery", withStep: StepState.Error);

        var result = await controller.GetDownload(jobId, "validation_errorLog.log", CancellationToken.None);

        var file = Assert.IsInstanceOfType<FileStreamResult>(result);
        Assert.AreEqual(
            "errorLog.log",
            file.FileDownloadName,
            "The storage name keeps two steps from colliding; what reaches the caller is the name the step gave the file.");
    }

    [TestMethod]
    public async Task CancelledDownloadLeavesNoFileOpen()
    {
        using var request = new CancellationTokenSource();
        var downloadStoreMock = new Mock<IDownloadFileStore>(MockBehavior.Strict);

        // Cancelled once the file is found, so the lookup of its download name fails.
        downloadStoreMock.Setup(s => s.Exists(It.IsAny<Guid>(), "validation_errorLog.log")).Callback(() => request.Cancel()).Returns(true);
        var controller = CreateController(downloadFileStore: downloadStoreMock.Object);
        var jobId = await AddAttemptAsync(ProcessingState.Success, deliveryFailure: "no delivery", withStep: StepState.Error);

        await Assert.ThrowsAsync<OperationCanceledException>(() => controller.GetDownload(jobId, "validation_errorLog.log", request.Token));

        downloadStoreMock.Verify(s => s.OpenFile(It.IsAny<Guid>(), It.IsAny<string>()), Times.Never, "A stream opened before the lookup would stay open.");
    }

    /// <summary>
    /// Starts the job of an attempt as the start does for a machine delivery: writes its start record, which the 202
    /// is answered from, and returns the job.
    /// </summary>
    private async Task<ProcessingJob> StartAttemptAsync(Guid jobId, Guid attemptUploadId, string? clientReference = null)
    {
        await AddAttemptAsync(terminalState: null, clientReference: clientReference, jobId: jobId, attemptUploadId: attemptUploadId, queued: false);
        return new(jobId, attemptUploadId, mandate.Id, DateTime.UtcNow)
        {
            MayDeliver = true,
            DeliveryIntent = new DeliveryIntent(supplier, MandateKey, new DeliveryFields(null, null, null, ClientReference: clientReference)),
        };
    }

    private async Task<Supplier> AddOtherSupplierAsync()
    {
        var other = new User { FullName = nameof(SubmissionControllerTest), AuthIdentifier = Guid.NewGuid().ToString() };
        context.Users.Add(other);
        await context.SaveChangesAsync();
        return Supplier.ForUser(other.Id);
    }

    /// <summary>
    /// Writes the run of an attempt into the protocol only, the in-memory job store knows nothing of it. Heartbeat and
    /// end come from the database clock; a null <paramref name="terminalState"/> is a run still going. A
    /// <paramref name="stepError"/> makes the step one that threw: it carries that error and no message. Without
    /// <paramref name="queued"/> the run has not passed its preflight.
    /// </summary>
    private async Task<Guid> AddAttemptAsync(
        ProcessingState? terminalState,
        bool delivered = false,
        string? deliveryFailure = null,
        Supplier? startedBy = null,
        string? mandateKey = MandateKey,
        TimeSpan? heartbeatAgo = null,
        string? clientReference = null,
        StepState? withStep = null,
        PermissionToDeliver permission = PermissionToDeliver.Permitted,
        string? stepError = null,
        RunOutcomeKind? runOutcome = null,
        string? failureReason = null,
        Guid? jobId = null,
        Guid? attemptUploadId = null,
        bool queued = true)
    {
        var starter = startedBy ?? supplier;
        var run = new Recording
        {
            JobId = jobId ?? Guid.NewGuid(),
            PipelineId = "pipe_a",
            Definition = "{}",
            AppVersion = "test",
            MandateId = mandate.Id,
            UserId = starter.UserId,
            MachineClientId = starter.MachineClientId,
            PermissionToDeliver = permission,
            SubmissionMandateKey = mandateKey,
            ClientReference = clientReference,
            DeliveryFailure = deliveryFailure,
            RunOutcome = runOutcome,
            FailureReason = failureReason,
            UploadId = attemptUploadId ?? uploadId,
            UploadStorageLocation = "https://storage.example.com/uploads",
            UploadInitiatedAt = DateTime.UtcNow,
            StartedAt = DateTime.UtcNow,
            QueuedAt = queued ? DateTime.UtcNow : null,
            PipelineDisplayName = TestHelpers.Localized("Pipeline"),
        };

        if (withStep is { } stepState)
        {
            var step = new RecordingStep
            {
                Order = 0,
                StepId = "validation",
                DisplayName = TestHelpers.Localized("Validation"),
                State = stepState,
                StartedAt = DateTime.UtcNow,
                StatusMessage = stepError is null ? TestHelpers.Localized("2 errors") : null,
                ConditionMessage = stepError is null ? TestHelpers.Localized("The validation was not successful.") : null,
                ErrorMessage = stepError,
            };
            step.Artifacts.Add(new RecordingArtifact { Kind = ArtifactKind.Download, OriginalFileName = "errorLog.log", PersistedFileName = "validation_errorLog.log" });
            run.Steps.Add(step);
        }

        context.Recordings.Add(run);
        if (delivered)
            context.Deliveries.Add(new Delivery { JobId = run.JobId, Mandate = mandate, DeliveredByUser = user });

        await context.SaveChangesAsync();

        var heartbeat = heartbeatAgo ?? TimeSpan.Zero;
        await context.Recordings
            .Where(r => r.Id == run.Id)
            .ExecuteUpdateAsync(setters =>
            {
                setters.SetProperty(r => r.HeartbeatAt, r => DateTime.UtcNow - heartbeat);
                if (terminalState is not null)
                    setters.SetProperty(r => r.TerminalState, terminalState).SetProperty(r => r.TerminalAt, r => DateTime.UtcNow - heartbeat);
            });
        return run.JobId;
    }

    private void SetupDirectMandate()
    {
        SetupMandateLookup();
        mandateServiceMock.Setup(m => m.GetDeliverabilityAsync(mandate, null)).ReturnsAsync(MandateDeliverability.Deliverable);
        mandateServiceMock.Setup(m => m.AcceptsFileExtensionAsync(mandate.Id, ".xtf")).ReturnsAsync(true);
    }

    private static void SetMultipartBody(
        SubmissionController controller,
        string mandateKey,
        (string FileName, string Content)[] files,
        (string Name, string Value)? fieldAfterTheFiles = null,
        (string Name, string Value)[]? fieldsBeforeTheFiles = null)
    {
        const string boundary = "geopilot-test-boundary";
        var builder = new StringBuilder();
        builder.Append(CultureInfo.InvariantCulture, $"--{boundary}\r\n");
        builder.Append("Content-Disposition: form-data; name=\"mandateKey\"\r\n\r\n");
        builder.Append(CultureInfo.InvariantCulture, $"{mandateKey}\r\n");

        foreach (var (name, value) in fieldsBeforeTheFiles ?? [])
        {
            builder.Append(CultureInfo.InvariantCulture, $"--{boundary}\r\n");
            builder.Append(CultureInfo.InvariantCulture, $"Content-Disposition: form-data; name=\"{name}\"\r\n\r\n");
            builder.Append(CultureInfo.InvariantCulture, $"{value}\r\n");
        }

        foreach (var (fileName, content) in files)
        {
            builder.Append(CultureInfo.InvariantCulture, $"--{boundary}\r\n");
            builder.Append(CultureInfo.InvariantCulture, $"Content-Disposition: form-data; name=\"files\"; filename=\"{fileName}\"\r\n");
            builder.Append("Content-Type: application/octet-stream\r\n\r\n");
            builder.Append(CultureInfo.InvariantCulture, $"{content}\r\n");
        }

        if (fieldAfterTheFiles is { } late)
        {
            builder.Append(CultureInfo.InvariantCulture, $"--{boundary}\r\n");
            builder.Append(CultureInfo.InvariantCulture, $"Content-Disposition: form-data; name=\"{late.Name}\"\r\n\r\n");
            builder.Append(CultureInfo.InvariantCulture, $"{late.Value}\r\n");
        }

        builder.Append(CultureInfo.InvariantCulture, $"--{boundary}--\r\n");

        var request = controller.ControllerContext.HttpContext.Request;
        request.ContentType = $"multipart/form-data; boundary={boundary}";
        request.Body = new MemoryStream(Encoding.UTF8.GetBytes(builder.ToString()));
    }

    private IUploadStorage CreateUploadStorage(UploadBackend backend)
        => backend == UploadBackend.Direct
            ? new DirectUploadStorage(Options.Create(new UploadDirectOptions { Directory = uploadRoot }), Mock.Of<ILogger<DirectUploadStorage>>())
            : Mock.Of<IUploadStorage>();

    /// <summary>
    /// The real sweep over the directory the controller writes to.
    /// </summary>
    private UploadCleanupService CreateCleanupService(IServiceScopeFactory scopeFactory)
        => new(
            CreateUploadStorage(UploadBackend.Direct),
            scopeFactory,
            Mock.Of<ILogger<UploadCleanupService>>(),
            Options.Create(new UploadOptions { CleanupAgeHours = 24, MaxFileSizeMB = 2048, UploadUrlExpiryMinutes = 60 }),
            Options.Create(new ProcessingOptions { JobTimeout = TimeSpan.FromMinutes(30) }));

    private async Task AssertLeftNeitherSessionNorFilesAsync(UploadStore store)
    {
        // By id, not by count: the sessions are shared with every other test in the database.
        var releasedUploadId = (Guid)orchestrationMock.Invocations.Single(i => i.Method.Name == nameof(IUploadOrchestrationService.ReleaseUploadAsync)).Arguments[0];
        Assert.IsNull(
            await store.GetUploadAsync(releasedUploadId),
            "The session of an attempt that never started would count against MaxActiveJobs until the sweep expires it.");
        Assert.IsEmpty(Directory.GetFiles(uploadRoot, "*", SearchOption.AllDirectories), "The files of a refused or failed attempt belong to nobody.");
    }

    private SubmissionRequest NewRequest(string? clientReference = null)
        => new() { MandateKey = MandateKey, UploadId = uploadId, ClientReference = clientReference };

    private void SetupMandateLookup(bool found = true)
        => mandateServiceMock
            .Setup(m => m.GetMandateByKeyAsync(MandateKey, supplier))
            .ReturnsAsync(found ? mandate : null);

    private void SetupDeliverability(MandateDeliverability deliverability)
        => mandateServiceMock
            .Setup(m => m.GetDeliverabilityAsync(mandate, uploadId))
            .ReturnsAsync(deliverability);

    private SubmissionController CreateController(
        UploadBackend backend = UploadBackend.Cloud,
        bool withUrlHelper = false,
        IUploadStore? uploadStore = null,
        IDownloadFileStore? downloadFileStore = null,
        int maxFilesPerJob = 12,
        int maxFileSizeMB = 2048,
        int maxActiveJobs = 25,
        int maxGlobalActiveSizeMB = 10240)
    {
        var storage = CreateUploadStorage(backend);
        var store = uploadStore ?? new UploadStore(context);

        // Stands in for the real release: deletes the files and forgets the session, so a test can tell that a
        // refused attempt left neither behind.
        orchestrationMock = new Mock<IUploadOrchestrationService>();
        orchestrationMock
            .Setup(o => o.ReleaseUploadAsync(It.IsAny<Guid>()))
            .Returns<Guid>(async id =>
            {
                await storage.DeletePrefixAsync($"uploads/{id}/");
                await store.RemoveUploadAsync(id);
            });

        var controller = new SubmissionController(
            Mock.Of<ILogger<SubmissionController>>(),
            context,
            mandateServiceMock.Object,
            processingServiceMock.Object,
            store,
            storage,
            orchestrationMock.Object,
            downloadFileStore ?? Mock.Of<IDownloadFileStore>(),
            Mock.Of<IContentTypeProvider>(),
            Options.Create(new UploadOptions
            {
                Backend = backend,
                MaxFilesPerJob = maxFilesPerJob,
                MaxFileSizeMB = maxFileSizeMB,
                MaxJobSizeMB = 10240,
                MaxActiveJobs = maxActiveJobs,
                MaxGlobalActiveSizeMB = maxGlobalActiveSizeMB,
            }),
            Options.Create(new ProcessingOptions { JobTimeout = TimeSpan.FromMinutes(5), JobRetention = TimeSpan.FromHours(1) }));

        controller.ControllerContext.HttpContext = new DefaultHttpContext { User = TestHelpers.CreateClaimsPrincipal(user) };

        if (withUrlHelper)
        {
            // Building the response needs absolute URLs, which need both the request and the URL helper.
            controller.ControllerContext.HttpContext.Request.Scheme = "https";
            controller.ControllerContext.HttpContext.Request.Host = new HostString("example.org");
            var urlHelper = new Mock<IUrlHelper>();
            urlHelper.Setup(u => u.RouteUrl(It.IsAny<UrlRouteContext>())).Returns("https://example.org/api/v1/submission/1");
            controller.Url = urlHelper.Object;
        }

        return controller;
    }

    /// <summary>
    /// A request body that runs the sweep when the reader asks for bytes at or beyond <c>sweepAt</c>, that is,
    /// once it has consumed everything before that offset.
    /// </summary>
    private sealed class SweepingBody : Stream
    {
        private readonly MemoryStream inner;
        private readonly long sweepAt;
        private readonly Func<Task> sweep;

        public SweepingBody(byte[] body, long sweepAt, Func<Task> sweep)
        {
            inner = new MemoryStream(body);
            this.sweepAt = sweepAt;
            this.sweep = sweep;
        }

        public bool HasSwept { get; private set; }

        public override bool CanRead => true;

        public override bool CanSeek => false;

        public override bool CanWrite => false;

        public override long Length => throw new NotSupportedException();

        public override long Position
        {
            get => throw new NotSupportedException();
            set => throw new NotSupportedException();
        }

        public override int Read(byte[] buffer, int offset, int count) => inner.Read(buffer, offset, count);

        public override Task<int> ReadAsync(byte[] buffer, int offset, int count, CancellationToken cancellationToken)
            => ReadAsync(buffer.AsMemory(offset, count), cancellationToken).AsTask();

        public override async ValueTask<int> ReadAsync(Memory<byte> buffer, CancellationToken cancellationToken = default)
        {
            if (!HasSwept && inner.Position >= sweepAt)
            {
                HasSwept = true;
                await sweep();
            }

            return await inner.ReadAsync(buffer, cancellationToken);
        }

        public override void Flush()
        {
        }

        public override long Seek(long offset, SeekOrigin origin) => throw new NotSupportedException();

        public override void SetLength(long value) => throw new NotSupportedException();

        public override void Write(byte[] buffer, int offset, int count) => throw new NotSupportedException();

        protected override void Dispose(bool disposing)
        {
            if (disposing)
                inner.Dispose();

            base.Dispose(disposing);
        }
    }
}
