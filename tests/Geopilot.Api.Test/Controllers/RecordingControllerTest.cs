using Geopilot.Api.Contracts;
using Geopilot.Api.Models;
using Geopilot.Api.Processing;
using Geopilot.Pipeline;
using Geopilot.Pipeline.Channels;
using Geopilot.Pipeline.Config;
using Microsoft.AspNetCore.Mvc;
using Microsoft.Extensions.Logging;
using Moq;
using System.Text.Json;

namespace Geopilot.Api.Controllers;

[TestClass]
public sealed class RecordingControllerTest
{
    // The list tests seed their runs into a window of their own, so nothing else in the database counts.
    private static readonly DateTime Window = new(2001, 1, 1, 0, 0, 0, DateTimeKind.Utc);

    private Context context;
    private Mock<IPipelineFactory> pipelineFactoryMock;
    private RecordingController controller;

    [TestInitialize]
    public void Initialize()
    {
        context = AssemblyInitialize.DbFixture.GetTestContext();
        pipelineFactoryMock = new Mock<IPipelineFactory>();
        pipelineFactoryMock.SetupGet(factory => factory.ReactionSets).Returns([]);
        controller = new RecordingController(Mock.Of<ILogger<RecordingController>>(), context, pipelineFactoryMock.Object);
    }

    [TestCleanup]
    public void Cleanup()
    {
        context.Dispose();
    }

    [TestMethod]
    public async Task GetReturnsProtocolWithStepsInPipelineOrder()
    {
        var run = SeedRun();

        var response = ActionResultAssert.IsOkObjectResult<RecordingResponse>(await controller.Get(run.JobId, CancellationToken.None));

        Assert.AreEqual(run.JobId, response.JobId);
        Assert.AreEqual("pipe_a", response.PipelineId);
        Assert.AreEqual(ProcessingState.DeliveryRestriction, response.TerminalState);
        Assert.AreEqual(ScanState.Clean, response.ScanState);

        Assert.HasCount(1, response.Files);
        Assert.AreEqual("cafe01", response.Files[0].Sha256);

        Assert.HasCount(2, response.Steps, "steps are returned in pipeline order.");
        Assert.AreEqual("matching", response.Steps[0].StepId);
        Assert.AreEqual("validation", response.Steps[1].StepId);

        var condition = response.Steps[1].Conditions.Single();
        Assert.AreEqual("validation-failed", condition.ConditionId);
        Assert.AreEqual(ConditionKind.RestrictDelivery, condition.Kind);
        Assert.IsTrue(condition.Matched);
        Assert.IsNotNull(condition.EvaluatedValues);
        Assert.AreEqual("False", condition.EvaluatedValues["validation.ValidationSuccessful"], "the stored evaluation values must reach the response as a map.");

        var artifact = response.Steps[1].Artifacts.Single();
        Assert.AreEqual(ArtifactKind.Download, artifact.Kind);
        Assert.AreEqual("error.log", artifact.OriginalFileName);

        CollectionAssert.AreEqual(
            new[]
            {
                new RecordingInputResponse("transferFile", InputOrigin.StepOutput, "matching.XtfFiles", InputKind.File, null, "data.xtf", 1024, null, true),
                new RecordingInputResponse("profile", InputOrigin.Definition, null, InputKind.Value, "DMAV", null, null, null, null),
            },
            response.Steps[1].Inputs,
            "the inputs are returned in the order they were recorded.");
    }

    [TestMethod]
    public async Task GetReturnsTheReactionEventsInTheOrderTheyHappened()
    {
        var run = SeedRun();

        var response = ActionResultAssert.IsOkObjectResult<RecordingResponse>(await controller.Get(run.JobId, CancellationToken.None));

        CollectionAssert.AreEqual(new int?[] { 1, 2 }, response.ReactionEvents.Select(reactionEvent => reactionEvent.Attempt).ToArray());
        var first = response.ReactionEvents[0];
        Assert.AreEqual(42, first.DeliveryId);
        Assert.AreEqual("weitergabe", first.ReactionId);
        Assert.AreEqual(ReactionKind.Transfer, first.ReactionKind);
        Assert.AreEqual(ReactionEvent.Attempt, first.Event);
        Assert.AreEqual(ReactionState.Pending, first.State);
        Assert.AreEqual(TestHelpers.Localized("The target is not reachable."), first.Message);
        Assert.IsNotNull(first.FinishedAt);
        Assert.IsNull(first.UserId);
    }

