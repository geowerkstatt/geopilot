using Geopilot.PipelineCore.Pipeline;
using System.ComponentModel.DataAnnotations;
using YamlDotNet.Serialization;

namespace Geopilot.Pipeline.Config;

/// <summary>
/// A start input of a <see cref="PipelineConfig"/>: something the pipeline needs at the start of a processing that
/// comes neither from the upload nor from the definition, such as a file of an earlier delivery. A step reads it as
/// input with <c>${start_input(id)}</c>, a condition sees it as <c>[start_input.id]</c>.
/// </summary>
public class StartInputConfig
{
    /// <summary>
    /// The type of a start input for which the supplier selects a file of an earlier delivery to the same mandate.
    /// </summary>
    public const string PreviousDeliveryAssetSelect = "previous_delivery_asset_select";

    /// <summary>
    /// The word that names a start input in <c>${start_input(id)}</c> and <c>[start_input.id]</c>. No step may have
    /// it as its id.
    /// </summary>
    internal const string Keyword = "start_input";

    /// <summary>
    /// The start input identifier, unique within the pipeline. Steps and conditions reference the start input by it.
    /// </summary>
    [YamlMember(Alias = "id")]
    [Required(AllowEmptyStrings = false, ErrorMessage = "Start Input ID is required.")]
    public required string Id { get; set; }

    /// <summary>
    /// The type of the start input. It decides who answers, which answers are allowed and what value a step gets.
    /// </summary>
    [YamlMember(Alias = "type")]
    [Required(AllowEmptyStrings = false, ErrorMessage = "Start Input Type is required.")]
    [AllowedValues(PreviousDeliveryAssetSelect, ErrorMessage = "Start Input Type is unknown. Known types: " + PreviousDeliveryAssetSelect + ".")]
    public required string Type { get; set; }

    /// <summary>
    /// The start input's localized display name, shown in the user interface.
    /// </summary>
    [YamlMember(Alias = "display_name")]
    [Required(ErrorMessage = "Start Input Display Name is required.")]
    public required LocalizedText DisplayName { get; set; }

    /// <summary>
    /// Optional configuration of the type: filters for the files of an earlier delivery that can be selected.
    /// </summary>
    [YamlMember(Alias = "config")]
    public PreviousDeliveryAssetSelectConfig? Config { get; set; }
}
