using Microsoft.Extensions.Logging;
using System.Globalization;

namespace Geopilot.Pipeline;

/// <summary>
/// Writes in front of every line what it belongs to: the job, pipeline and step of a processing, or the delivery,
/// reaction and attempt of a reaction.
/// </summary>
internal sealed class PrefixedLogger : ILogger
{
    private readonly ILogger innerLogger;
    private readonly string messagePrefix;

    private PrefixedLogger(ILogger innerLogger, string messagePrefix)
    {
        this.innerLogger = innerLogger;
        this.messagePrefix = messagePrefix;
    }

    public IDisposable? BeginScope<TState>(TState state)
        where TState : notnull
    {
        return innerLogger.BeginScope(state);
    }

    public bool IsEnabled(LogLevel logLevel)
    {
        return innerLogger.IsEnabled(logLevel);
    }

    public void Log<TState>(
        LogLevel logLevel,
        EventId eventId,
        TState state,
        Exception? exception,
        Func<TState, Exception?, string> formatter)
    {
        if (!innerLogger.IsEnabled(logLevel))
        {
            return;
        }

        var message = formatter(state, exception);
        innerLogger.Log(
            logLevel,
            eventId,
            $"[{messagePrefix}] {message}",
            exception,
            static (s, _) => s);
    }

    public static PrefixedLoggerBuilder Builder()
    {
        return new PrefixedLoggerBuilder();
    }

    /// <summary>
    /// Creates the logger of one attempt of a delivery reaction, which names the delivery, the reaction and the attempt
    /// in front of every line.
    /// </summary>
    public static PrefixedLogger ForReactionAttempt(ILogger logger, int deliveryId, string reactionId, int attempt)
        => new(logger, string.Create(CultureInfo.InvariantCulture, $"DeliveryId: {deliveryId}, ReactionId: {reactionId}, Attempt: {attempt}"));

    internal class PrefixedLoggerBuilder
    {
        private ILogger? logger;
        private Guid? jobId;
        private string? pipelineId;
        private string? stepId;

        public PrefixedLoggerBuilder Logger(ILogger logger)
        {
            this.logger = logger;
            return this;
        }

        public PrefixedLoggerBuilder JobId(Guid jobId)
        {
            this.jobId = jobId;
            return this;
        }

        public PrefixedLoggerBuilder PipelineId(string pipelineId)
        {
            this.pipelineId = pipelineId;
            return this;
        }

        public PrefixedLoggerBuilder StepId(string stepId)
        {
            this.stepId = stepId;
            return this;
        }

        public PrefixedLogger Build()
        {
            var jobIdPrevix = jobId != null ? $"JobId: {jobId}" : string.Empty;
            var stepIdPrevix = !string.IsNullOrEmpty(stepId) ? $"Step-Id: {stepId}" : string.Empty;
            var pipelineIdPrevix = !string.IsNullOrEmpty(pipelineId) ? $"Pipeline-Id: {pipelineId}" : string.Empty;
            var messagePrefix = string.Join(", ", new[] { jobIdPrevix, pipelineIdPrevix, stepIdPrevix }.Where(s => !string.IsNullOrEmpty(s)));
            return new PrefixedLogger(logger ?? throw new InvalidOperationException("Logger must be provided"), messagePrefix);
        }
    }
}
