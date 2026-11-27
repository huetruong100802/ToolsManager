//! `toolbox-worker run`: kết nối, Hello, HelloAck, CapabilitySnapshot, heartbeat, backoff (plan §6.2).

use crate::actions::{ActionSet, LoadContext};
use crate::engine::Engine;
use crate::error::WorkerError;
use crate::identity::{self, Identity, WorkerCtx};
use crate::journal::Journal;
use crate::outbound::Outbound;
use crate::{handlers, net};
use std::path::PathBuf;
use std::time::Duration;
use tokio::sync::mpsc;
use tokio_stream::wrappers::ReceiverStream;
use tonic::{metadata::MetadataValue, Code, Request, Status};
use worker_protocol::v1::{
    control_message::Payload as Ctl, worker_gateway_client::WorkerGatewayClient, worker_message::Payload, CapabilitySnapshot,
    Heartbeat, Hello, HelloAck,
};

const HEARTBEAT_EVERY: Duration = Duration::from_secs(5);
const HELLO_ACK_TIMEOUT: Duration = Duration::from_secs(15);
/// Backoff khi mất kết nối: 1, 2, 4, 8 rồi 10 giây (tối đa).
const BACKOFF_STEPS_SECS: [u64; 5] = [1, 2, 4, 8, 10];

pub struct RunOptions {
    pub data_dir: PathBuf,
    pub actions_path: Option<PathBuf>,
    pub protocol_major: u32,
}

/// Lỗi một lần phiên: `Fatal` dừng Worker với mã thoát; `Transient` thì backoff và kết nối lại.
#[derive(Debug)]
pub enum SessionError {
    Fatal(WorkerError),
    Transient(String),
}

pub struct Backoff {
    step: usize,
}

impl Backoff {
    pub fn new() -> Self {
        Self { step: 0 }
    }
    pub fn next_delay(&mut self) -> Duration {
        let secs = BACKOFF_STEPS_SECS[self.step.min(BACKOFF_STEPS_SECS.len() - 1)];
        self.step += 1;
        Duration::from_secs(secs)
    }
    pub fn reset(&mut self) {
        self.step = 0;
    }
}

impl Default for Backoff {
    fn default() -> Self {
        Self::new()
    }
}

/// Unauthenticated (credential sai hoặc đã revoke) là cố định: exit 4, không retry.
pub fn classify_status(status: &Status) -> SessionError {
    match status.code() {
        Code::Unauthenticated | Code::PermissionDenied => {
            SessionError::Fatal(WorkerError::denied(format!("identity rejected by control plane: {}", status.message())))
        }
        code => SessionError::Transient(format!("{code:?}: {}", status.message())),
    }
}

/// HelloAck bị từ chối hoặc major không khớp: exit 3.
pub fn check_hello_ack(ack: &HelloAck, major: u32) -> Result<(), WorkerError> {
    if !ack.accepted {
        return Err(WorkerError::protocol(format!("hello rejected: {}", ack.reason)));
    }
    if ack.negotiated_major != major {
        return Err(WorkerError::protocol(format!(
            "control plane negotiated major {} but worker speaks {}",
            ack.negotiated_major, major
        )));
    }
    Ok(())
}

pub fn hostname() -> String {
    std::env::var("COMPUTERNAME")
        .or_else(|_| std::env::var("HOSTNAME"))
        .unwrap_or_else(|_| "unknown".to_string())
}

pub fn build_hello(ctx: WorkerCtx, major: u32) -> Hello {
    Hello {
        supported_majors: vec![major],
        worker_version: env!("CARGO_PKG_VERSION").to_string(),
        context: ctx.to_proto() as i32,
        hostname: hostname(),
        os: std::env::consts::OS.to_string(),
        arch: std::env::consts::ARCH.to_string(),
        pid: std::process::id(),
    }
}

