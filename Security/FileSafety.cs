namespace IOTC_Share.Security;

public static class FileSafety
{
    public static string SafeFileName(string suppliedName)
    {
        var name = Path.GetFileName(suppliedName);
        if (string.IsNullOrWhiteSpace(name) || name.IndexOfAny(Path.GetInvalidFileNameChars()) >= 0)
            throw new InvalidDataException("Invalid file name.");
        return name;
    }

    public static string UniquePath(string folder, string fileName)
    {
        Directory.CreateDirectory(folder);
        var safe = SafeFileName(fileName);
        var candidate = Path.Combine(folder, safe);
        if (!File.Exists(candidate)) return candidate;

        var stem = Path.GetFileNameWithoutExtension(safe);
        var ext = Path.GetExtension(safe);
        for (int i = 1; i < 10000; i++)
        {
            candidate = Path.Combine(folder, $"{stem} ({i}){ext}");
            if (!File.Exists(candidate)) return candidate;
        }
        throw new IOException("Could not create a unique destination filename.");
    }
}
