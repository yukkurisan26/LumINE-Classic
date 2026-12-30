using System;
using System.Numerics;
using System.Runtime.InteropServices.WindowsRuntime;
using System.Text;
using Windows.Security.Cryptography;
using Windows.Security.Cryptography.Core;
using Windows.Storage.Streams;

namespace LumINE.Services.Voip
{
    public sealed class EphemeralKeypair
    {
        public byte[] PrivateKey { get; set; } // 32-byte big-endian scalar
        public byte[] PublicKey { get; set; }  // 33-byte SEC1 compressed P-256 point
    }

    public sealed class TransportKeys
    {
        public byte[] EncKey { get; set; }  // 16 bytes (AES-128-CTR)
        public byte[] CtrBase { get; set; } // 16 bytes
        public byte[] MacKey { get; set; }  // 32 bytes (HMAC-SHA256, truncated to 16B)
        public byte[] Raw { get; set; }     // 64 bytes
    }

    public sealed class PlanetMediaKeyPeer
    {
        public byte[] PublicKey { get; set; }
        public uint MediaKeyId { get; set; }
        public byte[] MediaNonce { get; set; }
    }

    public sealed class PlanetMediaKeyLocal
    {
        public byte[] PrivateKey { get; set; }
        public byte[] PublicKey { get; set; }
        public uint MediaKeyId { get; set; }
        public byte[] MediaNonce { get; set; }
    }

    public sealed class PlanetMediaKeyingVariants
    {
        public byte[] LocalPeerPeer { get; set; } // 30B
        public byte[] PeerLocalLocal { get; set; } // 30B
        public byte[] LocalPeerLocal { get; set; } // 30B
        public byte[] PeerLocalPeer { get; set; } // 30B
        public byte[] EcdhSecret { get; set; } // 32B
    }

    /// <summary>
    /// PLANET call cryptography ported from vyline-dev/vyline (MIT License).
    /// Pure C# NIST P-256 ECDH + UWP HMAC-SHA512/SHA256/SHA1 + AES-CTR (via ECB).
    /// </summary>
    public static class PlanetCrypto
    {
        // NIST P-256 (secp256r1 / prime256v1) parameters
        private static readonly BigInteger P = ParseHexPos("FFFFFFFF00000001000000000000000000000000FFFFFFFFFFFFFFFFFFFFFFFF");
        private static readonly BigInteger N = ParseHexPos("FFFFFFFF00000000FFFFFFFFFFFFFFFFBCE6FAADA7179E84F3B9CAC2FC632551");
        private static readonly BigInteger A = P - 3;
        private static readonly BigInteger B = ParseHexPos("5AC635D8AA3A93E7B3EBBD55769886BC651D06B0CC53B0F63BCE3C3E27D2604B");
        private static readonly BigInteger Gx = ParseHexPos("6B17D1F2E12C4247F8BCE6E563A440F277037D812DEB33A0F4A13945D898C296");
        private static readonly BigInteger Gy = ParseHexPos("4FE342E2FE1A7F9B8EE7EB4A7C0F9E162BCE33576B315ECECBB6406837BF51F5");
        private static readonly BigInteger PPlus1Div4 = (P + 1) >> 2;

        private struct EcPoint
        {
            public BigInteger X;
            public BigInteger Y;
            public bool Infinity;

            public static readonly EcPoint Zero = new EcPoint { Infinity = true };
        }

        private static BigInteger ParseHexPos(string hex)
        {
            byte[] be = new byte[hex.Length / 2];
            for (int i = 0; i < be.Length; i++)
                be[i] = Convert.ToByte(hex.Substring(i * 2, 2), 16);
            return ToBigIntUnsigned(be);
        }

        private static BigInteger ToBigIntUnsigned(byte[] be)
        {
            byte[] le = new byte[be.Length + 1];
            for (int i = 0; i < be.Length; i++)
                le[i] = be[be.Length - 1 - i];
            return new BigInteger(le);
        }

