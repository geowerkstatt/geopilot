using Asp.Versioning;
using Geopilot.Api.Contracts;
using Geopilot.Api.Exceptions;
using Geopilot.Api.FileAccess;
using Geopilot.Api.Models;
using Geopilot.Api.Processing;
using Geopilot.Api.Services;
using Geopilot.Pipeline;
using Geopilot.PipelineCore.Pipeline;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Mvc;
using Microsoft.AspNetCore.Mvc.Routing;
using Microsoft.AspNetCore.Routing;
using Microsoft.AspNetCore.StaticFiles;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Options;
using Moq;
using System.Security.Claims;
using System.Text.Json;

namespace Geopilot.Api.Controllers;

[TestClass]
public sealed class ProcessingControllerTest
{
    private Context context;
    private Mock<ILogger<ProcessingController>> loggerMock;
    private Mock<IProcessingService> validationServiceMock;
    private Mock<IDownloadFileStore> downloadFileStoreMock;
    private Mock<IVisualizationFileStore> visualizationFileStoreMock;
    private Mock<IContentTypeProvider> contentTypeProviderMock;
    private ProcessingController controller;

    private static readonly TimeSpan JobRetention = TimeSpan.FromHours(1);
    private static readonly LocalizedText PipelineName = TestHelpers.Localized("pipeline");

    [TestInitialize]
    public void Initialize()
    {
        context = AssemblyInitialize.DbFixture.GetTestContext();
        loggerMock = new Mock<ILogger<ProcessingController>>();
        validationServiceMock = new Mock<IProcessingService>(MockBehavior.Strict);
        downloadFileStoreMock = new Mock<IDownloadFileStore>(MockBehavior.Strict);
        visualizationFileStoreMock = new Mock<IVisualizationFileStore>(MockBehavior.Strict);
        contentTypeProviderMock = new Mock<IContentTypeProvider>(MockBehavior.Strict);

        controller = new ProcessingController(
            loggerMock.Object,
            validationServiceMock.Object,
            downloadFileStoreMock.Object,
            visualizationFileStoreMock.Object,
            contentTypeProviderMock.Object,
            context,
            Options.Create(new ProcessingOptions { JobTimeout = TimeSpan.FromMinutes(5), JobRetention = JobRetention }));

        var urlHelperMock = new Mock<IUrlHelper>();
        urlHelperMock
            .Setup(u => u.RouteUrl(It.IsAny<UrlRouteContext>()))
            .Returns((UrlRouteContext c) =>
            {
                var values = new RouteValueDictionary(c.Values);
                var segment = c.RouteName == nameof(ProcessingController.Download) ? "files" : "visualizations";
                return $"https://geopilot.test/api/v2/processing/{values["jobId"]}/{segment}/{values["file"]}";
            });
        controller.Url = urlHelperMock.Object;
        controller.ControllerContext = new ControllerContext { HttpContext = new DefaultHttpContext() };
    }

    [TestCleanup]
    public void Cleanup()
    {
        loggerMock.VerifyAll();
        validationServiceMock.VerifyAll();
        downloadFileStoreMock.VerifyAll();
        visualizationFileStoreMock.VerifyAll();
        contentTypeProviderMock.VerifyAll();
        context.Dispose();
    }

    [TestMethod]
    public async Task StatusOfAPendingRun()
    {
        var run = await AddRunAsync(heartbeatAgo: TimeSpan.Zero);

        var response = await GetStatusAsync(run.JobId);

        Assert.AreEqual(run.JobId, response.JobId);
        Assert.AreEqual(run.MandateId, response.MandateId);
        Assert.AreEqual(ProcessingState.Pending, response.State);
        Assert.IsNull(response.RunOutcome, "A job without a terminal state has no run outcome yet.");
        Assert.HasCount(1, response.Steps);
        Assert.AreEqual(DtoMapperExtensions.PreflightStepId, response.Steps[0].Id);
        Assert.AreEqual(StepState.Running, response.Steps[0].State);
    }

    [TestMethod]
    public async Task StatusOfARunTheShutdownCancelled()
    {
        // Only the protocol knows the run, as on the instance that answers after a restart.
        var run = await AddRunAsync(queued: true, terminalState: ProcessingState.Cancelled, runOutcome: RunOutcomeKind.ShutDown, steps: ["validation"], stepState: StepState.Cancelled);

        var response = await GetStatusAsync(run.JobId);

        Assert.AreEqual(ProcessingState.Cancelled, response.State);
        Assert.AreEqual(RunOutcomeKind.ShutDown, response.RunOutcome);
        Assert.AreEqual(StepState.Success, response.Steps[0].State, "The run reached the queue, so it passed the preparation.");
    }

    [TestMethod]
    public async Task PreflightOfARunTheShutdownCancelledBeforeTheQueue()
    {
        var run = await AddRunAsync(terminalState: ProcessingState.Cancelled, runOutcome: RunOutcomeKind.ShutDown);

        var response = await GetStatusAsync(run.JobId);

        Assert.AreEqual(RunOutcomeKind.ShutDown, response.RunOutcome);
        Assert.AreEqual(StepState.Cancelled, response.Steps[0].State);
    }

    [TestMethod]
    public async Task StatusOfARunWaitingForAProcessingSlot()
    {
        var run = await AddRunAsync(heartbeatAgo: TimeSpan.Zero, queued: true, steps: ["validation"], stepState: StepState.Pending);

        var response = await GetStatusAsync(run.JobId);

        Assert.AreEqual(ProcessingState.Running, response.State, "A queued job is running while it waits for a slot.");
        Assert.AreEqual(StepState.Running, response.Steps[0].State, "The preparation shows running until the first step starts.");
        Assert.AreEqual(StepState.Pending, response.Steps[1].State);
    }

    [TestMethod]
    public async Task StatusOfARunningRun()
    {
        var run = await AddRunAsync(heartbeatAgo: TimeSpan.Zero, queued: true, steps: ["validation"]);

        var response = await GetStatusAsync(run.JobId);

        Assert.AreEqual(ProcessingState.Running, response.State);
        Assert.AreEqual(StepState.Success, response.Steps[0].State, "The preparation is over once a step has started.");
        Assert.AreEqual("validation", response.Steps[1].Id);
        Assert.AreEqual(PipelineName, response.PipelineName);
    }

