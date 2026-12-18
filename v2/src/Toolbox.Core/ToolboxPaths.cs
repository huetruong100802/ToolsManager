namespace Toolbox.Core;

/// <summary>
/// Thư mục dữ liệu của v2. Mặc định <c>%APPDATA%\Toolbox2</c> (Linux/macOS: thư mục ApplicationData tương ứng), đổi bằng biến
/// <c>TOOLBOX2_DATA</c>. Tách khỏi v1 (<c>%APPDATA%\Toolbox</c>, <c>TOOLBOX_DATA</c>) để hai bản không dùng chung file.
/// </summary>
public sealed class ToolboxPaths(string dataDir)
{
    public string DataDir { get; } = Path.GetFullPath(dataDir);
    public string Database => Path.Combine(DataDir, "toolbox.db");
    public string Cache => Path.Combine(DataDir, "cache");
    public string Packages => Path.Combine(DataDir, "packages");

    /// <summary>
    /// Thư mục Toolbox chép một bản của một gói (ADR-016 D2): <c>packages/&lt;tên&gt;/&lt;bản&gt;/</c>, để hai nơi dùng hai bản không ghi đè nhau.
    /// Tên server có <c>/</c> (<c>io.github.x/y</c>) nên thay ký tự không hợp lệ bằng <c>_</c>.
    /// </summary>
    public string PackageDir(string name, string? version) => Path.Combine(Packages, Safe(name), Safe(version ?? "unknown"));

    private static string Safe(string s)
    {
        var bad = Path.GetInvalidFileNameChars().Concat(['/', '\\', ':']).ToHashSet();
        var t = new string(s.Select(c => bad.Contains(c) ? '_' : c).ToArray()).Trim('.', ' ');
        return t.Length == 0 ? "_" : t;
    }
    public string Backups => Path.Combine(DataDir, "backup");

    public static ToolboxPaths Default()
    {
        var env = Environment.GetEnvironmentVariable("TOOLBOX2_DATA");
        return new ToolboxPaths(!string.IsNullOrWhiteSpace(env)
            ? env
            : Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData), "Toolbox2"));
    }
}
