using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Runtime.Serialization;
using System.Runtime.Serialization.Json;
using System.Text;
using System.Threading;

namespace Toolbox.Core.Workspaces
{
    [DataContract]
    public sealed class DetachedStep
    {
        [DataMember(Name = "label", Order = 0)] public string Label { get; set; }
        [DataMember(Name = "status", Order = 1)] public string Status { get; set; }
        [DataMember(Name = "detail", Order = 2)] public string Detail { get; set; }
        [DataMember(Name = "taskId", Order = 3)] public string TaskId { get; set; }
        [DataMember(Name = "logPath", Order = 4)] public string LogPath { get; set; }
        [DataMember(Name = "startedAt", Order = 5)] public string StartedAt { get; set; }
        [DataMember(Name = "finishedAt", Order = 6)] public string FinishedAt { get; set; }
        [DataMember(Name = "overridden", Order = 7)] public bool Overridden { get; set; }
    }

    /// <summary>Trạng thái của một lần chạy nền, do tiến trình chạy nền ghi vào <c>runs/&lt;runId&gt;.run.json</c> và Toolbox đọc lại (ADR-012 D3).</summary>
    [DataContract]
    public sealed class DetachedStatus
    {
        [DataMember(Name = "runId", Order = 0)] public string RunId { get; set; }
        [DataMember(Name = "pid", Order = 1)] public int Pid { get; set; }
        [DataMember(Name = "pidStart", Order = 2)] public long PidStartTicks { get; set; }
        [DataMember(Name = "workspaceId", Order = 3)] public string WorkspaceId { get; set; }
        [DataMember(Name = "stackId", Order = 4)] public string StackId { get; set; }
        [DataMember(Name = "label", Order = 5)] public string Label { get; set; }
        /// <summary>running | succeeded | failed | cancelled.</summary>
        [DataMember(Name = "state", Order = 6)] public string State { get; set; }
        [DataMember(Name = "message", Order = 7)] public string Message { get; set; }
        [DataMember(Name = "startedAt", Order = 8)] public string StartedAt { get; set; }
        [DataMember(Name = "updatedAt", Order = 9)] public string UpdatedAt { get; set; }
        [DataMember(Name = "steps", Order = 10)] public List<DetachedStep> Steps { get; set; } = new List<DetachedStep>();
        [DataMember(Name = "notes", Order = 11)] public List<string> Notes { get; set; } = new List<string>();
        /// <summary>Số tác vụ do lần chạy này bật vẫn đang chạy (dịch vụ chờ cổng chạy mãi sau khi các bước xong).</summary>
        [DataMember(Name = "tasksRunning", Order = 12)] public int TasksRunning { get; set; }
        /// <summary>Tham số <c>--to</c> của lần chạy (chỉ số bước, cách nhau bằng dấu phẩy) để chạy lại y như cũ sau khi bị ngắt.</summary>
        [DataMember(Name = "to", Order = 13, EmitDefaultValue = false)] public string To { get; set; }
        /// <summary>Tham số <c>--use</c> của lần chạy (<c>chỉ số=profile</c>, cách nhau bằng dấu phẩy).</summary>
        [DataMember(Name = "use", Order = 14, EmitDefaultValue = false)] public string Use { get; set; }

        public bool Finished => State != "running";

        public DateTime? Updated => DetachedRuns.ParseTime(UpdatedAt);
    }

    /// <summary>Yêu cầu chạy nền: workflow nào, chạy tới bước nào, bước nào đổi profile. Chỉ gồm id và số, không có chữ tự do.</summary>
    public sealed class DetachedRequest
    {
        public string RunId { get; set; }
        public string WorkspaceId { get; set; }
        public string StackId { get; set; }
        public List<int> To { get; set; } = new List<int>();
        public Dictionary<int, string> Uses { get; set; } = new Dictionary<int, string>();
    }

