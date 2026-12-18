using System.Text;

namespace Toolbox.Core.Projects;

/// <summary>Một task mẫu: lệnh, lệnh riêng cho Windows (nếu khác), task phải chạy trước.</summary>
public sealed record TemplateTask(string Name, string Run, string? RunWindows = null, IReadOnlyList<string>? Depends = null, string? Description = null);

/// <summary>Mẫu của một stack: công cụ ghim cho mise, các task, và ghi chú giới hạn.</summary>
public sealed record StackTemplate(string Stack, string Dir, IReadOnlyDictionary<string, string> Tools, IReadOnlyList<TemplateTask> Tasks,
    IReadOnlyList<string> Notes, string SuggestQuery);

/// <summary>
/// Mẫu <c>mise.toml</c> theo stack (R-44): <c>[tools]</c> + tasks <c>build</c>, <c>test</c>, <c>smoke</c>, <c>ci</c>. Cú pháp theo tài liệu mise
/// (<c>docs/tasks/task-configuration.md</c>: <c>run</c>, <c>run_windows</c>, <c>depends</c> có mẫu <c>build:*</c>, <c>dir</c>) và tên công cụ theo
/// <c>registry/*.toml</c> của mise (research §8). Lệnh build/test là lệnh chuẩn của từng hệ (dotnet, ng, mvnw, gradlew, go, cargo).
/// Quy ước smoke: test có tên hoặc nhãn "Smoke" — người dùng sửa theo dự án (ghi trong chú thích của file sinh ra).
/// Một stack: task tên trơn. Nhiều stack (monorepo): task <c>build:&lt;stack&gt;</c> chạy trong thư mục của stack, task gộp <c>build</c> phụ thuộc <c>build:*</c>.
/// </summary>
public static class StackTemplates
{
    public const string FileName = "mise.toml";

    public static StackTemplate For(string root, StackDetection d)
    {
        var dir = Path.Combine(root, d.Dir);
        switch (d.Stack)
        {
            case "dotnet":
            case "maui":
            {
                var tools = new Dictionary<string, string> { ["dotnet"] = StackDetector.DotnetVersion(dir) ?? "10" };
                var m = d.Marker;
                if (d.Stack == "maui")
                    return new(d.Stack, d.Dir, tools,
                    [
                        new("build", "echo \"MAUI: chỉ build trên Windows (R-44)\"", $"dotnet build {m}"),
                        new("test", "echo \"MAUI: chỉ test trên Windows (R-44)\"", $"dotnet test {m}", ["build"]),
                        new("smoke", "echo \"MAUI: chỉ chạy trên Windows (R-44)\"", $"dotnet test {m} --filter \"Category=Smoke\"", ["build"]),
                    ], ["MAUI chỉ build/test trên Windows; máy khác task in thông báo và bỏ qua. Workload MAUI cài bằng `dotnet workload install maui`, mise không cài."], "maui");
                return new(d.Stack, d.Dir, tools,
                [
                    new("build", $"dotnet build {m}"),
                    new("test", $"dotnet test {m} --no-build", Depends: ["build"]),
                    new("smoke", $"dotnet test {m} --no-build --filter \"Category=Smoke\"", Depends: ["build"]),
                ], [], "dotnet");
            }
            case "angular":
                return new(d.Stack, d.Dir, new Dictionary<string, string> { ["node"] = StackDetector.NodeVersion(dir) ?? "lts" },
                [
                    new("install", File.Exists(Path.Combine(dir, "package-lock.json")) ? "npm ci" : "npm install", Description: "Cài phụ thuộc npm"),
                    new("build", "npx ng build", Depends: ["install"]),
                    new("test", "npx ng test --watch=false", Depends: ["install"]),
                    new("smoke", "npx ng test --watch=false --include=\"**/*.smoke.spec.ts\"", Depends: ["install"]),
                ], ["`ng test` cần trình duyệt headless (Karma) hoặc trình chạy test dự án đã cấu hình; CI phải có Chrome."], "angular");
            case "spring-maven":
            {
                var wrapper = File.Exists(Path.Combine(dir, "mvnw"));
                var tools = new Dictionary<string, string> { ["java"] = StackDetector.JavaVersion(dir) ?? "lts" };
                if (!wrapper) tools["maven"] = "latest";
                string Mvn(string args) => wrapper ? "./mvnw " + args : "mvn " + args;
                string? MvnWin(string args) => wrapper ? "mvnw.cmd " + args : null;
                return new(d.Stack, d.Dir, tools,
                [
                    new("build", Mvn("-B package -DskipTests"), MvnWin("-B package -DskipTests")),
                    new("test", Mvn("-B test"), MvnWin("-B test")),
                    new("smoke", Mvn("-B test -Dtest=\"*Smoke*\" -Dsurefire.failIfNoSpecifiedTests=false"), MvnWin("-B test -Dtest=\"*Smoke*\" -Dsurefire.failIfNoSpecifiedTests=false")),
                ], [], "spring");
            }
            case "spring-gradle":
            case "android":
            {
                var wrapper = File.Exists(Path.Combine(dir, "gradlew"));
                var tools = new Dictionary<string, string> { ["java"] = StackDetector.JavaVersion(dir) ?? (d.Stack == "android" ? "17" : "lts") };
                if (!wrapper) tools["gradle"] = "latest";
                string G(string args) => wrapper ? "./gradlew " + args : "gradle " + args;
                string? GWin(string args) => wrapper ? "gradlew.bat " + args : null;
                var (build, test) = d.Stack == "android" ? ("assembleDebug", "testDebugUnitTest") : ("build -x test", "test");
                var notes = d.Stack == "android"
                    ? new[] { "Android SDK không do mise cài: cần ANDROID_HOME (Android Studio hoặc sdkmanager). Runner GitHub có sẵn SDK." }
                    : [];
                return new(d.Stack, d.Dir, tools,
                [
                    new("build", G(build), GWin(build)),
                    new("test", G(test), GWin(test)),
                    new("smoke", G(test + " --tests \"*Smoke*\""), GWin(test + " --tests \"*Smoke*\"")),
                ], notes, d.Stack == "android" ? "android" : "spring");
            }
            case "go":
                return new(d.Stack, d.Dir, new Dictionary<string, string> { ["go"] = StackDetector.GoVersion(dir) ?? "latest" },
                [
                    new("build", "go build ./..."),
                    new("test", "go test ./..."),
                    new("smoke", "go test -run Smoke ./..."),
                ], [], "golang");
            case "rust":
            {
                var pinned = File.Exists(Path.Combine(dir, "rust-toolchain.toml")) || File.Exists(Path.Combine(dir, "rust-toolchain"));
                var tools = pinned ? new Dictionary<string, string>() : new Dictionary<string, string> { ["rust"] = "stable" };
                return new(d.Stack, d.Dir, tools,
                [
                    new("build", "cargo build"),
                    new("test", "cargo test"),
                    new("smoke", "cargo test smoke"),
                ], pinned ? ["Dự án ghim Rust bằng rust-toolchain; mise.toml không ghim thêm."] : [], "rust");
            }
            default:
                throw new NotSupportedException($"Chưa có mẫu cho stack {d.Stack}.");
        }
    }

