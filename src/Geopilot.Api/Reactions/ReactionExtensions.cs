using Geopilot.Api.Contracts;
using Geopilot.Api.Models;
using Microsoft.EntityFrameworkCore;
using System.Linq.Expressions;

namespace Geopilot.Api.Reactions;

/// <summary>
/// Reads the state of deliveries from their reactions. A delivery counts as forwarded once all its transfers are
/// <see cref="ReactionState.Done"/>, and right away when it has none (ADR 0015). Notifications do not count. Only a
/// forwarded delivery gets its notifications and, once its delete window has closed, appears in the STAC catalog.
/// </summary>
internal static class ReactionExtensions
{
    /// <summary>
    /// The state the administration shows for one reaction: <see cref="SummedUpReactionState.Retrying"/> instead of
    /// <see cref="ReactionState.Pending"/> once an attempt failed and another one follows. The smallest value among the
    /// reactions of one kind is their summed up state. The database evaluates this expression, so that the list of
    /// deliveries shows and filters the same value.
    /// </summary>
    // A deleted reaction counts as done, as it never runs again; only the reactions of deleted deliveries are deleted.
    internal static readonly Expression<Func<DeliveryReaction, SummedUpReactionState>> ShownState = reaction =>
        reaction.State == ReactionState.Error ? SummedUpReactionState.Error
        : reaction.State == ReactionState.Pending && reaction.Attempts > 0 ? SummedUpReactionState.Retrying
        : reaction.State == ReactionState.Running ? SummedUpReactionState.Running
        : reaction.State == ReactionState.Pending ? SummedUpReactionState.Pending
        : SummedUpReactionState.Done;

    /// <summary>
    /// The ids of the deliveries that are not forwarded yet, as a subquery to compose into another query.
    /// </summary>
    internal static IQueryable<int> UnforwardedDeliveryIds(this IQueryable<DeliveryReaction> reactions)
        => reactions.Where(r => r.Kind == ReactionKind.Transfer && r.State != ReactionState.Done).Select(r => r.DeliveryId);

    /// <summary>
    /// The ids of the deliveries one of whose reactions has begun: it had an attempt or no longer waits. Their deliverer
    /// can no longer withdraw them, as a subquery to compose into another query.
    /// </summary>
    internal static IQueryable<int> DeliveryIdsWithStartedReactions(this IQueryable<DeliveryReaction> reactions)
        => reactions.Where(r => r.Attempts > 0 || r.State != ReactionState.Pending).Select(r => r.DeliveryId);

    /// <summary>
    /// Sums up the <paramref name="reactions"/>, which are of one kind, by their <see cref="ShownState"/>.
    /// </summary>
    /// <returns>The summed up state, or <see langword="null"/> without reactions. A delivery without transfers counts as
    /// forwarded right away, but there is no forwarding to follow.</returns>
    internal static Task<SummedUpReactionState?> SummedUpAsync(this IQueryable<DeliveryReaction> reactions, CancellationToken cancellationToken)
        => reactions.Select(ShownState).Select(state => (SummedUpReactionState?)state).MinAsync(cancellationToken);
}
