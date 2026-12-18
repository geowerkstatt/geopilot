using Geopilot.Pipeline;
using Geopilot.PipelineCore.Pipeline;

namespace Geopilot.Api.Processing;

/// <summary>
/// A pipeline ready to run together with the staged upload files it should process. Written to the
/// processing queue once a job's files have been staged, and consumed by the processing runner.
/// </summary>
/// <param name="Pipeline">The pipeline to run.</param>
/// <param name="Files">The uploaded files the run reads.</param>
/// <param name="MayDeliver">Whether whoever started the run may deliver to its mandate, see
/// <see cref="ProcessingJob.MayDeliver"/>. Only then are its delivery files staged.</param>
/// <param name="StartInputs">The answers to the start inputs of the pipeline, see <see cref="ProcessingJob.StartInputs"/>.</param>
public sealed record ProcessingWorkItem(IPipeline Pipeline, IReadOnlyList<IPipelineFile> Files, bool MayDeliver, IReadOnlyDictionary<string, PreviousDeliveryAsset> StartInputs);