    [TestMethod]
    public async Task GetNamesEachReactionAfterTheDefinition()
    {
        pipelineFactoryMock.SetupGet(factory => factory.ReactionSets).Returns(
        [
            new ReactionSetConfig
            {
                Id = "kanton_a",
                DisplayName = TestHelpers.Localized("Kanton A"),
                Transfers = [new ReactionConfig { Id = "weitergabe", DisplayName = TestHelpers.Localized("Weitergabe ins Archiv"), ChannelId = "ablage" }],
            },
        ]);

        // The definition no longer has the reaction of the first attempt, so that one keeps its id only.
        var run = SeedRun(run => run.ReactionEvents.Single(reactionEvent => reactionEvent.Attempt == 1).ReactionId = "entfernt");

        var response = ActionResultAssert.IsOkObjectResult<RecordingResponse>(await controller.Get(run.JobId, CancellationToken.None));

        Assert.AreEqual("entfernt", response.ReactionEvents[0].ReactionId);
        Assert.IsNull(response.ReactionEvents[0].ReactionDisplayName);
        Assert.AreEqual(TestHelpers.Localized("Weitergabe ins Archiv"), response.ReactionEvents[1].ReactionDisplayName);
    }

    [TestMethod]
    public async Task GetReturnsTheVersionAndTheConfigOfAnAttempt()
    {
        var run = SeedRun(run =>
        {
            var attempt = run.ReactionEvents.Single(reactionEvent => reactionEvent.Attempt == 1);
            attempt.AppVersion = "3.2.0";
            attempt.Config = new Dictionary<string, RecordedConfigValue>
            {
                ["password"] = new("**********", ConfigOrigin.Base),
                ["template"] = new("mail/info.html", ConfigOrigin.Definition, "3a5f8dba468cf12de017fec68004a5020ec28c25ad671f026beba8b5fb900581"),
            };
        });

        var response = ActionResultAssert.IsOkObjectResult<RecordingResponse>(await controller.Get(run.JobId, CancellationToken.None));

        var first = response.ReactionEvents[0];
        Assert.AreEqual("3.2.0", first.AppVersion);
        Assert.IsNotNull(first.Config);
        Assert.AreEqual("\"**********\"", JsonSerializer.Serialize(first.Config["password"].Value));
        Assert.AreEqual(ConfigOrigin.Base, first.Config["password"].Origin);
        Assert.AreEqual(ConfigOrigin.Definition, first.Config["template"].Origin);
        Assert.AreEqual("3a5f8dba468cf12de017fec68004a5020ec28c25ad671f026beba8b5fb900581", first.Config["template"].Sha256);
        Assert.IsNull(response.ReactionEvents[1].AppVersion, "an attempt recorded before the protocol kept its version.");
        Assert.IsNull(response.ReactionEvents[1].Config);
    }

    [TestMethod]
    public async Task GetReturnsWhetherTheRunWasPermittedAndWhyItsDeliveryFailed()
    {
        var run = SeedRun();
        run.TerminalState = ProcessingState.Success;
        run.PermissionToDeliver = PermissionToDeliver.Permitted;
        run.DeliveryFailure = "No assets found.";
        context.SaveChanges();

        var response = ActionResultAssert.IsOkObjectResult<RecordingResponse>(await controller.Get(run.JobId, CancellationToken.None));

        Assert.AreEqual(PermissionToDeliver.Permitted, response.PermissionToDeliver);
        Assert.AreEqual("No assets found.", response.DeliveryFailure);
    }

    [TestMethod]
    public async Task GetReturnsTheStartInputsTheRunStartedWithAlsoOnceTheirDeliveryIsDeleted()
    {
        var chosen = SeedDelivery(Guid.NewGuid(), deleted: false);
        var run = SeedRun(r => r.StartInputs =
        [
            new RecordingStartInput { StartInputId = "previous_state", DeliveryId = chosen.Id, AssetId = 11, FileName = "previous.xtf", Sha256 = "0a1b" },
            new RecordingStartInput { StartInputId = "unanswered" },
        ]);
        chosen.Deleted = true;
        context.SaveChanges();

        var response = ActionResultAssert.IsOkObjectResult<RecordingResponse>(await controller.Get(run.JobId, CancellationToken.None));

        CollectionAssert.AreEqual(
            new[] { new RecordingStartInputResponse("previous_state", chosen.Id, 11, "previous.xtf", "0a1b"), new RecordingStartInputResponse("unanswered", null, null, null, null) },
            response.StartInputs,
            "In the order the pipeline declares them, and the choice stays once its delivery is deleted.");
    }

