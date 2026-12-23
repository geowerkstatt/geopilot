using Geopilot.Api.FileAccess;
using Geopilot.Api.Models;
using Geopilot.Api.Processing;
using Geopilot.Api.StacServices;
using Geopilot.Pipeline;
using Geopilot.Pipeline.Channels;
using Geopilot.PipelineCore.Pipeline;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Options;
using System.Diagnostics.CodeAnalysis;
using System.Globalization;
using System.Reflection;
using System.Text.Json;

namespace Geopilot.Api.Reactions;

/// <summary>
/// Runs the reactions to deliveries (ADR 0015): claims the due ones from <see cref="ReactionStore"/> one after the
/// other, runs one attempt of each through its channel and reports how it went.
/// </summary>
public class ReactionWorker : BackgroundService
{
    private static readonly LocalizedText StoppedMessage = new Dictionary<string, string>
    {
        { "de", "Der Versuch wurde abgebrochen, weil die Anwendung beendet wurde." },
        { "fr", "La tentative a été interrompue, car l'application s'est arrêtée." },
        { "it", "Il tentativo è stato interrotto perché l'applicazione si è arrestata." },
        { "en", "The attempt was interrupted because the application stopped." },
    };

    private static readonly LocalizedText DeliveryGoneMessage = new Dictionary<string, string>
    {
        { "de", "Die Lieferung existiert nicht mehr." },
        { "fr", "La livraison n'existe plus." },
        { "it", "La consegna non esiste più." },
        { "en", "The delivery no longer exists." },
    };

    private static readonly LocalizedText TimeLimitMessageFormat = new Dictionary<string, string>
    {
        { "de", "Der Versuch hat sein Zeitlimit von {0} überschritten." },
        { "fr", "La tentative a dépassé sa limite de temps de {0}." },
        { "it", "Il tentativo ha superato il suo limite di tempo di {0}." },
        { "en", "The attempt exceeded its time limit of {0}." },
    };

    private static readonly LocalizedText UnexpectedFailureMessageFormat = new Dictionary<string, string>
    {
        { "de", "Der Versuch ist unerwartet gescheitert ({0}), Details stehen im Log." },
        { "fr", "La tentative a échoué de manière inattendue ({0}), les détails se trouvent dans le journal." },
        { "it", "Il tentativo è fallito in modo imprevisto ({0}), i dettagli si trovano nel log." },
        { "en", "The attempt failed unexpectedly ({0}); the log has the details." },
    };

    // The value is the refusal of the channel, untranslated, as the checks at the start and of a mandate report it.
    private static readonly LocalizedText ChannelRefusedMessageFormat = new Dictionary<string, string>
    {
        { "de", "Der Kanal konnte nicht erstellt werden: {0}" },
        { "fr", "Le canal n'a pas pu être créé: {0}" },
        { "it", "Non è stato possibile creare il canale: {0}" },
        { "en", "The channel could not be created: {0}" },
    };

    private readonly IServiceScopeFactory scopeFactory;
    private readonly ReactionStore store;
    private readonly DeliveryReactionOptions options;
    private readonly IOptionsMonitor<PipelineOptions> pipelineOptions;
    private readonly string resourcesDirectory;
    private readonly ILoggerFactory loggerFactory;
    private readonly ILogger<ReactionWorker> logger;

    /// <summary>
    /// Initializes a new instance of the <see cref="ReactionWorker"/> class.
    /// </summary>
    public ReactionWorker(
        IServiceScopeFactory scopeFactory,
        ReactionStore store,
        IOptions<DeliveryReactionOptions> options,
        IOptionsMonitor<PipelineOptions> pipelineOptions,
        IDirectoryProvider directoryProvider,
        ILoggerFactory loggerFactory,
        ILogger<ReactionWorker> logger)
    {
        ArgumentNullException.ThrowIfNull(options);
        ArgumentNullException.ThrowIfNull(directoryProvider);

        this.scopeFactory = scopeFactory;
        this.store = store;
        this.options = options.Value;
        this.pipelineOptions = pipelineOptions;
        this.resourcesDirectory = directoryProvider.ResourcesDirectory;
        this.loggerFactory = loggerFactory;
        this.logger = logger;
    }

