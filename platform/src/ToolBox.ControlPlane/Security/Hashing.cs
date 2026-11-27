using System.Security.Cryptography;
using System.Text;

namespace ToolBox.ControlPlane.Security;

public static class Hashing
{
    /// <summary>Secret 32 byte ngẫu nhiên dạng base64url (không padding).</summary>
    public static string NewSecret()
    {
        var bytes = RandomNumberGenerator.GetBytes(32);
        return Convert.ToBase64String(bytes).TrimEnd('=').Replace('+', '-').Replace('/', '_');
    }

    public static string Sha256Hex(string value) =>
        Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(value))).ToLowerInvariant();

    /// <summary>So sánh hash hex theo thời gian hằng.</summary>
    public static bool HashEquals(string hexA, string hexB) =>
        CryptographicOperations.FixedTimeEquals(Encoding.ASCII.GetBytes(hexA), Encoding.ASCII.GetBytes(hexB));

    /// <summary>8 ký tự đầu của hash: là phần duy nhất được phép ghi log (plan §9).</summary>
    public static string Short(string hash) => hash.Length <= 8 ? hash : hash[..8];

    /// <summary>ID: Guid v7 dạng "N".</summary>
    public static string NewId() => Guid.CreateVersion7().ToString("N");
}
