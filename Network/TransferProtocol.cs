using System.Buffers.Binary;
using System.Net.Sockets;
using System.Text;
using System.Diagnostics;
using IOTC_Share.Security;
using IOTC_Share.Services;

namespace IOTC_Share.Network;

// V3 protocol: header -> receiver approval byte -> body -> receiver verification acknowledgement.
internal static class TransferProtocol
{
    public static async Task<bool> SendAsync(NetworkStream stream, string path, IProgress<long>? progress, CancellationToken token, int limitMbps = 0, string? pairingSecret = null)
    {
        // V8 first-contact authentication: server supplies a fresh challenge and its random salt.
        if (string.IsNullOrEmpty(pairingSecret))
            await stream.WriteAsync(new byte[] { 0 }, token); // existing trusted peer
        else
        {
            await stream.WriteAsync(new byte[] { 1 }, token);
            byte[] ready = new byte[1];
            await ReadExact(stream, ready, token);
            if (ready[0] != 1) throw new UnauthorizedAccessException("الجهاز المستقبل لم يفعّل رمز الاقتران.");
            byte[] salt = new byte[16];
            byte[] challenge = new byte[32];
            await ReadExact(stream, salt, token);
            await ReadExact(stream, challenge, token);
            var proof = PairingService.CreateProof(PairingService.DeriveKey(pairingSecret, salt), challenge);
            await stream.WriteAsync(proof, token);
        }
        byte[] authReply = new byte[1];
        await ReadExact(stream, authReply, token);
        if (authReply[0] != 1) throw new UnauthorizedAccessException("فشل التحقق من رمز الاقتران.");

        var info = new FileInfo(path);
        var name = Encoding.UTF8.GetBytes(Path.GetFileName(path));
        var hash = Convert.FromHexString(await HashManager.Sha256Async(path, token));
        await stream.WriteAsync(Encoding.ASCII.GetBytes("IOTC8"), token);
        await WriteInt32(stream, name.Length, token);
        await WriteInt64(stream, info.Length, token);
        await stream.WriteAsync(hash, token);
        await stream.WriteAsync(name, token);
        var answer = new byte[1]; await ReadExact(stream, answer, token);
        if (answer[0] is not (1 or 2)) throw new IOException("Receiver declined or timed out.");
        bool receiverTrustedSender = answer[0] == 2;

        // The receiver returns the durable partial-file length after approval.
        long resumeOffset = await ReadInt64(stream, token);
        if (resumeOffset < 0 || resumeOffset > info.Length) throw new InvalidDataException("Invalid resume offset.");
        await using var input = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.Read, 4 * 1024 * 1024, FileOptions.Asynchronous | FileOptions.SequentialScan);
        input.Position = resumeOffset;
        byte[] buffer = new byte[4 * 1024 * 1024]; long total = resumeOffset; int read;
        progress?.Report(total);
        long minTicks = limitMbps > 0 ? (long)(Stopwatch.Frequency * (buffer.Length / (limitMbps * 1024d * 1024d))) : 0;
        while ((read = await input.ReadAsync(buffer, token)) > 0)
        {
            long start = Stopwatch.GetTimestamp();
            await stream.WriteAsync(buffer.AsMemory(0, read), token);
            total += read; progress?.Report(total);
            if (minTicks > 0) { long elapsed = Stopwatch.GetTimestamp() - start; if (elapsed < minTicks) await Task.Delay(TimeSpan.FromSeconds((minTicks - elapsed) / (double)Stopwatch.Frequency), token); }
        }
        await stream.FlushAsync(token);
        await ReadExact(stream, answer, token);
        if (answer[0] != 1) throw new InvalidDataException("Receiver could not verify the file.");
        return receiverTrustedSender;
    }

    public static async Task<bool> AuthenticateIncomingAsync(NetworkStream stream, bool trustedPeer, string verifier, string saltBase64, CancellationToken token)
    {
        byte[] mode = new byte[1];
        await ReadExact(stream, mode, token);
        if (mode[0] == 0) return trustedPeer;
        if (mode[0] != 1) return false;
        if (string.IsNullOrEmpty(verifier) || string.IsNullOrEmpty(saltBase64))
        {
            await stream.WriteAsync(new byte[] { 0 }, token);
            return false;
        }
        byte[] salt;
        try { salt = Convert.FromBase64String(saltBase64); }
        catch (FormatException) { await stream.WriteAsync(new byte[] { 0 }, token); return false; }
        if (salt.Length != 16) { await stream.WriteAsync(new byte[] { 0 }, token); return false; }
        await stream.WriteAsync(new byte[] { 1 }, token);
        byte[] challenge = PairingService.CreateChallenge();
        await stream.WriteAsync(salt, token);
        await stream.WriteAsync(challenge, token);
        byte[] proof = new byte[32];
        await ReadExact(stream, proof, token);
        return PairingService.VerifyProof(verifier, challenge, proof);
    }

    public static async Task<(string Name, long Length, byte[] Hash)> ReadHeaderAsync(NetworkStream stream, CancellationToken token)
    {
        byte[] magic = new byte[5]; await ReadExact(stream, magic, token);
        if (Encoding.ASCII.GetString(magic) != "IOTC8") throw new InvalidDataException("Unsupported protocol version.");
        int nameLength = await ReadInt32(stream, token); long length = await ReadInt64(stream, token);
        if (nameLength is < 1 or > 240 || length < 0 || length > 20L * 1024 * 1024 * 1024) throw new InvalidDataException("Invalid transfer header.");
        byte[] hash = new byte[32]; await ReadExact(stream, hash, token);
        byte[] name = new byte[nameLength]; await ReadExact(stream, name, token);
        return (Encoding.UTF8.GetString(name), length, hash);
    }

    public static async Task ReceiveBodyAsync(NetworkStream network, string destination, long length, CancellationToken token, IProgress<long>? progress = null)
    {
        // Preserve the partial file if the connection drops; the next attempt resumes from its length.
        var existing = File.Exists(destination) ? new FileInfo(destination).Length : 0L;
        if (existing > length) { File.Delete(destination); existing = 0; }
        await WriteInt64(network, existing, token);
        await using var output = new FileStream(destination, FileMode.OpenOrCreate, FileAccess.Write, FileShare.None, 4 * 1024 * 1024, FileOptions.Asynchronous | FileOptions.SequentialScan);
        output.Position = existing;
        byte[] buffer = new byte[4 * 1024 * 1024]; long total = existing;
        progress?.Report(total);
        while (total < length)
        {
            int wanted = (int)Math.Min(buffer.Length, length - total);
            int got = await network.ReadAsync(buffer.AsMemory(0, wanted), token);
            if (got == 0) throw new EndOfStreamException("Sender disconnected.");
            await output.WriteAsync(buffer.AsMemory(0, got), token); total += got; progress?.Report(total);
        }
        await output.FlushAsync(token);
    }

    private static async Task ReadExact(Stream s, byte[] b, CancellationToken t) { int p = 0; while (p < b.Length) { int n = await s.ReadAsync(b.AsMemory(p), t); if (n == 0) throw new EndOfStreamException(); p += n; } }
    private static async Task WriteInt32(Stream s, int v, CancellationToken t) { byte[] b = new byte[4]; BinaryPrimitives.WriteInt32BigEndian(b, v); await s.WriteAsync(b, t); }
    private static async Task WriteInt64(Stream s, long v, CancellationToken t) { byte[] b = new byte[8]; BinaryPrimitives.WriteInt64BigEndian(b, v); await s.WriteAsync(b, t); }
    private static async Task<int> ReadInt32(Stream s, CancellationToken t) { byte[] b = new byte[4]; await ReadExact(s, b, t); return BinaryPrimitives.ReadInt32BigEndian(b); }
    private static async Task<long> ReadInt64(Stream s, CancellationToken t) { byte[] b = new byte[8]; await ReadExact(s, b, t); return BinaryPrimitives.ReadInt64BigEndian(b); }
}
