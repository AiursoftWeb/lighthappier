using Aiursoft.LightHappier.Services.Happier;
using Newtonsoft.Json.Linq;

namespace Aiursoft.LightHappier.Tests.FakeRelay;

public sealed partial class FakeHappierRelayServer
{
    public void AppendUserMessage(string sessionId, string text, string? localId = null)
    {
        var session = GetSession(sessionId);
        AppendEncryptedMessage(
            session,
            new JObject
            {
                ["role"] = "user",
                ["content"] = new JObject
                {
                    ["type"] = "text",
                    ["text"] = text
                }
            },
            localId);
    }

    public void AppendAgentMessage(string sessionId, string markdownMessage)
    {
        var session = GetSession(sessionId);
        AppendEncryptedMessage(
            session,
            new JObject
            {
                ["role"] = "agent",
                ["content"] = new JObject
                {
                    ["type"] = "acp",
                    ["data"] = new JObject
                    {
                        ["type"] = "message",
                        ["message"] = markdownMessage
                    }
                }
            });
    }

    public void SetSessionThinking(string sessionId, bool thinking)
    {
        var session = GetSession(sessionId);
        var now = DateTimeOffset.UtcNow.ToUnixTimeMilliseconds();
        session.Thinking = thinking;
        session.UpdatedAt = now;
    }

    public int UpsertStreamedAgentMessage(
        string sessionId,
        string localId,
        string markdownMessage,
        string segmentState,
        string? segmentLocalId = null,
        long? updatedAtMs = null,
        bool forceNewRow = false)
    {
        var session = GetSession(sessionId);
        var now = updatedAtMs ?? DateTimeOffset.UtcNow.ToUnixTimeMilliseconds();
        var plainRecord = new JObject
        {
            ["role"] = "agent",
            ["content"] = new JObject
            {
                ["type"] = "acp",
                ["data"] = new JObject
                {
                    ["type"] = "message",
                    ["message"] = markdownMessage
                }
            },
            ["meta"] = new JObject
            {
                ["happierStreamSegmentV1"] = new JObject
                {
                    ["v"] = 1,
                    ["segmentKind"] = "assistant",
                    ["segmentLocalId"] = segmentLocalId ?? localId,
                    ["segmentState"] = segmentState,
                    ["updatedAtMs"] = now
                }
            }
        };

        var encCtx = new HappierEncryptionContext(HappierEncryptionVariant.DataKey, session.Dek);
        var cipher = HappierCrypto.EncryptToBase64(encCtx, plainRecord);

        lock (session.Messages)
        {
            if (!forceNewRow)
            {
                var existing = session.Messages.FirstOrDefault(m =>
                    string.Equals(m["localId"]?.Value<string>(), localId, StringComparison.Ordinal));
                if (existing is not null)
                {
                    // Replicates upstream Happier didUpdate=true: updates row content in-place WITHOUT incrementing seq!
                    existing["updatedAt"] = now;
                    existing["content"] = new JObject
                    {
                        ["t"] = "encrypted",
                        ["c"] = cipher
                    };
                    session.UpdatedAt = now;
                    return existing["seq"]!.Value<int>();
                }
            }

            session.Seq++;
            session.UpdatedAt = now;
            session.MeaningfulActivityAt = now;
            session.Messages.Add(new JObject
            {
                ["id"] = $"msg-{session.Id}-{session.Seq}",
                ["seq"] = session.Seq,
                ["localId"] = localId,
                ["createdAt"] = now,
                ["updatedAt"] = now,
                ["content"] = new JObject
                {
                    ["t"] = "encrypted",
                    ["c"] = cipher
                }
            });
            return session.Seq;
        }
    }

