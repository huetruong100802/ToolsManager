using Microsoft.Data.Sqlite;
using Toolbox.Core.Data;

namespace Toolbox.Core.Tests;

/// <summary>Cơ sở dữ liệu tạm đã nâng schema, xoá khi xong.</summary>
internal sealed class TestDb : IDisposable
{
    public string Dir { get; } = Directory.CreateTempSubdirectory("tbx-test-").FullName;
    public string Path => System.IO.Path.Combine(Dir, "toolbox.db");
    public SqliteConnection Conn { get; }

    public TestDb() => Conn = Schema.OpenAndMigrate(Path);

    public void Dispose()
    {
        Conn.Dispose();
        SqliteConnection.ClearAllPools();
        try { Directory.Delete(Dir, true); } catch (IOException) { } catch (UnauthorizedAccessException) { }
    }
}
