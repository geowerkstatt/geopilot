using Geopilot.Api.Models;
using Geopilot.Pipeline;
using Microsoft.EntityFrameworkCore;
using System.Linq.Expressions;

namespace Geopilot.Api.Processing;

/// <summary>
/// Decides whether a run of the execution protocol is alive, settled or dead, and whether read paths may answer for it.
/// All time comparisons use the database clock, never the clock of the instance.
/// </summary>
public static class Liveness
{
    /// <summary>How often an instance records that it is still processing a run.</summary>
    // shortcut: fixed interval, make it configurable if a deployment needs a different load on the database.
    public static readonly TimeSpan HeartbeatInterval = TimeSpan.FromSeconds(30);

    /// <summary>A run without a heartbeat for this long is considered dead.</summary>
    // shortcut: fixed; a multiple of HeartbeatInterval so a missed beat kills no run, and above AbortAfter.
    public static readonly TimeSpan DeadAfter = TimeSpan.FromMinutes(3);

    /// <summary>An instance without a successful write for this long stops its own run.</summary>
    // shortcut: fixed, must stay below DeadAfter so an instance stops before others declare its run dead.
    public static readonly TimeSpan AbortAfter = TimeSpan.FromSeconds(150);

    /// <summary>
    /// Runs that are not settled and whose last heartbeat is younger than <see cref="DeadAfter"/>.
    /// <paramref name="deliveries"/> must include soft-deleted deliveries (<c>IgnoreQueryFilters()</c>).
    /// </summary>
    public static IQueryable<Recording> WhereAlive(this IQueryable<Recording> runs, IQueryable<Delivery> deliveries) =>
        runs.Where(Alive(deliveries));

    /// <summary>
    /// Runs that are settled: terminal, unless a submission attempt whose data allow a delivery its starter may make has
    /// neither a delivery nor a failure yet. A run that is neither alive nor settled is dead.
    /// <paramref name="deliveries"/> must include soft-deleted deliveries (<c>IgnoreQueryFilters()</c>).
    /// </summary>
    public static IQueryable<Recording> WhereSettled(this IQueryable<Recording> runs, IQueryable<Delivery> deliveries) =>
        runs.Where(Settled(deliveries));

    /// <summary>
    /// Runs that are dead: neither alive nor settled, because their instance stopped beating before the run settled.
    /// <paramref name="deliveries"/> must include soft-deleted deliveries (<c>IgnoreQueryFilters()</c>).
    /// </summary>
    public static IQueryable<Recording> WhereDead(this IQueryable<Recording> runs, IQueryable<Delivery> deliveries) =>
        runs.Where(Dead(deliveries));

    /// <summary>
    /// Runs a read path may answer for: alive, or settled with a <c>TerminalAt</c> within <paramref name="jobRetention"/>.
    /// </summary>
    public static IQueryable<Recording> WhereAnswerable(this IQueryable<Recording> runs, IQueryable<Delivery> deliveries, TimeSpan jobRetention) =>
        runs.Where(Answerable(deliveries, jobRetention));

    /// <summary>
    /// Runs the status read paths may report: answerable (see <see cref="WhereAnswerable"/>), or dead with the last
    /// heartbeat, or the start if it never beat, within <paramref name="jobRetention"/>. The cleanup ends a dead run there too.
    /// </summary>
    public static IQueryable<Recording> WhereReportable(this IQueryable<Recording> runs, IQueryable<Delivery> deliveries, TimeSpan jobRetention)
    {
        Expression<Func<Recording, bool>> diedWithinRetention = r => (r.HeartbeatAt ?? r.StartedAt) > DateTime.UtcNow - jobRetention;
        var run = Expression.Parameter(typeof(Recording), "r");
        var body = Expression.OrElse(
            Expression.Invoke(Answerable(deliveries, jobRetention), run),
            Expression.AndAlso(Expression.Invoke(Dead(deliveries), run), Expression.Invoke(diedWithinRetention, run)));
        return runs.Where(Expression.Lambda<Func<Recording, bool>>(body, run));
    }

    /// <summary>
    /// Finds the run of <paramref name="jobId"/> with its steps and their artifacts, when a read path may answer for it
    /// (see <see cref="WhereAnswerable"/>), otherwise <see langword="null"/>. The result is not tracked.
    /// </summary>
    public static Task<Recording?> FindAnswerableRecordingAsync(this Context context, Guid jobId, TimeSpan jobRetention, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(context);
        return context.Recordings
            .AsNoTracking()
            .Include(r => r.Steps)
            .ThenInclude(s => s.Artifacts)
            .Where(r => r.JobId == jobId)
            .WhereAnswerable(context.Deliveries.IgnoreQueryFilters(), jobRetention)
            .AsSplitQuery()
            .SingleOrDefaultAsync(cancellationToken);
    }