    private void SeedDefaultSessions()
    {
        var active = CreateSessionRecord(
            id: "sess-active",
            title: "Build Aiursoft.LightHappier",
            path: "/home/anduin/Source/Repos/Aiursoft/aspnetcore-web/LightHappier",
            backend: "agy",
            active: true,
            thinking: false,
            agentStateBytes: 512 * 1024);

        active.PlainMetadata["sessionModelsV1"] = new JObject
        {
            ["v"] = 1,
            ["provider"] = "agy",
            ["updatedAt"] = active.UpdatedAt,
            ["currentModelId"] = "neon",
            ["availableModels"] = new JArray
            {
                new JObject
                {
                    ["id"] = "neon",
                    ["name"] = "Neon",
                    ["description"] = "Fast agentic reasoning model",
                    ["modelOptions"] = new JArray
                    {
                        new JObject { ["id"] = "reasoning_effort", ["name"] = "Reasoning Effort" }
                    }
                },
                new JObject
                {
                    ["id"] = "carbon",
                    ["name"] = "Carbon",
                    ["description"] = "Deep synthesis & architecture model"
                }
            }
        };

        // 1. CLI caveat noise (must be filtered out)
        AppendEncryptedMessage(active, new JObject
        {
            ["role"] = "user",
            ["content"] = new JObject { ["type"] = "text", ["text"] = "<local-command-caveat>internal caveat</local-command-caveat>" }
        });

        // 2. Real user prompt
        AppendEncryptedMessage(active, new JObject
        {
            ["role"] = "user",
            ["content"] = new JObject { ["type"] = "text", ["text"] = "Check why Happier GET /v2/sessions is 29 MB over 4G." }
        });

        // 3. Consecutive ACP tool calls (must collapse into a single tools summary pill)
        AppendEncryptedMessage(active, new JObject
        {
            ["role"] = "agent",
            ["content"] = new JObject
            {
                ["type"] = "acp",
                ["data"] = new JObject { ["type"] = "tool-call", ["name"] = "run_command" }
            }
        });
        AppendEncryptedMessage(active, new JObject
        {
            ["role"] = "agent",
            ["content"] = new JObject
            {
                ["type"] = "acp",
                ["data"] = new JObject { ["type"] = "tool-call", ["name"] = "run_command" }
            }
        });
        AppendEncryptedMessage(active, new JObject
        {
            ["role"] = "agent",
            ["content"] = new JObject
            {
                ["type"] = "acp",
                ["data"] = new JObject { ["type"] = "tool-call", ["name"] = "client_view_file" }
            }
        });

        // 4. Assistant response with rich GFM Markdown, file:// reference, fenced C# block, and trailing <options>
        const string richAgentMessage =
            """
            ### Root Cause Analysis

            Found the bottleneck in [HappierService.cs](file:///home/anduin/Source/Repos/Aiursoft/aspnetcore-web/LightHappier/src/Aiursoft.LightHappier/Services/Happier/HappierService.cs#L120):

            - Upstream `GET /v2/sessions` embeds multi-megabyte `agentState` blobs on every row.
            - LightHappier strips `agentState` completely on the server.

            | Endpoint | Raw Payload | LightHappier |
            | --- | --- | --- |
            | `/v2/sessions` | 29.4 MB | **~2 KB** |

            ```csharp
            public sealed record SessionSummary(string Id, bool Pinned);
            ```

            <options>
            <option>Ship LightHappier</option>
            <option>Run tests</option>
            </options>
            """;

        AppendEncryptedMessage(active, new JObject
        {
            ["role"] = "agent",
            ["content"] = new JObject
            {
                ["type"] = "acp",
                ["data"] = new JObject
                {
                    ["type"] = "message",
                    ["message"] = richAgentMessage
                }
            }
        });

        // Completed turn not yet viewed -> green "ready" dot!
        active.LatestTurnStatus = "completed";
        active.LastViewedSessionSeq = 0;
        _sessions[active.Id] = active;

        var idle = CreateSessionRecord(
            id: "sess-idle",
            title: "Proart Caddy Log Audit",
            path: "/home/anduin/CICI",
            backend: "codex",
            active: false,
            thinking: false);
        AppendEncryptedMessage(idle, new JObject
        {
            ["role"] = "user",
            ["content"] = new JObject { ["type"] = "text", ["text"] = "Inspect recent Caddy latency spikes." }
        });
        // Already read and not working -> "quiet" (NO dot at all!)
        idle.LatestTurnStatus = "completed";
        idle.LastViewedSessionSeq = idle.Seq;
        _sessions[idle.Id] = idle;

        // Hidden system helper session (must be filtered out)
        var sys = CreateSessionRecord(
            id: "sess-system",
            title: "Internal Voice Carrier",
            path: "/tmp/sys",
            backend: "agy",
            active: true,
            thinking: false);
        sys.PlainMetadata["systemSessionV1"] = new JObject { ["v"] = 1, ["key"] = "voice" };
        _sessions[sys.Id] = sys;

        // Archived session (filtered out by default)
        var archived = CreateSessionRecord(
            id: "sess-archived",
            title: "Old Archived Investigation",
            path: "/home/anduin/old",
            backend: "claude",
            active: false,
            thinking: false,
            archivedAt: DateTimeOffset.UtcNow.AddDays(-5).ToUnixTimeMilliseconds());
        _sessions[archived.Id] = archived;
    }