        private static byte[] ToFixedBigEndian(BigInteger value, int length)
        {
            byte[] le = value.ToByteArray();
            byte[] outBytes = new byte[length];
            int count = Math.Min(le.Length, length);
            for (int i = 0; i < count; i++)
                outBytes[length - 1 - i] = le[i];
            return outBytes;
        }

        private static BigInteger ModP(BigInteger v)
        {
            BigInteger r = v % P;
            return r.Sign < 0 ? r + P : r;
        }

        private static BigInteger ModInv(BigInteger a, BigInteger m)
        {
            a %= m;
            if (a.Sign < 0) a += m;
            return BigInteger.ModPow(a, m - 2, m);
        }

        private static EcPoint PointAdd(EcPoint p1, EcPoint p2)
        {
            if (p1.Infinity) return p2;
            if (p2.Infinity) return p1;

            if (p1.X == p2.X)
            {
                if (ModP(p1.Y + p2.Y) == 0) return EcPoint.Zero;
                return PointDouble(p1);
            }

            BigInteger num = ModP(p2.Y - p1.Y);
            BigInteger den = ModP(p2.X - p1.X);
            BigInteger lambda = ModP(num * ModInv(den, P));
            BigInteger x3 = ModP(lambda * lambda - p1.X - p2.X);
            BigInteger y3 = ModP(lambda * (p1.X - x3) - p1.Y);
            return new EcPoint { X = x3, Y = y3 };
        }

        private static EcPoint PointDouble(EcPoint p)
        {
            if (p.Infinity || p.Y == 0) return EcPoint.Zero;
            BigInteger num = ModP(3 * p.X * p.X + A);
            BigInteger den = ModP(2 * p.Y);
            BigInteger lambda = ModP(num * ModInv(den, P));
            BigInteger x3 = ModP(lambda * lambda - 2 * p.X);
            BigInteger y3 = ModP(lambda * (p.X - x3) - p.Y);
            return new EcPoint { X = x3, Y = y3 };
        }

        private static EcPoint PointMul(BigInteger k, EcPoint p)
        {
            EcPoint result = EcPoint.Zero;
            EcPoint addend = p;
            BigInteger n = k;
            while (n.Sign > 0)
            {
                if (!n.IsEven) result = PointAdd(result, addend);
                addend = PointDouble(addend);
                n >>= 1;
            }
            return result;
        }

        private static EcPoint DecodePoint(byte[] sec1)
        {
            if (sec1 == null) throw new ArgumentNullException("sec1");
            if (sec1.Length == 65 && sec1[0] == 0x04)
            {
                byte[] xb = new byte[32];
                byte[] yb = new byte[32];
                System.Buffer.BlockCopy(sec1, 1, xb, 0, 32);
                System.Buffer.BlockCopy(sec1, 33, yb, 0, 32);
                var pt = new EcPoint { X = ToBigIntUnsigned(xb), Y = ToBigIntUnsigned(yb) };
                ValidateOnCurve(pt);
                return pt;
            }
            if (sec1.Length == 33 && (sec1[0] == 0x02 || sec1[0] == 0x03))
            {
                byte[] xb = new byte[32];
                System.Buffer.BlockCopy(sec1, 1, xb, 0, 32);
                BigInteger x = ToBigIntUnsigned(xb);
                if (x >= P) throw new ArgumentException("P-256 X coordinate out of range");
                BigInteger rhs = ModP(BigInteger.ModPow(x, 3, P) + A * x + B);
                BigInteger y = BigInteger.ModPow(rhs, PPlus1Div4, P);
                if (ModP(y * y) != rhs) throw new ArgumentException("Invalid compressed P-256 point");
                bool odd = (sec1[0] & 1) == 1;
                if (y.IsEven == odd) y = P - y;
                return new EcPoint { X = x, Y = y };
            }
            throw new ArgumentException("Unsupported P-256 public key length: " + sec1.Length);
        }

        private static void ValidateOnCurve(EcPoint pt)
        {
            if (pt.Infinity || pt.X < 0 || pt.X >= P || pt.Y < 0 || pt.Y >= P)
                throw new ArgumentException("P-256 point out of range");
            BigInteger lhs = ModP(pt.Y * pt.Y);
            BigInteger rhs = ModP(BigInteger.ModPow(pt.X, 3, P) + A * pt.X + B);
            if (lhs != rhs) throw new ArgumentException("P-256 point not on curve");
        }