    [TestMethod]
    public async Task GetLeavesThePermissionOfAnOlderRunOpen()
    {
        var run = SeedRun();

        var response = ActionResultAssert.IsOkObjectResult<RecordingResponse>(await controller.Get(run.JobId, CancellationToken.None));

        Assert.IsNull(response.PermissionToDeliver, "A run recorded before the protocol kept the permission says nothing about it, which is not the same as not permitted.");
    }

    [TestMethod]
    public async Task GetReturnsNotFoundForUnknownJob()
    {
        ActionResultAssert.IsNotFound(await controller.Get(Guid.NewGuid(), CancellationToken.None));
    }

    [TestMethod]
    public async Task GetNamesStarterAndMandate()
    {
        var user = context.Users.First();
        var mandate = context.Mandates.First();
        var run = SeedRun(r =>
        {
            r.UserId = user.Id;
            r.MandateId = mandate.Id;
        });

        var response = ActionResultAssert.IsOkObjectResult<RecordingResponse>(await controller.Get(run.JobId, CancellationToken.None));

        Assert.IsNotNull(response.StartedBy);
        Assert.IsNull(response.StartedBy.MachineClientId, "a run a user started names no client.");
        Assert.AreEqual(user.Id, response.StartedBy.UserId);
        Assert.AreEqual(user.FullName, response.StartedBy.Name);
        Assert.IsNotNull(response.Mandate);
        Assert.AreEqual(mandate.Id, response.Mandate.Id);
    }

    [TestMethod]
    public async Task GetNamesTheClientReference()
    {
        var run = SeedRun(r => r.ClientReference = "AV-2026-0042");

        var response = ActionResultAssert.IsOkObjectResult<RecordingResponse>(await controller.Get(run.JobId, CancellationToken.None));

        Assert.AreEqual("AV-2026-0042", response.ClientReference);
    }

    [TestMethod]
    public async Task GetReportsTheDeliveryAsOutcome()
    {
        var run = SeedRun();
        var delivery = SeedDelivery(run.JobId, deleted: false);

        var response = ActionResultAssert.IsOkObjectResult<RecordingResponse>(await controller.Get(run.JobId, CancellationToken.None));

        Assert.AreEqual(RecordingOutcomeKind.Delivered, response.Outcome.Kind);
        Assert.AreEqual(delivery.Id, response.Outcome.DeliveryId);
    }

    [TestMethod]
    public async Task GetSumsUpTheReactionsOfTheLiveDeliveryOnly()
    {
        var run = SeedRun();
        var deleted = SeedDelivery(run.JobId, deleted: true);
        var live = SeedDelivery(run.JobId, deleted: false);
        context.DeliveryReactions.AddRange(
            Reaction(deleted, ReactionKind.Transfer, ReactionState.Error),
            Reaction(live, ReactionKind.Transfer, ReactionState.Pending),
            Reaction(live, ReactionKind.Transfer, ReactionState.Done),
            Reaction(live, ReactionKind.Notification, ReactionState.Error));
        context.SaveChanges();

        var response = ActionResultAssert.IsOkObjectResult<RecordingResponse>(await controller.Get(run.JobId, CancellationToken.None));

        Assert.AreEqual(SummedUpReactionState.Pending, response.ForwardingState);
        Assert.AreEqual(SummedUpReactionState.Error, response.NotificationState);
    }

    [TestMethod]
    public async Task GetPrefersTheLiveDeliveryOverADeletedOne()
    {
        var run = SeedRun();
        SeedDelivery(run.JobId, deleted: true);
        var live = SeedDelivery(run.JobId, deleted: false);

        var response = ActionResultAssert.IsOkObjectResult<RecordingResponse>(await controller.Get(run.JobId, CancellationToken.None));

        Assert.AreEqual(RecordingOutcomeKind.Delivered, response.Outcome.Kind);
        Assert.AreEqual(live.Id, response.Outcome.DeliveryId);
    }

