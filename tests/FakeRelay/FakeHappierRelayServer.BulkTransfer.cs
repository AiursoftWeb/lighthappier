using System.Collections.Concurrent;
using System.Security.Cryptography;
using Aiursoft.LightHappier.Services.Happier;
using Newtonsoft.Json.Linq;

namespace Aiursoft.LightHappier.Tests.FakeRelay;

public sealed partial class FakeHappierRelayServer
{
    public bool SimulateSessionBulkTransferUnavailable { get; set; }
    public bool SimulateSessionBulkTransferTimeout { get; set; }
    public bool SimulateMachineBulkTransferUnavailable { get; set; }
    public int BulkTransferChunkSizeBytes { get; set; } = 1024;
    public int BulkDownloadHitCount;
    public ConcurrentDictionary<string, byte[]> UploadedFiles { get; } = new(StringComparer.Ordinal);

    private sealed class ActiveUploadSession
    {
        public required string WorkspaceRootPath { get; init; }
        public required string RelativePath { get; init; }
        public required byte[] RecipientSeed { get; init; }
        public MemoryStream Buffer { get; } = new();
        public int ExpectedNextIndex { get; set; }
    }

    private sealed class ActiveDownloadSession
    {
        public required byte[] Content { get; init; }
        public required string RecipientPublicKeyBase64 { get; init; }
        public required int ChunkSizeBytes { get; init; }
    }

    private readonly ConcurrentDictionary<string, ActiveUploadSession> _activeUploads = new(StringComparer.Ordinal);
    private readonly ConcurrentDictionary<string, ActiveDownloadSession> _activeDownloads = new(StringComparer.Ordinal);

    public string SeedHistoricalAttachmentMessage(
        string sessionId,
        string userText,
        string fileName,
        string mimeType,
        byte[] fileBytes)
    {
        var s = _sessions[sessionId];
        var localId = $"hist-{Guid.NewGuid():N}";
        var relPath = $".happier/uploads/messages/{localId}/deadbeef-{fileName}";
        var workspaceRoot = (s.PlainMetadata["path"]?.Value<string>() ?? "/tmp").TrimEnd('/');
        UploadedFiles[$"{workspaceRoot}/{relPath}"] = fileBytes.ToArray();

        var sha256 = Convert.ToHexStringLower(SHA256.HashData(fileBytes));
        var validated = new List<HappierUploadedAttachmentInput>
        {
            new()
            {
                Name = fileName,
                Path = relPath,
                MimeType = mimeType,
                SizeBytes = fileBytes.Length,
                Sha256 = sha256
            }
        };

        var composedText = HappierAttachmentService.ComposeUserMessageWithAttachments(userText, validated);
        var meta = new JObject
        {
            ["sentFrom"] = "cli",
            ["source"] = "ui",
            ["permissionMode"] = "yolo"
        };
        HappierAttachmentService.PopulateAttachmentMetadata(meta, validated);

        AppendEncryptedMessage(
            s,
            new JObject
            {
                ["role"] = "user",
                ["content"] = new JObject
                {
                    ["type"] = "text",
                    ["text"] = composedText
                },
                ["meta"] = meta
            },
            localId);

        return relPath;
    }