    /// <inheritdoc />
    protected override async Task ExecuteAsync(CancellationToken stoppingToken)
    {
        logger.LogInformation("ReactionWorker started. Poll interval: {PollInterval}, time limit: {TimeLimit}.", options.PollInterval, options.TimeLimit);

        // shortcut: one attempt at a time per instance, so a channel that uses up its time limit holds up the others
        // that long. Run attempts side by side once an installation needs it.
        using var timer = new PeriodicTimer(options.PollInterval);
        do
        {
            await RunDueReactionsAsync(stoppingToken);
        }
        while (await timer.WaitForNextTickAsync(stoppingToken));
    }

    /// <summary>
    /// Runs one attempt of every reaction that is due, until none is left.
    /// </summary>
    internal async Task RunDueReactionsAsync(CancellationToken stoppingToken)
    {
        try
        {
            while (!stoppingToken.IsCancellationRequested)
            {
                if (!await RunNextAsync(stoppingToken))
                    return;
            }
        }
        catch (Exception ex) when (!stoppingToken.IsCancellationRequested)
        {
            // An unreachable database must not stop the application; the next poll tries again.
            logger.LogError(ex, "Running the due delivery reactions failed.");
        }
    }

    /// <summary>
    /// Claims the reaction that has been due the longest and runs one attempt of it.
    /// </summary>
    /// <returns>Whether a reaction was due.</returns>
    internal async Task<bool> RunNextAsync(CancellationToken stoppingToken)
    {
        using var scope = scopeFactory.CreateScope();
        var context = scope.ServiceProvider.GetRequiredService<Context>();
        var reaction = await store.ClaimNextAsync(context, stoppingToken);
        if (reaction is null)
            return false;

        logger.LogInformation("Attempt {Attempt} of the delivery reaction {ReactionId} of delivery {DeliveryId} starts with the channel {Implementation}.", reaction.Attempts, reaction.ReactionId, reaction.DeliveryId, reaction.Implementation);

        // The time limit runs from the claim like the lock, so the lock outlasts the attempt by its margin however long
        // the database takes before the channel starts. Kept until the report, so a channel that ignores its token
        // still sees it cancelled.
        using var timeLimit = CancellationTokenSource.CreateLinkedTokenSource(stoppingToken);
        timeLimit.CancelAfter(options.TimeLimit);

        // The base configuration is read anew for every attempt, so a changed base directory or password applies to
        // reactions that are already waiting. One factory per attempt, so the configuration the protocol records and
        // the channel that runs read the same.
        var channelFactory = new DeliveryChannelFactory(pipelineOptions.CurrentValue.ChannelConfigs, resourcesDirectory);
        var config = DescribeConfig(channelFactory, reaction);

        var recorder = scope.ServiceProvider.GetRequiredService<IRecorder>();
        await recorder.RecordReactionAttemptStartedAsync(reaction, config);
        var result = await AttemptAsync(context, scope.ServiceProvider.GetRequiredService<IAssetFileStore>(), channelFactory, reaction, timeLimit.Token, stoppingToken);

        ReactionState? state;
        try
        {
            // Reported even while the application stops, so an interrupted attempt does not hold its reaction until its
            // lock runs out.
            state = result.Delivered
                ? await store.CompleteAsync(context, reaction, result.Message, CancellationToken.None)
                : await store.FailAsync(context, reaction, result.Message, CancellationToken.None);
        }
        catch (Exception ex)
        {
            // The reaction stays running until its lock runs out and then runs again or gives up, and its protocol entry
            // keeps the outcome unknown: only this entry tells what the attempt did.
            logger.LogError(ex, "The outcome of attempt {Attempt} of the delivery reaction {ReactionId} of delivery {DeliveryId} could not be saved. Delivered: {Delivered}. {Message}", reaction.Attempts, reaction.ReactionId, reaction.DeliveryId, result.Delivered, result.Message.GetDisplayText());
            return true;
        }

        await recorder.RecordReactionAttemptFinishedAsync(reaction, config, state, result.Message);
        LogOutcome(reaction, result.Message.GetDisplayText(), state);
        return true;
    }

