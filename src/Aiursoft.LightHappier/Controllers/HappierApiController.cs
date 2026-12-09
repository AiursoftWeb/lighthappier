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
        [FromQuery] int limit = 60,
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

    [HttpPost("sessions/{sessionId}/read-state")]
    [ValidateAntiForgeryToken]
    public async Task<IActionResult> SetReadState(
        [FromRoute] string sessionId,
        [FromBody] HappierSetReadStateRequest? model,
        CancellationToken ct = default)
    {
        if (model is null || !ModelState.IsValid)
        {
            return BadRequest(new HappierErrorResponse
            {
                Error = "Invalid read-state request payload.",
                Code = "invalid_request"
            });
        }

        return await ExecuteApiAsync(
            () => happierService.SetSessionReadStateAsync(sessionId, model, ct),
            "update session read state");
    }

    [HttpPost("sessions/{sessionId}/pin")]
    [ValidateAntiForgeryToken]
    public async Task<IActionResult> SetPin(
        [FromRoute] string sessionId,
        [FromBody] HappierSetPinRequest? model,
        CancellationToken ct = default)
    {
        if (model is null || !ModelState.IsValid)
        {
            return BadRequest(new HappierErrorResponse
            {
                Error = "Invalid pin request payload.",
                Code = "invalid_request"
            });
        }

        return await ExecuteApiAsync(
            () => happierService.SetSessionPinAsync(sessionId, model, ct),
            "pin or unpin session");
    }

    [HttpPost("sessions/{sessionId}/rename")]
    [ValidateAntiForgeryToken]
    public async Task<IActionResult> RenameSession(
        [FromRoute] string sessionId,
        [FromBody] HappierRenameSessionRequest? model,
        CancellationToken ct = default)
    {
        if (model is null || !ModelState.IsValid)
        {
            return BadRequest(new HappierErrorResponse
            {
                Error = "Invalid rename request payload.",
                Code = "invalid_request"
            });
        }

        return await ExecuteApiAsync(
            () => happierService.RenameSessionAsync(sessionId, model, ct),
            "rename session");
    }

    [HttpPost("sessions/{sessionId}/model")]
    [ValidateAntiForgeryToken]
    public async Task<IActionResult> SetModel(
        [FromRoute] string sessionId,
        [FromBody] HappierSetModelRequest? model,
        CancellationToken ct = default)
    {
        if (model is null || !ModelState.IsValid)
        {
            return BadRequest(new HappierErrorResponse
            {
                Error = "Invalid model switch request payload.",
                Code = "invalid_request"
            });
        }

        return await ExecuteApiAsync(
            () => happierService.SetSessionModelAsync(sessionId, model, ct),
            "switch session model");
    }

    [HttpPost("sessions/{sessionId}/abort")]
    [ValidateAntiForgeryToken]
    public async Task<IActionResult> AbortSession(
        [FromRoute] string sessionId,
        CancellationToken ct = default)
    {
        return await ExecuteApiAsync(
            () => happierService.AbortSessionAsync(sessionId, ct),
            "abort active session turn");
    }

    [HttpPost("sessions/{sessionId}/archive")]
    [ValidateAntiForgeryToken]
    public async Task<IActionResult> SetArchive(
        [FromRoute] string sessionId,
        [FromBody] HappierSetArchiveRequest? model,
        CancellationToken ct = default)
    {
        if (model is null || !ModelState.IsValid || model.Archived is null)
        {
            return BadRequest(new HappierErrorResponse
            {
                Error = "Invalid archive request payload.",
                Code = "invalid_request"
            });
        }

        return await ExecuteApiAsync(
            () => happierService.SetSessionArchiveAsync(sessionId, model, ct),
            "archive or unarchive session");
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