    public string SeedAgentSessionMediaMessage(
        string sessionId,
        string? agentText,
        string fileName,
        string mimeType,
        byte[] fileBytes,
        string category = "generated",
        string metaKey = "happier",
        int? width = null,
        int? height = null,
        string? description = null,
        string? unavailableCode = null)
    {
        var s = _sessions[sessionId];
        var folder = string.Equals(category, "tool-artifact", StringComparison.Ordinal)
            ? "artifacts"
            : "generated";
        var itemId = $"media-{Guid.NewGuid():N}"[..16];
        var relPath = $".happier/uploads/{folder}/{itemId}/{fileName}";
        var workspaceRoot = (s.PlainMetadata["path"]?.Value<string>() ?? "/tmp").TrimEnd('/');
        UploadedFiles[$"{workspaceRoot}/{relPath}"] = fileBytes.ToArray();

        var sha256 = Convert.ToHexStringLower(SHA256.HashData(fileBytes));
        var mediaItem = new JObject
        {
            ["id"] = itemId,
            ["role"] = "output",
            ["category"] = category,
            ["mediaKind"] = "image",
            ["mimeType"] = mimeType,
            ["name"] = fileName,
            ["path"] = relPath,
            ["sizeBytes"] = fileBytes.Length,
            ["sha256"] = sha256,
            ["origin"] = new JObject
            {
                ["source"] = string.Equals(category, "tool-artifact", StringComparison.Ordinal)
                    ? "tool-output"
                    : "provider-generated"
            }
        };
        if (width.HasValue)
        {
            mediaItem["width"] = width.Value;
        }

        if (height.HasValue)
        {
            mediaItem["height"] = height.Value;
        }

        if (!string.IsNullOrWhiteSpace(description))
        {
            mediaItem["description"] = description;
        }

        var payload = new JObject
        {
            ["media"] = new JArray(mediaItem)
        };
        if (!string.IsNullOrWhiteSpace(unavailableCode))
        {
            payload["unavailable"] = new JArray(new JObject
            {
                ["id"] = $"unavail-{itemId}",
                ["role"] = "output",
                ["category"] = category,
                ["mediaKind"] = "image",
                ["code"] = unavailableCode,
                ["origin"] = new JObject
                {
                    ["source"] = "tool-output"
                }
            });
        }

        var meta = new JObject
        {
            [metaKey] = new JObject
            {
                ["kind"] = "session_media.v1",
                ["payload"] = payload
            }
        };

        var content = string.IsNullOrWhiteSpace(agentText)
            ? new JObject
            {
                ["type"] = "acp",
                ["data"] = new JObject
                {
                    ["type"] = "tool-result",
                    ["output"] = "ok"
                }
            }
            : new JObject
            {
                ["type"] = "acp",
                ["data"] = new JObject
                {
                    ["type"] = "message",
                    ["message"] = agentText
                }
            };

        AppendEncryptedMessage(
            s,
            new JObject
            {
                ["role"] = "agent",
                ["content"] = content,
                ["meta"] = meta
            });

        return relPath;
    }

    public string SeedHistoricalFileAttachmentMessage(
        string sessionId,
        string userText,
        string fileName,
        string mimeType,
        byte[] fileBytes)
    {
        var s = _sessions[sessionId];
        var localId = $"hist-file-{Guid.NewGuid():N}";
        var relPath = $".happier/uploads/messages/{localId}/deadbeef-{fileName}";
        var workspaceRoot = (s.PlainMetadata["path"]?.Value<string>() ?? "/tmp").TrimEnd('/');
        UploadedFiles[$"{workspaceRoot}/{relPath}"] = fileBytes.ToArray();

        var sha256 = Convert.ToHexStringLower(SHA256.HashData(fileBytes));
        var meta = new JObject
        {
            ["sentFrom"] = "cli",
            ["happierAttachments"] = new JObject
            {
                ["kind"] = "attachments.v1",
                ["payload"] = new JObject
                {
                    ["attachments"] = new JArray(new JObject
                    {
                        ["name"] = fileName,
                        ["path"] = relPath,
                        ["mimeType"] = mimeType,
                        ["sizeBytes"] = fileBytes.Length,
                        ["sha256"] = sha256
                    })
                }
            }
        };

        AppendEncryptedMessage(
            s,
            new JObject
            {
                ["role"] = "user",
                ["content"] = new JObject
                {
                    ["type"] = "text",
                    ["text"] = userText
                },
                ["meta"] = meta
            },
            localId);

        return relPath;
    }

