//! Contract v1 giữa Control Plane (.NET) và Worker (Rust).
//! Sinh từ `platform/contracts/proto/toolbox/worker/v1/worker.proto` bằng protox (không cần protoc).

pub mod toolbox {
    pub mod worker {
        pub mod v1 {
            tonic::include_proto!("toolbox.worker.v1");
        }
    }
}

pub use toolbox::worker::v1;
