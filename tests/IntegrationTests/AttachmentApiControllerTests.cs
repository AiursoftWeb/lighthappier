using System.Net;
using System.Security.Cryptography;
using System.Text;
using Aiursoft.LightHappier.Services.Happier;
using Microsoft.Net.Http.Headers;
using Newtonsoft.Json;
using Newtonsoft.Json.Linq;

using Aiursoft.LightHappier.Tests.FakeRelay;

namespace Aiursoft.LightHappier.Tests.IntegrationTests;

[TestClass]
public class AttachmentApiControllerTests : TestBase
{
    private FakeHappierRelayServer? _fakeRelay;

    // Valid 1x1 PNG header + IDAT/IEND padded with deterministic payload > 2 KB to exercise 3 encrypted chunks (1024 B each)
    private static byte[] CreateMultiChunkPngBytes(int totalLength = 2600)
    {
        byte[] minimalPng =
        [
            0x89, 0x50, 0x4E, 0x47, 0x0D, 0x0A, 0x1A, 0x0A,
            0x00, 0x00, 0x00, 0x0D, 0x49, 0x48, 0x44, 0x52,
            0x00, 0x00, 0x00, 0x01, 0x00, 0x00, 0x00, 0x01,
            0x08, 0x06, 0x00, 0x00, 0x00, 0x1F, 0x15, 0xC4,
            0x89, 0x00, 0x00, 0x00, 0x0A, 0x49, 0x44, 0x41,
            0x54, 0x78, 0x9C, 0x63, 0x00, 0x01, 0x00, 0x00,
            0x05, 0x00, 0x01, 0x0D, 0x0A, 0x2D, 0xB4, 0x00,
            0x00, 0x00, 0x00, 0x49, 0x45, 0x4E, 0x44, 0xAE,
            0x42, 0x60, 0x82
        ];

        var buf = new byte[Math.Max(totalLength, minimalPng.Length)];
        Buffer.BlockCopy(minimalPng, 0, buf, 0, minimalPng.Length);
        for (var i = minimalPng.Length; i < buf.Length; i++)
        {
            buf[i] = (byte)((i * 31 + 7) & 0xFF);
        }

        return buf;
    }

    private static byte[] CreateMinimalWebpBytes()
    {
        return
        [
            0x52, 0x49, 0x46, 0x46, 0x14, 0x00, 0x00, 0x00,
            0x57, 0x45, 0x42, 0x50, 0x56, 0x50, 0x38, 0x20,
            0x08, 0x00, 0x00, 0x00, 0x00, 0x00, 0x00, 0x00,
            0x00, 0x00, 0x00, 0x00
        ];
    }

    protected override string[] ServerArguments =>
        _fakeRelay is null
            ? []
            :
            [
                $"Happier:ServerUrl={_fakeRelay.BaseUrl}",
                $"Happier:AccessKeyJson={_fakeRelay.AccessKeyJson}",
                "Happier:DefaultDirectory=/home/anduin/Source/Repos",
                "Happier:DefaultBackend=agy",
                "Happier:DefaultPermissionMode=yolo"
            ];

    [TestInitialize]
    public override async Task CreateServer()
    {
        _fakeRelay = new FakeHappierRelayServer
        {
            BulkTransferChunkSizeBytes = 1024
        };
        await _fakeRelay.StartAsync();
        await base.CreateServer();
    }

    [TestCleanup]
    public override async Task CleanServer()
    {
        await base.CleanServer();
        if (_fakeRelay is not null)
        {
            await _fakeRelay.DisposeAsync();
            _fakeRelay = null;
        }
    }

