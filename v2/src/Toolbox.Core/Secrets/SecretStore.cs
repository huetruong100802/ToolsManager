using System.Security.Cryptography;
using System.Text;
using Microsoft.Data.Sqlite;

namespace Toolbox.Core.Secrets;

/// <summary>
/// Bí mật của một mục đã cài (R-13), lưu ở bảng <c>secret</c> dưới dạng DPAPI (CurrentUser + entropy riêng), chuyển từ v1
/// <c>src/Toolbox/Core/Workspaces/VariableGroups.cs</c> (<c>Protect</c>/<c>Unprotect</c>). Chỉ tài khoản Windows đã lưu giải mã được.
/// Phía agent (MCP, CLI <c>--json</c>) chỉ được dùng <see cref="Names"/>; <see cref="Reveal"/> chỉ dùng khi ghi cấu hình client
/// hoặc chạy kiểm sức khoẻ. Ngoài Windows không có DPAPI: <see cref="Set"/> báo lỗi rõ, không lưu dạng rõ.
/// </summary>
public sealed class SecretStore(SqliteConnection conn)
{
    private static readonly byte[] Entropy = Encoding.UTF8.GetBytes("Toolbox.v2.Secrets");

    public static bool IsSupported => OperatingSystem.IsWindows();

    public void Set(long ownerId, string name, string value)
    {
        ArgumentException.ThrowIfNullOrEmpty(name);
        ArgumentNullException.ThrowIfNull(value);
        var blob = Protect(value);
        using var cmd = conn.CreateCommand();
        cmd.CommandText = """
            INSERT INTO secret (owner_id, name, blob) VALUES ($o, $n, $b)
            ON CONFLICT (owner_id, name) DO UPDATE SET blob = excluded.blob;
            """;
        cmd.Parameters.AddWithValue("$o", ownerId);
        cmd.Parameters.AddWithValue("$n", name);
        cmd.Parameters.AddWithValue("$b", blob);
        cmd.ExecuteNonQuery();
    }

    /// <summary>Tên các bí mật đã lưu (không có giá trị). Dùng được cho agent.</summary>
    public IReadOnlyList<string> Names(long ownerId)
    {
        using var cmd = conn.CreateCommand();
        cmd.CommandText = "SELECT name FROM secret WHERE owner_id = $o ORDER BY name;";
        cmd.Parameters.AddWithValue("$o", ownerId);
        using var r = cmd.ExecuteReader();
        var list = new List<string>();
        while (r.Read()) list.Add(r.GetString(0));
        return list;
    }

    /// <summary>Giải mã. Trả <c>null</c> nếu chưa lưu; ném <see cref="CryptographicException"/> nếu lưu bởi tài khoản/máy khác.</summary>
    public string? Reveal(long ownerId, string name)
    {
        using var cmd = conn.CreateCommand();
        cmd.CommandText = "SELECT blob FROM secret WHERE owner_id = $o AND name = $n;";
        cmd.Parameters.AddWithValue("$o", ownerId);
        cmd.Parameters.AddWithValue("$n", name);
        return cmd.ExecuteScalar() is byte[] blob ? Unprotect(blob) : null;
    }

    /// <summary>Tất cả bí mật của một mục, đã giải mã (để thay vào <c>${input:…}</c> khi ghi client).</summary>
    public Dictionary<string, string> RevealAll(long ownerId) =>
        Names(ownerId).ToDictionary(n => n, n => Reveal(ownerId, n)!, StringComparer.Ordinal);

    public void Delete(long ownerId, string? name = null)
    {
        using var cmd = conn.CreateCommand();
        cmd.CommandText = name is null ? "DELETE FROM secret WHERE owner_id = $o;" : "DELETE FROM secret WHERE owner_id = $o AND name = $n;";
        cmd.Parameters.AddWithValue("$o", ownerId);
        if (name is not null) cmd.Parameters.AddWithValue("$n", name);
        cmd.ExecuteNonQuery();
    }

    private static byte[] Protect(string plain)
    {
        if (!OperatingSystem.IsWindows())
            throw new PlatformNotSupportedException("Lưu bí mật cần DPAPI của Windows; hệ điều hành này chưa hỗ trợ. Đặt biến môi trường thay thế.");
        return ProtectedData.Protect(Encoding.UTF8.GetBytes(plain), Entropy, DataProtectionScope.CurrentUser);
    }

    private static string Unprotect(byte[] blob)
    {
        if (!OperatingSystem.IsWindows()) throw new PlatformNotSupportedException("Đọc bí mật cần DPAPI của Windows.");
        return Encoding.UTF8.GetString(ProtectedData.Unprotect(blob, Entropy, DataProtectionScope.CurrentUser));
    }
}