    /// <summary>
    /// Lần chạy nền (ADR-012 D3): một tiến trình <c>Toolbox.exe --run-stack</c> tách khỏi cửa sổ, chạy workflow bằng chính <see cref="StackRunner"/>
    /// và ghi trạng thái ra file; Toolbox mở lại thì đọc file để hiện tiếp. Đóng Toolbox không dừng nó; dừng bằng file <c>.stop</c> cạnh file trạng thái.
    /// </summary>
    public static class DetachedRuns
    {
        public const string StatusSuffix = ".run.json";
        public const string StopSuffix = ".run.stop";
        public const string LogPrefix = "file:";

        /// <summary>Quá thời gian này không thấy cập nhật mà tiến trình đã chết thì coi là chết đột ngột.</summary>
        public static readonly TimeSpan StaleAfter = TimeSpan.FromSeconds(15);

        public static string StatusPath(string dir, string runId) => Path.Combine(dir, runId + StatusSuffix);

        public static string StopPath(string dir, string runId) => Path.Combine(dir, runId + StopSuffix);

        public static string Format(DateTime utc) => utc.ToUniversalTime().ToString("o", CultureInfo.InvariantCulture);

        public static DateTime? ParseTime(string text) =>
            DateTime.TryParse(text, CultureInfo.InvariantCulture, DateTimeStyles.RoundtripKind, out var t) ? t.ToUniversalTime() : (DateTime?)null;

        /// <summary>Ghi nguyên tử (ghi file tạm rồi đổi tên) để người đọc không bao giờ thấy file dở.</summary>
        public static void Write(string dir, DetachedStatus status)
        {
            Directory.CreateDirectory(dir);
            var path = StatusPath(dir, status.RunId);
            var temp = path + ".tmp";
            using (var ms = new MemoryStream())
            {
                new DataContractJsonSerializer(typeof(DetachedStatus)).WriteObject(ms, status);
                File.WriteAllBytes(temp, ms.ToArray());
            }
            // Người đọc (cửa sổ, lúc bật) có thể đang mở file đúng lúc này: thử lại vài lần rồi bỏ qua nhịp này, nhịp sau ghi lại.
            for (var attempt = 0; ; attempt++)
            {
                try
                {
                    if (File.Exists(path))
                        File.Replace(temp, path, null);
                    else
                        File.Move(temp, path);
                    return;
                }
                catch (Exception ex) when (ex is IOException || ex is UnauthorizedAccessException)
                {
                    if (attempt >= 10)
                        throw;
                    Thread.Sleep(30);
                }
            }
        }

        /// <summary>Đọc một file trạng thái; null nếu chưa có, đang bị thay, hoặc hỏng.</summary>
        public static DetachedStatus Read(string path)
        {
            try
            {
                using (var stream = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete))
                    return (DetachedStatus)new DataContractJsonSerializer(typeof(DetachedStatus)).ReadObject(stream);
            }
            catch (Exception ex) when (ex is IOException || ex is SerializationException || ex is UnauthorizedAccessException)
            {
                return null;
            }
        }

        public static List<DetachedStatus> List(string dir)
        {
            if (!Directory.Exists(dir))
                return new List<DetachedStatus>();
            return Directory.GetFiles(dir, "*" + StatusSuffix).Select(Read).Where(s => s != null && !string.IsNullOrEmpty(s.RunId)).ToList();
        }

        /// <summary>Tiến trình chạy nền còn sống (so cả giờ bắt đầu để không nhầm khi hệ điều hành dùng lại số pid).</summary>
        public static bool IsAlive(DetachedStatus status)
        {
            try
            {
                using (var process = Process.GetProcessById(status.Pid))
                    return !process.HasExited && Math.Abs(process.StartTime.ToUniversalTime().Ticks - status.PidStartTicks) < TimeSpan.FromSeconds(2).Ticks;
            }
            catch (Exception ex) when (ex is ArgumentException || ex is InvalidOperationException || ex is System.ComponentModel.Win32Exception)
            {
                return false;
            }
        }

