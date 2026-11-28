using Confluent.Kafka;
using Geopilot.Pipeline.Channels;
using Geopilot.Pipeline.Channels.Kafka;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Logging.Abstractions;
using Moq;
using System.Text.Json.Nodes;

namespace Geopilot.Pipeline.Test.Channels;

[TestClass]
public class KafkaChannelTest
{
    private static readonly DeliveryInfo Delivery = new()
    {
        Id = 42,
        Key = DeliveryInfo.KeyFor(Guid.Parse("0b8e5c2a-6f1d-4a7e-9a51-2c3d4e5f6a7b")),
        ReactionId = "kafka",
        DeliveredAt = new DateTimeOffset(2026, 11, 28, 10, 0, 0, TimeSpan.Zero),
        Partial = false,
        PrecursorDeliveryId = 41,
        Comment = "Nachlieferung Ortsteil Rohr",
        Mandate = new MandateInfo { Id = 7, Key = "nutzungsplanung", Name = new Dictionary<string, string> { ["de"] = "Nutzungsplanung", ["fr"] = "Plan d'affectation" } },
        Supplier = new SupplierInfo { Kind = SupplierKind.User, Name = "Erika Muster", Email = "erika.muster@example.com" },
        Metadata =
        [
            new MetadataInfo { Title = new Dictionary<string, string> { ["de"] = "Gemeinde" }, Texts = ["Aarau"] },
            new MetadataInfo { Title = new Dictionary<string, string> { ["de"] = "Nutzung" }, Option = new Dictionary<string, string> { ["de"] = "Wohnzone" } },
            new MetadataInfo { Title = new Dictionary<string, string> { ["de"] = "Fläche" }, Number = 12.5m },
            new MetadataInfo { Title = new Dictionary<string, string> { ["de"] = "Stichtag" }, Date = new DateOnly(2026, 11, 27) },
        ],
        StacItemPath = "api/stac/collections/coll_7/items/item_42",
    };

    private static readonly IReadOnlyList<IDeliveryFile> Files =
    [
        new ListedFile("Nutzungsplanung.xtf", 48213, "ba7816bf8f01cfea414140de5dae2223b00361a396177a9cb410ff61f20015ad", "api/v1/delivery/assets/108"),
    ];

    [TestMethod]
    public async Task BuildMessageCarriesTheDeliveryAndNamesItsFilesWithoutAddresses()
    {
        var message = await KafkaChannel.BuildMessageAsync(Delivery, Files, CancellationToken.None);

        AssertJson(
            """
            {
              "deliveryId": 42,
              "deliveryKey": "aab2d3f323e338973ac2d561d34740ecd09c37d0e543a0cb05c2f645bccb1fd6",
              "deliveredAt": "2026-11-28T10:00:00+00:00",
              "mandate": { "id": 7, "key": "nutzungsplanung", "name": { "de": "Nutzungsplanung", "fr": "Plan d'affectation" } },
              "supplier": { "kind": "user", "name": "Erika Muster" },
              "partial": false,
              "precursorDeliveryId": 41,
              "comment": "Nachlieferung Ortsteil Rohr",
              "metadata": [
                { "title": { "de": "Gemeinde" }, "texts": ["Aarau"] },
                { "title": { "de": "Nutzung" }, "option": { "de": "Wohnzone" } },
                { "title": { "de": "Fläche" }, "number": 12.5 },
                { "title": { "de": "Stichtag" }, "date": "2026-11-27" }
              ],
              "files": [
                { "name": "Nutzungsplanung.xtf", "size": 48213, "sha256": "ba7816bf8f01cfea414140de5dae2223b00361a396177a9cb410ff61f20015ad", "downloadPath": "api/v1/delivery/assets/108" }
              ],
              "stacItemPath": "api/stac/collections/coll_7/items/item_42"
            }
            """,
            message);
        Assert.Contains("Fläche", message, "Umlauts stay readable for whoever looks at the topic.");
        Assert.Contains("Plan d'affectation", message, "So do apostrophes: the message is JSON for a topic, never part of an HTML page.");
    }

    [TestMethod]
    public async Task BuildMessageLeavesOutWhatIsNotSet()
    {
        var delivery = Delivery with
        {
            Partial = null,
            PrecursorDeliveryId = null,
            Comment = null,
            Mandate = new MandateInfo { Id = 7, Name = new Dictionary<string, string> { ["de"] = "Nutzungsplanung" } },
            Supplier = new SupplierInfo { Kind = SupplierKind.MachineClient, Name = "Fachschale", ResponsibleUsers = [new("Betrieb Fachschale", "betrieb@example.com")] },
            Metadata = [],
        };

        var message = await KafkaChannel.BuildMessageAsync(delivery, [], CancellationToken.None);

        AssertJson(
            """
            {
              "deliveryId": 42,
              "deliveryKey": "aab2d3f323e338973ac2d561d34740ecd09c37d0e543a0cb05c2f645bccb1fd6",
              "deliveredAt": "2026-11-28T10:00:00+00:00",
              "mandate": { "id": 7, "name": { "de": "Nutzungsplanung" } },
              "supplier": { "kind": "machineClient", "name": "Fachschale" },
              "metadata": [],
              "files": [],
              "stacItemPath": "api/stac/collections/coll_7/items/item_42"
            }
            """,
            message);
    }

