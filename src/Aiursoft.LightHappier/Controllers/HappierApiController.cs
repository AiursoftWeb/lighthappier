using Aiursoft.LightHappier.Authorization;
using Aiursoft.LightHappier.Services.Happier;
using Aiursoft.WebTools.Attributes;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;

namespace Aiursoft.LightHappier.Controllers;

[Authorize(Policy = AppPermissionNames.TalkWithHappier)]
[Route("api/happier")]
[ResponseCache(NoStore = true, Location = ResponseCacheLocation.None)]
[LimitPerMin(180)]
public class HappierApiController(
    HappierService happierService,
    ILogger<HappierApiController> logger) : ControllerBase
{
    [HttpGet("status")]
    public async Task<IActionResult> Status()
    {
        var status = await happierService.GetStatusAsync();
        return Ok(status);
    }

    [HttpGet("sessions")]
    public async Task<IActionResult> ListSessions(
        [FromQuery] int limit = 40,
        [FromQuery] bool includeArchived = false,
        CancellationToken ct = default)
    {
        return await ExecuteApiAsync(
            () => happierService.ListSessionsAsync(limit, includeArchived, ct),
            "list sessions");
    }

    [HttpGet("sessions/{sessionId}/messages")]
    public async Task<IActionResult> GetMessages(
        [FromRoute] string sessionId,
        [FromQuery] int limit = 12,
        [FromQuery] int? afterSeq = null,
        [FromQuery] int? beforeSeq = null,
        CancellationToken ct = default)
    {
        return await ExecuteApiAsync(
            () => happierService.GetRecentMessagesAsync(sessionId, limit, afterSeq, beforeSeq, ct),
            "read session messages");
    }

    [HttpPost("sessions/{sessionId}/messages")]
    [ValidateAntiForgeryToken]
    public async Task<IActionResult> SendMessage(
        [FromRoute] string sessionId,
        [FromBody] HappierSendMessageRequest? model,
        CancellationToken ct = default)
    {
        if (model is null || !ModelState.IsValid)
        {
            return BadRequest(new HappierErrorResponse
            {
                Error = "Invalid message request payload.",
                Code = "invalid_request"
            });
        }

        return await ExecuteApiAsync(
            () => happierService.SendMessageAsync(sessionId, model, ct),
            "send session message");
    }

    [HttpGet("spawn-targets")]
    public async Task<IActionResult> SpawnTargets(CancellationToken ct = default)
    {
        return await ExecuteApiAsync(
            () => happierService.ListSpawnTargetsAsync(ct),
            "list spawn targets");
    }

    [HttpPost("sessions/spawn")]
    [ValidateAntiForgeryToken]
    public async Task<IActionResult> SpawnSession(
        [FromBody] HappierSpawnSessionRequest? model,
        CancellationToken ct = default)
    {
        if (model is null || !ModelState.IsValid)
        {
            return BadRequest(new HappierErrorResponse
            {
                Error = "Invalid spawn session request payload.",
                Code = "invalid_request"
            });
        }

        return await ExecuteApiAsync(
            () => happierService.SpawnSessionAsync(model, ct),
            "spawn session");
    }

    private async Task<IActionResult> ExecuteApiAsync<T>(Func<Task<T>> action, string operationName)
    {
        try
        {
            var payload = await action();
            return Ok(payload);
        }
        catch (HappierApiException ex)
        {
            return StatusCode(ex.StatusCode, new HappierErrorResponse
            {
                Error = ex.Message,
                Code = ex.Code
            });
        }
        catch (OperationCanceledException) when (HttpContext.RequestAborted.IsCancellationRequested)
        {
            return StatusCode(499, new HappierErrorResponse
            {
                Error = "Request cancelled by client.",
                Code = "client_cancelled"
            });
        }
        catch (Exception ex) when (ex is HttpRequestException or TaskCanceledException or TimeoutException)
        {
            logger.LogWarning(ex, "Upstream Happier network error during {Operation}.", operationName);
            return StatusCode(502, new HappierErrorResponse
            {
                Error = $"Failed to reach upstream Happier server while trying to {operationName}: {ex.Message}",
                Code = "upstream_unreachable"
            });
        }
    }
}
