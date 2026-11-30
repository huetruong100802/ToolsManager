using System;
using System.Linq;
using System.Threading;

namespace Toolbox.Core.Workspaces
{
    /// <summary>
    /// Bóng của một lần chạy nền trong cửa sổ Toolbox (ADR-012 D3): một <see cref="StackRun"/> mà trạng thái đến từ file trạng thái chứ không từ
    /// bộ chạy trong tiến trình này, nên thẻ workflow, sơ đồ và dòng thời gian dùng lại nguyên. Dừng thì xin tiến trình nền dừng.
    /// </summary>
    public sealed class DetachedMirror : IDisposable
    {
        private readonly string _runsDir;
        private readonly TimeSpan _interval;
        private Timer _timer;
        private int _notes;
        private bool _disposed;

        public DetachedMirror(TaskHost host, Workspace ws, StackDef stack, DetachedStatus first, string runsDir, TimeSpan? interval = null)
        {
            _runsDir = runsDir;
            _interval = interval ?? TimeSpan.FromSeconds(1);
            RunId = first.RunId;
            // Workflow đã sửa sau khi chạy nền thì số bước có thể lệch: dựng theo trạng thái đã ghi để mỗi bước có chỗ hiện.
            var resolved = StackResolver.ResolveAll(ws, stack);
            Run = new StackRun(host, ws.Id, stack, resolved);
            Run.StopHook = () => DetachedRuns.RequestStop(_runsDir, RunId);
            Run.RemoteTasksRunning = () => _tasksRunning > 0;
            Run.StartedAtUtc = DetachedRuns.ParseTime(first.StartedAt) ?? DateTime.UtcNow;
            Apply(first);
        }

        private volatile int _tasksRunning;

        public string RunId { get; }

        public StackRun Run { get; }

        /// <summary>Bắt đầu đọc file trạng thái mỗi giây. Gọi sau khi đã đăng ký <see cref="StackRun.Changed"/>.</summary>
        public void Start()
        {
            _timer = new Timer(_ => Refresh(), null, _interval, _interval);
        }

        /// <summary>Đọc file trạng thái và áp lên <see cref="Run"/>. Dừng đọc khi lần chạy đã xong và không còn tác vụ.</summary>
        public void Refresh()
        {
            if (_disposed)
                return;
            var status = DetachedRuns.Read(DetachedRuns.StatusPath(_runsDir, RunId));
            if (status == null)
                return;
            // Tiến trình nền chết đột ngột: file dừng ở "running" mãi. Báo lỗi thay vì chờ vô hạn.
            if (!status.Finished && !DetachedRuns.IsAlive(status) && (status.Updated ?? DateTime.UtcNow) < DateTime.UtcNow - DetachedRuns.StaleAfter)
            {
                status.State = "failed";
                status.Message = "Tiến trình chạy nền đã dừng đột ngột (lần cập nhật cuối " + (status.Updated ?? DateTime.UtcNow).ToLocalTime().ToString("HH:mm:ss") + ").";
                status.TasksRunning = 0;
            }
            Apply(status);
            if (status.Finished && status.TasksRunning == 0)
                Dispose();
        }

        private void Apply(DetachedStatus status)
        {
            _tasksRunning = status.TasksRunning;
            for (var i = 0; i < Run.Steps.Count && i < status.Steps.Count; i++)
            {
                var from = status.Steps[i];
                var to = Run.Steps[i];
                to.Status = ParseStatus(from.Status);
                to.Detail = from.Detail;
                to.Overridden = from.Overridden;
                to.TaskId = string.IsNullOrEmpty(from.LogPath) ? null : DetachedRuns.LogPrefix + from.LogPath;
                to.StartedAt = DetachedRuns.ParseTime(from.StartedAt);
                to.FinishedAt = DetachedRuns.ParseTime(from.FinishedAt);
            }
            var notes = status.Notes ?? new System.Collections.Generic.List<string>();
            while (_notes < notes.Count)
                Run.AddNote(notes[_notes++]);
            if (status.Finished && Run.IsActive)
                Run.Finish(ParseState(status.State), status.Message ?? "");
            Run.RaiseChanged();
        }

        private static StepStatus ParseStatus(string text) =>
            Enum.TryParse(text, true, out StepStatus s) ? s : StepStatus.Pending;

        private static RunState ParseState(string text) =>
            Enum.TryParse(text, true, out RunState s) && s != RunState.Running ? s : RunState.Failed;

        public void Dispose()
        {
            _disposed = true;
            _timer?.Dispose();
        }
    }
}
