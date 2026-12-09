using System.Security.Cryptography;
using System.Text;
using Newtonsoft.Json;
using Newtonsoft.Json.Linq;

namespace Aiursoft.LightHappier.Services.Happier;

public enum HappierEncryptionVariant
{
    Plain,
    DataKey,
    Legacy
}

public sealed record HappierEncryptionContext(
    HappierEncryptionVariant Variant,
    byte[]? Key);

public sealed record EncryptedTransferChunkEnvelope(
    string PayloadBase64,
    string EncryptedDataKeyEnvelopeBase64);

public sealed record HappierCredentials(
    string Token,
    HappierEncryptionVariant AccountVariant,
    byte[]? MachineKey,
    byte[]? PublicKey,
    byte[]? LegacySecret);

public static class HappierCrypto
{
    public const string SerializedJsonSentinel = "__happierSerializedJsonValueV1";
    public const byte AccountScopedMagicV1 = 0xA1;
    public const byte AccountScopedKindAccountSettings = 1;
    public const string AccountScopedKindAccountSettingsName = "account_settings";
    private const byte EncryptedDataKeyEnvelopeVersionV1 = 0;
    private const byte DataKeyBundleVersionV0 = 0;
    private const int AesGcmNonceBytes = 12;
    private const int AesGcmTagBytes = 16;
    private const int BoxBundleMinBytes = TweetNaCl.PublicKeyBytes + TweetNaCl.NonceBytes + TweetNaCl.OverheadBytes;

    public static HappierCredentials? TryParseCredentials(
        string? accessKeyJson,
        string? token = null,
        string? machineKeyBase64 = null,
        string? publicKeyBase64 = null,
        string? legacySecretBase64 = null)
    {
        if (!string.IsNullOrWhiteSpace(accessKeyJson))
        {
            try
            {
                var root = JObject.Parse(accessKeyJson);
                var parsedToken = root["token"]?.Value<string>()?.Trim();
                if (string.IsNullOrWhiteSpace(parsedToken))
                {
                    return null;
                }

                var secretB64 = root["secret"]?.Value<string>()?.Trim();
                if (!string.IsNullOrWhiteSpace(secretB64))
                {
                    var secret = Convert.FromBase64String(secretB64);
                    if (secret.Length != 32)
                    {
                        return null;
                    }

                    var derivedMachineKey = DeriveAccountMachineKeyFromRecoverySecret(secret);
                    var derivedPubKey = DeriveBoxPublicKeyFromSeed(derivedMachineKey);
                    return new HappierCredentials(
                        Token: parsedToken,
                        AccountVariant: HappierEncryptionVariant.Legacy,
                        MachineKey: derivedMachineKey,
                        PublicKey: derivedPubKey,
                        LegacySecret: secret);
                }

                var encToken = root["encryption"];
                if (encToken is null || encToken.Type == JTokenType.Null)
                {
                    return new HappierCredentials(
                        Token: parsedToken,
                        AccountVariant: HappierEncryptionVariant.Plain,
                        MachineKey: null,
                        PublicKey: null,
                        LegacySecret: null);
                }

                if (encToken is JObject encObj)
                {
                    var mkB64 = encObj["machineKey"]?.Value<string>()?.Trim();
                    var pkB64 = encObj["publicKey"]?.Value<string>()?.Trim();
                    if (string.IsNullOrWhiteSpace(mkB64))
                    {
                        return null;
                    }

                    var mk = Convert.FromBase64String(mkB64);
                    if (mk.Length != 32)
                    {
                        return null;
                    }

                    var pk = !string.IsNullOrWhiteSpace(pkB64)
                        ? Convert.FromBase64String(pkB64)
                        : TweetNaCl.ScalarMultBase(mk);
                    return new HappierCredentials(
                        Token: parsedToken,
                        AccountVariant: HappierEncryptionVariant.DataKey,
                        MachineKey: mk,
                        PublicKey: pk,
                        LegacySecret: null);
                }
            }
            catch
            {
                return null;
            }
        }

        var cleanToken = token?.Trim();
        if (string.IsNullOrWhiteSpace(cleanToken))
        {
            return null;
        }

        if (!string.IsNullOrWhiteSpace(machineKeyBase64))
        {
            try
            {
                var mk = Convert.FromBase64String(machineKeyBase64.Trim());
                if (mk.Length != 32)
                {
                    return null;
                }

                var pk = !string.IsNullOrWhiteSpace(publicKeyBase64)
                    ? Convert.FromBase64String(publicKeyBase64.Trim())
                    : TweetNaCl.ScalarMultBase(mk);
                return new HappierCredentials(
                    Token: cleanToken,
                    AccountVariant: HappierEncryptionVariant.DataKey,
                    MachineKey: mk,
                    PublicKey: pk,
                    LegacySecret: null);
            }
            catch
            {
                return null;
            }
        }

        if (!string.IsNullOrWhiteSpace(legacySecretBase64))
        {
            try
            {
                var secret = Convert.FromBase64String(legacySecretBase64.Trim());
                if (secret.Length != 32)
                {
                    return null;
                }

                var derivedMachineKey = DeriveAccountMachineKeyFromRecoverySecret(secret);
                return new HappierCredentials(
                    Token: cleanToken,
                    AccountVariant: HappierEncryptionVariant.Legacy,
                    MachineKey: derivedMachineKey,
                    PublicKey: DeriveBoxPublicKeyFromSeed(derivedMachineKey),
                    LegacySecret: secret);
            }
            catch
            {
                return null;
            }
        }

        return new HappierCredentials(
            Token: cleanToken,
            AccountVariant: HappierEncryptionVariant.Plain,
            MachineKey: null,
            PublicKey: null,
            LegacySecret: null);
    }

