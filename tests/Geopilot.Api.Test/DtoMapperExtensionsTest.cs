using Geopilot.Api.Models;
using Geopilot.Api.Processing;
using Geopilot.Pipeline;
using Geopilot.PipelineCore.Pipeline;
using Moq;

namespace Geopilot.Api;

[TestClass]
public class DtoMapperExtensionsTest
{
    private static readonly Func<Guid, string, Uri> BuildDownloadUrl =
        (id, file) => new Uri($"https://localhost/api/v2/processing/{id}/files/{file}");

    private static readonly Func<Guid, string, Uri> BuildVisualizationUrl =
        (id, file) => new Uri($"https://localhost/api/v2/processing/{id}/visualizations/{file}");

    [TestMethod]
    public void PreflightStepLeadsThePipelineSteps()
    {
        var job = BuildJob(ProcessingState.Pending, BuildPipeline(ProcessingState.Pending, "step_a", "step_b"));

        var response = job.ToResponse(BuildDownloadUrl, BuildVisualizationUrl);

        Assert.HasCount(3, response.Steps);
        Assert.AreEqual(DtoMapperExtensions.PreflightStepId, response.Steps[0].Id);
        Assert.AreEqual("step_a", response.Steps[1].Id);
        Assert.AreEqual("step_b", response.Steps[2].Id);
    }

    [TestMethod]
    public void PreflightStepIsLocalizedAndCarriesNoContent()
    {
        var job = BuildJob(ProcessingState.Pending, BuildPipeline(ProcessingState.Pending));

        var preflight = job.ToResponse(BuildDownloadUrl, BuildVisualizationUrl).Steps[0];

        Assert.AreEqual("Vorbereitung", preflight.Name["de"]);
        Assert.AreEqual("Preparation", preflight.Name["en"]);
        Assert.AreEqual("Préparation", preflight.Name["fr"]);
        Assert.AreEqual("Preparazione", preflight.Name["it"]);
        Assert.IsNull(preflight.StatusMessage);
        Assert.IsEmpty(preflight.Downloads);
        Assert.IsEmpty(preflight.Visualizations);
    }

    [TestMethod]
    [DataRow(ProcessingState.Pending, ProcessingState.Pending, StepState.Running)]
    [DataRow(ProcessingState.Running, ProcessingState.Running, StepState.Success)]
    [DataRow(ProcessingState.Success, ProcessingState.Success, StepState.Success)]
    [DataRow(ProcessingState.Warning, ProcessingState.Warning, StepState.Success)]
    [DataRow(ProcessingState.DeliveryRestriction, ProcessingState.DeliveryRestriction, StepState.Success)]
    [DataRow(ProcessingState.Cancelled, ProcessingState.Cancelled, StepState.Success)]
    [DataRow(ProcessingState.Failed, ProcessingState.Pending, StepState.Error)]
    [DataRow(ProcessingState.Failed, ProcessingState.Failed, StepState.Success)]
    public void PreflightStateReflectsJobLifecycle(ProcessingState jobState, ProcessingState pipelineState, StepState expected)
    {
        var job = BuildJob(jobState, BuildPipeline(pipelineState));

        var preflight = job.ToResponse(BuildDownloadUrl, BuildVisualizationUrl).Steps[0];

        Assert.AreEqual(expected, preflight.State);
    }

    [TestMethod]
    [DataRow(ProcessingState.Failed, false, false, StepState.Error, DisplayName = "Failed before any step started")]
    [DataRow(ProcessingState.Failed, true, true, StepState.Success, DisplayName = "Failed with a started step")]
    [DataRow(ProcessingState.Cancelled, false, false, StepState.Cancelled, DisplayName = "Cancelled in preflight")]
    [DataRow(ProcessingState.Cancelled, true, false, StepState.Success, DisplayName = "Cancelled in the queue")]
    public void PreflightStateOfAStatusFollowsTheProtocol(ProcessingState terminalState, bool queued, bool stepStarted, StepState expected)
    {
        // The protocol has no pipeline state: only a failure before any step started is the preflight's, and only a
        // run that reached the queue passed the preflight.
        var run = new Recording
        {
            JobId = Guid.NewGuid(),
            TerminalState = terminalState,
            QueuedAt = queued ? DateTime.UtcNow : null,
            Steps = [new RecordingStep { StepId = "step_a", State = stepStarted ? StepState.Error : StepState.Pending, StartedAt = stepStarted ? DateTime.UtcNow : null }],
        };

        var preflight = new ReportableRun(run, IsDead: false).ToStatusResponse(BuildDownloadUrl, BuildVisualizationUrl).Steps[0];

        Assert.AreEqual(expected, preflight.State);
        Assert.IsNull(preflight.FailureNotice, "The preflight's own text already names the job id.");
    }