    [TestMethod]
    public async Task UploadsMultiChunkImageToActiveSessionComposesMultimodalMetadataAndDownloadsCachedPreview()
    {
        await LoginAsAdmin();
        var csrf = await GetAntiCsrfToken("/");
        var pngBytes = CreateMultiChunkPngBytes();
        var expectedSha = Convert.ToHexStringLower(SHA256.HashData(pngBytes));

        // 1. Upload 2.6 KB PNG over 3 encrypted 1 KB chunks on active session RPC
        using (var form = new MultipartFormDataContent())
        {
            var fileContent = new ByteArrayContent(pngBytes);
            fileContent.Headers.ContentType = System.Net.Http.Headers.MediaTypeHeaderValue.Parse("image/png");
            form.Add(fileContent, "file", "console screenshot.png");
            form.Add(new StringContent("loc-img-1"), "messageLocalId");

            using var upReq = new HttpRequestMessage(HttpMethod.Post, "/api/happier/sessions/sess-active/attachments");
            upReq.Content = form;
            upReq.Headers.Add("RequestVerificationToken", csrf);

            using var upResp = await Http.SendAsync(upReq);
            upResp.EnsureSuccessStatusCode();

            var upDto = JsonConvert.DeserializeObject<HappierUploadAttachmentResponse>(
                await upResp.Content.ReadAsStringAsync())!;
            Assert.IsTrue(upDto.Ok);
            Assert.AreEqual("session", upDto.Transport);
            Assert.AreEqual("loc-img-1", upDto.MessageLocalId);
            Assert.AreEqual("console_screenshot.png", upDto.Attachment.Name);
            Assert.AreEqual("image/png", upDto.Attachment.MimeType);
            Assert.AreEqual(pngBytes.Length, upDto.Attachment.SizeBytes);
            Assert.AreEqual(expectedSha, upDto.Attachment.Sha256);
            Assert.IsTrue(upDto.Attachment.IsImage);
            Assert.StartsWith(".happier/uploads/messages/loc-img-1/", upDto.Attachment.Path);

            var chunkCalls = _fakeRelay!.RpcCalls
                .Where(c => c.Method == "sess-active:daemon.bulkTransfer.upload.chunk")
                .ToList();
            Assert.HasCount(3, chunkCalls, "2.6 KB payload with 1 KB chunkSizeBytes must transfer as 3 encrypted chunks.");

            // 2. Send image + text user message and verify both [attachments] trailer AND native multimodal metadata
            var sendPayload = new HappierSendMessageRequest
            {
                Text = "What is causing this misaligned button?",
                LocalId = "loc-img-1",
                Attachments =
                [
                    new HappierUploadedAttachmentInput
                    {
                        Name = upDto.Attachment.Name,
                        Path = upDto.Attachment.Path,
                        MimeType = upDto.Attachment.MimeType,
                        SizeBytes = upDto.Attachment.SizeBytes,
                        Sha256 = upDto.Attachment.Sha256!
                    }
                ]
            };

            using var sendReq = new HttpRequestMessage(HttpMethod.Post, "/api/happier/sessions/sess-active/messages");
            sendReq.Content = new StringContent(JsonConvert.SerializeObject(sendPayload), Encoding.UTF8, "application/json");
            sendReq.Headers.Add("RequestVerificationToken", csrf);
            using var sendResp = await Http.SendAsync(sendReq);
            sendResp.EnsureSuccessStatusCode();

            Assert.IsTrue(_fakeRelay.ReceivedPendingRecords.TryDequeue(out var pendingRecord));
            Assert.IsNotNull(pendingRecord);
            var wireText = pendingRecord["content"]?["text"]?.Value<string>() ?? string.Empty;
            Assert.Contains("What is causing this misaligned button?", wireText);
            Assert.Contains("[attachments]", wireText);
            Assert.Contains(upDto.Attachment.Path, wireText);

            var happierMeta = pendingRecord["meta"]?["happier"] as JObject;
            Assert.AreEqual("attachments.v1", happierMeta?["kind"]?.Value<string>());
            Assert.AreEqual(
                expectedSha,
                happierMeta?["payload"]?["attachments"]?[0]?["sha256"]?.Value<string>());

            var structuredMeta = pendingRecord["meta"]?["happierStructuredInputV1"] as JObject;
            Assert.AreEqual(1, structuredMeta?["v"]?.Value<int>());
            Assert.AreEqual(
                "sessionAttachmentUpload",
                structuredMeta?["imageInputs"]?[0]?["provenance"]?["kind"]?.Value<string>());
            Assert.AreEqual(
                upDto.Attachment.Path,
                structuredMeta?["imageInputs"]?[0]?["localPath"]?.Value<string>());

            // 3. Also send an image-only message (empty text)
            var imgOnlyPayload = new HappierSendMessageRequest
            {
                Text = "",
                LocalId = "loc-img-only",
                Attachments = sendPayload.Attachments
            };
            using var imgOnlyReq = new HttpRequestMessage(HttpMethod.Post, "/api/happier/sessions/sess-active/messages");
            imgOnlyReq.Content = new StringContent(JsonConvert.SerializeObject(imgOnlyPayload), Encoding.UTF8, "application/json");
            imgOnlyReq.Headers.Add("RequestVerificationToken", csrf);
            using var imgOnlyResp = await Http.SendAsync(imgOnlyReq);
            imgOnlyResp.EnsureSuccessStatusCode();

            // 4. Polling messages fetches ZERO image bytes and strips [attachments] boilerplate cleanly
            Assert.AreEqual(0, _fakeRelay.BulkDownloadHitCount);
            using var msgResp = await Http.GetAsync("/api/happier/sessions/sess-active/messages?limit=12");
            msgResp.EnsureSuccessStatusCode();
            Assert.AreEqual(0, _fakeRelay.BulkDownloadHitCount, "Polling messages must not download attachment bytes.");

            var msgDto = JsonConvert.DeserializeObject<HappierMessagesResponse>(
                await msgResp.Content.ReadAsStringAsync())!;
            var sentWithText = msgDto.Messages.First(m => m.LocalId == "loc-img-1");
            Assert.AreEqual("What is causing this misaligned button?", sentWithText.Text);
            Assert.IsNotNull(sentWithText.Attachments);
            Assert.HasCount(1, sentWithText.Attachments);
            Assert.AreEqual(upDto.Attachment.Path, sentWithText.Attachments[0].Path);

            var sentImageOnly = msgDto.Messages.First(m => m.LocalId == "loc-img-only");
            Assert.AreEqual(string.Empty, sentImageOnly.Text);
            Assert.IsNotNull(sentImageOnly.Attachments);
            Assert.HasCount(1, sentImageOnly.Attachments);

            // 5. Lazy preview download decrypts multi-chunk image, sets immutable private cache headers, and honors ETag 304
            var dlUrl = $"/api/happier/sessions/sess-active/attachments?path={Uri.EscapeDataString(upDto.Attachment.Path)}";
            using var dlResp = await Http.GetAsync(dlUrl);
            dlResp.EnsureSuccessStatusCode();
            Assert.AreEqual(1, _fakeRelay.BulkDownloadHitCount);
            Assert.AreEqual("image/png", dlResp.Content.Headers.ContentType?.MediaType);
            StringAssert.Contains(dlResp.Headers.CacheControl?.ToString() ?? string.Empty, "immutable");
            Assert.AreEqual("nosniff", dlResp.Headers.GetValues(HeaderNames.XContentTypeOptions).FirstOrDefault());

            var downloadedBytes = await dlResp.Content.ReadAsByteArrayAsync();
            CollectionAssert.AreEqual(pngBytes, downloadedBytes);

            var etag = dlResp.Headers.ETag?.Tag;
            Assert.IsFalse(string.IsNullOrWhiteSpace(etag));

            using var cachedReq = new HttpRequestMessage(HttpMethod.Get, dlUrl);
            cachedReq.Headers.IfNoneMatch.Add(new System.Net.Http.Headers.EntityTagHeaderValue(etag!));
            using var cachedResp = await Http.SendAsync(cachedReq);
            Assert.AreEqual(HttpStatusCode.NotModified, cachedResp.StatusCode);
        }
    }

