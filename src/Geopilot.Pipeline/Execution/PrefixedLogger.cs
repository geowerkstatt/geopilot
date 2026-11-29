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

    internal class PrefixedLoggerBuilder
    {
        private ILogger? logger;
        private Guid? jobId;
        private string? pipelineId;
        private string? stepId;
        private int? deliveryId;
        private string? reactionId;
        private int? attempt;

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

        public PrefixedLoggerBuilder DeliveryId(int deliveryId)
        {
            this.deliveryId = deliveryId;
            return this;
        }

        public PrefixedLoggerBuilder ReactionId(string reactionId)
        {
            this.reactionId = reactionId;
            return this;
        }

        public PrefixedLoggerBuilder Attempt(int attempt)
        {
            this.attempt = attempt;
            return this;
        }

        public PrefixedLogger Build()
        {
            var jobIdPrefix = jobId != null ? $"JobId: {jobId}" : string.Empty;
            var stepIdPrefix = !string.IsNullOrEmpty(stepId) ? $"Step-Id: {stepId}" : string.Empty;
            var pipelineIdPrefix = !string.IsNullOrEmpty(pipelineId) ? $"Pipeline-Id: {pipelineId}" : string.Empty;
            var deliveryIdPrefix = deliveryId != null ? string.Create(CultureInfo.InvariantCulture, $"DeliveryId: {deliveryId}") : string.Empty;
            var reactionIdPrefix = !string.IsNullOrEmpty(reactionId) ? $"ReactionId: {reactionId}" : string.Empty;
            var attemptPrefix = attempt != null ? string.Create(CultureInfo.InvariantCulture, $"Attempt: {attempt}") : string.Empty;
            var messagePrefix = string.Join(", ", new[] { jobIdPrefix, pipelineIdPrefix, stepIdPrefix, deliveryIdPrefix, reactionIdPrefix, attemptPrefix }.Where(s => !string.IsNullOrEmpty(s)));
            return new PrefixedLogger(logger ?? throw new InvalidOperationException("Logger must be provided"), messagePrefix);
        }
    }
}
