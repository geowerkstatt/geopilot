using Confluent.Kafka;
using Geopilot.PipelineCore.Pipeline;
using Geopilot.PipelineCore.Pipeline.Process;
using Microsoft.Extensions.Logging;
using System.Globalization;

namespace Geopilot.Pipeline.Channels.Kafka;

/// <summary>
/// Writes a message about a forwarded delivery into a Kafka topic: everything a channel learns about the delivery
/// except the content of the files and the addresses of the supplier, the files by name, size, hash and download path,
/// and the path of its STAC item (<see cref="DeliveryMessage"/>).
/// The base configuration provides the brokers and the login, the pipeline definition or the mandate the topic. The key
/// of the message is the id of the delivery: a repeated attempt may write the message once more, and the reader
/// recognizes it by that id.
/// </summary>
internal sealed class KafkaChannel : IDeliveryChannel
{
    // Below the time limit of an attempt, so a broker that does not answer fails the attempt with the reason of Kafka.
    private const int MessageTimeoutMs = 30_000;

    private static readonly LocalizedText WrittenMessageFormat = new Dictionary<string, string>
    {
        { "de", "Die Nachricht steht im Topic <{0}>, Partition {1}, Offset {2}." },
        { "fr", "Le message se trouve dans le topic <{0}>, partition {1}, offset {2}." },
        { "it", "Il messaggio si trova nel topic <{0}>, partizione {1}, offset {2}." },
        { "en", "The message is in the topic <{0}>, partition {1}, offset {2}." },
    };

    // The last value is what Kafka reported, untranslated.
    private static readonly LocalizedText WriteFailedMessageFormat = new Dictionary<string, string>
    {
        { "de", "Die Nachricht konnte nicht ins Topic <{0}> auf <{1}> geschrieben werden: {2}" },
        { "fr", "Le message n'a pas pu être écrit dans le topic <{0}> sur <{1}>: {2}" },
        { "it", "Non è stato possibile scrivere il messaggio nel topic <{0}> su <{1}>: {2}" },
        { "en", "The message could not be written to the topic <{0}> on <{1}>: {2}" },
    };

    private readonly string bootstrapServers;
    private readonly string? username;
    private readonly string? password;
    private readonly KafkaEncryption encryption;
    private readonly string? caLocation;
    private readonly KafkaMechanism? mechanism;
    private readonly string topic;
    private readonly ILogger logger;

    /// <summary>
    /// Initializes a new instance of the <see cref="KafkaChannel"/> class.
    /// </summary>
    /// <param name="bootstrapServers">The brokers to start from, as <c>host:port</c>, separated by commas.</param>
    /// <param name="username">The user to log in with, or <see langword="null"/> to connect without a login.</param>
    /// <param name="password">The password of the user.</param>
    /// <param name="encryption">How the connection is secured, TLS when not set.</param>
    /// <param name="caLocation">A PEM file with the certificates to trust instead of the certificate store of the
    /// system, such as the one of an internal CA.</param>
    /// <param name="mechanism">How the channel logs in; required with a login.</param>
    /// <param name="topic">The topic the message goes to. It must exist: the channel never creates one.</param>
    /// <param name="logger">The logger of the attempt.</param>
    /// <exception cref="ArgumentException">A value is missing, the login is incomplete or unencrypted, or the CA file
    /// does not exist or is set without encryption.</exception>
    public KafkaChannel(
        [BaseConfigValue] string bootstrapServers,
        [BaseConfigValue] string? username,
        [SecretConfigValue] string? password,
        [BaseConfigValue] KafkaEncryption? encryption,
        [BaseConfigValue] string? caLocation,
        [BaseConfigValue] KafkaMechanism? mechanism,
        [MandateValue] string topic,
        ILogger logger)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(bootstrapServers);
        ArgumentException.ThrowIfNullOrWhiteSpace(topic);

        // shortcut: a login with username and password only; client certificates or OAuth once a broker demands them.
        if (string.IsNullOrEmpty(username) != string.IsNullOrEmpty(password))
            throw new ArgumentException("A login needs both a username and a password.", nameof(username));

        var login = !string.IsNullOrEmpty(username);
        if (login && mechanism is null)
            throw new ArgumentException("A login needs a mechanism: Plain, ScramSha256 or ScramSha512.", nameof(mechanism));
        if (!login && mechanism is not null)
            throw new ArgumentException("A mechanism needs a login with username and password.", nameof(mechanism));

        this.encryption = encryption ?? KafkaEncryption.Tls;
        if (login && this.encryption == KafkaEncryption.None)
            throw new ArgumentException("A login needs an encrypted connection: set the encryption to Tls.", nameof(encryption));

