//! `identity.json`, hostId và đếm job trong journal (plan §6.2).

use crate::error::WorkerError;
use clap::ValueEnum;
use serde::{Deserialize, Serialize};
use std::collections::HashSet;
use std::path::{Path, PathBuf};
use worker_protocol::v1::WorkerContext;

#[derive(Debug, Clone, Copy, PartialEq, Eq, ValueEnum, Serialize, Deserialize)]
#[serde(rename_all = "lowercase")]
pub enum WorkerCtx {
    Interactive,
    Background,
}

impl WorkerCtx {
    pub fn as_str(self) -> &'static str {
        match self {
            WorkerCtx::Interactive => "interactive",
            WorkerCtx::Background => "background",
        }
    }
    pub fn to_proto(self) -> WorkerContext {
        match self {
            WorkerCtx::Interactive => WorkerContext::Interactive,
            WorkerCtx::Background => WorkerContext::Background,
        }
    }
}

#[derive(Debug, Clone, Serialize, Deserialize)]
#[serde(rename_all = "camelCase")]
pub struct Identity {
    pub worker_id: String,
    pub credential: String,
    pub server: String,
    pub context: WorkerCtx,
    pub host_id: String,
}

pub fn identity_path(data_dir: &Path) -> PathBuf {
    data_dir.join("identity.json")
}

pub fn journal_path(data_dir: &Path) -> PathBuf {
    data_dir.join("journal.jsonl")
}

impl Identity {
    /// `Ok(None)` khi chưa enroll; lỗi parse là lỗi cấu hình (exit 2).
    pub fn load(data_dir: &Path) -> Result<Option<Identity>, WorkerError> {
        let path = identity_path(data_dir);
        let text = match std::fs::read_to_string(&path) {
            Ok(t) => t,
            Err(e) if e.kind() == std::io::ErrorKind::NotFound => return Ok(None),
            Err(e) => return Err(WorkerError::config(format!("cannot read {}: {e}", path.display()))),
        };
        serde_json::from_str(&text)
            .map(Some)
            .map_err(|e| WorkerError::config(format!("invalid {}: {e}", path.display())))
    }

    /// Ghi nguyên tử (tmp + rename) để crash giữa chừng không để lại file cắt dở.
    pub fn save(&self, data_dir: &Path) -> Result<(), WorkerError> {
        std::fs::create_dir_all(data_dir)
            .map_err(|e| WorkerError::config(format!("cannot create {}: {e}", data_dir.display())))?;
        let path = identity_path(data_dir);
        let tmp = data_dir.join("identity.json.tmp");
        let text = serde_json::to_string_pretty(self).map_err(|e| WorkerError::other(e.to_string()))?;
        std::fs::write(&tmp, text)
            .and_then(|_| std::fs::rename(&tmp, &path))
            .map_err(|e| WorkerError::other(format!("cannot write {}: {e}", path.display())))
    }

    /// JSON cho `status`: không bao giờ chứa credential.
    pub fn status_json(&self, data_dir: &Path, journal_jobs: usize) -> serde_json::Value {
        serde_json::json!({
            "enrolled": true,
            "workerId": self.worker_id,
            "server": self.server,
            "context": self.context.as_str(),
            "hostId": self.host_id,
            "dataDir": data_dir.display().to_string(),
            "journalJobs": journal_jobs,
        })
    }
}

/// Số job khác nhau trong journal. Dòng hỏng (vd dòng cuối do crash) bị bỏ qua.
pub fn count_journal_jobs(data_dir: &Path) -> usize {
    let Ok(text) = std::fs::read_to_string(journal_path(data_dir)) else {
        return 0;
    };
    count_jobs_in(&text)
}

fn count_jobs_in(text: &str) -> usize {
    let mut jobs = HashSet::new();
    for line in text.lines().filter(|l| !l.trim().is_empty()) {
        if let Ok(v) = serde_json::from_str::<serde_json::Value>(line) {
            if let Some(job) = v.get("job").and_then(|j| j.as_str()) {
                jobs.insert(job.to_string());
            }
        }
    }
    jobs.len()
}

/// hostId: MachineGuid (HKLM\SOFTWARE\Microsoft\Cryptography); lỗi thì UUID lưu ở `<data>/host_id`.
pub fn host_id(data_dir: &Path) -> Result<String, WorkerError> {
    if let Some(guid) = machine_guid() {
        return Ok(guid);
    }
    let path = data_dir.join("host_id");
    if let Ok(text) = std::fs::read_to_string(&path) {
        let t = text.trim();
        if !t.is_empty() {
            return Ok(t.to_string());
        }
    }
    let id = uuid::Uuid::new_v4().to_string();
    std::fs::create_dir_all(data_dir)
        .and_then(|_| std::fs::write(&path, &id))
        .map_err(|e| WorkerError::config(format!("cannot write {}: {e}", path.display())))?;
    Ok(id)
}

