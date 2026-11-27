using Microsoft.Data.Sqlite;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;
using ToolBox.ControlPlane;
using ToolBox.ControlPlane.Catalog;
using ToolBox.ControlPlane.Execution;
using ToolBox.ControlPlane.Persistence;
using ToolBox.ControlPlane.Security;
using ToolBox.ControlPlane.Workers;

namespace ToolBox.ControlPlane.Tests;

public class OptionsAndGuardTests
{
    [Fact]
    public void Defaults_match_the_plan()
    {
        var o = new ControlPlaneOptions();
        Assert.Equal("http://127.0.0.1:7820", o.HttpUrl);
        Assert.Equal("http://127.0.0.1:7821", o.GrpcUrl);
        Assert.Equal(15, o.HeartbeatTimeoutSeconds);
        Assert.Equal(10, o.AcceptTimeoutSeconds);
        Assert.Equal(300, o.DefaultExpirySeconds);
        Assert.Equal(3600, o.MaxExpirySeconds);
        Assert.Equal(60, o.DefaultTimeoutSeconds);
        Assert.Equal(600, o.MaxTimeoutSeconds);
        Assert.Equal(1048576, o.DefaultMaxOutputBytes);
        Assert.False(o.DevTools);
        Assert.EndsWith(Path.Combine("ToolBox", "platform", "control-plane"), o.DataDir);
        o.Validate();
    }

    [Theory]
    [InlineData("http://127.0.0.1:7820")]
    [InlineData("http://localhost:7820")]
    [InlineData("http://LOCALHOST:7820")]
    [InlineData("http://[::1]:7820")]
    public void Loopback_hosts_are_accepted(string url)
    {
        new ControlPlaneOptions { HttpUrl = url, GrpcUrl = url }.Validate();
    }

    [Theory]
    [InlineData("http://0.0.0.0:7820")]
    [InlineData("http://192.168.1.10:7820")]
    [InlineData("http://10.0.0.5:7820")]
    [InlineData("http://example.com:7820")]
    [InlineData("http://[::]:7820")]
    [InlineData("http://*:7820")]
    [InlineData("http://+:7820")]
    [InlineData("http://127.0.0.2:7820")]
    [InlineData("")]
    [InlineData("not a url")]
    public void Non_loopback_http_url_is_refused(string url)
    {
        var ex = Assert.Throws<InvalidOperationException>(() => new ControlPlaneOptions { HttpUrl = url }.Validate());
        Assert.Contains("HttpUrl", ex.Message);
    }

    [Theory]
    [InlineData("http://0.0.0.0:7821")]
    [InlineData("http://192.168.1.10:7821")]
    [InlineData("http://*:7821")]
    public void Non_loopback_grpc_url_is_refused(string url)
    {
        var ex = Assert.Throws<InvalidOperationException>(() => new ControlPlaneOptions { GrpcUrl = url }.Validate());
        Assert.Contains("GrpcUrl", ex.Message);
    }

    [Fact]
    public void Invalid_numeric_options_are_refused()
    {
        Assert.Throws<InvalidOperationException>(() => new ControlPlaneOptions { HeartbeatTimeoutSeconds = 0 }.Validate());
        Assert.Throws<InvalidOperationException>(() => new ControlPlaneOptions { DefaultTimeoutSeconds = 601 }.Validate());
        Assert.Throws<InvalidOperationException>(() => new ControlPlaneOptions { DefaultExpirySeconds = 4000 }.Validate());
        Assert.Throws<InvalidOperationException>(() => new ControlPlaneOptions { DataDir = " " }.Validate());
    }

    [Fact]
    public void AddControlPlaneCore_throws_at_startup_when_configuration_binds_non_loopback()
    {
        var cfg = new ConfigurationBuilder().AddInMemoryCollection(new Dictionary<string, string?>
        {
            ["ControlPlane:GrpcUrl"] = "http://0.0.0.0:7821",
        }).Build();
        Assert.Throws<InvalidOperationException>(() => new ServiceCollection().AddControlPlaneCore(cfg));
    }

    [Fact]
    public void AddControlPlaneCore_binds_configuration_and_resolves_all_singletons()
    {
        var dir = Path.Combine(Path.GetTempPath(), "tbx-cp-di-" + Guid.NewGuid().ToString("N"));
        try
        {
            var cfg = new ConfigurationBuilder().AddInMemoryCollection(new Dictionary<string, string?>
            {
                ["ControlPlane:DataDir"] = dir,
                ["ControlPlane:DevTools"] = "true",
                ["ControlPlane:HeartbeatTimeoutSeconds"] = "20",
            }).Build();
            var services = new ServiceCollection().AddLogging().AddControlPlaneCore(cfg);
            using var sp = services.BuildServiceProvider();

            var o = sp.GetRequiredService<ControlPlaneOptions>();
            Assert.True(o.DevTools);
            Assert.Equal(20, o.HeartbeatTimeoutSeconds);
            Assert.Same(sp.GetRequiredService<ExecutionStore>(), sp.GetRequiredService<ExecutionStore>());
            _ = sp.GetRequiredService<SqliteDatabase>();
            _ = sp.GetRequiredService<AuditStore>();
            _ = sp.GetRequiredService<WorkerStore>();
            _ = sp.GetRequiredService<EnrollmentStore>();
            _ = sp.GetRequiredService<PrincipalStore>();
            _ = sp.GetRequiredService<PolicyEngine>();
            _ = sp.GetRequiredService<WorkerSessions>();
            Assert.NotEmpty(sp.GetRequiredService<ActionCatalog>().All);
        }
        finally
        {
            SqliteConnection.ClearAllPools();
            try { Directory.Delete(dir, true); } catch (IOException) { }
        }
    }
}