pub async fn run(opts: RunOptions) -> Result<(), WorkerError> {
    let identity = Identity::load(&opts.data_dir)?
        .ok_or_else(|| WorkerError::config("not enrolled: run `toolbox-worker enroll` first"))?;
    net::validate_server_url(&identity.server)?;

    let load_ctx = LoadContext::detect(&opts.data_dir);
    let actions = ActionSet::load(opts.actions_path.as_deref(), &load_ctx)?;
    actions.ensure_roots()?;
    let capabilities = actions.snapshot(&load_ctx);
    let (journal, replayed) = Journal::open(&identity::journal_path(&opts.data_dir))
        .map_err(|e| WorkerError::config(format!("cannot open journal: {e}")))?;
    let engine = Engine::new(actions, journal, replayed);
    tracing::info!(
        worker_id = %identity.worker_id,
        context = identity.context.as_str(),
        actions = capabilities.actions.len(),
        pid = std::process::id(),
        "worker starting"
    );

    let shutdown = tokio::signal::ctrl_c();
    tokio::pin!(shutdown);
    let mut backoff = Backoff::new();
    loop {
        let outcome = tokio::select! {
            _ = &mut shutdown => {
                tracing::info!("shutdown requested");
                return Ok(());
            }
            r = session_once(&identity, &opts, &capabilities, &engine, &mut backoff) => r,
        };
        engine.detach().await; // job tiếp tục chạy; event vào buffer cho tới khi kết nối lại + reconcile
        match outcome {
            SessionError::Fatal(e) => return Err(e),
            SessionError::Transient(why) => {
                let delay = backoff.next_delay();
                // Process con (P7) tiếp tục chạy trong lúc mất kết nối; chỉ phiên gRPC được dựng lại.
                tracing::warn!(reason = %why, retry_in_secs = delay.as_secs(), "disconnected from control plane");
                tokio::select! {
                    _ = &mut shutdown => return Ok(()),
                    _ = tokio::time::sleep(delay) => {}
                }
            }
        }
    }
}

/// Một phiên kết nối. Không bao giờ trả `Ok`: phiên chỉ kết thúc bằng lỗi (tạm thời hoặc cố định).
async fn session_once(
    identity: &Identity,
    opts: &RunOptions,
    capabilities: &CapabilitySnapshot,
    engine: &Engine,
    backoff: &mut Backoff,
) -> SessionError {
    let channel = match net::connect(&identity.server).await {
        Ok(c) => c,
        Err(e) => return SessionError::Transient(format!("connect failed: {e}")),
    };
    let mut client = WorkerGatewayClient::new(channel);

    let (tx, rx) = mpsc::channel(256);
    let out = Outbound::new(tx, opts.protocol_major);
    // Hello phải là message đầu tiên: đưa vào kênh trước khi mở call.
    if out.send(Payload::Hello(build_hello(identity.context, opts.protocol_major))).await.is_err() {
        return SessionError::Transient("outbound channel closed".into());
    }

    let mut request = Request::new(ReceiverStream::new(rx));
    match MetadataValue::try_from(format!("Bearer {}", identity.credential)) {
        Ok(mut v) => {
            v.set_sensitive(true);
            request.metadata_mut().insert("authorization", v);
        }
        Err(_) => return SessionError::Fatal(WorkerError::config("credential in identity.json is not a valid header value")),
    }

    let response = match client.connect(request).await {
        Ok(r) => r,
        Err(status) => return classify_status(&status),
    };
    let mut inbound = response.into_inner();

    let first = match tokio::time::timeout(HELLO_ACK_TIMEOUT, inbound.message()).await {
        Err(_) => return SessionError::Transient("timed out waiting for HelloAck".into()),
        Ok(Err(status)) => return classify_status(&status),
        Ok(Ok(None)) => return SessionError::Transient("stream closed before HelloAck".into()),
        Ok(Ok(Some(m))) => m,
    };
    let ack = match first.payload {
        Some(Ctl::HelloAck(ack)) => ack,
        _ => return SessionError::Transient("first control message was not HelloAck".into()),
    };
    if let Err(e) = check_hello_ack(&ack, opts.protocol_major) {
        return SessionError::Fatal(e);
    }
    if !ack.worker_id.is_empty() && ack.worker_id != identity.worker_id {
        tracing::warn!(expected = %identity.worker_id, got = %ack.worker_id, "HelloAck worker_id differs from identity");
    }
    backoff.reset();
    tracing::info!(major = ack.negotiated_major, "connected to control plane");

    if out.send(Payload::Capabilities(capabilities.clone())).await.is_err() {
        return SessionError::Transient("outbound channel closed".into());
    }
    // Từ đây event live đi qua kết nối này; event cũ chỉ phát lại khi Control Plane gửi ReconcileRequest.
    engine.attach(out.clone()).await;

    let mut heartbeat = tokio::time::interval(HEARTBEAT_EVERY);
    heartbeat.set_missed_tick_behavior(tokio::time::MissedTickBehavior::Delay);
    heartbeat.tick().await; // tick đầu trả ngay; heartbeat đầu tiên sau 5 s
    loop {
        tokio::select! {
            msg = inbound.message() => match msg {
                Ok(Some(m)) => {
                    handlers::handle(engine, m).await;
                }
                Ok(None) => return SessionError::Transient("control plane closed the stream".into()),
                Err(status) => return classify_status(&status),
            },
            _ = heartbeat.tick() => {
                let hb = Heartbeat { running_jobs: engine.running().await, rss_bytes: rss_bytes() };
                if out.send(Payload::Heartbeat(hb)).await.is_err() {
                    return SessionError::Transient("outbound channel closed".into());
                }
            }
        }
    }
}

