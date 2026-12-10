using Geopilot.Api.Contracts;
using Geopilot.Api.Models;
using Geopilot.Api.Processing;
using Geopilot.Pipeline;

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
        var response = StatusOf(StartedRun("step_a", "step_b"));

        Assert.HasCount(3, response.Steps);
        Assert.AreEqual(DtoMapperExtensions.PreflightStepId, response.Steps[0].Id);
        Assert.AreEqual("step_a", response.Steps[1].Id);
        Assert.AreEqual("step_b", response.Steps[2].Id);
    }

    [TestMethod]
    public void PreflightStepIsLocalizedAndCarriesNoContent()
    {
        var preflight = StatusOf(StartedRun()).Steps[0];

        Assert.AreEqual("Vorbereitung", preflight.Name["de"]);
        Assert.AreEqual("Preparation", preflight.Name["en"]);
        Assert.AreEqual("Préparation", preflight.Name["fr"]);
        Assert.AreEqual("Preparazione", preflight.Name["it"]);
        Assert.IsNull(preflight.StatusMessage);
        Assert.IsEmpty(preflight.Downloads);
        Assert.IsEmpty(preflight.Visualizations);
    }

    [TestMethod]
    [DataRow(null, null, false, false, StepState.Running, DisplayName = "In preflight")]
    [DataRow(ProcessingState.Failed, null, false, false, StepState.Error, DisplayName = "Failed in preflight")]
    [DataRow(ProcessingState.Failed, RunOutcomeKind.Completed, true, true, StepState.Success, DisplayName = "Failed with a started step")]
    [DataRow(ProcessingState.Failed, RunOutcomeKind.Crashed, false, false, StepState.Cancelled, DisplayName = "Failed because its pipeline could not be created")]
    [DataRow(ProcessingState.Failed, RunOutcomeKind.Crashed, true, false, StepState.Success, DisplayName = "Crashed before its first step")]
    [DataRow(ProcessingState.Cancelled, RunOutcomeKind.Interrupted, false, false, StepState.Cancelled, DisplayName = "Cancelled in preflight")]
    [DataRow(ProcessingState.Cancelled, RunOutcomeKind.ShutDown, true, false, StepState.Success, DisplayName = "Cancelled in the queue")]
    public void PreflightStateOfAStatusFollowsTheProtocol(ProcessingState? terminalState, RunOutcomeKind? runOutcome, bool queued, bool stepStarted, StepState expected)
    {
        // The protocol has no pipeline state: only a failure without a run outcome before any step started is the
        // preflight's, and only a run that reached the queue passed the preflight.
        var run = new Recording
        {
            JobId = Guid.NewGuid(),
            TerminalState = terminalState,
            RunOutcome = runOutcome,
            QueuedAt = queued ? DateTime.UtcNow : null,
            Steps = [new RecordingStep { StepId = "step_a", State = stepStarted ? StepState.Error : StepState.Pending, StartedAt = stepStarted ? DateTime.UtcNow : null }],
        };

        var preflight = StatusOf(run).Steps[0];

        Assert.AreEqual(expected, preflight.State);
        Assert.IsNull(preflight.FailureNotice, "The preflight's own text already names the job id.");
    }

    [TestMethod]
    public void APipelineThatCouldNotBeCreatedFailsTheProcessingNotThePreflight()
    {
        // As the start records it: without steps, and ended before the queue.
        var run = new Recording
        {
            JobId = Guid.NewGuid(),
            TerminalState = ProcessingState.Failed,
            RunOutcome = RunOutcomeKind.Crashed,
            FailureReason = "The pipeline <pipe_a> could not be created: Access to the path is denied.",
        };

        var response = StatusOf(run);

        Assert.AreEqual(ProcessingState.Failed, response.State);
        Assert.AreEqual(RunOutcomeKind.Crashed, response.RunOutcome);
        Assert.IsNotNull(response.FailureNotice, "The supplier learns of a technical error.");
        Assert.HasCount(1, response.Steps);
        Assert.AreEqual(StepState.Cancelled, response.Steps[0].State);
        Assert.IsNull(response.Steps[0].StatusMessage, "The text of a failed preflight would blame the files of the supplier.");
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
        var run = new Recording
        {
            JobId = Guid.NewGuid(),
            TerminalState = ProcessingState.Failed,
            Steps = [new RecordingStep { StepId = "step_a", State = state, StatusMessage = statusMessage, ConditionMessage = conditionMessage, ErrorMessage = errorMessage }],
        };

        var step = StatusOf(run).Steps[1];

        Assert.AreEqual(statusMessage, step.StatusMessage, "A failure notice comes beside the status message, not in its place.");
        if (!expectsNotice)
        {
            Assert.IsNull(step.FailureNotice);
            return;
        }

        Assert.IsNotNull(step.FailureNotice);
        foreach (var language in new[] { "de", "en", "fr", "it" })
        {
            var text = step.FailureNotice[language];
            Assert.IsNotNull(text, $"Missing failure notice for <{language}>.");
            Assert.Contains(run.JobId.ToString(), text, $"The failure notice for <{language}> must name the job id.");
            Assert.DoesNotContain("/srv/geopilot", text, "The text of an exception stays in the protocol.");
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
    [DataRow(ProcessingState.Pending, "Pending", "Running,Pending")]
    [DataRow(ProcessingState.Running, "Pending,Pending", "Running,Pending,Pending")]
    [DataRow(ProcessingState.Running, "Running,Pending", "Success,Running,Pending")]
    [DataRow(ProcessingState.Running, "Success,Pending", "Success,Running,Pending")]
    [DataRow(ProcessingState.Running, "Success,Skipped,Pending", "Success,Success,Running,Pending")]
    [DataRow(ProcessingState.Running, "Success,Skipped,Running", "Success,Success,Skipped,Running")]
    [DataRow(ProcessingState.Running, "Skipped,Pending", "Success,Running,Pending")]
    [DataRow(ProcessingState.Running, "Success,Success", "Success,Success,Running")]
    [DataRow(ProcessingState.Running, "Success,Skipped", "Success,Success,Running")]
    [DataRow(ProcessingState.Success, "Success,Success", "Success,Success,Success")]
    [DataRow(ProcessingState.Success, "Success,Skipped", "Success,Success,Skipped")]
    [DataRow(ProcessingState.Failed, "Error,Pending", "Success,Error,Pending")]
    public void FinishedStepIsReportedRunningUntilItsSuccessorStarts(ProcessingState state, string stepStates, string expectedStates)
    {
        var states = stepStates.Split(',').Select(Enum.Parse<StepState>).ToArray();

        // A pending run is in its preflight, any other reached the queue.
        var run = new Recording
        {
            JobId = Guid.NewGuid(),
            TerminalState = state is ProcessingState.Pending or ProcessingState.Running ? null : state,
            QueuedAt = state == ProcessingState.Pending ? null : DateTime.UtcNow,
            Steps = states
                .Select((stepState, order) => new RecordingStep { Order = order, StepId = $"step_{order}", State = stepState, StartedAt = stepState == StepState.Pending ? null : DateTime.UtcNow })
                .ToList(),
        };

        var response = StatusOf(run);
        var reported = response.WithRunningStepWhileJobRuns().Steps.Select(step => step.State.ToString());

        Assert.AreEqual(expectedStates, string.Join(',', reported));
        Assert.AreEqual(stepStates, string.Join(',', response.Steps.Skip(1).Select(step => step.State.ToString())), "The plain mapping reports the actual step states, which the machine delivery derives its message severity from.");
    }

    [TestMethod]
    public void PreflightFailureStatusMessageIsLocalizedAndContainsTheJobId()
    {
        // A rejected preflight records no run outcome.
        var run = StartedRun("step_a");
        run.TerminalState = ProcessingState.Failed;

        var preflight = StatusOf(run).Steps[0];

        Assert.AreEqual(StepState.Error, preflight.State);
        var statusMessage = preflight.StatusMessage;
        Assert.IsNotNull(statusMessage);
        foreach (var language in new[] { "de", "en", "fr", "it" })
        {
            var text = statusMessage[language];
            Assert.IsNotNull(text, $"Missing preflight failure message for <{language}>.");
            Assert.IsTrue(
                text.Contains(run.JobId.ToString(), StringComparison.Ordinal),
                $"Preflight failure message for <{language}> must contain the job id.");
        }

        Assert.IsNull(preflight.FailureNotice, "The preflight's own text already names the job id.");
    }

    [TestMethod]
    public void PreflightCarriesNoStatusMessageWhenThePipelineFailed()
    {
        var run = new Recording
        {
            JobId = Guid.NewGuid(),
            TerminalState = ProcessingState.Failed,
            RunOutcome = RunOutcomeKind.Completed,
            QueuedAt = DateTime.UtcNow,
            Steps = [new RecordingStep { StepId = "step_a", State = StepState.Error, StartedAt = DateTime.UtcNow }],
        };

        var preflight = StatusOf(run).Steps[0];

        Assert.AreEqual(StepState.Success, preflight.State);
        Assert.IsNull(preflight.StatusMessage);
    }

    private static ProcessingJobResponse StatusOf(Recording run) =>
        new ReportableRun(run, IsDead: false).ToStatusResponse(BuildDownloadUrl, BuildVisualizationUrl);

    // A run as its start records it: every step pending, the preflight not passed yet.
    private static Recording StartedRun(params string[] stepIds) => new()
    {
        JobId = Guid.NewGuid(),
        Steps = stepIds.Select((stepId, order) => new RecordingStep { Order = order, StepId = stepId, State = StepState.Pending }).ToList(),
    };
}