    public static byte[] DeriveBoxSecretKeyFromSeed(ReadOnlySpan<byte> seed)
    {
        Span<byte> hash = stackalloc byte[64];
        SHA512.HashData(seed, hash);
        return hash[..32].ToArray();
    }

    public static byte[] DeriveBoxPublicKeyFromSeed(ReadOnlySpan<byte> seed)
    {
        var secretKey = DeriveBoxSecretKeyFromSeed(seed);
        return TweetNaCl.ScalarMultBase(secretKey);
    }

    public static byte[] DeriveAccountMachineKeyFromRecoverySecret(ReadOnlySpan<byte> recoverySecret)
    {
        var contentSeed = DeriveSecretKeyTree(recoverySecret, "Happy EnCoder", ["content"]);
        return DeriveBoxSecretKeyFromSeed(contentSeed);
    }

    public static byte[] DeriveAccountScopedSecretboxKey(ReadOnlySpan<byte> machineKey, string kind)
    {
        var info = Encoding.UTF8.GetBytes($"happier:account_scoped:{kind}:v1");
        return HMACSHA512.HashData(machineKey, info)[..32];
    }

    public static string SealAccountScopedBlob(
        HappierCredentials credentials,
        string kind,
        byte kindByte,
        JToken payload,
        byte[]? nonce = null)
    {
        var machineKey = credentials.MachineKey
                         ?? (credentials.LegacySecret is not null
                             ? DeriveAccountMachineKeyFromRecoverySecret(credentials.LegacySecret)
                             : throw new InvalidOperationException("Account encryption material is unavailable."));
        var actualNonce = nonce ?? RandomNumberGenerator.GetBytes(TweetNaCl.NonceBytes);
        if (actualNonce.Length != TweetNaCl.NonceBytes)
        {
            throw new ArgumentException("Secretbox nonce must be 24 bytes.", nameof(nonce));
        }

        var key = DeriveAccountScopedSecretboxKey(machineKey, kind);
        var plaintext = Encoding.UTF8.GetBytes(payload.ToString(Formatting.None));
        var boxed = TweetNaCl.SecretBox(plaintext, actualNonce, key);
        var output = new byte[2 + actualNonce.Length + boxed.Length];
        output[0] = AccountScopedMagicV1;
        output[1] = kindByte;
        Buffer.BlockCopy(actualNonce, 0, output, 2, actualNonce.Length);
        Buffer.BlockCopy(boxed, 0, output, 2 + actualNonce.Length, boxed.Length);
        return Convert.ToBase64String(output);
    }