    [TestMethod]
    public async Task StatusOfARunWhosePreflightFailed()
    {
        var run = await AddRunAsync(terminalState: ProcessingState.Failed);

        var response = await GetStatusAsync(run.JobId);

        Assert.AreEqual(ProcessingState.Failed, response.State);
        Assert.AreEqual(StepState.Error, response.Steps[0].State);
        Assert.Contains(run.JobId.ToString(), response.Steps[0].StatusMessage!["en"]);
    }

    [TestMethod]
    public async Task StatusOfAFinishedRun()
    {
        var run = await AddRunAsync(terminalState: ProcessingState.Success, queued: true, steps: ["validation"]);
        var step = run.Steps.Single();
        step.Artifacts.Add(new RecordingArtifact { Kind = ArtifactKind.Download, OriginalFileName = "log.txt", PersistedFileName = "p1.txt" });
        step.Artifacts.Add(new RecordingArtifact { Kind = ArtifactKind.Delivery, OriginalFileName = "data.xtf", PersistedFileName = "p2.xtf" });
        step.Artifacts.Add(new RecordingArtifact { Kind = ArtifactKind.Visualization, OriginalFileName = "map.json", PersistedFileName = "p3.json" });
        await context.SaveChangesAsync();

        var response = await GetStatusAsync(run.JobId);

        Assert.AreEqual(ProcessingState.Success, response.State);
        Assert.AreEqual(StepState.Success, response.Steps[0].State);
        var result = response.Steps[1];
        Assert.AreEqual(StepState.Success, result.State);
        Assert.AreEqual("log.txt", result.Downloads.Single().OriginalFileName);
        Assert.EndsWith($"/{run.JobId}/files/p1.txt", result.Downloads.Single().Url.ToString());
        Assert.AreEqual("p2.xtf", result.Deliveries.Single());
        Assert.AreEqual("map.json", result.Visualizations.Single().OriginalFileName);
        Assert.EndsWith($"/{run.JobId}/visualizations/p3.json", result.Visualizations.Single().Url.ToString());
    }

    [TestMethod]
    public async Task StatusOfARunWhoseStepThrew()
    {
        var run = await AddRunAsync(terminalState: ProcessingState.Failed, queued: true, steps: ["validation"], stepState: StepState.Error);
        run.Steps.Single().ErrorMessage = "The process <Validator> threw an exception. Could not find /srv/geopilot/jobs/upload.xtf.";
        await context.SaveChangesAsync();

        var response = await GetStatusAsync(run.JobId);

        var step = response.Steps[1];
        Assert.AreEqual(StepState.Error, step.State);
        Assert.AreEqual($"An error occurred in this step. Please contact support. Reference for support: {run.JobId}.", step.FailureNotice?["en"]);
        Assert.DoesNotContain("/srv/geopilot", JsonSerializer.Serialize(response), "The text of an exception stays in the protocol.");
    }

    [TestMethod]
    public async Task StatusOfARunThatCrashedAfterItsSteps()
    {
        // The steps succeeded, then staging the delivery files threw.
        var run = await AddRunAsync(terminalState: ProcessingState.Failed, queued: true, steps: ["validation"], stepState: StepState.Success, runOutcome: RunOutcomeKind.Crashed, failureReason: "Could not create /srv/geopilot/assets/staging.");

        var response = await GetStatusAsync(run.JobId);

        Assert.AreEqual(ProcessingState.Failed, response.State);
        Assert.AreEqual($"A technical error occurred during the processing. Please contact support. Reference for support: {run.JobId}.", response.FailureNotice?["en"]);
        Assert.IsNull(response.Steps[1].FailureNotice, "The step itself succeeded.");
        Assert.DoesNotContain("/srv/geopilot", JsonSerializer.Serialize(response), "The text of an exception stays in the protocol.");
    }

    [TestMethod]
    public async Task StatusOfADeadRun()
    {
        var run = await AddRunAsync(heartbeatAgo: TimeSpan.FromMinutes(10), queued: true, steps: ["validation"], stepState: StepState.Running);

        var response = await GetStatusAsync(run.JobId);

        Assert.AreEqual(ProcessingState.Cancelled, response.State);
        Assert.AreEqual(RunOutcomeKind.Unknown, response.RunOutcome);
        Assert.AreEqual(StepState.Success, response.Steps[0].State, "The run reached the queue, so it passed the preparation.");
        Assert.AreEqual(StepState.Cancelled, response.Steps[1].State, "No instance carries the running step on.");
        Assert.AreEqual(
            $"Die Verarbeitung wurde unterbrochen, ihr Ergebnis ist unbekannt. Bitte versuchen Sie es erneut. Geschieht das wieder, wenden Sie sich an den Support. Referenz für den Support: {run.JobId}.",
            response.FailureNotice?["de"]);
    }

    [TestMethod]
    public async Task StatusOfADeadRunThatNeverQueued()
    {
        var run = await AddRunAsync(heartbeatAgo: TimeSpan.FromMinutes(10));

        var response = await GetStatusAsync(run.JobId);

        Assert.AreEqual(ProcessingState.Cancelled, response.State);
        Assert.AreEqual(RunOutcomeKind.Unknown, response.RunOutcome);
        Assert.AreEqual(StepState.Cancelled, response.Steps[0].State, "The run died in the preparation.");
    }

    [TestMethod]
    public async Task StatusOfADeadRunAfterTheRetentionIsNotFound()
    {
        var run = await AddRunAsync(heartbeatAgo: JobRetention + TimeSpan.FromMinutes(1), queued: true);

        var response = await controller.GetStatus(run.JobId, CancellationToken.None) as ObjectResult;

        Assert.AreEqual(StatusCodes.Status404NotFound, response?.StatusCode);
        Assert.AreEqual($"No job information available for job id <{run.JobId}>", ((ProblemDetails)response!.Value!).Detail);
    }

