using System.Buffers.Binary;
using System.Numerics;
using System.Security.Cryptography;

namespace Aiursoft.LightHappier.Services.Happier;

/// <summary>
/// Self-contained pure C# implementation of TweetNaCl X25519, HSalsa20, XSalsa20, and Poly1305
/// primitives required by Happier's E2EE box and legacy secretbox wire formats.
/// </summary>
public static class TweetNaCl
{
    public const int KeyBytes = 32;
    public const int NonceBytes = 24;
    public const int OverheadBytes = 16;
    public const int PublicKeyBytes = 32;
    public const int SecretKeyBytes = 32;

    private const int ZeroBytes = 32;
    private const int BoxZeroBytes = 16;

    private static readonly byte[] Sigma = "expand 32-byte k"u8.ToArray();
    private static readonly byte[] Zero16 = new byte[16];
    private static readonly byte[] BasePoint9 = CreateBasePoint9();
    private static readonly long[] Const121665 = Create121665();
    private static readonly int[] MinusP = [5, 0, 0, 0, 0, 0, 0, 0, 0, 0, 0, 0, 0, 0, 0, 0, 252];

    private static byte[] CreateBasePoint9()
    {
        var point = new byte[32];
        point[0] = 9;
        return point;
    }

    private static long[] Create121665()
    {
        var r = new long[16];
        r[0] = 0xdb41;
        r[1] = 1;
        return r;
    }

    public static byte[] ScalarMultBase(ReadOnlySpan<byte> secretKey)
    {
        return ScalarMult(secretKey, BasePoint9);
    }

    public static byte[] ScalarMult(ReadOnlySpan<byte> scalar, ReadOnlySpan<byte> point)
    {
        if (scalar.Length != 32)
        {
            throw new ArgumentException("Scalar must be 32 bytes.", nameof(scalar));
        }

        if (point.Length != 32)
        {
            throw new ArgumentException("Point must be 32 bytes.", nameof(point));
        }

        Span<byte> z = stackalloc byte[32];
        scalar.CopyTo(z);
        z[31] = (byte)((scalar[31] & 127) | 64);
        z[0] &= 248;

        var x = new long[16];
        var a = new long[16];
        var b = new long[16];
        var c = new long[16];
        var d = new long[16];
        var e = new long[16];
        var f = new long[16];

        Unpack25519(x, point);
        for (var i = 0; i < 16; i++)
        {
            b[i] = x[i];
        }

        a[0] = 1;
        d[0] = 1;

        for (var i = 254; i >= 0; i--)
        {
            var r = (z[i >> 3] >> (i & 7)) & 1;
            Sel25519(a, b, r);
            Sel25519(c, d, r);
            Add25519(e, a, c);
            Sub25519(a, a, c);
            Add25519(c, b, d);
            Sub25519(b, b, d);
            Square25519(d, e);
            Square25519(f, a);
            Mul25519(a, c, a);
            Mul25519(c, b, e);
            Add25519(e, a, c);
            Sub25519(a, a, c);
            Square25519(b, a);
            Sub25519(c, d, f);
            Mul25519(a, c, Const121665);
            Add25519(a, a, d);
            Mul25519(c, c, a);
            Mul25519(a, d, f);
            Mul25519(d, b, x);
            Square25519(b, e);
            Sel25519(a, b, r);
            Sel25519(c, d, r);
        }

        Inv25519(c, c);
        Mul25519(a, a, c);
        var q = new byte[32];
        Pack25519(q, a);
        return q;
    }

    public static byte[] BoxBeforeNm(ReadOnlySpan<byte> theirPublicKey, ReadOnlySpan<byte> mySecretKey)
    {
        var sharedPoint = ScalarMult(mySecretKey, theirPublicKey);
        var sharedKey = new byte[32];
        CoreSalsa20(sharedKey, Zero16, sharedPoint, Sigma, hsalsa: true);
        return sharedKey;
    }

    public static byte[] Box(
        ReadOnlySpan<byte> plaintext,
        ReadOnlySpan<byte> nonce,
        ReadOnlySpan<byte> theirPublicKey,
        ReadOnlySpan<byte> mySecretKey)
    {
        var sharedKey = BoxBeforeNm(theirPublicKey, mySecretKey);
        return SecretBox(plaintext, nonce, sharedKey);
    }