    public static JToken? OpenAccountScopedBlob(
        HappierCredentials credentials,
        string kind,
        byte kindByte,
        string? ciphertextBase64)
    {
        if (string.IsNullOrWhiteSpace(ciphertextBase64))
        {
            return null;
        }

        var machineKey = credentials.MachineKey
                         ?? (credentials.LegacySecret is not null
                             ? DeriveAccountMachineKeyFromRecoverySecret(credentials.LegacySecret)
                             : null);
        if (machineKey is null)
        {
            return null;
        }

        byte[] bytes;
        try
        {
            bytes = Convert.FromBase64String(ciphertextBase64.Trim());
        }
        catch
        {
            return null;
        }

        if (bytes.Length >= 2 + TweetNaCl.NonceBytes + TweetNaCl.OverheadBytes && bytes[0] == AccountScopedMagicV1)
        {
            if (bytes[1] != kindByte)
            {
                return null;
            }

            var v1Nonce = bytes.AsSpan(2, TweetNaCl.NonceBytes);
            var v1Boxed = bytes.AsSpan(2 + TweetNaCl.NonceBytes);
            var v1Key = DeriveAccountScopedSecretboxKey(machineKey, kind);
            var v1Opened = TweetNaCl.SecretBoxOpen(v1Boxed, v1Nonce, v1Key);
            if (v1Opened is not null)
            {
                try
                {
                    return ParseSerializedJsonValue(Encoding.UTF8.GetString(v1Opened));
                }
                catch
                {
                    // Fall through to legacy secretbox compatibility check.
                }
            }
        }

        if (bytes.Length < TweetNaCl.NonceBytes + TweetNaCl.OverheadBytes)
        {
            return null;
        }

        var legacyNonce = bytes.AsSpan(0, TweetNaCl.NonceBytes);
        var legacyBoxed = bytes.AsSpan(TweetNaCl.NonceBytes);
        byte[][] candidateKeys = credentials.LegacySecret is not null
            ? [machineKey, credentials.LegacySecret]
            : [machineKey];
        foreach (var candidate in candidateKeys)
        {
            var opened = TweetNaCl.SecretBoxOpen(legacyBoxed, legacyNonce, candidate);
            if (opened is null)
            {
                continue;
            }

            try
            {
                return ParseSerializedJsonValue(Encoding.UTF8.GetString(opened));
            }
            catch
            {
                // Try next candidate key.
            }
        }

        return null;
    }

    public static byte[] DeriveSecretKeyTree(ReadOnlySpan<byte> masterSeed, string usage, IEnumerable<string> path)
    {
        var rootKey = Encoding.UTF8.GetBytes($"{usage} Master Seed");
        var i = HMACSHA512.HashData(rootKey, masterSeed);
        var key = i[..32];
        var chainCode = i[32..64];

        foreach (var segment in path)
        {
            var segBytes = Encoding.UTF8.GetBytes(segment);
            var data = new byte[1 + segBytes.Length];
            data[0] = 0;
            Buffer.BlockCopy(segBytes, 0, data, 1, segBytes.Length);
            var child = HMACSHA512.HashData(chainCode, data);
            key = child[..32];
            chainCode = child[32..64];
        }

        return key;
    }

    public static byte[] SealBoxBundle(
        ReadOnlySpan<byte> plaintext,
        ReadOnlySpan<byte> recipientPublicKey,
        byte[]? ephemeralSecretKey = null,
        byte[]? nonce = null)
    {
        if (recipientPublicKey.Length != TweetNaCl.PublicKeyBytes)
        {
            throw new ArgumentException("Recipient public key must be 32 bytes.", nameof(recipientPublicKey));
        }

        var ephSk = ephemeralSecretKey ?? RandomNumberGenerator.GetBytes(TweetNaCl.SecretKeyBytes);
        var boxNonce = nonce ?? RandomNumberGenerator.GetBytes(TweetNaCl.NonceBytes);

        var ephPk = TweetNaCl.ScalarMultBase(ephSk);
        var boxed = TweetNaCl.Box(plaintext, boxNonce, recipientPublicKey, ephSk);

        var bundle = new byte[ephPk.Length + boxNonce.Length + boxed.Length];
        Buffer.BlockCopy(ephPk, 0, bundle, 0, ephPk.Length);
        Buffer.BlockCopy(boxNonce, 0, bundle, ephPk.Length, boxNonce.Length);
        Buffer.BlockCopy(boxed, 0, bundle, ephPk.Length + boxNonce.Length, boxed.Length);
        return bundle;
    }

