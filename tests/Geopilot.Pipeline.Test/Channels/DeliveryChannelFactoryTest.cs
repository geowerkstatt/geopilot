using Geopilot.Pipeline.Channels;
using Geopilot.Pipeline.Config;
using Geopilot.PipelineCore.Pipeline;
using Geopilot.PipelineCore.Pipeline.Process;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Logging.Abstractions;
using Moq;
using System.Text.Json;

namespace Geopilot.Pipeline.Test.Channels;

[TestClass]
public class DeliveryChannelFactoryTest
{
    private const string TargetChannel = "Geopilot.Pipeline.Test.Channels.TargetChannel";
    private const string SwitchChannel = "Geopilot.Pipeline.Test.Channels.SwitchChannel";
    private const string TemplateChannel = "Geopilot.Pipeline.Test.Channels.TemplateChannel";
    private const string RefusingChannel = "Geopilot.Pipeline.Test.Channels.RefusingChannel";
    private const string MaskedChannel = "Geopilot.Pipeline.Test.Channels.MaskedChannel";
    private const string OptionalTemplateChannel = "Geopilot.Pipeline.Test.Channels.OptionalTemplateChannel";
    private const string LoggingChannel = "Geopilot.Pipeline.Test.Channels.LoggingChannel";

    private static readonly Dictionary<string, Parameterization> BaseConfigs = new()
    {
        [TargetChannel] = new Parameterization { ["target"] = "/drop" },
    };

    [TestMethod]
    public void ValidateAcceptsAChannelWhoseValuesAreAllProvided()
    {
        var factory = new DeliveryChannelFactory(BaseConfigs);

        Assert.IsEmpty(factory.Validate(TargetChannel, null, ["folder"]));
    }

    [TestMethod]
    public void ValidateAcceptsAMandateValueTheDefinitionSets()
    {
        var factory = new DeliveryChannelFactory(BaseConfigs);

        Assert.IsEmpty(factory.Validate(TargetChannel, new Parameterization { ["folder"] = "fixed" }, []));
    }

    [TestMethod]
    public void ValidateAcceptsABaseValueTheDefinitionProvidesInstead()
    {
        var factory = new DeliveryChannelFactory(new Dictionary<string, Parameterization>());

        Assert.IsEmpty(factory.Validate(TargetChannel, new Parameterization { ["target"] = "/drop" }, ["folder"]));
    }

    [TestMethod]
    public void ValidateLeavesMissingValuesUncheckedWithoutABaseConfiguration()
    {
        var factory = new DeliveryChannelFactory(null);

        Assert.IsEmpty(factory.Validate(TargetChannel, null, []));
    }

    [TestMethod]
    public void ValidateRejectsAnUnknownImplementation()
    {
        var factory = new DeliveryChannelFactory(BaseConfigs);

        var error = Assert.ContainsSingle(factory.Validate("Geopilot.Pipeline.Test.Channels.Missing", null, []));
        Assert.AreEqual("Channel <Geopilot.Pipeline.Test.Channels.Missing> is unknown.", error);
    }

    [TestMethod]
    public void ValidateRejectsATypeThatIsNoChannel()
    {
        var factory = new DeliveryChannelFactory(BaseConfigs);

        var error = Assert.ContainsSingle(factory.Validate("Geopilot.Pipeline.Test.Channels.NoChannel", null, []));
        Assert.AreEqual("<Geopilot.Pipeline.Test.Channels.NoChannel> is not a delivery channel.", error);
    }

    [TestMethod]
    public void ValidateRejectsAChannelWithTwoConstructors()
    {
        var factory = new DeliveryChannelFactory(BaseConfigs);

        var error = Assert.ContainsSingle(factory.Validate("Geopilot.Pipeline.Test.Channels.TwoConstructorsChannel", null, []));
        Assert.AreEqual("Channel <Geopilot.Pipeline.Test.Channels.TwoConstructorsChannel> has 2 public constructors. A Channel must have exactly one public constructor.", error);
    }

    [TestMethod]
    [DataRow("timeoutSeconds", DisplayName = "Unmarked parameter")]
    [DataRow("unknown", DisplayName = "No parameter at all")]
    public void ValidateRejectsAMandateKeyTheChannelDoesNotMark(string key)
    {
        var factory = new DeliveryChannelFactory(BaseConfigs);

        var error = Assert.ContainsSingle(factory.Validate(TargetChannel, null, ["folder", key]));
        Assert.AreEqual($"Channel <{TargetChannel}>: the mandate value '{key}' is not a constructor parameter marked [MandateValue].", error);
    }

