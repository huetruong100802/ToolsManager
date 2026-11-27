//! Test engine với process thật của Windows (`cmd.exe`, `ping.exe`); không phụ thuộc `toolbox-probe`.

use crate::actions::{ActionDef, ActionSet, ParamDef, ParamKind};
use crate::engine::Engine;
use crate::journal::{Journal, Record};
use crate::outbound::Outbound;
use std::path::PathBuf;
use std::time::Duration;
use tokio::sync::mpsc;
use worker_protocol::v1::{
    worker_message::Payload, CancelJob, CancelOutcome, EventKind, JobCursor, JobDispatch, JobResult, JobState, Param,
    ReconcileRequest, RejectReason, RiskClass, WorkerMessage,
};

const CMD: &str = "C:\\Windows\\System32\\cmd.exe";
const PING: &str = "C:\\Windows\\System32\\ping.exe";

struct H {
    engine: Engine,
    rx: mpsc::Receiver<WorkerMessage>,
    root: PathBuf,
    journal: PathBuf,
}

fn int_param(name: &str, min: i64, max: i64) -> ParamDef {
    ParamDef { name: name.into(), kind: ParamKind::Int, required: true, min: Some(min), max: Some(max), flag: None, pattern: None, max_len: None }
}

fn action(id: &str, exe: &str, args: &[&str], params: Vec<ParamDef>, max_timeout: u32, max_out: u64) -> ActionDef {
    ActionDef {
        id: id.into(),
        version: 1,
        risk: RiskClass::Read,
        exe: PathBuf::from(exe),
        args: args.iter().map(|s| s.to_string()).collect(),
        cwd: None,
        max_timeout_seconds: max_timeout,
        max_output_bytes: max_out,
        params,
    }
}

fn action_set(root: &PathBuf) -> ActionSet {
    let file = ParamDef { name: "file".into(), kind: ParamKind::Path, required: true, min: None, max: None, flag: None, pattern: None, max_len: None };
    ActionSet {
        roots: vec![root.clone()],
        env_allow: vec!["PATH".into(), "SYSTEMROOT".into(), "TEMP".into(), "TMP".into()],
        actions: vec![
            action("t.echo", CMD, &["/c", "echo", "hello"], vec![], 30, 1 << 20),
            action("t.exit", CMD, &["/c", "exit", "{code}"], vec![int_param("code", 0, 255)], 30, 1 << 20),
            action("t.ping", PING, &["-n", "{n}", "127.0.0.1"], vec![int_param("n", 1, 120)], 120, 1 << 20),
            action("t.type", CMD, &["/c", "type", "{file}"], vec![file], 30, 1 << 20),
        ],
    }
}

fn temp_dir(tag: &str) -> PathBuf {
    let d = std::env::temp_dir().join(format!("tbx-engine-{tag}-{}", uuid::Uuid::new_v4().simple()));
    std::fs::create_dir_all(&d).unwrap();
    d
}

async fn setup(tag: &str) -> H {
    let root = temp_dir(tag);
    let journal = root.join("journal.jsonl");
    let (j, replayed) = Journal::open(&journal).unwrap();
    let engine = Engine::new(action_set(&root), j, replayed);
    let (tx, rx) = mpsc::channel(4096);
    engine.attach(Outbound::new(tx, 1)).await;
    H { engine, rx, root, journal }
}

async fn reattach(engine: &Engine) -> mpsc::Receiver<WorkerMessage> {
    let (tx, rx) = mpsc::channel(4096);
    engine.attach(Outbound::new(tx, 1)).await;
    rx
}

fn dispatch(id: &str, action: &str, params: &[(&str, &str)]) -> JobDispatch {
    JobDispatch {
        job_id: id.into(),
        idempotency_key: format!("idem-{id}"),
        action_id: action.into(),
        action_version: 1,
        params: params.iter().map(|(n, v)| Param { name: (*n).into(), value: (*v).into() }).collect(),
        timeout_seconds: 20,
        expires_at_unix_ms: 0,
        max_output_bytes: 0,
        ..Default::default()
    }
}

async fn next(rx: &mut mpsc::Receiver<WorkerMessage>) -> Payload {
    tokio::time::timeout(Duration::from_secs(20), rx.recv())
        .await
        .expect("timed out waiting for a worker message")
        .expect("channel closed")
        .payload
        .expect("payload")
}

/// Đọc cho tới JobResult của `job`, trả mọi payload đã gặp (gồm cả result).
async fn until_result(rx: &mut mpsc::Receiver<WorkerMessage>, job: &str) -> Vec<Payload> {
    let mut all = Vec::new();
    loop {
        let p = next(rx).await;
        let done = matches!(&p, Payload::Result(r) if r.job_id == job);
        all.push(p);
        if done {
            return all;
        }
    }
}

