fn main() -> Result<(), Box<dyn std::error::Error>> {
    let proto_root = "../../../contracts/proto";
    let fds = protox::compile(["toolbox/worker/v1/worker.proto"], [proto_root])?;
    // build_transport(false): rpc `Connect` đụng tên constructor `connect` của client sinh sẵn; dùng `WorkerGatewayClient::new(channel)`.
    tonic_prost_build::configure().build_transport(false).compile_fds(fds)?;
    println!("cargo:rerun-if-changed={proto_root}/toolbox/worker/v1/worker.proto");
    println!("cargo:rerun-if-changed=build.rs");
    Ok(())
}
