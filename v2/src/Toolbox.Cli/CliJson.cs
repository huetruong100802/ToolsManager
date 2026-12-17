using System.Text.Json.Serialization;
using Toolbox.Core.Health;

namespace Toolbox.Cli;

/// <summary>JSON sinh sẵn (source generator) cho đầu ra <c>--json</c>; bắt buộc dưới NativeAOT.</summary>
[JsonSourceGenerationOptions(WriteIndented = false, PropertyNamingPolicy = JsonKnownNamingPolicy.CamelCase)]
[JsonSerializable(typeof(HealthResult))]
internal sealed partial class CliJson : JsonSerializerContext;
