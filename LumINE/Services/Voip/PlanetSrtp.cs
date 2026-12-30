using System;
using System.Collections.Generic;

namespace LumINE.Services.Voip
{
    public sealed class SrtpCryptoContext
    {
        public byte[] CipherKey { get; set; }
        public byte[] CipherSalt { get; set; }
        public byte[] AuthKey { get; set; }
        public Dictionary<uint, uint> Rocs { get; } = new Dictionary<uint, uint>();
        public Dictionary<uint, int> RecvSequences { get; } = new Dictionary<uint, int>();
    }

    public sealed class RtpPacket
    {
        public int PayloadType { get; set; }
        public bool Marker { get; set; }
        public int Seq { get; set; }
        public uint Timestamp { get; set; }
        public uint Ssrc { get; set; }
        public byte[] Payload { get; set; }
    }

    /// <summary>
    /// SRTP AES_CM_128_HMAC_SHA1_80 (RFC 3711) ported from vyline-dev/vyline (MIT License).
    /// </summary>
    public static class PlanetSrtp
    {
        private const int HmacTagLen = 10;
        private const int SrtpKeyLen = 16;
        private const int SrtpSaltLen = 14;
        public const int KeyingLen = SrtpKeyLen + SrtpSaltLen;

        private const byte LabelRtpEncr = 0x00;
        private const byte LabelRtpAuth = 0x01;
        private const byte LabelRtpSalt = 0x02;

        public static SrtpCryptoContext DeriveContext(byte[] masterKeying)
        {
            if (masterKeying == null || masterKeying.Length != KeyingLen)
                throw new ArgumentException("SRTP master keying must be 30 bytes");
            byte[] masterKey = new byte[SrtpKeyLen];
            byte[] masterSalt = new byte[SrtpSaltLen];
            Buffer.BlockCopy(masterKeying, 0, masterKey, 0, SrtpKeyLen);
            Buffer.BlockCopy(masterKeying, SrtpKeyLen, masterSalt, 0, SrtpSaltLen);
            return new SrtpCryptoContext
            {
                CipherKey = DeriveKey(masterKey, masterSalt, LabelRtpEncr, 16),
                AuthKey = DeriveKey(masterKey, masterSalt, LabelRtpAuth, 20),
                CipherSalt = DeriveKey(masterKey, masterSalt, LabelRtpSalt, 14)
            };
        }

        private static byte[] DeriveKey(byte[] masterKey, byte[] masterSalt, byte label, int len)
        {
            byte[] iv = new byte[16];
            Buffer.BlockCopy(masterSalt, 0, iv, 0, 14);
            iv[7] ^= label;
            byte[] zeros = new byte[len];
            return PlanetCrypto.AesCtrCrypt(masterKey, iv, zeros);
        }

        public static byte[] Encrypt(SrtpCryptoContext ctx, byte[] rtpPacket)
        {
            if (rtpPacket == null || rtpPacket.Length < 12)
                throw new ArgumentException("RTP packet too short");
            int headerLen = RtpHeaderLength(rtpPacket);
            uint ssrc = ReadU32(rtpPacket, 8);
            int seq = ReadU16(rtpPacket, 2);
            uint roc;
            ctx.Rocs.TryGetValue(ssrc, out roc);

            byte[] payload = new byte[rtpPacket.Length - headerLen];
            Buffer.BlockCopy(rtpPacket, headerLen, payload, 0, payload.Length);
            byte[] enc = AesCmCrypt(ctx.CipherKey, ctx.CipherSalt, ssrc, roc, seq, payload);

            byte[] inner = new byte[rtpPacket.Length];
            Buffer.BlockCopy(rtpPacket, 0, inner, 0, headerLen);
            Buffer.BlockCopy(enc, 0, inner, headerLen, enc.Length);

            byte[] tag = PlanetCrypto.HmacSha1Truncated10(ctx.AuthKey, inner, roc);
            byte[] outBytes = new byte[inner.Length + HmacTagLen];
            Buffer.BlockCopy(inner, 0, outBytes, 0, inner.Length);
            Buffer.BlockCopy(tag, 0, outBytes, inner.Length, HmacTagLen);

            ctx.Rocs[ssrc] = (seq == 0xffff) ? (roc + 1) : roc;
            return outBytes;
        }

        public static byte[] Decrypt(SrtpCryptoContext ctx, byte[] srtpPacket)
        {
            if (srtpPacket == null || srtpPacket.Length < 12 + HmacTagLen)
                return null;
            int taggedLen = srtpPacket.Length - HmacTagLen;
            byte[] inner = new byte[taggedLen];
            byte[] tag = new byte[HmacTagLen];
            Buffer.BlockCopy(srtpPacket, 0, inner, 0, taggedLen);
            Buffer.BlockCopy(srtpPacket, taggedLen, tag, 0, HmacTagLen);

            uint ssrc = ReadU32(inner, 8);
            int seq = ReadU16(inner, 2);
            uint currentRoc;
            ctx.Rocs.TryGetValue(ssrc, out currentRoc);
            long roc = currentRoc;
            int highest;
            bool hasHighest = ctx.RecvSequences.TryGetValue(ssrc, out highest);
            if (hasHighest)
            {
                if (highest < 0x8000 && seq - highest > 0x8000) roc--;
                else if (highest >= 0x8000 && highest - seq > 0x8000) roc++;
            }
            if (roc < 0 || roc > 0xffffffffL) return null;

            byte[] expected = PlanetCrypto.HmacSha1Truncated10(ctx.AuthKey, inner, (uint)roc);
            if (!PlanetCrypto.TagEquals(tag, expected)) return null;

            int headerLen = RtpHeaderLength(inner);
            byte[] payload = new byte[inner.Length - headerLen];
            Buffer.BlockCopy(inner, headerLen, payload, 0, payload.Length);
            byte[] dec = AesCmCrypt(ctx.CipherKey, ctx.CipherSalt, ssrc, (uint)roc, seq, payload);

            byte[] outBytes = new byte[headerLen + dec.Length];
            Buffer.BlockCopy(inner, 0, outBytes, 0, headerLen);
            Buffer.BlockCopy(dec, 0, outBytes, headerLen, dec.Length);

            if (!hasHighest || (uint)roc > currentRoc || ((uint)roc == currentRoc && seq > highest))
            {
                ctx.Rocs[ssrc] = (uint)roc;
                ctx.RecvSequences[ssrc] = seq;
            }
            return outBytes;
        }

