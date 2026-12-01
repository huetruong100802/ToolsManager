using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using Microsoft.Win32;

namespace Toolbox.Core.Workspaces
{
    /// <summary>
    /// Chạy lại lần chạy nền bị ngắt sau khi Windows khởi động lại hoặc đăng nhập lại (ADR-013). Chỉ cho workflow có
    /// <see cref="StackDef.ResumeOnLogon"/> (người dùng bật tay trong GUI). Cơ chế: một giá trị trong
    /// <c>HKCU\Software\Microsoft\Windows\CurrentVersion\Run</c> chạy <c>Toolbox.exe --resume-runs</c> lúc đăng nhập; Task Scheduler
    /// kiểu "khi đăng nhập" đòi quyền quản trị nên không dùng. Giá trị chỉ có khi còn ít nhất một workflow bật cờ.
    /// </summary>
    public static class AutoResume
    {
        public const string ValueName = "ToolboxResume";
        public const string Flag = "--resume-runs";
        public const string DataDirFlag = "--data-dir";

        /// <summary>Khoá Run của người dùng hiện tại; test đổi sang khoá tạm.</summary>
        internal static string RunKeyPath = @"Software\Microsoft\Windows\CurrentVersion\Run";

        /// <summary>Quá thời gian này thì lần bị ngắt không còn được chạy lại (coi như cũ).</summary>
        public static readonly TimeSpan MaxAge = TimeSpan.FromDays(7);

        /// <summary>Thư mục dữ liệu mặc định (%APPDATA%\Toolbox) thì dùng giá trị Run chung; thư mục tuỳ chỉnh (TOOLBOX_DATA, bản di động, chạy thử) có giá trị riêng để không đè lên nhau.</summary>
        public static string CurrentValueName
        {
            get
            {
                if (string.IsNullOrWhiteSpace(Environment.GetEnvironmentVariable(DataDir.EnvironmentVariable)))
                    return ValueName;
                using (var sha = System.Security.Cryptography.SHA256.Create())
                    return ValueName + "-" + BitConverter.ToString(sha.ComputeHash(System.Text.Encoding.UTF8.GetBytes(DataDir.Root.ToLowerInvariant()))).Replace("-", "").Substring(0, 8);
            }
        }

        public static string Command(string exe) =>
            "\"" + exe + "\" " + Flag + (string.IsNullOrWhiteSpace(Environment.GetEnvironmentVariable(DataDir.EnvironmentVariable)) ? "" : " " + DataDirFlag + " \"" + DataDir.Root + "\"");

        public static bool IsRegistered(out string command)
        {
            using (var key = Registry.CurrentUser.OpenSubKey(RunKeyPath))
            {
                command = key?.GetValue(CurrentValueName) as string;
                return command != null;
            }
        }

        public static void Register(string exe)
        {
            using (var key = Registry.CurrentUser.CreateSubKey(RunKeyPath))
                key.SetValue(CurrentValueName, Command(exe));
        }

        public static void Unregister()
        {
            using (var key = Registry.CurrentUser.OpenSubKey(RunKeyPath, writable: true))
                key?.DeleteValue(CurrentValueName, throwOnMissingValue: false);
        }

        /// <summary>Đăng ký khi còn workflow bật cờ, gỡ khi không còn; luôn ghi lại đường dẫn exe hiện tại (exe có thể đã đổi chỗ). Trả về true nếu đang đăng ký.</summary>
        public static bool Sync(IEnumerable<Workspace> workspaces, string exe)
        {
            var any = workspaces.Any(w => (w.Stacks ?? new List<StackDef>()).Any(s => s.ResumeOnLogon));
            if (any)
                Register(exe);
            else
                Unregister();
            return any;
        }

        /// <summary>Lần chạy nền bị ngắt: tiến trình đã chết mà còn bước đang chạy hoặc còn tác vụ do nó bật.</summary>
        public static bool IsInterrupted(DetachedStatus status) => (!status.Finished || status.TasksRunning > 0) && !DetachedRuns.IsAlive(status);

        /// <summary>
        /// Chạy lại các lần chạy nền bị ngắt của workflow đang bật cờ. Mỗi workflow chỉ chạy lại lần mới nhất; mọi lần bị ngắt đều được đóng
        /// lại (đổi trạng thái, ghi ghi chú) để lần đăng nhập sau không chạy lại nữa. Lần bị ngắt do người dùng xin dừng thì không chạy lại.
        /// Trả về các dòng mô tả việc đã làm.
        /// </summary>
        public static List<string> Resume(string workspacesPath, string runsDir, string exe, Func<DetachedRequest, DetachedStatus> launch = null)
        {
            launch = launch ?? (request => DetachedRuns.Launch(exe, runsDir, request));
            var report = new List<string>();
            var store = WorkspaceStore.Load(workspacesPath);
            var handled = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
            foreach (var status in DetachedRuns.List(runsDir).Where(IsInterrupted).OrderByDescending(s => s.StartedAt))
            {
                if ((DetachedRuns.ParseTime(status.StartedAt) ?? DateTime.MinValue) < DateTime.UtcNow - MaxAge)
                    continue;
                var stack = store.Find(status.WorkspaceId)?.Stacks.Find(s => string.Equals(s.Id, status.StackId, StringComparison.OrdinalIgnoreCase));
                if (stack == null || !stack.ResumeOnLogon)
                    continue;
                var key = status.WorkspaceId + "|" + status.StackId;
                var stopPath = DetachedRuns.StopPath(runsDir, status.RunId);
                string note;
                if (File.Exists(stopPath))
                {
                    DetachedRuns.TryDelete(stopPath);
                    note = "Đã có yêu cầu dừng; không chạy lại.";
                }
                else if (!handled.Add(key))
                    note = "Bị ngắt; đã có lần chạy lại mới hơn.";
                else if (DetachedRuns.FindActive(runsDir, status.WorkspaceId, status.StackId) != null)
                    note = "Bị ngắt; workflow đã đang chạy lại.";
                else
                {
                    var request = DetachedRuns.RequestFrom(status);
                    try
                    {
                        if (request == null)
                            throw new InvalidOperationException("không đọc lại được tham số của lần chạy");
                        var started = launch(request);
                        note = "Bị ngắt (máy khởi động lại hoặc đăng xuất); đã chạy lại bằng lần " + started.RunId + ".";
                        report.Add($"Đã chạy lại workflow \"{stack.Label}\" (lần {started.RunId}).");
                    }
                    catch (InvalidOperationException ex)
                    {
                        note = "Bị ngắt; chạy lại không được: " + ex.Message;
                        report.Add($"Không chạy lại được workflow \"{stack.Label}\": {ex.Message}");
                    }
                }
                Close(runsDir, status, note);
            }
            return report;
        }

        private static void Close(string runsDir, DetachedStatus status, string note)
        {
            if (!status.Finished)
                status.State = "failed";
            status.TasksRunning = 0;
            status.Message = note;
            (status.Notes = status.Notes ?? new List<string>()).Add(note);
            status.UpdatedAt = DetachedRuns.Format(DateTime.UtcNow);
            try { DetachedRuns.Write(runsDir, status); }
            catch (Exception ex) when (ex is IOException || ex is UnauthorizedAccessException) { }
        }
    }
}
