using Geopilot.PipelineCore.Pipeline;
using Microsoft.Extensions.Logging;
using System.Globalization;

namespace Geopilot.Pipeline.Channels.FileDrop;

/// <summary>
/// Places the files of a delivery in a folder of their own, <c>{baseDirectory}/{subfolder}/{delivery id}</c>, where
/// the systems of the recipient pick them up. The base configuration provides the base directory, the pipeline
/// definition or the mandate the subfolder. The files go to a temporary folder that is renamed at the end, so the
/// target never shows half a delivery, and a target that already holds exactly the files of the delivery counts as
/// delivered.
/// </summary>
internal sealed class FileDropChannel : IDeliveryChannel
{
    /// <summary>
    /// The name of the base configuration value with the base directory, below <c>Pipeline:ChannelConfigs</c>.
    /// </summary>
    internal const string BaseDirectoryKey = "baseDirectory";

    private static readonly LocalizedText BaseDirectoryMissingMessageFormat = new Dictionary<string, string>
    {
        { "de", "Das Basisverzeichnis <{0}> existiert nicht." },
        { "fr", "Le répertoire de base <{0}> n'existe pas." },
        { "it", "La directory di base <{0}> non esiste." },
        { "en", "The base directory <{0}> does not exist." },
    };

    private static readonly LocalizedText LinkMessageFormat = new Dictionary<string, string>
    {
        { "de", "Der Ordner <{0}> ist ein Link, dem die Ablage nicht folgt." },
        { "fr", "Le dossier <{0}> est un lien, que le dépôt ne suit pas." },
        { "it", "La cartella <{0}> è un collegamento, che il deposito non segue." },
        { "en", "The folder <{0}> is a link, which the file drop does not follow." },
    };

    private static readonly LocalizedText AlreadyDeliveredMessageFormat = new Dictionary<string, string>
    {
        { "de", "Die Lieferung liegt bereits in <{0}>." },
        { "fr", "La livraison se trouve déjà dans <{0}>." },
        { "it", "La consegna si trova già in <{0}>." },
        { "en", "The delivery already is in <{0}>." },
    };

    private static readonly LocalizedText ForeignFolderMessageFormat = new Dictionary<string, string>
    {
        { "de", "Der Ordner <{0}> existiert bereits, enthält aber nicht die Dateien dieser Lieferung." },
        { "fr", "Le dossier <{0}> existe déjà, mais ne contient pas les fichiers de cette livraison." },
        { "it", "La cartella <{0}> esiste già, ma non contiene i file di questa consegna." },
        { "en", "The folder <{0}> already exists but does not hold the files of this delivery." },
    };

    private static readonly LocalizedText NotPlainFileNameMessageFormat = new Dictionary<string, string>
    {
        { "de", "Der Dateiname <{0}> ist kein einfacher Dateiname." },
        { "fr", "Le nom de fichier <{0}> n'est pas un simple nom de fichier." },
        { "it", "Il nome file <{0}> non è un semplice nome di file." },
        { "en", "The file name <{0}> is not a plain file name." },
    };

    private static readonly LocalizedText DeliveredMessageFormat = new Dictionary<string, string>
    {
        { "de", "In <{0}> abgelegt." },
        { "fr", "Déposée dans <{0}>." },
        { "it", "Depositata in <{0}>." },
        { "en", "Delivered to <{0}>." },
    };

    // The second value is the text of the exception, as the runtime reports it.
    private static readonly LocalizedText PlacementFailedMessageFormat = new Dictionary<string, string>
    {
        { "de", "Die Lieferung konnte nicht in <{0}> abgelegt werden: {1}" },
        { "fr", "La livraison n'a pas pu être déposée dans <{0}>: {1}" },
        { "it", "Non è stato possibile depositare la consegna in <{0}>: {1}" },
        { "en", "The delivery could not be placed in <{0}>: {1}" },
    };

    private readonly string baseDirectory;
    private readonly string mandateDirectory;
    private readonly ILogger logger;

    /// <summary>
    /// Initializes a new instance of the <see cref="FileDropChannel"/> class.
    /// </summary>
    /// <param name="baseDirectory">The directory the base configuration provides for all file drops.</param>
    /// <param name="subfolder">The folder of the deliveries, a relative path below the base directory.</param>
    /// <param name="logger">The logger of the attempt.</param>
    /// <exception cref="ArgumentException">The subfolder does not lie below the base directory, or one of its segments
    /// consists of digits only or starts with a dot.</exception>
    public FileDropChannel([BaseConfigValue] string baseDirectory, [MandateValue] string subfolder, ILogger logger)
    {
        this.baseDirectory = Path.GetFullPath(baseDirectory);
        mandateDirectory = ResolveBelow(this.baseDirectory, subfolder);
        this.logger = logger;
    }