    [TestMethod]
    public async Task GetReportsAnUnfinishedRunAsRunningWhileItsHeartbeatIsFresh()
    {
        var run = SeedRun(r =>
        {
            r.TerminalState = null;
            r.TerminalAt = null;
            r.HeartbeatAt = DateTime.UtcNow;
        });

        var response = ActionResultAssert.IsOkObjectResult<RecordingResponse>(await controller.Get(run.JobId, CancellationToken.None));

        Assert.AreEqual(RecordingOutcomeKind.Running, response.Outcome.Kind);
    }

    [TestMethod]
    public async Task GetReportsAnUnfinishedRunAsUnknownWhileItsHeartbeatIsStale()
    {
        var run = SeedRun(r =>
        {
            r.TerminalState = null;
            r.TerminalAt = null;
            r.HeartbeatAt = DateTime.UtcNow.AddMinutes(-10);
        });

        var response = ActionResultAssert.IsOkObjectResult<RecordingResponse>(await controller.Get(run.JobId, CancellationToken.None));

        Assert.AreEqual(RecordingOutcomeKind.Unknown, response.Outcome.Kind);
    }

    [TestMethod]
    public async Task GetDefinitionServesTheSnapshotVerbatim()
    {
        var run = SeedRun();

        var result = await controller.GetDefinition(run.JobId, CancellationToken.None);

        var content = result as ContentResult;
        Assert.IsNotNull(content, "the snapshot is passed through verbatim, not re-serialized.");
        Assert.AreEqual("application/json", content.ContentType);
        Assert.AreEqual("""{"pipelines": []}""", content.Content);
    }

    [TestMethod]
    public async Task GetDefinitionReturnsNotFoundForUnknownJob()
    {
        ActionResultAssert.IsNotFound(await controller.GetDefinition(Guid.NewGuid(), CancellationToken.None));
    }

    [TestMethod]
    public async Task ListFiltersByMandatesStartersAndStates()
    {
        var mandates = context.Mandates.OrderBy(m => m.Id).Take(2).ToList();
        var user = context.Users.First();
        var client = new MachineClient { AuthIdentifier = Guid.NewGuid().ToString(), Name = "Test client" };
        context.MachineClients.Add(client);
        context.SaveChanges();

        SeedRun(r =>
        {
            r.StartedAt = Window.AddMinutes(1);
            r.UserId = user.Id;
            r.MandateId = mandates[0].Id;
            r.TerminalState = ProcessingState.Success;
        });
        SeedRun(r =>
        {
            r.StartedAt = Window.AddMinutes(2);
            r.MachineClientId = client.Id;
            r.MandateId = mandates[0].Id;
            r.TerminalState = ProcessingState.Failed;
        });
        SeedRun(r =>
        {
            r.StartedAt = Window.AddMinutes(3);
            r.MandateId = mandates[1].Id;
            r.TerminalState = ProcessingState.Warning;
        });
        var open = SeedRun(r =>
        {
            r.StartedAt = Window.AddMinutes(4);
            r.MandateId = mandates[1].Id;
            r.TerminalState = null;
            r.TerminalAt = null;
        });

        var byPersonOrClient = InWindow(q =>
        {
            q.UserIds = [user.Id];
            q.MachineClientIds = [client.Id];
        });
        var failedOfFirstMandate = InWindow(q =>
        {
            q.MandateIds = [mandates[0].Id];
            q.States = [RecordingStateFilter.Failed, RecordingStateFilter.Warning];
        });

        Assert.AreEqual(2, (await List(InWindow(q => q.MandateIds = [mandates[0].Id]))).TotalCount);
        Assert.AreEqual(4, (await List(InWindow(q => q.MandateIds = [mandates[0].Id, mandates[1].Id]))).TotalCount);
        Assert.AreEqual(1, (await List(InWindow(q => q.UserIds = [user.Id]))).TotalCount);
        Assert.AreEqual(1, (await List(InWindow(q => q.MachineClientIds = [client.Id]))).TotalCount);
        Assert.AreEqual(2, (await List(byPersonOrClient)).TotalCount, "Persons and machine clients add up.");
        Assert.AreEqual(1, (await List(InWindow(q => q.States = [RecordingStateFilter.Failed]))).TotalCount);
        Assert.AreEqual(open.JobId, (await List(InWindow(q => q.States = [RecordingStateFilter.Open]))).Items.Single().Latest.JobId);
        Assert.AreEqual(2, (await List(InWindow(q => q.States = [RecordingStateFilter.Success, RecordingStateFilter.Open]))).TotalCount);
        Assert.AreEqual(1, (await List(failedOfFirstMandate)).TotalCount, "Different filters narrow each other.");
    }