        /// <summary>Lần chạy nền của workflow này còn đang chạy (còn bước chạy hoặc còn tác vụ), nếu có.</summary>
        public static DetachedStatus FindActive(string dir, string workspaceId, string stackId) =>
            List(dir)
                .Where(s => string.Equals(s.WorkspaceId, workspaceId, StringComparison.OrdinalIgnoreCase) && string.Equals(s.StackId, stackId, StringComparison.OrdinalIgnoreCase))
                .Where(s => (!s.Finished || s.TasksRunning > 0) && IsAlive(s))
                .OrderByDescending(s => s.StartedAt)
                .FirstOrDefault();

        /// <summary>Lần chạy nền gần nhất của workflow đã kết thúc trong khoảng <paramref name="maxAge"/>, để xem lại kết quả sau khi mở lại Toolbox.</summary>
        public static DetachedStatus FindLatestFinished(string dir, string workspaceId, string stackId, TimeSpan maxAge) =>
            List(dir)
                .Where(s => string.Equals(s.WorkspaceId, workspaceId, StringComparison.OrdinalIgnoreCase) && string.Equals(s.StackId, stackId, StringComparison.OrdinalIgnoreCase))
                .Where(s => s.Finished && (s.Updated ?? DateTime.MinValue) > DateTime.UtcNow - maxAge)
                .OrderByDescending(s => s.Updated)
                .FirstOrDefault();

        /// <summary>Xin tiến trình chạy nền dừng workflow và các tác vụ của nó.</summary>
        public static void RequestStop(string dir, string runId)
        {
            Directory.CreateDirectory(dir);
            File.WriteAllText(StopPath(dir, runId), "stop");
        }

        /// <summary>Xoá file trạng thái của lần chạy nền đã xong từ lâu để thư mục không đầy.</summary>
        public static void Prune(string dir, TimeSpan olderThan)
        {
            foreach (var status in List(dir).Where(s => s.Finished && !IsAlive(s) && (s.Updated ?? DateTime.MinValue) < DateTime.UtcNow - olderThan))
            {
                TryDelete(StatusPath(dir, status.RunId));
                TryDelete(StopPath(dir, status.RunId));
            }
        }

        internal static void TryDelete(string path)
        {
            try { File.Delete(path); }
            catch (Exception ex) when (ex is IOException || ex is UnauthorizedAccessException) { }
        }

        /// <summary>Yêu cầu chạy y như lần đã ghi trong <paramref name="status"/> (cùng bước đích, cùng profile đổi), với id lần chạy mới; null nếu không đọc lại được.</summary>
        public static DetachedRequest RequestFrom(DetachedStatus status)
        {
            var args = new List<string> { "--run-stack", "x", "--workspace", status.WorkspaceId ?? "", "--stack", status.StackId ?? "" };
            if (!string.IsNullOrWhiteSpace(status.To))
                args.AddRange(new[] { "--to", status.To });
            if (!string.IsNullOrWhiteSpace(status.Use))
                args.AddRange(new[] { "--use", status.Use });
            var request = ParseArguments(args.ToArray(), out _);
            if (request != null)
                request.RunId = null;
            return request;
        }

        public static string[] Arguments(DetachedRequest r)
        {
            var args = new List<string> { "--run-stack", r.RunId, "--workspace", r.WorkspaceId, "--stack", r.StackId };
            if (r.To.Count > 0)
            {
                args.Add("--to");
                args.Add(string.Join(",", r.To));
            }
            if (r.Uses.Count > 0)
            {
                args.Add("--use");
                args.Add(string.Join(",", r.Uses.Select(p => p.Key.ToString(CultureInfo.InvariantCulture) + "=" + p.Value)));
            }
            return args.ToArray();
        }

