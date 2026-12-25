using Aiursoft.LightHappier.Authorization;
using Aiursoft.LightHappier.Services.Happier;
using Aiursoft.WebTools.Attributes;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;
using Microsoft.Net.Http.Headers;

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
        [FromQuery] int? refreshFromSeq = null,
        CancellationToken ct = default)
    {
        return await ExecuteApiAsync(
            () => happierService.GetRecentMessagesAsync(sessionId, limit, afterSeq, beforeSeq, refreshFromSeq, ct),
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

    [HttpGet("sessions/{sessionId}/pending")]
    public async Task<IActionResult> ListPendingMessages(
        [FromRoute] string sessionId,
        CancellationToken ct = default)
    {
        return await ExecuteApiAsync(
            () => happierService.ListPendingMessagesAsync(sessionId, ct),
            "list pending session messages");
    }

    [HttpPatch("sessions/{sessionId}/pending/{localId}")]
    [ValidateAntiForgeryToken]
    public async Task<IActionResult> UpdatePendingMessage(
        [FromRoute] string sessionId,
        [FromRoute] string localId,
        [FromBody] HappierUpdatePendingMessageRequest? model,
        CancellationToken ct = default)
    {
        if (model is null || !ModelState.IsValid)
        {
            return BadRequest(new HappierErrorResponse
            {
                Error = "Invalid pending message edit payload.",
                Code = "invalid_request"
            });
        }

        return await ExecuteApiAsync(
            () => happierService.UpdatePendingMessageAsync(sessionId, localId, model, ct),
            "update pending session message");
    }

    [HttpPatch("sessions/{sessionId}/pending/{localId}/action")]
    [ValidateAntiForgeryToken]
    public async Task<IActionResult> UpdatePendingMessageAction(
        [FromRoute] string sessionId,
        [FromRoute] string localId,
        [FromBody] HappierUpdatePendingActionRequest? model,
        CancellationToken ct = default)
    {
        if (model is null || !ModelState.IsValid)
        {
            return BadRequest(new HappierErrorResponse
            {
                Error = "Invalid pending message action payload.",
                Code = "invalid_request"
            });
        }

        return await ExecuteApiAsync(
            () => happierService.UpdatePendingMessageActionAsync(sessionId, localId, model, ct),
            "update pending message requested action");
    }

    [HttpDelete("sessions/{sessionId}/pending/{localId}")]
    [ValidateAntiForgeryToken]
    public async Task<IActionResult> DeletePendingMessage(
        [FromRoute] string sessionId,
        [FromRoute] string localId,
        CancellationToken ct = default)
    {
        return await ExecuteApiAsync(
            () => happierService.DeletePendingMessageAsync(sessionId, localId, ct),
            "delete pending session message");
    }

    [HttpPost("sessions/{sessionId}/pending/{localId}/interrupt-and-run")]
    [ValidateAntiForgeryToken]
    public async Task<IActionResult> InterruptAndRunPendingMessage(
        [FromRoute] string sessionId,
        [FromRoute] string localId,
        CancellationToken ct = default)
    {
        return await ExecuteApiAsync(
            () => happierService.InterruptAndRunPendingMessageAsync(sessionId, localId, ct),
            "interrupt and run pending session message");
    }

    [HttpPost("sessions/{sessionId}/pending/{localId}/recover")]
    [ValidateAntiForgeryToken]
    public async Task<IActionResult> RecoverBlockedPendingMessage(
        [FromRoute] string sessionId,
        [FromRoute] string localId,
        [FromBody] HappierRecoverPendingRequest? model,
        CancellationToken ct = default)
    {
        if (model is null || !ModelState.IsValid)
        {
            return BadRequest(new HappierErrorResponse
            {
                Error = "Invalid pending recovery payload.",
                Code = "invalid_request"
            });
        }

        return await ExecuteApiAsync(
            () => happierService.RecoverBlockedPendingMessageAsync(sessionId, localId, model, ct),
            "recover blocked pending session message");
    }

    [HttpPost("sessions/{sessionId}/attachments")]
    [ValidateAntiForgeryToken]
    [RequestSizeLimit(52 * 1024 * 1024)]
    [RequestFormLimits(MultipartBodyLengthLimit = 52 * 1024 * 1024)]
    public async Task<IActionResult> UploadAttachment(
        [FromRoute] string sessionId,
        [FromForm] IFormFile? file,
        [FromForm] string? messageLocalId = null,
        CancellationToken ct = default)
    {
        if (file is null || file.Length <= 0)
        {
            logger.LogWarning("Rejected empty attachment upload for session {SessionId}.", sessionId);
            return BadRequest(new HappierErrorResponse
            {
                Error = "Please choose a non-empty image file to upload.",
                Code = "empty_attachment"
            });
        }

        if (file.Length > HappierAttachmentService.MaxAllowedAttachmentSizeBytes)
        {
            logger.LogWarning(
                "Rejected oversized attachment upload ({SizeBytes} bytes) for session {SessionId}.",
                file.Length,
                sessionId);
            return StatusCode(StatusCodes.Status413PayloadTooLarge, new HappierErrorResponse
            {
                Error = $"Image exceeds the {HappierAttachmentService.MaxAllowedAttachmentSizeBytes / (1024 * 1024)} MB maximum upload limit.",
                Code = "attachment_too_large"
            });
        }

        await using var ms = new MemoryStream((int)file.Length);
        await file.CopyToAsync(ms, ct);
        var bytes = ms.ToArray();

        return await ExecuteApiAsync(
            () => happierService.UploadSessionAttachmentAsync(sessionId, file.FileName, bytes, messageLocalId, ct),
            "upload session attachment");
    }

    [HttpGet("sessions/{sessionId}/attachments")]
    public async Task<IActionResult> DownloadAttachment(
        [FromRoute] string sessionId,
        [FromQuery] string? path,
        CancellationToken ct = default)
    {
        try
        {
            var downloaded = await happierService.DownloadSessionAttachmentAsync(sessionId, path, ct);
            var etag = !string.IsNullOrWhiteSpace(downloaded.Sha256)
                ? $"\"{downloaded.Sha256}\""
                : null;

            Response.Headers.Remove(HeaderNames.Pragma);
            Response.Headers.Remove(HeaderNames.Expires);
            Response.Headers[HeaderNames.CacheControl] = "private, max-age=86400, immutable";
            Response.Headers[HeaderNames.XContentTypeOptions] = "nosniff";
            Response.Headers[HeaderNames.ContentSecurityPolicy] = "default-src 'none'; img-src 'self'; sandbox";
            if (etag is not null)
            {
                Response.Headers[HeaderNames.ETag] = etag;
                if (Request.Headers.TryGetValue(HeaderNames.IfNoneMatch, out var inm) &&
                    inm.Any(v => v is not null && v.Contains(etag, StringComparison.Ordinal)))
                {
                    return StatusCode(StatusCodes.Status304NotModified);
                }
            }

            return File(downloaded.Content, downloaded.MimeType, downloaded.FileName);
        }
        catch (HappierApiException ex)
        {
            logger.LogWarning(
                "Happier API error while downloading session attachment for {SessionId}: HTTP {StatusCode} ({Code}) - {Message}",
                sessionId,
                ex.StatusCode,
                ex.Code,
                ex.Message);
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
            logger.LogWarning(ex, "Upstream Happier network error while downloading session attachment.");
            return StatusCode(502, new HappierErrorResponse
            {
                Error = $"Failed to reach upstream Happier server while downloading attachment: {ex.Message}",
                Code = "upstream_unreachable"
            });
        }
    }

    [HttpPost("sessions/{sessionId}/requests/{requestId}/respond")]
    [ValidateAntiForgeryToken]
    public async Task<IActionResult> RespondToPendingRequest(
        [FromRoute] string sessionId,
        [FromRoute] string requestId,
        [FromBody] HappierRespondRequestInput? model,
        CancellationToken ct = default)
    {
        if (model is null || !ModelState.IsValid)
        {
            return BadRequest(new HappierErrorResponse
            {
                Error = "Invalid pending request response payload.",
                Code = "invalid_request"
            });
        }

        return await ExecuteApiAsync(
            () => happierService.RespondToPendingRequestAsync(sessionId, requestId, model, ct),
            "respond to pending session request");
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

    [HttpPost("sessions/{sessionId}/config-option")]
    [ValidateAntiForgeryToken]
    public async Task<IActionResult> SetConfigOption(
        [FromRoute] string sessionId,
        [FromBody] HappierSetConfigOptionRequest? model,
        CancellationToken ct = default)
    {
        if (model is null || !ModelState.IsValid)
        {
            return BadRequest(new HappierErrorResponse
            {
                Error = "Invalid config option request payload.",
                Code = "invalid_request"
            });
        }

        return await ExecuteApiAsync(
            () => happierService.SetSessionConfigOptionAsync(sessionId, model, ct),
            "update session config option");
    }

    [HttpPost("sessions/{sessionId}/mode")]
    [ValidateAntiForgeryToken]
    public async Task<IActionResult> SetSessionMode(
        [FromRoute] string sessionId,
        [FromBody] HappierSetSessionModeRequest? model,
        CancellationToken ct = default)
    {
        if (model is null || !ModelState.IsValid)
        {
            return BadRequest(new HappierErrorResponse
            {
                Error = "Invalid session mode request payload.",
                Code = "invalid_request"
            });
        }

        return await ExecuteApiAsync(
            () => happierService.SetSessionModeAsync(sessionId, model, ct),
            "switch session mode");
    }

    [HttpPost("sessions/{sessionId}/permission-mode")]
    [ValidateAntiForgeryToken]
    public async Task<IActionResult> SetPermissionMode(
        [FromRoute] string sessionId,
        [FromBody] HappierSetPermissionModeRequest? model,
        CancellationToken ct = default)
    {
        if (model is null || !ModelState.IsValid)
        {
            return BadRequest(new HappierErrorResponse
            {
                Error = "Invalid permission mode request payload.",
                Code = "invalid_request"
            });
        }

        return await ExecuteApiAsync(
            () => happierService.SetSessionPermissionModeAsync(sessionId, model, ct),
            "switch session permission mode");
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
            logger.LogWarning(
                "Happier API error during {Operation}: HTTP {StatusCode} ({Code}) - {Message}",
                operationName,
                ex.StatusCode,
                ex.Code,
                ex.Message);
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