    [TestMethod]
    public async Task UploadsAndDownloadsViaMachineDaemonFallbackWhenSessionIsInactive()
    {
        await LoginAsAdmin();
        var csrf = await GetAntiCsrfToken("/");
        var webpBytes = CreateMinimalWebpBytes();

        using var form = new MultipartFormDataContent();
        form.Add(new ByteArrayContent(webpBytes), "file", "diagram.webp");
        form.Add(new StringContent("loc-idle-1"), "messageLocalId");

        using var upReq = new HttpRequestMessage(HttpMethod.Post, "/api/happier/sessions/sess-idle/attachments");
        upReq.Content = form;
        upReq.Headers.Add("RequestVerificationToken", csrf);

        using var upResp = await Http.SendAsync(upReq);
        upResp.EnsureSuccessStatusCode();
        var upDto = JsonConvert.DeserializeObject<HappierUploadAttachmentResponse>(
            await upResp.Content.ReadAsStringAsync())!;

        Assert.IsTrue(upDto.Ok);
        Assert.AreEqual("machine", upDto.Transport);
        Assert.AreEqual("image/webp", upDto.Attachment.MimeType);
        Assert.IsTrue(_fakeRelay!.RpcCalls.Any(c =>
            c.Method == "machine-proart:daemon.bulkTransfer.upload.init" &&
            c.DecryptedParams?["workspaceRootPath"]?.Value<string>() == "/home/anduin/CICI"));

        var dlUrl = $"/api/happier/sessions/sess-idle/attachments?path={Uri.EscapeDataString(upDto.Attachment.Path)}";
        using var dlResp = await Http.GetAsync(dlUrl);
        dlResp.EnsureSuccessStatusCode();
        Assert.AreEqual("image/webp", dlResp.Content.Headers.ContentType?.MediaType);
        CollectionAssert.AreEqual(webpBytes, await dlResp.Content.ReadAsByteArrayAsync());
        Assert.IsTrue(_fakeRelay.RpcCalls.Any(c =>
            c.Method == "machine-proart:daemon.bulkTransfer.download.init" &&
            (c.DecryptedParams?["path"]?.Value<string>() ?? string.Empty).StartsWith("/home/anduin/CICI/.happier/uploads/", StringComparison.Ordinal)));
    }

