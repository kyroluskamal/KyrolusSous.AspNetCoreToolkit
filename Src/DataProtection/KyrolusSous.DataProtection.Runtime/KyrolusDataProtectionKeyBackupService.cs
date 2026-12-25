using System.Text;
using KyrolusSous.DataProtection.Abstractions;

namespace KyrolusSous.DataProtection.Runtime;

public sealed class KyrolusDataProtectionKeyBackupService(
    IKyrolusDataProtectionKeyRepository repository)
{
    private readonly IKyrolusDataProtectionKeyRepository repository =
        repository ?? throw new ArgumentNullException(nameof(repository));

    private static readonly char[] InvalidFileNameChars = Path.GetInvalidFileNameChars();

    public async Task ExportToDirectoryAsync(string directoryPath, CancellationToken cancellationToken = default)
    {
        if (string.IsNullOrWhiteSpace(directoryPath))
        {
            throw new ArgumentException("Directory path is required.", nameof(directoryPath));
        }

        EnsurePrivateDirectory(directoryPath);

        var documents = await repository.ExportAsync(cancellationToken).ConfigureAwait(false);
        foreach (var document in documents)
        {
            var safeName = SanitizeFileName(document.FriendlyName);
            var filePath = Path.Combine(directoryPath, $"{safeName}.xml");
            var tempPath = Path.Combine(directoryPath, $"{safeName}.tmp.{Guid.NewGuid():N}");

            try
            {
                await WritePrivateTextFileAsync(tempPath, document.Xml, cancellationToken).ConfigureAwait(false);
                File.Move(tempPath, filePath, overwrite: true);
            }
            finally
            {
                if (File.Exists(tempPath))
                {
                    try { File.Delete(tempPath); } catch { }
                }
            }
        }
    }

    public async Task ImportFromDirectoryAsync(string directoryPath, CancellationToken cancellationToken = default)
    {
        if (string.IsNullOrWhiteSpace(directoryPath))
        {
            throw new ArgumentException("Directory path is required.", nameof(directoryPath));
        }

        if (!Directory.Exists(directoryPath))
        {
            throw new DirectoryNotFoundException(directoryPath);
        }

        var documents = new List<KyrolusDataProtectionKeyDocument>();
        foreach (var path in Directory.EnumerateFiles(directoryPath, "*.xml"))
        {
            var xml = await File.ReadAllTextAsync(path, cancellationToken).ConfigureAwait(false);
            documents.Add(new KyrolusDataProtectionKeyDocument(
                FriendlyName: Path.GetFileNameWithoutExtension(path),
                Xml: xml));
        }

        await repository.ImportAsync(documents, cancellationToken).ConfigureAwait(false);
    }

    private static string SanitizeFileName(string name)
    {
        if (string.IsNullOrWhiteSpace(name)) return "key";

        var chars = name.ToCharArray();
        for (var i = 0; i < chars.Length; i++)
        {
            if (Array.IndexOf(InvalidFileNameChars, chars[i]) >= 0)
            {
                chars[i] = '_';
            }
        }
        return new string(chars);
    }

    internal static void EnsurePrivateDirectory(string directoryPath)
    {
        if (OperatingSystem.IsWindows())
        {
            Directory.CreateDirectory(directoryPath);
        }
        else
        {
            const UnixFileMode dirMode =
                UnixFileMode.UserRead | UnixFileMode.UserWrite | UnixFileMode.UserExecute;
            Directory.CreateDirectory(directoryPath, dirMode);
            File.SetUnixFileMode(directoryPath, dirMode);
        }
    }

    internal static async Task WritePrivateTextFileAsync(string path, string content, CancellationToken cancellationToken)
    {
        var options = new FileStreamOptions
        {
            Mode = FileMode.CreateNew,
            Access = FileAccess.Write,
            Share = FileShare.None,
            Options = FileOptions.Asynchronous
        };

        if (!OperatingSystem.IsWindows())
        {
            options.UnixCreateMode = UnixFileMode.UserRead | UnixFileMode.UserWrite;
        }

        await using var stream = new FileStream(path, options);
        await using var writer = new StreamWriter(stream, new UTF8Encoding(encoderShouldEmitUTF8Identifier: false));
        await writer.WriteAsync(content.AsMemory(), cancellationToken).ConfigureAwait(false);
        await writer.FlushAsync(cancellationToken).ConfigureAwait(false);
    }

    internal static void WritePrivateTextFileAtomic(string directoryPath, string filePath, string content)
    {
        EnsurePrivateDirectory(directoryPath);
        var tempPath = Path.Combine(directoryPath, $"{Path.GetFileName(filePath)}.tmp.{Guid.NewGuid():N}");
        try
        {
            var options = new FileStreamOptions
            {
                Mode = FileMode.CreateNew,
                Access = FileAccess.Write,
                Share = FileShare.None
            };

            if (!OperatingSystem.IsWindows())
            {
                options.UnixCreateMode = UnixFileMode.UserRead | UnixFileMode.UserWrite;
            }

            using (var stream = new FileStream(tempPath, options))
            using (var writer = new StreamWriter(stream, new UTF8Encoding(encoderShouldEmitUTF8Identifier: false)))
            {
                writer.Write(content);
                writer.Flush();
            }

            File.Move(tempPath, filePath, overwrite: true);
        }
        finally
        {
            if (File.Exists(tempPath))
            {
                try { File.Delete(tempPath); } catch { }
            }
        }
    }
}