        private static byte[] CompressPoint(EcPoint pt)
        {
            if (pt.Infinity) throw new InvalidOperationException("Cannot compress point at infinity");
            byte[] outBytes = new byte[33];
            outBytes[0] = (byte)(pt.Y.IsEven ? 0x02 : 0x03);
            byte[] x = ToFixedBigEndian(pt.X, 32);
            System.Buffer.BlockCopy(x, 0, outBytes, 1, 32);
            return outBytes;
        }

        public static byte[] RandomBytes(int length)
        {
            if (length <= 0) return new byte[0];
            IBuffer buf = CryptographicBuffer.GenerateRandom((uint)length);
            byte[] outBytes = new byte[length];
            DataReader.FromBuffer(buf).ReadBytes(outBytes);
            return outBytes;
        }

        public static EphemeralKeypair GenerateEphemeralKeypair()
        {
            var g = new EcPoint { X = Gx, Y = Gy };
            while (true)
            {
                byte[] privBytes = RandomBytes(32);
                BigInteger d = ToBigIntUnsigned(privBytes);
                if (d.Sign <= 0 || d >= N) continue;
                EcPoint pub = PointMul(d, g);
                return new EphemeralKeypair
                {
                    PrivateKey = privBytes,
                    PublicKey = CompressPoint(pub)
                };
            }
        }

        public static byte[] Ecdh(byte[] localPriv, byte[] peerPub)
        {
            BigInteger d = ToBigIntUnsigned(localPriv);
            if (d.Sign <= 0 || d >= N) throw new ArgumentException("Invalid P-256 scalar");
            EcPoint q = DecodePoint(peerPub);
            EcPoint shared = PointMul(d, q);
            if (shared.Infinity) throw new InvalidOperationException("ECDH resulted in infinity");
            return ToFixedBigEndian(shared.X, 32);
        }

        public static byte[] DecodeMpKey(string b64)
        {
            byte[] raw = Convert.FromBase64String(b64);
            if (raw.Length != 33)
                throw new ArgumentException("decodeMpKey: expected 33 bytes, got " + raw.Length);
            if (raw[0] != 0x02 && raw[0] != 0x03)
                throw new ArgumentException("decodeMpKey: unexpected parity byte 0x" + raw[0].ToString("x2"));
            return raw;
        }

        public static byte[] Sha256(byte[] data)
        {
            var prov = HashAlgorithmProvider.OpenAlgorithm(HashAlgorithmNames.Sha256);
            IBuffer hash = prov.HashData(data.AsBuffer());
            return hash.ToArray();
        }

        public static byte[] HmacSha512(byte[] key, params byte[][] parts)
        {
            return HmacDirect(MacAlgorithmNames.HmacSha512, key, parts);
        }

        public static byte[] HmacSha256(byte[] key, params byte[][] parts)
        {
            return HmacDirect(MacAlgorithmNames.HmacSha256, key, parts);
        }

        public static byte[] HmacSha1(byte[] key, params byte[][] parts)
        {
            return HmacDirect(MacAlgorithmNames.HmacSha1, key, parts);
        }

        private static byte[] HmacDirect(string algName, byte[] key, byte[][] parts)
        {
            var prov = MacAlgorithmProvider.OpenAlgorithm(algName);
            CryptographicHash h = prov.CreateHash(key.AsBuffer());
            for (int i = 0; i < parts.Length; i++)
            {
                if (parts[i] != null && parts[i].Length > 0)
                    h.Append(parts[i].AsBuffer());
            }
            return h.GetValueAndReset().ToArray();
        }

        private static byte[] U32Be(uint v)
        {
            return new[]
            {
                (byte)((v >> 24) & 0xff),
                (byte)((v >> 16) & 0xff),
                (byte)((v >> 8) & 0xff),
                (byte)(v & 0xff)
            };
        }