    [TestMethod]
    [DataRow("geopilot", null, "Plain", true, "A login needs both a username and a password. (Parameter 'username')", DisplayName = "Username without password")]
    [DataRow("geopilot", "geheim", null, true, "A login needs a mechanism: Plain, ScramSha256 or ScramSha512. (Parameter 'mechanism')", DisplayName = "Login without mechanism")]
    [DataRow(null, null, "Plain", true, "A mechanism needs a login with username and password. (Parameter 'mechanism')", DisplayName = "Mechanism without login")]
    [DataRow("geopilot", "geheim", "Plain", false, "A login needs an encrypted connection: set the encryption to Tls. (Parameter 'encryption')", DisplayName = "Login without encryption")]
    public void ConstructorRefusesAnInvalidLogin(string? username, string? password, string? mechanism, bool encrypted, string expected)
    {
        var encryption = encrypted ? KafkaEncryption.Tls : KafkaEncryption.None;
        var exception = Assert.ThrowsExactly<ArgumentException>(() => new KafkaChannel("broker:9093", username, password, encryption, null, mechanism is null ? null : Enum.Parse<KafkaMechanism>(mechanism), "geopilot.deliveries", NullLogger.Instance));

        Assert.AreEqual(expected, exception.Message);
    }

    [TestMethod]
    public void BuildProducerConfigLogsInOverTls()
    {
        var channel = new KafkaChannel("broker:9093", "geopilot", "geheim", null, null, KafkaMechanism.ScramSha512, "geopilot.deliveries", NullLogger.Instance);

        var config = channel.BuildProducerConfig();

        Assert.AreEqual(SecurityProtocol.SaslSsl, config.SecurityProtocol);
        Assert.AreEqual(SaslMechanism.ScramSha512, config.SaslMechanism);
        Assert.AreEqual("geopilot", config.SaslUsername);
        Assert.AreEqual("geheim", config.SaslPassword);
    }

    [TestMethod]
    public void BuildProducerConfigUsesTlsWithoutALogin()
    {
        var channel = new KafkaChannel("broker:9093", null, null, KafkaEncryption.Tls, null, null, "geopilot.deliveries", NullLogger.Instance);

        var config = channel.BuildProducerConfig();

        Assert.AreEqual(SecurityProtocol.Ssl, config.SecurityProtocol);
        Assert.IsNull(config.SaslMechanism);
    }

    [TestMethod]
    [DataRow(false, "A CA file needs an encrypted connection: set the encryption to Tls. (Parameter 'caLocation')", DisplayName = "CA file without encryption")]
    [DataRow(true, "The CA file <missing-ca.pem> does not exist. (Parameter 'caLocation')", DisplayName = "CA file that does not exist")]
    public void ConstructorRefusesAnUnusableCaFile(bool encrypted, string expected)
    {
        var encryption = encrypted ? KafkaEncryption.Tls : KafkaEncryption.None;
        var exception = Assert.ThrowsExactly<ArgumentException>(() => new KafkaChannel("broker:9093", null, null, encryption, "missing-ca.pem", null, "geopilot.deliveries", NullLogger.Instance));

        Assert.AreEqual(expected, exception.Message);
    }

    [TestMethod]
    public void BuildProducerConfigTrustsTheCaFile()
    {
        var caFile = Path.GetTempFileName();
        try
        {
            var channel = new KafkaChannel("broker:9093", null, null, KafkaEncryption.Tls, caFile, null, "geopilot.deliveries", NullLogger.Instance);

            var config = channel.BuildProducerConfig();

            Assert.AreEqual(caFile, config.SslCaLocation);
        }
        finally
        {
            File.Delete(caFile);
        }
    }

    [TestMethod]
    [DataRow("", DisplayName = "Empty")]
    [DataRow(" ", DisplayName = "Blank")]
    public void BuildProducerConfigTakesAnEmptyCaFileAsNone(string caLocation)
    {
        var channel = new KafkaChannel("broker:9092", null, null, KafkaEncryption.None, caLocation, null, "geopilot.deliveries", NullLogger.Instance);

        Assert.IsNull(channel.BuildProducerConfig().SslCaLocation);
    }

