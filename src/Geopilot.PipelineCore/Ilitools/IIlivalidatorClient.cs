using Geopilot.PipelineCore.Pipeline;

namespace Geopilot.PipelineCore.Ilitools;

/// <summary>
/// Interface for a client that interacts with the ilivalidator tool.
/// </summary>
public interface IIlivalidatorClient
{
    /// <summary>
    /// Validates the INTERLIS transfer file <paramref name="transferFile"/> against its models. The tool writes its
    /// own log to <paramref name="logFile"/> and the errors as an INTERLIS transfer file to
    /// <paramref name="xtfLogFile"/>; both are written whether the validation succeeds or fails.
    /// </summary>
    /// <param name="args">Additional ilivalidator arguments.</param>
    /// <param name="transferFile">INTERLIS transfer file to validate.</param>
    /// <param name="logFile">File to write the ilivalidator log to.</param>
    /// <param name="xtfLogFile">File to write the XTF validation log to.</param>
    /// <param name="modelRepositoryArchive">
    /// Optional ZIP archive of an INTERLIS model repository. The service unpacks it into its own subfolder of the
    /// session, which <see cref="IlivalidatorArgs.ModelDirs"/> reaches through the entry <c>%ITF_DIR/repository</c>.
    /// This is how a repository that is not published can be used, and its content is trusted as configuration: it
    /// can define models, carry a validation profile and point at further repositories.
    /// </param>
    /// <param name="modelFiles">
    /// Optional INTERLIS model files (<c>.ili</c>) delivered alongside the transfer file. The service stores
    /// them in their own subfolder of the session under names of its own, so a repository index (<c>ilidata.xml</c>,
    /// <c>ilisite.xml</c>, <c>ilimodels.xml</c>) cannot be smuggled in, which makes this the channel for models from
    /// an unreviewed source such as an upload. They are visible only through the entry <c>%ITF_DIR/models</c> in
    /// <see cref="IlivalidatorArgs.ModelDirs"/>; its position decides the precedence against the other sources,
    /// unreviewed content belongs at the end.
    /// </param>
    /// <param name="refMappingFile">
    /// Optional reference data mapping in the model <c>IliVRefData_V1_0</c>, sent along in place of
    /// <see cref="IlivalidatorArgs.RefMapping"/>; the service rejects a request with both. The reference data it names
    /// still resolve through <see cref="IlivalidatorArgs.ModelDirs"/>. Its content is trusted as configuration like the
    /// repository archive, because the tool fetches whatever it names, so it never comes from an upload.
    /// </param>
    /// <param name="referenceDataFiles">
    /// Optional reference data (XTF or XML, not ITF) the tool loads next to the transfer file without validating it,
    /// such as a catalog the transfer file references. References into them are only checked with
    /// <see cref="IlivalidatorArgs.AllObjectsAccessible"/>. Unlike a repository they name no further sources, so they
    /// may come from an upload; whether delivered reference data count is up to whoever wires them. Requires
    /// ilivalidator 1.15.0 or newer, the service rejects them for an older version before the tool runs.
    /// </param>
    /// <param name="cancellationToken">Token to cancel the operation.</param>
    /// <returns>An <see cref="IlivalidatorResult"/> indicating whether the validation succeeded.</returns>
    /// <exception cref="OperationCanceledException"><paramref name="cancellationToken"/> was cancelled.</exception>
    /// <exception cref="Exception">A technical error that says nothing about the data, for instance an ilitools-wrapper
    /// that cannot be reached, aborts the validation at its time limit or ends its response without a status. Left
    /// uncaught, it fails the step. Invalid data are a failed validation instead.</exception>
    Task<IlivalidatorResult> ValidateAsync(
        IlivalidatorArgs args,
        IPipelineFile transferFile,
        IPipelineFile logFile,
        IPipelineFile xtfLogFile,
        IPipelineFile? modelRepositoryArchive = null,
        IReadOnlyList<IPipelineFile>? modelFiles = null,
        IPipelineFile? refMappingFile = null,
        IReadOnlyList<IPipelineFile>? referenceDataFiles = null,
        CancellationToken cancellationToken = default);
}
