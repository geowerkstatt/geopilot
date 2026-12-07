using Geopilot.Api.Contracts;
using Geopilot.Api.Models;

namespace Geopilot.Api.Reactions;

[TestClass]
public class ReactionExtensionsTest
{
    [TestMethod]
    [DataRow(ReactionState.Pending, 0, SummedUpReactionState.Pending, DisplayName = "Pending before its first attempt")]
    [DataRow(ReactionState.Pending, 2, SummedUpReactionState.Retrying, DisplayName = "Retrying after a failed attempt")]
    [DataRow(ReactionState.Running, 1, SummedUpReactionState.Running, DisplayName = "Running its first attempt")]
    [DataRow(ReactionState.Running, 3, SummedUpReactionState.Running, DisplayName = "Running a retry")]
    [DataRow(ReactionState.Error, 7, SummedUpReactionState.Error, DisplayName = "Gave up")]
    [DataRow(ReactionState.Done, 1, SummedUpReactionState.Done, DisplayName = "Done")]
    [DataRow(ReactionState.Deleted, 0, SummedUpReactionState.Done, DisplayName = "Deleted, never to run again")]
    public void ShownStateTellsARetryFromAReactionThatWaitsForItsFirstAttempt(ReactionState state, int attempts, SummedUpReactionState expected)
    {
        var shownState = ReactionExtensions.ShownState.Compile();

        Assert.AreEqual(expected, shownState(new DeliveryReaction { State = state, Attempts = attempts }));
    }
}