    [TestMethod]
    public async Task ListPagesNewestFirstWithTotalCount()
    {
        var runs = Enumerable.Range(0, 5).Select(i => SeedRun(r => r.StartedAt = Window.AddMinutes(i))).ToList();

        var page = await List(InWindow(q =>
        {
            q.PageSize = 2;
            q.Page = 1;
        }));
        Assert.AreEqual(5, page.TotalCount);
        CollectionAssert.AreEqual(new[] { runs[2].JobId, runs[1].JobId }, page.Items.Select(item => item.Latest.JobId).ToArray(), "newest first, so the second page holds the third and fourth newest.");

        var beyond = await List(InWindow(q =>
        {
            q.PageSize = 2;
            q.Page = 9;
        }));
        Assert.AreEqual(5, beyond.TotalCount);
        Assert.HasCount(0, beyond.Items);
    }

    [TestMethod]
    public async Task ListFiltersByTimeRangeWithExclusiveEnd()
    {
        var atFrom = SeedRun(r => r.StartedAt = Window);
        SeedRun(r => r.StartedAt = Window.AddHours(1));

        var page = await List(new RecordingQuery { From = Window, To = Window.AddHours(1) });

        Assert.AreEqual(atFrom.JobId, page.Items.Single().Latest.JobId);
    }

    [TestMethod]
    public async Task ListReadsTimesWithoutOffsetAsUtc()
    {
        var run = SeedRun(r => r.StartedAt = Window.AddMinutes(30));

        // A query string time without offset binds as unspecified, and the API documents its times as UTC.
        var page = await List(new RecordingQuery
        {
            From = DateTime.SpecifyKind(Window, DateTimeKind.Unspecified),
            To = DateTime.SpecifyKind(Window.AddHours(1), DateTimeKind.Unspecified),
        });

        Assert.AreEqual(run.JobId, page.Items.Single().Latest.JobId);
    }

    [TestMethod]
    public async Task ListShowsAnonymousRunsWithoutMandate()
    {
        SeedRun(r =>
        {
            r.StartedAt = Window;
            r.TerminalState = ProcessingState.Success;
        });

        var item = (await List(InWindow())).Items.Single().Latest;

        Assert.IsNull(item.StartedBy);
        Assert.IsNull(item.Mandate);
        Assert.AreEqual(RecordingOutcomeKind.NotPermitted, item.Outcome.Kind);
    }

    [TestMethod]
    public async Task ListRejectsFromAfterTo()
    {
        ActionResultAssert.IsBadRequest(await controller.List(new RecordingQuery { From = Window.AddDays(1), To = Window }, CancellationToken.None));
    }

    [TestMethod]
    public async Task ListGroupsTheAttemptsOfOneDeliveryUnderTheNewest()
    {
        var client = AddMachineClient();
        var mandate = context.Mandates.First();
        SeedAttempt(Window.AddMinutes(1), "AV-1", mandate.Id, client.Id);
        SeedAttempt(Window.AddMinutes(2), "AV-1", mandate.Id, client.Id);
        var third = SeedAttempt(Window.AddMinutes(3), "AV-1", mandate.Id, client.Id);

        var page = await List(InWindow());

        Assert.AreEqual(1, page.TotalCount, "The attempts of one delivery are one row.");
        var group = page.Items.Single();
        Assert.AreEqual(third.JobId, group.Latest.JobId);
        Assert.AreEqual(3, group.AttemptCount);
    }

    [TestMethod]
    public async Task GetListsAllAttemptsOfTheDeliveryNewestFirst()
    {
        var client = AddMachineClient();
        var mandates = context.Mandates.OrderBy(m => m.Id).Take(2).ToList();
        var first = SeedAttempt(Window.AddMinutes(1), "AV-1", mandates[0].Id, client.Id);
        var second = SeedAttempt(Window.AddMinutes(2), "AV-1", mandates[0].Id, client.Id);
        var third = SeedAttempt(Window.AddMinutes(3), "AV-1", mandates[0].Id, client.Id);
        SeedAttempt(Window.AddMinutes(4), "AV-1", mandates[1].Id, client.Id);
        SeedAttempt(Window.AddMinutes(5), "av-1", mandates[0].Id, client.Id);

        var response = ActionResultAssert.IsOkObjectResult<RecordingResponse>(await controller.Get(second.JobId, CancellationToken.None));

        CollectionAssert.AreEqual(
            new[] { third.JobId, second.JobId, first.JobId },
            response.Attempts.Select(a => a.JobId).ToArray(),
            "An earlier attempt lists the later ones too; another mandate or another spelling is another delivery.");
    }

