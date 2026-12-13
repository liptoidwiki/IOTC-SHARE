using System.Text;
namespace IOTC_Share.Storage;

public sealed record TransferRecord(DateTime Time, string Direction, string FileName, long Bytes, string Device, string Ip, string Status, string Details = "");
public static class TransferHistory
{
    public static string LogPath => Path.Combine(SettingsStore.DirectoryPath, "transfers.csv");
    public static void Add(TransferRecord r)
    {
        Directory.CreateDirectory(SettingsStore.DirectoryPath);
        bool header = !File.Exists(LogPath);
        using var w = new StreamWriter(LogPath, true, new UTF8Encoding(true));
        if (header) w.WriteLine("Time,Direction,FileName,Bytes,Device,IP,Status,Details");
        w.WriteLine(string.Join(",", new[] { r.Time.ToString("O"), r.Direction, r.FileName, r.Bytes.ToString(), r.Device, r.Ip, r.Status, r.Details }.Select(Csv)));
    }
    private static string Csv(string s) => "\"" + (s ?? "").Replace("\"", "\"\"") + "\"";
}
