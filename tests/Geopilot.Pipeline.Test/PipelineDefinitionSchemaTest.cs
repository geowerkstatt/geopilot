using Geopilot.Pipeline.Channels;
using Geopilot.Pipeline.Config;
using Geopilot.Pipeline.Process;
using Geopilot.PipelineCore.Pipeline;
using System.ComponentModel.DataAnnotations;
using System.Reflection;
using System.Runtime.Serialization;
using System.Text.Encodings.Web;
using System.Text.Json;
using System.Text.Json.Nodes;
using System.Text.Json.Schema;
using System.Text.Json.Serialization;
using System.Text.Json.Serialization.Metadata;
using YamlDotNet.Serialization;

namespace Geopilot.Pipeline.Test;

/// <summary>
/// Keeps <c>docs/pipeline/pipeline-definition.schema.json</c> in step with the classes <see cref="PipelineFactory"/>
/// reads a definition into. The schema is a writing aid for editors only, geopilot does not read it.
/// </summary>
[TestClass]
public class PipelineDefinitionSchemaTest
{
    private static readonly string[] SuggestedLanguages = ["de", "fr", "it", "en"];

    private static readonly Dictionary<string, string[]> SuggestedImplementations = FindShippedImplementations();

    [TestMethod]
    public void SchemaMatchesCheckedInFile()
    {
        var usedDescriptions = new HashSet<string>(StringComparer.Ordinal);
        var schema = CreateSchema(usedDescriptions);

        var missing = usedDescriptions.Except(PipelineDefinitionHoverTexts.ByMember.Keys).ToList();
        Assert.IsEmpty(missing, $"Add a hover text to {nameof(PipelineDefinitionHoverTexts)} for: {string.Join(", ", missing)}");
        var unused = PipelineDefinitionHoverTexts.ByMember.Keys.Except(usedDescriptions).ToList();
        Assert.IsEmpty(unused, $"Remove the hover texts no key uses any more: {string.Join(", ", unused)}");

        var path = SchemaPath();
        var expected = File.Exists(path) ? File.ReadAllText(path).ReplaceLineEndings("\n") : null;
        if (schema != expected)
        {
            File.WriteAllText(path, schema);
            Assert.Fail($"{path} did not match the definition classes and was rewritten. Run 'dotnet test tests/Geopilot.Pipeline.Test --filter PipelineDefinitionSchemaTest' locally and commit the new file.");
        }
    }

    private static string CreateSchema(ISet<string> usedDescriptions)
    {
        var serializerOptions = new JsonSerializerOptions
        {
            TypeInfoResolver = new DefaultJsonTypeInfoResolver { Modifiers = { ReadLikeYamlDeserializer } },
            PropertyNamingPolicy = JsonNamingPolicy.SnakeCaseLower,
            UnmappedMemberHandling = JsonUnmappedMemberHandling.Disallow,
            Converters = { new JsonStringEnumConverter() },
        };
        var exporterOptions = new JsonSchemaExporterOptions
        {
            TreatNullObliviousAsNonNullable = true,
            TransformSchemaNode = (context, schema) => Transform(context, schema, usedDescriptions),
        };

        var schema = serializerOptions.GetJsonSchemaAsNode(typeof(PipelineProcessConfig), exporterOptions);
        schema.AsObject().Insert(0, "$schema", "http://json-schema.org/draft-07/schema#");

        var writerOptions = new JsonSerializerOptions
        {
            WriteIndented = true,
            NewLine = "\n",
            Encoder = JavaScriptEncoder.UnsafeRelaxedJsonEscaping,
        };
        return schema.ToJsonString(writerOptions) + "\n";
    }

    // Keys as in YamlMember, and a [Required] member present and not null, like PipelineFactory reads a definition.
    private static void ReadLikeYamlDeserializer(JsonTypeInfo typeInfo)
    {
        foreach (var property in typeInfo.Properties)
        {
            if (property.AttributeProvider is not MemberInfo member)
                continue;

            property.Name = member.GetCustomAttribute<YamlMemberAttribute>()?.Alias ?? property.Name;
            if (member.IsDefined(typeof(RequiredAttribute)))
            {
                property.IsRequired = true;
                property.IsGetNullable = false;
                property.IsSetNullable = false;
            }
        }
    }