    [TestMethod]
    public void ADeadProcessingWithoutAnEndIsCancelledWithAnUnknownOutcome()
    {
        var run = new Recording
        {
            JobId = Guid.NewGuid(),
            QueuedAt = DateTime.UtcNow,
            Steps =
            [
                new RecordingStep { Order = 0, StepId = "step_a", State = StepState.Success, StartedAt = DateTime.UtcNow },
                new RecordingStep { Order = 1, StepId = "step_b", State = StepState.Running, StartedAt = DateTime.UtcNow },
                new RecordingStep { Order = 2, StepId = "step_c", State = StepState.Pending },
            ],
        };

        var response = new ReportableRun(run, IsDead: true).ToStatusResponse(BuildDownloadUrl, BuildVisualizationUrl);

        Assert.AreEqual(ProcessingState.Cancelled, response.State);
        Assert.AreEqual(RunOutcomeKind.Unknown, response.RunOutcome);
        CollectionAssert.AreEqual(
            new[] { StepState.Success, StepState.Success, StepState.Cancelled, StepState.Pending },
            response.Steps.Select(s => s.State).ToArray(),
            "No instance carries the running step on; the preparation passed, as the run reached the queue.");
        Assert.IsNotNull(response.FailureNotice);
        foreach (var language in new[] { "de", "en", "fr", "it" })
        {
            var text = response.FailureNotice[language];
            Assert.IsNotNull(text, $"Missing failure notice for <{language}>.");
            Assert.Contains(run.JobId.ToString(), text, $"The failure notice for <{language}> must name the job id.");
        }
    }

    [TestMethod]
    [DataRow(RunOutcomeKind.Completed, ProcessingState.Success, false)]
    [DataRow(RunOutcomeKind.TimedOut, ProcessingState.Failed, false)]
    [DataRow(RunOutcomeKind.ShutDown, ProcessingState.Cancelled, false)]
    [DataRow(RunOutcomeKind.Crashed, ProcessingState.Failed, false)]
    [DataRow(RunOutcomeKind.Interrupted, ProcessingState.Cancelled, false)]
    [DataRow(null, ProcessingState.Success, false, DisplayName = "Run from before the run outcome")]
    [DataRow(RunOutcomeKind.Completed, ProcessingState.Success, true, DisplayName = "Dead attempt after a deliverable run")]
    public void AProcessingWithAnEndKeepsIt(RunOutcomeKind? runOutcome, ProcessingState terminalState, bool isDead)
    {
        var run = new Recording { JobId = Guid.NewGuid(), QueuedAt = DateTime.UtcNow, TerminalState = terminalState, RunOutcome = runOutcome };

        var response = new ReportableRun(run, isDead).ToStatusResponse(BuildDownloadUrl, BuildVisualizationUrl);

        Assert.AreEqual(terminalState, response.State);
        Assert.AreEqual(runOutcome, response.RunOutcome);
    }

    [TestMethod]
    [DataRow(StepState.Error, false, "Could not reach /srv/geopilot/upload.", true, DisplayName = "Threw")]
    [DataRow(StepState.Error, false, null, true, DisplayName = "Fail condition without a message")]
    [DataRow(StepState.Error, true, null, false, DisplayName = "Fail condition with a message")]
    [DataRow(StepState.Success, false, null, false)]
    [DataRow(StepState.Warning, false, null, false)]
    [DataRow(StepState.DeliveryRestriction, false, null, false)]
    [DataRow(StepState.Skipped, false, null, false)]
    [DataRow(StepState.Cancelled, false, null, false, DisplayName = "Cancelled by the timeout or a shutdown")]
    [DataRow(StepState.Running, false, null, false)]
    [DataRow(StepState.Pending, false, null, false)]
    public void FailureNoticeOfAStep(StepState state, bool withConditionMessage, string? errorMessage, bool expectsNotice)
    {
        var statusMessage = TestHelpers.Localized("2 errors");
        var conditionMessage = withConditionMessage ? TestHelpers.Localized("The validation was not successful.") : null;
        var job = BuildJob(ProcessingState.Failed, BuildPipeline(ProcessingState.Failed, [BuildStep("step_a", state, statusMessage, conditionMessage, errorMessage)]));
        var run = new Recording
        {
            JobId = job.Id,
            TerminalState = ProcessingState.Failed,
            Steps = [new RecordingStep { StepId = "step_a", State = state, StatusMessage = statusMessage, ConditionMessage = conditionMessage, ErrorMessage = errorMessage }],
        };

        var fromJob = job.ToResponse(BuildDownloadUrl, BuildVisualizationUrl).Steps[1];
        var fromProtocol = new ReportableRun(run, IsDead: false).ToStatusResponse(BuildDownloadUrl, BuildVisualizationUrl).Steps[1];

        foreach (var step in new[] { fromJob, fromProtocol })
        {
            Assert.AreEqual(statusMessage, step.StatusMessage, "A failure notice comes beside the status message, not in its place.");
            if (!expectsNotice)
            {
                Assert.IsNull(step.FailureNotice);
                continue;
            }

            Assert.IsNotNull(step.FailureNotice);
            foreach (var language in new[] { "de", "en", "fr", "it" })
            {
                var text = step.FailureNotice[language];
                Assert.IsNotNull(text, $"Missing failure notice for <{language}>.");
                Assert.Contains(job.Id.ToString(), text, $"The failure notice for <{language}> must name the job id.");
                Assert.DoesNotContain("/srv/geopilot", text, "The text of an exception stays in the protocol.");
            }
        }
    }

