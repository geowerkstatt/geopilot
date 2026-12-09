using Geopilot.PipelineCore.Pipeline;
using System.Text.Encodings.Web;
using System.Text.Json;

namespace Geopilot.Pipeline.Processes.XtfDiff;

/// <summary>
/// Reads a diff in the JSON format of the XTF-Diff-Tool (its <c>OutputFileDescription.md</c>), including the
/// locations the tool adds with <c>--locations</c> and <c>--exact-locations</c>.
/// </summary>
internal static class DiffFileReader
{
    // Lists and structures become display text for the table, so the relaxed encoder keeps ä instead of \u00E4. That is
    // safe here: the visualization is serialized again with the default encoder, and the frontend renders it as text.
    private static readonly JsonSerializerOptions CompactValueOptions = new() { Encoder = JavaScriptEncoder.UnsafeRelaxedJsonEscaping };

    /// <summary>
    /// Reads the changes of the diff in the order of the file.
    /// </summary>
    /// <param name="diff">The diff file.</param>
    /// <param name="cancellationToken">Cancels reading the file.</param>
    /// <returns>The changes with their locations.</returns>
    /// <exception cref="InvalidOperationException">The file is not a diff of the XTF-Diff-Tool.</exception>
    public static async Task<IReadOnlyList<DiffChange>> ReadAsync(IPipelineFile diff, CancellationToken cancellationToken)
    {
        await using var stream = await diff.OpenReadAsync(cancellationToken);
        JsonDocument document;
        try
        {
            // shortcut: holds the whole diff in memory, a streaming reader if huge diffs strain it (#1054 measures them)
            document = await JsonDocument.ParseAsync(stream, cancellationToken: cancellationToken);
        }
        catch (JsonException e)
        {
            // No inner exception: a failed step shows only the outermost and the innermost message, and this one names the file.
            throw new InvalidOperationException($"The diff <{diff.OriginalFileName}> is not valid JSON: {e.Message}");
        }

        using (document)
        {
            if (document.RootElement.ValueKind != JsonValueKind.Array)
                throw new InvalidOperationException($"The diff <{diff.OriginalFileName}> is not a JSON array of changes as the XTF-Diff-Tool writes it.");

            return document.RootElement
                .EnumerateArray()
                .Select((element, index) => ReadChange(element, index, diff.OriginalFileName))
                .ToList();
        }
    }

    private static DiffChange ReadChange(JsonElement element, int index, string fileName)
    {
        var position = $"Change {index + 1} of the diff <{fileName}>";
        if (element.ValueKind != JsonValueKind.Object)
            throw new InvalidOperationException($"{position} is not a JSON object.");

        return new DiffChange
        {
            Id = $"c{index}",
            ObjectId = ReadRequiredText(element, "oid", position),
            ChangeType = ReadRequiredText(element, "changeType", position) switch
            {
                "added" => DiffChangeType.Added,
                "deleted" => DiffChangeType.Deleted,
                "changed" => DiffChangeType.Changed,
                var unknown => throw new InvalidOperationException($"{position} has the unknown changeType <{unknown}>."),
            },
            ValueType = ReadRequiredText(element, "valueType", position) switch
            {
                "object" => DiffValueType.Object,
                "reference" => DiffValueType.Reference,
                "attribute" => DiffValueType.Attribute,
                "geometry" => DiffValueType.Geometry,
                var unknown => throw new InvalidOperationException($"{position} has the unknown valueType <{unknown}>."),
            },
            InterlisName = ReadRequiredText(element, "interlisName", position),
            AttributePath = ReadOptionalText(element, "attributePath", position),
            OldValue = ReadValue(element, "oldValue"),
            NewValue = ReadValue(element, "newValue"),
            OldLocation = ReadLocation(element, "oldLocation", position),
            NewLocation = ReadLocation(element, "newLocation", position),
            OldExactLocation = ReadWkb(element, "oldExactLocation", position),
            NewExactLocation = ReadWkb(element, "newExactLocation", position),
        };
    }

    private static string ReadRequiredText(JsonElement element, string property, string position) =>
        ReadOptionalText(element, property, position) is { Length: > 0 } text
            ? text
            : throw new InvalidOperationException($"{position} has no {property}.");

    private static string? ReadOptionalText(JsonElement element, string property, string position)
    {
        if (!element.TryGetProperty(property, out var value) || value.ValueKind == JsonValueKind.Null)
            return null;

        return value.ValueKind == JsonValueKind.String
            ? value.GetString()
            : throw new InvalidOperationException($"{position} has a {property} that is not text.");
    }

    private static string? ReadLocation(JsonElement element, string property, string position) =>
        ReadOptionalText(element, property, position) is { } location && !string.IsNullOrWhiteSpace(location) ? location : null;

    private static byte[]? ReadWkb(JsonElement element, string property, string position)
    {
        if (ReadLocation(element, property, position) is not { } hex)
            return null;

        try
        {
            return Convert.FromHexString(hex);
        }
        catch (FormatException)
        {
            // No inner exception, as for invalid JSON: a failed step shows only the outermost and the innermost message.
            throw new InvalidOperationException($"{position} has an {property} that is not hex.");
        }
    }

    private static string? ReadValue(JsonElement element, string property)
    {
        if (!element.TryGetProperty(property, out var value))
            return null;

        return value.ValueKind switch
        {
            JsonValueKind.Null => null,
            JsonValueKind.String => value.GetString(),
            _ => JsonSerializer.Serialize(value, CompactValueOptions),
        };
    }
}
