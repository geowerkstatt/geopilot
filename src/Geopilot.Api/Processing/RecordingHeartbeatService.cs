namespace Geopilot.Api.Processing;

/// <summary>
/// Keeps the runs of the jobs this instance holds and has not aborted alive (see <see cref="Liveness"/>): every
/// <see cref="Liveness.HeartbeatInterval"/> it refreshes their heartbeat in one statement, with the database clock. It
/// refreshes only runs the database still considers alive and aborts the job of every other one, so an instance that
/// stood still for longer than <see cref="Liveness.DeadAfter"/> never revives a run another instance may already have
/// started again. When the heartbeat cannot be written, it aborts every job it holds no later than
/// <see cref="Liveness.AbortAfter"/> after the last success, measured with the monotonic clock of the instance, so before
/// the others consider their runs dead: no statement may run past that limit.
/// </summary>
public class RecordingHeartbeatService : BackgroundService
{
    private readonly JobLifecycle lifecycle;
    private readonly IServiceScopeFactory serviceScopeFactory;
    private readonly TimeProvider timeProvider;
    private readonly ILogger<RecordingHeartbeatService> logger;

    // A timestamp of the time provider, so a step of the wall clock does not move it. Only the ticks touch it, and
    // they run one after the other.
    private long lastSuccess;

    /// <summary>
    /// Initializes a new instance of the <see cref="RecordingHeartbeatService"/> class.
    /// </summary>
    public RecordingHeartbeatService(JobLifecycle lifecycle, IServiceScopeFactory serviceScopeFactory, TimeProvider timeProvider, ILogger<RecordingHeartbeatService> logger)
    {
        ArgumentNullException.ThrowIfNull(timeProvider);

        this.lifecycle = lifecycle;
        this.serviceScopeFactory = serviceScopeFactory;
        this.timeProvider = timeProvider;
        this.logger = logger;
        lastSuccess = timeProvider.GetTimestamp();
    }

    /// <inheritdoc/>
    protected override async Task ExecuteAsync(CancellationToken stoppingToken)
    {
        using var timer = new PeriodicTimer(Liveness.HeartbeatInterval, timeProvider);
        while (await timer.WaitForNextTickAsync(stoppingToken))
        {
            try
            {
                await TickAsync(stoppingToken);
            }
            catch (Exception ex) when (!stoppingToken.IsCancellationRequested)
            {
                // An exception that escaped would stop the host, and with it every job of the instance.
                logger.LogError(ex, "The heartbeat of the held jobs failed unexpectedly; the next tick tries again.");
            }
        }
    }

    /// <summary>
    /// Refreshes the runs of the held jobs that are not aborted once and aborts the jobs whose run is no longer alive, or
    /// all of them when a failure leaves the next tick no time before <see cref="Liveness.AbortAfter"/> after the last
    /// success.
    /// </summary>
    internal async Task TickAsync(CancellationToken cancellationToken)
    {
        // Taken before the statement: the heartbeat it writes is younger, so the time measured from here is never short.
        var started = timeProvider.GetTimestamp();

        // An aborted job is left to die: nobody runs it any more, and its upload may be started again.
        var jobIds = lifecycle.HeldJobIds.Where(jobId => lifecycle.AbortReasonOf(jobId) is null).ToList();
        if (jobIds.Count == 0)
        {
            // Nothing is kept alive, so nothing can be lost while the database is away.
            lastSuccess = started;
            return;
        }

        IReadOnlySet<Guid> refreshed;
        try
        {
            // At most one interval and never past the limit, so a statement that hangs fails by then.
            var timeLeft = Liveness.AbortAfter - timeProvider.GetElapsedTime(lastSuccess, started);
            var statementTimeout = TimeSpan.FromTicks(Math.Clamp(timeLeft.Ticks, 0, Liveness.HeartbeatInterval.Ticks));
            using var budget = new CancellationTokenSource(statementTimeout, timeProvider);
            using var timeout = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken, budget.Token);
            refreshed = await BeatAsync(jobIds, timeout.Token);
        }
        catch (Exception ex) when (!cancellationToken.IsCancellationRequested)
        {
            // The next tick comes within one interval and gets only the time left until the limit. A failure that
            // leaves it none has to abort now, before the others may consider the runs dead.
            var sinceLastSuccess = timeProvider.GetElapsedTime(lastSuccess);
            if (sinceLastSuccess + Liveness.HeartbeatInterval < Liveness.AbortAfter)
            {
                logger.LogWarning(ex, "The heartbeat of {Count} jobs could not be written; the last success started {Elapsed} ago.", jobIds.Count, sinceLastSuccess);
                return;
            }

            logger.LogError(ex, "No heartbeat could be written for {Elapsed}; aborting all {Count} jobs of this instance before the others consider their runs dead.", sinceLastSuccess, jobIds.Count);
            lifecycle.Abort(jobIds, "database unreachable");

            // Nothing is kept alive any more, as when no job is held, so a job started from now on gets its own time.
            lastSuccess = started;
            return;
        }

        lastSuccess = started;

        var lost = jobIds.Where(jobId => !refreshed.Contains(jobId)).ToList();
        foreach (var jobId in lost)
            logger.LogError("The database considers the run of job <{JobId}> dead; aborting the job.", jobId);

        lifecycle.Abort(lost, JobLifecycle.HeartbeatLost);
    }

    /// <summary>
    /// Refreshes the heartbeat of the runs of <paramref name="jobIds"/> that are still alive, once and without retries,
    /// and returns their job ids (see <see cref="Liveness.RefreshHeartbeatsAsync"/>).
    /// </summary>
    internal async Task<IReadOnlySet<Guid>> BeatAsync(IReadOnlyCollection<Guid> jobIds, CancellationToken cancellationToken)
    {
        using var scope = serviceScopeFactory.CreateScope();
        return await scope.ServiceProvider.GetRequiredService<Context>().RefreshHeartbeatsAsync(jobIds, cancellationToken);
    }
}