    [TestMethod]
    public async Task StatusOfADeadAttemptAfterADeliverableRun()
    {
        // The instance died between the end of the run and the delivery.
        var run = await AddRunAsync(
            heartbeatAgo: TimeSpan.FromMinutes(10),
            queued: true,
            terminalState: ProcessingState.Success,
            steps: ["validation"],
            runOutcome: RunOutcomeKind.Completed,
            submissionMandateKey: "KEY",
            permission: PermissionToDeliver.Permitted);

        var response = await GetStatusAsync(run.JobId);

        Assert.AreEqual(ProcessingState.Success, response.State);
        Assert.AreEqual(RunOutcomeKind.Completed, response.RunOutcome);
        Assert.IsNull(response.FailureNotice);
    }

    [TestMethod]
    public async Task StatusAfterTheRetentionIsNotFound()
    {
        var run = await AddRunAsync(terminalState: ProcessingState.Success, terminalAgo: JobRetention + TimeSpan.FromMinutes(1));

        var response = await controller.GetStatus(run.JobId, CancellationToken.None) as ObjectResult;

        Assert.AreEqual(StatusCodes.Status404NotFound, response?.StatusCode);
    }

    [TestMethod]
    public async Task StatusOfARunFromBeforeTheUpdate()
    {
        var run = await AddRunAsync(terminalState: ProcessingState.Success, withDisplayName: false);

        var response = await GetStatusAsync(run.JobId);

        Assert.AreEqual(LocalizedText.Empty, response.PipelineName);
        Assert.IsNull(response.RunOutcome, "The protocol did not keep the run outcome yet.");
    }

    [TestMethod]
    public async Task StatusForAnUnknownRunIsNotFound()
    {
        var response = await controller.GetStatus(Guid.NewGuid(), CancellationToken.None) as ObjectResult;

        Assert.AreEqual(StatusCodes.Status404NotFound, response?.StatusCode);
    }

    [TestMethod]
    public async Task DownloadKeepsItsOriginalNameFromTheProtocol()
    {
        var run = await AddRunAsync(terminalState: ProcessingState.Success, queued: true, steps: ["validation"]);
        run.Steps.Single().Artifacts.Add(new RecordingArtifact { Kind = ArtifactKind.Download, OriginalFileName = "validation.log", PersistedFileName = "abc123.log" });
        await context.SaveChangesAsync();
        var persistedName = "abc123.log";

        downloadFileStoreMock.Setup(x => x.Exists(run.JobId, persistedName)).Returns(true);
        downloadFileStoreMock.Setup(x => x.OpenFile(run.JobId, persistedName)).Returns(Stream.Null);

        var contentType = "text/plain";
        contentTypeProviderMock.Setup(x => x.TryGetContentType(persistedName, out contentType)).Returns(true);

        var response = await controller.Download(run.JobId, persistedName, CancellationToken.None) as FileStreamResult;

        Assert.IsInstanceOfType<FileStreamResult>(response);
        Assert.AreEqual("text/plain", response!.ContentType);
        Assert.AreEqual("validation.log", response.FileDownloadName);
    }

    [TestMethod]
    public async Task DownloadFallsBackToPersistedNameWhenTheProtocolKnowsNoSuchDownload()
    {
        var run = await AddRunAsync(terminalState: ProcessingState.Success);
        var persistedName = "abc123.log";
        SetupDownload(run.JobId, persistedName);

        var response = await controller.Download(run.JobId, persistedName, CancellationToken.None);

        Assert.AreEqual(persistedName, Assert.IsInstanceOfType<FileStreamResult>(response).FileDownloadName);
    }

    [TestMethod]
    public async Task DownloadMissingLog()
    {
        var run = await AddRunAsync(terminalState: ProcessingState.Success);
        var fileName = "missing-logfile.log";

        downloadFileStoreMock.Setup(x => x.Exists(run.JobId, fileName)).Returns(false);

        var response = await controller.Download(run.JobId, fileName, CancellationToken.None);

        AssertNotFound(response, $"No file <missing-logfile.log> found for job id <{run.JobId}>");
    }

    [TestMethod]
    public async Task DownloadOfARunTheProtocolDoesNotKnowIsNotFound()
    {
        // Every run is in the protocol from its start, so files without one have no starter to check.
        var jobId = Guid.NewGuid();

        var response = await controller.Download(jobId, "abc123.log", CancellationToken.None);

        AssertNotFound(response, $"No file <abc123.log> found for job id <{jobId}>");
    }

    [TestMethod]
    public async Task CancelledDownloadLeavesNoFileOpen()
    {
        var run = await AddRunAsync(terminalState: ProcessingState.Success);

        // The first lookup fails with the cancelled request.
        await Assert.ThrowsAsync<OperationCanceledException>(() => controller.Download(run.JobId, "abc123.log", new CancellationToken(canceled: true)));

        downloadFileStoreMock.Verify(x => x.OpenFile(It.IsAny<Guid>(), It.IsAny<string>()), Times.Never, "A stream opened before the lookup would stay open.");
    }

    /// <summary>Who asks for the results of a run that a person started.</summary>
    public enum Asker
    {
        Starter,
        Administrator,
        OtherPerson,
        OtherClient,
        Anonymous,
    }

    [TestMethod]
    [DataRow(Asker.Starter)]
    [DataRow(Asker.Administrator)]
    public async Task StatusOfARunWithAStarterGoesToItsStarterAndAdministrators(Asker asker)
    {
        var run = await AddRunStartedByAPersonAsync(asker);

        var response = await controller.GetStatus(run.JobId, CancellationToken.None);

        Assert.IsInstanceOfType<OkObjectResult>(response);
    }

    [TestMethod]
    [DataRow(Asker.OtherPerson)]
    [DataRow(Asker.OtherClient)]
    [DataRow(Asker.Anonymous)]
    public async Task StatusOfARunWithAStarterIsUnknownToEverybodyElse(Asker asker)
    {
        var run = await AddRunStartedByAPersonAsync(asker);

        var response = await controller.GetStatus(run.JobId, CancellationToken.None);

        AssertNotFound(response, $"No job information available for job id <{run.JobId}>");
    }

