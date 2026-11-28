using Grpc.Core;
using ToolBox.Contracts.Worker.V1;
using ToolBox.ControlPlane.Execution;
using ToolBox.ControlPlane.Persistence;
using ToolBox.ControlPlane.Security;
using ToolBox.ControlPlane.Workers;

namespace ToolBox.ControlPlane.Grpc;

/// <summary>
/// Gateway mỏng: xác thực, bind danh tính Worker vào kết nối, rồi chuyển message cho ExecutionCoordinator.
/// Worker ID luôn lấy từ credential, không tin giá trị client tự khai.
/// </summary>
public sealed class WorkerGatewayService : WorkerGateway.WorkerGatewayBase
{
    private readonly EnrollmentStore _enrollments;
    private readonly WorkerStore _workers;
    private readonly WorkerSessions _sessions;
    private readonly AuditStore _audit;
    private readonly ExecutionCoordinator _coordinator;
    private readonly ControlPlaneOptions _options;
    private readonly ILogger<WorkerGatewayService> _log;

    public WorkerGatewayService(EnrollmentStore enrollments, WorkerStore workers, WorkerSessions sessions, AuditStore audit,
        ExecutionCoordinator coordinator, ControlPlaneOptions options, ILogger<WorkerGatewayService> log)
    {
        _enrollments = enrollments;
        _workers = workers;
        _sessions = sessions;
        _audit = audit;
        _coordinator = coordinator;
        _options = options;
        _log = log;
    }

    public override Task<EnrollResponse> Enroll(EnrollRequest request, ServerCallContext context)
    {
        if (string.IsNullOrWhiteSpace(request.HostId) || string.IsNullOrWhiteSpace(request.Hostname))
            throw new RpcException(new Status(StatusCode.InvalidArgument, "host_id and hostname are required."));
        var ctxName = ContextName(request.Context)
                      ?? throw new RpcException(new Status(StatusCode.InvalidArgument, "context must be background or interactive."));
        if (!_enrollments.TryConsumeToken(request.EnrollmentToken))
        {
            _audit.Append("anonymous", "security", "enroll_denied", null, "{\"reason\":\"invalid or expired token\"}");
            throw new RpcException(new Status(StatusCode.PermissionDenied, "Enrollment token is invalid, expired or exhausted."));
        }

        var (id, pollSecret) = _enrollments.Create(new NewEnrollment(
            request.HostId, request.Hostname, ctxName, Blank(request.Os), Blank(request.Arch), Blank(request.WorkerVersion)));
        _audit.Append("anonymous", "worker", "enrollment_requested", id,
            $"{{\"hostId\":\"{request.HostId}\",\"context\":\"{ctxName}\"}}");
        _log.LogInformation("Enrollment {EnrollmentId} pending for host {HostId} ({Context})", id, request.HostId, ctxName);
        return Task.FromResult(new EnrollResponse { EnrollmentId = id, PollSecret = pollSecret });
    }