    [TestMethod]
    [DataRow(RunOutcomeKind.Crashed, ProcessingState.Failed, "A technical error occurred")]
    [DataRow(RunOutcomeKind.Interrupted, ProcessingState.Cancelled, "A technical error occurred")]
    [DataRow(RunOutcomeKind.TimedOut, ProcessingState.Cancelled, "The processing exceeded the maximum duration")]
    [DataRow(RunOutcomeKind.ShutDown, ProcessingState.Cancelled, "The processing was cancelled due to maintenance work")]
    [DataRow(RunOutcomeKind.Completed, ProcessingState.Failed, null, DisplayName = "Completed: the steps report the result")]
    [DataRow(null, ProcessingState.Failed, null, DisplayName = "No run outcome: a failed preflight or a run from before the update")]
    public void FailureNoticeOfAJob(RunOutcomeKind? runOutcome, ProcessingState terminalState, string? expectedStart)
    {
        var run = new Recording
        {
            JobId = Guid.NewGuid(),
            TerminalState = terminalState,
            RunOutcome = runOutcome,
            FailureReason = "Could not create /srv/geopilot/assets/staging.",
            Steps = [new RecordingStep { StepId = "step_a", State = StepState.Success, StartedAt = DateTime.UtcNow }],
        };

        var notice = new ReportableRun(run, IsDead: false).ToStatusResponse(BuildDownloadUrl, BuildVisualizationUrl).FailureNotice;

        if (expectedStart is null)
        {
            Assert.IsNull(notice);
            return;
        }

        Assert.IsNotNull(notice);
        Assert.StartsWith(expectedStart, notice["en"] ?? string.Empty, "The notice names the reason.");
        foreach (var language in new[] { "de", "en", "fr", "it" })
        {
            var text = notice[language];
            Assert.IsNotNull(text, $"Missing failure notice for <{language}>.");
            Assert.Contains(run.JobId.ToString(), text, $"The failure notice for <{language}> must name the job id.");
            Assert.DoesNotContain("/srv/geopilot", text, "The text of an exception stays in the protocol.");
        }
    }

    [TestMethod]
    [DataRow(ProcessingState.Pending, ProcessingState.Pending, "Pending", "Running,Pending")]
    [DataRow(ProcessingState.Running, ProcessingState.Pending, "Pending,Pending", "Running,Pending,Pending")]
    [DataRow(ProcessingState.Running, ProcessingState.Running, "Running,Pending", "Success,Running,Pending")]
    [DataRow(ProcessingState.Running, ProcessingState.Running, "Success,Pending", "Success,Running,Pending")]
    [DataRow(ProcessingState.Running, ProcessingState.Running, "Success,Skipped,Pending", "Success,Success,Running,Pending")]
    [DataRow(ProcessingState.Running, ProcessingState.Running, "Success,Skipped,Running", "Success,Success,Skipped,Running")]
    [DataRow(ProcessingState.Running, ProcessingState.Running, "Skipped,Pending", "Success,Running,Pending")]
    [DataRow(ProcessingState.Running, ProcessingState.Success, "Success,Success", "Success,Success,Running")]
    [DataRow(ProcessingState.Running, ProcessingState.Success, "Success,Skipped", "Success,Success,Running")]
    [DataRow(ProcessingState.Success, ProcessingState.Success, "Success,Success", "Success,Success,Success")]
    [DataRow(ProcessingState.Success, ProcessingState.Success, "Success,Skipped", "Success,Success,Skipped")]
    [DataRow(ProcessingState.Failed, ProcessingState.Failed, "Error,Pending", "Success,Error,Pending")]
    public void FinishedStepIsReportedRunningUntilItsSuccessorStarts(ProcessingState jobState, ProcessingState pipelineState, string stepStates, string expectedStates)
    {
        var states = stepStates.Split(',').Select(Enum.Parse<StepState>).ToArray();
        var stepIds = states.Select((_, index) => $"step_{index}").ToArray();
        var job = BuildJob(jobState, BuildPipeline(pipelineState, stepIds, states));

        var response = job.ToResponse(BuildDownloadUrl, BuildVisualizationUrl);
        var reported = response.WithRunningStepWhileJobRuns().Steps.Select(step => step.State.ToString());

        Assert.AreEqual(expectedStates, string.Join(',', reported));
        Assert.AreEqual(stepStates, string.Join(',', response.Steps.Skip(1).Select(step => step.State.ToString())), "The plain mapping reports the actual step states, which the machine delivery derives its message severity from.");
    }

