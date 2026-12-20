using System.IO.Compression;

namespace LogLens.Services.Input;

// Opens an uploaded file as one or more logs: plain files as they are, .gz unpacked, every log file in a .zip
public static class LogFileOpener
{
    public static readonly string[] TextExtensions = [".log", ".txt", ".json", ".out", ".csv", ".ndjson", ".jsonl"];
    public static readonly string[] ArchiveExtensions = [".gz", ".zip"];
    public static IEnumerable<string> AllowedExtensions => TextExtensions.Concat(ArchiveExtensions);

    // Limits that keep a small archive from unpacking into something huge
    private const long MaxUnpackedBytes = 4L * 1024 * 1024 * 1024;
    private const int MaxZipEntries = 500;

    public static bool IsAllowed(string fileName) =>
        AllowedExtensions.Contains(Path.GetExtension(fileName).ToLowerInvariant());

    public static IEnumerable<LogFilePart> Open(string fileName, Stream stream)
    {
        var ext = Path.GetExtension(fileName).ToLowerInvariant();
        if (ext == ".gz")
        {
            yield return new LogFilePart(Path.GetFileNameWithoutExtension(fileName),
                new SizeLimitedStream(new GZipStream(stream, CompressionMode.Decompress), MaxUnpackedBytes));
            yield break;
        }
        if (ext != ".zip")
        {
            yield return new LogFilePart(fileName, stream);
            yield break;
        }

        using var zip = new ZipArchive(stream, ZipArchiveMode.Read);
        var entries = zip.Entries
            .Where(e => e.Length > 0 && !e.FullName.EndsWith('/'))
            .Where(e => !e.FullName.Contains("__MACOSX/") && !e.Name.StartsWith('.'))
            .Where(e => TextExtensions.Contains(Path.GetExtension(e.Name).ToLowerInvariant()) || Path.GetExtension(e.Name).Length == 0)
            .OrderBy(e => e.FullName, StringComparer.OrdinalIgnoreCase)
            .Take(MaxZipEntries)
            .ToList();
        long budget = MaxUnpackedBytes;
        foreach (var entry in entries)
        {
            if (entry.Length > budget)
                throw new InvalidDataException("The files in the .zip are larger than 4 GB together.");
            budget -= entry.Length;
            using var s = new SizeLimitedStream(entry.Open(), entry.Length + 1);
            yield return new LogFilePart(entry.FullName, s);
        }
    }
}