    [TestMethod]
    public void ValidateRejectsAConfigKeyNoParameterTakes()
    {
        var factory = new DeliveryChannelFactory(BaseConfigs);

        var error = Assert.ContainsSingle(factory.Validate(TargetChannel, new Parameterization { ["subfoldr"] = "typo" }, ["folder"]));
        Assert.AreEqual($"Channel <{TargetChannel}>: the default_config key 'subfoldr' is not a constructor parameter.", error);
    }

    [TestMethod]
    public void ValidateRejectsAConfigValueThatDoesNotConvert()
    {
        var factory = new DeliveryChannelFactory(BaseConfigs);

        var error = Assert.ContainsSingle(factory.Validate(TargetChannel, new Parameterization { ["timeoutSeconds"] = "soon" }, ["folder"]));
        Assert.AreEqual("Channel initialization: The configured value <\"soon\"> for parameter <timeoutSeconds> cannot be converted to type <Int32?>.", error);
    }

    [TestMethod]
    public void ValidateRejectsARequiredMandateValueNobodyProvides()
    {
        var factory = new DeliveryChannelFactory(BaseConfigs);

        var error = Assert.ContainsSingle(factory.Validate(TargetChannel, null, []));
        Assert.AreEqual($"Channel <{TargetChannel}>: the parameter 'folder' has no value. Set it in default_config or declare it in mandate_config.", error);
    }

    [TestMethod]
    public void ValidateRejectsAMissingBaseValue()
    {
        var factory = new DeliveryChannelFactory(new Dictionary<string, Parameterization>());

        var error = Assert.ContainsSingle(factory.Validate(TargetChannel, null, ["folder"]));
        Assert.AreEqual("Channel initialization: No suitable parameter found for parameter of type <String> and name <target>. Parameter is not nullable, cannot initialize channel.", error);
    }

    [TestMethod]
    public void ValidateRejectsABaseValueThatDoesNotConvert()
    {
        var factory = new DeliveryChannelFactory(new Dictionary<string, Parameterization>
        {
            [TargetChannel] = new Parameterization { ["target"] = "/drop", ["timeoutSeconds"] = "soon" },
        });

        var error = Assert.ContainsSingle(factory.Validate(TargetChannel, null, ["folder"]));
        Assert.AreEqual("Channel initialization: The configured value <\"soon\"> for parameter <timeoutSeconds> cannot be converted to type <Int32?>.", error);
    }

    [TestMethod]
    public void ValidateRejectsAMandateValueOfAnotherType()
    {
        var factory = new DeliveryChannelFactory(null);

        var error = Assert.ContainsSingle(factory.Validate("Geopilot.Pipeline.Test.Channels.CountChannel", null, ["count"]));
        Assert.AreEqual("Channel <Geopilot.Pipeline.Test.Channels.CountChannel>: the parameter 'count' is marked [MandateValue] but takes Int32. A mandate value is a text (string), a list of texts (IReadOnlyList<string>) or a switch (bool).", error);
    }

    [TestMethod]
    public void ValidateAcceptsASwitchAsMandateValue()
    {
        var factory = new DeliveryChannelFactory(null);

        Assert.IsEmpty(factory.Validate(SwitchChannel, null, ["copyToSupplier", "confirmed"]));
    }

    [TestMethod]
    public void ValidateRejectsAMandateValueTheDefinitionSets()
    {
        var factory = new DeliveryChannelFactory(BaseConfigs);

        var error = Assert.ContainsSingle(factory.Validate(TargetChannel, new Parameterization { ["folder"] = "fixed" }, ["folder"]));
        Assert.AreEqual($"Channel <{TargetChannel}>: the mandate value 'folder' is already set in default_config. A value comes either from the pipeline definition or from the mandate.", error);
    }

    [TestMethod]
    public void ValidateRejectsABaseConfigValueTheDefinitionSets()
    {
        var factory = new DeliveryChannelFactory(null);

        var error = Assert.ContainsSingle(factory.Validate("Geopilot.Pipeline.Test.Channels.BaseOnlyChannel", new Parameterization { ["password"] = "in the definition" }, []));
        Assert.AreEqual("Channel <Geopilot.Pipeline.Test.Channels.BaseOnlyChannel>: the parameter 'password' is marked [BaseConfigValue] and can only be set in the base configuration (Pipeline:ChannelConfigs), not in the pipeline definition.", error);
    }