        // An empty value counts as none, like an empty username.
        if (string.IsNullOrWhiteSpace(caLocation))
            caLocation = null;
        if (caLocation is not null && this.encryption == KafkaEncryption.None)
            throw new ArgumentException("A CA file needs an encrypted connection: set the encryption to Tls.", nameof(caLocation));
        if (caLocation is not null && !File.Exists(caLocation))
            throw new ArgumentException($"The CA file <{caLocation}> does not exist.", nameof(caLocation));

        this.bootstrapServers = bootstrapServers;
        this.caLocation = caLocation;
        this.username = login ? username : null;
        this.password = login ? password : null;
        this.mechanism = mechanism;
        this.topic = topic;
        this.logger = logger;
    }

    /// <inheritdoc />
    public async Task<ChannelResult> DeliverAsync(DeliveryInfo delivery, IReadOnlyList<IDeliveryFile> files, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(delivery);
        ArgumentNullException.ThrowIfNull(files);

        Error? cause = null;
        try
        {
            // Built in here: the size of a file comes from the store, and a file that is gone fails the attempt with its reason.
            var message = new Message<string, string> { Key = delivery.Id.ToString(CultureInfo.InvariantCulture), Value = await BuildMessageAsync(delivery, files, cancellationToken).ConfigureAwait(false) };

            // shortcut: one producer per attempt; one shared by all attempts once the throughput asks for it.
            // librdkafka retries a refused login until the message times out, and only the error handler learns why.
            using var producer = new ProducerBuilder<string, string>(BuildProducerConfig())
                .SetErrorHandler((_, error) => Volatile.Write(ref cause, error))
                .SetLogHandler((_, line) => Log(line))
                .Build();
            var written = await producer.ProduceAsync(topic, message, cancellationToken).ConfigureAwait(false);
            return ChannelResult.Success(WrittenMessageFormat.Format(written.Topic, written.Partition.Value, written.Offset.Value));
        }
        catch (KafkaException ex)
        {
            var reason = Volatile.Read(ref cause) is { } last ? $"{ex.Error.Reason} ({last.Reason})" : ex.Error.Reason;
            return ChannelResult.Failure(WriteFailedMessageFormat.Format(topic, bootstrapServers, reason));
        }
        catch (Exception ex) when (ex is InvalidOperationException or IOException or UnauthorizedAccessException)
        {
            // librdkafka refuses a configuration it cannot use when the producer is built, such as a CA file without a
            // certificate, and the store cannot tell the size of a file it no longer holds or may not read.
            return ChannelResult.Failure(WriteFailedMessageFormat.Format(topic, bootstrapServers, ex.Message));
        }
    }

    /// <summary>
    /// Builds the message about a delivery and its files.
    /// </summary>
    internal static async Task<string> BuildMessageAsync(DeliveryInfo delivery, IReadOnlyList<IDeliveryFile> files, CancellationToken cancellationToken)
        => (await DeliveryMessage.FromAsync(delivery, files, cancellationToken).ConfigureAwait(false)).ToJson();

    /// <summary>
    /// Builds the configuration of the producer: written once all replicas have the message, never twice by the
    /// producer itself, and never into a topic that does not exist yet.
    /// </summary>
    internal ProducerConfig BuildProducerConfig()
    {
        var saslMechanism = mechanism is { } chosen ? ToSaslMechanism(chosen) : (SaslMechanism?)null;
        return new ProducerConfig
        {
            BootstrapServers = bootstrapServers,
            SecurityProtocol = encryption == KafkaEncryption.None
                ? SecurityProtocol.Plaintext
                : saslMechanism is null ? SecurityProtocol.Ssl : SecurityProtocol.SaslSsl,
            SslCaLocation = caLocation,
            SaslMechanism = saslMechanism,
            SaslUsername = username,
            SaslPassword = password,
            Acks = Acks.All,
            EnableIdempotence = true,
            AllowAutoCreateTopics = false,
            MessageTimeoutMs = MessageTimeoutMs,
        };
    }

    // Without this, librdkafka writes the line to stderr. What it calls an error is a warning here: it keeps trying, and
    // whether the attempt failed is for whoever runs it to say.
    private void Log(LogMessage line)
        => logger.Log((LogLevel)Math.Min(line.LevelAs(LogLevelType.MicrosoftExtensionsLogging), (int)LogLevel.Warning), "librdkafka {Facility}: {Message}", line.Facility, line.Message);

    private static SaslMechanism ToSaslMechanism(KafkaMechanism mechanism) => mechanism switch
    {
        KafkaMechanism.Plain => SaslMechanism.Plain,
        KafkaMechanism.ScramSha256 => SaslMechanism.ScramSha256,
        KafkaMechanism.ScramSha512 => SaslMechanism.ScramSha512,
        _ => throw new ArgumentOutOfRangeException(nameof(mechanism), mechanism, null),
    };
}
