using System.Net.WebSockets;
using System.Text;
using Aiursoft.Scanner.Abstractions;
using Newtonsoft.Json;
using Newtonsoft.Json.Linq;

namespace Aiursoft.LightHappier.Services.Happier;

public class HappierSocketRpcClient(ILogger<HappierSocketRpcClient> logger) : IScopedDependency
{
    private const int AckId = 1;

    public static Uri BuildWebSocketUri(string serverUrl)
    {
        if (!Uri.TryCreate(serverUrl.Trim().TrimEnd('/'), UriKind.Absolute, out var baseUri))
        {
            throw new HappierApiException("Invalid Happier server URL.", "invalid_server_url", 500);
        }

        var builder = new UriBuilder(baseUri)
        {
            Scheme = string.Equals(baseUri.Scheme, "https", StringComparison.OrdinalIgnoreCase) ? "wss" : "ws",
            Path = $"{baseUri.AbsolutePath.TrimEnd('/')}/v1/updates/",
            Query = "EIO=4&transport=websocket"
        };
        return builder.Uri;
    }

    public static string BuildConnectPacket(string token, string? sessionId = null)
    {
        var auth = new JObject
        {
            ["token"] = token,
            ["clientType"] = string.IsNullOrWhiteSpace(sessionId) ? "user-scoped" : "session-scoped"
        };
        if (!string.IsNullOrWhiteSpace(sessionId))
        {
            auth["sessionId"] = sessionId;
        }

        return $"40{auth.ToString(Formatting.None)}";
    }

    public static string BuildRpcCallPacket(
        int ackId,
        string method,
        JToken? encodedParams,
        int timeoutMs,
        string? requestId = null,
        JObject? authorization = null)
    {
        var payload = new JObject
        {
            ["method"] = method,
            ["requestId"] = string.IsNullOrWhiteSpace(requestId) ? Guid.NewGuid().ToString() : requestId,
            ["timeoutMs"] = timeoutMs
        };
        if (encodedParams is not null)
        {
            payload["params"] = encodedParams;
        }

        if (authorization is not null)
        {
            payload["authorization"] = authorization;
        }

        var args = new JArray("rpc-call", payload);
        return $"42{ackId}{args.ToString(Formatting.None)}";
    }

    public static string BuildUpdateMetadataPacket(int ackId, string sessionId, int expectedVersion, string metadataWirePayload)
    {
        var payload = new JObject
        {
            ["sid"] = sessionId,
            ["expectedVersion"] = expectedVersion,
            ["metadata"] = metadataWirePayload
        };
        var args = new JArray("update-metadata", payload);
        return $"42{ackId}{args.ToString(Formatting.None)}";
    }

    public static HappierRpcEnvelope? TryParseRpcAckPacket(string packet, int expectedAckId)
    {
        var prefix = $"43{expectedAckId}";
        if (!packet.StartsWith(prefix, StringComparison.Ordinal))
        {
            return null;
        }

        var jsonPayload = packet[prefix.Length..].Trim();
        if (string.IsNullOrEmpty(jsonPayload))
        {
            return new HappierRpcEnvelope { Ok = false, Error = "Empty RPC acknowledgement." };
        }

        var array = JArray.Parse(jsonPayload);
        if (array.Count == 0 || array[0] is not JObject first)
        {
            return new HappierRpcEnvelope { Ok = false, Error = "Unexpected RPC acknowledgement shape." };
        }

        var ok = first["ok"]?.Value<bool>() ?? false;
        string? result = null;
        var resultToken = first["result"];
        if (resultToken is not null && resultToken.Type != JTokenType.Null)
        {
            result = resultToken.Type == JTokenType.String
                ? resultToken.Value<string>()
                : resultToken.ToString(Formatting.None);
        }

        return new HappierRpcEnvelope
        {
            Ok = ok,
            Result = result,
            Error = first["error"]?.Value<string>(),
            ErrorCode = first["errorCode"]?.Value<string>()
        };
    }

    public static HappierMetadataUpdateAck? TryParseUpdateMetadataAckPacket(string packet, int expectedAckId)
    {
        var prefix = $"43{expectedAckId}";
        if (!packet.StartsWith(prefix, StringComparison.Ordinal))
        {
            return null;
        }

        var jsonPayload = packet[prefix.Length..].Trim();
        if (string.IsNullOrEmpty(jsonPayload))
        {
            return new HappierMetadataUpdateAck { Result = "empty_ack" };
        }

        var array = JArray.Parse(jsonPayload);
        if (array.Count == 0 || array[0] is not JObject first)
        {
            return new HappierMetadataUpdateAck { Result = "invalid_ack" };
        }

        return new HappierMetadataUpdateAck
        {
            Result = first["result"]?.Value<string>() ?? string.Empty,
            Version = first["version"]?.Value<int?>(),
            Metadata = first["metadata"]?.Type == JTokenType.String
                ? first["metadata"]!.Value<string>()
                : first["metadata"]?.ToString(Formatting.None)
        };
    }

    public static string? TryParseConnectErrorPacket(string packet)
    {
        if (!packet.StartsWith("44", StringComparison.Ordinal))
        {
            return null;
        }

        var body = packet[2..].Trim();
        if (string.IsNullOrEmpty(body))
        {
            return "Socket.IO connection rejected.";
        }

        try
        {
            var parsed = JObject.Parse(body);
            return parsed["message"]?.Value<string>() ?? body;
        }
        catch
        {
            return body;
        }
    }