    [TestMethod]
    public void ValidateRejectsTheBaseDirectoryOfAFileDropInTheDefinition()
    {
        var factory = new DeliveryChannelFactory(null);

        var error = Assert.ContainsSingle(factory.Validate("Geopilot.Pipeline.Channels.FileDrop.FileDropChannel", new Parameterization { ["baseDirectory"] = "/drop", ["subfolder"] = "mandate-a" }, []));
        Assert.Contains("'baseDirectory' is marked [BaseConfigValue]", error);
    }

    [TestMethod]
    public void CreateBindsBaseAndMandateValues()
    {
        var factory = new DeliveryChannelFactory(BaseConfigs);

        var channel = factory.Create(TargetChannel, null, new Parameterization
        {
            ["folder"] = "mandate-a",
            ["recipients"] = new List<object> { "a@example.com", "b@example.com" },
        });

        var target = Assert.IsInstanceOfType<TargetChannel>(channel);
        Assert.AreEqual("/drop", target.Target);
        Assert.AreEqual("mandate-a", target.Folder);
        CollectionAssert.AreEqual(new[] { "a@example.com", "b@example.com" }, target.Recipients?.ToArray());
        Assert.IsNull(target.TimeoutSeconds);
    }

    [TestMethod]
    public void CreateBindsTheValuesOfTheDefinition()
    {
        var factory = new DeliveryChannelFactory(BaseConfigs);

        var channel = factory.Create(TargetChannel, new Parameterization { ["folder"] = "fixed", ["timeoutSeconds"] = "30" }, null);

        var target = Assert.IsInstanceOfType<TargetChannel>(channel);
        Assert.AreEqual("fixed", target.Folder);
        Assert.AreEqual(30, target.TimeoutSeconds);
    }

    [TestMethod]
    public void CreateTakesNothingButMandateValuesFromTheMandate()
    {
        var factory = new DeliveryChannelFactory(new Dictionary<string, Parameterization>());

        var exception = Assert.ThrowsExactly<InvalidOperationException>(() =>
            factory.Create(TargetChannel, null, new Parameterization { ["folder"] = "mandate-a", ["target"] = "/elsewhere" }));
        Assert.Contains("name <target>", exception.Message);
    }

    [TestMethod]
    public void CreatePrefersTheBaseConfigurationOverTheDefinition()
    {
        var factory = new DeliveryChannelFactory(BaseConfigs);

        var channel = factory.Create(TargetChannel, new Parameterization { ["folder"] = "fixed", ["target"] = "/elsewhere" }, null);

        Assert.AreEqual("/drop", Assert.IsInstanceOfType<TargetChannel>(channel).Target);
    }

    [TestMethod]
    public void CreateRefusesAMissingRequiredValue()
    {
        var factory = new DeliveryChannelFactory(BaseConfigs);

        var exception = Assert.ThrowsExactly<InvalidOperationException>(() => factory.Create(TargetChannel, null, null));
        Assert.AreEqual("Channel initialization: No suitable parameter found for parameter of type <String> and name <folder>. Parameter is not nullable, cannot initialize channel.", exception.Message);
    }

    [TestMethod]
    public void DescribeMandateValuesTellsATextFromAListAndARequiredValueFromAnOptionalOne()
    {
        var values = new DeliveryChannelFactory(null).DescribeMandateValues(TargetChannel);

        Assert.HasCount(2, values);
        Assert.AreEqual((MandateValueType.Text, true), values["folder"]);
        Assert.AreEqual((MandateValueType.TextList, false), values["recipients"]);
    }

    [TestMethod]
    public void DescribeMandateValuesTellsASwitch()
    {
        var values = new DeliveryChannelFactory(null).DescribeMandateValues(SwitchChannel);

        Assert.AreEqual((MandateValueType.Switch, false), values["copyToSupplier"]);
        Assert.AreEqual((MandateValueType.Switch, true), values["confirmed"]);
    }

    [TestMethod]
    public void CreateBindsASwitchFromTheJsonOfTheMandate()
    {
        var factory = new DeliveryChannelFactory(null);

        var channel = factory.Create(SwitchChannel, null, new Parameterization
        {
            ["copyToSupplier"] = JsonSerializer.SerializeToElement(true),
            ["confirmed"] = JsonSerializer.SerializeToElement(false),
        });

        var switches = Assert.IsInstanceOfType<SwitchChannel>(channel);
        Assert.IsTrue(switches.CopyToSupplier);
        Assert.IsFalse(switches.Confirmed);
    }

