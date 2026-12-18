using System.Text;
using Aiursoft.LightHappier.Services.Happier;
using Aiursoft.WebTools.Attributes;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;
using Newtonsoft.Json;

namespace Aiursoft.LightHappier.Controllers;

[AllowAnonymous]
[Route("v1")]
[ResponseCache(NoStore = true, Location = ResponseCacheLocation.None)]
[LimitPerMin(180)]
public class OpenAiApiController(
    HappierOpenAiService openAiService,
    HappierService happierService,
    ILogger<OpenAiApiController> logger) : ControllerBase
{
    [HttpGet("models")]
    public async Task<IActionResult> ListModels(CancellationToken ct = default)
    {
        var (config, authError) = await AuthorizeAsync();
        if (authError is not null)
        {
            return authError;
        }

        try
        {
            var models = await openAiService.ListModelsAsync(config!, ct);
            return Ok(models);
        }
        catch (HappierApiException ex)
        {
            return OpenAiError(ex.StatusCode, ex.Message, ex.Code);
        }
        catch (OperationCanceledException) when (HttpContext.RequestAborted.IsCancellationRequested)
        {
            return OpenAiError(499, "Request cancelled by client.", "client_cancelled");
        }
        catch (Exception ex) when (ex is HttpRequestException or TaskCanceledException or TimeoutException)
        {
            logger.LogWarning(ex, "Upstream Happier network error during /v1/models.");
            return OpenAiError(502, $"Failed to reach upstream Happier server: {ex.Message}", "upstream_unreachable", "server_error");
        }
    }

    [HttpPost("chat/completions")]
    public async Task<IActionResult> CreateChatCompletion(
        [FromBody] OpenAiChatCompletionRequest? request,
        CancellationToken ct = default)
    {
        var (config, authError) = await AuthorizeAsync();
        if (authError is not null)
        {
            return authError;
        }

        if (request is null)
        {
            return OpenAiError(400, "Invalid JSON request body.", "invalid_request");
        }

        string sessionId;
        string promptText;
        try
        {
            sessionId = HappierOpenAiService.ResolveTargetSessionId(request.Model, config!.DefaultSessionId);
            promptText = HappierOpenAiService.ExtractLatestUserPrompt(request.Messages);
        }
        catch (HappierApiException ex)
        {
            return OpenAiError(ex.StatusCode, ex.Message, ex.Code);
        }

        var responseModel = string.IsNullOrWhiteSpace(request.Model) ? sessionId : request.Model.Trim();
        var timeout = TimeSpan.FromSeconds(config.ResponseTimeoutSeconds);

        if (request.Stream)
        {
            return await ExecuteStreamingCompletionAsync(sessionId, responseModel, promptText, timeout, ct);
        }

        try
        {
            var result = await openAiService.SendAndAwaitReplyAsync(sessionId, promptText, timeout, ct: ct);
            return Ok(new OpenAiChatCompletionResponse
            {
                Id = result.CompletionId,
                Object = "chat.completion",
                Created = result.CreatedUnixSeconds,
                Model = responseModel,
                Choices =
                [
                    new OpenAiChatChoice
                    {
                        Index = 0,
                        Message = new OpenAiChatMessageOutput
                        {
                            Role = "assistant",
                            Content = result.ReplyText
                        },
                        FinishReason = result.FinishReason
                    }
                ],
                Usage = new OpenAiUsage
                {
                    PromptTokens = EstimateTokens(promptText),
                    CompletionTokens = EstimateTokens(result.ReplyText),
                    TotalTokens = EstimateTokens(promptText) + EstimateTokens(result.ReplyText)
                }
            });
        }
        catch (HappierApiException ex)
        {
            return OpenAiError(ex.StatusCode, ex.Message, ex.Code);
        }
        catch (OperationCanceledException) when (HttpContext.RequestAborted.IsCancellationRequested)
        {
            return OpenAiError(499, "Request cancelled by client.", "client_cancelled");
        }
        catch (Exception ex) when (ex is HttpRequestException or TaskCanceledException or TimeoutException)
        {
            logger.LogWarning(ex, "Upstream Happier network error during /v1/chat/completions for session {SessionId}.", sessionId);
            return OpenAiError(502, $"Failed to reach upstream Happier server: {ex.Message}", "upstream_unreachable", "server_error");
        }
    }

    [HttpPost("sessions/{sessionId}/messages")]
    public async Task<IActionResult> SendSessionMessage(
        [FromRoute] string sessionId,
        [FromBody] HappierSendMessageRequest? request,
        CancellationToken ct = default)
    {
        var (_, authError) = await AuthorizeAsync();
        if (authError is not null)
        {
            return authError;
        }

        if (request is null || !ModelState.IsValid)
        {
            return OpenAiError(400, "Invalid message request payload.", "invalid_request");
        }

        try
        {
            var result = await happierService.SendMessageAsync(sessionId, request, ct);
            return Ok(result);
        }
        catch (HappierApiException ex)
        {
            return OpenAiError(ex.StatusCode, ex.Message, ex.Code);
        }
        catch (OperationCanceledException) when (HttpContext.RequestAborted.IsCancellationRequested)
        {
            return OpenAiError(499, "Request cancelled by client.", "client_cancelled");
        }
        catch (Exception ex) when (ex is HttpRequestException or TaskCanceledException or TimeoutException)
        {
            logger.LogWarning(ex, "Upstream Happier network error during /v1/sessions/{SessionId}/messages.", sessionId);
            return OpenAiError(502, $"Failed to reach upstream Happier server: {ex.Message}", "upstream_unreachable", "server_error");
        }
    }

    private async Task<IActionResult> ExecuteStreamingCompletionAsync(
        string sessionId,
        string responseModel,
        string promptText,
        TimeSpan timeout,
        CancellationToken ct)
    {
        var streamCompletionId = $"chatcmpl-{Guid.NewGuid():N}";
        var created = DateTimeOffset.UtcNow.ToUnixTimeSeconds();
        var streamStarted = false;

        async Task EnsureStreamStartedAsync()
        {
            if (streamStarted)
            {
                return;
            }

            streamStarted = true;
            Response.StatusCode = StatusCodes.Status200OK;
            Response.ContentType = "text/event-stream; charset=utf-8";
            Response.Headers["Cache-Control"] = "no-cache";
            Response.Headers["X-Accel-Buffering"] = "no";

            await WriteSseChunkAsync(new OpenAiChatCompletionChunk
            {
                Id = streamCompletionId,
                Created = created,
                Model = responseModel,
                Choices =
                [
                    new OpenAiChatChunkChoice
                    {
                        Index = 0,
                        Delta = new OpenAiChatChunkDelta { Role = "assistant" },
                        FinishReason = null
                    }
                ]
            }, ct);
        }

        try
        {
            var result = await openAiService.SendAndAwaitReplyAsync(
                sessionId,
                promptText,
                timeout,
                onTextDelta: async delta =>
                {
                    await EnsureStreamStartedAsync();
                    await WriteSseChunkAsync(new OpenAiChatCompletionChunk
                    {
                        Id = streamCompletionId,
                        Created = created,
                        Model = responseModel,
                        Choices =
                        [
                            new OpenAiChatChunkChoice
                            {
                                Index = 0,
                                Delta = new OpenAiChatChunkDelta { Content = delta },
                                FinishReason = null
                            }
                        ]
                    }, ct);
                },
                ct: ct);

            await EnsureStreamStartedAsync();
            await WriteSseChunkAsync(new OpenAiChatCompletionChunk
            {
                Id = streamCompletionId,
                Created = created,
                Model = responseModel,
                Choices =
                [
                    new OpenAiChatChunkChoice
                    {
                        Index = 0,
                        Delta = new OpenAiChatChunkDelta(),
                        FinishReason = result.FinishReason
                    }
                ]
            }, ct);

            await Response.WriteAsync("data: [DONE]\n\n", Encoding.UTF8, ct);
            await Response.Body.FlushAsync(ct);
            return new EmptyResult();
        }
        catch (HappierApiException ex) when (!streamStarted)
        {
            return OpenAiError(ex.StatusCode, ex.Message, ex.Code);
        }
        catch (OperationCanceledException) when (HttpContext.RequestAborted.IsCancellationRequested)
        {
            return new EmptyResult();
        }
        catch (Exception ex) when (!streamStarted && ex is HttpRequestException or TaskCanceledException or TimeoutException)
        {
            logger.LogWarning(ex, "Upstream Happier network error during streaming /v1/chat/completions for session {SessionId}.", sessionId);
            return OpenAiError(502, $"Failed to reach upstream Happier server: {ex.Message}", "upstream_unreachable", "server_error");
        }
    }

    private async Task WriteSseChunkAsync(OpenAiChatCompletionChunk chunk, CancellationToken ct)
    {
        var json = JsonConvert.SerializeObject(chunk);
        await Response.WriteAsync($"data: {json}\n\n", Encoding.UTF8, ct);
        await Response.Body.FlushAsync(ct);
    }

    private async Task<(ResolvedOpenAiConfig? Config, IActionResult? Error)> AuthorizeAsync()
    {
        var config = await openAiService.ResolveConfigAsync();
        if (string.IsNullOrWhiteSpace(config.ApiKey))
        {
            return (null, OpenAiError(
                503,
                "OpenAI-compatible API is disabled. Set Happier:OpenAiApiKey in configuration or Global Settings to enable it.",
                "openai_api_disabled",
                "server_error"));
        }

        var providedKey = HappierOpenAiService.ExtractApiKey(Request);
        if (!HappierOpenAiService.IsAuthorized(providedKey, config.ApiKey))
        {
            return (null, OpenAiError(
                401,
                "Invalid or missing API key. Provide 'Authorization: Bearer <key>'.",
                "invalid_api_key",
                "authentication_error"));
        }

        return (config, null);
    }

    private ObjectResult OpenAiError(int statusCode, string message, string? code, string type = "invalid_request_error") =>
        StatusCode(statusCode, new OpenAiErrorEnvelope
        {
            Error = new OpenAiErrorDetail
            {
                Message = message,
                Type = type,
                Code = code
            }
        });

    private static int EstimateTokens(string text) =>
        string.IsNullOrWhiteSpace(text) ? 0 : Math.Max(1, (text.Length + 3) / 4);
}
