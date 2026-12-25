using System.Security.Cryptography;
using System.Text;
using Aiursoft.LightHappier.Services.Happier;
using Newtonsoft.Json.Linq;

namespace Aiursoft.LightHappier.Tests;

[TestClass]
public class HappierCryptoTests
{
    private static byte[] SeqBytes(int length, byte start)
    {
        var bytes = new byte[length];
        for (var i = 0; i < length; i++)
        {
            bytes[i] = (byte)((start + i) & 0xff);
        }

        return bytes;
    }

    [TestMethod]
    public void CrossVerifiesCurve25519AndBoxEnvelopeWithNodeTweetNaClVectors()
    {
        var machineKey = SeqBytes(32, 0x10);
        var ephSk = SeqBytes(32, 0x30);
        var boxNonce = SeqBytes(24, 0x50);
        var dek = SeqBytes(32, 0x70);

        var derivedPub = TweetNaCl.ScalarMultBase(machineKey);
        Assert.AreEqual(
            "2J47rXlDfb7Z+ENBgwT0YP8Fx/6B/kqVd6gEy5Nn/2Y=",
            Convert.ToBase64String(derivedPub));

        var sealedEnvelope = HappierCrypto.SealEncryptedDataKeyEnvelopeV1(dek, derivedPub, ephSk, boxNonce);
        const string expectedNodeEnvelopeB64 =
            "ADTkLUr175SgejqEIBuInUzRp0PLJ7EbahBDio/rjlhHUFFSU1RVVldYWVpbXF1eX2BhYmNkZWZnJImbVeamzRSAryTBKOvbzpFeR9aKKCEMrECLr+4w7gR9wXoAq6vaUjwq3aignW8S";
        Assert.AreEqual(expectedNodeEnvelopeB64, Convert.ToBase64String(sealedEnvelope));

        var openedDek = HappierCrypto.OpenEncryptedDataKeyEnvelopeV1(sealedEnvelope, machineKey);
        Assert.IsNotNull(openedDek);
        CollectionAssert.AreEqual(dek, openedDek);

        // Tampering any ciphertext byte must fail Poly1305 authentication.
        sealedEnvelope[^1] ^= 0x01;
        Assert.IsNull(HappierCrypto.OpenEncryptedDataKeyEnvelopeV1(sealedEnvelope, machineKey));
    }

    [TestMethod]
    public void CrossVerifiesAes256GcmDataKeyBundleWithNodeCryptoVectors()
    {
        var dek = SeqBytes(32, 0x70);
        var gcmNonce = SeqBytes(12, 0x90);
        var payload = JObject.Parse("""{"role":"user","content":{"type":"text","text":"Hello LightHappier ⚡"}}""");

        var encrypted = HappierCrypto.EncryptWithDataKey(payload, dek, gcmNonce);
        const string expectedNodeDataKeyB64 =
            "AJCRkpOUlZaXmJmam1+TPhs2LFVKGj+LbGMDPTo+wgHALBJVsfNilOyJTRoYRF9xExl97/HJVaQ/C4+s/dY2Z4eGrQpXQGTLOX2GiWRtvXdTK6uVQ/hj8juSjh9i7A/M6lKJ8V9dMHax+EESu9kJV2hngjNYrEIGXFKolbkij9FlFRKKeGFhSHPyeZ0Qcx5Cm4wZaekDiv+iHyLWyEmI28jvDU8=";
        Assert.AreEqual(expectedNodeDataKeyB64, Convert.ToBase64String(encrypted));

        var decrypted = HappierCrypto.DecryptWithDataKey(encrypted, dek) as JObject;
        Assert.IsNotNull(decrypted);
        Assert.AreEqual("user", decrypted["role"]?.Value<string>());
        Assert.AreEqual("Hello LightHappier ⚡", decrypted["content"]?["text"]?.Value<string>());

        encrypted[^1] ^= 0x80;
        Assert.IsNull(HappierCrypto.DecryptWithDataKey(encrypted, dek));
    }