    [TestMethod]
    public void CreateLeavesAnOptionalSwitchUnsetWithoutAValue()
    {
        var channel = new DeliveryChannelFactory(null).Create(SwitchChannel, null, new Parameterization { ["confirmed"] = JsonSerializer.SerializeToElement(true) });

        Assert.IsNull(Assert.IsInstanceOfType<SwitchChannel>(channel).CopyToSupplier);
    }

    [TestMethod]
    public void CreateHandsTheLoggerToTheChannel()
    {
        var logger = Mock.Of<ILogger>();

        var channel = new DeliveryChannelFactory(null).Create(LoggingChannel, new Parameterization { ["target"] = "/drop" }, null, logger);

        Assert.AreSame(logger, Assert.IsInstanceOfType<LoggingChannel>(channel).Logger);
    }

    [TestMethod]
    public void CreateGivesTheChannelANullLoggerWithoutOne()
    {
        var channel = new DeliveryChannelFactory(null).Create(LoggingChannel, new Parameterization { ["target"] = "/drop" }, null);

        Assert.AreSame(NullLogger.Instance, Assert.IsInstanceOfType<LoggingChannel>(channel).Logger);
    }

    [TestMethod]
    public void ValidateDoesNotAskForTheLogger()
    {
        var factory = new DeliveryChannelFactory(new Dictionary<string, Parameterization> { [LoggingChannel] = new Parameterization { ["target"] = "/drop" } });

        Assert.IsEmpty(factory.Validate(LoggingChannel, null, []));
    }

    [TestMethod]
    public void ValidateRejectsALoggerKeyInTheDefinition()
    {
        var factory = new DeliveryChannelFactory(null);

        var error = Assert.ContainsSingle(factory.Validate(LoggingChannel, new Parameterization { ["target"] = "/drop", ["logger"] = "console" }, []));

        Assert.AreEqual($"Channel <{LoggingChannel}>: the default_config key 'logger' is not a constructor parameter.", error);
    }

    [TestMethod]
    public void DescribeConfigLeavesTheLoggerOut()
    {
        var factory = new DeliveryChannelFactory(new Dictionary<string, Parameterization> { [LoggingChannel] = new Parameterization { ["logger"] = "console" } });

        var config = factory.DescribeConfig(LoggingChannel, new Parameterization { ["target"] = "/drop" }, null);

        Assert.IsFalse(config.ContainsKey("logger"));
    }

    [TestMethod]
    public void ValidateAcceptsAFileBelowTheResourcesDirectory()
    {
        var factory = new DeliveryChannelFactory(BaseConfigs, CreateResourcesDirectory());

        Assert.IsEmpty(factory.Validate(TemplateChannel, new Parameterization { ["template"] = "vorlagen/info.html" }, []));
    }

    [TestMethod]
    public void ValidateAcceptsAFileTheBaseConfigurationNames()
    {
        var factory = new DeliveryChannelFactory(
            new Dictionary<string, Parameterization> { [TemplateChannel] = new Parameterization { ["template"] = "vorlagen/info.html" } },
            CreateResourcesDirectory());

        Assert.IsEmpty(factory.Validate(TemplateChannel, null, []));
    }

    [TestMethod]
    [DataRow("vorlagen/fehlt.html", "Channel initialization: Parameter <template> references file <vorlagen/fehlt.html>, which does not exist below the resources directory.", DisplayName = "Missing file")]
    [DataRow("../info.html", "File '../info.html' resolves outside the resources directory.", DisplayName = "Outside the resources directory")]
    public void ValidateRejectsAFileTheResourcesDirectoryDoesNotHold(string path, string expected)
    {
        var factory = new DeliveryChannelFactory(BaseConfigs, CreateResourcesDirectory());

        var error = Assert.ContainsSingle(factory.Validate(TemplateChannel, new Parameterization { ["template"] = path }, []));
        Assert.AreEqual(expected, error);
    }

    [TestMethod]
    public void ValidateRejectsAFileWithoutAResourcesDirectory()
    {
        var factory = new DeliveryChannelFactory(BaseConfigs);

        var error = Assert.ContainsSingle(factory.Validate(TemplateChannel, new Parameterization { ["template"] = "vorlagen/info.html" }, []));
        Assert.AreEqual("Channel initialization: Parameter <template> references file <vorlagen/info.html>, but no resources directory is configured.", error);
    }

