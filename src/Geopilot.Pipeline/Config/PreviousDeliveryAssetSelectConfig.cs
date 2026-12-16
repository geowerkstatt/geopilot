using YamlDotNet.Serialization;

namespace Geopilot.Pipeline.Config;

/// <summary>
/// The <see cref="StartInputConfig.Config"/> of a start input of type
/// <see cref="StartInputConfig.PreviousDeliveryAssetSelect"/>. Its filters decide which files of an earlier delivery
/// can be selected. All filters apply together, and an empty filter restricts nothing.
/// </summary>
/// <remarks>
/// The keys are written like those of a <c>default_config</c>, in camelCase, so the naming convention of the
/// definition does not apply to them.
/// </remarks>
public class PreviousDeliveryAssetSelectConfig
{
    /// <summary>
    /// The allowed file extensions without the leading dot, such as <c>xtf</c>, compared without regard to case.
    /// </summary>
    [YamlMember(Alias = "fileExtensions", ApplyNamingConventions = false)]
    public List<string>? FileExtensions { get; set; }

    /// <summary>
    /// The id of a step of the same pipeline that adds files to the delivery. Only files this step delivered in the
    /// earlier delivery can be selected.
    /// </summary>
    [YamlMember(Alias = "deliveringStep", ApplyNamingConventions = false)]
    public string? DeliveringStep { get; set; }
}