    private static JsonNode Transform(JsonSchemaExporterContext context, JsonNode schema, ISet<string> usedDescriptions)
    {
        var type = context.TypeInfo.Type;
        if (type == typeof(LocalizedText))
            schema = LocalizedTextSchema(nullable: context.PropertyInfo is { IsSetNullable: true }, usedDescriptions);
        if (type == typeof(OutputAction))
            schema["enumDescriptions"] = new JsonArray([.. Enum.GetNames<OutputAction>().Select(name => (JsonNode?)Describe($"{nameof(OutputAction)}.{name}", usedDescriptions))]);
        if ((Nullable.GetUnderlyingType(type) ?? type) is { IsEnum: true } enumType && YamlNames(enumType) is [_, ..] yamlNames)
            schema["enum"] = new JsonArray([.. yamlNames.Select(name => (JsonNode?)name)]);

        if (context.PropertyInfo?.AttributeProvider is MemberInfo member && schema is JsonObject propertySchema)
            ApplyMember(propertySchema, member, context.PropertyInfo.PropertyType, usedDescriptions);

        return schema;
    }

    private static void ApplyMember(JsonObject schema, MemberInfo member, Type propertyType, ISet<string> usedDescriptions)
    {
        var key = $"{member.DeclaringType?.Name}.{member.Name}";
        schema.Insert(0, "description", Describe(key, usedDescriptions));

        if (member.GetCustomAttribute<RequiredAttribute>() is { AllowEmptyStrings: false } && propertyType == typeof(string))
            schema["minLength"] = 1;
        if (member.GetCustomAttribute<MinLengthAttribute>() is { } minLength)
            schema[propertyType == typeof(string) ? "minLength" : "minItems"] = minLength.Length;
        if (member.GetCustomAttribute<RegularExpressionAttribute>() is { } regularExpression)
            schema["pattern"] = regularExpression.Pattern;
        if (member.GetCustomAttribute<AllowedValuesAttribute>() is { } allowedValues)
            schema["enum"] = new JsonArray([.. allowedValues.Values.OfType<string>().Select(value => (JsonNode?)value)]);

        // Suggests the implementations geopilot ships, while a class from a plugin stays valid.
        if (SuggestedImplementations.TryGetValue(key, out var implementations))
            schema["anyOf"] = new JsonArray(new JsonObject { ["enum"] = new JsonArray([.. implementations.Select(name => (JsonNode?)name)]) }, new JsonObject { ["type"] = "string" });
    }

    // The values of an enum as the definition writes them: the names from [EnumMember], which YamlDotNet reads.
    private static List<string> YamlNames(Type enumType) =>
    [
        .. enumType.GetFields(BindingFlags.Public | BindingFlags.Static)
            .Select(field => field.GetCustomAttribute<EnumMemberAttribute>()?.Value)
            .OfType<string>(),
    ];

    private static JsonObject LocalizedTextSchema(bool nullable, ISet<string> usedDescriptions) => new()
    {
        ["type"] = nullable ? new JsonArray("object", "null") : "object",
        ["properties"] = new JsonObject(SuggestedLanguages.Select(language => KeyValuePair.Create<string, JsonNode?>(language, new JsonObject
        {
            ["description"] = Describe($"{nameof(LocalizedText)}.{language}", usedDescriptions),
            ["type"] = "string",
        }))),
        ["additionalProperties"] = new JsonObject { ["type"] = "string" },
    };

    private static string Describe(string key, ISet<string> usedDescriptions)
    {
        usedDescriptions.Add(key);
        return PipelineDefinitionHoverTexts.ByMember.GetValueOrDefault(key, string.Empty);
    }

    private static Dictionary<string, string[]> FindShippedImplementations()
    {
        var types = typeof(PipelineFactory).Assembly.GetTypes().Where(type => type is { IsClass: true, IsAbstract: false }).ToList();
        return new Dictionary<string, string[]>(StringComparer.Ordinal)
        {
            [$"{nameof(ProcessConfig)}.{nameof(ProcessConfig.Implementation)}"] = FullNames(types.Where(type => ProcessReflection.FindRunMethod(type) is not null)),
            [$"{nameof(ChannelConfig)}.{nameof(ChannelConfig.Implementation)}"] = FullNames(types.Where(typeof(IDeliveryChannel).IsAssignableFrom)),
        };
    }

    private static string[] FullNames(IEnumerable<Type> types)
        => types.Select(type => type.FullName).OfType<string>().Order(StringComparer.Ordinal).ToArray();

    private static string SchemaPath()
    {
        var directory = new DirectoryInfo(AppContext.BaseDirectory);
        while (directory is not null && !File.Exists(Path.Combine(directory.FullName, "Geopilot.slnx")))
            directory = directory.Parent;

        Assert.IsNotNull(directory, $"No repository root above {AppContext.BaseDirectory}.");
        return Path.Combine(directory.FullName, "docs", "pipeline", "pipeline-definition.schema.json");
    }
}