        /// <summary>Đọc lại tham số dòng lệnh; null kèm <paramref name="error"/> nếu thiếu hoặc sai.</summary>
        public static DetachedRequest ParseArguments(string[] args, out string error)
        {
            error = null;
            string Value(string flag)
            {
                var i = Array.FindIndex(args, a => string.Equals(a, flag, StringComparison.OrdinalIgnoreCase));
                return i >= 0 && i + 1 < args.Length ? args[i + 1] : null;
            }
            var request = new DetachedRequest { RunId = Value("--run-stack"), WorkspaceId = Value("--workspace"), StackId = Value("--stack") };
            if (string.IsNullOrWhiteSpace(request.RunId) || string.IsNullOrWhiteSpace(request.WorkspaceId) || string.IsNullOrWhiteSpace(request.StackId))
            {
                error = "Thiếu tham số: --run-stack <id> --workspace <id> --stack <id>.";
                return null;
            }
            if (request.RunId.IndexOfAny(Path.GetInvalidFileNameChars()) >= 0)
            {
                error = "Id lần chạy không hợp lệ.";
                return null;
            }
            var to = Value("--to");
            if (to != null)
                foreach (var part in to.Split(new[] { ',' }, StringSplitOptions.RemoveEmptyEntries))
                {
                    if (!int.TryParse(part, NumberStyles.Integer, CultureInfo.InvariantCulture, out var n) || n < 0)
                    {
                        error = "--to sai: " + part;
                        return null;
                    }
                    request.To.Add(n);
                }
            var use = Value("--use");
            if (use != null)
                foreach (var part in use.Split(new[] { ',' }, StringSplitOptions.RemoveEmptyEntries))
                {
                    var pair = part.Split(new[] { '=' }, 2);
                    if (pair.Length != 2 || !int.TryParse(pair[0], NumberStyles.Integer, CultureInfo.InvariantCulture, out var n) || n < 0 || string.IsNullOrWhiteSpace(pair[1]))
                    {
                        error = "--use sai: " + part;
                        return null;
                    }
                    request.Uses[n] = pair[1];
                }
            return request;
        }

        /// <summary>
        /// Bật tiến trình chạy nền và chờ nó ghi trạng thái đầu tiên. Trả về trạng thái đó; ném <see cref="InvalidOperationException"/> nếu
        /// workflow đã có lần chạy nền, hoặc tiến trình không lên sau vài giây.
        /// </summary>
        public static DetachedStatus Launch(string exePath, string runsDir, DetachedRequest request, TimeSpan? wait = null, IDictionary<string, string> env = null)
        {
            if (FindActive(runsDir, request.WorkspaceId, request.StackId) != null)
                throw new InvalidOperationException("Workflow này đang có một lần chạy nền. Dừng nó trước khi chạy lại.");
            request.RunId = string.IsNullOrEmpty(request.RunId) ? WorkspaceStore.NewId() : request.RunId;
            Directory.CreateDirectory(runsDir);
            var info = new ProcessStartInfo(exePath, string.Join(" ", Arguments(request).Select(Quote)))
            {
                UseShellExecute = false,
                CreateNoWindow = true,
                WorkingDirectory = Path.GetDirectoryName(exePath),
            };
            if (env != null)
                foreach (var pair in env)
                    info.EnvironmentVariables[pair.Key] = pair.Value;
            using (var process = Process.Start(info))
            {
                var path = StatusPath(runsDir, request.RunId);
                DetachedStatus status = null;
                var ok = SpinWait.SpinUntil(() =>
                {
                    status = Read(path);
                    return status != null || process.HasExited;
                }, wait ?? TimeSpan.FromSeconds(15));
                if (status == null)
                    throw new InvalidOperationException(ok ? "Tiến trình chạy nền thoát ngay (mã " + process.ExitCode + ")." : "Tiến trình chạy nền không báo trạng thái sau vài giây.");
                return status;
            }
        }