    public override Task<PollEnrollmentResponse> PollEnrollment(PollEnrollmentRequest request, ServerCallContext context)
    {
        if (!_enrollments.VerifyPollSecret(request.EnrollmentId, request.PollSecret))
            throw new RpcException(new Status(StatusCode.PermissionDenied, "Invalid enrollment id or poll secret."));

        _enrollments.ExpireOld();
        var e = _enrollments.Get(request.EnrollmentId)
                ?? throw new RpcException(new Status(StatusCode.PermissionDenied, "Invalid enrollment id or poll secret."));

        switch (e.Status)
        {
            case EnrollmentStates.Pending:
                return Task.FromResult(new PollEnrollmentResponse { Status = EnrollmentStatus.Pending });
            case EnrollmentStates.Rejected:
                return Task.FromResult(new PollEnrollmentResponse { Status = EnrollmentStatus.Rejected, Reason = "rejected by approver" });
            case EnrollmentStates.Expired:
                return Task.FromResult(new PollEnrollmentResponse { Status = EnrollmentStatus.Expired, Reason = "enrollment expired" });
            case EnrollmentStates.Claimed:
                return Task.FromResult(new PollEnrollmentResponse { Status = EnrollmentStatus.Claimed, WorkerId = e.WorkerId ?? "" });
        }

        // Approved: sinh credential và trả đúng một lần. TryClaim nguyên tử nên chỉ một lần poll thắng.
        var workerId = Hashing.NewId();
        if (!_enrollments.TryClaim(e.Id, workerId))
            return Task.FromResult(new PollEnrollmentResponse { Status = EnrollmentStatus.Claimed });

        var credential = Hashing.NewSecret();
        _workers.Register(workerId, e, Hashing.Sha256Hex(credential), e.DecidedBy ?? "unknown");
        _audit.Append("anonymous", "worker", "enrollment_claimed", e.Id, $"{{\"workerId\":\"{workerId}\"}}");
        _log.LogInformation("Enrollment {EnrollmentId} claimed; WorkerId {WorkerId} created ({Context})", e.Id, workerId, e.Context);
        return Task.FromResult(new PollEnrollmentResponse
        {
            Status = EnrollmentStatus.Approved,
            WorkerId = workerId,
            Credential = credential,
        });
    }