    [TestMethod]
    public async Task GetListsARunWithoutReferenceAsItsOnlyAttempt()
    {
        var client = AddMachineClient();
        var mandate = context.Mandates.First();
        var run = SeedAttempt(Window.AddMinutes(1), null, mandate.Id, client.Id);
        SeedAttempt(Window.AddMinutes(2), null, mandate.Id, client.Id);

        var response = ActionResultAssert.IsOkObjectResult<RecordingResponse>(await controller.Get(run.JobId, CancellationToken.None));

        Assert.AreEqual(run.JobId, response.Attempts.Single().JobId);
    }

    [TestMethod]
    public async Task ListKeepsTheAttemptsOfOtherSendersMandatesAndReferencesApart()
    {
        var mandates = context.Mandates.OrderBy(m => m.Id).Take(2).ToList();
        var client = AddMachineClient();
        var otherClient = AddMachineClient();
        var user = context.Users.First();
        SeedAttempt(Window.AddMinutes(1), "AV-1", mandates[0].Id, client.Id);
        SeedAttempt(Window.AddMinutes(2), "AV-1", mandates[0].Id, otherClient.Id);
        SeedAttempt(Window.AddMinutes(3), "AV-1", mandates[0].Id, userId: user.Id);
        SeedAttempt(Window.AddMinutes(4), "AV-1", mandates[1].Id, client.Id);
        SeedAttempt(Window.AddMinutes(5), "av-1", mandates[0].Id, client.Id);

        var page = await List(InWindow());

        Assert.AreEqual(5, page.TotalCount, "Another client, a person, another mandate or another spelling is another delivery.");
        Assert.IsTrue(page.Items.All(group => group.AttemptCount == 1));
    }

    [TestMethod]
    public async Task ListKeepsRunsWithoutClientReferenceApart()
    {
        var client = AddMachineClient();
        var mandate = context.Mandates.First();
        SeedAttempt(Window.AddMinutes(1), null, mandate.Id, client.Id);
        SeedAttempt(Window.AddMinutes(2), null, mandate.Id, client.Id);

        Assert.AreEqual(2, (await List(InWindow())).TotalCount, "Without a reference nothing says that two attempts belong together.");
    }

    [TestMethod]
    public async Task ListShowsAGroupWhenOneOfItsAttemptsLiesInThePeriod()
    {
        var client = AddMachineClient();
        var mandate = context.Mandates.First();
        SeedAttempt(Window.AddMinutes(1), "AV-1", mandate.Id, client.Id);
        var newestOutside = SeedAttempt(Window.AddDays(2), "AV-1", mandate.Id, client.Id);
        SeedAttempt(Window.AddDays(3), "AV-2", mandate.Id, client.Id);

        var page = await List(InWindow());

        Assert.AreEqual(1, page.TotalCount, "A delivery shows when one of its attempts lies in the period; the other one lies wholly outside.");
        var group = page.Items.Single();
        Assert.AreEqual(newestOutside.JobId, group.Latest.JobId, "The row shows the newest attempt, even one after the period.");
        Assert.AreEqual(2, group.AttemptCount, "The attempt in the period counts as well.");
    }

    [TestMethod]
    public async Task ListFiltersTheStateOnTheNewestAttempt()
    {
        var client = AddMachineClient();
        var mandate = context.Mandates.First();
        SeedAttempt(Window.AddMinutes(1), "AV-1", mandate.Id, client.Id, configure: r => r.TerminalState = ProcessingState.Failed);
        SeedAttempt(Window.AddMinutes(2), "AV-1", mandate.Id, client.Id, configure: r => r.TerminalState = ProcessingState.Success);
        SeedAttempt(Window.AddMinutes(3), "AV-2", mandate.Id, client.Id, configure: r => r.TerminalState = ProcessingState.Success);
        var openNewest = SeedAttempt(Window.AddMinutes(4), "AV-2", mandate.Id, client.Id, configure: r =>
        {
            r.TerminalState = null;
            r.TerminalAt = null;
        });

        Assert.AreEqual(0, (await List(InWindow(q => q.States = [RecordingStateFilter.Failed]))).TotalCount, "A delivery that went through in its second attempt no longer fails.");
        Assert.AreEqual(2, (await List(InWindow(q => q.States = [RecordingStateFilter.Success]))).Items.Single().AttemptCount, "The newest attempt decides; the failed one still counts.");
        Assert.AreEqual(openNewest.JobId, (await List(InWindow(q => q.States = [RecordingStateFilter.Open]))).Items.Single().Latest.JobId);
    }