#[cfg(windows)]
fn machine_guid() -> Option<String> {
    use std::ptr::null_mut;
    use windows_sys::Win32::System::Registry::{
        RegGetValueW, HKEY_LOCAL_MACHINE, RRF_RT_REG_SZ, RRF_SUBKEY_WOW6464KEY,
    };
    let subkey: Vec<u16> = "SOFTWARE\\Microsoft\\Cryptography\0".encode_utf16().collect();
    let value: Vec<u16> = "MachineGuid\0".encode_utf16().collect();
    let flags = RRF_RT_REG_SZ | RRF_SUBKEY_WOW6464KEY;
    // SAFETY: con trỏ trỏ tới buffer sống suốt lời gọi; kích thước tính theo byte đúng quy ước Win32.
    unsafe {
        let mut size: u32 = 0;
        let rc = RegGetValueW(
            HKEY_LOCAL_MACHINE,
            subkey.as_ptr(),
            value.as_ptr(),
            flags,
            null_mut(),
            null_mut(),
            &mut size,
        );
        if rc != 0 || size == 0 {
            return None;
        }
        let mut buf = vec![0u16; (size as usize).div_ceil(2) + 1];
        let mut size2 = (buf.len() * 2) as u32;
        let rc = RegGetValueW(
            HKEY_LOCAL_MACHINE,
            subkey.as_ptr(),
            value.as_ptr(),
            flags,
            null_mut(),
            buf.as_mut_ptr().cast(),
            &mut size2,
        );
        if rc != 0 {
            return None;
        }
        let len = (size2 as usize / 2).min(buf.len());
        let s = String::from_utf16_lossy(&buf[..len]);
        let s = s.trim_end_matches('\0').trim().to_string();
        (!s.is_empty()).then_some(s)
    }
}

#[cfg(not(windows))]
fn machine_guid() -> Option<String> {
    None
}

#[cfg(test)]
mod tests {
    use super::*;

    fn temp_dir(name: &str) -> PathBuf {
        let d = std::env::temp_dir().join(format!("tbx-{name}-{}", uuid::Uuid::new_v4()));
        std::fs::create_dir_all(&d).unwrap();
        d
    }

    #[test]
    fn save_load_roundtrip_uses_camel_case() {
        let dir = temp_dir("id");
        let id = Identity {
            worker_id: "w1".into(),
            credential: "secret-cred".into(),
            server: "http://127.0.0.1:7821".into(),
            context: WorkerCtx::Background,
            host_id: "h1".into(),
        };
        id.save(&dir).unwrap();
        let raw = std::fs::read_to_string(identity_path(&dir)).unwrap();
        assert!(raw.contains("\"workerId\"") && raw.contains("\"hostId\"") && raw.contains("\"background\""));
        let back = Identity::load(&dir).unwrap().unwrap();
        assert_eq!(back.worker_id, "w1");
        assert_eq!(back.context, WorkerCtx::Background);
        let _ = std::fs::remove_dir_all(&dir);
    }

    #[test]
    fn load_missing_is_none_and_corrupt_is_config_error() {
        let dir = temp_dir("id2");
        assert!(Identity::load(&dir).unwrap().is_none());
        std::fs::write(identity_path(&dir), "{not json").unwrap();
        assert_eq!(Identity::load(&dir).unwrap_err().code, crate::error::EXIT_CONFIG);
        let _ = std::fs::remove_dir_all(&dir);
    }

    #[test]
    fn status_json_never_contains_credential() {
        let id = Identity {
            worker_id: "w1".into(),
            credential: "secret-cred".into(),
            server: "s".into(),
            context: WorkerCtx::Interactive,
            host_id: "h".into(),
        };
        let text = id.status_json(Path::new("d"), 3).to_string();
        assert!(!text.contains("secret-cred") && !text.contains("credential"));
        assert!(text.contains("\"journalJobs\":3"));
    }

    #[test]
    fn journal_count_skips_corrupt_lines_and_dedupes_jobs() {
        let text = "{\"t\":\"accepted\",\"job\":\"a\"}\n{\"t\":\"running\",\"job\":\"a\"}\n{\"t\":\"accepted\",\"job\":\"b\"}\n{\"t\":\"term";
        assert_eq!(count_jobs_in(text), 2);
    }

    #[test]
    fn host_id_is_non_empty() {
        let dir = temp_dir("host");
        assert!(!host_id(&dir).unwrap().is_empty());
        let _ = std::fs::remove_dir_all(&dir);
    }
}