    [TestMethod]
    public async Task StatusOfARunAClientStartedGoesToThatClient()
    {
        var client = context.AddClientIn();
        var run = await AddRunAsync(terminalState: ProcessingState.Success, starter: Supplier.ForClient(client.Id));
        controller.ControllerContext.HttpContext.User = TestHelpers.CreateClaimsPrincipal(client);

        var response = await controller.GetStatus(run.JobId, CancellationToken.None);

        Assert.IsInstanceOfType<OkObjectResult>(response);
    }

    [TestMethod]
    [DataRow(Asker.Starter)]
    [DataRow(Asker.Administrator)]
    public async Task DownloadOfARunWithAStarterGoesToItsStarterAndAdministrators(Asker asker)
    {
        var run = await AddRunStartedByAPersonAsync(asker);
        SetupDownload(run.JobId, "abc123.log");

        var response = await controller.Download(run.JobId, "abc123.log", CancellationToken.None);

        Assert.IsInstanceOfType<FileStreamResult>(response);
    }

    [TestMethod]
    [DataRow(Asker.OtherPerson)]
    [DataRow(Asker.OtherClient)]
    [DataRow(Asker.Anonymous)]
    public async Task DownloadOfARunWithAStarterIsUnknownToEverybodyElse(Asker asker)
    {
        // Nothing set up on the strict file store: whoever may not see the run learns nothing of its files either.
        var run = await AddRunStartedByAPersonAsync(asker);

        var response = await controller.Download(run.JobId, "abc123.log", CancellationToken.None);

        AssertNotFound(response, $"No file <abc123.log> found for job id <{run.JobId}>");
    }

    [TestMethod]
    public async Task VisualizationOfARunWithoutAStarterGoesToAnybodyWithItsId()
    {
        var run = await AddRunAsync(terminalState: ProcessingState.Success);
        SetupVisualization(run.JobId, "errors.json");

        var response = await controller.GetVisualization(run.JobId, "errors.json", CancellationToken.None);

        Assert.IsInstanceOfType<FileStreamResult>(response);
    }

    [TestMethod]
    [DataRow(Asker.Starter)]
    [DataRow(Asker.Administrator)]
    public async Task VisualizationOfARunWithAStarterGoesToItsStarterAndAdministrators(Asker asker)
    {
        var run = await AddRunStartedByAPersonAsync(asker);
        SetupVisualization(run.JobId, "errors.json");

        var response = await controller.GetVisualization(run.JobId, "errors.json", CancellationToken.None);

        Assert.IsInstanceOfType<FileStreamResult>(response);
    }

    [TestMethod]
    [DataRow(Asker.OtherPerson)]
    [DataRow(Asker.OtherClient)]
    [DataRow(Asker.Anonymous)]
    public async Task VisualizationOfARunWithAStarterIsUnknownToEverybodyElse(Asker asker)
    {
        var run = await AddRunStartedByAPersonAsync(asker);

        var response = await controller.GetVisualization(run.JobId, "errors.json", CancellationToken.None);

        AssertNotFound(response, $"No visualization config <errors.json> found for job id <{run.JobId}>");
    }

    /// <summary>
    /// Adds a finished run that a person started and signs the <paramref name="asker"/> in to ask for it.
    /// </summary>
    private async Task<Recording> AddRunStartedByAPersonAsync(Asker asker)
    {
        var starter = context.AddUserIn();
        var run = await AddRunAsync(terminalState: ProcessingState.Success, starter: Supplier.ForUser(starter.Id));
        controller.ControllerContext.HttpContext.User = asker switch
        {
            Asker.Starter => TestHelpers.CreateClaimsPrincipal(starter),
            Asker.Administrator => TestHelpers.CreateClaimsPrincipal(AddAdministrator()),
            Asker.OtherPerson => TestHelpers.CreateClaimsPrincipal(context.AddUserIn()),
            Asker.OtherClient => TestHelpers.CreateClaimsPrincipal(context.AddClientIn()),
            _ => new ClaimsPrincipal(new ClaimsIdentity()),
        };
        return run;
    }

    private User AddAdministrator()
    {
        var administrator = context.AddUserIn();
        administrator.IsAdmin = true;
        context.SaveChanges();
        return administrator;
    }

    private void SetupDownload(Guid jobId, string persistedName)
    {
        downloadFileStoreMock.Setup(x => x.Exists(jobId, persistedName)).Returns(true);
        downloadFileStoreMock.Setup(x => x.OpenFile(jobId, persistedName)).Returns(Stream.Null);
        var contentType = "text/plain";
        contentTypeProviderMock.Setup(x => x.TryGetContentType(persistedName, out contentType)).Returns(true);
    }

    private void SetupVisualization(Guid jobId, string file)
    {
        visualizationFileStoreMock.Setup(x => x.Exists(jobId, file)).Returns(true);
        visualizationFileStoreMock.Setup(x => x.OpenFile(jobId, file)).Returns(Stream.Null);
    }

    private static void AssertNotFound(IActionResult response, string detail)
    {
        var objectResult = Assert.IsInstanceOfType<ObjectResult>(response);
        Assert.AreEqual(StatusCodes.Status404NotFound, objectResult.StatusCode);
        Assert.AreEqual(detail, Assert.IsInstanceOfType<ProblemDetails>(objectResult.Value).Detail, "The answer must be that for an unknown job.");
    }

