//! Mã thoát của Worker (plan §4/§6.2) và kiểu lỗi mang mã thoát.

use std::fmt;

pub const EXIT_OK: i32 = 0;
/// Lỗi chung không thuộc nhóm nào dưới đây (vd không kết nối được lúc enroll).
pub const EXIT_ERROR: i32 = 1;
pub const EXIT_CONFIG: i32 = 2;
pub const EXIT_PROTOCOL: i32 = 3;
pub const EXIT_DENIED: i32 = 4;

#[derive(Debug, Clone)]
pub struct WorkerError {
    pub code: i32,
    /// Rỗng nghĩa là đã in thông báo ra stdout, main không in thêm.
    pub message: String,
}

impl WorkerError {
    pub fn new(code: i32, message: impl Into<String>) -> Self {
        Self { code, message: message.into() }
    }
    pub fn other(message: impl Into<String>) -> Self {
        Self::new(EXIT_ERROR, message)
    }
    pub fn config(message: impl Into<String>) -> Self {
        Self::new(EXIT_CONFIG, message)
    }
    pub fn protocol(message: impl Into<String>) -> Self {
        Self::new(EXIT_PROTOCOL, message)
    }
    pub fn denied(message: impl Into<String>) -> Self {
        Self::new(EXIT_DENIED, message)
    }
    pub fn silent(code: i32) -> Self {
        Self::new(code, "")
    }
}

impl fmt::Display for WorkerError {
    fn fmt(&self, f: &mut fmt::Formatter<'_>) -> fmt::Result {
        f.write_str(&self.message)
    }
}

impl std::error::Error for WorkerError {}
