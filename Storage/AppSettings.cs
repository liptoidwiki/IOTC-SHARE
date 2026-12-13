using System.Text.Json;
namespace IOTC_Share.Storage;

public sealed class AppSettings
{
    public string[] PeerIps { get; set; } = [];
    public Dictionary<string, string> DeviceNames { get; set; } = new();
    public string ReceiveFolder { get; set; } = Environment.GetFolderPath(Environment.SpecialFolder.DesktopDirectory);
    public Dictionary<string, string> DeviceReceiveFolders { get; set; } = new();
    public int Port { get; set; } = 5050;
    public long MaxFileSizeMb { get; set; } = 2048;
    public int MaxParallelTransfers { get; set; } = 2;
    public bool AskEveryTime { get; set; } = true;
    public bool AutoAcceptTrusted { get; set; }
    public string[] TrustedIps { get; set; } = [];
    public string[] OutgoingTrustedIps { get; set; } = [];
    public string PairingKeyVerifier { get; set; } = "";
    public string PairingSaltBase64 { get; set; } = "";
    public string[] AllowedExtensions { get; set; } = [];
    public int RequestTimeoutSeconds { get; set; } = 120;
    public bool DarkMode { get; set; }
    public bool MinimizeToTray { get; set; } = true;
    public int CompressionLevel { get; set; } = 0;
    public int TransferLimitMbps { get; set; } = 0;
    public string Language { get; set; } = "Arabic";
}

public static class SettingsStore
{
    public static string DirectoryPath => Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData), "IOTC_Share");
    public static string SettingsPath => Path.Combine(DirectoryPath, "data.log");
    public static AppSettings Load()
    {
        try { if (File.Exists(SettingsPath)) return JsonSerializer.Deserialize<AppSettings>(File.ReadAllText(SettingsPath)) ?? new(); }
        catch { }
        return new();
    }
    public static void Save(AppSettings settings)
    {
        Directory.CreateDirectory(DirectoryPath);
        var temp = SettingsPath + ".tmp";
        File.WriteAllText(temp, JsonSerializer.Serialize(settings, new JsonSerializerOptions { WriteIndented = true }));
        File.Move(temp, SettingsPath, true);
    }
}
