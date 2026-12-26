using System.Text.Json.Serialization;

namespace AssetRipper.GUI.Web.ExternalProviders;

public sealed class ExternalProviderConfigFile
{
	public int Version { get; set; } = 1;
	public List<ExternalProviderEntry> Providers { get; set; } = [];
}

public sealed class ExternalProviderEntry
{
	public string Id { get; set; } = "";
	public string Name { get; set; } = "";
	public bool Enabled { get; set; } = true;
	public string Command { get; set; } = "";
	public List<string> Args { get; set; } = [];
	public string? WorkingDirectory { get; set; }
	public int TimeoutSeconds { get; set; } = 120;
}

public sealed class ExternalProviderRequest
{
	public int ProtocolVersion { get; set; } = 1;
	public IReadOnlyList<string> Paths { get; set; } = [];
}

public sealed class ExternalProviderResponse
{
	public bool Matched { get; set; }
	public string? Provider { get; set; }
	public string? Message { get; set; }
	public List<ExternalProviderFileRule>? Files { get; set; }
}

public sealed class ExternalProviderFileRule
{
	public string Path { get; set; } = "";
	public string Transform { get; set; } = "";
	public long? Offset { get; set; }
	public string? KeyHex { get; set; }
	public string? IvHex { get; set; }
	public string? CounterEndian { get; set; }
	public long? MaxBytes { get; set; }
	public string? Password { get; set; }
	public string? Salt { get; set; }
	public int? Iterations { get; set; }
	public string? TargetPath { get; set; }
}

public sealed class ExternalProviderTestResult
{
	public string ProviderId { get; init; } = "";
	public string ProviderName { get; init; } = "";
	public string SamplePath { get; init; } = "";
	public bool Success { get; init; }
	public bool Matched { get; init; }
	public string? ReportedProvider { get; init; }
	public string? Message { get; init; }
	public int? ExitCode { get; init; }
	public long ElapsedMs { get; init; }
	public int ValidRuleCount { get; init; }
	public int SkippedRuleCount { get; init; }
	public Dictionary<string, int> TransformCounts { get; init; } = [];
	public string? Stderr { get; init; }
	public string? Error { get; init; }
}

[JsonSourceGenerationOptions(
	WriteIndented = true,
	PropertyNamingPolicy = JsonKnownNamingPolicy.CamelCase,
	PropertyNameCaseInsensitive = true,
	DefaultIgnoreCondition = JsonIgnoreCondition.WhenWritingNull)]
[JsonSerializable(typeof(ExternalProviderConfigFile))]
[JsonSerializable(typeof(ExternalProviderRequest))]
[JsonSerializable(typeof(ExternalProviderResponse))]
internal sealed partial class ExternalProviderJsonContext : JsonSerializerContext
{
}
