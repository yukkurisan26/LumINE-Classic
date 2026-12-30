using System;

namespace LumINE.Services.Voip
{
    public sealed class PlanetFixedHdr
    {
        public int Type { get; set; }
        public bool FlagA { get; set; }
        public int Length { get; set; }
        public bool FlagB { get; set; }
        public int Sequence { get; set; }
    }

    /// <summary>
    /// PLANET framing headers & EAS2 audio framing ported from vyline-dev/vyline (MIT License).
    /// </summary>
    public static class PlanetFraming
    {
        public const int HeaderLen = 6;
        public const int BootstrapPrefixLen = 51;
        public const int BootstrapSecHeaderLen = 5;
        public const int BootstrapCipherOffset = HeaderLen + BootstrapPrefixLen + BootstrapSecHeaderLen;

        public static int MakeChunkHdr(int logical)
        {
            uint w8 = (uint)(logical & 0xffff);
            uint w9a = (w8 << 7) & 0x800u;
            uint w9 = w9a | (w8 << 12);
            uint w8b = w9 | (w8 >> 5);
            uint rev = ((w8b & 0xffu) << 24) |
                       ((w8b & 0xff00u) << 8) |
                       ((w8b & 0xff0000u) >> 8) |
                       ((w8b >> 24) & 0xffu);
            return (int)((rev >> 16) & 0xffffu);
        }

        public static int ParseChunkHdr(int wire)
        {
            uint w1 = (uint)(wire & 0xffff);
            uint w8a = ((w1 & 0xffu) << 24) | ((w1 & 0xff00u) << 8);
            uint w9 = (w8a >> 0x17) & 0x10u;
            w9 = (w9 & ~0xfu) | ((w8a >> 0x1c) & 0xfu);
            uint w8b = (w8a >> 16) & 0xffffu;
            return (int)((w9 | (w8b << 5)) & 0xffffu);
        }

        public static byte[] BuildObservedFrameHeader(int chunkLogical, int sequence, int tail16)
        {
            int chunk = MakeChunkHdr(chunkLogical);
            return new[]
            {
                (byte)(chunk & 0xff),
                (byte)((chunk >> 8) & 0xff),
                (byte)((sequence >> 8) & 0xff),
                (byte)(sequence & 0xff),
                (byte)((tail16 >> 8) & 0xff),
                (byte)(tail16 & 0xff)
            };
        }

        public static byte[] BuildBootstrapSecHeader(int plaintextLen)
        {
            return new[]
            {
                (byte)0,
                (byte)0,
                (byte)0,
                (byte)(0x28 | ((plaintextLen >> 8) & 0x07)),
                (byte)(plaintextLen & 0xff)
            };
        }

        public static int RegularTail16(int plaintextLen, bool raw)
        {
            int baseVal = raw ? 0x48 : 0x18;
            return (((baseVal | ((plaintextLen >> 8) & 0x07)) << 8) | (plaintextLen & 0xff)) & 0xffff;
        }

        public static int ReadObservedSequence(byte[] wire)
        {
            if (wire == null || wire.Length < HeaderLen)
                throw new ArgumentException("PLANET wire too short");
            return ((wire[2] << 8) | wire[3]) & 0xffff;
        }

        public static bool LooksBootstrapFrame(byte[] wire)
        {
            return wire != null && wire.Length >= BootstrapCipherOffset + 16 && wire[4] == 0x06 && wire[5] == 0x02;
        }

        /// <summary>Wrap a single 20ms Opus frame into PLANET EAS2 payload (pmap=1).</summary>
        public static byte[] PacketizeEas2(byte[] opus)
        {
            if (opus == null || opus.Length < 1 || opus.Length > 1276 || (opus[0] & 3) != 0)
                throw new ArgumentException("EAS2 send requires a single Opus frame");
            byte[] payload = new byte[opus.Length + 1];
            payload[0] = 0x10;
            Buffer.BlockCopy(opus, 0, payload, 1, opus.Length);
            payload[1] = (byte)((opus[0] & 0xfc) | 1);
            return payload;
        }

        /// <summary>Unwrap a PLANET EAS2 audio payload back into raw Opus frames.</summary>
        public static byte[][] DepacketizeEas2(byte[] payload)
        {
            if (payload == null || payload.Length < 2) return new byte[0][];
            int offset = 1;
            int header = payload[offset++];
            var configs = new System.Collections.Generic.List<int> { header & 0xfc };
            int count = 1;
            bool vbr = false;
            if ((header & 2) != 0)
            {
                int cfg = header;
                while ((cfg & 1) == 0)
                {
                    if (configs.Count >= 48 || offset >= payload.Length) return new byte[0][];
                    cfg = payload[offset++];
                    configs.Add(cfg & 0xfc);
                }
                if (offset >= payload.Length) return new byte[0][];
                int control = payload[offset++];
                count = control & 0x3f;
                vbr = (control & 0x80) != 0;
                if ((control & 0x40) != 0 || count < 1 || count > 48 || configs.Count > count)
                    return new byte[0][];
                while (configs.Count < count) configs.Add(configs[configs.Count - 1]);
                int celtFrames = 0;
                for (int i = 0; i < configs.Count; i++)
                    if (configs[i] >= 0x80) celtFrames++;
                int flagBytes = (celtFrames + 7) / 8;
                offset += flagBytes;
                if (offset > payload.Length) return new byte[0][];
            }
            int[] lengths = new int[count];
            if (vbr)
            {
                int used = 0;
                for (int i = 1; i < count; i++)
                {
                    if (offset >= payload.Length) return new byte[0][];
                    int first = payload[offset++];
                    int len = first;
                    if (first >= 252)
                    {
                        if (offset >= payload.Length) return new byte[0][];
                        len = first + 4 * payload[offset++];
                    }
                    lengths[i - 1] = len;
                    used += len;
                }
                lengths[count - 1] = payload.Length - offset - used;
            }
            else
            {
                int rem = payload.Length - offset;
                if (rem < 0 || rem % count != 0) return new byte[0][];
                int size = rem / count;
                for (int i = 0; i < count; i++) lengths[i] = size;
            }
            var frames = new byte[count][];
            for (int i = 0; i < count; i++)
            {
                int sz = lengths[i];
                if (sz < 0 || sz > 1275 || offset + sz > payload.Length) return new byte[0][];
                byte[] opus = new byte[sz + 1];
                opus[0] = (byte)configs[i];
                if (sz > 0) Buffer.BlockCopy(payload, offset, opus, 1, sz);
                offset += sz;
                frames[i] = opus;
            }
            return frames;
        }
    }
}