    public virtual async Task<HappierRpcEnvelope> CallRpcAsync(
        string serverUrl,
        string token,
        string method,
        JToken? encodedParams,
        string? sessionId = null,
        int timeoutMs = 20000,
        CancellationToken cancellationToken = default,
        JObject? authorization = null)
    {
        var rpcPacket = BuildRpcCallPacket(AckId, method, encodedParams, timeoutMs, authorization: authorization);
        return await ExchangeSingleAckAsync(
            serverUrl: serverUrl,
            token: token,
            sessionId: sessionId,
            outboundPacket: rpcPacket,
            ackParser: frame => TryParseRpcAckPacket(frame, AckId),
            operationLabel: method,
            timeoutMs: timeoutMs,
            cancellationToken: cancellationToken);
    }

    public virtual async Task<HappierMetadataUpdateAck> EmitUpdateMetadataAsync(
        string serverUrl,
        string token,
        string sessionId,
        int expectedVersion,
        string metadataWirePayload,
        int timeoutMs = 6000,
        CancellationToken cancellationToken = default)
    {
        var packet = BuildUpdateMetadataPacket(AckId, sessionId, expectedVersion, metadataWirePayload);
        return await ExchangeSingleAckAsync(
            serverUrl: serverUrl,
            token: token,
            sessionId: sessionId,
            outboundPacket: packet,
            ackParser: frame => TryParseUpdateMetadataAckPacket(frame, AckId),
            operationLabel: "update-metadata",
            timeoutMs: timeoutMs,
            cancellationToken: cancellationToken);
    }

    private async Task<TAck> ExchangeSingleAckAsync<TAck>(
        string serverUrl,
        string token,
        string? sessionId,
        string outboundPacket,
        Func<string, TAck?> ackParser,
        string operationLabel,
        int timeoutMs,
        CancellationToken cancellationToken)
        where TAck : class
    {
        var wsUri = BuildWebSocketUri(serverUrl);
        using var timeoutCts = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
        timeoutCts.CancelAfter(TimeSpan.FromMilliseconds(Math.Max(timeoutMs + 5000, 8000)));
        var ct = timeoutCts.Token;

        using var ws = new ClientWebSocket();
        ws.Options.SetRequestHeader("Authorization", $"Bearer {token}");

        await ws.ConnectAsync(wsUri, ct);

        // 1. Wait for Engine.IO Open ('0{...}') and send Socket.IO Connect ('40{...}')
        var connectedNamespace = false;
        var sentNamespaceConnect = false;

        while (!connectedNamespace)
        {
            var frame = await ReceiveTextMessageAsync(ws, ct);
            if (frame is null)
            {
                throw new HappierApiException("Happier WebSocket closed during handshake.", "socket_closed", 502);
            }

            if (frame.StartsWith('2'))
            {
                await SendTextMessageAsync(ws, $"3{frame[1..]}", ct);
                continue;
            }

            if (frame.StartsWith('0') && !sentNamespaceConnect)
            {
                sentNamespaceConnect = true;
                await SendTextMessageAsync(ws, BuildConnectPacket(token, sessionId), ct);
                continue;
            }

            var connectError = TryParseConnectErrorPacket(frame);
            if (connectError is not null)
            {
                throw new HappierApiException($"Happier Socket.IO rejected connection: {connectError}", "socket_auth_error", 502);
            }

            if (frame.StartsWith("40", StringComparison.Ordinal))
            {
                connectedNamespace = true;
            }
        }

        // 2. Emit Socket.IO event with Ack ID 1
        await SendTextMessageAsync(ws, outboundPacket, ct);

        // 3. Read frames until Ack ('431[...]') arrives
        TAck? parsedAck = null;
        while (parsedAck is null)
        {
            var frame = await ReceiveTextMessageAsync(ws, ct);
            if (frame is null)
            {
                throw new HappierApiException("Happier WebSocket closed before acknowledgement.", "socket_closed", 502);
            }

            if (frame.StartsWith('2'))
            {
                await SendTextMessageAsync(ws, $"3{frame[1..]}", ct);
                continue;
            }

            if (frame.StartsWith('1') || frame.StartsWith("41", StringComparison.Ordinal))
            {
                throw new HappierApiException("Happier server disconnected Socket.IO session.", "socket_disconnected", 502);
            }

            parsedAck = ackParser(frame);
        }

        // 4. Best-effort polite disconnect
        try
        {
            using var closeCts = new CancellationTokenSource(TimeSpan.FromMilliseconds(500));
            await SendTextMessageAsync(ws, "41", closeCts.Token);
            await ws.CloseOutputAsync(WebSocketCloseStatus.NormalClosure, "done", closeCts.Token);
        }
        catch (Exception ex)
        {
            logger.LogDebug(ex, "Ignored WebSocket close error after {Operation}.", operationLabel);
        }

        return parsedAck;
    }

    private static async Task SendTextMessageAsync(ClientWebSocket ws, string text, CancellationToken ct)
    {
        var bytes = Encoding.UTF8.GetBytes(text);
        await ws.SendAsync(bytes, WebSocketMessageType.Text, endOfMessage: true, ct);
    }

    private static async Task<string?> ReceiveTextMessageAsync(ClientWebSocket ws, CancellationToken ct)
    {
        var buffer = new byte[8192];
        using var ms = new MemoryStream();
        while (true)
        {
            var result = await ws.ReceiveAsync(buffer, ct);
            if (result.MessageType == WebSocketMessageType.Close)
            {
                return null;
            }

            ms.Write(buffer, 0, result.Count);
            if (result.EndOfMessage)
            {
                return Encoding.UTF8.GetString(ms.GetBuffer(), 0, (int)ms.Length);
            }
        }
    }
}
