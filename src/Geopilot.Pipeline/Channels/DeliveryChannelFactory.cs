using Geopilot.Pipeline.Config;
using Geopilot.PipelineCore.Pipeline.Process;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Logging.Abstractions;
using System.Reflection;
using System.Security.Cryptography;

namespace Geopilot.Pipeline.Channels;

/// <summary>
/// Resolves the channel of a reaction and binds its single public constructor by the same rules as a process. A value
/// comes from exactly one of three places: the base configuration (<c>Pipeline:ChannelConfigs:&lt;implementation&gt;</c>),
/// the pipeline definition (<c>default_config</c> of the channel with the reaction's <c>channel_config_overwrites</c>)
/// or the mandate (<c>mandate_config</c>), the last only for parameters marked <see cref="MandateValueAttribute"/>.
/// A parameter marked <see cref="BaseConfigValueAttribute"/> or <see cref="SecretConfigValueAttribute"/> comes from the
/// base configuration only, and a secret is masked wherever the configuration is recorded. A parameter marked
/// <see cref="ResourceFileAttribute"/> gets the text of the file its path names below the resources directory, resolved
/// as for a process. A parameter of type <see cref="ILogger"/> is no value: it gets the logger <see cref="Create"/> is
/// given.
/// </summary>
internal sealed class DeliveryChannelFactory
{
    private const string Subject = "Channel";

    // The administration offers a text field, a list of texts or a switch for a mandate value, nothing else.
    private static readonly Dictionary<Type, MandateValueType> MandateValueTypes = new()
    {
        [typeof(string)] = MandateValueType.Text,
        [typeof(IReadOnlyList<string>)] = MandateValueType.TextList,
        [typeof(bool)] = MandateValueType.Switch,
        [typeof(bool?)] = MandateValueType.Switch,
    };

    private readonly IReadOnlyDictionary<string, Parameterization>? baseConfigs;
    private readonly string? resourcesDirectory;

    /// <summary>
    /// Initializes a new instance of the <see cref="DeliveryChannelFactory"/> class.
    /// </summary>
    /// <param name="baseConfigs">The base configuration per channel implementation, or <see langword="null"/>
    /// without one, which leaves the values unchecked that only the base configuration could provide.</param>
    /// <param name="resourcesDirectory">The resources root the path of a parameter marked as resource file resolves
    /// against, or <see langword="null"/> when the deployment ships none.</param>
    public DeliveryChannelFactory(IReadOnlyDictionary<string, Parameterization>? baseConfigs, string? resourcesDirectory = null)
    {
        this.baseConfigs = baseConfigs;
        this.resourcesDirectory = resourcesDirectory;
    }

