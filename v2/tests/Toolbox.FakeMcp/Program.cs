using System.Text.Json.Nodes;

// MCP server stdio tối giản (JSON-RPC mỗi dòng một thông điệp) với các kiểu hỏng để test HealthChecker (T-211):
//   ok | garbage (in rác ra stdout trước mỗi trả lời) | port-busy | missing-env | unauthorized | hang | exit
var mode = args.Length > 0 ? args[0] : "ok";
switch (mode)
{
    case "port-busy":
        Console.Error.WriteLine("Error: listen EADDRINUSE: address already in use :::3000");
        return 1;
    case "missing-env":
        Console.Error.WriteLine("Error: BRAVE_API_KEY environment variable is required");
        return 1;
    case "unauthorized":
        Console.Error.WriteLine("Request failed with status code 401 Unauthorized");
        return 1;
    case "exit":
        Console.Error.WriteLine("boom: something broke");
        return 3;
}

var stdout = Console.Out;
string? line;
while ((line = Console.In.ReadLine()) is not null)
{
    if (mode == "hang") continue;
    var msg = JsonNode.Parse(line)!.AsObject();
    if (msg["id"] is not { } id) continue; // notification
    var method = (string?)msg["method"];
    JsonNode? result = method switch
    {
        "initialize" => new JsonObject
        {
            ["protocolVersion"] = (string?)msg["params"]?["protocolVersion"] ?? "2025-06-18",
            ["capabilities"] = new JsonObject { ["tools"] = new JsonObject() },
            ["serverInfo"] = new JsonObject { ["name"] = "fake", ["version"] = "1.0.0" },
        },
        "tools/list" => new JsonObject
        {
            ["tools"] = new JsonArray(new JsonObject { ["name"] = "echo", ["description"] = "Echo", ["inputSchema"] = new JsonObject { ["type"] = "object" } }),
        },
        _ => null!,
    };
    if (result is null)
    {
        // Phương thức không biết (vd. probe server/discover của SDK): lỗi JSON-RPC -32601 như server thật.
        stdout.WriteLine(new JsonObject { ["jsonrpc"] = "2.0", ["id"] = id.DeepClone(),
            ["error"] = new JsonObject { ["code"] = -32601, ["message"] = "Method not found" } }.ToJsonString());
        stdout.Flush();
        continue;
    }
    if (mode == "garbage") stdout.WriteLine("Server started! Listening...");
    stdout.WriteLine(new JsonObject { ["jsonrpc"] = "2.0", ["id"] = id.DeepClone(), ["result"] = result }.ToJsonString());
    stdout.Flush();
}
return 0;
