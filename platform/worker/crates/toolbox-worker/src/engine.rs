//! Engine thực thi job (plan §6.4): một task tokio cho mỗi job, trạng thái chung `Arc<Mutex<Table>>`.
//!
//! Job sống lâu hơn kết nối: lúc mất kết nối, event chỉ vào buffer RAM (tối đa 4 MiB/job); khi nhận
//! `ReconcileRequest` thì trả `ReconcileResponse`, replay event `seq > cursor`, rồi gửi `JobResult` đã terminal.

use crate::actions::ActionSet;
use crate::expand::{expand, resolve, Expanded, Rejection};
use crate::jobobject::JobObject;
use crate::journal::{Journal, Record, Replayed};
use crate::outbound::{now_ms, Outbound};
use std::collections::{HashMap, VecDeque};
use std::ffi::OsString;
use std::process::Stdio;
use std::sync::atomic::{AtomicBool, Ordering};
use std::sync::Arc;
use std::time::Duration;
use tokio::io::{AsyncRead, AsyncReadExt};
use tokio::process::Command;
use tokio::sync::{mpsc, Mutex};
use worker_protocol::v1::{
    worker_message::Payload, CancelAck, CancelJob, CancelOutcome, EventKind, ExecutionEvent, JobAccepted, JobDispatch,
    JobRejected, JobResult, JobState, JobStatus, ReconcileRequest, ReconcileResponse, RejectReason,
};

pub const MAX_CONCURRENT_JOBS: usize = 4;
const CHUNK: usize = 16 * 1024;
pub const EVENT_BUFFER_LIMIT: usize = 4 * 1024 * 1024;
const EVENT_OVERHEAD: usize = 64;
#[cfg(windows)]
const CREATE_NO_WINDOW: u32 = 0x0800_0000;

#[derive(Clone)]
pub struct Engine {
    inner: Arc<Inner>,
}

struct Inner {
    actions: ActionSet,
    journal: Journal,
    table: Mutex<Table>,
}

struct Table {
    jobs: HashMap<String, Job>,
    conn: Option<Outbound>,
}

impl Table {
    /// Gửi nếu đang có kết nối; lỗi gửi nghĩa là stream đã đóng nên bỏ kết nối (event vẫn nằm trong buffer).
    async fn send(&mut self, p: Payload) {
        if let Some(o) = self.conn.clone() {
            if o.send(p).await.is_err() {
                self.conn = None;
            }
        }
    }

    fn live_count(&self) -> usize {
        self.jobs.values().filter(|j| j.result.is_none()).count()
    }
}

struct Job {
    state: JobState,
    accepted_at: i64,
    started_at: i64,
    next_seq: u64,
    events: VecDeque<ExecutionEvent>,
    buf_bytes: usize,
    incomplete: bool,
    stdout: u64,
    stderr: u64,
    truncated: bool,
    result: Option<JobResult>,
    cancel: Option<mpsc::UnboundedSender<()>>,
}

impl Job {
    fn live(cancel: mpsc::UnboundedSender<()>) -> Job {
        Job {
            state: JobState::Accepted,
            accepted_at: now_ms(),
            started_at: 0,
            next_seq: 0,
            events: VecDeque::new(),
            buf_bytes: 0,
            incomplete: false,
            stdout: 0,
            stderr: 0,
            truncated: false,
            result: None,
            cancel: Some(cancel),
        }
    }

    /// Job đã terminal từ lần chạy trước (journal): không còn event trong RAM.
    fn from_replay(id: &str, r: &Replayed) -> Job {
        let t = r.terminal.as_ref().expect("replayed jobs are terminal after LOST marking");
        let result = JobResult {
            job_id: id.to_string(),
            state: t.state as i32,
            exit_code: t.exit,
            started_at_unix_ms: r.accepted_at,
            ended_at_unix_ms: t.at,
            last_seq: t.last_seq,
            stdout_bytes: t.stdout,
            stderr_bytes: t.stderr,
            truncated: t.truncated,
            output_incomplete: true,
            detail: t.detail.clone(),
        };
        Job {
            state: t.state,
            accepted_at: r.accepted_at,
            started_at: r.accepted_at,
            next_seq: t.last_seq,
            events: VecDeque::new(),
            buf_bytes: 0,
            incomplete: true,
            stdout: t.stdout,
            stderr: t.stderr,
            truncated: t.truncated,
            result: Some(result),
            cancel: None,
        }
    }