    [TestMethod]
    public void ValidateRejectsAFileForAParameterThatTakesNoText()
    {
        var factory = new DeliveryChannelFactory(BaseConfigs, CreateResourcesDirectory());

        var error = Assert.ContainsSingle(factory.Validate("Geopilot.Pipeline.Test.Channels.NumericTemplateChannel", new Parameterization { ["template"] = "vorlagen/info.html" }, []));
        Assert.AreEqual("Channel initialization: Parameter <template> is marked [ResourceFile] but takes <Int32>. A resource file is passed as its text, so the parameter must take a string.", error);
    }

    [TestMethod]
    public void CreateBindsTheTextOfAFileFromTheJsonOfTheSnapshot()
    {
        var factory = new DeliveryChannelFactory(null, CreateResourcesDirectory());

        // The snapshot of a reaction is read back from JSON, so the path arrives as a JsonElement and not as a string.
        var channel = factory.Create(TemplateChannel, new Parameterization { ["template"] = JsonSerializer.SerializeToElement("vorlagen/info.html") }, null);

        Assert.AreEqual("<title>Neue Lieferung</title>", Assert.IsInstanceOfType<TemplateChannel>(channel).Template);
    }

    [TestMethod]
    public void ValidateBuildsTheChannelOnceToShowWhatItsConstructorRefuses()
    {
        var factory = new DeliveryChannelFactory(new Dictionary<string, Parameterization>());

        var error = Assert.ContainsSingle(factory.Validate(RefusingChannel, new Parameterization { ["mode"] = "refuse", ["folder"] = "fest" }, []));
        Assert.AreEqual("Channel <Geopilot.Pipeline.Test.Channels.RefusingChannel>: The mode <refuse> is refused.", error);
    }

    [TestMethod]
    public void ValidateBuildsNoChannelThatNeedsAValueFromTheMandate()
    {
        var factory = new DeliveryChannelFactory(new Dictionary<string, Parameterization>());

        // Without the folder of a mandate the channel cannot be built, so only saving a mandate shows the refusal.
        Assert.IsEmpty(factory.Validate(RefusingChannel, new Parameterization { ["mode"] = "refuse" }, ["folder"]));
    }

    [TestMethod]
    public void ValidateBuildsNoChannelWithoutABaseConfiguration()
    {
        var factory = new DeliveryChannelFactory(null);

        Assert.IsEmpty(factory.Validate(RefusingChannel, new Parameterization { ["mode"] = "refuse", ["folder"] = "fest" }, []));
    }

    [TestMethod]
    public void ValidateRejectsASecretTheDefinitionSets()
    {
        var factory = new DeliveryChannelFactory(null);

        var error = Assert.ContainsSingle(factory.Validate(MaskedChannel, new Parameterization { ["password"] = "in the definition" }, []));
        Assert.Contains("'password' is marked [SecretConfigValue] and can only be set in the base configuration (Pipeline:ChannelConfigs)", error);
    }

    [TestMethod]
    public void ValidateRejectsThePasswordOfAMailInTheDefinition()
    {
        var factory = new DeliveryChannelFactory(null);

        var error = Assert.ContainsSingle(factory.Validate("Geopilot.Pipeline.Channels.Mail.MailChannel", new Parameterization { ["password"] = "in the definition" }, []));
        Assert.Contains("'password' is marked [SecretConfigValue]", error);
    }

    [TestMethod]
    public void ValidateRejectsASecretMarkedAsMandateValue()
    {
        var factory = new DeliveryChannelFactory(null);

        var error = Assert.ContainsSingle(factory.Validate("Geopilot.Pipeline.Test.Channels.SecretMandateChannel", null, []));
        Assert.Contains("'token' is marked [SecretConfigValue] and [MandateValue]", error);
    }

    [TestMethod]
    public void ValidateRejectsASecretThatTakesNoText()
    {
        var factory = new DeliveryChannelFactory(null);

        var error = Assert.ContainsSingle(factory.Validate("Geopilot.Pipeline.Test.Channels.SecretNumberChannel", null, []));
        Assert.Contains("'pin' is marked [SecretConfigValue] but takes <Int32?>", error);
    }