    public static byte[]? BoxOpen(
        ReadOnlySpan<byte> box,
        ReadOnlySpan<byte> nonce,
        ReadOnlySpan<byte> theirPublicKey,
        ReadOnlySpan<byte> mySecretKey)
    {
        var sharedKey = BoxBeforeNm(theirPublicKey, mySecretKey);
        return SecretBoxOpen(box, nonce, sharedKey);
    }

    public static byte[] SecretBox(ReadOnlySpan<byte> plaintext, ReadOnlySpan<byte> nonce, ReadOnlySpan<byte> key)
    {
        if (nonce.Length != NonceBytes)
        {
            throw new ArgumentException("Nonce must be 24 bytes.", nameof(nonce));
        }

        if (key.Length != KeyBytes)
        {
            throw new ArgumentException("Key must be 32 bytes.", nameof(key));
        }

        var paddedLen = ZeroBytes + plaintext.Length;
        var m = new byte[paddedLen];
        plaintext.CopyTo(m.AsSpan(ZeroBytes));

        var c = new byte[paddedLen];
        StreamXSalsa20Xor(c, m, paddedLen, nonce, key);
        Poly1305Mac(c.AsSpan(16, 16), c.AsSpan(32, paddedLen - 32), c.AsSpan(0, 32));

        var output = new byte[paddedLen - BoxZeroBytes];
        c.AsSpan(BoxZeroBytes).CopyTo(output);
        return output;
    }

    public static byte[]? SecretBoxOpen(ReadOnlySpan<byte> box, ReadOnlySpan<byte> nonce, ReadOnlySpan<byte> key)
    {
        if (box.Length < OverheadBytes || nonce.Length != NonceBytes || key.Length != KeyBytes)
        {
            return null;
        }

        var paddedLen = BoxZeroBytes + box.Length;
        var c = new byte[paddedLen];
        box.CopyTo(c.AsSpan(BoxZeroBytes));

        Span<byte> subKey = stackalloc byte[32];
        StreamXSalsa20(subKey, 32, nonce, key);

        Span<byte> computedTag = stackalloc byte[16];
        Poly1305Mac(computedTag, c.AsSpan(32, paddedLen - 32), subKey);
        if (!CryptographicOperations.FixedTimeEquals(computedTag, c.AsSpan(16, 16)))
        {
            return null;
        }

        var m = new byte[paddedLen];
        StreamXSalsa20Xor(m, c, paddedLen, nonce, key);

        var plaintext = new byte[paddedLen - ZeroBytes];
        m.AsSpan(ZeroBytes).CopyTo(plaintext);
        return plaintext;
    }

    private static void StreamXSalsa20(Span<byte> output, int length, ReadOnlySpan<byte> nonce, ReadOnlySpan<byte> key)
    {
        Span<byte> subKey = stackalloc byte[32];
        CoreSalsa20(subKey, nonce[..16], key, Sigma, hsalsa: true);
        StreamSalsa20Xor(output, ReadOnlySpan<byte>.Empty, hasMessage: false, length, nonce.Slice(16, 8), subKey);
    }

    private static void StreamXSalsa20Xor(
        Span<byte> output,
        ReadOnlySpan<byte> message,
        int length,
        ReadOnlySpan<byte> nonce,
        ReadOnlySpan<byte> key)
    {
        Span<byte> subKey = stackalloc byte[32];
        CoreSalsa20(subKey, nonce[..16], key, Sigma, hsalsa: true);
        StreamSalsa20Xor(output, message, hasMessage: true, length, nonce.Slice(16, 8), subKey);
    }

    private static void StreamSalsa20Xor(
        Span<byte> output,
        ReadOnlySpan<byte> message,
        bool hasMessage,
        int length,
        ReadOnlySpan<byte> nonce8,
        ReadOnlySpan<byte> key)
    {
        if (length <= 0)
        {
            return;
        }

        Span<byte> z = stackalloc byte[16];
        nonce8[..8].CopyTo(z);
        Span<byte> block = stackalloc byte[64];

        var offset = 0;
        var remaining = length;
        while (remaining >= 64)
        {
            CoreSalsa20(block, z, key, Sigma, hsalsa: false);
            for (var i = 0; i < 64; i++)
            {
                output[offset + i] = (byte)((hasMessage ? message[offset + i] : 0) ^ block[i]);
            }

            uint carry = 1;
            for (var i = 8; i < 16; i++)
            {
                carry += z[i];
                z[i] = (byte)(carry & 0xff);
                carry >>= 8;
            }

            remaining -= 64;
            offset += 64;
        }

        if (remaining > 0)
        {
            CoreSalsa20(block, z, key, Sigma, hsalsa: false);
            for (var i = 0; i < remaining; i++)
            {
                output[offset + i] = (byte)((hasMessage ? message[offset + i] : 0) ^ block[i]);
            }
        }
    }