fn result_of(msgs: &[Payload]) -> &JobResult {
    msgs.iter()
        .find_map(|p| if let Payload::Result(r) = p { Some(r) } else { None })
        .expect("no result")
}

fn stdout_text(msgs: &[Payload]) -> String {
    let mut s = Vec::new();
    for p in msgs {
        if let Payload::Event(e) = p {
            if e.kind == EventKind::Stdout as i32 {
                s.extend_from_slice(&e.data);
            }
        }
    }
    String::from_utf8_lossy(&s).to_string()
}

fn journal_text(h: &H) -> String {
    std::fs::read_to_string(&h.journal).unwrap_or_default()
}

#[tokio::test]
async fn successful_job_streams_started_stdout_then_result_and_is_journaled() {
    let mut h = setup("ok").await;
    h.engine.dispatch(dispatch("j1", "t.echo", &[])).await;

    match next(&mut h.rx).await {
        Payload::JobAccepted(a) => assert!(!a.duplicate && a.job_id == "j1"),
        other => panic!("expected JobAccepted, got {other:?}"),
    }
    let msgs = until_result(&mut h.rx, "j1").await;
    let events: Vec<_> = msgs.iter().filter_map(|p| if let Payload::Event(e) = p { Some(e) } else { None }).collect();
    assert_eq!(events[0].kind, EventKind::Started as i32);
    assert_eq!(events[0].seq, 1);
    assert!(events[0].pid > 0);
    assert!(stdout_text(&msgs).contains("hello"));
    assert!(events.windows(2).all(|w| w[1].seq == w[0].seq + 1), "seq must be contiguous");

    let r = result_of(&msgs);
    assert_eq!(r.state, JobState::Succeeded as i32);
    assert_eq!(r.exit_code, Some(0));
    assert_eq!(r.last_seq, events.last().unwrap().seq);
    assert!(r.stdout_bytes > 0 && !r.truncated);

    let j = journal_text(&h);
    assert!(j.contains("\"t\":\"accepted\"") && j.contains("\"t\":\"running\"") && j.contains("\"t\":\"terminal\""));
    assert_eq!(h.engine.running().await, 0);
}

#[tokio::test]
async fn nonzero_exit_is_failed_with_the_real_exit_code() {
    let mut h = setup("fail").await;
    h.engine.dispatch(dispatch("j1", "t.exit", &[("code", "3")])).await;
    let msgs = until_result(&mut h.rx, "j1").await;
    let r = result_of(&msgs);
    assert_eq!((r.state, r.exit_code), (JobState::Failed as i32, Some(3)));
}

#[tokio::test]
async fn duplicate_dispatch_never_respawns_and_resends_the_result() {
    let mut h = setup("dup").await;
    h.engine.dispatch(dispatch("j1", "t.echo", &[])).await;
    until_result(&mut h.rx, "j1").await;

    h.engine.dispatch(dispatch("j1", "t.echo", &[])).await;
    match next(&mut h.rx).await {
        Payload::JobAccepted(a) => {
            assert!(a.duplicate);
            assert_eq!(a.current_state, JobState::Succeeded as i32);
        }
        other => panic!("expected duplicate JobAccepted, got {other:?}"),
    }
    assert!(matches!(next(&mut h.rx).await, Payload::Result(r) if r.state == JobState::Succeeded as i32));
    assert!(tokio::time::timeout(Duration::from_millis(400), h.rx.recv()).await.is_err(), "no further messages (no respawn)");
    assert_eq!(journal_text(&h).matches("\"t\":\"accepted\"").count(), 1);
}

#[tokio::test]
async fn rejections_are_reported_and_never_journaled() {
    let mut h = setup("rej").await;
    let outside = temp_dir("rej-outside");
    std::fs::write(outside.join("x.txt"), "x").unwrap();

    let mut expired = dispatch("e", "t.echo", &[]);
    expired.expires_at_unix_ms = 1;
    let mut bad_version = dispatch("v", "t.echo", &[]);
    bad_version.action_version = 9;
    let cases = vec![
        (expired, RejectReason::Expired),
        (dispatch("u", "no.such", &[]), RejectReason::UnknownAction),
        (bad_version, RejectReason::UnsupportedVersion),
        (dispatch("p", "t.exit", &[("code", "999")]), RejectReason::InvalidParams),
        (dispatch("q", "t.exit", &[("code", "1"), ("extra", "1")]), RejectReason::InvalidParams),
        (dispatch("o", "t.type", &[("file", &outside.join("x.txt").display().to_string())]), RejectReason::PathOutsideRoot),
    ];
    for (d, want) in cases {
        let id = d.job_id.clone();
        h.engine.dispatch(d).await;
        match next(&mut h.rx).await {
            Payload::JobRejected(r) => assert_eq!((r.job_id.as_str(), r.reason), (id.as_str(), want as i32)),
            other => panic!("job {id}: expected JobRejected, got {other:?}"),
        }
    }
    assert!(journal_text(&h).is_empty(), "rejected jobs must not be journaled");
    assert_eq!(h.engine.running().await, 0);
}

