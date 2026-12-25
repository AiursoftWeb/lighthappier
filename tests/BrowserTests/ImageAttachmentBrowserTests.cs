using System.Text.RegularExpressions;
using Microsoft.Playwright;
using Newtonsoft.Json.Linq;
using static Microsoft.Playwright.Assertions;

using Aiursoft.LightHappier.Tests.FakeRelay;

namespace Aiursoft.LightHappier.Tests.BrowserTests;

[TestClass]
public class ImageAttachmentBrowserTests : BrowserTestBase
{
    private FakeHappierRelayServer? _fakeRelay;

    private static readonly byte[] OneByOnePngBytes =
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

    private static readonly byte[] OneByOneBmpBytes =
    [
        0x42, 0x4D, 0x3A, 0x00, 0x00, 0x00, 0x00, 0x00, 0x00, 0x00, 0x36, 0x00, 0x00, 0x00,
        0x28, 0x00, 0x00, 0x00, 0x01, 0x00, 0x00, 0x00, 0x01, 0x00, 0x00, 0x00, 0x01, 0x00,
        0x18, 0x00, 0x00, 0x00, 0x00, 0x00, 0x04, 0x00, 0x00, 0x00, 0x13, 0x0B, 0x00, 0x00,
        0x13, 0x0B, 0x00, 0x00, 0x00, 0x00, 0x00, 0x00, 0x00, 0x00, 0x00, 0x00,
        0xFF, 0x00, 0x00, 0x00
    ];

    protected override string[] ServerArguments =>
        _fakeRelay is null
            ? ["AppSettings:AuthProvider=Local"]
            :
            [
                "AppSettings:AuthProvider=Local",
                $"Happier:ServerUrl={_fakeRelay.BaseUrl}",
                $"Happier:AccessKeyJson={_fakeRelay.AccessKeyJson}",
                "Happier:DefaultDirectory=/home/anduin/Source/Repos",
                "Happier:DefaultBackend=agy",
                "Happier:DefaultPermissionMode=yolo"
            ];

