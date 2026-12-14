using System.Text;
using Aiursoft.LightHappier.Services.Happier;
using Newtonsoft.Json;
using Newtonsoft.Json.Linq;

namespace Aiursoft.LightHappier.Tests.FakeRelay;

public sealed partial class FakeHappierRelayServer
{
    private void MapHttpEndpoints(WebApplication app)
    {
        app.MapGet("/v2/sessions", (HttpContext ctx) =>
        {
            if (!IsAuthorized(ctx))
            {
                return Results.Unauthorized();
            }

            var arr = new JArray();
            foreach (var s in _sessions.Values
                         .Where(x => x.ArchivedAt is null or <= 0)
                         .OrderByDescending(x => x.UpdatedAt))
            {
                arr.Add(SerializeSessionJson(s));
            }

            var body = new JObject
            {
                ["sessions"] = arr,
                ["nextCursor"] = null,
                ["hasNext"] = false
            };
            return Results.Text(body.ToString(Formatting.None), "application/json");
        });

        app.MapGet("/v2/sessions/archived", (HttpContext ctx) =>
        {
            if (!IsAuthorized(ctx))
            {
                return Results.Unauthorized();
            }

            var arr = new JArray();
            foreach (var s in _sessions.Values
                         .Where(x => x.ArchivedAt is > 0)
                         .OrderByDescending(x => x.ArchivedAt))
            {
                arr.Add(SerializeSessionJson(s));
            }

            var body = new JObject
            {
                ["sessions"] = arr,
                ["nextCursor"] = null,
                ["hasNext"] = false
            };
            return Results.Text(body.ToString(Formatting.None), "application/json");
        });

        app.MapGet("/v2/session-organization", (HttpContext ctx) =>
        {
            if (!IsAuthorized(ctx))
            {
                return Results.Unauthorized();
            }

            var pinsArr = new JArray();
            foreach (var kv in _pins)
            {
                pinsArr.Add(new JObject
                {
                    ["sessionId"] = kv.Key,
                    ["sortKey"] = kv.Value.SortKey is null ? JValue.CreateNull() : new JValue(kv.Value.SortKey),
                    ["pinnedAt"] = kv.Value.PinnedAt
                });
            }

            var orderArr = new JArray();
            for (var i = 0; i < ExplicitPinnedOrder.Count; i++)
            {
                orderArr.Add(new JObject
                {
                    ["scopeKind"] = "pinned",
                    ["scopeKey"] = "",
                    ["itemKind"] = "session",
                    ["itemKey"] = ExplicitPinnedOrder[i],
                    ["sortKey"] = $"{i + 1:D8}"
                });
            }

            var body = new JObject
            {
                ["snapshot"] = new JObject
                {
                    ["pins"] = pinsArr,
                    ["orderEntries"] = orderArr
                }
            };
            return Results.Text(body.ToString(Formatting.None), "application/json");
        });

        app.MapGet("/v2/account/settings", (HttpContext ctx) =>
        {
            if (!IsAuthorized(ctx))
            {
                return Results.Unauthorized();
            }

            var body = new JObject
            {
                ["content"] = _accountSettingsContent is not null
                    ? _accountSettingsContent.DeepClone()
                    : JValue.CreateNull(),
                ["version"] = _accountSettingsVersion
            };
            return Results.Text(body.ToString(Formatting.None), "application/json");
        });

        app.MapPut("/v2/session-organization/pins/{sessionId}", async (HttpContext ctx, string sessionId) =>
        {
            if (!IsAuthorized(ctx))
            {
                return Results.Unauthorized();
            }

            if (!_sessions.ContainsKey(sessionId))
            {
                return Results.NotFound(new { error = "Session not found" });
            }

            using var sr = new StreamReader(ctx.Request.Body, Encoding.UTF8);
            var json = JObject.Parse(await sr.ReadToEndAsync());
            var pinned = json["pinned"]?.Value<bool>() ?? false;
            SetPinned(sessionId, pinned);
            PinCalls.Enqueue(new RecordedPinCall(sessionId, pinned));

            var resp = new JObject
            {
                ["pinned"] = pinned
            };
            return Results.Text(resp.ToString(Formatting.None), "application/json");
        });

        app.MapGet("/v2/sessions/{sessionId}", (HttpContext ctx, string sessionId) =>
        {
            if (!IsAuthorized(ctx))
            {
                return Results.Unauthorized();
            }

            if (!_sessions.TryGetValue(sessionId, out var s))
            {
                return Results.NotFound();
            }

            var body = new JObject
            {
                ["session"] = SerializeSessionJson(s)
            };
            return Results.Text(body.ToString(Formatting.None), "application/json");
        });

        app.MapPost("/v2/sessions/{sessionId}/archive", (HttpContext ctx, string sessionId) =>
        {
            if (!IsAuthorized(ctx))
            {
                return Results.Unauthorized();
            }

            if (!_sessions.TryGetValue(sessionId, out var s))
            {
                return Results.NotFound(new { error = "Session not found" });
            }

            if (s.Active)
            {
                var conflict = new JObject
                {
                    ["error"] = "Cannot archive an active session",
                    ["code"] = "session_active"
                };
                return Results.Text(conflict.ToString(Formatting.None), "application/json", statusCode: 409);
            }

            var now = DateTimeOffset.UtcNow.ToUnixTimeMilliseconds();
            s.ArchivedAt ??= now;
            s.UpdatedAt = now;

            var ok = new JObject
            {
                ["success"] = true,
                ["archivedAt"] = s.ArchivedAt.Value
            };
            return Results.Text(ok.ToString(Formatting.None), "application/json");
        });

        app.MapPost("/v2/sessions/{sessionId}/unarchive", (HttpContext ctx, string sessionId) =>
        {
            if (!IsAuthorized(ctx))
            {
                return Results.Unauthorized();
            }

            if (!_sessions.TryGetValue(sessionId, out var s))
            {
                return Results.NotFound(new { error = "Session not found" });
            }

            s.ArchivedAt = null;
            s.UpdatedAt = DateTimeOffset.UtcNow.ToUnixTimeMilliseconds();

            var ok = new JObject
            {
                ["success"] = true,
                ["archivedAt"] = JValue.CreateNull()
            };
            return Results.Text(ok.ToString(Formatting.None), "application/json");
        });

        app.MapPost("/v2/sessions/{sessionId}/read-state", async (HttpContext ctx, string sessionId) =>
        {
            if (!IsAuthorized(ctx))
            {
                return Results.Unauthorized();
            }

            if (!_sessions.TryGetValue(sessionId, out var s))
            {
                return Results.NotFound(new { error = "Session not found" });
            }

            using var sr = new StreamReader(ctx.Request.Body, Encoding.UTF8);
            var json = JObject.Parse(await sr.ReadToEndAsync());
            var state = json["state"]?.Value<string>();
            if (state is not ("read" or "unread"))
            {
                return Results.BadRequest(new { error = "invalid-read-state" });
            }

            if (state == "read")
            {
                s.LastViewedSessionSeq = s.Seq;
                s.UnreadSince = null;
            }
            else
            {
                s.LastViewedSessionSeq = Math.Max(0, s.Seq - 1);
                s.UnreadSince = DateTimeOffset.UtcNow.ToUnixTimeMilliseconds();
            }

            ReadStateCalls.Enqueue(new RecordedReadStateCall(sessionId, state, s.LastViewedSessionSeq));

            var resp = new JObject
            {
                ["success"] = true,
                ["state"] = state,
                ["lastViewedSessionSeq"] = s.LastViewedSessionSeq.HasValue
                    ? new JValue(s.LastViewedSessionSeq.Value)
                    : JValue.CreateNull(),
                ["didChange"] = true
            };
            return Results.Text(resp.ToString(Formatting.None), "application/json");
        });

        app.MapPatch("/v2/sessions/{sessionId}", async (HttpContext ctx, string sessionId) =>
        {
            if (!IsAuthorized(ctx))
            {
                return Results.Unauthorized();
            }

            if (!_sessions.TryGetValue(sessionId, out var s))
            {
                return Results.NotFound(new { error = "Session not found" });
            }

            using var sr = new StreamReader(ctx.Request.Body, Encoding.UTF8);
            var json = JObject.Parse(await sr.ReadToEndAsync());
            var metaPatch = json["metadata"] as JObject;
            if (metaPatch is null)
            {
                return Results.BadRequest(new { error = "Invalid parameters" });
            }

            var encCtx = new HappierEncryptionContext(HappierEncryptionVariant.DataKey, s.Dek);
            if (SimulateNextPatchVersionMismatch)
            {
                SimulateNextPatchVersionMismatch = false;
                s.PlainMetadata["concurrentDaemonFlag"] = "preserved-on-retry";
                s.MetadataVersion++;
            }

            var expectedVersion = metaPatch["expectedVersion"]?.Value<int>() ?? -1;
            if (expectedVersion != s.MetadataVersion)
            {
                var conflict = new JObject
                {
                    ["success"] = false,
                    ["error"] = "version-mismatch",
                    ["metadata"] = new JObject
                    {
                        ["version"] = s.MetadataVersion,
                        ["value"] = HappierCrypto.EncryptToBase64(encCtx, s.PlainMetadata)
                    }
                };
                return Results.Text(conflict.ToString(Formatting.None), "application/json");
            }

            var cipher = metaPatch["ciphertext"]?.Value<string>();
            var decrypted = HappierCrypto.DecryptFromBase64(encCtx, cipher) as JObject;
            Assert.IsNotNull(decrypted, "PATCH /v2/sessions/:id metadata ciphertext failed AES-256-GCM decryption.");

            s.PlainMetadata = decrypted;
            s.MetadataVersion++;

            var okResp = new JObject
            {
                ["success"] = true,
                ["metadata"] = new JObject
                {
                    ["version"] = s.MetadataVersion
                }
            };
            return Results.Text(okResp.ToString(Formatting.None), "application/json");
        });

        app.MapGet("/v1/sessions/{sessionId}/messages", (HttpContext ctx, string sessionId) =>
        {
            if (!IsAuthorized(ctx))
            {
                return Results.Unauthorized();
            }

            Interlocked.Increment(ref MessagesEndpointHitCount);
            if (!_sessions.TryGetValue(sessionId, out var s))
            {
                return Results.NotFound();
            }

            int? afterSeq = int.TryParse(ctx.Request.Query["afterSeq"], out var a) ? a : null;
            int? beforeSeq = int.TryParse(ctx.Request.Query["beforeSeq"], out var b) ? b : null;
            var limit = int.TryParse(ctx.Request.Query["limit"], out var l) ? l : 50;

            List<JObject> rows;
            lock (s.Messages)
            {
                IEnumerable<JObject> query = s.Messages;
                if (afterSeq.HasValue)
                {
                    query = query.Where(m => m["seq"]!.Value<int>() > afterSeq.Value).OrderBy(m => m["seq"]!.Value<int>());
                }
                else
                {
                    if (beforeSeq.HasValue)
                    {
                        query = query.Where(m => m["seq"]!.Value<int>() < beforeSeq.Value);
                    }

                    query = query.OrderByDescending(m => m["seq"]!.Value<int>());
                }

                rows = query.Take(limit).ToList();
            }

            var page = new JObject
            {
                ["messages"] = new JArray(rows),
                ["hasMore"] = false,
                ["nextBeforeSeq"] = null,
                ["nextAfterSeq"] = rows.Count > 0 ? rows.Max(r => r["seq"]!.Value<int>()) : afterSeq
            };
            return Results.Text(page.ToString(Formatting.None), "application/json");
        });

        app.MapGet("/v2/sessions/{sessionId}/pending", (HttpContext ctx, string sessionId) =>
        {
            if (!IsAuthorized(ctx))
            {
                return Results.Unauthorized();
            }

            if (!_sessions.TryGetValue(sessionId, out var s))
            {
                return Results.NotFound();
            }

            var arr = new JArray();
            lock (s.PendingQueue)
            {
                foreach (var item in s.PendingQueue.OrderBy(p => p.Position).ThenBy(p => p.CreatedAt))
                {
                    var obj = new JObject
                    {
                        ["localId"] = item.LocalId,
                        ["messageRole"] = item.MessageRole,
                        ["content"] = new JObject
                        {
                            ["t"] = "encrypted",
                            ["c"] = item.Ciphertext
                        },
                        ["requestedAction"] = new JObject
                        {
                            ["v"] = 1,
                            ["kind"] = item.RequestedActionKind
                        },
                        ["status"] = item.Status,
                        ["deliveryStatus"] = item.DeliveryState ?? "pending",
                        ["position"] = item.Position,
                        ["createdAt"] = item.CreatedAt,
                        ["updatedAt"] = item.UpdatedAt,
                        ["discardedAt"] = JValue.CreateNull(),
                        ["discardedReason"] = JValue.CreateNull()
                    };
                    if (!string.IsNullOrWhiteSpace(item.DeliveryState))
                    {
                        obj["deliveryState"] = item.DeliveryState;
                    }

                    if (!string.IsNullOrWhiteSpace(item.DeliveryBlockedReason))
                    {
                        obj["deliveryBlockedReason"] = item.DeliveryBlockedReason;
                    }

                    arr.Add(obj);
                }
            }

            var body = new JObject { ["pending"] = arr };
            return Results.Text(body.ToString(Formatting.None), "application/json");
        });

        app.MapPost("/v2/sessions/{sessionId}/pending", async (HttpContext ctx, string sessionId) =>
        {
            if (!IsAuthorized(ctx))
            {
                return Results.Unauthorized();
            }

            if (!_sessions.TryGetValue(sessionId, out var s))
            {
                return Results.NotFound();
            }

            using var sr = new StreamReader(ctx.Request.Body, Encoding.UTF8);
            var rawBody = await sr.ReadToEndAsync();
            var json = JObject.Parse(rawBody);

            var localId = json["localId"]?.Value<string>() ?? Guid.NewGuid().ToString();
            var requestedActionKind = json["requestedAction"]?["kind"]?.Value<string>() ?? "enqueue";
            var cipher = json["ciphertext"]?.Value<string>();
            Assert.IsFalse(string.IsNullOrWhiteSpace(cipher), "Expected encrypted ciphertext in pending payload.");

            var encCtx = new HappierEncryptionContext(HappierEncryptionVariant.DataKey, s.Dek);
            var decrypted = HappierCrypto.DecryptFromBase64(encCtx, cipher) as JObject;
            Assert.IsNotNull(decrypted, "Pending message ciphertext failed AES-256-GCM decryption.");

            ReceivedPendingRecords.Enqueue(decrypted);
            ReceivedPendingPosts.Enqueue(new RecordedPendingPost(sessionId, localId, requestedActionKind, (JObject)decrypted.DeepClone()));

            int pendingCount;
            int pendingBlockedCount;
            if (s.RetainPendingMessages)
            {
                var now = DateTimeOffset.UtcNow.ToUnixTimeMilliseconds();
                lock (s.PendingQueue)
                {
                    s.PendingQueue.RemoveAll(x => string.Equals(x.LocalId, localId, StringComparison.Ordinal));
                    s.PendingQueue.Add(new FakePendingMessageRecord
                    {
                        LocalId = localId,
                        Ciphertext = cipher!,
                        RequestedActionKind = requestedActionKind,
                        Position = s.PendingQueue.Count,
                        CreatedAt = now,
                        UpdatedAt = now
                    });
                    RecomputePendingQueueCounts(s);
                    pendingCount = s.PendingCount;
                    pendingBlockedCount = s.PendingBlockedCount;
                }
            }
            else
            {
                AppendEncryptedMessage(s, decrypted, localId);
                pendingCount = 1;
                pendingBlockedCount = 0;
            }

            var resp = new JObject
            {
                ["didWrite"] = true,
                ["pendingCount"] = pendingCount,
                ["pendingBlockedCount"] = pendingBlockedCount,
                ["pendingVersion"] = 1
            };
            return Results.Text(resp.ToString(Formatting.None), "application/json");
        });

        app.MapPatch("/v2/sessions/{sessionId}/pending/{localId}", async (HttpContext ctx, string sessionId, string localId) =>
        {
            if (!IsAuthorized(ctx))
            {
                return Results.Unauthorized();
            }

            if (!_sessions.TryGetValue(sessionId, out var s))
            {
                return Results.NotFound();
            }

            using var sr = new StreamReader(ctx.Request.Body, Encoding.UTF8);
            var json = JObject.Parse(await sr.ReadToEndAsync());
            var cipher = json["ciphertext"]?.Value<string>();
            Assert.IsFalse(string.IsNullOrWhiteSpace(cipher), "Expected encrypted ciphertext in pending PATCH payload.");

            var encCtx = new HappierEncryptionContext(HappierEncryptionVariant.DataKey, s.Dek);
            var decrypted = HappierCrypto.DecryptFromBase64(encCtx, cipher) as JObject;
            Assert.IsNotNull(decrypted, "Pending PATCH ciphertext failed AES-256-GCM decryption.");

            lock (s.PendingQueue)
            {
                var item = s.PendingQueue.FirstOrDefault(x => string.Equals(x.LocalId, localId, StringComparison.Ordinal));
                if (item is null)
                {
                    return Results.NotFound(new { error = "not-found" });
                }

                if (string.Equals(item.DeliveryState, "delivering", StringComparison.OrdinalIgnoreCase))
                {
                    return Results.Text("""{"error":"delivery-settlement-conflict"}""", "application/json", statusCode: 409);
                }

                item.Ciphertext = cipher!;
                item.UpdatedAt = DateTimeOffset.UtcNow.ToUnixTimeMilliseconds();
                RecomputePendingQueueCounts(s);
                return Results.Text(new JObject
                {
                    ["ok"] = true,
                    ["pendingCount"] = s.PendingCount,
                    ["pendingBlockedCount"] = s.PendingBlockedCount,
                    ["pendingVersion"] = 2
                }.ToString(Formatting.None), "application/json");
            }
        });

        app.MapPatch("/v2/sessions/{sessionId}/pending/{localId}/action", async (HttpContext ctx, string sessionId, string localId) =>
        {
            if (!IsAuthorized(ctx))
            {
                return Results.Unauthorized();
            }

            if (!_sessions.TryGetValue(sessionId, out var s))
            {
                return Results.NotFound();
            }

            using var sr = new StreamReader(ctx.Request.Body, Encoding.UTF8);
            var json = JObject.Parse(await sr.ReadToEndAsync());
            var kind = json["requestedAction"]?["kind"]?.Value<string>();
            if (string.IsNullOrWhiteSpace(kind))
            {
                return Results.BadRequest(new { error = "invalid-params" });
            }

            lock (s.PendingQueue)
            {
                var item = s.PendingQueue.FirstOrDefault(x => string.Equals(x.LocalId, localId, StringComparison.Ordinal));
                if (item is null)
                {
                    return Results.NotFound(new { error = "not-found" });
                }

                item.RequestedActionKind = kind;
                item.UpdatedAt = DateTimeOffset.UtcNow.ToUnixTimeMilliseconds();
                RecomputePendingQueueCounts(s);
                return Results.Text(new JObject
                {
                    ["ok"] = true,
                    ["didUpdate"] = true,
                    ["pendingCount"] = s.PendingCount,
                    ["pendingBlockedCount"] = s.PendingBlockedCount,
                    ["pendingVersion"] = 2
                }.ToString(Formatting.None), "application/json");
            }
        });

        app.MapDelete("/v2/sessions/{sessionId}/pending/{localId}", (HttpContext ctx, string sessionId, string localId) =>
        {
            if (!IsAuthorized(ctx))
            {
                return Results.Unauthorized();
            }

            if (!_sessions.TryGetValue(sessionId, out var s))
            {
                return Results.NotFound();
            }

            lock (s.PendingQueue)
            {
                var item = s.PendingQueue.FirstOrDefault(x => string.Equals(x.LocalId, localId, StringComparison.Ordinal));
                if (item is not null && string.Equals(item.DeliveryState, "delivering", StringComparison.OrdinalIgnoreCase))
                {
                    return Results.Text("""{"error":"delivery-settlement-conflict"}""", "application/json", statusCode: 409);
                }

                s.PendingQueue.RemoveAll(x => string.Equals(x.LocalId, localId, StringComparison.Ordinal));
                RecomputePendingQueueCounts(s);
                return Results.Text(new JObject
                {
                    ["ok"] = true,
                    ["pendingCount"] = s.PendingCount,
                    ["pendingBlockedCount"] = s.PendingBlockedCount,
                    ["pendingVersion"] = 2
                }.ToString(Formatting.None), "application/json");
            }
        });

        app.MapPost("/v2/sessions/{sessionId}/pending/{localId}/delivery/send-as-new", (HttpContext ctx, string sessionId, string localId) =>
        {
            if (!IsAuthorized(ctx))
            {
                return Results.Unauthorized();
            }

            if (!_sessions.TryGetValue(sessionId, out var s))
            {
                return Results.NotFound();
            }

            lock (s.PendingQueue)
            {
                var item = s.PendingQueue.FirstOrDefault(x => string.Equals(x.LocalId, localId, StringComparison.Ordinal));
                if (item is null)
                {
                    return Results.NotFound(new { error = "not-found" });
                }

                item.DeliveryState = null;
                item.DeliveryBlockedReason = null;
                item.RequestedActionKind = "enqueue";
                item.UpdatedAt = DateTimeOffset.UtcNow.ToUnixTimeMilliseconds();
                RecomputePendingQueueCounts(s);
                return Results.Text(new JObject
                {
                    ["ok"] = true,
                    ["didWrite"] = true,
                    ["pendingCount"] = s.PendingCount,
                    ["pendingBlockedCount"] = s.PendingBlockedCount,
                    ["pendingVersion"] = 2
                }.ToString(Formatting.None), "application/json");
            }
        });

        app.MapPost("/v2/sessions/{sessionId}/pending/{localId}/delivery/dismiss", (HttpContext ctx, string sessionId, string localId) =>
        {
            if (!IsAuthorized(ctx))
            {
                return Results.Unauthorized();
            }

            if (!_sessions.TryGetValue(sessionId, out var s))
            {
                return Results.NotFound();
            }

            lock (s.PendingQueue)
            {
                var removed = s.PendingQueue.RemoveAll(x => string.Equals(x.LocalId, localId, StringComparison.Ordinal)) > 0;
                if (!removed)
                {
                    return Results.NotFound(new { error = "not-found" });
                }

                RecomputePendingQueueCounts(s);
                return Results.Text(new JObject
                {
                    ["ok"] = true,
                    ["didDismiss"] = true,
                    ["pendingCount"] = s.PendingCount,
                    ["pendingBlockedCount"] = s.PendingBlockedCount,
                    ["pendingVersion"] = 2
                }.ToString(Formatting.None), "application/json");
            }
        });

        app.MapGet("/v1/machines", (HttpContext ctx) =>
        {
            if (!IsAuthorized(ctx))
            {
                return Results.Unauthorized();
            }

            var machineEnc = new HappierEncryptionContext(HappierEncryptionVariant.DataKey, _machineDek);
            var metaPlain = new JObject
            {
                ["host"] = "proart-worker",
                ["platform"] = "linux",
                ["homeDir"] = "/home/anduin"
            };

            var arr = new JArray
            {
                new JObject
                {
                    ["id"] = "machine-proart",
                    ["active"] = true,
                    ["activeAt"] = DateTimeOffset.UtcNow.ToUnixTimeMilliseconds(),
                    ["revokedAt"] = null,
                    ["replacedByMachineId"] = null,
                    ["dataEncryptionKey"] = _machineDekEnvelopeB64,
                    ["metadata"] = HappierCrypto.EncryptToBase64(machineEnc, metaPlain)
                }
            };
            return Results.Text(arr.ToString(Formatting.None), "application/json");
        });
    }
}
