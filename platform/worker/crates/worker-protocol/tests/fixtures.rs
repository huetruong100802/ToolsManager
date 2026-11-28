//! Parity C# <-> Rust: decode fixture rồi assert từng field, encode lại và so sánh byte với file.
//! Fixture chỉ được sinh lại bằng test C# khi TOOLBOX_REGEN_FIXTURES=1.

use prost::Message;
use std::path::PathBuf;
use worker_protocol::v1::{
    control_message, worker_message, ControlMessage, EventKind, JobState, WorkerContext,
    WorkerMessage,
};

const SENT_AT: i64 = 1_764_201_600_000;
const UNICODE_TEXT: &str = "xin chào thế giới ✓ 日本語";

fn load(name: &str) -> Vec<u8> {
    let path = PathBuf::from(env!("CARGO_MANIFEST_DIR"))
        .join("../../../contracts/fixtures")
        .join(format!("{name}.binpb"));
    std::fs::read(&path).unwrap_or_else(|e| panic!("read {}: {e}", path.display()))
}

fn worker(name: &str) -> (Vec<u8>, WorkerMessage) {
    let bytes = load(name);
    let msg = WorkerMessage::decode(bytes.as_slice()).expect("decode WorkerMessage");
    assert_eq!(msg.encode_to_vec(), bytes, "re-encode {name} must match fixture bytes");
    (bytes, msg)
}

#[test]
fn hello() {
    let (_, m) = worker("hello");
    assert_eq!(m.protocol_major, 1);
    assert_eq!(m.message_id, "fx-hello-0001");
    assert_eq!(m.sequence, 1);
    assert_eq!(m.sent_at_unix_ms, SENT_AT);
    let Some(worker_message::Payload::Hello(h)) = m.payload else { panic!("payload") };
    assert_eq!(h.supported_majors, vec![1]);
    assert_eq!(h.worker_version, "0.1.0");
    assert_eq!(h.context, WorkerContext::Interactive as i32);
    assert_eq!(h.hostname, "TBX-HOST-01");
    assert_eq!(h.os, "windows");
    assert_eq!(h.arch, "x86_64");
    assert_eq!(h.pid, 4242);
}

#[test]
fn job_dispatch() {
    let bytes = load("job_dispatch");
    let m = ControlMessage::decode(bytes.as_slice()).expect("decode ControlMessage");
    assert_eq!(m.encode_to_vec(), bytes, "re-encode job_dispatch must match fixture bytes");
    assert_eq!(m.protocol_major, 1);
    assert_eq!(m.message_id, "fx-dispatch-0001");
    assert_eq!(m.sequence, 2);
    assert_eq!(m.sent_at_unix_ms, SENT_AT);
    let Some(control_message::Payload::Dispatch(d)) = m.payload else { panic!("payload") };
    assert_eq!(d.job_id, "job-0001");
    assert_eq!(d.idempotency_key, "idem-0001");
    assert_eq!(d.action_id, "probe.echo");
    assert_eq!(d.action_version, 1);
    assert_eq!(d.params.len(), 2);
    assert_eq!(d.params[0].name, "text");
    assert_eq!(d.params[0].value, UNICODE_TEXT);
    assert_eq!(d.params[1].name, "count");
    assert_eq!(d.params[1].value, "3");
    assert_eq!(d.timeout_seconds, 30);
    assert_eq!(d.expires_at_unix_ms, 1_764_201_900_000);
    assert_eq!(d.max_output_bytes, 1_048_576);
    assert_eq!(d.policy_decision_id, "pd-0001");
    assert_eq!(d.correlation_id, "corr-0001");
}

#[test]
fn execution_event() {
    let (_, m) = worker("execution_event");
    assert_eq!(m.message_id, "fx-event-0001");
    assert_eq!(m.sequence, 3);
    assert_eq!(m.sent_at_unix_ms, SENT_AT);
    let Some(worker_message::Payload::Event(e)) = m.payload else { panic!("payload") };
    assert_eq!(e.job_id, "job-0001");
    assert_eq!(e.seq, 1);
    assert_eq!(e.kind, EventKind::Stdout as i32);
    assert_eq!(e.at_unix_ms, 1_764_201_600_123);
    assert_eq!(e.data, vec![0xFF, 0x00, 0x80]);
    assert_eq!(e.pid, 5150);
}

#[test]
fn job_result() {
    let (_, m) = worker("job_result");
    assert_eq!(m.message_id, "fx-result-0001");
    assert_eq!(m.sequence, 4);
    assert_eq!(m.sent_at_unix_ms, SENT_AT);
    let Some(worker_message::Payload::Result(r)) = m.payload else { panic!("payload") };
    assert_eq!(r.job_id, "job-0001");
    assert_eq!(r.state, JobState::Failed as i32);
    assert_eq!(r.exit_code, Some(-1));
    assert_eq!(r.started_at_unix_ms, 1_764_201_600_100);
    assert_eq!(r.ended_at_unix_ms, 1_764_201_601_100);
    assert_eq!(r.last_seq, 7);
    assert_eq!(r.stdout_bytes, 128);
    assert_eq!(r.stderr_bytes, 64);
    assert!(r.truncated);
    assert!(!r.output_incomplete);
    assert_eq!(r.detail, "exit -1");
}

#[test]
fn job_result_exit_code_absent_differs_from_zero() {
    use worker_protocol::v1::JobResult;
    let none = JobResult { job_id: "j".into(), ..Default::default() };
    let zero = JobResult { job_id: "j".into(), exit_code: Some(0), ..Default::default() };
    assert_eq!(JobResult::decode(none.encode_to_vec().as_slice()).unwrap().exit_code, None);
    assert_eq!(JobResult::decode(zero.encode_to_vec().as_slice()).unwrap().exit_code, Some(0));
}

#[test]
fn reconcile_response() {
    let (_, m) = worker("reconcile_response");
    assert_eq!(m.message_id, "fx-reconcile-0001");
    assert_eq!(m.sequence, 5);
    assert_eq!(m.sent_at_unix_ms, SENT_AT);
    let Some(worker_message::Payload::Reconcile(r)) = m.payload else { panic!("payload") };
    assert_eq!(r.jobs.len(), 2);
    assert_eq!(r.jobs[0].job_id, "job-0001");
    assert!(r.jobs[0].known);
    assert_eq!(r.jobs[0].state, JobState::Succeeded as i32);
    assert_eq!(r.jobs[0].last_seq, 9);
    assert_eq!(r.jobs[1].job_id, "job-0002");
    assert!(!r.jobs[1].known);
    assert_eq!(r.jobs[1].state, JobState::Unspecified as i32);
    assert_eq!(r.jobs[1].last_seq, 0);
}
