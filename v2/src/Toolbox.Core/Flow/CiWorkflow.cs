using System.Text;

namespace Toolbox.Core.Flow;

/// <summary>Kết quả <see cref="CiWorkflow.WriteIfMissing"/>: có ghi không, đường dẫn file, lời báo cho người dùng.</summary>
public sealed record CiWriteResult(bool Written, string? Path, string Message);

/// <summary>
/// T-406 (R-45): sinh GitHub Actions gọi <c>mise run ci</c>. Nội dung chép đúng mẫu của
/// <c>mise generate github-action --task=ci</c> (mise 2026.12, research §8): nhánh lấy từ HEAD của git như mise làm.
/// Khác mise ở hai chỗ, ghi ở plan §11: không bao giờ ghi đè (mise <c>--write</c> thì thay file), và khi dự án nằm
/// trong thư mục con của repo thì thêm <c>working_directory</c> cho mise-action và <c>working-directory</c> cho bước chạy.
/// Toolbox không gọi mise để sinh: chạy được cả khi máy chưa có mise; test sống so mẫu nhúng với mise thật.
/// </summary>
public static class CiWorkflow
{
    public const string Task = "ci";
    public const string DefaultName = "ci";

    /// <summary>Thư mục gốc git chứa <paramref name="dir"/> (có <c>.git</c> là thư mục hoặc file worktree); null nếu không có.</summary>
    public static string? GitRoot(string dir)
    {
        for (var d = new DirectoryInfo(Path.GetFullPath(dir)); d is not null; d = d.Parent)
            if (Directory.Exists(Path.Combine(d.FullName, ".git")) || File.Exists(Path.Combine(d.FullName, ".git")))
                return d.FullName;
        return null;
    }

    /// <summary>Nhánh hiện tại đọc từ <c>.git/HEAD</c> (kể cả worktree <c>gitdir:</c>); HEAD tách rời hoặc không đọc được thì <c>main</c>.</summary>
    public static string Branch(string gitRoot)
    {
        try
        {
            var git = Path.Combine(gitRoot, ".git");
            if (File.Exists(git))
            {
                var line = File.ReadAllText(git).Trim();
                if (!line.StartsWith("gitdir:", StringComparison.Ordinal)) return "main";
                var p = line["gitdir:".Length..].Trim();
                git = Path.IsPathRooted(p) ? p : Path.GetFullPath(Path.Combine(gitRoot, p));
            }
            var head = File.ReadAllText(Path.Combine(git, "HEAD")).Trim();
            const string prefix = "ref: refs/heads/";
            return head.StartsWith(prefix, StringComparison.Ordinal) && head.Length > prefix.Length ? head[prefix.Length..] : "main";
        }
        catch (IOException) { return "main"; }
        catch (UnauthorizedAccessException) { return "main"; }
    }

    /// <summary>
    /// Nội dung workflow. <paramref name="workingDir"/> là đường dẫn tương đối (dấu <c>/</c>) từ gốc repo tới thư mục có
    /// mise.toml; null hoặc rỗng thì giống hệt đầu ra của mise.
    /// </summary>
    public static string Render(string branch, string? workingDir = null, string name = DefaultName)
    {
        var sb = new StringBuilder();
        sb.Append("name: ").Append(name).Append('\n');
        sb.Append('\n');
        sb.Append("on:\n");
        sb.Append("  workflow_dispatch:\n");
        sb.Append("  pull_request:\n");
        sb.Append("  push:\n");
        sb.Append("    tags: [\"*\"]\n");
        sb.Append("    branches: [").Append(Quote(branch)).Append("]\n");
        sb.Append('\n');
        sb.Append("concurrency:\n");
        sb.Append("  group: ${{ github.workflow }}-${{ github.ref }}\n");
        sb.Append("  cancel-in-progress: true\n");
        sb.Append('\n');
        sb.Append("jobs:\n");
        sb.Append("  ").Append(Task).Append(":\n");
        sb.Append("    runs-on: ubuntu-latest\n");
        sb.Append("    timeout-minutes: 10\n");
        sb.Append("    steps:\n");
        sb.Append("      - uses: actions/checkout@v7\n");
        sb.Append("      - uses: jdx/mise-action@v5\n");
        var wd = string.IsNullOrEmpty(workingDir) ? null : Quote(workingDir);
        if (wd is not null) sb.Append("        with:\n          working_directory: ").Append(wd).Append('\n');
        sb.Append("      - run: mise run ").Append(Task).Append('\n');
        if (wd is not null) sb.Append("        working-directory: ").Append(wd).Append('\n');
        return sb.ToString();
    }

    /// <summary>File workflow sẽ ghi cho dự án: <c>&lt;gốc repo&gt;/.github/workflows/&lt;name&gt;.yml</c>; null khi dự án không nằm trong repo git.</summary>
    public static string? PathFor(string projectDir, string name = DefaultName) =>
        GitRoot(projectDir) is { } root ? Path.Combine(root, ".github", "workflows", name + ".yml") : null;

    /// <summary>Đã có file workflow cùng tên chưa (nút sinh ẩn khi có).</summary>
    public static bool Exists(string projectDir, string name = DefaultName) => PathFor(projectDir, name) is { } p && File.Exists(p);

    /// <summary>
    /// Ghi workflow nếu chưa có. Từ chối khi: không trong repo git, file đã có (không ghi đè), mise.toml thiếu hoặc
    /// không có task <c>ci</c> (workflow sẽ đỏ ngay lần đầu).
    /// </summary>
    public static CiWriteResult WriteIfMissing(string projectDir, string name = DefaultName)
    {
        var dir = Path.GetFullPath(projectDir);
        if (GitRoot(dir) is not { } root) return new(false, null, "Dự án chưa nằm trong repo git: GitHub Actions cần repo.");
        var path = Path.Combine(root, ".github", "workflows", name + ".yml");
        if (File.Exists(path)) return new(false, path, $"Đã có {Relative(root, path)}, không ghi đè.");
        var misePath = Path.Combine(dir, "mise.toml");
        if (!File.Exists(misePath)) return new(false, null, "Dự án chưa có mise.toml: tạo mẫu theo stack trước.");
        MiseFile mise;
        try { mise = MiseFile.Load(misePath); }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or FormatException)
        {
            return new(false, null, "Không đọc được mise.toml: " + ex.Message);
        }
        if (mise.Get(Task) is null) return new(false, null, $"mise.toml chưa có task \"{Task}\": thêm task đó trước (mẫu theo stack có sẵn).");
        var rel = Relative(root, dir);
        Directory.CreateDirectory(Path.GetDirectoryName(path)!);
        File.WriteAllText(path, Render(Branch(root), rel == "." ? null : rel, name), new UTF8Encoding(false));
        return new(true, path, $"Đã tạo {Relative(root, path)}: chạy mise run {Task} trên ubuntu-latest.");
    }

    private static string Relative(string root, string path) => Path.GetRelativePath(root, path).Replace('\\', '/');

    /// <summary>Chuỗi YAML nháy kép (thoát <c>\</c> và <c>"</c>), như mise in nhánh.</summary>
    private static string Quote(string s) => "\"" + s.Replace("\\", "\\\\").Replace("\"", "\\\"") + "\"";
}