    [TestMethod]
    public void PreflightStepIsReportedEvenWithoutAPipeline()
    {
        var pending = BuildJob(ProcessingState.Pending, pipeline: null);
        var failed = BuildJob(ProcessingState.Failed, pipeline: null);

        var pendingResponse = pending.ToResponse(BuildDownloadUrl, BuildVisualizationUrl);
        var failedResponse = failed.ToResponse(BuildDownloadUrl, BuildVisualizationUrl);

        Assert.HasCount(1, pendingResponse.Steps);
        Assert.AreEqual(StepState.Running, pendingResponse.Steps[0].State);
        Assert.HasCount(1, failedResponse.Steps);
        Assert.AreEqual(StepState.Error, failedResponse.Steps[0].State);
    }

    [TestMethod]
    public void PreflightFailureStatusMessageIsLocalizedAndContainsTheJobId()
    {
        var job = BuildJob(ProcessingState.Failed, BuildPipeline(ProcessingState.Pending));

        var preflight = job.ToResponse(BuildDownloadUrl, BuildVisualizationUrl).Steps[0];

        Assert.AreEqual(StepState.Error, preflight.State);
        var statusMessage = preflight.StatusMessage;
        Assert.IsNotNull(statusMessage);
        foreach (var language in new[] { "de", "en", "fr", "it" })
        {
            var text = statusMessage[language];
            Assert.IsNotNull(text, $"Missing preflight failure message for <{language}>.");
            Assert.IsTrue(
                text.Contains(job.Id.ToString(), StringComparison.Ordinal),
                $"Preflight failure message for <{language}> must contain the job id.");
        }

        Assert.IsNull(preflight.FailureNotice, "The preflight's own text already names the job id.");
    }

    [TestMethod]
    public void PreflightCarriesNoStatusMessageWhenThePipelineFailed()
    {
        var job = BuildJob(ProcessingState.Failed, BuildPipeline(ProcessingState.Failed));

        var preflight = job.ToResponse(BuildDownloadUrl, BuildVisualizationUrl).Steps[0];

        Assert.AreEqual(StepState.Success, preflight.State);
        Assert.IsNull(preflight.StatusMessage);
    }

    private static ProcessingJob BuildJob(ProcessingState state, IPipeline? pipeline) =>
        new(Guid.NewGuid(), Guid.NewGuid(), 1, DateTime.Now) { Pipeline = pipeline, State = state };

    private static IPipeline BuildPipeline(ProcessingState state, params string[] stepIds) =>
        BuildPipeline(state, stepIds, stepIds.Select(_ => StepState.Pending).ToArray());

    private static IPipeline BuildPipeline(ProcessingState state, string[] stepIds, StepState[] stepStates) =>
        BuildPipeline(state, stepIds.Zip(stepStates, (id, stepState) => BuildStep(id, stepState)).ToList());

    private static IPipeline BuildPipeline(ProcessingState state, List<IPipelineStep> steps)
    {
        var pipelineMock = new Mock<IPipeline>();
        pipelineMock.SetupGet(p => p.DisplayName).Returns(LocalizedText.Empty);
        pipelineMock.SetupGet(p => p.State).Returns(state);
        pipelineMock.SetupGet(p => p.Steps).Returns(steps);
        return pipelineMock.Object;
    }

    private static IPipelineStep BuildStep(string id, StepState state, LocalizedText? statusMessage = null, LocalizedText? conditionMessage = null, string? errorMessage = null)
    {
        var stepMock = new Mock<IPipelineStep>();
        stepMock.SetupGet(s => s.Id).Returns(id);
        stepMock.SetupGet(s => s.DisplayName).Returns(LocalizedText.Empty);
        stepMock.SetupGet(s => s.State).Returns(state);
        stepMock.SetupGet(s => s.StatusMessage).Returns(statusMessage);
        stepMock.SetupGet(s => s.ConditionMessage).Returns(conditionMessage);
        stepMock.SetupGet(s => s.ErrorMessage).Returns(errorMessage);
        stepMock.SetupGet(s => s.Downloads).Returns(new List<PersistedFile>());
        stepMock.SetupGet(s => s.DeliveryFiles).Returns(new List<PersistedFile>());
        stepMock.SetupGet(s => s.Visualizations).Returns(new List<StepVisualization>());
        return stepMock.Object;
    }
}
