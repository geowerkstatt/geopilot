using Geopilot.Api.Contracts;
using Geopilot.Api.Models;
using Geopilot.Api.Processing;
using Geopilot.Pipeline;

namespace Geopilot.Api.Test.Processing;

[TestClass]
public class RecordingOutcomesTest
{
    [TestMethod]
    public void DeliveredWhenALiveDeliveryExists()
    {
        var run = Run(ProcessingState.Success, userId: 1);

        var outcome = RecordingOutcomes.Determine(run, isRunning: false, new RecordingDelivery(7, Deleted: false));

        Assert.AreEqual(RecordingOutcomeKind.Delivered, outcome.Kind);
        Assert.AreEqual(7, outcome.DeliveryId);
    }

    [TestMethod]
    public void DeliveredAndDeletedWhenOnlyADeletedDeliveryExists()
    {
        var run = Run(ProcessingState.Success, userId: 1);

        var outcome = RecordingOutcomes.Determine(run, isRunning: false, new RecordingDelivery(7, Deleted: true));

        Assert.AreEqual(RecordingOutcomeKind.DeliveredAndDeleted, outcome.Kind);
        Assert.AreEqual(7, outcome.DeliveryId);
    }

    [TestMethod]
    public void RunningWhileTheJobIsActive()
    {
        var outcome = RecordingOutcomes.Determine(Run(terminalState: null, userId: 1), isRunning: true, delivery: null);

        Assert.AreEqual(RecordingOutcomeKind.Running, outcome.Kind);
    }

    [TestMethod]
    public void UnknownWithoutTerminalStateAndActiveJob()
    {
        var outcome = RecordingOutcomes.Determine(Run(terminalState: null, userId: 1), isRunning: false, delivery: null);

        Assert.AreEqual(RecordingOutcomeKind.Unknown, outcome.Kind, "a run without terminal state whose job is gone died with its instance.");
    }

    [TestMethod]
    [DataRow(ProcessingState.Success)]
    [DataRow(ProcessingState.Warning)]
    public void NotDeliveredWhenPermittedWithoutDelivery(ProcessingState terminalState)
    {
        var run = Run(terminalState, userId: 1);
        run.PermissionToDeliver = PermissionToDeliver.Permitted;

        var outcome = RecordingOutcomes.Determine(run, isRunning: false, delivery: null);

        Assert.AreEqual(RecordingOutcomeKind.NotDelivered, outcome.Kind);
    }

    [TestMethod]
    public void NotPermittedWhenRecordedAsNotPermitted()
    {
        var run = Run(ProcessingState.Success, userId: 1);
        run.PermissionToDeliver = PermissionToDeliver.NotPermitted;

        var outcome = RecordingOutcomes.Determine(run, isRunning: false, delivery: null);

        Assert.AreEqual(RecordingOutcomeKind.NotPermitted, outcome.Kind, "a person who is no member of the mandate may not deliver.");
    }

    [TestMethod]
    [DataRow(ProcessingState.Success)]
    [DataRow(ProcessingState.Warning)]
    public void DeliveryFailedWhenGeopilotCouldNotCreateIt(ProcessingState terminalState)
    {
        var run = Run(terminalState);
        run.MachineClientId = 1;
        run.PermissionToDeliver = PermissionToDeliver.Permitted;
        run.DeliveryFailure = "The mandate no longer accepts deliveries.";

        var outcome = RecordingOutcomes.Determine(run, isRunning: false, delivery: null);

        Assert.AreEqual(RecordingOutcomeKind.DeliveryFailed, outcome.Kind);
    }

    [TestMethod]
    [DataRow(null, RecordingOutcomeKind.NotPermitted, DisplayName = "anonymous")]
    [DataRow(1, RecordingOutcomeKind.NotDelivered, DisplayName = "person")]
    public void WithoutRecordedPermissionOnlyAnAnonymousRunIsNotPermitted(int? userId, RecordingOutcomeKind expected)
    {
        // Runs recorded before the protocol kept the permission; nobody who processes without signing in may deliver.
        var outcome = RecordingOutcomes.Determine(Run(ProcessingState.Success, userId), isRunning: false, delivery: null);

        Assert.AreEqual(expected, outcome.Kind);
    }

