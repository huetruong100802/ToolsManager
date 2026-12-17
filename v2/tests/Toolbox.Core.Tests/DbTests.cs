using System.Diagnostics;
using Toolbox.Core.Data;

namespace Toolbox.Core.Tests;

public sealed class DbTests : IDisposable
{
    private readonly string _dir = Directory.CreateTempSubdirectory("tbx-db-").FullName;

    public void Dispose()
    {
        Microsoft.Data.Sqlite.SqliteConnection.ClearAllPools();
        try { Directory.Delete(_dir, true); } catch (IOException) { }
    }

    [Fact]
    public void Mo_db_o_che_do_WAL_va_co_FTS5()
    {
        using var conn = Db.Open(Path.Combine(_dir, "a.db"));
        Assert.Equal("wal", Db.Scalar(conn, "PRAGMA journal_mode;"));
        Assert.True(Db.HasFts5(conn));
    }

    /// <summary>T-006: hai tiến trình (AotProbe) cùng ghi 1000 lần vào một file, không lỗi, không mất dòng.</summary>
    [Fact]
    public async Task Hai_tien_trinh_ghi_dong_thoi_khong_loi()
    {
        var db = Path.Combine(_dir, "shared.db");
        using (var init = Db.Open(db))
            Db.Exec(init, "CREATE TABLE IF NOT EXISTS w(id INTEGER PRIMARY KEY, tag TEXT NOT NULL, n INTEGER NOT NULL);");

        var a = StartProbe("db-write", db, "1000", "A");
        var b = StartProbe("db-write", db, "1000", "B");
        await Task.WhenAll(a.WaitForExitAsync(TestContext.Current.CancellationToken), b.WaitForExitAsync(TestContext.Current.CancellationToken));
        Assert.True(a.ExitCode == 0, await a.StandardError.ReadToEndAsync(TestContext.Current.CancellationToken));
        Assert.True(b.ExitCode == 0, await b.StandardError.ReadToEndAsync(TestContext.Current.CancellationToken));

        using var conn = Db.Open(db);
        Assert.Equal(1000L, Db.Scalar(conn, "SELECT COUNT(*) FROM w WHERE tag='A';"));
        Assert.Equal(1000L, Db.Scalar(conn, "SELECT COUNT(*) FROM w WHERE tag='B';"));
    }

    private static Process StartProbe(params string[] args)
    {
        var psi = new ProcessStartInfo(ProbePaths.Dotnet) { RedirectStandardError = true, RedirectStandardOutput = true };
        psi.ArgumentList.Add(ProbePaths.AotProbeDll);
        foreach (var a in args) psi.ArgumentList.Add(a);
        return Process.Start(psi)!;
    }
}