        private static string Quote(string s) => "\"" + s.Replace("\"", "\\\"") + "\"";
    }

    /// <summary>Phần chạy trong tiến trình nền: chạy workflow, ghi trạng thái, đọc file dừng (ADR-012 D3).</summary>
    public static class HeadlessRunner
    {
        /// <summary>Chạy tới khi workflow xong và không còn tác vụ do nó bật (hoặc tới khi có file dừng). Trả về mã thoát: 0 thành công, 1 lỗi hoặc bị dừng, 2 tham số hoặc workflow không có.</summary>
        public static int Run(DetachedRequest request, string workspacesPath, string runsDir, TimeSpan poll, Func<string, string, string> analyzer = null)
        {
            var self = Process.GetCurrentProcess();
            var status = new DetachedStatus
            {
                RunId = request.RunId, Pid = self.Id, PidStartTicks = self.StartTime.ToUniversalTime().Ticks,
                WorkspaceId = request.WorkspaceId, StackId = request.StackId, StartedAt = DetachedRuns.Format(DateTime.UtcNow), State = "running",
            };
            var stopPath = DetachedRuns.StopPath(runsDir, request.RunId);
            DetachedRuns.TryDelete(stopPath);

            int Fail(string message)
            {
                status.State = "failed";
                status.Message = message;
                status.UpdatedAt = DetachedRuns.Format(DateTime.UtcNow);
                DetachedRuns.Write(runsDir, status);
                return 2;
            }

            var ws = WorkspaceStore.Load(workspacesPath).Find(request.WorkspaceId);
            if (ws == null)
                return Fail("Không tìm thấy workspace " + request.WorkspaceId + ".");
            var stack = ws.Stacks.Find(s => string.Equals(s.Id, request.StackId, StringComparison.OrdinalIgnoreCase));
            if (stack == null)
                return Fail("Không tìm thấy workflow " + request.StackId + ".");
            status.Label = stack.Label;
            status.To = request.To.Count > 0 ? string.Join(",", request.To) : null;
            status.Use = request.Uses.Count > 0 ? string.Join(",", request.Uses.Select(p => p.Key.ToString(CultureInfo.InvariantCulture) + "=" + p.Value)) : null;

            var host = new TaskHost(runsDir);
            var runner = new StackRunner(host);
            if (analyzer != null)
                runner.Analyzer = analyzer;
            StackRun run;
            try
            {
                run = request.Uses.Count > 0 ? runner.StartWith(ws, stack, request.To, request.Uses)
                    : request.To.Count > 0 ? runner.StartTo(ws, stack, request.To) : runner.Start(ws, stack);
            }
            catch (ArgumentException ex)
            {
                return Fail(ex.Message);
            }

            var stopped = false;
            while (true)
            {
                if (!stopped && File.Exists(stopPath))
                {
                    stopped = true;
                    run.Stop();
                }
                // Quyết định kết thúc TRƯỚC khi chụp trạng thái: nếu lần chạy xong giữa hai bước này thì lần chụp sau cùng vẫn thấy kết quả cuối.
                var finished = !run.IsActive && !run.HasRunningTasks && !run.HasPendingWork;
                Snapshot(status, run, host);
                try
                {
                    DetachedRuns.Write(runsDir, status);
                }
                catch (Exception ex) when (ex is IOException || ex is UnauthorizedAccessException)
                {
                    // Không ghi được nhịp này (file bị khoá lâu): workflow vẫn chạy, nhịp sau thử lại.
                }
                if (finished)
                    break;
                Thread.Sleep(poll);
            }
            host.StopAll();
            DetachedRuns.TryDelete(stopPath);
            return run.State == RunState.Succeeded ? 0 : 1;
        }

        private static void Snapshot(DetachedStatus status, StackRun run, TaskHost host)
        {
            status.State = run.State == RunState.Running ? "running" : run.State.ToString().ToLowerInvariant();
            status.Message = run.Message;
            status.UpdatedAt = DetachedRuns.Format(DateTime.UtcNow);
            status.TasksRunning = run.StartedTaskIds.Count(id => host.Find(id)?.IsRunning == true);
            status.Notes = run.Notes.Select(n => n.Text).ToList();
            status.Steps = run.Steps.Select(s => new DetachedStep
            {
                Label = s.Resolved.Label, Status = s.Status.ToString().ToLowerInvariant(), Detail = s.Detail, TaskId = s.TaskId,
                LogPath = s.TaskId == null ? null : host.Find(s.TaskId)?.LogPath,
                StartedAt = s.StartedAt.HasValue ? DetachedRuns.Format(s.StartedAt.Value) : null,
                FinishedAt = s.FinishedAt.HasValue ? DetachedRuns.Format(s.FinishedAt.Value) : null,
                Overridden = s.Overridden,
            }).ToList();
        }
    }
}