#[cfg(windows)]
fn rss_bytes() -> u64 {
    use windows_sys::Win32::System::ProcessStatus::{GetProcessMemoryInfo, PROCESS_MEMORY_COUNTERS};
    use windows_sys::Win32::System::Threading::GetCurrentProcess;
    // SAFETY: struct zero-init với `cb` đúng kích thước; pseudo-handle của process hiện tại luôn hợp lệ.
    unsafe {
        let mut pmc: PROCESS_MEMORY_COUNTERS = std::mem::zeroed();
        pmc.cb = std::mem::size_of::<PROCESS_MEMORY_COUNTERS>() as u32;
        if GetProcessMemoryInfo(GetCurrentProcess(), &mut pmc, pmc.cb) != 0 {
            pmc.WorkingSetSize as u64
        } else {
            0
        }
    }
}

#[cfg(not(windows))]
fn rss_bytes() -> u64 {
    0
}

#[cfg(test)]
mod tests {
    use super::*;

    #[test]
    fn backoff_is_1_2_4_8_then_capped_at_10_and_resets() {
        let mut b = Backoff::new();
        let secs: Vec<u64> = (0..7).map(|_| b.next_delay().as_secs()).collect();
        assert_eq!(secs, vec![1, 2, 4, 8, 10, 10, 10]);
        b.reset();
        assert_eq!(b.next_delay().as_secs(), 1);
    }

    #[test]
    fn unauthenticated_is_fatal_exit_4_others_are_transient() {
        match classify_status(&Status::unauthenticated("revoked")) {
            SessionError::Fatal(e) => assert_eq!(e.code, crate::error::EXIT_DENIED),
            other => panic!("unexpected {other:?}"),
        }
        assert!(matches!(classify_status(&Status::unavailable("down")), SessionError::Transient(_)));
        assert!(matches!(classify_status(&Status::invalid_argument("x")), SessionError::Transient(_)));
    }

    #[test]
    fn rejected_or_mismatched_hello_ack_is_exit_3() {
        let rejected = HelloAck { accepted: false, negotiated_major: 0, worker_id: String::new(), reason: "incompatible protocol".into() };
        assert_eq!(check_hello_ack(&rejected, 1).unwrap_err().code, crate::error::EXIT_PROTOCOL);
        let mismatch = HelloAck { accepted: true, negotiated_major: 2, worker_id: "w".into(), reason: String::new() };
        assert_eq!(check_hello_ack(&mismatch, 1).unwrap_err().code, crate::error::EXIT_PROTOCOL);
        let ok = HelloAck { accepted: true, negotiated_major: 1, worker_id: "w".into(), reason: String::new() };
        assert!(check_hello_ack(&ok, 1).is_ok());
    }

    #[test]
    fn hello_carries_own_pid_and_supported_major() {
        let h = build_hello(WorkerCtx::Background, 7);
        assert_eq!(h.pid, std::process::id());
        assert_eq!(h.supported_majors, vec![7]);
        assert_eq!(h.context, worker_protocol::v1::WorkerContext::Background as i32);
    }

    #[test]
    fn rss_is_reported_on_windows() {
        if cfg!(windows) {
            assert!(rss_bytes() > 0);
        }
    }
}