    [TestMethod]
    public async Task StartJobAsyncSuccess()
    {
        // Arrange
        var uploadId = Guid.NewGuid();

        var (user, mandate) = context.AddMandateWithUserOrganisation(
            new Mandate { Name = TestHelpers.Localized(nameof(StartJobAsyncSuccess)) });
        controller.SetupTestUser(user);

        var startJobRequest = new StartJobRequest { UploadId = uploadId, MandateId = mandate.Id };

        var processingJob = await StartedJobAsync(mandate, uploadId);
        var jobId = processingJob.Id;

        validationServiceMock.Setup(x => x.StartJobAsync(uploadId, mandate.Id, Supplier.ForUser(user.Id), null, It.IsAny<IReadOnlyDictionary<string, StartInputAnswerRequest>>())).ReturnsAsync(processingJob);

        // Act
        var response = await controller.StartJobAsync(startJobRequest, CancellationToken.None) as AcceptedAtActionResult;
        var jobResponse = response?.Value as ProcessingJobResponse;

        // Assert
        Assert.IsInstanceOfType<AcceptedAtActionResult>(response);
        Assert.AreEqual(StatusCodes.Status202Accepted, response!.StatusCode);
        Assert.AreEqual(nameof(ProcessingController.GetStatus), response.ActionName);
        Assert.IsNotNull(response.RouteValues);
        Assert.AreEqual(jobId, response.RouteValues["jobId"]);
        Assert.IsInstanceOfType<ProcessingJobResponse>(jobResponse);
        Assert.AreEqual(jobId, jobResponse!.JobId);
        Assert.AreEqual(mandate.Id, jobResponse.MandateId);
        Assert.AreEqual(ProcessingState.Pending, jobResponse.State);

        validationServiceMock.Verify(x => x.StartJobAsync(uploadId, mandate.Id, Supplier.ForUser(user.Id), null, It.IsAny<IReadOnlyDictionary<string, StartInputAnswerRequest>>()), Times.Once);
    }

    [TestMethod]
    [DataRow(true)]
    [DataRow(false)]
    public async Task StartJobAsyncPassesTheAnswersToTheStartInputsOn(bool withAnswers)
    {
        var uploadId = Guid.NewGuid();
        var (user, mandate) = context.AddMandateWithUserOrganisation(
            new Mandate { Name = TestHelpers.Localized(nameof(StartJobAsyncPassesTheAnswersToTheStartInputsOn)) });
        controller.SetupTestUser(user);
        var processingJob = await StartedJobAsync(mandate, uploadId);

        // Without answers in the request the start gets none, not null, which the lifecycle refuses.
        var answers = new Dictionary<string, StartInputAnswerRequest> { ["previous_state"] = new(AssetId: 42) };
        var expected = withAnswers ? answers : new Dictionary<string, StartInputAnswerRequest>();
        validationServiceMock
            .Setup(x => x.StartJobAsync(uploadId, mandate.Id, Supplier.ForUser(user.Id), null, It.Is<IReadOnlyDictionary<string, StartInputAnswerRequest>>(given => given != null && given.SequenceEqual(expected))))
            .ReturnsAsync(processingJob);

        var request = new StartJobRequest { UploadId = uploadId, MandateId = mandate.Id, StartInputs = withAnswers ? answers : null };
        var response = await controller.StartJobAsync(request, CancellationToken.None);

        Assert.IsInstanceOfType<AcceptedAtActionResult>(response, "The strict mock matches only the answers of the request.");
    }

    [TestMethod]
    public async Task StartJobAsyncAnswersWithTheStateOfTheJobWhenItsStartRecordCannotBeRead()
    {
        var uploadId = Guid.NewGuid();
        var (user, mandate) = context.AddMandateWithUserOrganisation(
            new Mandate { Name = TestHelpers.Localized(nameof(StartJobAsyncAnswersWithTheStateOfTheJobWhenItsStartRecordCannotBeRead)) });
        controller.SetupTestUser(user);

        // The protocol has no start record, as when reading it fails right after the start.
        var processingJob = new ProcessingJob(Guid.NewGuid(), uploadId, mandate.Id, DateTime.UtcNow) { State = ProcessingState.Failed };
        validationServiceMock.Setup(x => x.StartJobAsync(uploadId, mandate.Id, Supplier.ForUser(user.Id), null, It.IsAny<IReadOnlyDictionary<string, StartInputAnswerRequest>>())).ReturnsAsync(processingJob);

        var response = await controller.StartJobAsync(new StartJobRequest { UploadId = uploadId, MandateId = mandate.Id }, CancellationToken.None);

        var accepted = Assert.IsInstanceOfType<AcceptedAtActionResult>(response, "The job runs regardless, so its client still gets its id.");
        var jobResponse = Assert.IsInstanceOfType<ProcessingJobResponse>(accepted.Value);
        Assert.AreEqual(processingJob.Id, jobResponse.JobId);
        Assert.AreEqual(ProcessingState.Failed, jobResponse.State);
        Assert.IsEmpty(jobResponse.Steps);
    }

    [TestMethod]
    [DataRow(true, DisplayName = "StartJobAsyncWithPublicMandateAsUser")]
    [DataRow(false, DisplayName = "StartJobAsyncWithPublicMandateAsUnauthenticated")]
    public async Task StartJobAsyncWithPublicMandate(bool loggedIn)
    {
        // Arrange
        var uploadId = Guid.NewGuid();

        var publicMandate = context.Add(new Mandate
        {
            Name = TestHelpers.Localized(nameof(StartJobAsyncWithPublicMandate)),
            IsPublic = true,
        });

        if (loggedIn)
        {
            var user = context.Users.Add(new User { AuthIdentifier = Guid.NewGuid().ToString() });
            controller.SetupTestUser(user.Entity);
        }

        context.SaveChanges();

        var startJobRequest = new StartJobRequest { UploadId = uploadId, MandateId = publicMandate.Entity.Id };

        var processingJob = await StartedJobAsync(publicMandate.Entity, uploadId);

        validationServiceMock.Setup(x => x.StartJobAsync(uploadId, publicMandate.Entity.Id, It.IsAny<Supplier?>(), null, It.IsAny<IReadOnlyDictionary<string, StartInputAnswerRequest>>())).ReturnsAsync(processingJob);

        // Act
        var response = await controller.StartJobAsync(startJobRequest, CancellationToken.None) as AcceptedAtActionResult;

        // Assert
        Assert.IsInstanceOfType<AcceptedAtActionResult>(response);
        Assert.AreEqual(StatusCodes.Status202Accepted, response!.StatusCode);
    }