        public static byte[] PlanetKdfSha512(byte[] salt, byte[] ikm, byte[] info, int outLen = 64)
        {
            return PlanetKdf(MacAlgorithmNames.HmacSha512, salt, ikm, info, outLen);
        }

        public static byte[] PlanetKdfSha256(byte[] salt, byte[] ikm, byte[] info, int outLen = 32)
        {
            return PlanetKdf(MacAlgorithmNames.HmacSha256, salt, ikm, info, outLen);
        }

        private static byte[] PlanetKdf(string algName, byte[] salt, byte[] ikm, byte[] info, int outLen)
        {
            byte[] prk = HmacDirect(algName, ikm, new[] { salt });
            byte[] outBytes = new byte[outLen];
            int written = 0;
            uint counter = 0;
            while (written < outLen)
            {
                byte[] block = HmacDirect(algName, prk, new[] { info, U32Be(counter++) });
                int n = Math.Min(block.Length, outLen - written);
                System.Buffer.BlockCopy(block, 0, outBytes, written, n);
                written += n;
            }
            return outBytes;
        }

        public static byte[] PlanetHkdfStage1(byte[] ecdhSecret, byte[] ikmPub, byte[] infoPub)
        {
            return PlanetKdfSha512(ecdhSecret, ikmPub, infoPub, 64);
        }

        public static TransportKeys PlanetHkdfStage2(byte[] stage1Base, byte[] bootstrapSeed16, byte[] directionLabel2)
        {
            byte[] raw = PlanetKdfSha512(stage1Base, bootstrapSeed16, directionLabel2, 64);
            byte[] encKey = new byte[16];
            byte[] ctrBase = new byte[16];
            byte[] macKey = new byte[32];
            System.Buffer.BlockCopy(raw, 0, encKey, 0, 16);
            System.Buffer.BlockCopy(raw, 16, ctrBase, 0, 16);
            System.Buffer.BlockCopy(raw, 32, macKey, 0, 32);
            return new TransportKeys { EncKey = encKey, CtrBase = ctrBase, MacKey = macKey, Raw = raw };
        }

        public static byte[] BuildDirectionLabel(int label16)
        {
            return new[] { (byte)((label16 >> 8) & 0xff), (byte)(label16 & 0xff) };
        }

        public static byte[] BuildPlanetCtrIv(byte[] ctrBase, int sequence)
        {
            byte hi = (byte)((sequence >> 8) & 0xff);
            byte lo = (byte)(sequence & 0xff);
            byte[] outBytes = new byte[16];
            for (int i = 0; i < 16; i++)
                outBytes[i] = (byte)(ctrBase[i] ^ ((i % 2 == 0) ? hi : lo));
            return outBytes;
        }

        public static byte[] AesCtrCrypt(byte[] key, byte[] iv, byte[] input)
        {
            if (input == null || input.Length == 0) return new byte[0];
            if (key.Length != 16 && key.Length != 32)
                throw new ArgumentException("AES-CTR key must be 16 or 32 bytes");
            if (iv.Length != 16)
                throw new ArgumentException("AES-CTR IV must be 16 bytes");

            var prov = SymmetricKeyAlgorithmProvider.OpenAlgorithm(SymmetricAlgorithmNames.AesEcb);
            CryptographicKey ck = prov.CreateSymmetricKey(key.AsBuffer());

            byte[] counter = new byte[16];
            System.Buffer.BlockCopy(iv, 0, counter, 0, 16);
            int numBlocks = (input.Length + 15) / 16;
            byte[] allCounters = new byte[numBlocks * 16];
            for (int b = 0; b < numBlocks; b++)
            {
                System.Buffer.BlockCopy(counter, 0, allCounters, b * 16, 16);
                for (int i = 15; i >= 0; i--)
                {
                    counter[i]++;
                    if (counter[i] != 0) break;
                }
            }
            byte[] keystream = CryptographicEngine.Encrypt(ck, allCounters.AsBuffer(), null).ToArray();
            byte[] output = new byte[input.Length];
            for (int i = 0; i < input.Length; i++)
                output[i] = (byte)(input[i] ^ keystream[i]);
            return output;
        }