    [TestMethod]
    public void DescribeConfigNamesTheOriginOfEveryValue()
    {
        var password = $"password-{Guid.NewGuid()}";
        var factory = new DeliveryChannelFactory(
            new Dictionary<string, Parameterization> { [MaskedChannel] = new Parameterization { ["host"] = "smtp.example.com", ["password"] = password } },
            CreateResourcesDirectory());

        // The snapshot of a reaction and the values of a mandate are read back from JSON.
        var config = factory.DescribeConfig(
            MaskedChannel,
            new Parameterization { ["template"] = JsonSerializer.SerializeToElement("vorlagen/info.html") },
            new Parameterization { ["folder"] = JsonSerializer.SerializeToElement("mandate-a") });

        CollectionAssert.AreEquivalent(new[] { "host", "password", "template", "folder" }, config.Keys.ToArray());
        Assert.AreEqual(new RecordedConfigValue("smtp.example.com", ConfigOrigin.Base), config["host"]);
        Assert.AreEqual(new RecordedConfigValue("**********", ConfigOrigin.Base), config["password"]);
        Assert.AreEqual(ConfigOrigin.Definition, config["template"].Origin);
        Assert.AreEqual("\"vorlagen/info.html\"", JsonSerializer.Serialize(config["template"].Value));

        // The SHA-256 of "<title>Neue Lieferung</title>", the content of the file.
        Assert.AreEqual("3a5f8dba468cf12de017fec68004a5020ec28c25ad671f026beba8b5fb900581", config["template"].Sha256);
        Assert.AreEqual(ConfigOrigin.Mandate, config["folder"].Origin);
        Assert.AreEqual("\"mandate-a\"", JsonSerializer.Serialize(config["folder"].Value));
    }

    [TestMethod]
    public void DescribeConfigLeavesAnEmptySecretUnmasked()
    {
        // A mail relay without login: the options binder hands the empty password over as "", which claims no value.
        var factory = new DeliveryChannelFactory(new Dictionary<string, Parameterization> { [MaskedChannel] = new Parameterization { ["host"] = "smtp.example.com", ["password"] = string.Empty } });

        var config = factory.DescribeConfig(MaskedChannel, null, null);

        Assert.AreEqual(new RecordedConfigValue(string.Empty, ConfigOrigin.Base), config["password"]);
    }

    [TestMethod]
    public void DescribeConfigPrefersTheBaseConfigurationOverTheDefinition()
    {
        var factory = new DeliveryChannelFactory(new Dictionary<string, Parameterization> { [MaskedChannel] = new Parameterization { ["host"] = "base.example.com" } });

        var config = factory.DescribeConfig(MaskedChannel, new Parameterization { ["host"] = "definition.example.com" }, null);

        Assert.AreEqual(new RecordedConfigValue("base.example.com", ConfigOrigin.Base), config["host"]);
    }

    [TestMethod]
    public void DescribeConfigTakesNothingButMandateValuesFromTheMandate()
    {
        var factory = new DeliveryChannelFactory(new Dictionary<string, Parameterization>());

        var config = factory.DescribeConfig(MaskedChannel, null, new Parameterization { ["host"] = "mandate.example.com", ["port"] = 25 });

        Assert.IsEmpty(config);
    }

    [TestMethod]
    [DataRow("vorlagen/fehlt.html", DisplayName = "Missing file")]
    [DataRow("../info.html", DisplayName = "Outside the resources directory")]
    public void DescribeConfigKeepsThePathOfAFileItCannotHash(string path)
    {
        var factory = new DeliveryChannelFactory(null, CreateResourcesDirectory());

        var config = factory.DescribeConfig(MaskedChannel, new Parameterization { ["template"] = path }, null);

        Assert.AreEqual(new RecordedConfigValue(path, ConfigOrigin.Definition, null), config["template"]);
    }

    [TestMethod]
    public void CreateAndDescribeConfigTakeAFileFromWhereItsPathIsSet()
    {
        // A configured null names no file, so the next place with a path gives it, as when binding a file always did.
        var factory = new DeliveryChannelFactory(
            new Dictionary<string, Parameterization> { [OptionalTemplateChannel] = new Parameterization { ["template"] = null } },
            CreateResourcesDirectory());
        var definition = new Parameterization { ["template"] = "vorlagen/info.html" };

        var channel = factory.Create(OptionalTemplateChannel, definition, null);
        var config = factory.DescribeConfig(OptionalTemplateChannel, definition, null);

        Assert.AreEqual("<title>Neue Lieferung</title>", Assert.IsInstanceOfType<OptionalTemplateChannel>(channel).Template);
        Assert.AreEqual(ConfigOrigin.Definition, config["template"].Origin);
    }