    [TestMethod]
    public void CrossVerifiesLegacySecretBoxAndKeyTreeWithNodeTweetNaClVectors()
    {
        var legacySecret = SeqBytes(32, 0xa0);
        var legacyNonce = SeqBytes(24, 0xc0);
        var payload = JObject.Parse("""{"role":"user","content":{"type":"text","text":"Hello LightHappier ⚡"}}""");

        var encrypted = HappierCrypto.EncryptLegacy(payload, legacySecret, legacyNonce);
        const string expectedNodeLegacyB64 =
            "wMHCw8TFxsfIycrLzM3Oz9DR0tPU1dbXaQpc402DdQ1yuowo0qD3EaZ1yc4QzoXGUyeRBYERTjvSP9JvQMwNL3UwKnDMeMpOYfZpHc55d5svSDW4dkG0G/RYAk5AeLPkY3r/niveehIL4baTmNAEBNQkEn2Dk530uoYR5AwtIleHpEyDlQ6e8gMqDbjXhRfSm+2uROaorpMdRAD6Mj+qPBHfSqW9I0hijMwOBhwAgQ==";
        Assert.AreEqual(expectedNodeLegacyB64, Convert.ToBase64String(encrypted));

        var decrypted = HappierCrypto.DecryptLegacy(encrypted, legacySecret) as JObject;
        Assert.IsNotNull(decrypted);
        Assert.AreEqual("Hello LightHappier ⚡", decrypted["content"]?["text"]?.Value<string>());

        var derivedMachineKey = HappierCrypto.DeriveAccountMachineKeyFromRecoverySecret(legacySecret);
        Assert.AreEqual(
            "eOOxE2AIqTlIj1unErLd/I9c688ARbiGz1Ms/Oq+uek=",
            Convert.ToBase64String(derivedMachineKey));
    }

    [TestMethod]
    public void OpenBoxBundleSupportsSeedDerivedRecipientPublicKeyFallback()
    {
        var seed = SeqBytes(32, 0x42);
        var seedDerivedPub = HappierCrypto.DeriveBoxPublicKeyFromSeed(seed);
        var dek = SeqBytes(32, 0x77);

        var envelope = HappierCrypto.SealEncryptedDataKeyEnvelopeV1(dek, seedDerivedPub);
        var opened = HappierCrypto.OpenEncryptedDataKeyEnvelopeV1(envelope, seed);
        Assert.IsNotNull(opened);
        CollectionAssert.AreEqual(dek, opened);
    }

    [TestMethod]
    public void EncryptedTransferChunkEnvelopeRoundTripsAndAuthenticatesTransferIdAndSequenceAad()
    {
        var recipientSeed = SeqBytes(32, 0x24);
        var recipientPubB64 = Convert.ToBase64String(HappierCrypto.DeriveBoxPublicKeyFromSeed(recipientSeed));
        var chunkBytes = Encoding.UTF8.GetBytes("Happier bulkTransfer E2EE binary image chunk payload");

        CollectionAssert.AreEqual(
            Encoding.UTF8.GetBytes("0:up-abc:3"),
            HappierCrypto.BuildTransferChunkAad("up-abc", 3));

        var encrypted = HappierCrypto.CreateEncryptedTransferChunkEnvelope(
            transferId: "up-abc",
            sequence: 3,
            payload: chunkBytes,
            recipientPublicKeyBase64: recipientPubB64);

        var decrypted = HappierCrypto.DecryptEncryptedTransferChunkEnvelope(
            transferId: "up-abc",
            sequence: 3,
            payloadBase64: encrypted.PayloadBase64,
            encryptedDataKeyEnvelopeBase64: encrypted.EncryptedDataKeyEnvelopeBase64,
            recipientSecretKeyOrSeed: recipientSeed);
        CollectionAssert.AreEqual(chunkBytes, decrypted);

        // Wrong sequence or transferId must fail AES-256-GCM AAD authentication!
        Assert.ThrowsExactly<AuthenticationTagMismatchException>(() =>
        {
            HappierCrypto.DecryptEncryptedTransferChunkEnvelope(
                transferId: "up-abc",
                sequence: 2,
                payloadBase64: encrypted.PayloadBase64,
                encryptedDataKeyEnvelopeBase64: encrypted.EncryptedDataKeyEnvelopeBase64,
                recipientSecretKeyOrSeed: recipientSeed);
        });

        Assert.ThrowsExactly<AuthenticationTagMismatchException>(() =>
        {
            HappierCrypto.DecryptEncryptedTransferChunkEnvelope(
                transferId: "up-tampered",
                sequence: 3,
                payloadBase64: encrypted.PayloadBase64,
                encryptedDataKeyEnvelopeBase64: encrypted.EncryptedDataKeyEnvelopeBase64,
                recipientSecretKeyOrSeed: recipientSeed);
        });
    }

