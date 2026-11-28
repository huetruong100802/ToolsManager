using System.Collections.Concurrent;
using System.Threading.Channels;
using ToolBox.Contracts.Worker.V1;
using ToolBox.ControlPlane.Security;

namespace ToolBox.ControlPlane.Workers;

/// <summary>
/// Một phiên Connect của Worker. Gửi qua Channel&lt;ControlMessage&gt; bounded 1024; gateway đọc Reader và ghi ra stream.
/// </summary>
public sealed class WorkerSession : IDisposable
{
    public const int ChannelCapacity = 1024;
    public const uint ProtocolMajor = 1;

    private readonly Channel<ControlMessage> _channel = Channel.CreateBounded<ControlMessage>(
        new BoundedChannelOptions(ChannelCapacity)
        {
            SingleReader = true,
            SingleWriter = false,
            FullMode = BoundedChannelFullMode.Wait,
        });
    private readonly CancellationTokenSource _cts = new();
    private readonly TimeProvider _clock;
    private long _sequence;
    private int _closed;

    public string WorkerId { get; }
    public string SessionId { get; } = Hashing.NewId();
    public long Pid { get; }
    public DateTimeOffset ConnectedAt { get; }

    /// <summary>Huỷ khi session bị đóng hoặc bị thay thế.</summary>
    public CancellationToken Aborted => _cts.Token;
    public ChannelReader<ControlMessage> Reader => _channel.Reader;
    public bool IsClosed => Volatile.Read(ref _closed) != 0;

    public WorkerSession(string workerId, long pid, TimeProvider? clock = null)
    {
        WorkerId = workerId;
        Pid = pid;
        _clock = clock ?? TimeProvider.System;
        ConnectedAt = _clock.GetUtcNow();
    }

    /// <summary>
    /// Điền header (protocol_major, message_id, sequence, sent_at) rồi đưa vào hàng đợi. False khi session đã đóng
    /// hoặc bị huỷ trong lúc chờ chỗ trống.
    /// </summary>
    public async ValueTask<bool> SendAsync(ControlMessage message, CancellationToken ct = default)
    {
        if (IsClosed) return false;
        message.ProtocolMajor = ProtocolMajor;
        if (string.IsNullOrEmpty(message.MessageId)) message.MessageId = Hashing.NewId();
        message.Sequence = (ulong)Interlocked.Increment(ref _sequence);
        message.SentAtUnixMs = _clock.GetUtcNow().ToUnixTimeMilliseconds();
        try
        {
            using var linked = CancellationTokenSource.CreateLinkedTokenSource(ct, _cts.Token);
            await _channel.Writer.WriteAsync(message, linked.Token).ConfigureAwait(false);
            return true;
        }
        catch (OperationCanceledException) { return false; }
        catch (ChannelClosedException) { return false; }
    }

    /// <summary>Đóng session: không nhận thêm, huỷ Aborted, Reader hoàn tất sau khi xả hàng đợi.</summary>
    public void Close()
    {
        if (Interlocked.Exchange(ref _closed, 1) != 0) return;
        _channel.Writer.TryComplete();
        try { _cts.Cancel(); } catch (ObjectDisposedException) { }
    }

    public void Dispose()
    {
        Close();
        _cts.Dispose();
    }
}

/// <summary>Mỗi Worker chỉ một session: session mới thay session cũ và session cũ bị đóng (plan §5.7).</summary>
public sealed class WorkerSessions
{
    private readonly ConcurrentDictionary<string, WorkerSession> _sessions = new();

    public bool TryGet(string workerId, out WorkerSession session)
    {
        if (_sessions.TryGetValue(workerId, out var s) && !s.IsClosed)
        {
            session = s;
            return true;
        }
        session = null!;
        return false;
    }

    /// <summary>Đăng ký session; trả session cũ đã bị đóng (nếu có).</summary>
    public WorkerSession? Register(WorkerSession session)
    {
        WorkerSession? replaced = null;
        _sessions.AddOrUpdate(session.WorkerId, session, (_, old) =>
        {
            replaced = old;
            return session;
        });
        replaced?.Close();
        return replaced;
    }

    /// <summary>Gỡ đúng session đã cho; session mới hơn của cùng Worker không bị gỡ nhầm. True nếu đã gỡ.</summary>
    public bool Remove(WorkerSession session)
    {
        var removed = _sessions.TryRemove(new KeyValuePair<string, WorkerSession>(session.WorkerId, session));
        session.Close();
        return removed;
    }

    /// <summary>Đóng và gỡ session hiện tại của Worker (revoke). True nếu có session.</summary>
    public bool Remove(string workerId)
    {
        if (!_sessions.TryRemove(workerId, out var s)) return false;
        s.Close();
        return true;
    }

    public bool IsOnline(string workerId) => TryGet(workerId, out _);

    public IReadOnlyCollection<string> OnlineWorkerIds =>
        _sessions.Where(kv => !kv.Value.IsClosed).Select(kv => kv.Key).ToList();
}