    /// <summary>
    /// Checks a reaction: the implementation is a channel with one public constructor, every key of the definition is a
    /// parameter not marked as base configuration value or secret, a secret takes a text and is no mandate value, every
    /// declared mandate key a parameter marked as mandate value that the definition does not set, every parameter
    /// marked as mandate value takes a text, a list of texts or a switch, every value converts to its parameter, every
    /// file lies below the resources directory and goes to a parameter that takes text, and, with a base configuration,
    /// every parameter that needs a value gets one. When all that holds and the channel needs no value from the
    /// mandate, it is built once and discarded, so what its constructor refuses shows as well. A key the base
    /// configuration pins is the concern of the definition validation.
    /// </summary>
    /// <param name="implementation">The fully qualified type name of the channel.</param>
    /// <param name="config">The values the pipeline definition sets: the default configuration of the channel with
    /// the reaction's overwrites.</param>
    /// <param name="mandateKeys">The keys the set declares in <c>mandate_config</c>.</param>
    /// <returns>One message per problem, empty when the reaction is valid.</returns>
    public IReadOnlyList<string> Validate(string implementation, Parameterization? config, IReadOnlyCollection<string> mandateKeys)
    {
        ArgumentNullException.ThrowIfNull(mandateKeys);
        config ??= new Parameterization();

        ConstructorInfo constructor;
        try
        {
            constructor = GetConstructor(implementation);
        }
        catch (InvalidOperationException ex)
        {
            return [ex.Message];
        }

        var parameters = constructor.GetParameters();
        var parameterNames = parameters.Where(parameter => !IsLogger(parameter)).Select(parameter => parameter.Name).ToHashSet(StringComparer.Ordinal);
        var mandateParameters = parameters.Where(IsMandateValue).Select(parameter => parameter.Name).ToHashSet(StringComparer.Ordinal);
        var baseConfig = baseConfigs is null ? null : BaseConfig(implementation);

        var errors = config.Keys
            .Where(key => !parameterNames.Contains(key))
            .Select(key => $"Channel <{implementation}>: the default_config key '{key}' is not a constructor parameter.")
            .Concat(mandateKeys
                .Where(key => !mandateParameters.Contains(key))
                .Select(key => $"Channel <{implementation}>: the mandate value '{key}' is not a constructor parameter marked [MandateValue]."))
            .Concat(mandateKeys
                .Where(config.ContainsKey)
                .Select(key => $"Channel <{implementation}>: the mandate value '{key}' is already set in default_config. A value comes either from the pipeline definition or from the mandate."))
            .Concat(parameters
                .Where(parameter => IsBaseConfigOnly(parameter) && config.ContainsKey(parameter.Name ?? string.Empty))
                .Select(parameter => $"Channel <{implementation}>: the parameter '{parameter.Name}' is marked [{(SecretConfigValues.IsSecret(parameter) ? "SecretConfigValue" : "BaseConfigValue")}] and can only be set in the base configuration (Pipeline:ChannelConfigs), not in the pipeline definition."))
            .Concat(parameters
                .Where(parameter => SecretConfigValues.IsSecret(parameter) && IsMandateValue(parameter))
                .Select(parameter => $"Channel <{implementation}>: the parameter '{parameter.Name}' is marked [SecretConfigValue] and [MandateValue]. A secret comes from the base configuration (Pipeline:ChannelConfigs) only, never from a mandate."))
            .Concat(parameters
                .Select(parameter => SecretConfigValues.TypeError(parameter, Subject, implementation))
                .OfType<string>())
            .Concat(parameters
                .Where(parameter => IsMandateValue(parameter) && !MandateValueTypes.ContainsKey(parameter.ParameterType))
                .Select(parameter => $"Channel <{implementation}>: the parameter '{parameter.Name}' is marked [MandateValue] but takes {parameter.ParameterType.Name}. A mandate value is a text (string), a list of texts (IReadOnlyList<string>) or a switch (bool)."))
            .ToList();

        foreach (var parameter in parameters)
        {
            // The mandate supplies a declared value; it is checked when the mandate is saved. The logger is no value.
            if (mandateKeys.Contains(parameter.Name ?? string.Empty) || IsLogger(parameter))
                continue;

            try
            {
                if (TryBind(parameter, config, out _))
                    continue;

                // Without a base configuration, a value nobody else provides may still come from there.
                if (baseConfig is null || TryBind(parameter, baseConfig, out _) || ConstructorBinding.IsNullable(parameter))
                    continue;

                errors.Add(IsMandateValue(parameter)
                    ? $"Channel <{implementation}>: the parameter '{parameter.Name}' has no value. Set it in default_config or declare it in mandate_config."
                    : MissingValueMessage(parameter));
            }
            catch (Exception ex) when (ex is InvalidOperationException or PipelineRunException)
            {
                errors.Add(ex.Message);
            }
        }

        // A channel checks its values in its constructor, such as the template of a mail. Built once from the base
        // configuration and the definition, it shows such a problem at the start already, unless it needs a value only
        // a mandate can supply.
        if (errors.Count == 0 && baseConfig is not null && !parameters.Any(parameter => mandateKeys.Contains(parameter.Name ?? string.Empty) && !ConstructorBinding.IsNullable(parameter)))
        {
            try
            {
                Create(implementation, config, null);
            }
            catch (TargetInvocationException ex)
            {
                errors.Add($"Channel <{implementation}>: {(ex.InnerException ?? ex).Message}");
            }
        }

        return errors;
    }