    /// <summary>
    /// Finds the run of <paramref name="jobId"/> with its steps and their artifacts, when a status read path may report it
    /// (see <see cref="WhereReportable"/>), and whether it is dead; otherwise <see langword="null"/>. The run is not tracked.
    /// </summary>
    public static async Task<ReportableRun?> FindReportableRecordingAsync(this Context context, Guid jobId, TimeSpan jobRetention, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(context);
        var deliveries = context.Deliveries.IgnoreQueryFilters();
        var run = await context.Recordings
            .AsNoTracking()
            .Include(r => r.Steps)
            .ThenInclude(s => s.Artifacts)
            .Where(r => r.JobId == jobId)
            .WhereReportable(deliveries, jobRetention)
            .AsSplitQuery()
            .SingleOrDefaultAsync(cancellationToken);
        if (run is null)
            return null;

        var isDead = await context.Recordings.Where(r => r.Id == run.Id).WhereDead(deliveries).AnyAsync(cancellationToken);
        return new ReportableRun(run, isDead);
    }

    /// <summary>
    /// Refreshes the heartbeat of the runs of <paramref name="jobIds"/> whose heartbeat is still fresh, in a single
    /// statement with the database clock, and returns their job ids. A run whose heartbeat is older than
    /// <see cref="DeadAfter"/>, or that has none, is left as it is and missing from the result, so no instance revives a
    /// run the others consider dead.
    /// </summary>
    internal static async Task<IReadOnlySet<Guid>> RefreshHeartbeatsAsync(this Context context, IReadOnlyCollection<Guid> jobIds, CancellationToken cancellationToken)
    {
        var ids = jobIds.ToArray();

        // Only the heartbeat half of WhereAlive: a held job whose run has settled meanwhile is still being carried out
        // and must not be aborted. A scalar SqlQuery reads its column by the name Value.
        var refreshed = await context.Database
            .SqlQuery<Guid>($"""
                UPDATE "Recordings" SET "HeartbeatAt" = now()
                WHERE "JobId" = ANY({ids}) AND "HeartbeatAt" > now() - {DeadAfter}
                RETURNING "JobId" AS "Value"
                """)
            .ToListAsync(cancellationToken);

        return refreshed.ToHashSet();
    }

    /// <summary>
    /// The name the step gave the download stored as <paramref name="persistedFileName"/> for <paramref name="jobId"/>,
    /// or <see langword="null"/> if the protocol knows no such download. Independent of the answer window: the file
    /// store decides whether the file still exists.
    /// </summary>
    public static Task<string?> FindDownloadNameAsync(this Context context, Guid jobId, string persistedFileName, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(context);
        return context.RecordingArtifacts
            .AsNoTracking()
            .Where(a => a.Kind == ArtifactKind.Download && a.PersistedFileName == persistedFileName && a.Step.Recording.JobId == jobId)
            .Select(a => a.OriginalFileName)
            .FirstOrDefaultAsync(cancellationToken);
    }

    private static Expression<Func<Recording, bool>> Alive(IQueryable<Delivery> deliveries)
    {
        Expression<Func<Recording, bool>> heartbeatIsFresh = r => r.HeartbeatAt != null && r.HeartbeatAt > DateTime.UtcNow - DeadAfter;
        var run = Expression.Parameter(typeof(Recording), "r");
        var body = Expression.AndAlso(
            Expression.Not(Expression.Invoke(Settled(deliveries), run)),
            Expression.Invoke(heartbeatIsFresh, run));
        return Expression.Lambda<Func<Recording, bool>>(body, run);
    }

    private static Expression<Func<Recording, bool>> Dead(IQueryable<Delivery> deliveries)
    {
        var run = Expression.Parameter(typeof(Recording), "r");
        var body = Expression.AndAlso(
            Expression.Not(Expression.Invoke(Settled(deliveries), run)),
            Expression.Not(Expression.Invoke(Alive(deliveries), run)));
        return Expression.Lambda<Func<Recording, bool>>(body, run);
    }

    private static Expression<Func<Recording, bool>> Answerable(IQueryable<Delivery> deliveries, TimeSpan jobRetention)
    {
        Expression<Func<Recording, bool>> settledWithinRetention = r => r.TerminalAt != null && r.TerminalAt > DateTime.UtcNow - jobRetention;
        var run = Expression.Parameter(typeof(Recording), "r");
        var settled = Expression.Invoke(Settled(deliveries), run);
        var body = Expression.OrElse(
            Expression.AndAlso(settled, Expression.Invoke(settledWithinRetention, run)),
            Expression.Invoke(Alive(deliveries), run));
        return Expression.Lambda<Func<Recording, bool>>(body, run);
    }

    // Settled: terminal, unless a submission attempt whose data allow a delivery its starter may make has neither a
    // delivery nor a failure yet. The protocol keeps no failure for an attempt nobody may deliver.
    private static Expression<Func<Recording, bool>> Settled(IQueryable<Delivery> deliveries) =>
        r => r.TerminalState != null
            && !(r.SubmissionMandateKey != null
                && r.PermissionToDeliver == PermissionToDeliver.Permitted
                && (r.TerminalState == ProcessingState.Success || r.TerminalState == ProcessingState.Warning)
                && !deliveries.Any(d => d.JobId == r.JobId)
                && r.DeliveryFailure == null);
}

/// <summary>A run a status read path reports.</summary>
/// <param name="Run">The run with its steps and their artifacts, not tracked.</param>
/// <param name="IsDead">Whether the run was dead (neither alive nor settled) when it was read.</param>
public sealed record ReportableRun(Recording Run, bool IsDead);