    [TestMethod]
    public async Task StartJobAsyncWithATokenNobodyKnowsStartsAnonymously()
    {
        // A valid token whose subject is neither a user nor a registered machine client: a person before the
        // first sign-in through the web created a user, or a machine nobody registered. This endpoint is open
        // to everyone, so such a caller processes like one without a token, and the run records nobody.
        var uploadId = Guid.NewGuid();
        var publicMandate = context.Add(new Mandate
        {
            Name = TestHelpers.Localized(nameof(StartJobAsyncWithATokenNobodyKnowsStartsAnonymously)),
            IsPublic = true,
        });
        context.SaveChanges();
        controller.SetupTestUser(new User { AuthIdentifier = Guid.NewGuid().ToString(), Email = "nobody@example.com", FullName = "Nobody Known" });

        var startJobRequest = new StartJobRequest { UploadId = uploadId, MandateId = publicMandate.Entity.Id };
        var processingJob = await StartedJobAsync(publicMandate.Entity, uploadId);
        validationServiceMock.Setup(x => x.StartJobAsync(uploadId, publicMandate.Entity.Id, null, null, It.IsAny<IReadOnlyDictionary<string, StartInputAnswerRequest>>())).ReturnsAsync(processingJob);

        var response = await controller.StartJobAsync(startJobRequest, CancellationToken.None) as AcceptedAtActionResult;

        Assert.IsInstanceOfType<AcceptedAtActionResult>(response, "An unknown subject is no error of the request; the caller is treated as anonymous.");
        validationServiceMock.Verify(x => x.StartJobAsync(uploadId, publicMandate.Entity.Id, null, null, It.IsAny<IReadOnlyDictionary<string, StartInputAnswerRequest>>()), Times.Once);
    }

    [TestMethod]
    [DataRow(MachineClientState.Active, DisplayName = "StartJobAsyncWithAnActiveClientStartsAsThatClient")]
    [DataRow(MachineClientState.Inactive, DisplayName = "StartJobAsyncWithADeactivatedClientStartsAnonymously")]
    public async Task StartJobAsyncResolvesAMachineClientByItsState(MachineClientState state)
    {
        // Deactivating a client is how an administrator revokes it, and this endpoint is open to everyone,
        // so the revocation has to hold here as well: a deactivated client processes like a caller without a
        // token and therefore no longer reaches the mandates of its organisations.
        var uploadId = Guid.NewGuid();
        var mandate = context.Add(new Mandate
        {
            Name = TestHelpers.Localized(nameof(StartJobAsyncResolvesAMachineClientByItsState)),
            IsPublic = true,
        });
        var client = context.MachineClients.Add(new MachineClient
        {
            AuthIdentifier = Guid.NewGuid().ToString(),
            Name = "SILENTHARBOR",
            State = state,
        });
        context.SaveChanges();
        controller.SetupTestUser(new User { AuthIdentifier = client.Entity.AuthIdentifier });

        var expectedSupplier = state == MachineClientState.Active ? Supplier.ForClient(client.Entity.Id) : null;
        var processingJob = await StartedJobAsync(mandate.Entity, uploadId);
        validationServiceMock.Setup(x => x.StartJobAsync(uploadId, mandate.Entity.Id, expectedSupplier, null, It.IsAny<IReadOnlyDictionary<string, StartInputAnswerRequest>>())).ReturnsAsync(processingJob);

        var response = await controller.StartJobAsync(new StartJobRequest { UploadId = uploadId, MandateId = mandate.Entity.Id }, CancellationToken.None);

        Assert.IsInstanceOfType<AcceptedAtActionResult>(response);
        validationServiceMock.Verify(x => x.StartJobAsync(uploadId, mandate.Entity.Id, expectedSupplier, null, It.IsAny<IReadOnlyDictionary<string, StartInputAnswerRequest>>()), Times.Once);
    }

    [TestMethod]
    [DataRow(UserState.Active, DisplayName = "StartJobAsyncWithAnActiveUserStartsAsThatUser")]
    [DataRow(UserState.Inactive, DisplayName = "StartJobAsyncWithADeactivatedUserStartsAnonymously")]
    public async Task StartJobAsyncResolvesAUserByItsState(UserState state)
    {
        // Like a deactivated client, a deactivated person processes like a caller without a token.
        var uploadId = Guid.NewGuid();
        var mandate = context.Add(new Mandate
        {
            Name = TestHelpers.Localized(nameof(StartJobAsyncResolvesAUserByItsState)),
            IsPublic = true,
        });
        var user = context.Users.Add(new User { AuthIdentifier = Guid.NewGuid().ToString(), Email = "deactivated@example.com", FullName = "QUIETLANTERN", State = state });
        context.SaveChanges();
        controller.SetupTestUser(user.Entity);

        var expectedSupplier = state == UserState.Active ? Supplier.ForUser(user.Entity.Id) : null;
        var processingJob = await StartedJobAsync(mandate.Entity, uploadId);
        validationServiceMock.Setup(x => x.StartJobAsync(uploadId, mandate.Entity.Id, expectedSupplier, null, It.IsAny<IReadOnlyDictionary<string, StartInputAnswerRequest>>())).ReturnsAsync(processingJob);

        var response = await controller.StartJobAsync(new StartJobRequest { UploadId = uploadId, MandateId = mandate.Entity.Id }, CancellationToken.None);

        Assert.IsInstanceOfType<AcceptedAtActionResult>(response);
        validationServiceMock.Verify(x => x.StartJobAsync(uploadId, mandate.Entity.Id, expectedSupplier, null, It.IsAny<IReadOnlyDictionary<string, StartInputAnswerRequest>>()), Times.Once);
    }

