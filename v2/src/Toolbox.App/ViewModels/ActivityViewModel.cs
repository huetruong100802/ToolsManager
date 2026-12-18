using System.Collections.ObjectModel;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;

namespace Toolbox.App.ViewModels;

public enum JobState { Running, Done, Failed, Cancelled }

/// <summary>Một việc nền trong dải hoạt động (§5.6): có tiến độ, log, huỷ, thử lại.</summary>
public sealed partial class ActivityJob : ObservableObject
{
    private readonly Func<ActivityJob, CancellationToken, Task> _work;
    private readonly ActivityViewModel _owner;
    private CancellationTokenSource _cts = new();

    internal ActivityJob(ActivityViewModel owner, string title, Func<ActivityJob, CancellationToken, Task> work, string? notice = null)
    {
        _owner = owner;
        _work = work;
        Title = title;
        Notice = notice;
    }

    public string Title { get; }
    public ObservableCollection<string> Log { get; } = [];
    public Task Completion { get; private set; } = Task.CompletedTask;

    [ObservableProperty, NotifyPropertyChangedFor(nameof(IsRunning), nameof(IsFailed), nameof(ChipText), nameof(CanRetry))]
    private JobState _state;

    /// <summary>0–100, hoặc null khi không đo được tiến độ.</summary>
    [ObservableProperty, NotifyPropertyChangedFor(nameof(ChipText))]
    private int? _progress;

    /// <summary>Dòng kết quả ngắn hiện trên chip khi xong.</summary>
    [ObservableProperty, NotifyPropertyChangedFor(nameof(ChipText))]
    private string? _summary;

    /// <summary>Chip báo tin (không phải việc làm xong), vd. agent gửi đề xuất: hiện "Chờ duyệt · …" thay vì "Xong · …".</summary>
    public string? Notice { get; init; }

    public bool IsRunning => State == JobState.Running;
    public bool IsFailed => State == JobState.Failed;
    public bool CanRetry => State is JobState.Failed or JobState.Cancelled;

    public string ChipText => State switch
    {
        JobState.Running => $"{Title}…" + (Progress is { } p ? $" {p}%" : "") + (Summary is { } s ? $" {s}" : ""),
        JobState.Done => (Notice ?? "Xong") + " · " + (Summary ?? Title),
        JobState.Failed => "Lỗi · " + (Summary ?? Title),
        _ => "Đã huỷ · " + Title,
    };

    public void Write(string line) => Log.Add(line);

    internal void Start()
    {
        _cts = new CancellationTokenSource();
        State = JobState.Running;
        Summary = null;
        Progress = null;
        Completion = RunAsync(_cts.Token);
    }

    private async Task RunAsync(CancellationToken ct)
    {
        try
        {
            await _work(this, ct);
            if (State == JobState.Running) State = JobState.Done;
        }
        catch (OperationCanceledException) when (ct.IsCancellationRequested)
        {
            State = JobState.Cancelled;
            Write("Đã huỷ.");
        }
        catch (Exception e)
        {
            // Việc nền không được làm sập ứng dụng (R-71): lỗi nào cũng thành chip đỏ có log.
            Summary ??= Title + ": " + e.Message;
            Write("Lỗi: " + e.Message);
            State = JobState.Failed;
        }
        _owner.OnFinished(this);
    }

    /// <summary>Đánh dấu thất bại có chủ đích (ví dụ server không chạy) mà không ném.</summary>
    public void Fail(string summary)
    {
        Summary = summary;
        State = JobState.Failed;
    }

    [RelayCommand(CanExecute = nameof(IsRunning))]
    private void Cancel() => _cts.Cancel();

    [RelayCommand]
    private void Retry()
    {
        if (!CanRetry) return;
        Log.Clear();
        Start();
    }

    [RelayCommand]
    private void Open() => _owner.Selected = this;
}

/// <summary>Dải hoạt động một dòng ở đáy + bảng log nở lên khi bấm chip hoặc Ctrl+J (§5.6).</summary>
public sealed partial class ActivityViewModel : ObservableObject
{
    private const int KeepFinished = 4;

    public ObservableCollection<ActivityJob> Jobs { get; } = [];

    [ObservableProperty, NotifyPropertyChangedFor(nameof(IsPanelOpen))]
    private ActivityJob? _selected;

    [ObservableProperty]
    private bool _panelPinned;

    public bool IsPanelOpen => Selected is not null;
    public bool IsEmpty => Jobs.Count == 0;
    public string IdleText => "Không có việc nào đang chạy";
    /// <summary>Số việc đang chạy: huy hiệu trên biểu tượng Nhật ký ở dock.</summary>
    public int RunningCount => Jobs.Count(j => j.IsRunning);
    public bool HasRunning => RunningCount > 0;

    public ActivityJob Run(string title, Func<ActivityJob, CancellationToken, Task> work)
    {
        var job = new ActivityJob(this, title, work);
        Jobs.Add(job);
        OnPropertyChanged(nameof(IsEmpty));
        job.Start();
        NotifyRunning();
        return job;
    }

    /// <summary>Làn bên phải dock chỉ hiện việc mới nhất (đủ một dòng, không đè nội dung); mọi việc xem ở Nhật ký.</summary>
    public IReadOnlyList<ActivityJob> Lane => Jobs.Count == 0 ? [] : [Jobs[^1]];

    private void NotifyRunning()
    {
        OnPropertyChanged(nameof(Lane));
        OnPropertyChanged(nameof(RunningCount));
        OnPropertyChanged(nameof(HasRunning));
    }

    /// <summary>Chip báo tin: xong ngay, nội dung ở <paramref name="summary"/>, chi tiết ở log.</summary>
    public ActivityJob Notify(string notice, string summary, params string[] lines)
    {
        var job = new ActivityJob(this, summary, (j, _) =>
        {
            j.Summary = summary;
            foreach (var l in lines) j.Write(l);
            return Task.CompletedTask;
        }, notice);
        Jobs.Add(job);
        OnPropertyChanged(nameof(IsEmpty));
        job.Start();
        NotifyRunning();
        return job;
    }

    internal void OnFinished(ActivityJob job)
    {
        // Tự thu bảng lại khi việc đang xem xong mà không lỗi (§5.6); lỗi thì để mở cho người dùng đọc.
        if (Selected == job && job.State == JobState.Done && !PanelPinned) Selected = null;
        var finished = Jobs.Where(j => !j.IsRunning).ToList();
        foreach (var old in finished.Take(Math.Max(0, finished.Count - KeepFinished)).Where(j => j != Selected)) Jobs.Remove(old);
        OnPropertyChanged(nameof(IsEmpty));
        NotifyRunning();
    }

    /// <summary>Ctrl+J: mở bảng của việc gần nhất, hoặc đóng.</summary>
    [RelayCommand]
    private void TogglePanel()
    {
        if (Selected is not null) { Selected = null; PanelPinned = false; return; }
        Selected = Jobs.LastOrDefault(j => j.IsFailed) ?? Jobs.LastOrDefault();
        PanelPinned = Selected is not null;
    }

    [RelayCommand]
    private void ClosePanel()
    {
        Selected = null;
        PanelPinned = false;
    }
}
