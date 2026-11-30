// Composition root: lõi Control Plane + Kestrel hai endpoint + gRPC gateway + HTTP API.
using System.Net;
using ToolBox.ControlPlane;
using ToolBox.ControlPlane.Api;
using ToolBox.ControlPlane.Grpc;
using ToolBox.ControlPlane.Persistence;
using ToolBox.ControlPlane.Security;

var builder = WebApplication.CreateBuilder(args);
// Bản build (không publish) không chép wwwroot ra bin; manifest static web assets trỏ về wwwroot nguồn nhưng
// mặc định chỉ được đọc ở Development. dev-up.ps1 và e2e.ps1 chạy DLL ở Production, nên bật luôn để dashboard có file.
builder.WebHost.UseStaticWebAssets();
builder.Services.AddControlPlaneCore(builder.Configuration);
builder.Services.AddGrpc(o => o.MaxReceiveMessageSize = 4 * 1024 * 1024);

// HTTP API/dashboard: Http1AndHttp2 tại HttpUrl. gRPC: Http2 only (h2c) tại GrpcUrl. Cả hai chỉ loopback (guard trong Validate()).
builder.WebHost.ConfigureKestrel((ctx, kestrel) =>
{
    var options = new ControlPlaneOptions();
    ctx.Configuration.GetSection(ControlPlaneOptions.SectionName).Bind(options);
    options.Validate();
    var http = new Uri(options.HttpUrl);
    var grpc = new Uri(options.GrpcUrl);
    kestrel.Listen(LoopbackOf(http), http.Port, o => o.Protocols = Microsoft.AspNetCore.Server.Kestrel.Core.HttpProtocols.Http1AndHttp2);
    kestrel.Listen(LoopbackOf(grpc), grpc.Port, o => o.Protocols = Microsoft.AspNetCore.Server.Kestrel.Core.HttpProtocols.Http2);
});

var app = builder.Build();

// Khởi tạo sớm để DB, principals.json và dev-keys.txt tồn tại ngay khi khởi động.
app.Services.GetRequiredService<SqliteDatabase>();
var principals = app.Services.GetRequiredService<PrincipalStore>();
app.Logger.LogInformation("Control Plane started. DataDir principals: {Principals}; dev keys: {Keys}",
    principals.PrincipalsPath, principals.DevKeysPath);

// Dashboard tĩnh (wwwroot) tại gốc HTTP; chỉ /api/v1 yêu cầu API key.
app.UseDefaultFiles();
app.UseStaticFiles();
app.UseApiKeyAuth();

var api = app.MapGroup("/api/v1");
api.MapSystemEndpoints();
api.MapEnrollmentEndpoints();
api.MapWorkerEndpoints();
api.MapExecutionEndpoints(app.Services.GetRequiredService<ControlPlaneOptions>());
api.MapWorkflowEndpoints();

app.MapGrpcService<WorkerGatewayService>();

app.Run();

static IPAddress LoopbackOf(Uri uri) =>
    uri.Host == "::1" || uri.Host == "[::1]" ? IPAddress.IPv6Loopback : IPAddress.Loopback;

public partial class Program;
