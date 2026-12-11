using Geopilot.PipelineCore.Pipeline;

namespace Geopilot.PipelineCore.Ilitools;

/// <summary>
/// Interface for a client that interacts with the ili2gpkg tool.
/// </summary>
public interface IIli2GpkgClient
{
    /// <summary>
    /// Imports the schema from the INTERLIS model file <paramref name="modelFile"/> into the GeoPackage file <paramref name="outputFile"/>,
    /// optionally extending the existing schema if <paramref name="inputFile"/> is provided.
    /// </summary>
    /// <param name="args">Additional ili2gpkg arguments.</param>
    /// <param name="modelFile">INTERLIS model file.</param>
    /// <param name="outputFile">GeoPackage output file for the schema import.</param>
    /// <param name="logFile">File to write the ili2gpkg log to.</param>
    /// <param name="xtfLogFile">File to write the xtf log to.</param>
    /// <param name="inputFile">Optional input GeoPackage file.</param>
    /// <param name="modelRepositoryArchive">
    /// Optional ZIP archive of an INTERLIS model repository, reachable through the model dir entry <c>%XTF_DIR/repository</c>.
    /// This is how a repository that is not published can be used, and its content is trusted as configuration: it
    /// can define models, carry a validation profile and point at further repositories.
    /// </param>
    /// <param name="cancellationToken">Token to cancel the operation.</param>
    /// <returns>An <see cref="Ili2GpkgResult"/> indicating success.</returns>
    /// <exception cref="OperationCanceledException"><paramref name="cancellationToken"/> was cancelled.</exception>
    /// <exception cref="Exception">A technical error that says nothing about the data, for instance an ilitools-wrapper
    /// that cannot be reached, aborts the tool at its time limit or ends its response without a status, or a file of
    /// the response that cannot be written. Left uncaught, it fails the step. Input that ili2gpkg rejects, such as
    /// invalid data, gives an unsuccessful result instead.</exception>
    Task<Ili2GpkgResult> SchemaImportAsync(
        Ili2GpkgArgs args,
        IPipelineFile modelFile,
        IPipelineFile outputFile,
        IPipelineFile logFile,
        IPipelineFile xtfLogFile,
        IPipelineFile? inputFile = null,
        IPipelineFile? modelRepositoryArchive = null,
        CancellationToken cancellationToken = default);

    /// <summary>
    /// Imports the transfer files from <paramref name="transferFiles"/> into the GeoPackage read from
    /// <paramref name="inputFile"/>. On success, the populated GeoPackage is written to <paramref name="outputFile"/>.
    /// </summary>
    /// <param name="args">Additional ili2gpkg arguments.</param>
    /// <param name="inputFile">Input GeoPackage file. Required unless <see cref="Ili2GpkgArgs.DoSchemaImport"/> is specified.</param>
    /// <param name="outputFile">Output GeoPackage file for a successful import.</param>
    /// <param name="transferFiles">INTERLIS transfer files.</param>
    /// <param name="logFile">File to write the ili2gpkg log to.</param>
    /// <param name="xtfLogFile">File to write the xtf log to.</param>
    /// <param name="modelRepositoryArchive">
    /// Optional ZIP archive of an INTERLIS model repository, reachable through the model dir entry <c>%XTF_DIR/repository</c>.
    /// This is how a repository that is not published can be used, and its content is trusted as configuration: it
    /// can define models, carry a validation profile and point at further repositories.
    /// </param>
    /// <param name="modelFiles">
    /// Optional INTERLIS model files (<c>.ili</c>) delivered alongside the transfer files. The service stores
    /// them in their own subfolder of the session under names of its own, so a repository index cannot be smuggled
    /// in, which makes this the channel for models from an unreviewed source such as an upload. They are visible
    /// only through the entry <c>%XTF_DIR/models</c> in <see cref="Ili2GpkgArgs.ModelDirs"/>; its position decides
    /// the precedence against the other sources.
    /// </param>
    /// <param name="cancellationToken">Token to cancel the operation.</param>
    /// <returns>An <see cref="Ili2GpkgResult"/> indicating success.</returns>
    /// <exception cref="OperationCanceledException"><paramref name="cancellationToken"/> was cancelled.</exception>
    /// <exception cref="Exception">A technical error that says nothing about the data, for instance an ilitools-wrapper
    /// that cannot be reached, aborts the tool at its time limit or ends its response without a status, or a file of
    /// the response that cannot be written. Left uncaught, it fails the step. Input that ili2gpkg rejects, such as
    /// invalid data, gives an unsuccessful result instead.</exception>
    Task<Ili2GpkgResult> ImportAsync(
        Ili2GpkgArgs args,
        IPipelineFile? inputFile,
        IPipelineFile outputFile,
        IReadOnlyList<IPipelineFile> transferFiles,
        IPipelineFile logFile,
        IPipelineFile xtfLogFile,
        IPipelineFile? modelRepositoryArchive = null,
        IReadOnlyList<IPipelineFile>? modelFiles = null,
        CancellationToken cancellationToken = default);

