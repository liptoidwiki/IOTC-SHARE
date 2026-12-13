using System.Security.Cryptography;
using System.Text;

namespace IOTC_Share.Services;

public static class PairingService
{
    public static bool IsValidSecret(string? value)
    {
        if (string.IsNullOrWhiteSpace(value)) return false;
        var s = value.Trim();
        return (s.Length >= 8 && s.Length <= 12 && s.All(char.IsDigit)) || s.Length >= 20 && s.Length <= 128;
    }

    public static string CreatePin() => RandomNumberGenerator.GetInt32(10_000_000, 100_000_000).ToString();
    public static byte[] CreateSalt() => RandomNumberGenerator.GetBytes(16);
    public static byte[] DeriveKey(string secret, byte[] salt) =>
        Rfc2898DeriveBytes.Pbkdf2(Encoding.UTF8.GetBytes(secret.Trim()), salt, 250_000, HashAlgorithmName.SHA256, 32);
    public static string CreateVerifier(string secret, byte[] salt) => Convert.ToBase64String(DeriveKey(secret, salt));
    public static byte[] CreateChallenge() => RandomNumberGenerator.GetBytes(32);
    public static byte[] CreateProof(byte[] key, byte[] challenge)
    {
        using var hmac = new HMACSHA256(key);
        return hmac.ComputeHash(challenge);
    }
    public static bool VerifyProof(string verifier, byte[] challenge, byte[] proof)
    {
        try
        {
            var key = Convert.FromBase64String(verifier);
            return CryptographicOperations.FixedTimeEquals(CreateProof(key, challenge), proof);
        }
        catch (FormatException) { return false; }
    }
}