    /// Thêm event vào buffer; vượt giới hạn thì bỏ event cũ nhất và đánh dấu `output_incomplete`.
    fn push(&mut self, ev: ExecutionEvent) {
        self.buf_bytes += ev.data.len() + EVENT_OVERHEAD;
        self.events.push_back(ev);
        while self.buf_bytes > EVENT_BUFFER_LIMIT && self.events.len() > 1 {
            if let Some(old) = self.events.pop_front() {
                self.buf_bytes -= old.data.len() + EVENT_OVERHEAD;
                self.incomplete = true;
            }
        }
    }
}

struct Plan {
    job_id: String,
    ex: Expanded,
    env: Vec<(OsString, OsString)>,
    timeout: Duration,
    max_output: u64,
}

impl Engine {
    pub fn new(actions: ActionSet, journal: Journal, replayed: HashMap<String, Replayed>) -> Engine {
        let jobs = replayed.iter().map(|(id, r)| (id.clone(), Job::from_replay(id, r))).collect();
        Engine { inner: Arc::new(Inner { actions, journal, table: Mutex::new(Table { jobs, conn: None }) }) }
    }

    /// Gắn kết nối mới (sau HelloAck + Capabilities). Event đã buffer chỉ được phát lại khi có `ReconcileRequest`.
    pub async fn attach(&self, out: Outbound) {
        self.inner.table.lock().await.conn = Some(out);
    }

    pub async fn detach(&self) {
        self.inner.table.lock().await.conn = None;
    }

    pub async fn running(&self) -> u32 {
        self.inner.table.lock().await.live_count() as u32
    }

    pub async fn dispatch(&self, d: JobDispatch) {
        let job_id = d.job_id.clone();
        let (plan, cancel_rx) = {
            let mut t = self.inner.table.lock().await;
            if let Some(job) = t.jobs.get(&job_id) {
                tracing::info!(job_id = %job_id, "duplicate dispatch ignored");
                let (state, result) = (job.state, job.result.clone());
                t.send(Payload::JobAccepted(JobAccepted {
                    job_id: job_id.clone(),
                    duplicate: true,
                    current_state: state as i32,
                }))
                .await;
                if let Some(r) = result {
                    t.send(Payload::Result(r)).await;
                }
                return;
            }
            let plan = match self.admit(&d, &t) {
                Ok(p) => p,
                Err(rej) => {
                    tracing::warn!(job_id = %job_id, reason = ?rej.reason, detail = %rej.detail, "dispatch rejected");
                    t.send(Payload::JobRejected(JobRejected {
                        job_id: job_id.clone(),
                        reason: rej.reason as i32,
                        detail: rej.detail,
                    }))
                    .await;
                    return;
                }
            };
            let (tx, rx) = mpsc::unbounded_channel();
            t.jobs.insert(job_id.clone(), Job::live(tx));
            (plan, rx)
        };

        let rec = Record::Accepted {
            job: job_id.clone(),
            idem: d.idempotency_key.clone(),
            action: d.action_id.clone(),
            ver: d.action_version,
            at: now_ms(),
        };
        if let Err(e) = self.inner.journal.append(&rec).await {
            tracing::error!(job_id = %job_id, error = %e, "journal write failed; rejecting job");
            let mut t = self.inner.table.lock().await;
            t.jobs.remove(&job_id);
            t.send(Payload::JobRejected(JobRejected {
                job_id,
                reason: RejectReason::Internal as i32,
                detail: format!("journal unavailable: {e}"),
            }))
            .await;
            return;
        }
        self.inner
            .send(Payload::JobAccepted(JobAccepted {
                job_id: job_id.clone(),
                duplicate: false,
                current_state: JobState::Accepted as i32,
            }))
            .await;
        tokio::spawn(run_job(self.inner.clone(), plan, cancel_rx));
    }

