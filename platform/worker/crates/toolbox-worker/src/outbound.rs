//! Chiều Worker -> Control Plane: gán `sequence` tăng dần và `message_id` cho mỗi message trên stream.

use std::sync::Arc;
use std::time::{SystemTime, UNIX_EPOCH};
use tokio::sync::{mpsc, Mutex};
use worker_protocol::v1::{worker_message::Payload, WorkerMessage};

#[derive(Clone)]
pub struct Outbound {
    tx: mpsc::Sender<WorkerMessage>,
    major: u32,
    /// Giữ lock suốt (gán seq + đưa vào kênh) để thứ tự trên dây khớp thứ tự `sequence` dù gọi từ nhiều task.
    seq: Arc<Mutex<u64>>,
}

/// Kênh nhận đã đóng: stream tới Control Plane không còn.
#[derive(Debug)]
pub struct StreamClosed;

impl Outbound {
    pub fn new(tx: mpsc::Sender<WorkerMessage>, major: u32) -> Self {
        Self { tx, major, seq: Arc::new(Mutex::new(0)) }
    }

    pub async fn send(&self, payload: Payload) -> Result<(), StreamClosed> {
        let mut seq = self.seq.lock().await;
        *seq += 1;
        let msg = WorkerMessage {
            protocol_major: self.major,
            message_id: uuid::Uuid::new_v4().to_string(),
            sequence: *seq,
            sent_at_unix_ms: now_ms(),
            payload: Some(payload),
        };
        self.tx.send(msg).await.map_err(|_| StreamClosed)
    }
}

pub fn now_ms() -> i64 {
    SystemTime::now().duration_since(UNIX_EPOCH).map(|d| d.as_millis() as i64).unwrap_or(0)
}

#[cfg(test)]
mod tests {
    use super::*;
    use worker_protocol::v1::Heartbeat;

    #[tokio::test]
    async fn sequence_is_monotonic_from_one_with_unique_ids() {
        let (tx, mut rx) = mpsc::channel(8);
        let out = Outbound::new(tx, 1);
        for _ in 0..3 {
            out.send(Payload::Heartbeat(Heartbeat { running_jobs: 0, rss_bytes: 0 })).await.unwrap();
        }
        let msgs = [rx.recv().await.unwrap(), rx.recv().await.unwrap(), rx.recv().await.unwrap()];
        assert_eq!(msgs.iter().map(|m| m.sequence).collect::<Vec<_>>(), vec![1, 2, 3]);
        assert!(msgs.iter().all(|m| m.protocol_major == 1 && m.sent_at_unix_ms > 0));
        assert_ne!(msgs[0].message_id, msgs[1].message_id);
    }

    #[tokio::test]
    async fn send_fails_when_receiver_dropped() {
        let (tx, rx) = mpsc::channel(1);
        drop(rx);
        let out = Outbound::new(tx, 1);
        assert!(out.send(Payload::Heartbeat(Heartbeat::default())).await.is_err());
    }
}
