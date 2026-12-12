namespace Geopilot.Pipeline.Channels.Kafka;

/// <summary>
/// How the Kafka channel logs in with username and password (SASL).
/// </summary>
internal enum KafkaMechanism
{
    /// <summary>
    /// SASL/PLAIN, the password goes to the broker as it is, which is why a login needs TLS.
    /// </summary>
    Plain,

    /// <summary>
    /// SASL/SCRAM-SHA-256.
    /// </summary>
    ScramSha256,

    /// <summary>
    /// SASL/SCRAM-SHA-512.
    /// </summary>
    ScramSha512,
}