    [TestMethod]
    public async Task RejectsMissingCsrfDisguisedSvgAndPathTraversalRequests()
    {
        await LoginAsAdmin();

        // 1. Missing CSRF token rejected with 400
        using (var noCsrfForm = new MultipartFormDataContent())
        {
            noCsrfForm.Add(new ByteArrayContent(CreateMinimalWebpBytes()), "file", "a.webp");
            using var noCsrfResp = await Http.PostAsync("/api/happier/sessions/sess-active/attachments", noCsrfForm);
            Assert.AreEqual(HttpStatusCode.BadRequest, noCsrfResp.StatusCode);
        }

        var csrf = await GetAntiCsrfToken("/");

        // 2. SVG disguised as .png rejected by magic-byte inspection
        using (var svgForm = new MultipartFormDataContent())
        {
            var svgBytes = Encoding.UTF8.GetBytes("<svg xmlns=\"http://www.w3.org/2000/svg\"><script>alert(1)</script></svg>");
            var part = new ByteArrayContent(svgBytes);
            part.Headers.ContentType = System.Net.Http.Headers.MediaTypeHeaderValue.Parse("image/png");
            svgForm.Add(part, "file", "disguised.png");

            using var svgReq = new HttpRequestMessage(HttpMethod.Post, "/api/happier/sessions/sess-active/attachments");
            svgReq.Content = svgForm;
            svgReq.Headers.Add("RequestVerificationToken", csrf);
            using var svgResp = await Http.SendAsync(svgReq);
            Assert.AreEqual(HttpStatusCode.BadRequest, svgResp.StatusCode);
            var err = JsonConvert.DeserializeObject<HappierErrorResponse>(await svgResp.Content.ReadAsStringAsync())!;
            Assert.AreEqual("unsupported_image_type", err.Code);
        }

        // 3. Path traversal / arbitrary file read rejected before any RPC is attempted
        foreach (var badPath in new[] { "../../etc/passwd", "/etc/hostname", ".happier/uploads/messages/../secret.png" })
        {
            using var badResp = await Http.GetAsync(
                $"/api/happier/sessions/sess-active/attachments?path={Uri.EscapeDataString(badPath)}");
            Assert.AreEqual(HttpStatusCode.BadRequest, badResp.StatusCode);
            var err = JsonConvert.DeserializeObject<HappierErrorResponse>(await badResp.Content.ReadAsStringAsync())!;
            Assert.AreEqual("invalid_attachment_path", err.Code);
        }
        Assert.AreEqual(0, _fakeRelay!.BulkDownloadHitCount);
    }
}
