using System.Diagnostics;

namespace Toolbox.Core.Clients;

public sealed record CliResult(int ExitCode, string Stdout, string Stderr);

/// <summary>
/// Chạy CLI <c>claude</c> (dùng chung cho MCP và plugin). Trên Windows bản npm là <c>claude.cmd</c> nên chạy qua
/// <c>cmd.exe /d /s /c</c> như v1; tham số có khoảng trắng được bọc ngoặc kép, ký tự cmd sẽ diễn giải (<c>" % ^ !</c>, xuống dòng) bị từ chối.
/// </summary>
internal static class ClaudeCli
{
    public static async Task<CliResult> RunAsync(string cli, IReadOnlyList<string> args, string? stdin, string cwd, TimeSpan timeout, CancellationToken ct)
    {
        ProcessStartInfo psi;
        if (OperatingSystem.IsWindows() && !cli.EndsWith(".exe", StringComparison.OrdinalIgnoreCase))
            psi = new ProcessStartInfo("cmd.exe", $"/d /s /c \"\"{cli}\" {string.Join(' ', args.Select(CmdArg))}\"");
        else
            psi = new ProcessStartInfo(cli, args);
        psi.UseShellExecute = false;
        psi.CreateNoWindow = true;
        psi.RedirectStandardInput = true;
        psi.RedirectStandardOutput = true;
        psi.RedirectStandardError = true;
        psi.WorkingDirectory = Directory.Exists(cwd) ? cwd : Environment.GetFolderPath(Environment.SpecialFolder.UserProfile);
        using var p = Process.Start(psi) ?? throw new InvalidOperationException("Không chạy được claude.");
        var stdout = p.StandardOutput.ReadToEndAsync(ct);
        var stderr = p.StandardError.ReadToEndAsync(ct);
        if (stdin is not null) await p.StandardInput.WriteAsync(stdin.AsMemory(), ct);
        p.StandardInput.Close();
        using var limit = CancellationTokenSource.CreateLinkedTokenSource(ct);
        limit.CancelAfter(timeout);
        try { await p.WaitForExitAsync(limit.Token); }
        catch (OperationCanceledException) when (!ct.IsCancellationRequested)
        {
            try { p.Kill(true); } catch (InvalidOperationException) { }
            throw new InvalidOperationException($"claude {string.Join(' ', args.Take(2))}: không phản hồi sau {timeout.TotalSeconds:0} giây.");
        }
        return new CliResult(p.ExitCode, await stdout, await stderr);
    }

    internal static string CmdArg(string a)
    {
        if (a.IndexOfAny(['"', '%', '^', '!', '\r', '\n']) >= 0)
            throw new ArgumentException($"Tham số '{a}' có ký tự cmd.exe sẽ diễn giải; Toolbox không chạy để tránh sai lệnh.");
        return a.Length == 0 || a.IndexOfAny([' ', '\t', '&', '|', '<', '>', '(', ')']) >= 0 ? "\"" + a + "\"" : a;
    }
}