    /// <summary>
    /// Creates the channel for one attempt. The base configuration is read anew every time, so a changed password
    /// applies to reactions that are already waiting.
    /// </summary>
    /// <param name="implementation">The fully qualified type name of the channel.</param>
    /// <param name="config">The values the pipeline definition set: the default configuration of the channel with
    /// the reaction's overwrites.</param>
    /// <param name="mandateValues">The values the mandate supplied; only those for parameters marked as mandate
    /// values are used.</param>
    /// <param name="logger">The logger of the attempt, or <see langword="null"/> for a channel that is only built to
    /// check its values.</param>
    /// <exception cref="InvalidOperationException">The channel cannot be resolved or a value is missing.</exception>
    public IDeliveryChannel Create(string implementation, Parameterization? config, Parameterization? mandateValues, ILogger? logger = null)
    {
        var constructor = GetConstructor(implementation);
        var baseConfig = BaseConfig(implementation);
        var definition = config ?? new Parameterization();
        var mandate = mandateValues ?? new Parameterization();

        var arguments = constructor.GetParameters()
            .Select(parameter => IsLogger(parameter) ? logger ?? NullLogger.Instance : Bind(parameter, baseConfig, definition, mandate))
            .ToArray();
        return (IDeliveryChannel)constructor.Invoke(arguments);
    }

    /// <summary>
    /// Describes the configuration an attempt runs with, for the execution protocol: per constructor parameter the
    /// value from the place <see cref="Create"/> binds it from, together with that place. A value stands as configured,
    /// not converted, a secret masked, and a resource file as its path with the hash of its content. A parameter no
    /// place sets is left out. Converts and validates nothing, so it succeeds where <see cref="Create"/> fails on a
    /// missing or refused value.
    /// </summary>
    /// <param name="implementation">The fully qualified type name of the channel.</param>
    /// <param name="config">The values the pipeline definition set: the default configuration of the channel with
    /// the reaction's overwrites.</param>
    /// <param name="mandateValues">The values the mandate supplied.</param>
    /// <returns>The value and its origin, per parameter name.</returns>
    /// <exception cref="InvalidOperationException">The channel cannot be resolved.</exception>
    public IReadOnlyDictionary<string, RecordedConfigValue> DescribeConfig(string implementation, Parameterization? config, Parameterization? mandateValues)
    {
        var constructor = GetConstructor(implementation);
        var baseConfig = BaseConfig(implementation);
        var definition = config ?? new Parameterization();
        var mandate = mandateValues ?? new Parameterization();

        var described = new Dictionary<string, RecordedConfigValue>(StringComparer.Ordinal);
        foreach (var parameter in constructor.GetParameters())
        {
            if (IsLogger(parameter) || parameter.Name is not { } name || FindSource(parameter, baseConfig, definition, mandate) is not { } source)
                continue;

            var value = source.Values[name];

            // The hash of a short secret could be guessed back, so a secret file keeps it to itself.
            var sha256 = parameter.IsDefined(typeof(ResourceFileAttribute)) && !SecretConfigValues.IsSecret(parameter) ? HashResourceFile(value) : null;
            described[name] = new RecordedConfigValue(SecretConfigValues.ForProtocol(parameter, value), source.Origin, sha256);
        }

        return described;
    }

    private static ConstructorInfo GetConstructor(string implementation)
    {
        // A channel implements an internal interface, so only this assembly and the ones it shares its internals with
        // can provide one; looking through the loaded assemblies cannot pick up anything else.
        var type = AppDomain.CurrentDomain.GetAssemblies()
            .Select(assembly => assembly.GetType(implementation))
            .FirstOrDefault(candidate => candidate is not null)
            ?? throw new InvalidOperationException($"Channel <{implementation}> is unknown.");

        if (!typeof(IDeliveryChannel).IsAssignableFrom(type))
            throw new InvalidOperationException($"<{implementation}> is not a delivery channel.");

        return ConstructorBinding.GetSingleConstructor(type, implementation, Subject);
    }

    /// <summary>
    /// Describes the parameters of a channel marked as mandate values: what each one takes and whether the mandate must
    /// supply it. The start ensures they take a text, a list of texts or a switch.
    /// </summary>
    /// <param name="implementation">The fully qualified type name of the channel.</param>
    /// <returns>The type and whether it is required, per parameter name.</returns>
    /// <exception cref="InvalidOperationException">The channel cannot be resolved.</exception>
    internal IReadOnlyDictionary<string, (MandateValueType Type, bool Required)> DescribeMandateValues(string implementation)
        => GetConstructor(implementation)
            .GetParameters()
            .Where(IsMandateValue)
            .ToDictionary(
                parameter => parameter.Name ?? string.Empty,
                parameter => (MandateValueTypes[parameter.ParameterType], !ConstructorBinding.IsNullable(parameter)));

