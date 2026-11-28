//! Toolbox Worker (G1 foundation): enroll, run, status, unregister.
//!
//! Mã thoát: 0 bình thường, 1 lỗi chung, 2 lỗi cấu hình (kể cả sai tham số CLI), 3 protocol không tương thích, 4 bị từ chối danh tính.

mod actions;
mod engine;
#[cfg(all(test, windows))]
mod engine_tests;
mod enroll;
mod error;
mod expand;
mod handlers;
mod identity;
mod jobobject;
mod journal;
mod net;
mod outbound;
mod session;

use clap::{Parser, Subcommand};
use error::{WorkerError, EXIT_CONFIG, EXIT_OK};
use identity::{count_journal_jobs, identity_path, Identity, WorkerCtx};
use std::path::{Path, PathBuf};
use std::process::ExitCode;
use std::str::FromStr;

#[derive(Parser)]
#[command(name = "toolbox-worker", version, about = "Toolbox Worker")]
struct Cli {
    #[command(subcommand)]
    cmd: Cmd,
}

#[derive(Subcommand)]
enum Cmd {
    /// Xin danh tính từ Control Plane và chờ được duyệt.
    Enroll {
        #[arg(long)]
        server: String,
        /// Enrollment token (cũng đọc được từ biến môi trường TOOLBOX_ENROLL_TOKEN).
        #[arg(long, env = "TOOLBOX_ENROLL_TOKEN", hide_env_values = true)]
        token: String,
        #[arg(long, value_enum)]
        context: WorkerCtx,
        #[arg(long)]
        data_dir: PathBuf,
        #[arg(long, default_value_t = 600)]
        wait_seconds: u64,
    },
    /// Kết nối Control Plane và phục vụ.
    Run {
        #[arg(long)]
        data_dir: PathBuf,
        /// File allowlist TOML; mặc định dùng bản nhúng sẵn.
        #[arg(long)]
        actions: Option<PathBuf>,
        /// Chỉ dùng cho test: major protocol gửi trong Hello.
        #[arg(long, hide = true, default_value_t = 1)]
        protocol_major: u32,
    },
    /// In JSON identity (không có credential) và số job trong journal.
    Status {
        #[arg(long)]
        data_dir: PathBuf,
    },
    /// Xoá identity.json (không thu hồi phía Control Plane).
    Unregister {
        #[arg(long)]
        data_dir: PathBuf,
    },
}

fn init_logging() {
    let level = std::env::var("TOOLBOX_LOG")
        .ok()
        .and_then(|v| tracing::Level::from_str(&v).ok())
        .unwrap_or(tracing::Level::INFO);
    tracing_subscriber::fmt()
        .with_writer(std::io::stderr)
        .with_ansi(false)
        .with_max_level(level)
        .init();
}

fn status(data_dir: &Path) -> Result<(), WorkerError> {
    match Identity::load(data_dir)? {
        None => {
            println!("not enrolled");
            Err(WorkerError::silent(EXIT_CONFIG))
        }
        Some(id) => {
            let json = id.status_json(data_dir, count_journal_jobs(data_dir));
            println!("{}", serde_json::to_string_pretty(&json).unwrap_or_default());
            Ok(())
        }
    }
}

fn unregister(data_dir: &Path) -> Result<(), WorkerError> {
    let path = identity_path(data_dir);
    match std::fs::remove_file(&path) {
        Ok(()) => {
            println!("unregistered: removed {}", path.display());
            Ok(())
        }
        Err(e) if e.kind() == std::io::ErrorKind::NotFound => {
            println!("not enrolled");
            Ok(())
        }
        Err(e) => Err(WorkerError::other(format!("cannot remove {}: {e}", path.display()))),
    }
}

#[tokio::main]
async fn main() -> ExitCode {
    let cli = Cli::parse();
    init_logging();
    let result = match cli.cmd {
        Cmd::Enroll { server, token, context, data_dir, wait_seconds } => {
            enroll::enroll(enroll::EnrollOptions { server, token, context, data_dir, wait_seconds }).await
        }
        Cmd::Run { data_dir, actions, protocol_major } => {
            session::run(session::RunOptions { data_dir, actions_path: actions, protocol_major }).await
        }
        Cmd::Status { data_dir } => status(&data_dir),
        Cmd::Unregister { data_dir } => unregister(&data_dir),
    };
    match result {
        Ok(()) => ExitCode::from(EXIT_OK as u8),
        Err(e) => {
            if !e.message.is_empty() {
                eprintln!("error: {}", e.message);
            }
            ExitCode::from(e.code as u8)
        }
    }
}
