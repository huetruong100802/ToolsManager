//! Dựng `Channel` h2c tới Control Plane. Không dùng `WorkerGatewayClient::connect`
//! (codegen transport tắt, xem worker-protocol/build.rs): luôn `WorkerGatewayClient::new(channel)`.

use crate::error::WorkerError;
use std::time::Duration;
use tonic::transport::{Channel, Endpoint};

/// G1 chưa có TLS: chỉ chấp nhận `http://`.
pub fn validate_server_url(server: &str) -> Result<(), WorkerError> {
    if server.starts_with("http://") {
        Ok(())
    } else {
        Err(WorkerError::config(format!(
            "server must be an http:// URL (no TLS in G1), got '{server}'"
        )))
    }
}

pub async fn connect(server: &str) -> Result<Channel, tonic::transport::Error> {
    Endpoint::from_shared(server.to_string())?
        .connect_timeout(Duration::from_secs(5))
        .tcp_nodelay(true)
        .http2_keep_alive_interval(Duration::from_secs(10))
        .keep_alive_timeout(Duration::from_secs(10))
        .keep_alive_while_idle(true)
        .connect()
        .await
}

#[cfg(test)]
mod tests {
    use super::*;

    #[test]
    fn only_plain_http_is_accepted() {
        assert!(validate_server_url("http://127.0.0.1:7821").is_ok());
        assert_eq!(validate_server_url("https://x").unwrap_err().code, crate::error::EXIT_CONFIG);
        assert!(validate_server_url("127.0.0.1:7821").is_err());
    }
}