    private static bool IsMandateValue(ParameterInfo parameter) => parameter.IsDefined(typeof(MandateValueAttribute));

    private static bool IsLogger(ParameterInfo parameter) => parameter.ParameterType == typeof(ILogger);

    private static bool IsBaseConfigOnly(ParameterInfo parameter)
        => parameter.IsDefined(typeof(BaseConfigValueAttribute)) || SecretConfigValues.IsSecret(parameter);

    /// <summary>
    /// The first place that sets the parameter: the base configuration, then the definition, then, for a mandate value
    /// only, the mandate. The base configuration comes first because where a channel writes and with which credentials
    /// is its decision; the collision rules keep the places apart anyway. <see cref="Create"/> binds from the place
    /// found here and <see cref="DescribeConfig"/> records it, so the two cannot disagree.
    /// </summary>
    private static (ConfigOrigin Origin, Parameterization Values)? FindSource(ParameterInfo parameter, Parameterization baseConfig, Parameterization definition, Parameterization mandate)
    {
        if (Sets(baseConfig, parameter))
            return (ConfigOrigin.Base, baseConfig);

        if (Sets(definition, parameter))
            return (ConfigOrigin.Definition, definition);

        if (IsMandateValue(parameter) && Sets(mandate, parameter))
            return (ConfigOrigin.Mandate, mandate);

        return null;
    }

    // A resource file needs a path, so a configured null names none; any other value counts as binding reads it.
    private static bool Sets(Parameterization values, ParameterInfo parameter)
        => parameter.IsDefined(typeof(ResourceFileAttribute))
            ? values.TryGetValue(parameter.Name ?? string.Empty, out var path) && path is not null
            : ConstructorBinding.TryGetRawValue(parameter, values, out _);

    private object? Bind(ParameterInfo parameter, Parameterization baseConfig, Parameterization definition, Parameterization mandate)
    {
        if (FindSource(parameter, baseConfig, definition, mandate) is { } source && TryBind(parameter, source.Values, out var value))
            return value;

        if (ConstructorBinding.IsNullable(parameter))
            return null;

        throw new InvalidOperationException(MissingValueMessage(parameter));
    }

    // The hash of the file a resource parameter names, or null when there is no file to read below the resources directory.
    private string? HashResourceFile(object? configuredPath)
    {
        var path = ConstructorBinding.AsPath(configuredPath);
        if (string.IsNullOrWhiteSpace(path) || string.IsNullOrWhiteSpace(resourcesDirectory))
            return null;

        try
        {
            using var stream = File.OpenRead(ResourceFileResolver.ResolveFullPath(resourcesDirectory, path));
            return Convert.ToHexStringLower(SHA256.HashData(stream));
        }
        catch (Exception ex) when (ex is PipelineRunException or IOException or UnauthorizedAccessException)
        {
            return null;
        }
    }

    // A parameter marked as resource file gets the text of the file its path names, any other its value.
    private bool TryBind(ParameterInfo parameter, Parameterization values, out object? value)
    {
        if (!parameter.IsDefined(typeof(ResourceFileAttribute)))
            return ConstructorBinding.TryGetConfiguredValue(parameter, values, Subject, out value);

        if (parameter.ParameterType != typeof(string))
            throw new InvalidOperationException($"Channel initialization: Parameter <{parameter.Name}> is marked [ResourceFile] but takes <{parameter.ParameterType.Name}>. A resource file is passed as its text, so the parameter must take a string.");

        if (!ConstructorBinding.TryGetResourcePath(parameter, values, resourcesDirectory, Subject, out var path, out _))
        {
            value = null;
            return false;
        }

        value = File.ReadAllText(path);
        return true;
    }

    private static string MissingValueMessage(ParameterInfo parameter)
        => $"Channel initialization: No suitable parameter found for parameter of type <{parameter.ParameterType.Name}> and name <{parameter.Name}>. Parameter is not nullable, cannot initialize channel.";

    private Parameterization BaseConfig(string implementation)
        => baseConfigs?.GetValueOrDefault(implementation) ?? new Parameterization();
}
