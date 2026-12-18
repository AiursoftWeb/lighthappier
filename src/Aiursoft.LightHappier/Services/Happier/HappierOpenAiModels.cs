using Newtonsoft.Json;
using Newtonsoft.Json.Linq;

namespace Aiursoft.LightHappier.Services.Happier;

public sealed class OpenAiChatCompletionRequest
{
    [JsonProperty("model")]
    public string? Model { get; set; }

    [JsonProperty("messages")]
    public List<OpenAiChatMessageInput>? Messages { get; set; }

    [JsonProperty("stream")]
    public bool Stream { get; set; }

    [JsonProperty("user")]
    public string? User { get; set; }
}

public sealed class OpenAiChatMessageInput
{
    [JsonProperty("role")]
    public string Role { get; set; } = string.Empty;

    [JsonProperty("content")]
    public JToken? Content { get; set; }
}

public sealed class OpenAiModelListResponse
{
    [JsonProperty("object")]
    public string Object { get; init; } = "list";

    [JsonProperty("data")]
    public List<OpenAiModelItem> Data { get; init; } = [];
}

public sealed class OpenAiModelItem
{
    [JsonProperty("id")]
    public string Id { get; init; } = string.Empty;

    [JsonProperty("object")]
    public string Object { get; init; } = "model";

    [JsonProperty("created")]
    public long Created { get; init; }

    [JsonProperty("owned_by")]
    public string OwnedBy { get; init; } = "lighthappier";

    [JsonProperty("title", NullValueHandling = NullValueHandling.Ignore)]
    public string? Title { get; init; }
}

public sealed class OpenAiChatCompletionResponse
{
    [JsonProperty("id")]
    public string Id { get; init; } = string.Empty;

    [JsonProperty("object")]
    public string Object { get; init; } = "chat.completion";

    [JsonProperty("created")]
    public long Created { get; init; }

    [JsonProperty("model")]
    public string Model { get; init; } = string.Empty;

    [JsonProperty("choices")]
    public List<OpenAiChatChoice> Choices { get; init; } = [];

    [JsonProperty("usage")]
    public OpenAiUsage Usage { get; init; } = new();
}

public sealed class OpenAiChatChoice
{
    [JsonProperty("index")]
    public int Index { get; init; }

    [JsonProperty("message")]
    public OpenAiChatMessageOutput Message { get; init; } = new();

    [JsonProperty("finish_reason")]
    public string FinishReason { get; init; } = "stop";
}

public sealed class OpenAiChatMessageOutput
{
    [JsonProperty("role")]
    public string Role { get; init; } = "assistant";

    [JsonProperty("content")]
    public string Content { get; init; } = string.Empty;
}

public sealed class OpenAiUsage
{
    [JsonProperty("prompt_tokens")]
    public int PromptTokens { get; init; }

    [JsonProperty("completion_tokens")]
    public int CompletionTokens { get; init; }

    [JsonProperty("total_tokens")]
    public int TotalTokens { get; init; }
}

public sealed class OpenAiChatCompletionChunk
{
    [JsonProperty("id")]
    public string Id { get; init; } = string.Empty;

    [JsonProperty("object")]
    public string Object { get; init; } = "chat.completion.chunk";

    [JsonProperty("created")]
    public long Created { get; init; }

    [JsonProperty("model")]
    public string Model { get; init; } = string.Empty;

    [JsonProperty("choices")]
    public List<OpenAiChatChunkChoice> Choices { get; init; } = [];
}

public sealed class OpenAiChatChunkChoice
{
    [JsonProperty("index")]
    public int Index { get; init; }

    [JsonProperty("delta")]
    public OpenAiChatChunkDelta Delta { get; init; } = new();

    [JsonProperty("finish_reason")]
    public string? FinishReason { get; init; }
}

public sealed class OpenAiChatChunkDelta
{
    [JsonProperty("role", NullValueHandling = NullValueHandling.Ignore)]
    public string? Role { get; init; }

    [JsonProperty("content", NullValueHandling = NullValueHandling.Ignore)]
    public string? Content { get; init; }
}

public sealed class OpenAiErrorEnvelope
{
    [JsonProperty("error")]
    public required OpenAiErrorDetail Error { get; init; }
}

public sealed class OpenAiErrorDetail
{
    [JsonProperty("message")]
    public string Message { get; init; } = string.Empty;

    [JsonProperty("type")]
    public string Type { get; init; } = "invalid_request_error";

    [JsonProperty("code", NullValueHandling = NullValueHandling.Ignore)]
    public string? Code { get; init; }
}

public sealed class ResolvedOpenAiConfig
{
    public required string ApiKey { get; init; }
    public required string DefaultSessionId { get; init; }
    public required int ResponseTimeoutSeconds { get; init; }
}

public sealed class OpenAiTurnResult
{
    public required string CompletionId { get; init; }
    public required long CreatedUnixSeconds { get; init; }
    public required string ReplyText { get; init; }
    public required string FinishReason { get; init; }
}
