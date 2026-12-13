using System.Text.Json;

namespace IOTC_Share.Services;

public sealed record ResumeCheckpoint(string TransferId, string SourcePath, string DestinationPath, long CompletedBytes, long TotalBytes, string Sha256, DateTime UpdatedAt);
public static class ResumeStore
{
    private static string Root => Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData), "IOTC_Share", "resume");
    public static void Save(ResumeCheckpoint checkpoint)
    {
        Directory.CreateDirectory(Root);
        var path = Path.Combine(Root, SafeName(checkpoint.TransferId) + ".json");
        var temp = path + ".tmp";
        File.WriteAllText(temp, JsonSerializer.Serialize(checkpoint, new JsonSerializerOptions { WriteIndented = true }));
        File.Move(temp, path, true);
    }
    public static IReadOnlyList<ResumeCheckpoint> LoadAll()
    {
        if (!Directory.Exists(Root)) return [];
        var list = new List<ResumeCheckpoint>();
        foreach (var f in Directory.EnumerateFiles(Root, "*.json")) try { var item = JsonSerializer.Deserialize<ResumeCheckpoint>(File.ReadAllText(f)); if (item != null) list.Add(item); } catch { }
        return list.OrderByDescending(x => x.UpdatedAt).ToArray();
    }
    public static void Delete(string id) { var p = Path.Combine(Root, SafeName(id) + ".json"); if (File.Exists(p)) File.Delete(p); }
    private static string SafeName(string s) => Convert.ToHexString(System.Security.Cryptography.SHA256.HashData(System.Text.Encoding.UTF8.GetBytes(s)))[..24];
}