    private static void CoreSalsa20(
        Span<byte> output,
        ReadOnlySpan<byte> input,
        ReadOnlySpan<byte> key,
        ReadOnlySpan<byte> constant,
        bool hsalsa)
    {
        Span<uint> w = stackalloc uint[16];
        Span<uint> x = stackalloc uint[16];
        Span<uint> y = stackalloc uint[16];
        Span<uint> t = stackalloc uint[4];

        for (var i = 0; i < 4; i++)
        {
            x[5 * i] = BinaryPrimitives.ReadUInt32LittleEndian(constant.Slice(4 * i, 4));
            x[1 + i] = BinaryPrimitives.ReadUInt32LittleEndian(key.Slice(4 * i, 4));
            x[6 + i] = BinaryPrimitives.ReadUInt32LittleEndian(input.Slice(4 * i, 4));
            x[11 + i] = BinaryPrimitives.ReadUInt32LittleEndian(key.Slice(16 + 4 * i, 4));
        }

        x.CopyTo(y);

        for (var i = 0; i < 20; i++)
        {
            for (var j = 0; j < 4; j++)
            {
                for (var m = 0; m < 4; m++)
                {
                    t[m] = x[(5 * j + 4 * m) % 16];
                }

                t[1] ^= BitOperations.RotateLeft(unchecked(t[0] + t[3]), 7);
                t[2] ^= BitOperations.RotateLeft(unchecked(t[1] + t[0]), 9);
                t[3] ^= BitOperations.RotateLeft(unchecked(t[2] + t[1]), 13);
                t[0] ^= BitOperations.RotateLeft(unchecked(t[3] + t[2]), 18);

                for (var m = 0; m < 4; m++)
                {
                    w[4 * j + (j + m) % 4] = t[m];
                }
            }

            w.CopyTo(x);
        }

        if (hsalsa)
        {
            for (var i = 0; i < 16; i++)
            {
                x[i] = unchecked(x[i] + y[i]);
            }

            for (var i = 0; i < 4; i++)
            {
                x[5 * i] = unchecked(x[5 * i] - BinaryPrimitives.ReadUInt32LittleEndian(constant.Slice(4 * i, 4)));
                x[6 + i] = unchecked(x[6 + i] - BinaryPrimitives.ReadUInt32LittleEndian(input.Slice(4 * i, 4)));
            }

            for (var i = 0; i < 4; i++)
            {
                BinaryPrimitives.WriteUInt32LittleEndian(output.Slice(4 * i, 4), x[5 * i]);
                BinaryPrimitives.WriteUInt32LittleEndian(output.Slice(16 + 4 * i, 4), x[6 + i]);
            }
        }
        else
        {
            for (var i = 0; i < 16; i++)
            {
                BinaryPrimitives.WriteUInt32LittleEndian(output.Slice(4 * i, 4), unchecked(x[i] + y[i]));
            }
        }
    }

    private static void Add1305(Span<int> h, ReadOnlySpan<int> c)
    {
        var u = 0;
        for (var j = 0; j < 17; j++)
        {
            u += h[j] + c[j];
            h[j] = u & 255;
            u >>= 8;
        }
    }

