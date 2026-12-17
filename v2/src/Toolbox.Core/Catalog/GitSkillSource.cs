using System.Diagnostics;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;

namespace Toolbox.Core.Catalog;

/// <summary>
/// Nguồn skill là một repo git (R-04): clone nông (<c>--depth 1</c>) vào thư mục đệm, tìm skill bằng <see cref="SkillDiscovery"/>,
/// ghi vào catalog. Mỗi lần đồng bộ clone lại từ đầu (repo skill thường nhỏ); <c>version</c> của mục là commit đã đọc.
/// </summary>
public static class GitSkillSource
{
    public static string SourceId(string url) =>
        "git:" + Convert.ToHexStringLower(SHA256.HashData(Encoding.UTF8.GetBytes(url)))[..12];

    public static async Task<int> SyncAsync(CatalogStore store, string url, string cacheRoot, CancellationToken ct = default)
    {
        var id = SourceId(url);
        var dir = Path.Combine(cacheRoot, id.Replace(':', '-'));
        if (Directory.Exists(dir)) DeleteDir(dir);
        Directory.CreateDirectory(cacheRoot);

        await Git(cacheRoot, ct, "clone", "--depth", "1", "--quiet", "--no-tags", "--", url, dir);
        var commit = (await Git(dir, ct, "rev-parse", "HEAD")).Trim();

        var records = SkillDiscovery.Find(dir).Select(s => new CatalogRecord(CatalogKind.Skill, s.Meta.Name, commit[..Math.Min(12, commit.Length)],
            null, s.Meta.Description, Payload(url, commit, s), DateTimeOffset.UtcNow)).ToList();

        store.SaveSource(new CatalogSource(id, SourceKind.GitSkill, url, DateTimeOffset.UtcNow, null));
        return store.ReplaceAll(id, records);
    }

    private static string Payload(string url, string commit, FoundSkill s)
    {
        using var ms = new MemoryStream();
        using (var w = new Utf8JsonWriter(ms))
        {
            w.WriteStartObject();
            w.WriteString("repo", url);
            w.WriteString("commit", commit);
            w.WriteString("path", s.RelativePath);
            w.WriteString("name", s.Meta.Name);
            w.WriteString("description", s.Meta.Description);
            w.WriteEndObject();
        }
        return Encoding.UTF8.GetString(ms.ToArray());
    }

    /// <summary>Chạy git không hỏi mật khẩu (nguồn riêng tư dùng thông tin đăng nhập git sẵn có của người dùng).</summary>
    internal static async Task<string> Git(string cwd, CancellationToken ct, params string[] args)
    {
        var psi = new ProcessStartInfo("git") { WorkingDirectory = cwd, RedirectStandardOutput = true, RedirectStandardError = true, UseShellExecute = false };
        foreach (var a in args) psi.ArgumentList.Add(a);
        psi.Environment["GIT_TERMINAL_PROMPT"] = "0";
        using var p = Process.Start(psi) ?? throw new InvalidOperationException("Không chạy được git. Cài git rồi thử lại.");
        var stdout = p.StandardOutput.ReadToEndAsync(ct);
        var stderr = p.StandardError.ReadToEndAsync(ct);
        await p.WaitForExitAsync(ct);
        if (p.ExitCode != 0) throw new InvalidOperationException($"git {args[0]} lỗi: {(await stderr).Trim()}");
        return await stdout;
    }

    internal static void DeleteDir(string dir)
    {
        foreach (var f in Directory.EnumerateFiles(dir, "*", SearchOption.AllDirectories))
            File.SetAttributes(f, FileAttributes.Normal); // file trong .git chỉ đọc trên Windows
        Directory.Delete(dir, true);
    }
}