    [TestInitialize]
    public override async Task CreateServer()
    {
        _fakeRelay = new FakeHappierRelayServer();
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
    public async Task BrowserLazilyPreviewsHistoricalAttachmentsAndUploadsViaFilePickerAndClipboardPaste()
    {
        // Seed a historical attachment uploaded on another device before opening LightHappier
        var histRelPath = _fakeRelay!.SeedHistoricalAttachmentMessage(
            sessionId: "sess-active",
            userText: "Check this historical mobile screenshot.",
            fileName: "mobile-bug.png",
            mimeType: "image/png",
            fileBytes: OneByOnePngBytes);

        await Page.SetViewportSizeAsync(1280, 800);
        await Page.GotoAsync("/Account/Login?returnUrl=%2F");
        var loginForm = Page.Locator("form").Filter(new() { Has = Page.Locator("#EmailOrUserName") });
        await loginForm.Locator("#EmailOrUserName").FillAsync("admin@default.com");
        await loginForm.Locator("#Password").FillAsync("Admin@123456!");
        await loginForm.Locator("button[type=submit]").ClickAsync();
        await Expect(Page).ToHaveURLAsync(new Regex(@"\/(?:#session=.*)?$"));

        await Expect(Page.Locator("#chat-title")).ToHaveTextAsync("Build Aiursoft.LightHappier");

        // 1. Zero-bandwidth guarantee: rendering historical message with attachment downloads ZERO image bytes!
        var histPill = Page.Locator($".msg-attachment-pill[data-attachment-path='{histRelPath}']");
        await Expect(histPill).ToBeVisibleAsync();
        await Expect(histPill).ToContainTextAsync("mobile-bug.png");
        await Expect(Page.Locator("#message-list")).Not.ToContainTextAsync("[attachments]");
        Assert.AreEqual(0, _fakeRelay.BulkDownloadHitCount, "Historical attachment must not be downloaded until tapped.");

        // 2. Clicking the attachment pill lazily downloads & decrypts the image once and opens the lightbox
        await histPill.ClickAsync();
        var previewDialog = Page.Locator("#image-preview-dialog");
        await Expect(previewDialog).ToBeVisibleAsync();
        await Expect(Page.Locator("#preview-dialog-title")).ToHaveTextAsync("mobile-bug.png");

        var loadedWidth = await Page.Locator("#preview-dialog-img").EvaluateAsync<int>("img => img.naturalWidth");
        Assert.AreEqual(1, loadedWidth);
        Assert.AreEqual(1, _fakeRelay.BulkDownloadHitCount);

        await Page.Locator("#btn-close-preview").ClickAsync();
        await Expect(previewDialog).Not.ToBeVisibleAsync();

        // Clicking a second time serves instantly from local Blob memory (zero additional RPC downloads)
        await histPill.ClickAsync();
        await Expect(previewDialog).ToBeVisibleAsync();
        Assert.AreEqual(1, _fakeRelay.BulkDownloadHitCount);
        await Page.Locator("#btn-close-preview").ClickAsync();
        await Expect(previewDialog).Not.ToBeVisibleAsync();

        // 3. Stage two images via file input, remove one, and send an image-only message
        await Page.Locator("#composer-file-input").SetInputFilesAsync(
        [
            new FilePayload
            {
                Name = "first-shot.png",
                MimeType = "image/png",
                Buffer = OneByOnePngBytes
            },
            new FilePayload
            {
                Name = "remove-me.png",
                MimeType = "image/png",
                Buffer = OneByOnePngBytes
            }
        ]);

        await Expect(Page.Locator("#composer-attachments")).ToBeVisibleAsync();
        await Expect(Page.Locator("#composer-attachments .lh-staged-item")).ToHaveCountAsync(2);
        await Expect(Page.Locator("#attach-count-badge")).ToHaveTextAsync("2");

        // Remove the second staged image
        await Page.Locator("#composer-attachments .lh-staged-item").Nth(1).Locator(".lh-staged-remove").ClickAsync();
        await Expect(Page.Locator("#composer-attachments .lh-staged-item")).ToHaveCountAsync(1);
        await Expect(Page.Locator("#attach-count-badge")).ToHaveTextAsync("1");

        // Send image-only (no text in #composer-input)
        await Page.Locator("#btn-send-msg").ClickAsync();
        await Expect(Page.Locator("#composer-attachments")).Not.ToBeVisibleAsync();

        // Note: hyphen is preserved by SanitizeAttachmentFileName -> "first-shot.png"
        var sentPill = Page.Locator(".msg-attachment-pill").Filter(new() { HasText = "first-shot.png" });
        await Expect(sentPill).ToBeVisibleAsync();
        // Image uploaded in this tab already has an inline thumbnail from local Blob memory (zero extra download hits!)
        await Expect(sentPill.Locator("img.msg-attachment-thumb")).ToBeVisibleAsync();
        await Expect(Page.Locator("#btn-send-msg")).ToBeEnabledAsync();
        Assert.AreEqual(1, _fakeRelay.BulkDownloadHitCount);

        // 4. Simulate pasting a screenshot directly into #composer-input (Ctrl+V / Cmd+V) and sending with text
        var pngB64 = Convert.ToBase64String(OneByOnePngBytes);
        await Page.EvaluateAsync(
            """
            (b64) => {
                const bin = atob(b64);
                const bytes = new Uint8Array(bin.length);
                for (let i = 0; i < bin.length; i++) {
                    bytes[i] = bin.charCodeAt(i);
                }
                const file = new File([bytes], "image.png", { type: "image/png" });
                const dt = new DataTransfer();
                dt.items.add(file);
                const evt = new ClipboardEvent("paste", {
                    bubbles: true,
                    cancelable: true,
                    clipboardData: dt
                });
                document.getElementById("composer-input").dispatchEvent(evt);
            }
            """,
            pngB64);

        await Expect(Page.Locator("#composer-attachments .lh-staged-item")).ToHaveCountAsync(1);
        await Expect(Page.Locator("#composer-attachments")).ToContainTextAsync("screenshot-1.png");

        await Page.Locator("#composer-input").FillAsync("Please inspect this pasted screenshot");
        await Page.Locator("#composer-input").PressAsync("Control+Enter");

        await Expect(Page.Locator("#message-list")).ToContainTextAsync("Please inspect this pasted screenshot");
        await Expect(Page.Locator(".msg-attachment-pill").Filter(new() { HasText = "screenshot-1.png" })).ToBeVisibleAsync();
        await Expect(Page.Locator("#btn-send-msg")).ToBeEnabledAsync();

        // Verify upstream pending queue received canonical multimodal happierStructuredInputV1.attachments on both sends
        var pendingRecords = _fakeRelay.ReceivedPendingRecords.ToArray();
        Assert.HasCount(2, pendingRecords);
        foreach (var rec in pendingRecords)
        {
            Assert.AreEqual(
                "localImage",
                rec["meta"]?["happierStructuredInputV1"]?["attachments"]?[0]?["type"]?.Value<string>());
            Assert.AreEqual(
                "sessionAttachmentUpload",
                rec["meta"]?["happierStructuredInputV1"]?["attachments"]?[0]?["provenance"]?["kind"]?.Value<string>());
            Assert.IsNull(rec["meta"]?["happierStructuredInputV1"]?["imageInputs"]);
        }
    }

    [TestMethod]
    public async Task BrowserDisplaysAgentSessionMediaPreviewsDownloadsNonImageArtifactsAndHasNoOverflow()
    {
        var generatedPath = _fakeRelay!.SeedAgentSessionMediaMessage(
            sessionId: "sess-active",
            agentText: "Generated your UI mockup.",
            fileName: "mockup.png",
            mimeType: "image/png",
            fileBytes: OneByOnePngBytes,
            category: "generated",
            metaKey: "happier",
            width: 800,
            height: 600,
            description: "Clean mobile layout mockup");

        var pdfBytes = System.Text.Encoding.UTF8.GetBytes("%PDF-1.4\n%browser-artifact\n");
        var artifactPath = _fakeRelay.SeedAgentSessionMediaMessage(
            sessionId: "sess-active",
            agentText: null,
            fileName: "bundle-report.pdf",
            mimeType: "application/pdf",
            fileBytes: pdfBytes,
            category: "tool-artifact",
            metaKey: "happierMedia",
            unavailableCode: "file_missing");

        await Page.SetViewportSizeAsync(1440, 900);
        await Page.GotoAsync("/Account/Login?returnUrl=%2F");
        var loginForm = Page.Locator("form").Filter(new() { Has = Page.Locator("#EmailOrUserName") });
        await loginForm.Locator("#EmailOrUserName").FillAsync("admin@default.com");
        await loginForm.Locator("#Password").FillAsync("Admin@123456!");
        await loginForm.Locator("button[type=submit]").ClickAsync();
        await Expect(Page).ToHaveURLAsync(new Regex(@"\/(?:#session=.*)?$"));
        await Expect(Page.Locator("#chat-title")).ToHaveTextAsync("Build Aiursoft.LightHappier");

        // 1. Agent generated image pill renders with Generated badge & dimensions without auto-downloading
        var genPill = Page.Locator($".msg-row-agent .msg-attachment-pill[data-attachment-path='{generatedPath}']");
        await Expect(genPill).ToBeVisibleAsync();
        await Expect(genPill).ToContainTextAsync("mockup.png");
        await Expect(genPill).ToContainTextAsync("Generated");
        await Expect(genPill).ToContainTextAsync("800\u00d7600");
        Assert.AreEqual(0, _fakeRelay.BulkDownloadHitCount);

        // 2. Clicking agent generated image opens preview lightbox and lazily downloads once
        await genPill.ClickAsync();
        var previewDialog = Page.Locator("#image-preview-dialog");
        await Expect(previewDialog).ToBeVisibleAsync();
        await Expect(Page.Locator("#preview-dialog-title")).ToHaveTextAsync("mockup.png");
        await Expect(Page.Locator("#preview-dialog-size")).ToContainTextAsync("800\u00d7600");
        Assert.AreEqual(1, _fakeRelay.BulkDownloadHitCount);
        await Page.Locator("#btn-close-preview").ClickAsync();
        await Expect(previewDialog).Not.ToBeVisibleAsync();

        // 3. Media-only agent turn renders non-image artifact pill + unavailable badge without an empty text bubble
        var artifactPill = Page.Locator($".msg-row-agent .msg-attachment-pill.is-file[data-attachment-path='{artifactPath}']");
        await Expect(artifactPill).ToBeVisibleAsync();
        await Expect(artifactPill).ToContainTextAsync("bundle-report.pdf");
        await Expect(artifactPill).ToContainTextAsync("Tap to download");
        await Expect(Page.Locator(".msg-attachment-pill.is-unavailable")).ToContainTextAsync("file_missing");

        var mediaOnlyAgentRow = Page.Locator(".msg-row-agent").Filter(new() { Has = artifactPill });
        await Expect(mediaOnlyAgentRow.Locator(".msg-bubble")).ToHaveCountAsync(0);

        // 4. Clicking non-image artifact triggers a download event without opening the image preview lightbox
        var downloadTask = Page.WaitForDownloadAsync();
        await artifactPill.ClickAsync();
        var download = await downloadTask;
        Assert.AreEqual("bundle-report.pdf", download.SuggestedFilename);
        await Expect(previewDialog).Not.ToBeVisibleAsync();
        Assert.AreEqual(2, _fakeRelay.BulkDownloadHitCount);

        // 5. Verify zero horizontal overflow across 1440x900, 390x844, and 320x568
        foreach (var (w, h) in new[] { (1440, 900), (390, 844), (320, 568) })
        {
            await Page.SetViewportSizeAsync(w, h);
            var overflow = await Page.EvaluateAsync<int>("() => document.documentElement.scrollWidth - window.innerWidth");
            Assert.IsLessThanOrEqualTo(0, overflow, $"Horizontal overflow detected at {w}x{h} (overflow={overflow}px).");
        }
    }

    [TestMethod]
    public async Task BrowserAutoTranscodesBmpDetectsExtensionlessGalleryImageAndSurfacesSessionExpiry()
    {
        await Page.SetViewportSizeAsync(1440, 900);
        await Page.GotoAsync("/Account/Login?returnUrl=%2F");
        var loginForm = Page.Locator("form").Filter(new() { Has = Page.Locator("#EmailOrUserName") });
        await loginForm.Locator("#EmailOrUserName").FillAsync("admin@default.com");
        await loginForm.Locator("#Password").FillAsync("Admin@123456!");
        await loginForm.Locator("button[type=submit]").ClickAsync();
        await Expect(Page).ToHaveURLAsync(new Regex(@"\/(?:#session=.*)?$"));
        await Expect(Page.Locator("#chat-title")).ToHaveTextAsync("Build Aiursoft.LightHappier");

        // 1. Stage a BMP image (must auto-transcode to PNG) and an extensionless gallery PNG with empty MIME (must sniff PNG magic bytes)
        await Page.Locator("#composer-file-input").SetInputFilesAsync(
        [
            new FilePayload
            {
                Name = "mobile-capture.bmp",
                MimeType = "image/bmp",
                Buffer = OneByOneBmpBytes
            },
            new FilePayload
            {
                Name = "1000008618",
                MimeType = string.Empty,
                Buffer = OneByOnePngBytes
            }
        ]);

        await Expect(Page.Locator("#composer-attachments")).ToBeVisibleAsync();
        await Expect(Page.Locator("#composer-attachments .lh-staged-item")).ToHaveCountAsync(2);
        await Expect(Page.Locator("#composer-attachments")).ToContainTextAsync("mobile-capture.png");
        await Expect(Page.Locator("#composer-attachments")).ToContainTextAsync("1000008618.png");

        // 2. Upload and send both converted/sniffed images cleanly
        await Page.Locator("#btn-send-msg").ClickAsync();
        await Expect(Page.Locator("#composer-attachments")).Not.ToBeVisibleAsync();
        await Expect(Page.Locator(".msg-attachment-pill").Filter(new() { HasText = "mobile-capture.png" })).ToBeVisibleAsync();
        await Expect(Page.Locator(".msg-attachment-pill").Filter(new() { HasText = "1000008618.png" })).ToBeVisibleAsync();
        await Expect(Page.Locator("#btn-send-msg")).ToBeEnabledAsync();
        await Expect(Page.Locator("#error-toast")).ToBeHiddenAsync();

        // 3. Expire auth cookie and verify upload surfaces a clear sign-in expiry error instead of "HTTP 200"
        await Page.Context.ClearCookiesAsync();
        await Page.Locator("#composer-file-input").SetInputFilesAsync(
        [
            new FilePayload
            {
                Name = "after-expiry.png",
                MimeType = "image/png",
                Buffer = OneByOnePngBytes
            }
        ]);
        await Expect(Page.Locator("#composer-attachments .lh-staged-item")).ToHaveCountAsync(1);
        await Page.Locator("#btn-send-msg").ClickAsync();
        await Expect(Page.Locator("#error-toast")).ToBeVisibleAsync();
        await Expect(Page.Locator("#error-toast")).ToContainTextAsync("session expired");
        await Expect(Page.Locator("#error-toast")).Not.ToContainTextAsync("HTTP 200");

        // 4. Verify zero horizontal overflow across 1440x900, 390x844, and 320x568
        foreach (var (w, h) in new[] { (1440, 900), (390, 844), (320, 568) })
        {
            await Page.SetViewportSizeAsync(w, h);
            var overflow = await Page.EvaluateAsync<int>("() => document.documentElement.scrollWidth - window.innerWidth");
            Assert.IsLessThanOrEqualTo(0, overflow, $"Horizontal overflow detected at {w}x{h} (overflow={overflow}px).");
        }
    }
}