    private static void Poly1305Mac(Span<byte> tag16, ReadOnlySpan<byte> message, ReadOnlySpan<byte> key32)
    {
        Span<int> x = stackalloc int[17];
        Span<int> r = stackalloc int[17];
        Span<int> h = stackalloc int[17];
        Span<int> c = stackalloc int[17];
        Span<int> g = stackalloc int[17];

        for (var j = 0; j < 16; j++)
        {
            r[j] = key32[j];
        }

        r[3] &= 15;
        r[4] &= 252;
        r[7] &= 15;
        r[8] &= 252;
        r[11] &= 15;
        r[12] &= 252;
        r[15] &= 15;

        var offset = 0;
        var remaining = message.Length;
        while (remaining > 0)
        {
            c.Clear();
            var chunk = Math.Min(16, remaining);
            for (var j = 0; j < chunk; j++)
            {
                c[j] = message[offset + j];
            }

            c[chunk] = 1;
            offset += chunk;
            remaining -= chunk;
            Add1305(h, c);

            for (var i = 0; i < 17; i++)
            {
                var sum = 0;
                for (var j = 0; j < 17; j++)
                {
                    sum += h[j] * (j <= i ? r[i - j] : 320 * r[i + 17 - j]);
                }

                x[i] = sum;
            }

            x.CopyTo(h);

            var u = 0;
            for (var j = 0; j < 16; j++)
            {
                u += h[j];
                h[j] = u & 255;
                u >>= 8;
            }

            u += h[16];
            h[16] = u & 3;
            u = 5 * (u >> 2);
            for (var j = 0; j < 16; j++)
            {
                u += h[j];
                h[j] = u & 255;
                u >>= 8;
            }

            u += h[16];
            h[16] = u;
        }

        h.CopyTo(g);
        Add1305(h, MinusP);
        var select = -((h[16] >> 7) & 1);
        for (var j = 0; j < 17; j++)
        {
            h[j] ^= select & (g[j] ^ h[j]);
        }

        for (var j = 0; j < 16; j++)
        {
            c[j] = key32[j + 16];
        }

        c[16] = 0;
        Add1305(h, c);
        for (var j = 0; j < 16; j++)
        {
            tag16[j] = (byte)h[j];
        }
    }

    private static void Car25519(long[] o)
    {
        for (var i = 0; i < 16; i++)
        {
            o[i] += 65536;
            var c = o[i] >> 16;
            o[(i + 1) * (i < 15 ? 1 : 0)] += c - 1 + 37 * (c - 1) * (i == 15 ? 1 : 0);
            o[i] -= c << 16;
        }
    }

    private static void Sel25519(long[] p, long[] q, int b)
    {
        long mask = ~(b - 1);
        for (var i = 0; i < 16; i++)
        {
            var t = mask & (p[i] ^ q[i]);
            p[i] ^= t;
            q[i] ^= t;
        }
    }

    private static void Pack25519(Span<byte> output, long[] n)
    {
        var m = new long[16];
        var t = new long[16];
        Array.Copy(n, t, 16);
        Car25519(t);
        Car25519(t);
        Car25519(t);

        for (var j = 0; j < 2; j++)
        {
            m[0] = t[0] - 0xffed;
            for (var i = 1; i < 15; i++)
            {
                m[i] = t[i] - 0xffff - ((m[i - 1] >> 16) & 1);
                m[i - 1] &= 0xffff;
            }

            m[15] = t[15] - 0x7fff - ((m[14] >> 16) & 1);
            var b = (int)((m[15] >> 16) & 1);
            m[14] &= 0xffff;
            Sel25519(t, m, 1 - b);
        }

        for (var i = 0; i < 16; i++)
        {
            output[2 * i] = (byte)(t[i] & 0xff);
            output[2 * i + 1] = (byte)((t[i] >> 8) & 0xff);
        }
    }

    private static void Unpack25519(long[] output, ReadOnlySpan<byte> n)
    {
        for (var i = 0; i < 16; i++)
        {
            output[i] = n[2 * i] + (n[2 * i + 1] << 8);
        }

        output[15] &= 0x7fff;
    }

    private static void Add25519(long[] o, long[] a, long[] b)
    {
        for (var i = 0; i < 16; i++)
        {
            o[i] = a[i] + b[i];
        }
    }

    private static void Sub25519(long[] o, long[] a, long[] b)
    {
        for (var i = 0; i < 16; i++)
        {
            o[i] = a[i] - b[i];
        }
    }

    private static void Mul25519(long[] o, long[] a, long[] b)
    {
        Span<long> t = stackalloc long[31];
        for (var i = 0; i < 16; i++)
        {
            for (var j = 0; j < 16; j++)
            {
                t[i + j] += a[i] * b[j];
            }
        }

        for (var i = 0; i < 15; i++)
        {
            t[i] += 38 * t[i + 16];
        }

        for (var i = 0; i < 16; i++)
        {
            o[i] = t[i];
        }

        Car25519(o);
        Car25519(o);
    }

    private static void Square25519(long[] o, long[] a)
    {
        Mul25519(o, a, a);
    }

    private static void Inv25519(long[] o, long[] input)
    {
        var c = new long[16];
        Array.Copy(input, c, 16);
        for (var a = 253; a >= 0; a--)
        {
            Square25519(c, c);
            if (a != 2 && a != 4)
            {
                Mul25519(c, c, input);
            }
        }

        Array.Copy(c, o, 16);
    }
}
