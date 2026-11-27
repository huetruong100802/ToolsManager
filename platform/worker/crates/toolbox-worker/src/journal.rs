//! Journal `<data>/journal.jsonl` (plan §6.5): ghi tuần tự qua một writer duy nhất, fsync mỗi bản ghi.
//!
//! Lúc mở: replay để dựng map job; job còn `accepted`/`running` mà chưa có `terminal` nghĩa là Worker đã chết
//! (Job Object đã giết process con) nên được ghi bù `terminal LOST`. Dòng hỏng bị bỏ qua kèm warning.

use crate::outbound::now_ms;
use serde::{Deserialize, Serialize};
use std::collections::HashMap;
use std::io::Write;
use std::path::Path;
use tokio::sync::oneshot;
use worker_protocol::v1::JobState;

pub const LOST_DETAIL: &str = "worker restarted; process terminated with worker";

#[derive(Debug, Clone, Serialize, Deserialize, PartialEq)]
#[serde(tag = "t", rename_all = "lowercase")]
pub enum Record {
    Accepted { job: String, idem: String, action: String, ver: u32, at: i64 },
    Running { job: String, pid: u32, at: i64 },
    Terminal {
        job: String,
        state: String,
        exit: Option<i32>,
        last_seq: u64,
        stdout: u64,
        stderr: u64,
        truncated: bool,
        #[serde(default)]
        detail: String,
        at: i64,
    },
}

pub fn state_name(s: JobState) -> &'static str {
    match s {
        JobState::Succeeded => "SUCCEEDED",
        JobState::Failed => "FAILED",
        JobState::TimedOut => "TIMED_OUT",
        JobState::Cancelled => "CANCELLED",
        JobState::Lost => "LOST",
        JobState::Running => "RUNNING",
        JobState::Accepted => "ACCEPTED",
        JobState::Unspecified => "UNSPECIFIED",
    }
}

pub fn parse_state(s: &str) -> Option<JobState> {
    Some(match s {
        "SUCCEEDED" => JobState::Succeeded,
        "FAILED" => JobState::Failed,
        "TIMED_OUT" => JobState::TimedOut,
        "CANCELLED" => JobState::Cancelled,
        "LOST" => JobState::Lost,
        _ => return None,
    })
}

#[derive(Debug, Clone)]
pub struct Terminal {
    pub state: JobState,
    pub exit: Option<i32>,
    pub last_seq: u64,
    pub stdout: u64,
    pub stderr: u64,
    pub truncated: bool,
    pub detail: String,
    pub at: i64,
}

/// Bản ghi mới nhất của một job sau replay.
#[derive(Debug, Clone)]
pub struct Replayed {
    pub accepted_at: i64,
    pub pid: Option<u32>,
    pub terminal: Option<Terminal>,
}

struct Cmd {
    line: String,
    ack: oneshot::Sender<std::io::Result<()>>,
}

#[derive(Clone)]
pub struct Journal {
    tx: std::sync::mpsc::Sender<Cmd>,
}

impl Journal {
    /// Replay, ghi bù LOST, rồi mở writer. Trả journal và map job → bản ghi mới nhất (đã terminal hết).
    pub fn open(path: &Path) -> std::io::Result<(Journal, HashMap<String, Replayed>)> {
        if let Some(dir) = path.parent() {
            std::fs::create_dir_all(dir)?;
        }
        let mut jobs: HashMap<String, Replayed> = HashMap::new();
        let mut needs_newline = false;
        if path.exists() {
            let bytes = std::fs::read(path)?;
            needs_newline = !bytes.is_empty() && !bytes.ends_with(b"\n");
            let text = String::from_utf8_lossy(&bytes);
            for (i, line) in text.lines().enumerate() {
                if line.trim().is_empty() {
                    continue;
                }
                match serde_json::from_str::<Record>(line) {
                    Ok(rec) => apply(&mut jobs, rec),
                    Err(e) => tracing::warn!(line = i + 1, error = %e, "journal: skipping unreadable line"),
                }
            }
        }

        let mut file = std::fs::OpenOptions::new().create(true).append(true).open(path)?;
        if needs_newline {
            file.write_all(b"\n")?; // không dán bản ghi mới vào dòng cuối bị cắt dở
        }
        for (job, r) in jobs.iter_mut().filter(|(_, r)| r.terminal.is_none()) {
            let at = now_ms();
            let rec = Record::Terminal {
                job: job.clone(),
                state: "LOST".into(),
                exit: None,
                last_seq: 0,
                stdout: 0,
                stderr: 0,
                truncated: false,
                detail: LOST_DETAIL.into(),
                at,
            };
            tracing::warn!(job_id = %job, "job was in flight when the worker died; marking LOST");
            writeln!(file, "{}", serde_json::to_string(&rec).expect("record serializes"))?;
            r.terminal = Some(Terminal {
                state: JobState::Lost,
                exit: None,
                last_seq: 0,
                stdout: 0,
                stderr: 0,
                truncated: false,
                detail: LOST_DETAIL.into(),
                at,
            });
        }
        file.sync_all()?;

        let (tx, rx) = std::sync::mpsc::channel::<Cmd>();
        std::thread::Builder::new().name("journal-writer".into()).spawn(move || {
            while let Ok(cmd) = rx.recv() {
                let res = writeln!(file, "{}", cmd.line).and_then(|_| file.sync_all());
                let _ = cmd.ack.send(res);
            }
        })?;
        Ok((Journal { tx }, jobs))
    }

