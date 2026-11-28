using Confluent.Kafka;
using Confluent.Kafka.Admin;
using Geopilot.Pipeline.Channels;
using Geopilot.Pipeline.Channels.Kafka;
using Microsoft.Extensions.Logging.Abstractions;

namespace Geopilot.Pipeline.Test.Channels;

/// <summary>
/// Writes to the Kafka broker of the compose file and reads back what arrived: on port 9092 without encryption, on
/// port 9093 with a login (SASL PLAIN) over TLS with the dev certificate. The tests write into a topic of their own.
/// </summary>
[TestClass]
[TestCategory("Integration")]
public class KafkaChannelIntegrationTest
{
    private const string Broker = "localhost:9092";
    private const string SecureBroker = "localhost:9093";

    private static readonly string Topic = $"geopilot-test-{Guid.NewGuid():N}";

    // The dev certificate as CA file: librdkafka on Windows does not trust it from the certificate store. CI creates it
    // only after the build, so the tests look for it next to the solution when they run.
    private static string DevCertificate => Path.Combine(SolutionDirectory(), "certs", "cert.pem");

    [ClassInitialize]
    public static async Task CreateTopicAsync(TestContext context)
    {
        using var admin = new AdminClientBuilder(new AdminClientConfig { BootstrapServers = Broker }).Build();
        await admin.CreateTopicsAsync([new TopicSpecification { Name = Topic, NumPartitions = 1, ReplicationFactor = 1 }]);
    }

    [ClassCleanup]
    public static async Task DeleteTopicAsync()
    {
        using var admin = new AdminClientBuilder(new AdminClientConfig { BootstrapServers = Broker }).Build();
        await admin.DeleteTopicsAsync([Topic]);
    }

    [TestMethod]
    public async Task DeliverAsyncWritesTheMessageWithoutEncryption()
    {
        var delivery = Delivery();
        var channel = new KafkaChannel(Broker, null, null, KafkaEncryption.None, null, null, Topic, NullLogger.Instance);

        var result = await channel.DeliverAsync(delivery, [], CancellationToken.None);

        Assert.IsTrue(result.Delivered, result.Message["en"]);
        Assert.StartsWith($"The message is in the topic <{Topic}>, partition 0, offset ", result.Message["en"]);
        var written = Find(delivery);
        Assert.IsNotNull(written, "The message did not arrive.");
        Assert.AreEqual("42", written.Message.Key);
        Assert.AreEqual(await KafkaChannel.BuildMessageAsync(delivery, [], CancellationToken.None), written.Message.Value);
    }

    [TestMethod]
    public async Task DeliverAsyncLogsInOverTls()
    {
        var delivery = Delivery();
        var channel = new KafkaChannel(SecureBroker, "geopilot", "geopilot", KafkaEncryption.Tls, DevCertificate, KafkaMechanism.Plain, Topic, NullLogger.Instance);

        var result = await channel.DeliverAsync(delivery, [], CancellationToken.None);

        Assert.IsTrue(result.Delivered, result.Message["en"]);
        Assert.IsNotNull(Find(delivery), "The message did not arrive.");
    }

    [TestMethod]
    public async Task DeliverAsyncFailsWithAWrongPassword()
    {
        var channel = new KafkaChannel(SecureBroker, "geopilot", "falsch", KafkaEncryption.Tls, DevCertificate, KafkaMechanism.Plain, Topic, NullLogger.Instance);

        var result = await channel.DeliverAsync(Delivery(), [], CancellationToken.None);

        Assert.IsFalse(result.Delivered);
        Assert.StartsWith($"The message could not be written to the topic <{Topic}> on <{SecureBroker}>:", result.Message["en"]);
        Assert.Contains("Invalid username or password", result.Message["en"], "The message names why the broker refused.");
        Assert.DoesNotContain("falsch", result.Message["en"]);
    }

    [TestMethod]
    public async Task DeliverAsyncFailsForATopicThatDoesNotExist()
    {
        var missing = $"geopilot-missing-{Guid.NewGuid():N}";
        var channel = new KafkaChannel(Broker, null, null, KafkaEncryption.None, null, null, missing, NullLogger.Instance);

        var result = await channel.DeliverAsync(Delivery(), [], CancellationToken.None);

        Assert.IsFalse(result.Delivered);
        Assert.StartsWith($"The message could not be written to the topic <{missing}> on <{Broker}>:", result.Message["en"]);
    }

    private static DeliveryInfo Delivery() => new()
    {
        Id = 42,
        Key = DeliveryInfo.KeyFor(Guid.NewGuid()),
        ReactionId = "kafka",
        DeliveredAt = DateTimeOffset.UtcNow,
        Mandate = new MandateInfo { Id = 7, Name = new Dictionary<string, string> { ["de"] = "Mandat A" } },
        Supplier = new SupplierInfo { Kind = SupplierKind.User, Name = "Lieferant", Email = "lieferant@example.com" },
        StacItemPath = "api/stac/collections/coll_7/items/item_42",
    };

    // Reads the topic from its start and picks the message of the delivery by its job id, which every test draws anew.
    private static ConsumeResult<string, string>? Find(DeliveryInfo delivery)
    {
        using var consumer = new ConsumerBuilder<string, string>(new ConsumerConfig { BootstrapServers = Broker, GroupId = $"geopilot-test-{Guid.NewGuid():N}", EnableAutoCommit = false }).Build();
        consumer.Assign(new TopicPartitionOffset(Topic, 0, Offset.Beginning));

        var deadline = DateTime.UtcNow.AddSeconds(10);
        while (DateTime.UtcNow < deadline)
        {
            var result = consumer.Consume(TimeSpan.FromSeconds(1));
            if (result?.Message?.Value?.Contains(delivery.Key, StringComparison.Ordinal) == true)
                return result;
        }

        return null;
    }

    private static string SolutionDirectory()
    {
        var directory = new DirectoryInfo(AppContext.BaseDirectory);
        while (directory is not null && !File.Exists(Path.Combine(directory.FullName, "Geopilot.slnx")))
            directory = directory.Parent;

        return directory?.FullName ?? throw new InvalidOperationException("The directory of Geopilot.slnx was not found.");
    }
}