    [TestMethod]
    public async Task DeliverAsyncNamesTheReasonWhenTheCaFileHoldsNoCertificate()
    {
        var caFile = Path.GetTempFileName();
        try
        {
            await File.WriteAllTextAsync(caFile, "not a certificate");
            var channel = new KafkaChannel("broker:9093", null, null, KafkaEncryption.Tls, caFile, null, "geopilot.deliveries", NullLogger.Instance);

            var result = await channel.DeliverAsync(Delivery, [], CancellationToken.None);

            Assert.IsFalse(result.Delivered);
            Assert.Contains("ssl.ca.location", result.Message["en"]);
        }
        finally
        {
            File.Delete(caFile);
        }
    }

    [TestMethod]
    public async Task DeliverAsyncNamesTheReasonWhenAFileIsGone()
    {
        var channel = new KafkaChannel("broker:9092", null, null, KafkaEncryption.None, null, null, "geopilot.deliveries", NullLogger.Instance);

        var result = await channel.DeliverAsync(Delivery, [new GoneFile("Nutzungsplanung.xtf")], CancellationToken.None);

        Assert.IsFalse(result.Delivered);
        Assert.Contains("Nutzungsplanung.xtf is gone.", result.Message["en"]);
    }

    [TestMethod]
    public void BuildProducerConfigConnectsInPlainTextWithoutEncryption()
    {
        var channel = new KafkaChannel("broker:9092", null, null, KafkaEncryption.None, null, null, "geopilot.deliveries", NullLogger.Instance);

        var config = channel.BuildProducerConfig();

        Assert.AreEqual(SecurityProtocol.Plaintext, config.SecurityProtocol);
    }

    [TestMethod]
    public void BuildProducerConfigWaitsForTheBrokerAndCreatesNoTopic()
    {
        var channel = new KafkaChannel("broker-1:9093,broker-2:9093", null, null, null, null, null, "geopilot.deliveries", NullLogger.Instance);

        var config = channel.BuildProducerConfig();

        Assert.AreEqual("broker-1:9093,broker-2:9093", config.BootstrapServers);
        Assert.AreEqual(Acks.All, config.Acks);
        Assert.IsTrue(config.EnableIdempotence);
        Assert.IsFalse(config.AllowAutoCreateTopics);
    }

    [TestMethod]
    public async Task DeliverAsyncLogsWhatLibrdkafkaReportsAsAWarningAtMost()
    {
        // Nothing listens on port 1. librdkafka reports the refused connection as an error and keeps trying until the
        // message times out, so the test ends the attempt as soon as the line is in the log.
        var logged = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var loggerMock = new Mock<ILogger>();
        loggerMock
            .Setup(logger => logger.Log(
                LogLevel.Warning,
                It.IsAny<EventId>(),
                It.Is<It.IsAnyType>((state, _) => $"{state}".StartsWith("librdkafka FAIL: ", StringComparison.Ordinal) && $"{state}".Contains("127.0.0.1:1", StringComparison.Ordinal)),
                null,
                It.IsAny<Func<It.IsAnyType, Exception?, string>>()))
            .Callback(() => logged.TrySetResult());
        var channel = new KafkaChannel("127.0.0.1:1", null, null, KafkaEncryption.None, null, null, "geopilot.deliveries", loggerMock.Object);
        using var attempt = new CancellationTokenSource();

        var delivering = channel.DeliverAsync(Delivery, [], attempt.Token);
        var first = await Task.WhenAny(logged.Task, Task.Delay(TimeSpan.FromSeconds(20)));
        await attempt.CancelAsync();
        await Assert.ThrowsAsync<OperationCanceledException>(() => delivering);

        Assert.AreSame(logged.Task, first, "The refused connection did not reach the logger as a warning.");
    }

    private static void AssertJson(string expected, string actual)
        => Assert.IsTrue(JsonNode.DeepEquals(JsonNode.Parse(expected), JsonNode.Parse(actual)), $"Unexpected message: {actual}");

    // The channel names the files and never reads them.
    private sealed record ListedFile(string Name, long Size, string Sha256, string DownloadPath) : IDeliveryFile
    {
        public Task<long> GetSizeAsync(CancellationToken cancellationToken) => Task.FromResult(Size);

        public Task<Stream> OpenReadAsync(CancellationToken cancellationToken)
            => throw new InvalidOperationException("The Kafka channel reads no file.");
    }

    // The size of a file comes from the store, which no longer holds this one.
    private sealed record GoneFile(string Name) : IDeliveryFile
    {
        public Task<long> GetSizeAsync(CancellationToken cancellationToken)
            => throw new FileNotFoundException($"{Name} is gone.");

        public string Sha256 => string.Empty;

        public string DownloadPath => string.Empty;

        public Task<Stream> OpenReadAsync(CancellationToken cancellationToken)
            => throw new InvalidOperationException("The Kafka channel reads no file.");
    }
}