    fn admit(&self, d: &JobDispatch, t: &Table) -> Result<Plan, Rejection> {
        let rej = |reason, detail: &str| Rejection { reason, detail: detail.to_string() };
        if d.job_id.is_empty() {
            return Err(rej(RejectReason::InvalidParams, "empty job_id"));
        }
        if d.expires_at_unix_ms > 0 && now_ms() > d.expires_at_unix_ms {
            return Err(rej(RejectReason::Expired, "dispatch expired before the worker accepted it"));
        }
        let def = resolve(&self.inner.actions, &d.action_id, d.action_version)?;
        let ex = expand(&self.inner.actions, def, &d.params)?;
        if t.live_count() >= MAX_CONCURRENT_JOBS {
            return Err(rej(RejectReason::Capacity, "worker is at its concurrent job limit"));
        }
        let max_t = u64::from(def.max_timeout_seconds);
        let secs = if d.timeout_seconds == 0 { max_t } else { u64::from(d.timeout_seconds).min(max_t) };
        let max_output =
            if d.max_output_bytes == 0 { def.max_output_bytes } else { d.max_output_bytes.min(def.max_output_bytes) };
        let mut env: Vec<(OsString, OsString)> = self
            .inner
            .actions
            .env_allow
            .iter()
            .filter_map(|k| std::env::var_os(k).map(|v| (OsString::from(k), v)))
            .collect();
        env.push((OsString::from("TOOLBOX_JOB_ID"), OsString::from(&d.job_id)));
        Ok(Plan { job_id: d.job_id.clone(), ex, env, timeout: Duration::from_secs(secs), max_output })
    }

    /// Huỷ job. `TERMINATED`/`FAILED_TO_STOP` do task của job gửi (để `CancelAck` luôn đến trước `JobResult`).
    pub async fn cancel(&self, c: CancelJob) {
        let sender = {
            let t = self.inner.table.lock().await;
            match t.jobs.get(&c.job_id) {
                None => Err(CancelOutcome::NotFound),
                Some(j) if j.result.is_some() => Err(CancelOutcome::AlreadyExited),
                Some(j) => j.cancel.clone().ok_or(CancelOutcome::AlreadyExited),
            }
        };
        let outcome = match sender {
            Err(o) => o,
            Ok(tx) => {
                tracing::info!(job_id = %c.job_id, reason = %c.reason, "cancel requested");
                if tx.send(()).is_ok() {
                    return;
                }
                CancelOutcome::AlreadyExited
            }
        };
        self.inner.send_cancel_ack(&c.job_id, outcome, "").await;
    }

    pub async fn reconcile(&self, r: ReconcileRequest) {
        let mut t = self.inner.table.lock().await;
        let statuses = r
            .jobs
            .iter()
            .map(|c| match t.jobs.get(&c.job_id) {
                Some(j) => JobStatus { job_id: c.job_id.clone(), known: true, state: j.state as i32, last_seq: j.next_seq },
                None => JobStatus { job_id: c.job_id.clone(), known: false, state: 0, last_seq: 0 },
            })
            .collect();
        t.send(Payload::Reconcile(ReconcileResponse { jobs: statuses })).await;

        let mut replay = Vec::new();
        let mut results = Vec::new();
        for c in &r.jobs {
            if let Some(j) = t.jobs.get(&c.job_id) {
                replay.extend(j.events.iter().filter(|e| e.seq > c.last_seq).cloned().map(Payload::Event));
                if let Some(res) = &j.result {
                    results.push(Payload::Result(res.clone()));
                }
            }
        }
        for p in replay.into_iter().chain(results) {
            t.send(p).await;
        }
    }
}

impl Inner {
    async fn send(&self, p: Payload) {
        self.table.lock().await.send(p).await;
    }

    async fn send_cancel_ack(&self, job_id: &str, outcome: CancelOutcome, detail: &str) {
        self.send(Payload::CancelAck(CancelAck { job_id: job_id.to_string(), outcome: outcome as i32, detail: detail.into() }))
            .await;
    }