    [TestMethod]
    public void AttachmentPathGuardMagicBytesAndTrailerExtractionEnforceStrictContracts()
    {
        Assert.AreEqual(
            ".happier/uploads/messages/loc-1/a1b2c3d4-shot.png",
            HappierAttachmentService.NormalizeSessionAttachmentUploadPath("  .happier\\uploads\\messages\\loc-1\\a1b2c3d4-shot.png  "));
        Assert.AreEqual(
            ".happier/uploads/generated/turn-1/diagram.png",
            HappierAttachmentService.NormalizeSessionAttachmentUploadPath(".happier/uploads/generated/turn-1/diagram.png"));
        Assert.AreEqual(
            ".happier/uploads/artifacts/tool-9/report.pdf",
            HappierAttachmentService.NormalizeSessionAttachmentUploadPath(".happier/uploads/artifacts/tool-9/report.pdf"));
        Assert.AreEqual(
            "custom/media/messages/loc-2/shot.png",
            HappierAttachmentService.NormalizeSessionAttachmentUploadPath("custom/media/messages/loc-2/shot.png", "custom/media"));
        Assert.IsNull(
            HappierAttachmentService.NormalizeSessionAttachmentUploadPath("custom/media/messages/loc-2/shot.png"));
        Assert.AreEqual(
            "/tmp/happier/uploads/999/messages/loc-1/shot.webp",
            HappierAttachmentService.NormalizeSessionAttachmentUploadPath("/tmp/happier/uploads/999/messages/loc-1/shot.webp"));

        Assert.IsNull(HappierAttachmentService.NormalizeSessionAttachmentUploadPath("../etc/passwd"));
        Assert.IsNull(HappierAttachmentService.NormalizeSessionAttachmentUploadPath(".happier/uploads/messages/../secret.png"));
        Assert.IsNull(HappierAttachmentService.NormalizeSessionAttachmentUploadPath("/etc/passwd"));
        Assert.IsNull(HappierAttachmentService.NormalizeSessionAttachmentUploadPath("https://evil.example/.happier/uploads/messages/a/b.png"));
        Assert.IsNull(HappierAttachmentService.NormalizeSessionAttachmentUploadPath(".happier/uploads/messages/loc-1/bad\0.png"));

        Assert.IsTrue(HappierAttachmentService.TryDetectSupportedImageMimeType(
            [0x89, 0x50, 0x4E, 0x47, 0x0D, 0x0A, 0x1A, 0x0A, 0x00],
            out var pngMime,
            out var pngExt));
        Assert.AreEqual("image/png", pngMime);
        Assert.AreEqual(".png", pngExt);

        Assert.IsTrue(HappierAttachmentService.TryDetectSupportedImageMimeType(
            [0xFF, 0xD8, 0xFF, 0xE0, 0x00, 0x10],
            out var jpgMime,
            out _));
        Assert.AreEqual("image/jpeg", jpgMime);

        Assert.IsTrue(HappierAttachmentService.TryDetectSupportedImageMimeType(
            [0x52, 0x49, 0x46, 0x46, 0x24, 0x00, 0x00, 0x00, 0x57, 0x45, 0x42, 0x50, 0x56, 0x50, 0x38, 0x20],
            out var webpMime,
            out _));
        Assert.AreEqual("image/webp", webpMime);

        Assert.IsTrue(HappierAttachmentService.TryDetectSupportedImageMimeType(
            [0x47, 0x49, 0x46, 0x38, 0x39, 0x61, 0x01, 0x00],
            out var gifMime,
            out _));
        Assert.AreEqual("image/gif", gifMime);

        Assert.IsFalse(HappierAttachmentService.TryDetectSupportedImageMimeType(
            "<svg xmlns=\"http://www.w3.org/2000/svg\"><script>alert(1)</script></svg>"u8,
            out _,
            out _));

        var sha = new string('a', 64);
        var attachments = new List<HappierUploadedAttachmentInput>
        {
            new()
            {
                Name = "bug (1).png",
                Path = ".happier/uploads/messages/loc-9/a1b2-bug.png",
                MimeType = "image/png",
                SizeBytes = 2048,
                Sha256 = sha
            }
        };
        var validated = HappierAttachmentService.ValidateUploadedAttachmentsForSend(attachments);
        Assert.HasCount(1, validated);
        Assert.AreEqual("bug_1.png", validated[0].Name);

        var composed = HappierAttachmentService.ComposeUserMessageWithAttachments("Fix this layout glitch", validated);
        var meta = new JObject();
        HappierAttachmentService.PopulateAttachmentMetadata(meta, validated);

        // Verify canonical happierStructuredInputV1.attachments (localImage) without legacy imageInputs duplication
        var structured = meta["happierStructuredInputV1"] as JObject;
        Assert.IsNotNull(structured);
        Assert.IsNull(structured["imageInputs"], "Legacy imageInputs must not be emitted alongside attachments.");
        Assert.AreEqual("localImage", structured["attachments"]?[0]?["type"]?.Value<string>());
        Assert.AreEqual("image", structured["attachments"]?[0]?["kind"]?.Value<string>());
        Assert.AreEqual(
            "sessionAttachmentUpload",
            structured["attachments"]?[0]?["provenance"]?["kind"]?.Value<string>());

        var record = new JObject
        {
            ["role"] = "user",
            ["content"] = new JObject { ["type"] = "text", ["text"] = composed },
            ["meta"] = meta
        };
        var (cleanText, extracted) = HappierAttachmentService.ExtractUserMessageAndAttachments(record);
        Assert.AreEqual("Fix this layout glitch", cleanText);
        Assert.HasCount(1, extracted);
        Assert.AreEqual(".happier/uploads/messages/loc-9/a1b2-bug.png", extracted[0].Path);
        Assert.IsTrue(extracted[0].IsImage);

        // Image-only message strips the [attachments] block down to empty CleanText while retaining structured pill
        var imageOnlyRecord = new JObject
        {
            ["role"] = "user",
            ["content"] = new JObject
            {
                ["type"] = "text",
                ["text"] = HappierAttachmentService.ComposeUserMessageWithAttachments("", validated)
            },
            ["meta"] = meta
        };
        var (emptyCleanText, imageOnlyExtracted) = HappierAttachmentService.ExtractUserMessageAndAttachments(imageOnlyRecord);
        Assert.AreEqual(string.Empty, emptyCleanText);
        Assert.HasCount(1, imageOnlyExtracted);

        // Verify session_media.v1 extraction across meta.happier and meta.happierMedia + unavailable media + safe download MIME
        var mediaRecord = new JObject
        {
            ["role"] = "agent",
            ["meta"] = new JObject
            {
                ["happierMedia"] = new JObject
                {
                    ["kind"] = "session_media.v1",
                    ["payload"] = new JObject
                    {
                        ["media"] = new JArray(
                            new JObject
                            {
                                ["id"] = "m1",
                                ["role"] = "output",
                                ["category"] = "generated",
                                ["mediaKind"] = "image",
                                ["mimeType"] = "image/png",
                                ["name"] = "arch.png",
                                ["path"] = ".happier/uploads/generated/m1/arch.png",
                                ["sizeBytes"] = 4096,
                                ["width"] = 1024,
                                ["height"] = 768,
                                ["description"] = "System architecture diagram"
                            },
                            new JObject
                            {
                                ["id"] = "m2",
                                ["role"] = "output",
                                ["category"] = "tool-artifact",
                                ["mediaKind"] = "image",
                                ["mimeType"] = "image/svg+xml",
                                ["name"] = "vector.svg",
                                ["path"] = ".happier/uploads/artifacts/m2/vector.svg",
                                ["sizeBytes"] = 512
                            }),
                        ["unavailable"] = new JArray(
                            new JObject
                            {
                                ["id"] = "u1",
                                ["role"] = "output",
                                ["category"] = "generated",
                                ["mediaKind"] = "image",
                                ["code"] = "payload_too_large"
                            })
                    }
                }
            }
        };
        var (extractedMedia, extractedUnavailable) = HappierAttachmentService.ExtractSessionMediaAttachments(mediaRecord);
        Assert.HasCount(2, extractedMedia);
        Assert.IsTrue(extractedMedia[0].IsImage);
        Assert.AreEqual("generated", extractedMedia[0].Category);
        Assert.AreEqual(1024, extractedMedia[0].Width);
        Assert.AreEqual(768, extractedMedia[0].Height);
        Assert.AreEqual("System architecture diagram", extractedMedia[0].Description);
        Assert.IsFalse(extractedMedia[1].IsImage, "SVG must be treated as non-previewable downloadable file for safety.");
        Assert.HasCount(1, extractedUnavailable);
        Assert.AreEqual("payload_too_large", extractedUnavailable[0].Code);

        Assert.AreEqual("application/pdf", HappierAttachmentService.ResolveSafeDownloadMimeType("summary.pdf"));
        Assert.AreEqual("application/octet-stream", HappierAttachmentService.ResolveSafeDownloadMimeType("xss.html"));
        Assert.AreEqual("application/octet-stream", HappierAttachmentService.ResolveSafeDownloadMimeType("vector.svg"));
        Assert.AreEqual("report_2026.pdf", HappierAttachmentService.SanitizeDownloadFileName("report (2026).pdf"));
    }