    private FakeSessionRecord CreateSessionRecord(
        string id,
        string title,
        string path,
        string backend,
        bool active,
        bool thinking,
        int agentStateBytes = 1024,
        long? archivedAt = null)
    {
        var dek = Enumerable.Range(0, 32).Select(i => (byte)((i + id.GetHashCode()) & 0xff)).ToArray();
        var envelope = HappierCrypto.SealEncryptedDataKeyEnvelopeV1(dek, _accountPublicKey);
        var now = DateTimeOffset.UtcNow.ToUnixTimeMilliseconds();

        return new FakeSessionRecord
        {
            Id = id,
            Dek = dek,
            DekEnvelopeB64 = Convert.ToBase64String(envelope),
            Seq = 0,
            Active = active,
            Thinking = thinking,
            CreatedAt = now - 600_000,
            UpdatedAt = now,
            MeaningfulActivityAt = now,
            ArchivedAt = archivedAt,
            PlainMetadata = new JObject
            {
                ["summary"] = new JObject { ["text"] = title, ["updatedAt"] = now },
                ["path"] = path,
                ["host"] = "proart-worker",
                ["machineId"] = "machine-proart",
                ["flavor"] = backend,
                ["permissionMode"] = "yolo"
            },
            HugeAgentState = new string('A', agentStateBytes)
        };
    }

    private static void AppendEncryptedMessage(FakeSessionRecord session, JObject plainRecord, string? localId = null)
    {
        var encCtx = new HappierEncryptionContext(HappierEncryptionVariant.DataKey, session.Dek);
        var cipher = HappierCrypto.EncryptToBase64(encCtx, plainRecord);
        var now = DateTimeOffset.UtcNow.ToUnixTimeMilliseconds();

        lock (session.Messages)
        {
            session.Seq++;
            session.UpdatedAt = now;
            session.MeaningfulActivityAt = now;
            session.Messages.Add(new JObject
            {
                ["id"] = $"msg-{session.Id}-{session.Seq}",
                ["seq"] = session.Seq,
                ["localId"] = localId,
                ["createdAt"] = now,
                ["updatedAt"] = now,
                ["content"] = new JObject
                {
                    ["t"] = "encrypted",
                    ["c"] = cipher
                }
            });
        }
    }

    private static JObject SerializeSessionJson(FakeSessionRecord s)
    {
        var encCtx = new HappierEncryptionContext(HappierEncryptionVariant.DataKey, s.Dek);
        var encodedAgentState = s.PlainAgentState is not null
            ? HappierCrypto.EncryptToBase64(encCtx, s.PlainAgentState)
            : s.HugeAgentState;

        return new JObject
        {
            ["id"] = s.Id,
            ["seq"] = s.Seq,
            ["createdAt"] = s.CreatedAt,
            ["updatedAt"] = s.UpdatedAt,
            ["meaningfulActivityAt"] = s.MeaningfulActivityAt ?? s.UpdatedAt,
            ["active"] = s.Active,
            ["activeAt"] = s.UpdatedAt,
            ["archivedAt"] = s.ArchivedAt,
            ["thinking"] = s.Thinking,
            ["lastViewedSessionSeq"] = s.LastViewedSessionSeq.HasValue
                ? new JValue(s.LastViewedSessionSeq.Value)
                : JValue.CreateNull(),
            ["unreadSince"] = s.UnreadSince.HasValue
                ? new JValue(s.UnreadSince.Value)
                : JValue.CreateNull(),
            ["latestTurnStatus"] = s.LatestTurnStatus is null
                ? JValue.CreateNull()
                : new JValue(s.LatestTurnStatus),
            ["lastRuntimeIssue"] = s.HasRuntimeIssue
                ? new JObject { ["kind"] = "error", ["message"] = "Runtime failure" }
                : JValue.CreateNull(),
            ["runtimeActivityState"] = s.RuntimeActivityState is null
                ? JValue.CreateNull()
                : new JValue(s.RuntimeActivityState),
            ["runtimeActivityActiveCount"] = s.RuntimeActivityActiveCount.HasValue
                ? new JValue(s.RuntimeActivityActiveCount.Value)
                : JValue.CreateNull(),
            ["pendingCount"] = s.PendingCount,
            ["pendingBlockedCount"] = s.PendingBlockedCount,
            ["pendingPermissionRequestCount"] = s.PendingPermissionRequestCount,
            ["pendingUserActionRequestCount"] = s.PendingUserActionRequestCount,
            ["encryptionMode"] = "e2ee",
            ["dataEncryptionKey"] = s.DekEnvelopeB64,
            ["metadataVersion"] = s.MetadataVersion,
            ["metadata"] = HappierCrypto.EncryptToBase64(encCtx, s.PlainMetadata),
            ["agentStateVersion"] = s.AgentStateVersion,
            ["agentState"] = encodedAgentState
        };
    }
}