    [TestMethod]
    public async Task ListTakesTheHighestIdAsTheNewestAttempt()
    {
        // The protocol writes a row when a job starts, so the higher id is the later attempt, also where two hosts
        // disagree on the time.
        var client = AddMachineClient();
        var mandate = context.Mandates.First();
        SeedAttempt(Window.AddMinutes(3), "AV-1", mandate.Id, client.Id);
        var second = SeedAttempt(Window.AddMinutes(1), "AV-1", mandate.Id, client.Id);

        var group = (await List(InWindow())).Items.Single();

        Assert.AreEqual(second.JobId, group.Latest.JobId);
    }

    [TestMethod]
    public async Task ListGroupsWithoutAPeriod()
    {
        // The default view sends no period; a client of its own keeps the other runs of the database out.
        var client = AddMachineClient();
        var mandate = context.Mandates.First();
        SeedAttempt(Window.AddMinutes(1), "AV-1", mandate.Id, client.Id);
        var newest = SeedAttempt(Window.AddMinutes(2), "AV-1", mandate.Id, client.Id);
        SeedAttempt(Window.AddMinutes(3), null, mandate.Id, client.Id);

        var page = await List(new RecordingQuery { MachineClientIds = [client.Id] });

        Assert.AreEqual(2, page.TotalCount);
        Assert.AreEqual(newest.JobId, page.Items.Single(group => group.AttemptCount == 2).Latest.JobId);
    }

    [TestMethod]
    public async Task ListPagesGroupsAsOneRow()
    {
        var client = AddMachineClient();
        var mandate = context.Mandates.First();
        SeedAttempt(Window.AddMinutes(1), null, mandate.Id, client.Id);
        SeedAttempt(Window.AddMinutes(2), null, mandate.Id, client.Id);
        SeedAttempt(Window.AddMinutes(3), "AV-1", mandate.Id, client.Id);
        SeedAttempt(Window.AddMinutes(4), "AV-1", mandate.Id, client.Id);
        var groupNewest = SeedAttempt(Window.AddMinutes(5), "AV-1", mandate.Id, client.Id);

        var page = await List(InWindow(q => q.PageSize = 2));

        Assert.AreEqual(3, page.TotalCount, "Three attempts of one delivery and two single runs make three rows.");
        Assert.HasCount(2, page.Items);
        Assert.AreEqual(groupNewest.JobId, page.Items[0].Latest.JobId);
    }

    private static RecordingQuery InWindow(Action<RecordingQuery>? configure = null)
    {
        var query = new RecordingQuery { From = Window, To = Window.AddDays(1) };
        configure?.Invoke(query);
        return query;
    }

    private async Task<RecordingPageResponse> List(RecordingQuery query)
        => ActionResultAssert.IsOkObjectResult<RecordingPageResponse>(await controller.List(query, CancellationToken.None));

    private MachineClient AddMachineClient()
    {
        var client = context.MachineClients.Add(new MachineClient { AuthIdentifier = Guid.NewGuid().ToString(), Name = "Test client" }).Entity;
        context.SaveChanges();
        return client;
    }

    // An attempt of a delivery, started by the machine client or by the user given.
    private Recording SeedAttempt(DateTime startedAt, string? clientReference, int mandateId, int? machineClientId = null, int? userId = null, Action<Recording>? configure = null)
        => SeedRun(r =>
        {
            r.StartedAt = startedAt;
            r.ClientReference = clientReference;
            r.MandateId = mandateId;
            r.MachineClientId = machineClientId;
            r.UserId = userId;
            configure?.Invoke(r);
        });

    private Delivery SeedDelivery(Guid jobId, bool deleted)
    {
        var delivery = new Delivery { JobId = jobId, Mandate = context.Mandates.First(), DeliveredByUser = context.Users.First(), Deleted = deleted };
        context.Deliveries.Add(delivery);
        context.SaveChanges();
        return delivery;
    }