    async fn emit(&self, job_id: &str, kind: EventKind, data: Vec<u8>, pid: u32) {
        let mut t = self.table.lock().await;
        let Some(job) = t.jobs.get_mut(job_id) else { return };
        job.next_seq += 1;
        match kind {
            EventKind::Stdout => job.stdout += data.len() as u64,
            EventKind::Stderr => job.stderr += data.len() as u64,
            EventKind::Truncated => job.truncated = true,
            _ => {}
        }
        let ev = ExecutionEvent { job_id: job_id.to_string(), seq: job.next_seq, kind: kind as i32, at_unix_ms: now_ms(), data, pid };
        job.push(ev.clone());
        t.send(Payload::Event(ev)).await;
    }

    async fn mark_running(&self, job_id: &str, pid: u32) {
        if let Err(e) = self.journal.append(&Record::Running { job: job_id.to_string(), pid, at: now_ms() }).await {
            tracing::error!(job_id = %job_id, error = %e, "journal write failed (running)");
        }
        if let Some(j) = self.table.lock().await.jobs.get_mut(job_id) {
            j.state = JobState::Running;
            j.started_at = now_ms();
        }
    }

    /// Kết thúc job: journal `terminal` (fsync) rồi mới gửi `JobResult`.
    async fn finish(&self, job_id: &str, state: JobState, exit: Option<i32>, detail: String) {
        let (last_seq, stdout, stderr, truncated, incomplete, started) = {
            let t = self.table.lock().await;
            match t.jobs.get(job_id) {
                Some(j) => (j.next_seq, j.stdout, j.stderr, j.truncated, j.incomplete, j.started_at.max(j.accepted_at)),
                None => return,
            }
        };
        let ended = now_ms();
        let rec = Record::Terminal {
            job: job_id.to_string(),
            state: crate::journal::state_name(state).into(),
            exit,
            last_seq,
            stdout,
            stderr,
            truncated,
            detail: detail.clone(),
            at: ended,
        };
        if let Err(e) = self.journal.append(&rec).await {
            tracing::error!(job_id = %job_id, error = %e, "journal write failed (terminal)");
        }
        let mut t = self.table.lock().await;
        let Some(j) = t.jobs.get_mut(job_id) else { return };
        j.state = state;
        j.cancel = None;
        let result = JobResult {
            job_id: job_id.to_string(),
            state: state as i32,
            exit_code: exit,
            started_at_unix_ms: started,
            ended_at_unix_ms: ended,
            last_seq,
            stdout_bytes: stdout,
            stderr_bytes: stderr,
            truncated,
            output_incomplete: incomplete,
            detail,
        };
        j.result = Some(result.clone());
        tracing::info!(job_id = %job_id, state = ?state, exit = ?exit, "job finished");
        t.send(Payload::Result(result)).await;
    }
}

/// Giới hạn tổng byte output của một job (cả stdout và stderr).
struct Budget {
    limit: u64,
    used: std::sync::Mutex<u64>,
    truncated: AtomicBool,
}

impl Budget {
    /// Số byte (≤ `n`) còn được phép chuyển tiếp; cộng vào `used`.
    fn reserve(&self, n: u64) -> u64 {
        let mut used = self.used.lock().unwrap_or_else(|e| e.into_inner());
        let granted = n.min(self.limit.saturating_sub(*used));
        *used += granted;
        granted
    }
}

async fn pump<R: AsyncRead + Unpin>(inner: Arc<Inner>, job_id: String, mut r: R, kind: EventKind, budget: Arc<Budget>, pid: u32) {
    let mut buf = vec![0u8; CHUNK];
    loop {
        let n = match r.read(&mut buf).await {
            Ok(0) | Err(_) => break,
            Ok(n) => n,
        };
        let allowed = budget.reserve(n as u64) as usize;
        if allowed > 0 {
            inner.emit(&job_id, kind, buf[..allowed].to_vec(), pid).await;
        }
        // Vượt giới hạn: đúng một event TRUNCATED, vẫn đọc cạn pipe để process con không bị treo.
        if allowed < n && !budget.truncated.swap(true, Ordering::SeqCst) {
            inner.emit(&job_id, EventKind::Truncated, Vec::new(), pid).await;
        }
    }
}