#[tokio::test]
async fn fifth_concurrent_job_is_rejected_with_capacity_and_cancel_terminates_with_ack_before_result() {
    let mut h = setup("cap").await;
    for i in 0..4 {
        h.engine.dispatch(dispatch(&format!("p{i}"), "t.ping", &[("n", "60")])).await;
        loop {
            match next(&mut h.rx).await {
                Payload::JobAccepted(a) if a.job_id == format!("p{i}") => break,
                Payload::Event(_) => {} // STARTED của job trước có thể chen vào
                other => panic!("unexpected {other:?}"),
            }
        }
    }
    assert_eq!(h.engine.running().await, 4);
    h.engine.dispatch(dispatch("p4", "t.ping", &[("n", "60")])).await;
    loop {
        match next(&mut h.rx).await {
            Payload::JobRejected(r) => {
                assert_eq!((r.job_id.as_str(), r.reason), ("p4", RejectReason::Capacity as i32));
                break;
            }
            Payload::Event(_) => {}
            other => panic!("unexpected {other:?}"),
        }
    }

    for i in 0..4 {
        h.engine.cancel(CancelJob { job_id: format!("p{i}"), reason: "test".into() }).await;
    }
    let mut acks = 0;
    let mut results = 0;
    while results < 4 {
        match next(&mut h.rx).await {
            Payload::CancelAck(a) => {
                assert_eq!(a.outcome, CancelOutcome::Terminated as i32);
                acks += 1;
            }
            Payload::Result(r) => {
                assert_eq!(r.state, JobState::Cancelled as i32);
                results += 1;
            }
            _ => {}
        }
    }
    assert_eq!(acks, 4);
    assert_eq!(h.engine.running().await, 0);
}

#[tokio::test]
async fn timeout_terminates_the_process_and_reports_timed_out() {
    let mut h = setup("timeout").await;
    let mut d = dispatch("t1", "t.ping", &[("n", "60")]);
    d.timeout_seconds = 1;
    let started = std::time::Instant::now();
    h.engine.dispatch(d).await;
    let msgs = until_result(&mut h.rx, "t1").await;
    assert_eq!(result_of(&msgs).state, JobState::TimedOut as i32);
    assert!(started.elapsed() < Duration::from_secs(15));
}

#[tokio::test]
async fn cancel_of_unknown_and_finished_jobs_has_the_right_outcomes() {
    let mut h = setup("cancel").await;
    h.engine.cancel(CancelJob { job_id: "ghost".into(), reason: String::new() }).await;
    assert!(matches!(next(&mut h.rx).await, Payload::CancelAck(a) if a.outcome == CancelOutcome::NotFound as i32));

    h.engine.dispatch(dispatch("j1", "t.exit", &[("code", "5")])).await;
    until_result(&mut h.rx, "j1").await;
    h.engine.cancel(CancelJob { job_id: "j1".into(), reason: String::new() }).await;
    assert!(matches!(next(&mut h.rx).await, Payload::CancelAck(a) if a.outcome == CancelOutcome::AlreadyExited as i32));
}

#[tokio::test]
async fn output_over_the_limit_sends_one_truncated_event_and_is_not_a_failure() {
    let mut h = setup("trunc").await;
    let file = h.root.join("big.txt");
    std::fs::write(&file, "x".repeat(100_000)).unwrap();
    let mut d = dispatch("j1", "t.type", &[("file", &file.display().to_string())]);
    d.max_output_bytes = 1000;
    h.engine.dispatch(d).await;
    let msgs = until_result(&mut h.rx, "j1").await;

    let truncated = msgs.iter().filter(|p| matches!(p, Payload::Event(e) if e.kind == EventKind::Truncated as i32)).count();
    assert_eq!(truncated, 1);
    let r = result_of(&msgs);
    assert_eq!(r.state, JobState::Succeeded as i32, "truncation is not an error");
    assert!(r.truncated);
    assert_eq!(r.stdout_bytes, 1000);
    assert_eq!(stdout_text(&msgs).len(), 1000);
}

