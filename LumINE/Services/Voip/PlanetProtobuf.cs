using System;
using System.Collections.Generic;
using System.Text;

namespace LumINE.Services.Voip
{
    public enum PbWireType
    {
        Varint = 0,
        Fixed64 = 1,
        LengthDelim = 2,
        Fixed32 = 5
    }

    public sealed class PbDecodedField
    {
        public int Tag { get; set; }
        public PbWireType WireType { get; set; }
        public ulong VarintValue { get; set; }
        public byte[] BytesValue { get; set; }
    }

    public sealed class PbWriter
    {
        private readonly List<byte> _bytes = new List<byte>();

        public static void WriteVarintTo(List<byte> target, ulong v)
        {
            while (v > 0x7ful)
            {
                target.Add((byte)((v & 0x7ful) | 0x80ul));
                v >>= 7;
            }
            target.Add((byte)v);
        }

        public static byte[] EncodeVarint(ulong v)
        {
            var list = new List<byte>(10);
            WriteVarintTo(list, v);
            return list.ToArray();
        }

        private void EmitKey(int tag, PbWireType wt)
        {
            WriteVarintTo(_bytes, (ulong)(((uint)tag << 3) | (uint)wt));
        }

        public void EmitVarint(int tag, ulong v)
        {
            EmitKey(tag, PbWireType.Varint);
            WriteVarintTo(_bytes, v);
        }

        public void EmitUInt32(int tag, uint v) { EmitVarint(tag, v); }
        public void EmitEnum(int tag, int v) { EmitVarint(tag, unchecked((ulong)(long)v)); }
        public void EmitBool(int tag, bool v) { EmitVarint(tag, v ? 1ul : 0ul); }

        public void EmitSfixed64(int tag, ulong v)
        {
            EmitKey(tag, PbWireType.Fixed64);
            for (int i = 0; i < 8; i++)
                _bytes.Add((byte)((v >> (i * 8)) & 0xfful));
        }

        public void EmitFloat32(int tag, float v)
        {
            EmitKey(tag, PbWireType.Fixed32);
            byte[] raw = BitConverter.GetBytes(v);
            if (!BitConverter.IsLittleEndian) Array.Reverse(raw);
            _bytes.AddRange(raw);
        }

        public void EmitBytes(int tag, byte[] data)
        {
            if (data == null) return;
            EmitKey(tag, PbWireType.LengthDelim);
            WriteVarintTo(_bytes, (ulong)data.Length);
            _bytes.AddRange(data);
        }

        public void EmitString(int tag, string s)
        {
            if (s == null) return;
            EmitBytes(tag, Encoding.UTF8.GetBytes(s));
        }

        public void EmitMessage(int tag, byte[] msg)
        {
            EmitBytes(tag, msg);
        }

        public byte[] ToArray() { return _bytes.ToArray(); }
    }

    public static class PbReader
    {
        public static ulong DecodeVarint(byte[] buf, ref int offset)
        {
            ulong v = 0;
            int shift = 0;
            while (offset < buf.Length)
            {
                byte b = buf[offset++];
                v |= ((ulong)(b & 0x7f)) << shift;
                if ((b & 0x80) == 0) break;
                shift += 7;
                if (shift > 63) throw new FormatException("Varint too long");
            }
            return v;
        }

        public static List<PbDecodedField> DecodeFields(byte[] buf)
        {
            var outList = new List<PbDecodedField>();
            if (buf == null) return outList;
            int i = 0;
            while (i < buf.Length)
            {
                ulong key = DecodeVarint(buf, ref i);
                int tag = (int)(key >> 3);
                var wt = (PbWireType)(key & 7ul);
                if (wt == PbWireType.Varint)
                {
                    ulong val = DecodeVarint(buf, ref i);
                    outList.Add(new PbDecodedField { Tag = tag, WireType = wt, VarintValue = val });
                }
                else if (wt == PbWireType.LengthDelim)
                {
                    int len = (int)DecodeVarint(buf, ref i);
                    if (len < 0 || i + len > buf.Length) throw new FormatException("Truncated protobuf bytes");
                    byte[] val = new byte[len];
                    if (len > 0) Buffer.BlockCopy(buf, i, val, 0, len);
                    i += len;
                    outList.Add(new PbDecodedField { Tag = tag, WireType = wt, BytesValue = val });
                }
                else if (wt == PbWireType.Fixed64)
                {
                    if (i + 8 > buf.Length) throw new FormatException("Truncated fixed64");
                    byte[] val = new byte[8];
                    Buffer.BlockCopy(buf, i, val, 0, 8);
                    i += 8;
                    outList.Add(new PbDecodedField { Tag = tag, WireType = wt, BytesValue = val });
                }
                else if (wt == PbWireType.Fixed32)
                {
                    if (i + 4 > buf.Length) throw new FormatException("Truncated fixed32");
                    byte[] val = new byte[4];
                    Buffer.BlockCopy(buf, i, val, 0, 4);
                    i += 4;
                    outList.Add(new PbDecodedField { Tag = tag, WireType = wt, BytesValue = val });
                }
                else
                {
                    throw new FormatException("Unsupported protobuf wireType: " + (int)wt);
                }
            }
            return outList;
        }

        public static uint? GetUInt(List<PbDecodedField> fields, int tag)
        {
            foreach (var f in fields)
                if (f.Tag == tag && f.WireType == PbWireType.Varint) return (uint)f.VarintValue;
            return null;
        }

        public static ulong? GetULong(List<PbDecodedField> fields, int tag)
        {
            foreach (var f in fields)
                if (f.Tag == tag && f.WireType == PbWireType.Varint) return f.VarintValue;
            return null;
        }

        public static bool? GetBool(List<PbDecodedField> fields, int tag)
        {
            foreach (var f in fields)
                if (f.Tag == tag && f.WireType == PbWireType.Varint) return f.VarintValue != 0;
            return null;
        }

        public static byte[] GetBytes(List<PbDecodedField> fields, int tag)
        {
            foreach (var f in fields)
                if (f.Tag == tag && f.WireType == PbWireType.LengthDelim) return f.BytesValue;
            return null;
        }

        public static string GetString(List<PbDecodedField> fields, int tag)
        {
            byte[] b = GetBytes(fields, tag);
            return b == null ? null : Encoding.UTF8.GetString(b);
        }

        public static List<uint> GetRepeatedUInt(List<PbDecodedField> fields, int tag)
        {
            var list = new List<uint>();
            foreach (var f in fields)
                if (f.Tag == tag && f.WireType == PbWireType.Varint) list.Add((uint)f.VarintValue);
            return list;
        }

        public static List<byte[]> GetRepeatedBytes(List<PbDecodedField> fields, int tag)
        {
            var list = new List<byte[]>();
            foreach (var f in fields)
                if (f.Tag == tag && f.WireType == PbWireType.LengthDelim) list.Add(f.BytesValue);
            return list;
        }
    }
}
