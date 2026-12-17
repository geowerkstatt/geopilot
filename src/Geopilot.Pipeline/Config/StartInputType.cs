using System.Runtime.Serialization;

namespace Geopilot.Pipeline.Config;

/// <summary>
/// The type of a start input. It decides who answers, which answers are allowed and what value a step gets.
/// </summary>
public enum StartInputType
{
    /// <summary>
    /// Before the start, the supplier selects a file of an earlier delivery to the same mandate, or nothing.
    /// </summary>
    [EnumMember(Value = "previous_delivery_asset_select")]
    PreviousDeliveryAssetSelect,
}