    [TestMethod]
    public async Task StartJobAsyncReturns404ForUnknownUpload()
    {
        // Arrange
        var startJobRequest = new StartJobRequest { UploadId = Guid.NewGuid(), MandateId = 42 };

        validationServiceMock.Setup(x => x.StartJobAsync(startJobRequest.UploadId, startJobRequest.MandateId, null, null, It.IsAny<IReadOnlyDictionary<string, StartInputAnswerRequest>>()))
            .ThrowsAsync(new ArgumentException($"Upload with id <{startJobRequest.UploadId}> not found."));

        // Act
        var response = await controller.StartJobAsync(startJobRequest, CancellationToken.None) as ObjectResult;

        // Assert
        Assert.IsInstanceOfType<ObjectResult>(response);
        Assert.AreEqual(StatusCodes.Status404NotFound, response!.StatusCode);
        Assert.AreEqual($"Upload with id <{startJobRequest.UploadId}> not found.", ((ProblemDetails)response.Value!).Detail);

        validationServiceMock.Verify(x => x.StartJobAsync(startJobRequest.UploadId, startJobRequest.MandateId, null, null, It.IsAny<IReadOnlyDictionary<string, StartInputAnswerRequest>>()), Times.Once);
    }

    [TestMethod]
    public async Task StartJobAsyncReturns400ForInvalidOperationException()
    {
        // Arrange
        var (user, mandate) = context.AddMandateWithUserOrganisation(
            new Mandate { Name = TestHelpers.Localized(nameof(StartJobAsyncReturns400ForInvalidOperationException)) });

        var startJobRequest = new StartJobRequest { UploadId = Guid.NewGuid(), MandateId = mandate.Id };

        controller.SetupTestUser(user);

        validationServiceMock.Setup(x => x.StartJobAsync(startJobRequest.UploadId, mandate.Id, It.IsAny<Supplier>(), null, It.IsAny<IReadOnlyDictionary<string, StartInputAnswerRequest>>()))
            .ThrowsAsync(new InvalidOperationException("User not authorized for mandate"));

        // Act
        var response = await controller.StartJobAsync(startJobRequest, CancellationToken.None) as ObjectResult;

        // Assert
        Assert.IsInstanceOfType<ObjectResult>(response);
        Assert.AreEqual(StatusCodes.Status400BadRequest, response!.StatusCode);
        Assert.AreEqual("User not authorized for mandate", ((ProblemDetails)response.Value!).Detail);
    }

    [TestMethod]
    public async Task StartJobAsyncReturns409WhileAJobForTheUploadIsActive()
    {
        var startJobRequest = new StartJobRequest { UploadId = Guid.NewGuid(), MandateId = 42 };
        var exception = new JobAlreadyActiveException(startJobRequest.UploadId);

        validationServiceMock.Setup(x => x.StartJobAsync(startJobRequest.UploadId, startJobRequest.MandateId, null, null, It.IsAny<IReadOnlyDictionary<string, StartInputAnswerRequest>>()))
            .ThrowsAsync(exception);

        var response = await controller.StartJobAsync(startJobRequest, CancellationToken.None) as ObjectResult;

        Assert.IsInstanceOfType<ObjectResult>(response);
        Assert.AreEqual(StatusCodes.Status409Conflict, response!.StatusCode);
        Assert.AreEqual(exception.Message, ((ProblemDetails)response.Value!).Detail);
    }

    [TestMethod]
    public async Task StartJobAsyncReturns500ForUnexpectedException()
    {
        // Arrange
        var startJobRequest = new StartJobRequest { UploadId = Guid.NewGuid(), MandateId = 42 };

#pragma warning disable CA2201 // Do not raise reserved exception types
        validationServiceMock.Setup(x => x.StartJobAsync(startJobRequest.UploadId, startJobRequest.MandateId, null, null, It.IsAny<IReadOnlyDictionary<string, StartInputAnswerRequest>>()))
            .ThrowsAsync(new Exception());
#pragma warning restore CA2201 // Do not raise reserved exception types

        // Act
        var response = await controller.StartJobAsync(startJobRequest, CancellationToken.None) as ObjectResult;

        // Assert
        Assert.IsInstanceOfType<ObjectResult>(response);
        Assert.AreEqual(StatusCodes.Status500InternalServerError, response!.StatusCode);
        Assert.AreEqual("An unexpected error occured.", ((ProblemDetails)response.Value!).Detail);
    }

    [TestMethod]
    public async Task StartJobAsyncWithNonPublicMandateAsUnauthenticated()
    {
        // Arrange
        var nonPublicMandate = context.Add(new Mandate
        {
            Name = TestHelpers.Localized(nameof(StartJobAsyncWithNonPublicMandateAsUnauthenticated)),
            IsPublic = false,
        });

        context.SaveChanges();

        var startJobRequest = new StartJobRequest { UploadId = Guid.NewGuid(), MandateId = nonPublicMandate.Entity.Id };

        validationServiceMock.Setup(x => x.StartJobAsync(startJobRequest.UploadId, nonPublicMandate.Entity.Id, null, null, It.IsAny<IReadOnlyDictionary<string, StartInputAnswerRequest>>()))
            .ThrowsAsync(new InvalidOperationException("User not authorized for mandate"));

        // Act
        var response = await controller.StartJobAsync(startJobRequest, CancellationToken.None) as ObjectResult;

        // Assert
        Assert.IsInstanceOfType<ObjectResult>(response);
        Assert.AreEqual(StatusCodes.Status400BadRequest, response!.StatusCode);
    }

    [TestMethod]
    public async Task StartJobAsyncWithMandateThrowsForUnauthorizedUser()
    {
        // Arrange
        var (user, mandate) = context.AddMandateWithUserOrganisation();
        mandate.Organisations.Clear(); // Remove organisation link to simulate unauthorized user
        context.SaveChanges();

        var startJobRequest = new StartJobRequest { UploadId = Guid.NewGuid(), MandateId = mandate.Id };

        controller.SetupTestUser(user);
        validationServiceMock.Setup(x => x.StartJobAsync(startJobRequest.UploadId, mandate.Id, It.IsAny<Supplier>(), null, It.IsAny<IReadOnlyDictionary<string, StartInputAnswerRequest>>()))
            .ThrowsAsync(new InvalidOperationException("The user is not authorized to start the job with the specified mandate."));

        // Act
        var response = await controller.StartJobAsync(startJobRequest, CancellationToken.None) as ObjectResult;

        // Assert
        Assert.IsInstanceOfType<ObjectResult>(response);
        Assert.AreEqual(StatusCodes.Status400BadRequest, response!.StatusCode);
        Assert.AreEqual("The user is not authorized to start the job with the specified mandate.", ((ProblemDetails)response.Value!).Detail);
    }

