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

    public long Begin(long projectId, FlowRun run)
    {
        using var cmd = conn.CreateCommand();
        cmd.CommandText = "INSERT INTO run (project_id, task, status, started_at, log_path) VALUES ($p, $t, 'running', $s, $l) RETURNING id";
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

    /// <summary>Lần chạy còn "running" từ phiên trước (ứng dụng tắt giữa chừng): đánh dấu bị ngắt.</summary>
    public int MarkInterrupted()
    {
        using var cmd = conn.CreateCommand();
        cmd.CommandText = "UPDATE run SET status = 'interrupted', ended_at = $e WHERE status = 'running'";
        cmd.Parameters.AddWithValue("$e", Iso(DateTime.UtcNow));
        return cmd.ExecuteNonQuery();
    }

    private static string Iso(DateTime t) => t.ToUniversalTime().ToString("O", System.Globalization.CultureInfo.InvariantCulture);
}
