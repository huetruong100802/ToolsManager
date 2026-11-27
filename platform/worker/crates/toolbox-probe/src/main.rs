//! Tiến trình mẫu, tất định, dùng làm đích cho allowlist của Worker (xem plan §6.6).
//!
//! identity | sleep --seconds N [--child] | exit --code N | spam --bytes N | mark --dir D

use clap::{Parser, Subcommand};
use std::io::Write;
use std::path::PathBuf;
use std::time::Duration;

#[derive(Parser)]
#[command(name = "toolbox-probe", version, about = "Tiến trình mẫu cho Toolbox Worker")]
struct Cli {
    #[command(subcommand)]
    cmd: Cmd,
}

#[derive(Subcommand)]
enum Cmd {
    /// In JSON {pid, ppid, hostname, user, cwd, jobId}.
    Identity,
    /// In `tick i` mỗi giây trong N giây; `--child` spawn thêm một tiến trình con.
    Sleep {
        #[arg(long)]
        seconds: u64,
        #[arg(long)]
        child: bool,
    },
    /// In `bye` ra stderr rồi thoát với mã N.
    Exit {
        #[arg(long)]
        code: i32,
    },
    /// Ghi N byte `x` ra stdout.
    Spam {
        #[arg(long)]
        bytes: u64,
    },
    /// Tạo `<dir>\<pid>.mark`, ngủ 2 giây, in đường dẫn.
    Mark {
        #[arg(long)]
        dir: PathBuf,
    },
}

fn main() {
    let cli = Cli::parse();
    let code = match cli.cmd {
        Cmd::Identity => identity(),
        Cmd::Sleep { seconds, child } => sleep(seconds, child),
        Cmd::Exit { code } => {
            eprintln!("bye");
            code
        }
        Cmd::Spam { bytes } => spam(bytes),
        Cmd::Mark { dir } => mark(&dir),
    };
    std::process::exit(code);
}

fn identity() -> i32 {
    let pid = std::process::id();
    let value = serde_json::json!({
        "pid": pid,
        "ppid": parent_pid(pid),
        "hostname": std::env::var("COMPUTERNAME").unwrap_or_default(),
        "user": std::env::var("USERNAME").unwrap_or_default(),
        "cwd": std::env::current_dir().map(|p| p.display().to_string()).unwrap_or_default(),
        "jobId": std::env::var("TOOLBOX_JOB_ID").ok(),
    });
    println!("{value}");
    flush();
    0
}

fn sleep(seconds: u64, child: bool) -> i32 {
    if child {
        std::thread::sleep(Duration::from_millis(200));
        match std::env::current_exe().and_then(|exe| {
            std::process::Command::new(exe)
                .args(["sleep", "--seconds", &seconds.to_string()])
                .spawn()
        }) {
            Ok(c) => {
                println!("child {}", c.id());
                flush();
            }
            Err(e) => {
                eprintln!("cannot spawn child: {e}");
                return 1;
            }
        }
    }
    for i in 1..=seconds {
        println!("tick {i}");
        flush();
        std::thread::sleep(Duration::from_secs(1));
    }
    0
}

fn spam(bytes: u64) -> i32 {
    let chunk = [b'x'; 64 * 1024];
    let mut left = bytes;
    let mut out = std::io::stdout().lock();
    while left > 0 {
        let n = left.min(chunk.len() as u64) as usize;
        if out.write_all(&chunk[..n]).is_err() {
            // Pipe đã đóng: dừng êm, không coi là lỗi của probe.
            return 0;
        }
        left -= n as u64;
    }
    let _ = out.flush();
    0
}

fn mark(dir: &std::path::Path) -> i32 {
    let path = dir.join(format!("{}.mark", std::process::id()));
    if let Err(e) = std::fs::write(&path, b"mark") {
        eprintln!("cannot write {}: {e}", path.display());
        return 1;
    }
    std::thread::sleep(Duration::from_secs(2));
    println!("{}", path.display());
    flush();
    0
}

fn flush() {
    let _ = std::io::stdout().flush();
}

#[cfg(windows)]
fn parent_pid(pid: u32) -> Option<u32> {
    use windows_sys::Win32::Foundation::{CloseHandle, INVALID_HANDLE_VALUE};
    use windows_sys::Win32::System::Diagnostics::ToolHelp::{
        CreateToolhelp32Snapshot, Process32FirstW, Process32NextW, PROCESSENTRY32W, TH32CS_SNAPPROCESS,
    };
    // SAFETY: gọi Win32 với struct khởi tạo zero + dwSize đúng; handle luôn được đóng.
    unsafe {
        let snap = CreateToolhelp32Snapshot(TH32CS_SNAPPROCESS, 0);
        if snap == INVALID_HANDLE_VALUE {
            return None;
        }
        let mut entry: PROCESSENTRY32W = std::mem::zeroed();
        entry.dwSize = std::mem::size_of::<PROCESSENTRY32W>() as u32;
        let mut result = None;
        let mut ok = Process32FirstW(snap, &mut entry);
        while ok != 0 {
            if entry.th32ProcessID == pid {
                result = Some(entry.th32ParentProcessID);
                break;
            }
            ok = Process32NextW(snap, &mut entry);
        }
        CloseHandle(snap);
        result
    }
}

#[cfg(not(windows))]
fn parent_pid(_pid: u32) -> Option<u32> {
    None
}