        public static byte[] HmacTag16(byte[] key, byte[] data)
        {
            byte[] full = HmacDirect(MacAlgorithmNames.HmacSha256, key, new[] { data });
            byte[] tag = new byte[16];
            System.Buffer.BlockCopy(full, 0, tag, 0, 16);
            return tag;
        }

        public static byte[] HmacSha1Truncated10(byte[] key, byte[] data, uint roc)
        {
            byte[] full = HmacDirect(MacAlgorithmNames.HmacSha1, key, new[] { data, U32Be(roc) });
            byte[] tag = new byte[10];
            System.Buffer.BlockCopy(full, 0, tag, 0, 10);
            return tag;
        }

        public static bool TagEquals(byte[] a, byte[] b)
        {
            if (a == null || b == null || a.Length != b.Length) return false;
            int diff = 0;
            for (int i = 0; i < a.Length; i++) diff |= a[i] ^ b[i];
            return diff == 0;
        }

        public static byte[] BuildPlanetMediaKeyInfo(uint mediaKeyId)
        {
            byte[] outBytes = new byte[8];
            byte[] id = U32Be(mediaKeyId);
            System.Buffer.BlockCopy(id, 0, outBytes, 0, 4);
            return outBytes;
        }

        public static byte[] DerivePlanetMediaStreamKeying(byte[] baseKeying, string streamName)
        {
            byte[] streamKey = Encoding.UTF8.GetBytes(streamName);
            byte[] full = HmacDirect(MacAlgorithmNames.HmacSha256, streamKey, new[] { baseKeying });
            byte[] outBytes = new byte[30];
            System.Buffer.BlockCopy(full, 0, outBytes, 0, 30);
            return outBytes;
        }

        public static PlanetMediaKeyingVariants DerivePlanetMediaKeyingVariants(PlanetMediaKeyLocal local, PlanetMediaKeyPeer peer)
        {
            byte[] ecdhSecret = Ecdh(local.PrivateKey, peer.PublicKey);
            byte[] localPeerStage1 = PlanetKdfSha256(ecdhSecret, local.PublicKey, peer.PublicKey, 32);
            byte[] peerLocalStage1 = PlanetKdfSha256(ecdhSecret, peer.PublicKey, local.PublicKey, 32);
            byte[] lpp = Slice30(PlanetKdfSha256(localPeerStage1, peer.MediaNonce, BuildPlanetMediaKeyInfo(peer.MediaKeyId), 32));
            byte[] pll = Slice30(PlanetKdfSha256(peerLocalStage1, local.MediaNonce, BuildPlanetMediaKeyInfo(local.MediaKeyId), 32));
            byte[] lpl = Slice30(PlanetKdfSha256(localPeerStage1, local.MediaNonce, BuildPlanetMediaKeyInfo(local.MediaKeyId), 32));
            byte[] plp = Slice30(PlanetKdfSha256(peerLocalStage1, peer.MediaNonce, BuildPlanetMediaKeyInfo(peer.MediaKeyId), 32));
            return new PlanetMediaKeyingVariants
            {
                LocalPeerPeer = lpp,
                PeerLocalLocal = pll,
                LocalPeerLocal = lpl,
                PeerLocalPeer = plp,
                EcdhSecret = ecdhSecret
            };
        }

        private static byte[] Slice30(byte[] raw)
        {
            byte[] outBytes = new byte[30];
            System.Buffer.BlockCopy(raw, 0, outBytes, 0, 30);
            return outBytes;
        }

        public static byte[] Concat(params byte[][] parts)
        {
            int total = 0;
            for (int i = 0; i < parts.Length; i++)
                if (parts[i] != null) total += parts[i].Length;
            byte[] outBytes = new byte[total];
            int off = 0;
            for (int i = 0; i < parts.Length; i++)
            {
                if (parts[i] == null || parts[i].Length == 0) continue;
                System.Buffer.BlockCopy(parts[i], 0, outBytes, off, parts[i].Length);
                off += parts[i].Length;
            }
            return outBytes;
        }
    }
}