    /// <summary>
    /// Exports the data from the GeoPackage file <paramref name="gpkgFile"/> into the INTERLIS transfer file <paramref name="transferFile"/>.
    /// </summary>
    /// <param name="args">Additional ili2gpkg arguments.</param>
    /// <param name="gpkgFile">GeoPackage file to export data from.</param>
    /// <param name="transferFile">INTERLIS transfer file for the exported data.</param>
    /// <param name="logFile">File to write the ili2gpkg log to.</param>
    /// <param name="xtfLogFile">File to write the xtf log to.</param>
    /// <param name="modelRepositoryArchive">
    /// Optional ZIP archive of an INTERLIS model repository, reachable through the model dir entry <c>%XTF_DIR/repository</c>.
    /// This is how a repository that is not published can be used, and its content is trusted as configuration: it
    /// can define models, carry a validation profile and point at further repositories.
    /// </param>
    /// <param name="modelFiles">
    /// Optional INTERLIS model files (<c>.ili</c>) delivered with the request, stored in their own subfolder
    /// of the session under names of its own and visible only through the entry <c>%XTF_DIR/models</c> in
    /// <see cref="Ili2GpkgArgs.ModelDirs"/>.
    /// </param>
    /// <param name="cancellationToken">Token to cancel the operation.</param>
    /// <returns>An <see cref="Ili2GpkgResult"/> indicating success.</returns>
    /// <exception cref="OperationCanceledException"><paramref name="cancellationToken"/> was cancelled.</exception>
    /// <exception cref="Exception">A technical error that says nothing about the data, for instance an ilitools-wrapper
    /// that cannot be reached, aborts the tool at its time limit or ends its response without a status, or a file of
    /// the response that cannot be written. Left uncaught, it fails the step. Input that ili2gpkg rejects, such as
    /// invalid data, gives an unsuccessful result instead.</exception>
    Task<Ili2GpkgResult> ExportAsync(
        Ili2GpkgArgs args,
        IPipelineFile gpkgFile,
        IPipelineFile transferFile,
        IPipelineFile logFile,
        IPipelineFile xtfLogFile,
        IPipelineFile? modelRepositoryArchive = null,
        IReadOnlyList<IPipelineFile>? modelFiles = null,
        CancellationToken cancellationToken = default);

