namespace Geopilot.Api.Models;

/// <summary>
/// One start input of the pipeline of a <see cref="Recording"/> with the answer the processing started with, or without
/// one. Written at the start, so the choice stays answerable even when no step read it, and after the delivery it came
/// from is deleted.
/// </summary>
public class RecordingStartInput
{
    /// <summary>
    /// The unique identifier for the start input record.
    /// </summary>
    public int Id { get; set; }

    /// <summary>
    /// The run this start input belongs to.
    /// </summary>
    public int RecordingId { get; set; }

    /// <summary>
    /// The id of the start input in the pipeline definition.
    /// </summary>
    public string StartInputId { get; set; } = string.Empty;

    /// <summary>
    /// The id of the delivery whose file was chosen, or <see langword="null"/> without an answer. A plain value rather
    /// than a reference: deliveries are filtered once deleted, and the protocol has to stay readable after that.
    /// </summary>
    public int? DeliveryId { get; set; }

    /// <summary>
    /// The id of the asset of the chosen file, or <see langword="null"/> without an answer. A plain value, like
    /// <see cref="DeliveryId"/>.
    /// </summary>
    public int? AssetId { get; set; }

    /// <summary>
    /// The original name of the chosen file, or <see langword="null"/> without an answer.
    /// </summary>
    public string? FileName { get; set; }

    /// <summary>
    /// The SHA-256 of the chosen file as lowercase hex, computed when its delivery was created, or
    /// <see langword="null"/> without an answer.
    /// </summary>
    public string? Sha256 { get; set; }
}