    private JArray HandleBulkTransferRpc(string method, string? rawParams, string? connectedSessionId)
    {
        var colonIdx = method.IndexOf(':');
        var scopePrefix = colonIdx > 0 ? method[..colonIdx] : string.Empty;
        var rpcName = colonIdx > 0 ? method[(colonIdx + 1)..] : method;

        HappierEncryptionContext encCtx;
        string defaultWorkingDir;

        if (_sessions.TryGetValue(scopePrefix, out var sessionRecord))
        {
            if (SimulateSessionBulkTransferTimeout)
            {
                return new JArray(new JObject
                {
                    ["ok"] = false,
                    ["error"] = "RPC call timed out",
                    ["errorCode"] = "RPC_TIMEOUT"
                });
            }

            if (!sessionRecord.Active || SimulateSessionBulkTransferUnavailable)
            {
                return new JArray(new JObject
                {
                    ["ok"] = false,
                    ["error"] = "RPC method not available",
                    ["errorCode"] = "RPC_METHOD_NOT_AVAILABLE"
                });
            }

            encCtx = new HappierEncryptionContext(HappierEncryptionVariant.DataKey, sessionRecord.Dek);
            defaultWorkingDir = sessionRecord.PlainMetadata["path"]?.Value<string>() ?? "/tmp";
        }
        else if (string.Equals(scopePrefix, "machine-proart", StringComparison.Ordinal))
        {
            if (SimulateMachineBulkTransferUnavailable)
            {
                return new JArray(new JObject
                {
                    ["ok"] = false,
                    ["error"] = "RPC method not available",
                    ["errorCode"] = "RPC_METHOD_NOT_AVAILABLE"
                });
            }

            encCtx = new HappierEncryptionContext(HappierEncryptionVariant.DataKey, _machineDek);
            defaultWorkingDir = "/home/anduin";
        }
        else
        {
            return new JArray(new JObject
            {
                ["ok"] = false,
                ["error"] = "Unknown RPC target",
                ["errorCode"] = "RPC_METHOD_NOT_FOUND"
            });
        }

        var decParams = HappierCrypto.DecryptFromBase64(encCtx, rawParams) as JObject;
        Assert.IsNotNull(decParams, $"Bulk transfer {method} ciphertext failed AES-256-GCM decryption.");
        RpcCalls.Enqueue(new RecordedRpcCall(method, connectedSessionId, (JObject)decParams.DeepClone()));

        JObject WrapSuccess(JObject plainRes) => new()
        {
            ["ok"] = true,
            ["result"] = HappierCrypto.EncryptToBase64(encCtx, plainRes)
        };

        switch (rpcName)
        {
            case "daemon.bulkTransfer.upload.init":
            {
                Assert.AreEqual("session_attachment_upload_v1", decParams["t"]?.Value<string>());
                var msgLocalId = decParams["messageLocalId"]!.Value<string>()!;
                var fileName = decParams["fileName"]!.Value<string>()!;
                var workspaceRoot = (decParams["workspaceRootPath"]?.Value<string>() ?? defaultWorkingDir).TrimEnd('/');
                var uploadLocation = decParams["uploadLocation"]?.Value<string>()?.Trim() ?? "workspace";
                var workspaceRelDir = (decParams["workspaceRelativeDir"]?.Value<string>() ?? ".happier/uploads")
                    .Trim()
                    .TrimEnd('/');
                var targetRelOrTempPath = string.Equals(uploadLocation, "os_temp", StringComparison.Ordinal)
                    ? $"/tmp/happier/uploads/{scopePrefix}/messages/{msgLocalId}/a1b2c3d4-{fileName}"
                    : $"{workspaceRelDir}/messages/{msgLocalId}/a1b2c3d4-{fileName}";
                var uploadId = $"up-{Guid.NewGuid():N}";
                var recipientSeed = RandomNumberGenerator.GetBytes(32);
                var recipientPubB64 = Convert.ToBase64String(HappierCrypto.DeriveBoxPublicKeyFromSeed(recipientSeed));

                _activeUploads[uploadId] = new ActiveUploadSession
                {
                    WorkspaceRootPath = workspaceRoot,
                    RelativePath = targetRelOrTempPath,
                    RecipientSeed = recipientSeed
                };

                return new JArray(WrapSuccess(new JObject
                {
                    ["success"] = true,
                    ["uploadId"] = uploadId,
                    ["chunkSizeBytes"] = BulkTransferChunkSizeBytes,
                    ["recipientPublicKeyBase64"] = recipientPubB64
                }));
            }

            case "daemon.bulkTransfer.upload.chunk":
            {
                var uploadId = decParams["uploadId"]!.Value<string>()!;
                var index = decParams["index"]!.Value<int>();
                var up = _activeUploads[uploadId];
                Assert.AreEqual(up.ExpectedNextIndex, index);

                var payloadB64 = decParams["payloadBase64"]?.Value<string>();
                var envB64 = decParams["encryptedDataKeyEnvelopeBase64"]?.Value<string>();
                Assert.IsFalse(string.IsNullOrWhiteSpace(payloadB64), "Expected encrypted chunk payloadBase64.");
                Assert.IsFalse(string.IsNullOrWhiteSpace(envB64), "Expected encryptedDataKeyEnvelopeBase64.");

                var chunkBytes = HappierCrypto.DecryptEncryptedTransferChunkEnvelope(
                    transferId: uploadId,
                    sequence: index,
                    payloadBase64: payloadB64!,
                    encryptedDataKeyEnvelopeBase64: envB64!,
                    recipientSecretKeyOrSeed: up.RecipientSeed);

                up.Buffer.Write(chunkBytes, 0, chunkBytes.Length);
                up.ExpectedNextIndex++;

                return new JArray(WrapSuccess(new JObject { ["success"] = true }));
            }

            case "daemon.bulkTransfer.upload.finalize":
            {
                var uploadId = decParams["uploadId"]!.Value<string>()!;
                Assert.IsTrue(_activeUploads.TryRemove(uploadId, out var up));
                var finalBytes = up!.Buffer.ToArray();
                var fullKey = up.RelativePath.StartsWith('/')
                    ? up.RelativePath
                    : $"{up.WorkspaceRootPath}/{up.RelativePath}";
                UploadedFiles[fullKey] = finalBytes;

                return new JArray(WrapSuccess(new JObject
                {
                    ["success"] = true,
                    ["path"] = up.RelativePath,
                    ["sizeBytes"] = finalBytes.Length,
                    ["sha256"] = Convert.ToHexStringLower(SHA256.HashData(finalBytes))
                }));
            }

            case "daemon.bulkTransfer.upload.abort":
            {
                var uploadId = decParams["uploadId"]?.Value<string>() ?? string.Empty;
                _activeUploads.TryRemove(uploadId, out _);
                return new JArray(WrapSuccess(new JObject { ["success"] = true }));
            }

            case "daemon.bulkTransfer.download.init":
            {
                Assert.AreEqual("session_file_download_v1", decParams["t"]?.Value<string>());
                var reqPath = decParams["path"]!.Value<string>()!;
                var recipientPubB64 = decParams["recipientPublicKeyBase64"]!.Value<string>()!;
                var resolvedPath = reqPath.StartsWith('/')
                    ? reqPath
                    : $"{defaultWorkingDir.TrimEnd('/')}/{reqPath}";

                if (!UploadedFiles.TryGetValue(resolvedPath, out var fileBytes))
                {
                    return new JArray(WrapSuccess(new JObject
                    {
                        ["success"] = false,
                        ["error"] = $"File not found: {resolvedPath}"
                    }));
                }

                Interlocked.Increment(ref BulkDownloadHitCount);
                var downloadId = $"dl-{Guid.NewGuid():N}";
                _activeDownloads[downloadId] = new ActiveDownloadSession
                {
                    Content = fileBytes,
                    RecipientPublicKeyBase64 = recipientPubB64,
                    ChunkSizeBytes = BulkTransferChunkSizeBytes
                };

                return new JArray(WrapSuccess(new JObject
                {
                    ["success"] = true,
                    ["downloadId"] = downloadId,
                    ["chunkSizeBytes"] = BulkTransferChunkSizeBytes,
                    ["sizeBytes"] = fileBytes.Length,
                    ["name"] = Path.GetFileName(resolvedPath)
                }));
            }

            case "daemon.bulkTransfer.download.chunk":
            {
                var downloadId = decParams["downloadId"]!.Value<string>()!;
                var index = decParams["index"]!.Value<int>();
                var dl = _activeDownloads[downloadId];
                var offset = index * dl.ChunkSizeBytes;
                var count = Math.Max(0, Math.Min(dl.ChunkSizeBytes, dl.Content.Length - offset));
                var slice = count > 0 ? dl.Content.AsSpan(offset, count) : ReadOnlySpan<byte>.Empty;

                var encrypted = HappierCrypto.CreateEncryptedTransferChunkEnvelope(
                    transferId: downloadId,
                    sequence: index,
                    payload: slice,
                    recipientPublicKeyBase64: dl.RecipientPublicKeyBase64);

                var isLast = offset + count >= dl.Content.Length;
                return new JArray(WrapSuccess(new JObject
                {
                    ["success"] = true,
                    ["payloadBase64"] = encrypted.PayloadBase64,
                    ["encryptedDataKeyEnvelopeBase64"] = encrypted.EncryptedDataKeyEnvelopeBase64,
                    ["isLast"] = isLast
                }));
            }

            case "daemon.bulkTransfer.download.finalize":
            case "daemon.bulkTransfer.download.abort":
            {
                var downloadId = decParams["downloadId"]?.Value<string>() ?? string.Empty;
                _activeDownloads.TryRemove(downloadId, out _);
                return new JArray(WrapSuccess(new JObject { ["success"] = true }));
            }

            default:
                return new JArray(new JObject
                {
                    ["ok"] = false,
                    ["error"] = $"Unhandled bulk transfer RPC {rpcName}",
                    ["errorCode"] = "RPC_METHOD_NOT_FOUND"
                });
        }
    }
}
