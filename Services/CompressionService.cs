using System.IO.Compression;

namespace IOTC_Share.Services;

public static class CompressionService
{
    // Creates a ZIP archive. CompressionLevel.NoCompression is useful for already-compressed media.
    public static string CreateArchive(IEnumerable<string> files, string destination, CompressionLevel level)
    {
        using var archive = ZipFile.Open(destination, ZipArchiveMode.Create);
        foreach (var file in files.Where(File.Exists)) archive.CreateEntryFromFile(file, Path.GetFileName(file), level);
        return destination;
    }
}