    [TestMethod]
    public void DescribeConfigDoesNotHashASecretFile()
    {
        // A hash of a short secret can be guessed back, so a secret file shows neither its path nor its hash.
        var factory = new DeliveryChannelFactory(
            new Dictionary<string, Parameterization> { ["Geopilot.Pipeline.Test.Channels.SecretFileChannel"] = new Parameterization { ["key"] = "vorlagen/info.html" } },
            CreateResourcesDirectory());

        var config = factory.DescribeConfig("Geopilot.Pipeline.Test.Channels.SecretFileChannel", null, null);

        Assert.AreEqual(new RecordedConfigValue("**********", ConfigOrigin.Base), config["key"]);
    }

    [TestMethod]
    public void DescribeConfigRefusesAnUnknownChannel()
    {
        var factory = new DeliveryChannelFactory(null);

        Assert.ThrowsExactly<InvalidOperationException>(() => factory.DescribeConfig("Geopilot.Pipeline.Test.Channels.UnknownChannel", null, null));
    }

    /// <summary>
    /// A resources root holding <c>vorlagen/info.html</c>, plus <c>info.html</c> one level above it so that a path leaving
    /// the root fails on the confinement and not on a missing file.
    /// </summary>
    private static string CreateResourcesDirectory()
    {
        // Unique per call, because the assembly runs test methods in parallel.
        var parent = Path.Combine(Path.GetTempPath(), $"geopilot-resources-{Guid.NewGuid()}");
        var root = Path.Combine(parent, "resources");
        Directory.CreateDirectory(Path.Combine(root, "vorlagen"));
        File.WriteAllText(Path.Combine(root, "vorlagen", "info.html"), "<title>Neue Lieferung</title>");
        File.WriteAllText(Path.Combine(parent, "info.html"), "<title>Neue Lieferung</title>");
        return root;
    }
}

internal sealed class TargetChannel : IDeliveryChannel
{
    public TargetChannel(string target, [MandateValue] string folder, [MandateValue] IReadOnlyList<string>? recipients, int? timeoutSeconds)
    {
        Target = target;
        Folder = folder;
        Recipients = recipients;
        TimeoutSeconds = timeoutSeconds;
    }

    public string Target { get; }

    public string Folder { get; }

    public IReadOnlyList<string>? Recipients { get; }

    public int? TimeoutSeconds { get; }

    public Task<ChannelResult> DeliverAsync(DeliveryInfo delivery, IReadOnlyList<IDeliveryFile> files, CancellationToken cancellationToken)
        => Task.FromResult(ChannelResult.Success(LocalizedText.Empty));
}

internal sealed class TwoConstructorsChannel : IDeliveryChannel
{
    public TwoConstructorsChannel()
    {
    }

    public TwoConstructorsChannel(string target)
    {
        _ = target;
    }

    public Task<ChannelResult> DeliverAsync(DeliveryInfo delivery, IReadOnlyList<IDeliveryFile> files, CancellationToken cancellationToken)
        => Task.FromResult(ChannelResult.Success(LocalizedText.Empty));
}

internal sealed class NoChannel
{
}

internal sealed class BaseOnlyChannel : IDeliveryChannel
{
    public BaseOnlyChannel([BaseConfigValue] string password)
    {
        _ = password;
    }

    public Task<ChannelResult> DeliverAsync(DeliveryInfo delivery, IReadOnlyList<IDeliveryFile> files, CancellationToken cancellationToken)
        => Task.FromResult(ChannelResult.Success(LocalizedText.Empty));
}

internal sealed class MaskedChannel : IDeliveryChannel
{
    public MaskedChannel(string host, [SecretConfigValue] string? password, [ResourceFile] string? template, [MandateValue] string? folder, int? port)
    {
        _ = host;
        _ = password;
        _ = template;
        _ = folder;
        _ = port;
    }

    public Task<ChannelResult> DeliverAsync(DeliveryInfo delivery, IReadOnlyList<IDeliveryFile> files, CancellationToken cancellationToken)
        => Task.FromResult(ChannelResult.Success(LocalizedText.Empty));
}

internal sealed class OptionalTemplateChannel : IDeliveryChannel
{
    public OptionalTemplateChannel([ResourceFile] string? template)
    {
        Template = template;
    }

