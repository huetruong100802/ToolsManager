//! Windows Job Object bao quanh process con (plan §6.4): giết cả cây khi timeout/cancel và khi Worker chết
//! (`JOB_OBJECT_LIMIT_KILL_ON_JOB_CLOSE`: đóng handle cuối cùng là giết mọi process còn trong job).

#[cfg(windows)]
mod imp {
    use std::ffi::c_void;
    use windows_sys::Win32::Foundation::{CloseHandle, HANDLE};
    use windows_sys::Win32::System::JobObjects::{
        AssignProcessToJobObject, CreateJobObjectW, JobObjectExtendedLimitInformation, SetInformationJobObject,
        TerminateJobObject, JOBOBJECT_EXTENDED_LIMIT_INFORMATION, JOB_OBJECT_LIMIT_KILL_ON_JOB_CLOSE,
    };

    pub struct JobObject(HANDLE);

    // SAFETY: handle của Job Object dùng được từ mọi thread; mọi thao tác chỉ qua &self và API Win32 an toàn đa luồng.
    unsafe impl Send for JobObject {}
    unsafe impl Sync for JobObject {}

    impl JobObject {
        pub fn new() -> std::io::Result<JobObject> {
            // SAFETY: tham số null hợp lệ (job vô danh, security mặc định).
            let h = unsafe { CreateJobObjectW(std::ptr::null(), std::ptr::null()) };
            if h.is_null() {
                return Err(std::io::Error::last_os_error());
            }
            let job = JobObject(h);
            // SAFETY: struct zero-init hợp lệ; truyền đúng kích thước.
            let mut info: JOBOBJECT_EXTENDED_LIMIT_INFORMATION = unsafe { std::mem::zeroed() };
            info.BasicLimitInformation.LimitFlags = JOB_OBJECT_LIMIT_KILL_ON_JOB_CLOSE;
            let ok = unsafe {
                SetInformationJobObject(
                    h,
                    JobObjectExtendedLimitInformation,
                    &info as *const _ as *const c_void,
                    std::mem::size_of::<JOBOBJECT_EXTENDED_LIMIT_INFORMATION>() as u32,
                )
            };
            if ok == 0 {
                return Err(std::io::Error::last_os_error()); // Drop đóng handle
            }
            Ok(job)
        }

        pub fn assign(&self, process: *mut c_void) -> std::io::Result<()> {
            // SAFETY: `process` là handle process còn sống do tokio giữ.
            if unsafe { AssignProcessToJobObject(self.0, process as HANDLE) } == 0 {
                return Err(std::io::Error::last_os_error());
            }
            Ok(())
        }

        pub fn terminate(&self) -> std::io::Result<()> {
            // SAFETY: handle job hợp lệ đến khi Drop.
            if unsafe { TerminateJobObject(self.0, 1) } == 0 {
                return Err(std::io::Error::last_os_error());
            }
            Ok(())
        }
    }

    impl Drop for JobObject {
        fn drop(&mut self) {
            // Đóng handle => KILL_ON_JOB_CLOSE giết mọi process còn lại trong job.
            unsafe { CloseHandle(self.0) };
        }
    }
}

#[cfg(not(windows))]
mod imp {
    use std::ffi::c_void;

    /// Stub cho nền tảng không phải Windows (Worker G1 chỉ hỗ trợ Windows): không thể bảo đảm giết cả cây.
    pub struct JobObject;

    impl JobObject {
        pub fn new() -> std::io::Result<JobObject> {
            Err(std::io::Error::other("job objects are only supported on Windows"))
        }
        pub fn assign(&self, _process: *mut c_void) -> std::io::Result<()> {
            Err(std::io::Error::other("job objects are only supported on Windows"))
        }
        pub fn terminate(&self) -> std::io::Result<()> {
            Err(std::io::Error::other("job objects are only supported on Windows"))
        }
    }
}

pub use imp::JobObject;
