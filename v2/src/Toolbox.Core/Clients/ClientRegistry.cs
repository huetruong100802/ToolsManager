namespace Toolbox.Core.Clients;

/// <summary>Năm client của R-20, theo thứ tự hiển thị.</summary>
public static class ClientRegistry
{
    public static IReadOnlyDictionary<string, IClientAdapter> All(ToolboxPaths paths)
    {
        IClientAdapter[] list =
        [
            new ClaudeCodeClient(),
            new CodexClient(paths.Backups),
            JsonFileClient.Cursor(paths.Backups),
            JsonFileClient.VsCode(paths.Backups),
            JsonFileClient.ClaudeDesktop(paths.Backups),
        ];
        var d = new Dictionary<string, IClientAdapter>(StringComparer.Ordinal);
        foreach (var a in list) d[a.Id] = a;
        return d;
    }
}
