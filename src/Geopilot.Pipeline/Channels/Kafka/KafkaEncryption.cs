namespace Geopilot.Pipeline.Channels.Kafka;

/// <summary>
/// How the Kafka channel secures its connection to the brokers.
/// </summary>
internal enum KafkaEncryption
{
    /// <summary>
    /// Connects with TLS and checks the certificate of the broker.
    /// </summary>
    Tls,

    /// <summary>
    /// Connects unencrypted, only without a login, such as to a broker in the own network.
    /// </summary>
    None,
}