#[cfg(windows)]
fn raw_handle(child: &tokio::process::Child) -> Option<*mut std::ffi::c_void> {
    child.raw_handle()
}

#[cfg(not(windows))]
fn raw_handle(_child: &tokio::process::Child) -> Option<*mut std::ffi::c_void> {
    None
}

async fn run_job(inner: Arc<Inner>, plan: Plan, mut cancel_rx: mpsc::UnboundedReceiver<()>) {
    run_inner(&inner, &plan, &mut cancel_rx).await;
    // Cancel đến muộn (job đã xong hoặc không bao giờ chạy): trả lời ALREADY_EXITED để không ai chờ vô hạn.
    cancel_rx.close();
    while cancel_rx.try_recv().is_ok() {
        inner.send_cancel_ack(&plan.job_id, CancelOutcome::AlreadyExited, "job already finished").await;
    }
}

enum End {
    Exited(std::io::Result<std::process::ExitStatus>),
    TimedOut,
    Cancelled,
}

async fn run_inner(inner: &Arc<Inner>, plan: &Plan, cancel_rx: &mut mpsc::UnboundedReceiver<()>) {
    let job_id = plan.job_id.as_str();
    let mut cmd = Command::new(&plan.ex.exe);
    cmd.args(&plan.ex.args)
        .current_dir(&plan.ex.cwd)
        .env_clear()
        .envs(plan.env.iter().map(|(k, v)| (k, v)))
        .stdin(Stdio::null())
        .stdout(Stdio::piped())
        .stderr(Stdio::piped());
    #[cfg(windows)]
    cmd.creation_flags(CREATE_NO_WINDOW);

    let mut child = match cmd.spawn() {
        Ok(c) => c,
        Err(e) => {
            tracing::error!(job_id = %job_id, error = %e, "spawn failed");
            inner.finish(job_id, JobState::Failed, None, format!("spawn failed: {e}")).await;
            return;
        }
    };
    let pid = child.id().unwrap_or(0);

    let jobobj = match JobObject::new().and_then(|j| {
        let h = raw_handle(&child).ok_or_else(|| std::io::Error::other("no process handle"))?;
        j.assign(h)?;
        Ok(j)
    }) {
        Ok(j) => j,
        Err(e) => {
            // Không thể bảo đảm giết cả cây thì không chạy tiếp.
            let _ = child.start_kill();
            let _ = child.wait().await;
            tracing::error!(job_id = %job_id, error = %e, "job object setup failed");
            inner.finish(job_id, JobState::Failed, None, format!("cannot contain process in a job object: {e}")).await;
            return;
        }
    };

    inner.mark_running(job_id, pid).await;
    inner.emit(job_id, EventKind::Started, Vec::new(), pid).await;

    let budget = Arc::new(Budget { limit: plan.max_output, used: std::sync::Mutex::new(0), truncated: AtomicBool::new(false) });
    let mut pumps = Vec::new();
    if let Some(so) = child.stdout.take() {
        pumps.push(tokio::spawn(pump(inner.clone(), job_id.to_string(), so, EventKind::Stdout, budget.clone(), pid)));
    }
    if let Some(se) = child.stderr.take() {
        pumps.push(tokio::spawn(pump(inner.clone(), job_id.to_string(), se, EventKind::Stderr, budget.clone(), pid)));
    }

    let sleep = tokio::time::sleep(plan.timeout);
    tokio::pin!(sleep);
    let mut cancel_open = true;
    let end = loop {
        tokio::select! {
            r = child.wait() => break End::Exited(r),
            _ = &mut sleep => {
                tracing::warn!(job_id = %job_id, "job timed out; terminating process tree");
                if jobobj.terminate().is_err() {
                    let _ = child.start_kill();
                }
                break End::TimedOut;
            }
            req = cancel_rx.recv(), if cancel_open => match req {
                None => cancel_open = false,
                Some(()) => {
                    if let Ok(Some(st)) = child.try_wait() {
                        inner.send_cancel_ack(job_id, CancelOutcome::AlreadyExited, "process had already exited").await;
                        break End::Exited(Ok(st));
                    }
                    match jobobj.terminate() {
                        Ok(()) => {
                            inner.send_cancel_ack(job_id, CancelOutcome::Terminated, "").await;
                            break End::Cancelled;
                        }
                        Err(e) => {
                            tracing::error!(job_id = %job_id, error = %e, "cannot terminate job");
                            inner.send_cancel_ack(job_id, CancelOutcome::FailedToStop, &e.to_string()).await;
                        }
                    }
                }
            },
        }
    };

    let killed = matches!(end, End::TimedOut | End::Cancelled);
    if killed {
        let _ = tokio::time::timeout(Duration::from_secs(5), child.wait()).await;
    }
    // Chờ pipe đóng; process con còn sót giữ pipe thì giết cả job rồi chờ thêm một nhịp.
    if !wait_pumps(&mut pumps, if killed { 3 } else { 2 }).await {
        let _ = jobobj.terminate();
        if !wait_pumps(&mut pumps, 2).await {
            for p in &pumps {
                p.abort();
            }
        }
    }

    let timeout_secs = plan.timeout.as_secs();
    let (state, exit, detail) = match end {
        End::Exited(Ok(st)) if st.success() => (JobState::Succeeded, st.code(), String::new()),
        End::Exited(Ok(st)) => (JobState::Failed, st.code(), String::new()),
        End::Exited(Err(e)) => (JobState::Failed, None, format!("wait failed: {e}")),
        End::TimedOut => (JobState::TimedOut, None, format!("timed out after {timeout_secs}s")),
        End::Cancelled => (JobState::Cancelled, None, "cancelled by control plane".to_string()),
    };
    inner.finish(job_id, state, exit, detail).await;
    drop(jobobj); // KILL_ON_JOB_CLOSE: dọn mọi process còn sót
}

