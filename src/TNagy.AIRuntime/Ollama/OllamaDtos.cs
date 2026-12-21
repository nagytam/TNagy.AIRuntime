using System.Text.Json.Serialization;

namespace TNagy.AIRuntime.Ollama;

// Wire types for the Ollama management API. Chat and embeddings use the OpenAI-compatible /v1 API via Microsoft.Extensions.AI.
// Property names are mapped to snake_case by the JSON context.

internal sealed class OllamaVersionResponse
{
    public string? Version { get; set; }
}

internal sealed class OllamaTagsResponse
{
    public List<OllamaModelEntry>? Models { get; set; }
}

internal sealed class OllamaModelEntry
{
    public string Name { get; set; } = string.Empty;
    public long Size { get; set; }
    public DateTimeOffset? ModifiedAt { get; set; }
    public string? Digest { get; set; }
    public OllamaModelDetails? Details { get; set; }
}

internal sealed class OllamaModelDetails
{
    public string? Family { get; set; }
    public string? ParameterSize { get; set; }
    public string? QuantizationLevel { get; set; }
}

internal sealed class OllamaModelRequest
{
    public string Model { get; set; } = string.Empty;
}

internal sealed class OllamaPullRequest
{
    public string Model { get; set; } = string.Empty;
    public bool Stream { get; set; }
}

internal sealed class OllamaPullLine
{
    public string? Status { get; set; }
    public long? Total { get; set; }
    public long? Completed { get; set; }
    public string? Error { get; set; }
}

internal sealed class OllamaErrorResponse
{
    public string? Error { get; set; }
}

[JsonSourceGenerationOptions(
    PropertyNamingPolicy = JsonKnownNamingPolicy.SnakeCaseLower,
    DefaultIgnoreCondition = JsonIgnoreCondition.WhenWritingNull)]
[JsonSerializable(typeof(OllamaVersionResponse))]
[JsonSerializable(typeof(OllamaTagsResponse))]
[JsonSerializable(typeof(OllamaModelRequest))]
[JsonSerializable(typeof(OllamaPullRequest))]
[JsonSerializable(typeof(OllamaPullLine))]
[JsonSerializable(typeof(OllamaErrorResponse))]
internal sealed partial class OllamaJsonContext : JsonSerializerContext
{
}