    /// Ghi một bản ghi và chờ fsync xong.
    pub async fn append(&self, rec: &Record) -> std::io::Result<()> {
        let line = serde_json::to_string(rec).expect("record serializes");
        let (ack, done) = oneshot::channel();
        self.tx
            .send(Cmd { line, ack })
            .map_err(|_| std::io::Error::other("journal writer stopped"))?;
        done.await.map_err(|_| std::io::Error::other("journal writer stopped"))?
    }
}

fn apply(jobs: &mut HashMap<String, Replayed>, rec: Record) {
    match rec {
        Record::Accepted { job, at, .. } => {
            jobs.entry(job).or_insert(Replayed { accepted_at: at, pid: None, terminal: None });
        }
        Record::Running { job, pid, at } => {
            let r = jobs.entry(job).or_insert(Replayed { accepted_at: at, pid: None, terminal: None });
            r.pid = Some(pid);
        }
        Record::Terminal { job, state, exit, last_seq, stdout, stderr, truncated, detail, at } => {
            let st = parse_state(&state).unwrap_or(JobState::Failed);
            let r = jobs.entry(job).or_insert(Replayed { accepted_at: at, pid: None, terminal: None });
            r.terminal = Some(Terminal { state: st, exit, last_seq, stdout, stderr, truncated, detail, at });
        }
    }
}

#[cfg(test)]
mod tests {
    use super::*;

    fn temp_file(tag: &str) -> std::path::PathBuf {
        let d = std::env::temp_dir().join(format!("tbx-journal-{tag}-{}", uuid::Uuid::new_v4().simple()));
        std::fs::create_dir_all(&d).unwrap();
        d.join("journal.jsonl")
    }

    fn accepted(job: &str) -> Record {
        Record::Accepted { job: job.into(), idem: "k".into(), action: "a".into(), ver: 1, at: 10 }
    }

    fn terminal(job: &str, state: &str) -> Record {
        Record::Terminal {
            job: job.into(),
            state: state.into(),
            exit: Some(0),
            last_seq: 4,
            stdout: 3,
            stderr: 1,
            truncated: false,
            detail: String::new(),
            at: 20,
        }
    }

    #[tokio::test]
    async fn records_are_written_and_replayed() {
        let path = temp_file("rt");
        let (j, replay) = Journal::open(&path).unwrap();
        assert!(replay.is_empty());
        j.append(&accepted("a")).await.unwrap();
        j.append(&Record::Running { job: "a".into(), pid: 42, at: 11 }).await.unwrap();
        j.append(&terminal("a", "SUCCEEDED")).await.unwrap();
        drop(j);

        let (_j, replay) = Journal::open(&path).unwrap();
        let a = &replay["a"];
        assert_eq!(a.pid, Some(42));
        let t = a.terminal.as_ref().unwrap();
        assert_eq!((t.state, t.exit, t.last_seq, t.stdout, t.stderr), (JobState::Succeeded, Some(0), 4, 3, 1));
    }

    #[tokio::test]
    async fn in_flight_jobs_become_lost_and_the_marker_is_persisted_once() {
        let path = temp_file("lost");
        let (j, _) = Journal::open(&path).unwrap();
        j.append(&accepted("a")).await.unwrap();
        j.append(&Record::Running { job: "a".into(), pid: 7, at: 11 }).await.unwrap();
        j.append(&accepted("b")).await.unwrap();
        j.append(&terminal("b", "FAILED")).await.unwrap();
        drop(j);

        let (_j, replay) = Journal::open(&path).unwrap();
        let t = replay["a"].terminal.as_ref().unwrap();
        assert_eq!(t.state, JobState::Lost);
        assert!(t.detail.contains("worker restarted"));
        assert_eq!(replay["b"].terminal.as_ref().unwrap().state, JobState::Failed);
        drop(_j);

        // mở lần nữa: LOST đã được ghi nên không ghi bù lần hai
        let before = std::fs::read_to_string(&path).unwrap().lines().count();
        let (_j2, replay2) = Journal::open(&path).unwrap();
        let after = std::fs::read_to_string(&path).unwrap().lines().count();
        assert_eq!(before, after);
        assert_eq!(replay2["a"].terminal.as_ref().unwrap().state, JobState::Lost);
    }

    #[tokio::test]
    async fn truncated_last_line_is_skipped_and_does_not_glue_to_next_record() {
        let path = temp_file("torn");
        let good = serde_json::to_string(&accepted("a")).unwrap();
        std::fs::write(&path, format!("{good}\n{{\"t\":\"running\",\"job\":\"a\",\"pi")).unwrap();

        let (j, replay) = Journal::open(&path).unwrap();
        assert!(replay.contains_key("a"));
        j.append(&terminal("a", "SUCCEEDED")).await.unwrap();
        drop(j);
        let (_j, replay) = Journal::open(&path).unwrap();
        assert_eq!(replay["a"].terminal.as_ref().unwrap().state, JobState::Succeeded);
    }

    #[test]
    fn state_names_round_trip() {
        for s in [JobState::Succeeded, JobState::Failed, JobState::TimedOut, JobState::Cancelled, JobState::Lost] {
            assert_eq!(parse_state(state_name(s)), Some(s));
        }
        assert_eq!(parse_state("RUNNING"), None);
    }
}
