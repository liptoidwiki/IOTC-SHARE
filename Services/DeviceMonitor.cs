using System.Net.NetworkInformation;
using System.Net;

namespace IOTC_Share.Services;

public sealed record DeviceState(string Ip, bool Online, long RoundtripMs, DateTime CheckedAt);
public static class DeviceMonitor
{
    public static async Task<DeviceState> PingAsync(string ip, int timeoutMs = 1800, CancellationToken token = default)
    {
        using var ping = new Ping();
        try { var reply = await ping.SendPingAsync(IPAddress.Parse(ip), timeoutMs).WaitAsync(token); return new(ip, reply.Status == IPStatus.Success, reply.RoundtripTime, DateTime.Now); }
        catch { return new(ip, false, -1, DateTime.Now); }
    }
}