    [TestMethod]
    public void NotDeliverableNamesEveryBlockingStepInPipelineOrder()
    {
        // A delivery restriction does not stop the pipeline, so several steps can restrict the delivery of one run.
        var run = Run(
            ProcessingState.DeliveryRestriction,
            userId: 1,
            Step("a", StepState.Success, order: 0),
            Step("b", StepState.DeliveryRestriction, order: 3),
            Step("c", StepState.DeliveryRestriction, order: 1),
            Step("d", StepState.Warning, order: 2));

        var outcome = RecordingOutcomes.Determine(run, isRunning: false, delivery: null);

        Assert.AreEqual(RecordingOutcomeKind.NotDeliverable, outcome.Kind);
        CollectionAssert.AreEqual(new[] { "c", "b" }, outcome.BlockingSteps.Select(step => step.StepId).ToArray(), "the steps are inserted out of pipeline order on purpose.");
        Assert.AreEqual("c", outcome.BlockingSteps[0].DisplayName["de"]);
    }

    [TestMethod]
    public void NotDeliverableNamesAFailedStepAfterARestrictingOne()
    {
        var run = Run(
            ProcessingState.Failed,
            userId: 1,
            Step("a", StepState.DeliveryRestriction, order: 0),
            Step("b", StepState.Error, order: 1),
            Step("c", StepState.Pending, order: 2));

        var outcome = RecordingOutcomes.Determine(run, isRunning: false, delivery: null);

        CollectionAssert.AreEqual(new[] { "a", "b" }, outcome.BlockingSteps.Select(step => step.StepId).ToArray());
    }

    [TestMethod]
    public void NotDeliverableWithoutStepWhenItFailedOutsideTheSteps()
    {
        // As when persisting the downloads of step a failed.
        var run = Run(ProcessingState.Failed, userId: 1, Step("a", StepState.Success, order: 0), Step("b", StepState.Pending, order: 1));

        var outcome = RecordingOutcomes.Determine(run, isRunning: false, delivery: null);

        Assert.AreEqual(RecordingOutcomeKind.NotDeliverable, outcome.Kind);
        Assert.HasCount(0, outcome.BlockingSteps);
        Assert.IsFalse(outcome.PreflightFailed, "a step started, so the preflight passed.");
    }

    [TestMethod]
    [DataRow(ProcessingState.Failed, true, DisplayName = "failed")]
    [DataRow(ProcessingState.Cancelled, false, DisplayName = "cancelled before its first step")]
    public void PreflightFailedOnlyWhenTheRunFailedBeforeAnyStepStarted(ProcessingState terminalState, bool expected)
    {
        var run = Run(terminalState, userId: 1, Step("a", StepState.Pending, order: 0), Step("b", StepState.Pending, order: 1));

        var outcome = RecordingOutcomes.Determine(run, isRunning: false, delivery: null);

        Assert.AreEqual(expected, outcome.PreflightFailed);
        Assert.HasCount(0, outcome.BlockingSteps);
    }

    [TestMethod]
    public void APipelineThatCouldNotBeCreatedFailsNoPreflight()
    {
        // The run ends at its start, without steps. As a failed preflight, it would blame the files of the supplier.
        var run = Run(ProcessingState.Failed, userId: 1);
        run.RunOutcome = RunOutcomeKind.Crashed;

        var outcome = RecordingOutcomes.Determine(run, isRunning: false, delivery: null);

        Assert.AreEqual(RecordingOutcomeKind.NotDeliverable, outcome.Kind);
        Assert.IsFalse(outcome.PreflightFailed);
    }

    [TestMethod]
    public void OnlyANotDeliverableRunNamesBlockingSteps()
    {
        var run = Run(ProcessingState.Success, userId: 1, Step("a", StepState.Success, order: 0));

        var outcome = RecordingOutcomes.Determine(run, isRunning: false, delivery: null);

        Assert.HasCount(0, outcome.BlockingSteps);
    }

    private static Recording Run(ProcessingState? terminalState, int? userId = null, params RecordingStep[] steps) => new()
    {
        JobId = Guid.NewGuid(),
        TerminalState = terminalState,
        UserId = userId,
        Steps = steps.ToList(),
    };

    private static RecordingStep Step(string id, StepState state, int order) => new()
    {
        StepId = id,
        State = state,
        Order = order,
        DisplayName = TestHelpers.Localized(id),
    };
}
