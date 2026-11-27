//! `toolbox-worker enroll`: Enroll -> PollEnrollment cho đến khi được duyệt, rồi ghi `identity.json`.

use crate::error::WorkerError;
use crate::identity::{host_id, identity_path, Identity, WorkerCtx};
use crate::{net, session};
use std::path::PathBuf;
use std::time::{Duration, Instant};
use tonic::Code;
use worker_protocol::v1::{
    worker_gateway_client::WorkerGatewayClient, EnrollRequest, EnrollmentStatus, PollEnrollmentRequest,
    PollEnrollmentResponse,
};

const POLL_EVERY: Duration = Duration::from_secs(2);

pub struct EnrollOptions {
    pub server: String,
    pub token: String,
    pub context: WorkerCtx,
    pub data_dir: PathBuf,
    pub wait_seconds: u64,
}

/// Kết quả của một lần poll, tách riêng để test không cần server.
#[derive(Debug, PartialEq, Eq)]
pub enum PollOutcome {
    Pending,
    Approved { worker_id: String, credential: String },
    Fatal(i32, String),
}

pub fn interpret_poll(resp: &PollEnrollmentResponse) -> PollOutcome {
    match resp.status() {
        EnrollmentStatus::Pending => PollOutcome::Pending,
        EnrollmentStatus::Approved => {
            if resp.worker_id.is_empty() || resp.credential.is_empty() {
                PollOutcome::Fatal(crate::error::EXIT_ERROR, "enrollment approved but worker id or credential is missing".into())
            } else {
                PollOutcome::Approved { worker_id: resp.worker_id.clone(), credential: resp.credential.clone() }
            }
        }
        EnrollmentStatus::Rejected => {
            PollOutcome::Fatal(crate::error::EXIT_DENIED, format!("enrollment rejected: {}", resp.reason))
        }
        EnrollmentStatus::Expired => {
            PollOutcome::Fatal(crate::error::EXIT_DENIED, format!("enrollment expired: {}", resp.reason))
        }
        EnrollmentStatus::Claimed => PollOutcome::Fatal(
            crate::error::EXIT_ERROR,
            "enrollment credential was already claimed; request a new enrollment token".into(),
        ),
        EnrollmentStatus::Unspecified => {
            PollOutcome::Fatal(crate::error::EXIT_PROTOCOL, "control plane returned an unspecified enrollment status".into())
        }
    }
}

pub async fn enroll(opts: EnrollOptions) -> Result<(), WorkerError> {
    net::validate_server_url(&opts.server)?;
    if opts.token.trim().is_empty() {
        return Err(WorkerError::config("enrollment token is empty"));
    }
    std::fs::create_dir_all(&opts.data_dir)
        .map_err(|e| WorkerError::config(format!("cannot create {}: {e}", opts.data_dir.display())))?;
    if identity_path(&opts.data_dir).exists() {
        return Err(WorkerError::config(format!(
            "{} already enrolled; run `toolbox-worker unregister` first",
            opts.data_dir.display()
        )));
    }
    let host_id = host_id(&opts.data_dir)?;

    let channel = net::connect(&opts.server)
        .await
        .map_err(|e| WorkerError::other(format!("cannot connect to {}: {e}", opts.server)))?;
    let mut client = WorkerGatewayClient::new(channel);

    let enrolled = client
        .enroll(EnrollRequest {
            enrollment_token: opts.token.clone(),
            host_id: host_id.clone(),
            hostname: session::hostname(),
            context: opts.context.to_proto() as i32,
            worker_version: env!("CARGO_PKG_VERSION").to_string(),
            os: std::env::consts::OS.to_string(),
            arch: std::env::consts::ARCH.to_string(),
        })
        .await
        .map_err(|s| match s.code() {
            Code::Unauthenticated | Code::PermissionDenied => {
                WorkerError::denied(format!("enrollment token refused: {}", s.message()))
            }
            code => WorkerError::other(format!("enroll failed: {code:?}: {}", s.message())),
        })?
        .into_inner();

    // Không log poll_secret; enrollment_id đủ để người vận hành duyệt.
    println!("enrollment pending: id={} (approve it on the control plane)", enrolled.enrollment_id);

    let deadline = Instant::now() + Duration::from_secs(opts.wait_seconds);
    loop {
        match client
            .poll_enrollment(PollEnrollmentRequest {
                enrollment_id: enrolled.enrollment_id.clone(),
                poll_secret: enrolled.poll_secret.clone(),
            })
            .await
        {
            Ok(resp) => match interpret_poll(&resp.into_inner()) {
                PollOutcome::Pending => {}
                PollOutcome::Approved { worker_id, credential } => {
                    let identity = Identity {
                        worker_id: worker_id.clone(),
                        credential,
                        server: opts.server.clone(),
                        context: opts.context,
                        host_id,
                    };
                    identity.save(&opts.data_dir)?;
                    println!("enrolled: workerId={worker_id} context={}", opts.context.as_str());
                    return Ok(());
                }
                PollOutcome::Fatal(code, msg) => return Err(WorkerError::new(code, msg)),
            },
            Err(s) if matches!(s.code(), Code::Unauthenticated | Code::PermissionDenied | Code::NotFound) => {
                return Err(WorkerError::denied(format!("enrollment poll refused: {}", s.message())));
            }
            Err(s) => tracing::warn!(code = ?s.code(), "poll failed, will retry"),
        }
        if Instant::now() + POLL_EVERY > deadline {
            return Err(WorkerError::other(format!(
                "enrollment not approved within {} seconds",
                opts.wait_seconds
            )));
        }
        tokio::time::sleep(POLL_EVERY).await;
    }
}

#[cfg(test)]
mod tests {
    use super::*;

    fn resp(status: EnrollmentStatus, worker: &str, cred: &str) -> PollEnrollmentResponse {
        PollEnrollmentResponse {
            status: status as i32,
            worker_id: worker.into(),
            credential: cred.into(),
            reason: "why".into(),
        }
    }

    #[test]
    fn pending_and_approved() {
        assert_eq!(interpret_poll(&resp(EnrollmentStatus::Pending, "", "")), PollOutcome::Pending);
        assert_eq!(
            interpret_poll(&resp(EnrollmentStatus::Approved, "w1", "c1")),
            PollOutcome::Approved { worker_id: "w1".into(), credential: "c1".into() }
        );
    }

    #[test]
    fn approved_without_credential_is_an_error_not_success() {
        assert!(matches!(interpret_poll(&resp(EnrollmentStatus::Approved, "w1", "")), PollOutcome::Fatal(1, _)));
    }

    #[test]
    fn rejected_and_expired_exit_4_claimed_exit_1() {
        assert!(matches!(interpret_poll(&resp(EnrollmentStatus::Rejected, "", "")), PollOutcome::Fatal(4, _)));
        assert!(matches!(interpret_poll(&resp(EnrollmentStatus::Expired, "", "")), PollOutcome::Fatal(4, _)));
        assert!(matches!(interpret_poll(&resp(EnrollmentStatus::Claimed, "", "")), PollOutcome::Fatal(1, _)));
        assert!(matches!(interpret_poll(&resp(EnrollmentStatus::Unspecified, "", "")), PollOutcome::Fatal(3, _)));
    }
}