    [TestMethod]
    public void VerifiesPendingFirstInputDeterministicLocalIdAndOptionsExtraction()
    {
        var localId = HappierService.CreateSpawnPendingFirstInputLocalId("11111111-2222-3333-4444-555555555555");
        Assert.AreEqual(
            "spawn-first:606ad6a1e72372c51776e656e3afff7bfb618ad5cd6fc2094bba1c7cb32e010d",
            localId);

        const string assistantReply = """
            Ready to deploy LightHappier on Proart. Which step should we run next?

            <options>
                <option>Deploy now</option>
                <option>Inspect config &amp; logs</option>
            </options>
            """;

        var (cleanText, options) = HappierService.ExtractTrailingOptions(assistantReply);
        Assert.AreEqual("Ready to deploy LightHappier on Proart. Which step should we run next?", cleanText);
        CollectionAssert.AreEqual(new[] { "Deploy now", "Inspect config & logs" }, options);
    }

    [TestMethod]
    public void ParsesAccessKeyJsonVariantsAndSocketIoPackets()
    {
        var mk = Convert.ToBase64String(SeqBytes(32, 0x11));
        var dataKeyCreds = HappierCrypto.TryParseCredentials(
            $$$"""{"token":"jwt-1","encryption":{"machineKey":"{{{mk}}}"}}""");
        Assert.IsNotNull(dataKeyCreds);
        Assert.AreEqual("jwt-1", dataKeyCreds.Token);
        Assert.AreEqual(HappierEncryptionVariant.DataKey, dataKeyCreds.AccountVariant);
        Assert.IsNotNull(dataKeyCreds.PublicKey);

        var legacyCreds = HappierCrypto.TryParseCredentials(
            $$"""{"token":"jwt-2","secret":"{{mk}}"}""");
        Assert.IsNotNull(legacyCreds);
        Assert.AreEqual(HappierEncryptionVariant.Legacy, legacyCreds.AccountVariant);

        var plainCreds = HappierCrypto.TryParseCredentials("""{"token":"jwt-3"}""");
        Assert.IsNotNull(plainCreds);
        Assert.AreEqual(HappierEncryptionVariant.Plain, plainCreds.AccountVariant);

        Assert.IsNull(HappierCrypto.TryParseCredentials("not-json"));

        var wsUri = HappierSocketRpcClient.BuildWebSocketUri("https://happier.aiursoft.com/");
        Assert.AreEqual("wss://happier.aiursoft.com/v1/updates/?EIO=4&transport=websocket", wsUri.ToString());

        var connectUser = HappierSocketRpcClient.BuildConnectPacket("jwt-1");
        Assert.AreEqual("""40{"token":"jwt-1","clientType":"user-scoped"}""", connectUser);

        var connectSession = HappierSocketRpcClient.BuildConnectPacket("jwt-1", "sess-9");
        Assert.AreEqual("""40{"token":"jwt-1","clientType":"session-scoped","sessionId":"sess-9"}""", connectSession);

        var ack = HappierSocketRpcClient.TryParseRpcAckPacket("""431[{"ok":true,"result":"cipher-b64"}]""", 1);
        Assert.IsNotNull(ack);
        Assert.IsTrue(ack.Ok);
        Assert.AreEqual("cipher-b64", ack.Result);

        var err = HappierSocketRpcClient.TryParseConnectErrorPacket("""44{"message":"invalid-token"}""");
        Assert.AreEqual("invalid-token", err);
    }