    /// <summary>
    /// Updates the data in the GeoPackage file <paramref name="inputFile"/> with the INTERLIS transfer files <paramref name="transferFiles"/>.
    /// </summary>
    /// <param name="args">Additional ili2gpkg arguments.</param>
    /// <param name="inputFile">Input GeoPackage file.</param>
    /// <param name="outputFile">Output GeoPackage file for a successful update.</param>
    /// <param name="transferFiles">INTERLIS transfer files for the updated data.</param>
    /// <param name="logFile">File to write the ili2gpkg log to.</param>
    /// <param name="xtfLogFile">File to write the xtf log to.</param>
    /// <param name="modelRepositoryArchive">
    /// Optional ZIP archive of an INTERLIS model repository, reachable through the model dir entry <c>%XTF_DIR/repository</c>.
    /// This is how a repository that is not published can be used, and its content is trusted as configuration: it
    /// can define models, carry a validation profile and point at further repositories.
    /// </param>
    /// <param name="modelFiles">
    /// Optional INTERLIS model files (<c>.ili</c>) delivered alongside the transfer files. The service stores
    /// them in their own subfolder of the session under names of its own, so a repository index cannot be smuggled
    /// in, which makes this the channel for models from an unreviewed source such as an upload. They are visible
    /// only through the entry <c>%XTF_DIR/models</c> in <see cref="Ili2GpkgArgs.ModelDirs"/>; its position decides
    /// the precedence against the other sources.
    /// </param>
    /// <param name="cancellationToken">Token to cancel the operation.</param>
    /// <returns>An <see cref="Ili2GpkgResult"/> indicating success.</returns>
    /// <exception cref="OperationCanceledException"><paramref name="cancellationToken"/> was cancelled.</exception>
    /// <exception cref="Exception">A technical error that says nothing about the data, for instance an ilitools-wrapper
    /// that cannot be reached, aborts the tool at its time limit or ends its response without a status, or a file of
    /// the response that cannot be written. Left uncaught, it fails the step. Input that ili2gpkg rejects, such as
    /// invalid data, gives an unsuccessful result instead.</exception>
    Task<Ili2GpkgResult> UpdateAsync(
        Ili2GpkgArgs args,
        IPipelineFile inputFile,
        IPipelineFile outputFile,
        IReadOnlyList<IPipelineFile> transferFiles,
        IPipelineFile logFile,
        IPipelineFile xtfLogFile,
        IPipelineFile? modelRepositoryArchive = null,
        IReadOnlyList<IPipelineFile>? modelFiles = null,
        CancellationToken cancellationToken = default);

    /// <summary>
    /// Validates the data in the GeoPackage file <paramref name="gpkgFile"/>.
    /// </summary>
    /// <param name="args">Additional ili2gpkg arguments.</param>
    /// <param name="gpkgFile">GeoPackage file to validate data from.</param>
    /// <param name="logFile">File to write the validation log to.</param>
    /// <param name="xtfLogFile">File to write the xtf validation log to.</param>
    /// <param name="modelRepositoryArchive">
    /// Optional ZIP archive of an INTERLIS model repository, reachable through the model dir entry <c>%XTF_DIR/repository</c>.
    /// This is how a repository that is not published can be used, and its content is trusted as configuration: it
    /// can define models, carry a validation profile and point at further repositories.
    /// </param>
    /// <param name="modelFiles">
    /// Optional INTERLIS model files (<c>.ili</c>) delivered with the request, stored in their own subfolder
    /// of the session under names of its own and visible only through the entry <c>%XTF_DIR/models</c> in
    /// <see cref="Ili2GpkgArgs.ModelDirs"/>.
    /// </param>
    /// <param name="cancellationToken">Token to cancel the operation.</param>
    /// <returns>An <see cref="Ili2GpkgResult"/> indicating success.</returns>
    /// <exception cref="OperationCanceledException"><paramref name="cancellationToken"/> was cancelled.</exception>
    /// <exception cref="Exception">A technical error that says nothing about the data, for instance an ilitools-wrapper
    /// that cannot be reached, aborts the tool at its time limit or ends its response without a status, or a file of
    /// the response that cannot be written. Left uncaught, it fails the step. Input that ili2gpkg rejects, such as
    /// invalid data, gives an unsuccessful result instead.</exception>
    Task<Ili2GpkgResult> ValidateAsync(
        Ili2GpkgArgs args,
        IPipelineFile gpkgFile,
        IPipelineFile logFile,
        IPipelineFile xtfLogFile,
        IPipelineFile? modelRepositoryArchive = null,
        IReadOnlyList<IPipelineFile>? modelFiles = null,
        CancellationToken cancellationToken = default);
}
