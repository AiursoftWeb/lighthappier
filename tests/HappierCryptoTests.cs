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
}