    /// <summary>Sinh nội dung <c>mise.toml</c> cho các stack đã phát hiện.</summary>
    public static string Render(string root, IReadOnlyList<StackDetection> detections)
    {
        if (detections.Count == 0) throw new InvalidOperationException("Không phát hiện stack nào để sinh mẫu.");
        var templates = detections.Select(d => For(root, d)).ToList();
        var multi = templates.Count > 1;
        var sb = new StringBuilder();
        sb.Append("# Sinh bởi Toolbox theo stack phát hiện: ").Append(string.Join(", ", detections.Select(d => StackDetector.DisplayName(d.Stack) + (d.Dir.Length > 0 ? $" ({d.Dir}/)" : "")))).Append('\n');
        sb.Append("# Chạy: mise run build | test | smoke | ci. Task smoke chạy test có tên/nhãn \"Smoke\": sửa theo dự án.\n");
        foreach (var n in templates.SelectMany(t => t.Notes)) sb.Append("# ").Append(n).Append('\n');

        // [tools]: gộp; trùng công cụ thì giữ bản đầu (một repo nên dùng một bản node/java).
        var tools = new Dictionary<string, string>(StringComparer.Ordinal);
        foreach (var (k, v) in templates.SelectMany(t => t.Tools)) tools.TryAdd(k, v);
        if (tools.Count > 0)
        {
            sb.Append("\n[tools]\n");
            foreach (var (k, v) in tools) sb.Append(k).Append(" = ").Append(Str(v)).Append('\n');
        }

        foreach (var t in templates)
            foreach (var task in t.Tasks)
            {
                var name = multi ? $"{task.Name}:{t.Stack}" : task.Name;
                sb.Append("\n[tasks.").Append(Key(name)).Append("]\n");
                if (task.Description is { } desc) sb.Append("description = ").Append(Str(desc)).Append('\n');
                if (t.Dir.Length > 0) sb.Append("dir = ").Append(Str("{{config_root}}/" + t.Dir)).Append('\n');
                if (task.Depends is { Count: > 0 } deps)
                    sb.Append("depends = [").Append(string.Join(", ", deps.Select(x => Str(multi ? $"{x}:{t.Stack}" : x)))).Append("]\n");
                sb.Append("run = ").Append(Str(task.Run)).Append('\n');
                if (task.RunWindows is { } w) sb.Append("run_windows = ").Append(Str(w)).Append('\n');
            }

        if (multi)
            foreach (var g in new[] { "build", "test", "smoke" })
                sb.Append("\n[tasks.").Append(g).Append("]\ndepends = [").Append(Str(g + ":*")).Append("]\n");
        sb.Append("\n[tasks.ci]\ndescription = \"Việc CI chạy (mise run ci)\"\ndepends = [\"build\", \"test\"]\n");
        return sb.ToString();
    }

    /// <summary>Ghi <c>mise.toml</c> mới ở gốc dự án. Đã có file thì không ghi (sửa file có sẵn là T-403) và trả false.</summary>
    public static bool WriteIfMissing(string root, IReadOnlyList<StackDetection> detections)
    {
        var path = Path.Combine(root, FileName);
        if (File.Exists(path)) return false;
        File.WriteAllText(path, Render(root, detections), new UTF8Encoding(false));
        return true;
    }

    private static string Key(string name) => name.All(c => char.IsAsciiLetterOrDigit(c) || c is '-' or '_') ? name : Str(name);

    /// <summary>Chuỗi TOML cơ bản (nháy kép, thoát <c>\</c> và <c>"</c>).</summary>
    private static string Str(string s) => "\"" + s.Replace("\\", "\\\\").Replace("\"", "\\\"") + "\"";
}