async fn wait_pumps(pumps: &mut Vec<tokio::task::JoinHandle<()>>, secs: u64) -> bool {
    tokio::time::timeout(Duration::from_secs(secs), join_all(pumps)).await.is_ok()
}

/// Chờ mọi pump xong (pump nào xong thì bỏ khỏi danh sách; huỷ giữa chừng vì timeout vẫn giữ lại phần chưa xong).
async fn join_all(pumps: &mut Vec<tokio::task::JoinHandle<()>>) {
    while let Some(p) = pumps.last_mut() {
        let _ = p.await;
        pumps.pop();
    }
}

#[cfg(test)]
mod unit_tests {
    use super::*;

    #[test]
    fn budget_grants_up_to_limit_across_calls() {
        let b = Budget { limit: 10, used: std::sync::Mutex::new(0), truncated: AtomicBool::new(false) };
        assert_eq!(b.reserve(6), 6);
        assert_eq!(b.reserve(6), 4);
        assert_eq!(b.reserve(6), 0);
    }

    #[test]
    fn event_buffer_drops_oldest_and_flags_incomplete() {
        let (tx, _rx) = mpsc::unbounded_channel();
        let mut j = Job::live(tx);
        let big = vec![0u8; 1024 * 1024];
        for seq in 1..=6u64 {
            j.push(ExecutionEvent { job_id: "j".into(), seq, kind: EventKind::Stdout as i32, at_unix_ms: 0, data: big.clone(), pid: 0 });
        }
        assert!(j.incomplete);
        assert!(j.buf_bytes <= EVENT_BUFFER_LIMIT);
        assert_eq!(j.events.back().unwrap().seq, 6);
        assert!(j.events.front().unwrap().seq > 1, "oldest events must be dropped first");
    }

    #[test]
    fn small_buffer_stays_complete() {
        let (tx, _rx) = mpsc::unbounded_channel();
        let mut j = Job::live(tx);
        j.push(ExecutionEvent { job_id: "j".into(), seq: 1, kind: EventKind::Stdout as i32, at_unix_ms: 0, data: vec![1; 10], pid: 0 });
        assert!(!j.incomplete);
        assert_eq!(j.events.len(), 1);
    }
}