#[tokio::test]
async fn offline_events_are_buffered_and_replayed_after_cursor_on_reconcile() {
    let mut h = setup("replay").await;
    h.engine.dispatch(dispatch("j1", "t.ping", &[("n", "2")])).await;
    assert!(matches!(next(&mut h.rx).await, Payload::JobAccepted(_)));
    h.engine.detach().await; // mất kết nối khi job đang chạy
    tokio::time::sleep(Duration::from_secs(3)).await; // job tự kết thúc trong lúc offline
    assert_eq!(h.engine.running().await, 0);

    let mut rx = reattach(&h.engine).await;
    h.engine
        .reconcile(ReconcileRequest {
            jobs: vec![JobCursor { job_id: "j1".into(), last_seq: 0 }, JobCursor { job_id: "ghost".into(), last_seq: 0 }],
        })
        .await;
    let Payload::Reconcile(resp) = next(&mut rx).await else { panic!("reconcile response must come first") };
    let j1 = resp.jobs.iter().find(|j| j.job_id == "j1").unwrap();
    assert!(j1.known && j1.state == JobState::Succeeded as i32 && j1.last_seq >= 2);
    assert!(!resp.jobs.iter().find(|j| j.job_id == "ghost").unwrap().known);

    let msgs = until_result(&mut rx, "j1").await;
    let seqs: Vec<u64> = msgs.iter().filter_map(|p| if let Payload::Event(e) = p { Some(e.seq) } else { None }).collect();
    assert_eq!(seqs.first(), Some(&1), "replay starts right after the cursor");
    assert!(seqs.windows(2).all(|w| w[1] == w[0] + 1));
    assert!(matches!(msgs.last(), Some(Payload::Result(_))), "result comes after all events");

    // cursor đã bắt kịp: không replay event, chỉ còn JobResult
    h.engine.reconcile(ReconcileRequest { jobs: vec![JobCursor { job_id: "j1".into(), last_seq: j1.last_seq }] }).await;
    assert!(matches!(next(&mut rx).await, Payload::Reconcile(_)));
    assert!(matches!(next(&mut rx).await, Payload::Result(_)));
}

#[tokio::test]
async fn jobs_in_flight_when_the_worker_died_come_back_as_lost() {
    let root = temp_dir("lost");
    let path = root.join("journal.jsonl");
    {
        let (j, _) = Journal::open(&path).unwrap();
        j.append(&Record::Accepted { job: "dead".into(), idem: "k".into(), action: "t.ping".into(), ver: 1, at: 1 }).await.unwrap();
        j.append(&Record::Running { job: "dead".into(), pid: 4242, at: 2 }).await.unwrap();
    }
    let (j, replayed) = Journal::open(&path).unwrap();
    let engine = Engine::new(action_set(&root), j, replayed);
    let mut rx = reattach(&engine).await;
    assert_eq!(engine.running().await, 0);

    engine.reconcile(ReconcileRequest { jobs: vec![JobCursor { job_id: "dead".into(), last_seq: 0 }] }).await;
    let Payload::Reconcile(resp) = next(&mut rx).await else { panic!("expected reconcile response") };
    assert!(resp.jobs[0].known && resp.jobs[0].state == JobState::Lost as i32);
    match next(&mut rx).await {
        Payload::Result(r) => {
            assert_eq!(r.state, JobState::Lost as i32);
            assert!(r.detail.contains("worker restarted"));
        }
        other => panic!("expected LOST result, got {other:?}"),
    }

    // dispatch lại đúng job id đó không được chạy lại
    engine.dispatch(dispatch("dead", "t.ping", &[("n", "2")])).await;
    assert!(matches!(next(&mut rx).await, Payload::JobAccepted(a) if a.duplicate && a.current_state == JobState::Lost as i32));
    assert!(matches!(next(&mut rx).await, Payload::Result(_)));
}

#[tokio::test]
async fn child_environment_is_cleared_except_the_allowlist() {
    let mut h = setup("env").await;
    std::env::set_var("TBX_SECRET_FOR_TEST", "leak");
    h.engine.dispatch(dispatch("j1", "t.exit", &[("code", "0")])).await;
    until_result(&mut h.rx, "j1").await;
    // `set` in cmd lists the environment; run it through a dedicated action
    drop(h);

    let root = temp_dir("env2");
    let (j, replayed) = Journal::open(&root.join("journal.jsonl")).unwrap();
    let mut set = action_set(&root);
    set.actions.push(action("t.env", CMD, &["/c", "set"], vec![], 30, 1 << 20));
    let engine = Engine::new(set, j, replayed);
    let (tx, mut rx) = mpsc::channel(1024);
    engine.attach(Outbound::new(tx, 1)).await;
    engine.dispatch(dispatch("e1", "t.env", &[])).await;
    let msgs = until_result(&mut rx, "e1").await;
    let text = stdout_text(&msgs);
    assert!(!text.contains("TBX_SECRET_FOR_TEST"), "env must be cleared: {text}");
    assert!(text.contains("TOOLBOX_JOB_ID=e1"));
}