    [TestMethod]
    public void AccountScopedBlob_InteroperatesWithUpstreamProtocolVectorAndFallbacks()
    {
        var machineKey = Enumerable.Range(1, 32).Select(i => (byte)i).ToArray();
        var nonce = Enumerable.Range(101, 24).Select(i => (byte)i).ToArray();
        var creds = new HappierCredentials(
            Token: "jwt-1",
            AccountVariant: HappierEncryptionVariant.DataKey,
            MachineKey: machineKey,
            PublicKey: TweetNaCl.ScalarMultBase(machineKey),
            LegacySecret: null);

        var payload = new JObject
        {
            ["sessionListOrderingModeV1"] = "updated",
            ["sessionListNarrowWorkingIndicatorStyle"] = "pulse"
        };

        const string upstreamProtocolVector =
            "oQFlZmdoaWprbG1ub3BxcnN0dXZ3eHl6e3ydZpKI/pcwh1TtkFJor5Xvw7hbyZa5oSC51xpR2SZVPPMvg9TneHulx4vLka73AzHvTutXpWI7UfP0X2GomEeedHBaVUOdJLOntrnpGw44WT/S5EMZ0CNt88EXcq0oqUoYUzGznE9S8A==";

        var sealedCipher = HappierCrypto.SealAccountScopedBlob(
            creds,
            HappierCrypto.AccountScopedKindAccountSettingsName,
            HappierCrypto.AccountScopedKindAccountSettings,
            payload,
            nonce);
        Assert.AreEqual(upstreamProtocolVector, sealedCipher);

        var opened = HappierCrypto.OpenAccountScopedBlob(
            creds,
            HappierCrypto.AccountScopedKindAccountSettingsName,
            HappierCrypto.AccountScopedKindAccountSettings,
            upstreamProtocolVector) as JObject;
        Assert.IsNotNull(opened);
        Assert.AreEqual("updated", opened["sessionListOrderingModeV1"]?.Value<string>());
        Assert.AreEqual("pulse", opened["sessionListNarrowWorkingIndicatorStyle"]?.Value<string>());

        // Rejects mismatched kindByte
        Assert.IsNull(HappierCrypto.OpenAccountScopedBlob(creds, "automation_template_payload", 2, upstreamProtocolVector));

        // Legacy recovery-secret account credentials roundtrip
        var recoverySecret = Enumerable.Range(201, 32).Select(i => (byte)i).ToArray();
        var legacyCreds = HappierCrypto.TryParseCredentials(
            $$"""{"token":"jwt-legacy","secret":"{{Convert.ToBase64String(recoverySecret)}}"}""")!;
        var legacySealed = HappierCrypto.SealAccountScopedBlob(
            legacyCreds,
            HappierCrypto.AccountScopedKindAccountSettingsName,
            HappierCrypto.AccountScopedKindAccountSettings,
            new JObject { ["sessionListOrderingModeV1"] = "created" });
        var legacyOpened = HappierCrypto.OpenAccountScopedBlob(
            legacyCreds,
            HappierCrypto.AccountScopedKindAccountSettingsName,
            HappierCrypto.AccountScopedKindAccountSettings,
            legacySealed) as JObject;
        Assert.IsNotNull(legacyOpened);
        Assert.AreEqual("created", legacyOpened["sessionListOrderingModeV1"]?.Value<string>());

        // Unprefixed legacy secretbox fallback
        var unprefixedLegacy = Convert.ToBase64String(
            HappierCrypto.EncryptLegacy(new JObject { ["sessionListOrderingModeV1"] = "updated" }, recoverySecret, nonce));
        var fallbackOpened = HappierCrypto.OpenAccountScopedBlob(
            legacyCreds,
            HappierCrypto.AccountScopedKindAccountSettingsName,
            HappierCrypto.AccountScopedKindAccountSettings,
            unprefixedLegacy) as JObject;
        Assert.IsNotNull(fallbackOpened);
        Assert.AreEqual("updated", fallbackOpened["sessionListOrderingModeV1"]?.Value<string>());
    }