    /// <summary>
    /// Runs one attempt of a claimed reaction. Whatever goes wrong becomes a failed attempt with a reason the operators
    /// can read, so the attempt is always reported.
    /// </summary>
    private async Task<ChannelResult> AttemptAsync(Context context, IAssetFileStore assetStore, DeliveryChannelFactory channelFactory, DeliveryReaction reaction, CancellationToken timeLimit, CancellationToken stoppingToken)
    {
        try
        {
            var delivery = await ReadDeliveryAsync(context, reaction, timeLimit);
            if (delivery is null)
                return ChannelResult.Failure(DeliveryGoneMessage);

            if (!TryCreateChannel(channelFactory, reaction, out var channel, out var refusal))
                return ChannelResult.Failure(refusal);

            var files = delivery.Files
                .Select(file => (IDeliveryFile)new AssetFile(assetStore, delivery.JobId, file.Name, file.Sha256, file.DownloadPath))
                .ToList();

            // WaitAsync gives up on a channel that does not honour its token.
            // shortcut: such a channel keeps running in the background after its attempt has failed.
            return await channel.DeliverAsync(delivery.Info, files, timeLimit).WaitAsync(timeLimit);
        }
        catch (OperationCanceledException) when (stoppingToken.IsCancellationRequested)
        {
            return ChannelResult.Failure(StoppedMessage);
        }
        catch (Exception ex) when (ex is OperationCanceledException or TimeoutException)
        {
            return ChannelResult.Failure(TimeLimitMessageFormat.Format(options.TimeLimit));
        }
        catch (Exception ex)
        {
            logger.LogError(ex, "Attempt {Attempt} of the delivery reaction {ReactionId} of delivery {DeliveryId} failed unexpectedly.", reaction.Attempts, reaction.ReactionId, reaction.DeliveryId);

            // Only the type: the text of an exception can name internal paths or hosts, and the message is kept for the
            // retention of the protocol and shown to administrators.
            return ChannelResult.Failure(UnexpectedFailureMessageFormat.Format(ex.GetType().Name));
        }
    }

    /// <summary>
    /// Describes what the channel of the attempt runs with, for the protocol: <see langword="null"/> for an unknown
    /// channel, whose attempt then fails with the reason. Never throws, because recording the attempt must not keep it
    /// from running.
    /// </summary>
    private IReadOnlyDictionary<string, RecordedConfigValue>? DescribeConfig(DeliveryChannelFactory channelFactory, DeliveryReaction reaction)
    {
        try
        {
            return channelFactory.DescribeConfig(reaction.Implementation, reaction.Config.Config, reaction.Config.Mandate.ToParameterization());
        }
        catch (InvalidOperationException)
        {
            return null;
        }
        catch (Exception ex)
        {
            logger.LogWarning(ex, "The configuration of attempt {Attempt} of the delivery reaction {ReactionId} of delivery {DeliveryId} could not be recorded.", reaction.Attempts, reaction.ReactionId, reaction.DeliveryId);
            return null;
        }
    }

    /// <summary>
    /// Creates the channel of a reaction from its snapshot and the base configuration the factory reads, with a logger
    /// that names the attempt.
    /// </summary>
    private bool TryCreateChannel(DeliveryChannelFactory channelFactory, DeliveryReaction reaction, [NotNullWhen(true)] out IDeliveryChannel? channel, [NotNullWhen(false)] out LocalizedText? refusal)
    {
        try
        {
            var channelLogger = PrefixedLogger
                .Builder()
                .Logger(loggerFactory.CreateLogger(reaction.Implementation))
                .DeliveryId(reaction.DeliveryId)
                .ReactionId(reaction.ReactionId)
                .Attempt(reaction.Attempts)
                .Build();
            channel = channelFactory.Create(reaction.Implementation, reaction.Config.Config, reaction.Config.Mandate.ToParameterization(), channelLogger);
            refusal = null;
            return true;
        }
        catch (InvalidOperationException ex)
        {
            refusal = ChannelRefusedMessageFormat.Format(ex.Message);
        }
        catch (TargetInvocationException ex)
        {
            // The constructor of the channel refused a value, such as a subfolder outside the base directory.
            refusal = ChannelRefusedMessageFormat.Format((ex.InnerException ?? ex).Message);
        }

        channel = null;
        return false;
    }