    [TestMethod]
    public async Task StartJobAsyncAcceptsAJobWhosePipelineCouldNotBeCreatedAsFailed()
    {
        var mandate = context.Add(new Mandate { Name = TestHelpers.Localized(nameof(StartJobAsyncAcceptsAJobWhosePipelineCouldNotBeCreatedAsFailed)), IsPublic = true }).Entity;

        // As the start records a pipeline that could not be created: failed with Crashed and the cause, without steps.
        var run = await AddRunAsync(
            terminalState: ProcessingState.Failed,
            runOutcome: RunOutcomeKind.Crashed,
            failureReason: "The pipeline <pipe_a> could not be created: Access to /srv/geopilot/pipelines is denied.",
            mandate: mandate);
        var startJobRequest = new StartJobRequest { UploadId = run.UploadId, MandateId = mandate.Id };
        validationServiceMock.Setup(x => x.StartJobAsync(run.UploadId, mandate.Id, null, null, It.IsAny<IReadOnlyDictionary<string, StartInputAnswerRequest>>()))
            .ReturnsAsync(new ProcessingJob(run.JobId, run.UploadId, mandate.Id, DateTime.Now) { State = ProcessingState.Failed });

        var response = await controller.StartJobAsync(startJobRequest, CancellationToken.None) as AcceptedAtActionResult;

        Assert.IsNotNull(response, "The processing failed, not the start.");
        var jobResponse = (ProcessingJobResponse)response.Value!;
        Assert.AreEqual(run.JobId, jobResponse.JobId);
        Assert.AreEqual(ProcessingState.Failed, jobResponse.State);
        Assert.AreEqual(RunOutcomeKind.Crashed, jobResponse.RunOutcome);
        Assert.IsNotNull(jobResponse.FailureNotice);
        Assert.AreEqual(StepState.Cancelled, Assert.ContainsSingle(jobResponse.Steps).State, "A failed preflight would blame the files.");
        Assert.DoesNotContain("/srv/geopilot", JsonSerializer.Serialize(jobResponse), "The text of an exception stays in the protocol.");
        Assert.AreEqual(JsonSerializer.Serialize(await GetStatusAsync(run.JobId)), JsonSerializer.Serialize(jobResponse), "The start answers like the status.");
    }

    private async Task<ProcessingJobResponse> GetStatusAsync(Guid jobId)
    {
        var result = await controller.GetStatus(jobId, CancellationToken.None) as OkObjectResult;
        Assert.IsNotNull(result);
        return (ProcessingJobResponse)result.Value!;
    }

    // The job a start returns, with the start record it writes before it returns: the 202 is answered from that record.
    private async Task<ProcessingJob> StartedJobAsync(Mandate mandate, Guid uploadId)
    {
        var run = await AddRunAsync(steps: ["step_a"], stepState: StepState.Pending, mandate: mandate);
        return new ProcessingJob(run.JobId, uploadId, mandate.Id, DateTime.Now);
    }

    // Writes a run into the protocol only, the in-memory job store knows nothing of it. Its steps have started, unless
    // they are Pending. Heartbeat and end come from the database clock. Without a mandate it gets one of its own.
    private async Task<Recording> AddRunAsync(
        TimeSpan? heartbeatAgo = null,
        bool queued = false,
        ProcessingState? terminalState = null,
        TimeSpan? terminalAgo = null,
        bool withDisplayName = true,
        string[]? steps = null,
        StepState? stepState = null,
        RunOutcomeKind? runOutcome = null,
        string? failureReason = null,
        string? submissionMandateKey = null,
        PermissionToDeliver? permission = null,
        Mandate? mandate = null,
        Supplier? starter = null)
    {
        if (mandate is null)
        {
            mandate = new Mandate { Name = TestHelpers.Localized(nameof(ProcessingControllerTest)), FileTypes = [".xtf"], PipelineId = "pipe_a" };
            context.Mandates.Add(mandate);
        }

        var run = new Recording
        {
            JobId = Guid.NewGuid(),
            PipelineId = "pipe_a",
            Definition = "{}",
            AppVersion = "test",
            Mandate = mandate,
            UploadId = Guid.NewGuid(),
            UploadStorageLocation = "https://storage.example.com/uploads",
            UploadInitiatedAt = DateTime.UtcNow,
            StartedAt = DateTime.UtcNow,
            QueuedAt = queued ? DateTime.UtcNow : null,
            PipelineDisplayName = withDisplayName ? PipelineName : null,
            RunOutcome = runOutcome,
            FailureReason = failureReason,
            SubmissionMandateKey = submissionMandateKey,
            PermissionToDeliver = permission,
            UserId = starter?.UserId,
            MachineClientId = starter?.MachineClientId,
        };
        var order = 0;
        var state = stepState ?? (terminalState is null ? StepState.Running : StepState.Success);
        foreach (var stepId in steps ?? [])
        {
            run.Steps.Add(new RecordingStep
            {
                Order = order++,
                StepId = stepId,
                DisplayName = TestHelpers.Localized(stepId),
                State = state,
                StartedAt = state == StepState.Pending ? null : DateTime.UtcNow,
            });
        }

        context.Recordings.Add(run);
        await context.SaveChangesAsync();

        var heartbeat = heartbeatAgo ?? TimeSpan.Zero;
        var terminalSince = terminalAgo ?? TimeSpan.Zero;
        await context.Recordings
            .Where(r => r.Id == run.Id)
            .ExecuteUpdateAsync(setters =>
            {
                setters.SetProperty(r => r.HeartbeatAt, r => DateTime.UtcNow - heartbeat);
                if (terminalState is not null)
                    setters.SetProperty(r => r.TerminalState, terminalState).SetProperty(r => r.TerminalAt, r => DateTime.UtcNow - terminalSince);
            });
        return run;
    }
}