    [TestMethod]
    public void ClassifiesTargetUnavailableFallbackErrorsAccurately()
    {
        Assert.IsFalse(HappierAttachmentService.IsTargetUnavailableForFallback(
            new HappierRpcEnvelope { Ok = true, Result = "ok" }));
        Assert.IsFalse(HappierAttachmentService.IsTargetUnavailableForFallback(
            new HappierRpcEnvelope { Ok = false, Error = "Invalid fileName", ErrorCode = "INVALID_INPUT" }));

        Assert.IsTrue(HappierAttachmentService.IsTargetUnavailableForFallback(
            new HappierRpcEnvelope { Ok = false, Error = "RPC method not available", ErrorCode = "RPC_METHOD_NOT_AVAILABLE" }));
        Assert.IsTrue(HappierAttachmentService.IsTargetUnavailableForFallback(
            new HappierRpcEnvelope { Ok = false, Error = "RPC call timed out", ErrorCode = "RPC_TIMEOUT" }));
        Assert.IsTrue(HappierAttachmentService.IsTargetUnavailableForFallback(
            new HappierRpcEnvelope { Ok = false, Error = "Target offline", ErrorCode = "TARGET_OFFLINE" }));
        Assert.IsTrue(HappierAttachmentService.IsTargetUnavailableForFallback(
            new HappierRpcEnvelope { Ok = false, Error = "Target not connected", ErrorCode = "TARGET_NOT_CONNECTED" }));
        Assert.IsTrue(HappierAttachmentService.IsTargetUnavailableForFallback(
            new HappierRpcEnvelope { Ok = false, Error = "Session offline", ErrorCode = "SESSION_OFFLINE" }));
        Assert.IsTrue(HappierAttachmentService.IsTargetUnavailableForFallback(
            new HappierRpcEnvelope { Ok = false, Error = "Upstream socket disconnected" }));
    }
}
