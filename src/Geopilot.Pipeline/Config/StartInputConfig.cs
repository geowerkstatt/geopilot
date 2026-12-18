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
    /// The word that names a start input in <c>${start_input(id)}</c> and <c>[start_input.id]</c>. No step may have
    /// it as its id.
    /// </summary>
    internal const string Keyword = "start_input";

    /// <summary>
    /// What a start input id may look like: a word, because a condition only reads words in <c>[start_input.id]</c>,
    /// and at most 128 characters, because it ends up in the database.
    /// </summary>
    internal const string IdPattern = "^[a-z0-9][a-z0-9_]{0,127}$";

    /// <summary>
    /// The start input identifier, unique within the pipeline. Steps and conditions reference the start input by it.
    /// </summary>
    [YamlMember(Alias = "id")]
    [Required(AllowEmptyStrings = false, ErrorMessage = "Start Input ID is required.")]
    [RegularExpression(IdPattern, ErrorMessage = "A start input id consists of lowercase letters, digits and '_', starts with a letter or digit and has at most 128 characters.")]
    public required string Id { get; set; }

    /// <summary>
    /// The type of the start input. <see langword="null"/> only in a definition without a type, which the check on
    /// load rejects, as it rejects a number that names no type: YamlDotNet reads any number into an enum.
    /// </summary>
    [YamlMember(Alias = "type")]
    [Required(ErrorMessage = "Start Input Type is required.")]
    [EnumDataType(typeof(StartInputType), ErrorMessage = "Start Input Type is unknown.")]
    public required StartInputType? Type { get; set; }

    /// <summary>
    /// The start input's localized display name, shown in the user interface.
    /// </summary>
    [YamlMember(Alias = "display_name")]
    [Required(ErrorMessage = "Start Input Display Name is required.")]
    public required LocalizedText DisplayName { get; set; }

    /// <summary>
    /// Optional configuration of the type: filters for the files of an earlier delivery that can be selected.
    /// </summary>
    // shortcut: typed for the one type there is; a type with config keys of its own changes the type of this property.
    [YamlMember(Alias = "config")]
    public PreviousDeliveryAssetSelectConfig? Config { get; set; }
}