    private static DeliveryReaction Reaction(Delivery delivery, ReactionKind kind, ReactionState state) => new()
    {
        Delivery = delivery,
        ReactionId = $"{kind}-{state}",
        Kind = kind,
        Implementation = "Geopilot.Pipeline.Channels.FileDrop.FileDropChannel",
        State = state,
        NextAttemptAt = DateTime.UtcNow,
    };

    private Recording SeedRun(Action<Recording>? configure = null)
    {
        var run = new Recording
        {
            JobId = Guid.NewGuid(),
            PipelineId = "pipe_a",
            Definition = """{"pipelines": []}""",
            AppVersion = "3.0-test",
            ClientKind = ClientKind.ApiClient,
            UploadId = Guid.NewGuid(),
            UploadStorageLocation = "https://storage.example.com/uploads",
            UploadInitiatedAt = DateTime.UtcNow.AddMinutes(-10),
            StartedAt = DateTime.UtcNow.AddMinutes(-9),
            ScanState = ScanState.Clean,
            TerminalState = ProcessingState.DeliveryRestriction,
            TerminalAt = DateTime.UtcNow,
            Files = new List<RecordingFile>
            {
                new() { FileName = "data.xtf", StorageKey = "uploads/1/data.xtf", DeclaredSize = 1024, Sha256 = "cafe01" },
            },
            Steps = new List<RecordingStep>
            {
                // Inserted out of pipeline order on purpose; the response must order by Order.
                new()
                {
                    Order = 1,
                    StepId = "validation",
                    DisplayName = TestHelpers.Localized("Validierung"),
                    ProcessImplementation = "Geopilot.Pipeline.Processes.XtfValidation.XtfValidatorProcess",
                    State = StepState.DeliveryRestriction,
                    Conditions = new List<RecordingCondition>
                    {
                        new()
                        {
                            ConditionId = "validation-failed",
                            Phase = ConditionPhase.Post,
                            Kind = ConditionKind.RestrictDelivery,
                            Expression = "!([validation.ValidationSuccessful])",
                            Matched = true,
                            EvaluatedValues = """{"validation.ValidationSuccessful":"False"}""",
                        },
                    },
                    Artifacts = new List<RecordingArtifact>
                    {
                        new() { Kind = ArtifactKind.Download, OriginalFileName = "error.log", PersistedFileName = "validation_error.log" },
                    },
                    Inputs = new List<RecordingInput>
                    {
                        new() { Parameter = "transferFile", Origin = InputOrigin.StepOutput, Reference = "matching.XtfFiles", Kind = InputKind.File, FileName = "data.xtf", Size = 1024, FromUpload = true },
                        new() { Parameter = "profile", Origin = InputOrigin.Definition, Kind = InputKind.Value, Value = "DMAV" },
                    },
                },
                new()
                {
                    Order = 0,
                    StepId = "matching",
                    DisplayName = TestHelpers.Localized("Zuordnung"),
                    ProcessImplementation = "Geopilot.Pipeline.Processes.Matcher.XtfMatcher.XtfMatcherProcess",
                    State = StepState.Success,
                },
            },
            ReactionEvents = new List<RecordingReactionEvent>
            {
                // Inserted out of order on purpose; the response must order by when it happened.
                ReactionAttempt(2, DateTime.UtcNow.AddMinutes(-1), ReactionState.Done, "Delivered to the target."),
                ReactionAttempt(1, DateTime.UtcNow.AddMinutes(-3), ReactionState.Pending, "The target is not reachable."),
            },
        };
        configure?.Invoke(run);

        context.Recordings.Add(run);
        context.SaveChanges();
        return run;
    }

    private static RecordingReactionEvent ReactionAttempt(int attempt, DateTime startedAt, ReactionState state, string message) => new()
    {
        DeliveryId = 42,
        ReactionId = "weitergabe",
        ReactionKind = ReactionKind.Transfer,
        Implementation = "Geopilot.Pipeline.Channels.FileDrop.FileDropChannel",
        Event = ReactionEvent.Attempt,
        Attempt = attempt,
        OccurredAt = startedAt,
        FinishedAt = startedAt.AddSeconds(5),
        State = state,
        Message = TestHelpers.Localized(message),
    };
}
