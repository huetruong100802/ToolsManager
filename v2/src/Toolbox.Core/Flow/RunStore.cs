using Microsoft.Data.Sqlite;

namespace Toolbox.Core.Flow;

/// <summary>Một lần chạy đã ghi (bảng <c>run</c>, §4.2).</summary>
public sealed record RunRow(long Id, string Task, string Status, string StartedAt, string? EndedAt, string? LogPath);

/// <summary>Ghi lần chạy workflow vào bảng <c>run</c>/<c>run_step</c> (đã có từ schema 001) để lăng kính Dự án liệt kê "Lần chạy".</summary>
public sealed class RunStore(SqliteConnection conn)
{
    /// <summary>Đường dẫn file log của lần chạy mới trong thư mục dữ liệu.</summary>
    public static string NewLogPath(ToolboxPaths paths) =>
        Path.Combine(paths.DataDir, "runs", DateTime.UtcNow.ToString("yyyyMMdd-HHmmss-fff", System.Globalization.CultureInfo.InvariantCulture) + ".log");

    /// <summary>Ghi lần chạy mới. <paramref name="source"/>: <c>gui</c>, hoặc tên agent khi agent bật qua MCP/CLI.</summary>
    public long Begin(long projectId, FlowRun run, string source = "gui")
    {
        using var cmd = conn.CreateCommand();
        cmd.CommandText = "INSERT INTO run (project_id, task, status, started_at, log_path, pid, source) VALUES ($p, $t, 'running', $s, $l, $pid, $src) RETURNING id";
        cmd.Parameters.AddWithValue("$pid", Environment.ProcessId);
        cmd.Parameters.AddWithValue("$src", source);
        cmd.Parameters.AddWithValue("$p", projectId);
        cmd.Parameters.AddWithValue("$t", run.Title);
        cmd.Parameters.AddWithValue("$s", Iso(run.StartedAt));
        cmd.Parameters.AddWithValue("$l", (object?)run.LogPath ?? DBNull.Value);
        return (long)cmd.ExecuteScalar()!;
    }

    /// <summary>Ghi trạng thái hiện tại của lần chạy và từng task.</summary>
    public void Save(FlowRun run)
    {
        if (run.Id == 0) return;
        using var tx = conn.BeginTransaction();
        using (var cmd = conn.CreateCommand())
        {
            cmd.CommandText = "UPDATE run SET status = $st, ended_at = $e WHERE id = $id";
            cmd.Parameters.AddWithValue("$st", run.IsFinished ? run.State.ToString().ToLowerInvariant() : "running");
            cmd.Parameters.AddWithValue("$e", run.EndedAt is { } e ? Iso(e) : DBNull.Value);
            cmd.Parameters.AddWithValue("$id", run.Id);
            cmd.ExecuteNonQuery();
        }
        foreach (var s in run.Steps)
        {
            using var cmd = conn.CreateCommand();
            cmd.CommandText = """
                INSERT INTO run_step (run_id, task, status, started_at, ended_at, exit_code) VALUES ($r, $t, $st, $s, $e, $x)
                ON CONFLICT (run_id, task) DO UPDATE SET status = excluded.status, started_at = excluded.started_at,
                    ended_at = excluded.ended_at, exit_code = excluded.exit_code
                """;
            cmd.Parameters.AddWithValue("$r", run.Id);
            cmd.Parameters.AddWithValue("$t", s.Task);
            cmd.Parameters.AddWithValue("$st", s.State.ToString().ToLowerInvariant());
            cmd.Parameters.AddWithValue("$s", s.StartedAt is { } a ? Iso(a) : DBNull.Value);
            cmd.Parameters.AddWithValue("$e", s.EndedAt is { } b ? Iso(b) : DBNull.Value);
            cmd.Parameters.AddWithValue("$x", (object?)s.ExitCode ?? DBNull.Value);
            cmd.ExecuteNonQuery();
        }
        tx.Commit();
    }

    public IReadOnlyList<RunRow> Recent(string projectDir, int limit = 10)
    {
        using var cmd = conn.CreateCommand();
        cmd.CommandText = """
            SELECT r.id, r.task, r.status, r.started_at, r.ended_at, r.log_path FROM run r JOIN project p ON p.id = r.project_id
            WHERE p.path = $p ORDER BY r.id DESC LIMIT $n
            """;
        cmd.Parameters.AddWithValue("$p", Path.GetFullPath(projectDir));
        cmd.Parameters.AddWithValue("$n", limit);
        using var r = cmd.ExecuteReader();
        var list = new List<RunRow>();
        while (r.Read())
            list.Add(new RunRow(r.GetInt64(0), r.GetString(1), r.GetString(2), r.GetString(3), r.IsDBNull(4) ? null : r.GetString(4), r.IsDBNull(5) ? null : r.GetString(5)));
        return list;
    }

    /// <summary>Một lần chạy theo id, kèm thư mục dự án; null nếu không có.</summary>
    public (RunRow Run, string ProjectDir, string? Source)? Get(long id)
    {
        using var cmd = conn.CreateCommand();
        cmd.CommandText = """
            SELECT r.id, r.task, r.status, r.started_at, r.ended_at, r.log_path, p.path, r.source FROM run r JOIN project p ON p.id = r.project_id
            WHERE r.id = $id
            """;
        cmd.Parameters.AddWithValue("$id", id);
        using var r = cmd.ExecuteReader();
        if (!r.Read()) return null;
        return (new RunRow(r.GetInt64(0), r.GetString(1), r.GetString(2), r.GetString(3), r.IsDBNull(4) ? null : r.GetString(4), r.IsDBNull(5) ? null : r.GetString(5)),
            r.GetString(6), r.IsDBNull(7) ? null : r.GetString(7));
    }

    /// <summary>
    /// Lần chạy còn "running" mà tiến trình chủ đã tắt (ứng dụng hoặc phiên MCP tắt giữa chừng): đánh dấu bị ngắt. Lần chạy của
    /// tiến trình khác còn sống (vd. agent đang chạy qua MCP) giữ nguyên. Không có pid (bản cũ) thì coi là đã tắt.
    /// </summary>
    public int MarkInterrupted()
    {
        var dead = new List<long>();
        using (var q = conn.CreateCommand())
        {
            q.CommandText = "SELECT id, pid FROM run WHERE status = 'running'";
            using var r = q.ExecuteReader();
            while (r.Read())
                if (r.IsDBNull(1) || !IsAlive((int)r.GetInt64(1))) dead.Add(r.GetInt64(0));
        }
        foreach (var id in dead)
        {
            using var cmd = conn.CreateCommand();
            cmd.CommandText = "UPDATE run SET status = 'interrupted', ended_at = $e WHERE id = $id";
            cmd.Parameters.AddWithValue("$e", Iso(DateTime.UtcNow));
            cmd.Parameters.AddWithValue("$id", id);
            cmd.ExecuteNonQuery();
        }
        return dead.Count;
    }

    private static bool IsAlive(int pid)
    {
        if (pid == Environment.ProcessId) return false; // tiến trình này vừa mở: lần chạy cũ cùng pid là của phiên trước
        try { using var p = System.Diagnostics.Process.GetProcessById(pid); return !p.HasExited; }
        catch (ArgumentException) { return false; }
        catch (InvalidOperationException) { return false; }
    }

    private static string Iso(DateTime t) => t.ToUniversalTime().ToString("O", System.Globalization.CultureInfo.InvariantCulture);
}
