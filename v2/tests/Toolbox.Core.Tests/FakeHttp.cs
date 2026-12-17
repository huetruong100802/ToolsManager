using System.Net;

namespace Toolbox.Core.Tests;

/// <summary>HttpMessageHandler giả: trả lời theo hàm, ghi lại các URL đã gọi.</summary>
internal sealed class FakeHttp(Func<HttpRequestMessage, string> respond) : HttpMessageHandler
{
    public List<Uri> Requests { get; } = [];

    protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken ct)
    {
        Requests.Add(request.RequestUri!);
        return Task.FromResult(new HttpResponseMessage(HttpStatusCode.OK)
        {
            Content = new StringContent(respond(request), System.Text.Encoding.UTF8, "application/json"),
        });
    }

    public static string Fixture(params string[] parts) =>
        File.ReadAllText(Path.Combine([AppContext.BaseDirectory, "fixtures", .. parts]));
}