        private static byte[] AesCmCrypt(byte[] key, byte[] salt, uint ssrc, uint roc, int seq, byte[] payload)
        {
            byte[] iv = new byte[16];
            Buffer.BlockCopy(salt, 0, iv, 0, 14);
            iv[4] ^= (byte)((ssrc >> 24) & 0xff);
            iv[5] ^= (byte)((ssrc >> 16) & 0xff);
            iv[6] ^= (byte)((ssrc >> 8) & 0xff);
            iv[7] ^= (byte)(ssrc & 0xff);
            iv[8] ^= (byte)((roc >> 24) & 0xff);
            iv[9] ^= (byte)((roc >> 16) & 0xff);
            iv[10] ^= (byte)((roc >> 8) & 0xff);
            iv[11] ^= (byte)(roc & 0xff);
            iv[12] ^= (byte)((seq >> 8) & 0xff);
            iv[13] ^= (byte)(seq & 0xff);
            return PlanetCrypto.AesCtrCrypt(key, iv, payload);
        }

        public static byte[] BuildRtp(int payloadType, int seq, uint timestamp, uint ssrc, byte[] payload, bool marker, int? extensionProfile = 0x0240)
        {
            bool hasExt = extensionProfile.HasValue;
            int extLen = hasExt ? 4 : 0;
            byte[] outBytes = new byte[12 + extLen + payload.Length];
            outBytes[0] = (byte)(hasExt ? 0x90 : 0x80);
            outBytes[1] = (byte)((marker ? 0x80 : 0) | (payloadType & 0x7f));
            outBytes[2] = (byte)((seq >> 8) & 0xff);
            outBytes[3] = (byte)(seq & 0xff);
            WriteU32(outBytes, 4, timestamp);
            WriteU32(outBytes, 8, ssrc);
            if (hasExt)
            {
                int p = extensionProfile.Value;
                outBytes[12] = (byte)((p >> 8) & 0xff);
                outBytes[13] = (byte)(p & 0xff);
                outBytes[14] = 0;
                outBytes[15] = 0;
            }
            Buffer.BlockCopy(payload, 0, outBytes, 12 + extLen, payload.Length);
            return outBytes;
        }

        public static RtpPacket ParseRtp(byte[] pkt)
        {
            int offset = RtpHeaderLength(pkt);
            int padding = (pkt[0] & 0x20) != 0 ? pkt[pkt.Length - 1] : 0;
            if ((pkt[0] & 0x20) != 0 && (padding == 0 || padding > pkt.Length - offset))
                throw new ArgumentException("Invalid RTP padding");
            int payloadLen = pkt.Length - offset - padding;
            byte[] payload = new byte[payloadLen];
            Buffer.BlockCopy(pkt, offset, payload, 0, payloadLen);
            return new RtpPacket
            {
                PayloadType = pkt[1] & 0x7f,
                Marker = (pkt[1] & 0x80) != 0,
                Seq = ReadU16(pkt, 2),
                Timestamp = ReadU32(pkt, 4),
                Ssrc = ReadU32(pkt, 8),
                Payload = payload
            };
        }

        private static int RtpHeaderLength(byte[] pkt)
        {
            if (pkt.Length < 12) throw new ArgumentException("RTP too short");
            if ((pkt[0] >> 6) != 2) throw new ArgumentException("Invalid RTP version");
            int offset = 12 + (pkt[0] & 0x0f) * 4;
            if (pkt.Length < offset) throw new ArgumentException("RTP CSRC truncated");
            if ((pkt[0] & 0x10) != 0)
            {
                if (pkt.Length < offset + 4) throw new ArgumentException("RTP ext truncated");
                int extWords = ReadU16(pkt, offset + 2);
                offset += 4 + extWords * 4;
                if (pkt.Length < offset) throw new ArgumentException("RTP ext data truncated");
            }
            return offset;
        }

        private static int ReadU16(byte[] b, int o) { return (b[o] << 8) | b[o + 1]; }
        private static uint ReadU32(byte[] b, int o) { return (uint)((b[o] << 24) | (b[o + 1] << 16) | (b[o + 2] << 8) | b[o + 3]); }
        private static void WriteU32(byte[] b, int o, uint v)
        {
            b[o] = (byte)((v >> 24) & 0xff);
            b[o + 1] = (byte)((v >> 16) & 0xff);
            b[o + 2] = (byte)((v >> 8) & 0xff);
            b[o + 3] = (byte)(v & 0xff);
        }
    }
}