    public override async Task Connect(IAsyncStreamReader<WorkerMessage> requestStream,
        IServerStreamWriter<ControlMessage> responseStream, ServerCallContext context)
    {
        var worker = AuthenticateWorker(context);
        var workerId = worker.Id;

        if (!await requestStream.MoveNext(context.CancellationToken)) return;
        var first = requestStream.Current;
        if (first.PayloadCase != WorkerMessage.PayloadOneofCase.Hello)
            throw new RpcException(new Status(StatusCode.InvalidArgument, "The first message must be Hello."));
        var hello = first.Hello;

        // Thương lượng version: không hỗ trợ major của nhau thì từ chối rõ ràng, không hạ cấp ngầm.
        if (!hello.SupportedMajors.Contains(WorkerSession.ProtocolMajor) || first.ProtocolMajor != WorkerSession.ProtocolMajor)
        {
            var reason = $"Unsupported protocol major. Control Plane speaks {WorkerSession.ProtocolMajor}; " +
                         $"worker offered [{string.Join(",", hello.SupportedMajors)}].";
            _audit.Append(workerId, "security", "protocol_rejected", workerId, $"{{\"reason\":\"{reason}\"}}");
            _log.LogWarning("WorkerId {WorkerId} rejected: {Reason}", workerId, reason);
            await responseStream.WriteAsync(new ControlMessage
            {
                ProtocolMajor = WorkerSession.ProtocolMajor,
                MessageId = Hashing.NewId(),
                SentAtUnixMs = DateTimeOffset.UtcNow.ToUnixTimeMilliseconds(),
                HelloAck = new HelloAck { Accepted = false, NegotiatedMajor = 0, WorkerId = workerId, Reason = reason },
            });
            return;
        }

        var session = new WorkerSession(workerId, hello.Pid);
        _sessions.Register(session); // session cũ của Worker này (nếu có) bị đóng
        _workers.TouchSeen(workerId, hello.Pid);
        _audit.Append(workerId, "worker", "connected", workerId, $"{{\"pid\":{hello.Pid},\"sessionId\":\"{session.SessionId}\"}}");
        _log.LogInformation("WorkerId {WorkerId} connected (pid {Pid}, session {SessionId})", workerId, hello.Pid, session.SessionId);

        using var idle = CancellationTokenSource.CreateLinkedTokenSource(context.CancellationToken, session.Aborted);
        var timeout = TimeSpan.FromSeconds(Math.Max(1, _options.HeartbeatTimeoutSeconds));

        await session.SendAsync(new ControlMessage
        {
            HelloAck = new HelloAck { Accepted = true, NegotiatedMajor = WorkerSession.ProtocolMajor, WorkerId = workerId },
        }, context.CancellationToken);

        var pump = Task.Run(async () =>
        {
            try
            {
                await foreach (var message in session.Reader.ReadAllAsync(context.CancellationToken))
                    await responseStream.WriteAsync(message, context.CancellationToken);
            }
            catch (Exception ex) when (ex is OperationCanceledException or IOException or InvalidOperationException)
            {
                // kết nối đã đóng; vòng đọc bên dưới sẽ dọn dẹp
            }
        });

        try
        {
            await _coordinator.OnWorkerConnected(session, context.CancellationToken);
            idle.CancelAfter(timeout);
            while (await requestStream.MoveNext(idle.Token))
            {
                idle.CancelAfter(timeout);
                var message = requestStream.Current;
                switch (message.PayloadCase)
                {
                    case WorkerMessage.PayloadOneofCase.Heartbeat:
                        _workers.TouchSeen(workerId);
                        break;
                    case WorkerMessage.PayloadOneofCase.Capabilities:
                        _workers.TouchSeen(workerId);
                        _workers.SaveCapabilities(workerId, WorkerStore.CapabilitiesToJson(message.Capabilities));
                        break;
                    case WorkerMessage.PayloadOneofCase.Hello:
                        _log.LogWarning("WorkerId {WorkerId} sent a second Hello; ignored", workerId);
                        break;
                    case WorkerMessage.PayloadOneofCase.None:
                        break;
                    default:
                        _workers.TouchSeen(workerId);
                        await _coordinator.OnWorkerMessage(session, message, idle.Token);
                        break;
                }
            }
        }
        catch (OperationCanceledException)
        {
            if (session.Aborted.IsCancellationRequested)
                _log.LogInformation("WorkerId {WorkerId} session {SessionId} aborted (revoked or replaced)", workerId, session.SessionId);
            else if (!context.CancellationToken.IsCancellationRequested)
                _log.LogWarning("WorkerId {WorkerId} heartbeat timeout after {Seconds}s; dropping session", workerId, timeout.TotalSeconds);
        }
        catch (Exception ex) when (ex is IOException or RpcException)
        {
            _log.LogInformation("WorkerId {WorkerId} stream ended: {Message}", workerId, ex.Message);
        }
        finally
        {
            _sessions.Remove(session);
            await Task.WhenAny(pump, Task.Delay(TimeSpan.FromSeconds(2)));
            _audit.Append(workerId, "worker", "disconnected", workerId, $"{{\"sessionId\":\"{session.SessionId}\"}}");
            // Chỉ báo mất kết nối khi không còn session mới hơn thay thế.
            if (!_sessions.TryGet(workerId, out _))
                await _coordinator.OnWorkerDisconnected(session);
        }
    }

    private WorkerRecord AuthenticateWorker(ServerCallContext context)
    {
        var header = context.RequestHeaders.GetValue("authorization");
        const string prefix = "Bearer ";
        if (header is null || !header.StartsWith(prefix, StringComparison.OrdinalIgnoreCase))
            throw new RpcException(new Status(StatusCode.Unauthenticated, "Missing bearer credential."));
        var worker = _workers.FindByCredential(header[prefix.Length..].Trim());
        if (worker is null)
            throw new RpcException(new Status(StatusCode.Unauthenticated, "Unknown credential."));
        if (worker.Status != WorkerStatus.Active)
        {
            _audit.Append(worker.Id, "security", "revoked_worker_denied", worker.Id, null);
            _log.LogWarning("Revoked WorkerId {WorkerId} attempted to connect", worker.Id);
            throw new RpcException(new Status(StatusCode.PermissionDenied, "Worker credential has been revoked."));
        }
        return worker;
    }

    private static string? ContextName(WorkerContext c) => c switch
    {
        WorkerContext.Background => "background",
        WorkerContext.Interactive => "interactive",
        _ => null,
    };

    private static string? Blank(string s) => string.IsNullOrWhiteSpace(s) ? null : s;
}