    public static byte[]? OpenBoxBundle(ReadOnlySpan<byte> bundle, ReadOnlySpan<byte> recipientSecretKeyOrSeed)
    {
        if (bundle.Length < BoxBundleMinBytes || recipientSecretKeyOrSeed.Length != TweetNaCl.SecretKeyBytes)
        {
            return null;
        }

        var ephemeralPublicKey = bundle[..TweetNaCl.PublicKeyBytes];
        var nonce = bundle.Slice(TweetNaCl.PublicKeyBytes, TweetNaCl.NonceBytes);
        var boxed = bundle[(TweetNaCl.PublicKeyBytes + TweetNaCl.NonceBytes)..];

        var direct = TweetNaCl.BoxOpen(boxed, nonce, ephemeralPublicKey, recipientSecretKeyOrSeed);
        if (direct is not null)
        {
            return direct;
        }

        var compatSecretKey = DeriveBoxSecretKeyFromSeed(recipientSecretKeyOrSeed);
        return TweetNaCl.BoxOpen(boxed, nonce, ephemeralPublicKey, compatSecretKey);
    }

    public static byte[] SealEncryptedDataKeyEnvelopeV1(
        ReadOnlySpan<byte> dataKey,
        ReadOnlySpan<byte> recipientPublicKey,
        byte[]? ephemeralSecretKey = null,
        byte[]? nonce = null)
    {
        var bundle = SealBoxBundle(dataKey, recipientPublicKey, ephemeralSecretKey, nonce);
        var envelope = new byte[1 + bundle.Length];
        envelope[0] = EncryptedDataKeyEnvelopeVersionV1;
        Buffer.BlockCopy(bundle, 0, envelope, 1, bundle.Length);
        return envelope;
    }

    public static byte[]? OpenEncryptedDataKeyEnvelopeV1(
        ReadOnlySpan<byte> envelope,
        ReadOnlySpan<byte> recipientSecretKeyOrSeed)
    {
        if (envelope.Length < 2 || envelope[0] != EncryptedDataKeyEnvelopeVersionV1)
        {
            return null;
        }

        return OpenBoxBundle(envelope[1..], recipientSecretKeyOrSeed);
    }

    public static string StringifySerializedJsonValue(JToken? value)
    {
        JObject envelope;
        if (value is null)
        {
            envelope = new JObject
            {
                [SerializedJsonSentinel] = true,
                ["type"] = "undefined"
            };
        }
        else
        {
            envelope = new JObject
            {
                [SerializedJsonSentinel] = true,
                ["type"] = "json",
                ["value"] = value
            };
        }

        return envelope.ToString(Formatting.None);
    }

    public static JToken? ParseSerializedJsonValue(string serialized)
    {
        if (serialized == "undefined")
        {
            return null;
        }

        using var stringReader = new StringReader(serialized);
        using var reader = new JsonTextReader(stringReader);
        reader.DateParseHandling = DateParseHandling.None;
        var parsed = JToken.Load(reader);
        if (parsed is JObject obj &&
            obj[SerializedJsonSentinel]?.Type == JTokenType.Boolean &&
            obj[SerializedJsonSentinel]!.Value<bool>())
        {
            var type = obj["type"]?.Value<string>();
            if (type == "undefined")
            {
                return null;
            }

            if (type == "json" && obj.TryGetValue("value", out var inner))
            {
                return inner;
            }
        }

        return parsed;
    }

    public static byte[] EncryptWithDataKey(JToken? value, ReadOnlySpan<byte> dataKey, byte[]? nonce = null)
    {
        if (dataKey.Length != 32)
        {
            throw new ArgumentException("Data key must be 32 bytes.", nameof(dataKey));
        }

        var actualNonce = nonce ?? RandomNumberGenerator.GetBytes(AesGcmNonceBytes);
        if (actualNonce.Length != AesGcmNonceBytes)
        {
            throw new ArgumentException("AES-GCM nonce must be 12 bytes.", nameof(nonce));
        }

        var plaintext = Encoding.UTF8.GetBytes(StringifySerializedJsonValue(value));
        var ciphertext = new byte[plaintext.Length];
        var tag = new byte[AesGcmTagBytes];

        using var aesGcm = new AesGcm(dataKey, AesGcmTagBytes);
        aesGcm.Encrypt(actualNonce, plaintext, ciphertext, tag);

        var bundle = new byte[1 + AesGcmNonceBytes + ciphertext.Length + AesGcmTagBytes];
        bundle[0] = DataKeyBundleVersionV0;
        Buffer.BlockCopy(actualNonce, 0, bundle, 1, AesGcmNonceBytes);
        Buffer.BlockCopy(ciphertext, 0, bundle, 1 + AesGcmNonceBytes, ciphertext.Length);
        Buffer.BlockCopy(tag, 0, bundle, 1 + AesGcmNonceBytes + ciphertext.Length, AesGcmTagBytes);
        return bundle;
    }

