using Geopilot.Pipeline.Visualization;
using Microsoft.Extensions.Logging.Abstractions;

namespace Geopilot.Pipeline.Test;

// PROTOTYPE (HtmlRendering)
[TestClass]
public class HtmlRendererTest
{
    private string directory = string.Empty;

    [TestInitialize]
    public void Initialize()
    {
        directory = Path.Combine(Path.GetTempPath(), "HtmlRenderer_" + Guid.NewGuid());
        Directory.CreateDirectory(directory);
    }

    [TestCleanup]
    public void Cleanup()
    {
        if (Directory.Exists(directory))
            Directory.Delete(directory, recursive: true);
    }

    [TestMethod]
    public async Task RenderAsyncWritesTheEnvelopeSoThatNoValueEndsTheScriptElement()
    {
        var templatePath = Path.Combine(directory, "template.html");
        await File.WriteAllTextAsync(templatePath, "<script type=\"application/json\">__GEOPILOT_VISUALIZATION__</script>");
        var renderer = new HtmlRenderer(templatePath, new PipelineFileManager(directory, "step"), NullLogger.Instance);

        var files = await renderer.RenderAsync(new Visualization<string>("xtfDiff", "</script><script>alert(1)</script>"), "diff", CancellationToken.None);

        var file = Assert.ContainsSingle(files);
        Assert.AreEqual("diff.html", file.OriginalFileName);
        Assert.AreEqual(
            "<script type=\"application/json\">{\"type\":\"xtfDiff\",\"data\":\"\\u003C/script\\u003E\\u003Cscript\\u003Ealert(1)\\u003C/script\\u003E\"}</script>",
            await File.ReadAllTextAsync(await file.GetLocalPathAsync()));
    }

    [TestMethod]
    public async Task RenderAsyncOffersNoFileWithoutTemplate()
    {
        var renderer = new HtmlRenderer(Path.Combine(directory, "missing.html"), new PipelineFileManager(directory, "step"), NullLogger.Instance);

        var files = await renderer.RenderAsync(new Visualization<string>("xtfDiff", "data"), "diff", CancellationToken.None);

        Assert.IsEmpty(files);
    }
}
