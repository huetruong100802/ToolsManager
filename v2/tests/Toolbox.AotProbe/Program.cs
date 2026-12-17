using Toolbox.Core.Data;
using Toolbox.Core.Flow;

// Cách dùng:
//   db-write <file.db> <số lần> <nhãn>   ghi N dòng, mỗi dòng một giao dịch
//   fts5 <file.db>                       tạo bảng FTS5, ghi, tìm; in "fts5 ok" nếu khớp
//   toml <mise.toml> <task> <lệnh>       đặt run của task và in file kết quả
if (args.Length == 0) { Console.Error.WriteLine("thiếu lệnh"); return 2; }

switch (args[0])
{
    case "db-write":
    {
        using var conn = Db.Open(args[1]);
        Db.Exec(conn, "CREATE TABLE IF NOT EXISTS w(id INTEGER PRIMARY KEY, tag TEXT NOT NULL, n INTEGER NOT NULL);");
        var count = int.Parse(args[2]);
        for (var i = 0; i < count; i++)
        {
            using var tx = conn.BeginTransaction();
            using var cmd = conn.CreateCommand();
            cmd.Transaction = tx;
            cmd.CommandText = "INSERT INTO w(tag, n) VALUES ($t, $n);";
            cmd.Parameters.AddWithValue("$t", args[3]);
            cmd.Parameters.AddWithValue("$n", i);
            cmd.ExecuteNonQuery();
            tx.Commit();
        }
        Console.WriteLine($"wrote {count}");
        return 0;
    }
    case "fts5":
    {
        using var conn = Db.Open(args[1]);
        if (!Db.HasFts5(conn)) { Console.WriteLine("fts5 missing"); return 1; }
        Db.Exec(conn, "CREATE VIRTUAL TABLE IF NOT EXISTS f USING fts5(name, description);");
        Db.Exec(conn, "INSERT INTO f(name, description) VALUES ('playwright', 'Điều khiển trình duyệt cho kiểm thử');");
        var hit = Db.Scalar(conn, "SELECT name FROM f WHERE f MATCH 'trình' LIMIT 1;") as string;
        Console.WriteLine(hit == "playwright" ? "fts5 ok" : "fts5 no match");
        return hit == "playwright" ? 0 : 1;
    }
    case "toml":
    {
        var mise = MiseFile.Parse(File.ReadAllText(args[1]), args[1]);
        mise.SetRun(args[2], args[3]);
        Console.Write(mise.ToString());
        return 0;
    }
    default:
        Console.Error.WriteLine("lệnh lạ: " + args[0]);
        return 2;
}