    /// <inheritdoc />
    public async Task<ChannelResult> DeliverAsync(DeliveryInfo delivery, IReadOnlyList<IDeliveryFile> files, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(delivery);
        ArgumentNullException.ThrowIfNull(files);

        // Never created here: a missing base directory is a missing mount, and nobody would read what lands next to it.
        if (!Directory.Exists(baseDirectory))
            return ChannelResult.Failure(BaseDirectoryMissingMessageFormat.Format(baseDirectory));

        if (FindLinkBelowTheBaseDirectory() is string link)
            return ChannelResult.Failure(LinkMessageFormat.Format(link));

        var deliveryFolder = delivery.Id.ToString(CultureInfo.InvariantCulture);
        var target = Path.Combine(mandateDirectory, deliveryFolder);

        // The leading dot lets whoever reads the drop skip it. Every attempt gets a folder of its own, so an attempt that
        // overran its time limit cannot remove or move the files of the next one.
        var partial = Path.Combine(mandateDirectory, $".{deliveryFolder}.{Guid.NewGuid():N}.partial");
        var delivered = false;
        try
        {
            // An earlier attempt that got through but could not report it left exactly these files. Anything else
            // belongs to another delivery with the same id, after a restored database or from another installation.
            if (Directory.Exists(target))
            {
                return await HoldsTheFilesAsync(target, files, cancellationToken).ConfigureAwait(false)
                    ? ChannelResult.Success(AlreadyDeliveredMessageFormat.Format(target))
                    : ChannelResult.Failure(ForeignFolderMessageFormat.Format(target));
            }

            // An attempt whose instance stopped leaves its temporary folder behind.
            // shortcut: only an attempt of the same delivery removes it, so the folder of a last attempt stays until an
            // admin resets the reaction.
            RemoveTemporaryFoldersOf(deliveryFolder);

            Directory.CreateDirectory(partial);
            foreach (var file in files)
            {
                if (!IsPlainFileName(file.Name))
                    return ChannelResult.Failure(NotPlainFileNameMessageFormat.Format(file.Name));

                await using var source = await file.OpenReadAsync(cancellationToken).ConfigureAwait(false);
                await using var destination = new FileStream(Path.Combine(partial, file.Name), FileMode.CreateNew, FileAccess.Write, FileShare.None, 81920, useAsync: true);
                await source.CopyToAsync(destination, cancellationToken).ConfigureAwait(false);
            }

            Directory.Move(partial, target);
            delivered = true;
            return ChannelResult.Success(DeliveredMessageFormat.Format(target));
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            return ChannelResult.Failure(PlacementFailedMessageFormat.Format(mandateDirectory, ex.Message));
        }
        finally
        {
            if (!delivered)
                RemoveTemporaryFolder(partial);
        }
    }

    private static string ResolveBelow(string baseDirectory, string subfolder)
    {
        if (string.IsNullOrWhiteSpace(subfolder) || Path.IsPathRooted(subfolder) || subfolder.Split('/', '\\').Contains(".."))
            throw new ArgumentException($"The subfolder <{subfolder}> is not a relative path without '..'.", nameof(subfolder));

        // The folders of the deliveries are named by their id, so a segment of digits could turn one subfolder into the
        // folder of a delivery of another.
        if (subfolder.Split('/', '\\').Any(segment => segment.Length > 0 && segment.All(char.IsAsciiDigit)))
            throw new ArgumentException($"The subfolder <{subfolder}> has a segment of digits only, which is how the folders of the deliveries are named.", nameof(subfolder));

        // An attempt removes the leftover temporary folders of its delivery, which start with a dot, so a subfolder of
        // another mandate named like one could vanish with every delivery in it.
        if (subfolder.Split('/', '\\').Any(segment => segment.StartsWith('.')))
            throw new ArgumentException($"The subfolder <{subfolder}> has a segment starting with a dot, which is how the file drop names its temporary folders.", nameof(subfolder));

        var resolved = Path.GetFullPath(Path.Combine(baseDirectory, subfolder));
        if (!resolved.StartsWith(Path.TrimEndingDirectorySeparator(baseDirectory) + Path.DirectorySeparatorChar, StringComparison.Ordinal))
            throw new ArgumentException($"The subfolder <{subfolder}> does not lie below the base directory.", nameof(subfolder));

        return resolved;
    }

    // Whoever reads the drop may write to it as well, so a link below the base directory could steer the files into a
    // directory geopilot can write to. The base directory itself may be a link or a mount.
    private string? FindLinkBelowTheBaseDirectory()
    {
        var root = Path.TrimEndingDirectorySeparator(baseDirectory);
        for (var directory = mandateDirectory; directory is not null && directory.Length > root.Length; directory = Path.GetDirectoryName(directory))
        {
            if (Directory.Exists(directory) && new DirectoryInfo(directory).LinkTarget is not null)
                return directory;
        }

        return null;
    }

    private void RemoveTemporaryFoldersOf(string deliveryFolder)
    {
        if (!Directory.Exists(mandateDirectory))
            return;

        foreach (var folder in Directory.EnumerateDirectories(mandateDirectory, $".{deliveryFolder}.*.partial"))
        {
            logger.LogInformation("Removing the temporary folder {Folder} that an earlier attempt left behind.", folder);
            RemoveTemporaryFolder(folder);
        }
    }

    private static async Task<bool> HoldsTheFilesAsync(string target, IReadOnlyList<IDeliveryFile> files, CancellationToken cancellationToken)
    {
        if (Directory.EnumerateDirectories(target).Any())
            return false;

        var existing = Directory.EnumerateFiles(target).ToDictionary(path => Path.GetFileName(path), path => new FileInfo(path).Length, StringComparer.Ordinal);
        if (existing.Count != files.Count)
            return false;

        foreach (var file in files)
        {
            if (!existing.TryGetValue(file.Name, out var length))
                return false;

            await using var source = await file.OpenReadAsync(cancellationToken).ConfigureAwait(false);
            if (!source.CanSeek || source.Length != length)
                return false;
        }

        return true;
    }

    private static bool IsPlainFileName(string name)
        => !string.IsNullOrWhiteSpace(name) && name != "." && name != ".." && Path.GetFileName(name) == name && name.IndexOfAny(Path.GetInvalidFileNameChars()) < 0;

    private void RemoveTemporaryFolder(string partial)
    {
        try
        {
            if (Directory.Exists(partial))
                Directory.Delete(partial, recursive: true);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            // Left for the next attempt, which removes it before it writes.
            logger.LogWarning(ex, "The temporary folder {Folder} could not be removed.", partial);
        }
    }
}