    /// <summary>
    /// Reads what the channel learns about the delivery, anew for every attempt, so the personal data of the supplier
    /// never goes into the reaction.
    /// </summary>
    private static async Task<DeliveryToForward?> ReadDeliveryAsync(Context context, DeliveryReaction reaction, CancellationToken cancellationToken)
    {
        var delivery = await context.Deliveries
            .AsNoTracking()
            .Where(d => d.Id == reaction.DeliveryId)
            .Select(d => new
            {
                d.Id,
                d.JobId,
                d.Date,
                d.Partial,
                PrecursorDeliveryId = EF.Property<int?>(d, "PrecursorDeliveryId"),
                d.Comment,
                MandateId = d.Mandate.Id,
                MandateName = d.Mandate.Name,
                MandateKey = d.Mandate.Key,
                UserName = d.DeliveredByUser == null ? null : d.DeliveredByUser.FullName,
                UserEmail = d.DeliveredByUser == null ? null : d.DeliveredByUser.Email,
                ClientName = d.DeliveredByClient == null ? null : d.DeliveredByClient.Name,
                ResponsibleUsers = context.MachineClients
                    .Where(c => c.Id == d.DeliveredByClientId)
                    .SelectMany(c => c.ResponsibleUsers)
                    .Where(u => u.State == UserState.Active)
                    .OrderBy(u => u.Id)
                    .Select(u => new ResponsibleUserInfo(u.FullName, u.Email))
                    .ToList(),
                d.Metadata,
                Files = d.Assets.OrderBy(a => a.Id).Select(a => new { a.Id, a.SanitizedFilename, a.FileHash }).ToList(),
            })
            .SingleOrDefaultAsync(cancellationToken);
        if (delivery is null)
            return null;

        var info = new DeliveryInfo
        {
            Id = delivery.Id,
            Key = DeliveryInfo.KeyFor(delivery.JobId),
            ReactionId = reaction.ReactionId,
            DeliveredAt = new DateTimeOffset(DateTime.SpecifyKind(delivery.Date, DateTimeKind.Utc)),
            Partial = delivery.Partial,
            PrecursorDeliveryId = delivery.PrecursorDeliveryId,
            Comment = string.IsNullOrEmpty(delivery.Comment) ? null : delivery.Comment,
            Mandate = new MandateInfo { Id = delivery.MandateId, Name = delivery.MandateName, Key = delivery.MandateKey },
            Supplier = delivery.UserName is not null
                ? new SupplierInfo { Kind = SupplierKind.User, Name = delivery.UserName, Email = string.IsNullOrEmpty(delivery.UserEmail) ? null : delivery.UserEmail }
                : new SupplierInfo { Kind = SupplierKind.MachineClient, Name = delivery.ClientName ?? string.Empty, ResponsibleUsers = delivery.ResponsibleUsers },
            Metadata = ToMetadataInfo(delivery.Metadata),
            StacItemPath = StacConverter.ItemPath(delivery.MandateId, delivery.Id),
        };
        var files = delivery.Files.Select(file => (Name: file.SanitizedFilename, Sha256: Convert.ToHexStringLower(file.FileHash), DownloadPath: StacConverter.AssetPath(file.Id))).ToList();
        return new DeliveryToForward(delivery.JobId, info, files);
    }