    public static JToken? DecryptWithDataKey(ReadOnlySpan<byte> bundle, ReadOnlySpan<byte> dataKey)
    {
        if (dataKey.Length != 32 ||
            bundle.Length < 1 + AesGcmNonceBytes + AesGcmTagBytes ||
            bundle[0] != DataKeyBundleVersionV0)
        {
            return null;
        }

        var nonce = bundle.Slice(1, AesGcmNonceBytes);
        var ciphertextLen = bundle.Length - 1 - AesGcmNonceBytes - AesGcmTagBytes;
        var ciphertext = bundle.Slice(1 + AesGcmNonceBytes, ciphertextLen);
        var tag = bundle.Slice(bundle.Length - AesGcmTagBytes, AesGcmTagBytes);

        var plaintext = new byte[ciphertextLen];
        try
        {
            using var aesGcm = new AesGcm(dataKey, AesGcmTagBytes);
            aesGcm.Decrypt(nonce, ciphertext, tag, plaintext);
            return ParseSerializedJsonValue(Encoding.UTF8.GetString(plaintext));
        }
        catch
        {
            return null;
        }
    }

    public static byte[] EncryptLegacy(JToken? value, ReadOnlySpan<byte> secret, byte[]? nonce = null)
    {
        var actualNonce = nonce ?? RandomNumberGenerator.GetBytes(TweetNaCl.NonceBytes);
        if (actualNonce.Length != TweetNaCl.NonceBytes)
        {
            throw new ArgumentException("Legacy nonce must be 24 bytes.", nameof(nonce));
        }

        var plaintext = Encoding.UTF8.GetBytes(StringifySerializedJsonValue(value));
        var boxed = TweetNaCl.SecretBox(plaintext, actualNonce, secret);

        var output = new byte[actualNonce.Length + boxed.Length];
        Buffer.BlockCopy(actualNonce, 0, output, 0, actualNonce.Length);
        Buffer.BlockCopy(boxed, 0, output, actualNonce.Length, boxed.Length);
        return output;
    }

    public static JToken? DecryptLegacy(ReadOnlySpan<byte> bundle, ReadOnlySpan<byte> secret)
    {
        if (bundle.Length < TweetNaCl.NonceBytes + TweetNaCl.OverheadBytes || secret.Length != TweetNaCl.KeyBytes)
        {
            return null;
        }

        var nonce = bundle[..TweetNaCl.NonceBytes];
        var boxed = bundle[TweetNaCl.NonceBytes..];
        var plaintext = TweetNaCl.SecretBoxOpen(boxed, nonce, secret);
        if (plaintext is null)
        {
            return null;
        }

        try
        {
            return ParseSerializedJsonValue(Encoding.UTF8.GetString(plaintext));
        }
        catch
        {
            return null;
        }
    }

    public static string EncryptToBase64(HappierEncryptionContext ctx, object payload)
    {
        var token = payload as JToken ?? JToken.FromObject(payload);
        return ctx.Variant switch
        {
            HappierEncryptionVariant.Plain => token.ToString(Formatting.None),
            HappierEncryptionVariant.Legacy => Convert.ToBase64String(
                EncryptLegacy(token, ctx.Key ?? throw new InvalidOperationException("Missing legacy key."))),
            HappierEncryptionVariant.DataKey => Convert.ToBase64String(
                EncryptWithDataKey(token, ctx.Key ?? throw new InvalidOperationException("Missing data key."))),
            _ => throw new ArgumentOutOfRangeException(nameof(ctx))
        };
    }

