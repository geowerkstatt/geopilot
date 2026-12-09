using Geopilot.Pipeline.Processes.XtfDiff;
using System.Text.Json;

namespace Geopilot.Pipeline.Test.Processes;

[TestClass]
public class DiffFileReaderTest
{
    [TestMethod]
    public async Task ReadsTheExactLocationsAsWkb()
    {
        var changes = await ReadAsync("xtfDiffToolDiff.json");

        using var diff = JsonDocument.Parse(await File.ReadAllTextAsync(FixturePath("xtfDiffToolDiff.json")));
        var entries = diff.RootElement.EnumerateArray().ToList();
        Assert.HasCount(entries.Count, changes);
        for (var index = 0; index < entries.Count; index++)
        {
            AssertWkb(entries[index], "oldExactLocation", changes[index].OldExactLocation);
            AssertWkb(entries[index], "newExactLocation", changes[index].NewExactLocation);
        }

        Assert.AreEqual(13, changes.Count(change => change.OldExactLocation is not null));
        Assert.AreEqual(13, changes.Count(change => change.NewExactLocation is not null));
    }

    [TestMethod]
    public async Task RejectsAnExactLocationThatIsNotHex()
    {
        var exception = await Assert.ThrowsExactlyAsync<InvalidOperationException>(() => ReadAsync("exactLocationNotHex.json"));

        StringAssert.Contains(exception.Message, "exactLocationNotHex.json");
        StringAssert.Contains(exception.Message, "oldExactLocation");
    }

    private static void AssertWkb(JsonElement entry, string property, byte[]? actual)
    {
        if (entry.TryGetProperty(property, out var hex))
            CollectionAssert.AreEqual(Convert.FromHexString(hex.GetString() ?? string.Empty), actual, $"The {property} has to arrive as the bytes of its hex.");
        else
            Assert.IsNull(actual, $"An entry without {property} has no exact location.");
    }

    private static Task<IReadOnlyList<DiffChange>> ReadAsync(string fileName) =>
        DiffFileReader.ReadAsync(new PipelineFile(FixturePath(fileName), fileName), CancellationToken.None);

    private static string FixturePath(string fileName) => Path.Combine("TestData", "XtfDiffVisualization", fileName);
}
