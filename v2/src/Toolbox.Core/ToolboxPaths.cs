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
    public string Backups => Path.Combine(DataDir, "backup");

    public static ToolboxPaths Default()
    {
        var env = Environment.GetEnvironmentVariable("TOOLBOX2_DATA");
        return new ToolboxPaths(!string.IsNullOrWhiteSpace(env)
            ? env
            : Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData), "Toolbox2"));
    }
}