    public static JToken? DecryptFromBase64(HappierEncryptionContext ctx, string? encoded)
    {
        if (string.IsNullOrWhiteSpace(encoded))
        {
            return null;
        }

        if (ctx.Variant == HappierEncryptionVariant.Plain)
        {
            try
            {
                using var stringReader = new StringReader(encoded);
                using var reader = new JsonTextReader(stringReader);
                reader.DateParseHandling = DateParseHandling.None;
                return JToken.Load(reader);
            }
            catch
            {
                return null;
            }
        }

        if (ctx.Key is null)
        {
            return null;
        }

        byte[] raw;
        try
        {
            raw = Convert.FromBase64String(encoded.Trim());
        }
        catch
        {
            return null;
        }

        return ctx.Variant == HappierEncryptionVariant.Legacy
            ? DecryptLegacy(raw, ctx.Key)
            : DecryptWithDataKey(raw, ctx.Key);
    }

    public static HappierEncryptionContext ResolveSessionEncryptionContext(
        HappierCredentials credentials,
        string? encryptionMode,
        string? dataEncryptionKeyBase64)
    {
        if (string.Equals(encryptionMode, "plain", StringComparison.OrdinalIgnoreCase))
        {
            return new HappierEncryptionContext(HappierEncryptionVariant.Plain, null);
        }

        if (!string.IsNullOrWhiteSpace(dataEncryptionKeyBase64) && credentials.MachineKey is not null)
        {
            try
            {
                var envelope = Convert.FromBase64String(dataEncryptionKeyBase64.Trim());
                var opened = OpenEncryptedDataKeyEnvelopeV1(envelope, credentials.MachineKey);
                if (opened is { Length: 32 })
                {
                    return new HappierEncryptionContext(HappierEncryptionVariant.DataKey, opened);
                }
            }
            catch
            {
                // Fall through to account-level key fallback.
            }
        }

        if (credentials.AccountVariant == HappierEncryptionVariant.Legacy && credentials.LegacySecret is not null)
        {
            return new HappierEncryptionContext(HappierEncryptionVariant.Legacy, credentials.LegacySecret);
        }

        if (credentials.MachineKey is not null)
        {
            return new HappierEncryptionContext(HappierEncryptionVariant.DataKey, credentials.MachineKey);
        }

        return new HappierEncryptionContext(HappierEncryptionVariant.Plain, null);
    }

    public static HappierEncryptionContext ResolveMachineEncryptionContext(
        HappierCredentials credentials,
        string? publishedDataEncryptionKeyBase64)
    {
        if (!string.IsNullOrWhiteSpace(publishedDataEncryptionKeyBase64) && credentials.MachineKey is not null)
        {
            try
            {
                var envelope = Convert.FromBase64String(publishedDataEncryptionKeyBase64.Trim());
                var opened = OpenEncryptedDataKeyEnvelopeV1(envelope, credentials.MachineKey);
                if (opened is { Length: 32 })
                {
                    return new HappierEncryptionContext(HappierEncryptionVariant.DataKey, opened);
                }
            }
            catch
            {
                // Fall through to account default machine encryption.
            }
        }

        if (credentials.AccountVariant == HappierEncryptionVariant.Legacy && credentials.LegacySecret is not null)
        {
            return new HappierEncryptionContext(HappierEncryptionVariant.Legacy, credentials.LegacySecret);
        }

        if (credentials.MachineKey is not null)
        {
            return new HappierEncryptionContext(HappierEncryptionVariant.DataKey, credentials.MachineKey);
        }

        return new HappierEncryptionContext(HappierEncryptionVariant.Plain, null);
    }

    public static byte[] BuildTransferChunkAad(string transferId, int sequence)
    {
        return Encoding.UTF8.GetBytes($"{DataKeyBundleVersionV0}:{transferId}:{sequence}");
    }

