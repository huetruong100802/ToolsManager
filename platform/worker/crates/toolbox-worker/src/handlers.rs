//! Xử lý message từ Control Plane sau HelloAck: chuyển cho engine thực thi job.

use crate::engine::Engine;
use worker_protocol::v1::{control_message::Payload as Ctl, ControlMessage};

pub async fn handle(engine: &Engine, msg: ControlMessage) {
    match msg.payload {
        Some(Ctl::HelloAck(_)) => tracing::debug!("ignoring duplicate HelloAck"),
        Some(Ctl::Dispatch(d)) => engine.dispatch(d).await,
        Some(Ctl::Cancel(c)) => engine.cancel(c).await,
        Some(Ctl::Reconcile(r)) => engine.reconcile(r).await,
        None => tracing::warn!("control message without payload ignored"),
    }
}