    public string? Template { get; }

    public Task<ChannelResult> DeliverAsync(DeliveryInfo delivery, IReadOnlyList<IDeliveryFile> files, CancellationToken cancellationToken)
        => Task.FromResult(ChannelResult.Success(LocalizedText.Empty));
}

internal sealed class SecretFileChannel : IDeliveryChannel
{
    public SecretFileChannel([SecretConfigValue][ResourceFile] string? key)
    {
        _ = key;
    }

    public Task<ChannelResult> DeliverAsync(DeliveryInfo delivery, IReadOnlyList<IDeliveryFile> files, CancellationToken cancellationToken)
        => Task.FromResult(ChannelResult.Success(LocalizedText.Empty));
}

internal sealed class SecretMandateChannel : IDeliveryChannel
{
    public SecretMandateChannel([SecretConfigValue][MandateValue] string? token)
    {
        _ = token;
    }

    public Task<ChannelResult> DeliverAsync(DeliveryInfo delivery, IReadOnlyList<IDeliveryFile> files, CancellationToken cancellationToken)
        => Task.FromResult(ChannelResult.Success(LocalizedText.Empty));
}

internal sealed class SecretNumberChannel : IDeliveryChannel
{
    public SecretNumberChannel([SecretConfigValue] int? pin)
    {
        _ = pin;
    }

    public Task<ChannelResult> DeliverAsync(DeliveryInfo delivery, IReadOnlyList<IDeliveryFile> files, CancellationToken cancellationToken)
        => Task.FromResult(ChannelResult.Success(LocalizedText.Empty));
}

internal sealed class SwitchChannel : IDeliveryChannel
{
    public SwitchChannel([MandateValue] bool? copyToSupplier, [MandateValue] bool confirmed)
    {
        CopyToSupplier = copyToSupplier;
        Confirmed = confirmed;
    }

    public bool? CopyToSupplier { get; }

    public bool Confirmed { get; }

    public Task<ChannelResult> DeliverAsync(DeliveryInfo delivery, IReadOnlyList<IDeliveryFile> files, CancellationToken cancellationToken)
        => Task.FromResult(ChannelResult.Success(LocalizedText.Empty));
}

internal sealed class TemplateChannel : IDeliveryChannel
{
    public TemplateChannel([ResourceFile] string template)
    {
        Template = template;
    }

    public string Template { get; }

    public Task<ChannelResult> DeliverAsync(DeliveryInfo delivery, IReadOnlyList<IDeliveryFile> files, CancellationToken cancellationToken)
        => Task.FromResult(ChannelResult.Success(LocalizedText.Empty));
}

internal sealed class NumericTemplateChannel : IDeliveryChannel
{
    public NumericTemplateChannel([ResourceFile] int template)
    {
        _ = template;
    }

    public Task<ChannelResult> DeliverAsync(DeliveryInfo delivery, IReadOnlyList<IDeliveryFile> files, CancellationToken cancellationToken)
        => Task.FromResult(ChannelResult.Success(LocalizedText.Empty));
}

internal sealed class RefusingChannel : IDeliveryChannel
{
    public RefusingChannel(string mode, [MandateValue] string folder)
    {
        if (mode == "refuse")
            throw new ArgumentException($"The mode <{mode}> is refused.");

        _ = folder;
    }

    public Task<ChannelResult> DeliverAsync(DeliveryInfo delivery, IReadOnlyList<IDeliveryFile> files, CancellationToken cancellationToken)
        => Task.FromResult(ChannelResult.Success(LocalizedText.Empty));
}

internal sealed class CountChannel : IDeliveryChannel
{
    public CountChannel([MandateValue] int count)
    {
        _ = count;
    }

    public Task<ChannelResult> DeliverAsync(DeliveryInfo delivery, IReadOnlyList<IDeliveryFile> files, CancellationToken cancellationToken)
        => Task.FromResult(ChannelResult.Success(LocalizedText.Empty));
}

internal sealed class LoggingChannel : IDeliveryChannel
{
    public LoggingChannel(string target, ILogger logger)
    {
        _ = target;
        Logger = logger;
    }

    public ILogger Logger { get; }

    public Task<ChannelResult> DeliverAsync(DeliveryInfo delivery, IReadOnlyList<IDeliveryFile> files, CancellationToken cancellationToken)
        => Task.FromResult(ChannelResult.Success(LocalizedText.Empty));
}