    public static EncryptedTransferChunkEnvelope CreateEncryptedTransferChunkEnvelope(
        string transferId,
        int sequence,
        ReadOnlySpan<byte> payload,
        string recipientPublicKeyBase64,
        byte[]? dataKeyOverride = null,
        byte[]? nonceOverride = null)
    {
        if (string.IsNullOrWhiteSpace(transferId))
        {
            throw new ArgumentException("Transfer ID is required.", nameof(transferId));
        }

        if (sequence < 0)
        {
            throw new ArgumentOutOfRangeException(nameof(sequence), "Chunk sequence must be non-negative.");
        }

        if (string.IsNullOrWhiteSpace(recipientPublicKeyBase64))
        {
            throw new ArgumentException("Recipient public key is required.", nameof(recipientPublicKeyBase64));
        }

        var recipientPublicKey = Convert.FromBase64String(recipientPublicKeyBase64.Trim());
        if (recipientPublicKey.Length != TweetNaCl.PublicKeyBytes)
        {
            throw new ArgumentException("Recipient public key must be 32 bytes.", nameof(recipientPublicKeyBase64));
        }

        var dataKey = dataKeyOverride ?? RandomNumberGenerator.GetBytes(32);
        if (dataKey.Length != 32)
        {
            throw new ArgumentException("Transfer chunk data key must be 32 bytes.", nameof(dataKeyOverride));
        }

        var nonce = nonceOverride ?? RandomNumberGenerator.GetBytes(AesGcmNonceBytes);
        if (nonce.Length != AesGcmNonceBytes)
        {
            throw new ArgumentException("Transfer chunk nonce must be 12 bytes.", nameof(nonceOverride));
        }

        var aad = BuildTransferChunkAad(transferId, sequence);
        var ciphertext = new byte[payload.Length];
        var tag = new byte[AesGcmTagBytes];

        using (var aesGcm = new AesGcm(dataKey, AesGcmTagBytes))
        {
            aesGcm.Encrypt(nonce, payload, ciphertext, tag, aad);
        }

        var encryptedChunk = new byte[1 + AesGcmNonceBytes + ciphertext.Length + AesGcmTagBytes];
        encryptedChunk[0] = DataKeyBundleVersionV0;
        Buffer.BlockCopy(nonce, 0, encryptedChunk, 1, AesGcmNonceBytes);
        Buffer.BlockCopy(ciphertext, 0, encryptedChunk, 1 + AesGcmNonceBytes, ciphertext.Length);
        Buffer.BlockCopy(tag, 0, encryptedChunk, 1 + AesGcmNonceBytes + ciphertext.Length, AesGcmTagBytes);

        var envelope = SealEncryptedDataKeyEnvelopeV1(dataKey, recipientPublicKey);
        return new EncryptedTransferChunkEnvelope(
            PayloadBase64: Convert.ToBase64String(encryptedChunk),
            EncryptedDataKeyEnvelopeBase64: Convert.ToBase64String(envelope));
    }

    public static byte[] DecryptEncryptedTransferChunkEnvelope(
        string transferId,
        int sequence,
        string payloadBase64,
        string encryptedDataKeyEnvelopeBase64,
        ReadOnlySpan<byte> recipientSecretKeyOrSeed)
    {
        if (string.IsNullOrWhiteSpace(transferId))
        {
            throw new ArgumentException("Transfer ID is required.", nameof(transferId));
        }

        if (sequence < 0)
        {
            throw new ArgumentOutOfRangeException(nameof(sequence), "Chunk sequence must be non-negative.");
        }

        if (string.IsNullOrWhiteSpace(payloadBase64) || string.IsNullOrWhiteSpace(encryptedDataKeyEnvelopeBase64))
        {
            throw new CryptographicException("Encrypted transfer chunk payload or data key envelope is missing.");
        }

        var envelope = Convert.FromBase64String(encryptedDataKeyEnvelopeBase64.Trim());
        var dataKey = OpenEncryptedDataKeyEnvelopeV1(envelope, recipientSecretKeyOrSeed);
        if (dataKey is not { Length: 32 })
        {
            throw new CryptographicException($"Invalid encrypted transfer data key for {transferId}.");
        }

        var encryptedChunk = Convert.FromBase64String(payloadBase64.Trim());
        const int minBytes = 1 + AesGcmNonceBytes + AesGcmTagBytes;
        if (encryptedChunk.Length < minBytes || encryptedChunk[0] != DataKeyBundleVersionV0)
        {
            throw new CryptographicException($"Invalid encrypted transfer chunk bundle for {transferId}.");
        }

        var nonce = encryptedChunk.AsSpan(1, AesGcmNonceBytes);
        var ciphertextLen = encryptedChunk.Length - minBytes;
        var ciphertext = encryptedChunk.AsSpan(1 + AesGcmNonceBytes, ciphertextLen);
        var tag = encryptedChunk.AsSpan(encryptedChunk.Length - AesGcmTagBytes, AesGcmTagBytes);

        var aad = BuildTransferChunkAad(transferId, sequence);
        var plaintext = new byte[ciphertextLen];
        using var aesGcm = new AesGcm(dataKey, AesGcmTagBytes);
        aesGcm.Decrypt(nonce, ciphertext, tag, plaintext, aad);
        return plaintext;
    }
}