    // Only fields with a value go to the channel; the stored value is already normalized for its type.
    private static List<MetadataInfo> ToMetadataInfo(IEnumerable<DeliveredMetadataField> fields)
    {
        var infos = new List<MetadataInfo>();
        foreach (var field in fields)
        {
            if (field.Value is not { } value || value.ValueKind == JsonValueKind.Null)
                continue;

            infos.Add(field.Type switch
            {
                MetadataFieldType.Text => new MetadataInfo { Title = field.Title, Texts = [value.GetString() ?? string.Empty] },
                MetadataFieldType.TextList => new MetadataInfo { Title = field.Title, Texts = value.EnumerateArray().Select(entry => entry.GetString() ?? string.Empty).ToList() },
                MetadataFieldType.Selection => ToSelectionInfo(field, value.GetString() ?? string.Empty),
                MetadataFieldType.IntegerNumber or MetadataFieldType.DecimalNumber => new MetadataInfo { Title = field.Title, Number = value.GetDecimal() },
                MetadataFieldType.Date => new MetadataInfo { Title = field.Title, Date = DateOnly.ParseExact(value.GetString() ?? string.Empty, "yyyy-MM-dd", CultureInfo.InvariantCulture) },
                _ => throw new InvalidOperationException($"The metadata field {field.Id} has the unknown type {field.Type}."),
            });
        }

        return infos;
    }

    private static MetadataInfo ToSelectionInfo(DeliveredMetadataField field, string optionId)
    {
        var option = field.Options?.FirstOrDefault(candidate => candidate.Id == optionId);
        return option is null
            ? new MetadataInfo { Title = field.Title, Texts = [optionId] }
            : new MetadataInfo { Title = field.Title, Option = option.Title };
    }

    private void LogOutcome(DeliveryReaction reaction, string message, ReactionState? state)
    {
        switch (state)
        {
            case ReactionState.Done:
                logger.LogInformation("The delivery reaction {ReactionId} of delivery {DeliveryId} is done: {Message}", reaction.ReactionId, reaction.DeliveryId, message);
                break;
            case ReactionState.Pending:
                logger.LogWarning(
                    "Attempt {Attempt} of the delivery reaction {ReactionId} of delivery {DeliveryId} failed, the next one starts {Wait} after it started: {Message}",
                    reaction.Attempts,
                    reaction.ReactionId,
                    reaction.DeliveryId,
                    options.EffectiveRetryDelays[reaction.Attempts - 1],
                    message);
                break;
            case ReactionState.Error when reaction.Kind == ReactionKind.Transfer:
                logger.LogError("The transfer {ReactionId} of delivery {DeliveryId} gave up after {Attempts} attempts: {Message}", reaction.ReactionId, reaction.DeliveryId, reaction.Attempts, message);
                break;
            case ReactionState.Error:
                // A notification that gave up leaves the state of the delivery as it is.
                logger.LogWarning("The notification {ReactionId} of delivery {DeliveryId} gave up after {Attempts} attempts: {Message}", reaction.ReactionId, reaction.DeliveryId, reaction.Attempts, message);
                break;
            default:
                logger.LogWarning("The delivery reaction {ReactionId} of delivery {DeliveryId} no longer belonged to its attempt when the attempt reported: {Message}", reaction.ReactionId, reaction.DeliveryId, message);
                break;
        }
    }

    /// <summary>
    /// What an attempt forwards: the files of the delivery, which the job it comes from keeps, and what the channel
    /// learns about it.
    /// </summary>
    private sealed record DeliveryToForward(Guid JobId, DeliveryInfo Info, IReadOnlyList<(string Name, string Sha256, string DownloadPath)> Files);

    /// <summary>
    /// A delivered file in the asset directory of its job, which the channel can only read.
    /// </summary>
    private sealed class AssetFile : IDeliveryFile
    {
        private readonly IAssetFileStore assetStore;
        private readonly Guid jobId;

        public AssetFile(IAssetFileStore assetStore, Guid jobId, string name, string sha256, string downloadPath)
        {
            this.assetStore = assetStore;
            this.jobId = jobId;
            Name = name;
            Sha256 = sha256;
            DownloadPath = downloadPath;
        }

        public string Name { get; }

        public string Sha256 { get; }

        public string DownloadPath { get; }

        public Task<Stream> OpenReadAsync(CancellationToken cancellationToken) => Task.FromResult(assetStore.OpenFile(jobId, Name));

        public Task<long> GetSizeAsync(CancellationToken cancellationToken) => assetStore.GetSizeAsync(jobId, Name, cancellationToken);
    }
}
