using System;
using System.Collections.Generic;
using System.Text;

namespace LumINE.Services.Voip
{
    public static class CcMsg
    {
        public const int SetupReq = 1;
        public const int SetupRsp = 2;
        public const int VerifyReq = 3;
        public const int VerifyRsp = 4;
        public const int ConnReq = 5;
        public const int ConnRsp = 6;
        public const int RelReq = 7;
        public const int RelRsp = 8;
        public const int InfoReq = 17;
        public const int InfoRsp = 18;
        public const int PushReq = 55;
        public const int PushRsp = 56;
    }

    public static class McMsg
    {
        public const int JoinReq = 1;
        public const int JoinRsp = 2;
        public const int ChangeReq = 3;
        public const int ChangeRsp = 4;
        public const int CheckRpt = 7;
        public const int DataReq = 9;
        public const int DataRsp = 10;
    }

    public sealed class PlanetMsgHdr
    {
        public string UserId { get; set; }
        public uint MsgId { get; set; }
        public byte[] SessId { get; set; }
        public byte[] TranId { get; set; }
        public uint TranSeq { get; set; }
        public ulong LocNonce { get; set; }
        public ulong RmtNonce { get; set; }
    }

    public sealed class PlanetCcHdr
    {
        public string Cid { get; set; }
        public ulong SrcChanId { get; set; }
        public ulong DstChanId { get; set; }
    }

    public sealed class PlanetUserAgent
    {
        public string OsName { get; set; }
        public string OsVersion { get; set; }
        public string DeviceName { get; set; }
        public string AppVersion { get; set; }
        public string EngineVersion { get; set; }
        public string AppReleaseInfo { get; set; }
        public string Manufacturer { get; set; }
    }

    public sealed class PlanetAddr
    {
        public uint? Ver { get; set; }
        public uint? Trpt { get; set; }
        public string Ip { get; set; }
        public string Ports { get; set; }
        public uint? Port { get; set; }
    }

    public sealed class PlanetSetupOfferMaterial
    {
        public byte[] MediaPubKey { get; set; } // 33B compressed P-256
        public uint MediaKeyId { get; set; }
        public byte[] MediaNonce { get; set; }  // 16B
        public byte[] MediaSecret { get; set; } // 30B
    }

    public sealed class NativeSetupMediaRecord
    {
        public string Name { get; set; }
        public uint? Enabled { get; set; }
        public uint? Bitrate { get; set; }
        public uint? Kind { get; set; }
        public uint? RtpId { get; set; }
        public uint? RtpPort { get; set; } // local_srcid (SSRC)
        public uint? RtcpId { get; set; }  // remote_srcid (SSRC)
    }

    public sealed class NativeSetupOffer
    {
        public List<NativeSetupMediaRecord> Media { get; } = new List<NativeSetupMediaRecord>();
        public byte[] MediaPubKey { get; set; }
        public uint? MediaKeyId { get; set; }
        public byte[] MediaNonce { get; set; }
        public byte[] MediaSecret { get; set; }
    }

    public sealed class DecodedPlanetCcMsg
    {
        public PlanetCcHdr Hdr { get; set; }
        public int BodyTag { get; set; }
        public byte[] BodyBytes { get; set; }
    }

    public sealed class DecodedPlanetMsg
    {
        public PlanetMsgHdr Hdr { get; set; }
        public byte[] ScBytes { get; set; }
        public DecodedPlanetCcMsg Cc { get; set; }
        public DecodedPlanetCcMsg Mc { get; set; }
    }

    public sealed class CcSetupRsp
    {
        public uint? Result { get; set; }
        public uint? RelCode { get; set; }
        public string RelPhrase { get; set; }
        public uint? AliveRptInterval { get; set; }
    }

    public sealed class CcVerifyRsp
    {
        public uint? Result { get; set; }
        public uint? RelCode { get; set; }
        public string RelPhrase { get; set; }
        public List<uint> OCapas { get; } = new List<uint>();
        public byte[] Offer { get; set; }
        public List<byte[]> OFeatures { get; } = new List<byte[]>();
        public uint? AliveRptInterval { get; set; }
    }

    public sealed class CcConnReq
    {
        public byte[] Answer { get; set; }
        public ulong? MChanId { get; set; }
        public uint? NetType { get; set; }
        public uint? UnavailToSec { get; set; }
        public List<uint> OCapas { get; } = new List<uint>();
        public List<byte[]> Features { get; } = new List<byte[]>();
        public byte[] Ua { get; set; }
        public bool? ReqRec { get; set; }
        public PlanetAddr MAddr { get; set; }
        public string DevId { get; set; }
        public PlanetAddr UePublicAddr { get; set; }
        public byte[] Offer { get; set; }
        public string SvcId { get; set; }
        public string TgtSvcId { get; set; }
        public bool? InterDomain { get; set; }
    }

    public sealed class CcConnRsp
    {
        public uint? Result { get; set; }
        public uint? RelCode { get; set; }
        public string RelPhrase { get; set; }
        public ulong? MChanId { get; set; }
    }

    public sealed class CcInfoReq
    {
        public string BodyType { get; set; }
        public byte[] Body { get; set; }
        public string SvcId { get; set; }
        public string TgtSvcId { get; set; }
        public bool? InterDomain { get; set; }
    }

    public sealed class CcRelReq
    {
        public uint? RelCode { get; set; }
        public string RelPhrase { get; set; }
        public string Releaser { get; set; }
    }

    /// <summary>
    /// PLANET Cassini protobuf schema (1:1 audio subset) ported from vyline-dev/vyline (MIT License).
    /// </summary>
    public static class PlanetSchema
    {
        public static byte[] PackPlanetMsgHdr(PlanetMsgHdr h)
        {
            var w = new PbWriter();
            w.EmitString(1, h.UserId);
            w.EmitUInt32(2, h.MsgId);
            if (h.SessId != null && h.SessId.Length > 0) w.EmitBytes(3, h.SessId);
            w.EmitBytes(4, h.TranId);
            w.EmitUInt32(5, h.TranSeq);
            w.EmitVarint(6, h.LocNonce);
            if (h.RmtNonce != 0) w.EmitVarint(7, h.RmtNonce);
            return w.ToArray();
        }

        public static byte[] PackPlanetCcHdr(PlanetCcHdr h)
        {
            var w = new PbWriter();
            w.EmitString(1, h.Cid);
            w.EmitVarint(2, h.SrcChanId);
            if (h.DstChanId != 0) w.EmitVarint(3, h.DstChanId);
            return w.ToArray();
        }

        public static byte[] PackPlanetUserAgent(PlanetUserAgent ua)
        {
            var w = new PbWriter();
            w.EmitString(1, ua.OsName);
            w.EmitString(2, ua.OsVersion);
            w.EmitString(3, ua.DeviceName);
            if (ua.AppVersion != null) w.EmitString(5, ua.AppVersion);
            if (ua.EngineVersion != null) w.EmitString(6, ua.EngineVersion);
            if (ua.AppReleaseInfo != null) w.EmitString(7, ua.AppReleaseInfo);
            if (ua.Manufacturer != null) w.EmitString(8, ua.Manufacturer);
            return w.ToArray();
        }

        public static byte[] PackFeatureRegister(uint feature, bool enabled, uint state = 0)
        {
            var w = new PbWriter();
            w.EmitUInt32(1, feature);
            w.EmitBool(2, enabled);
            w.EmitUInt32(3, state);
            return w.ToArray();
        }

        public static List<byte[]> DefaultSetupFeatures()
        {
            return new List<byte[]>
            {
                PackFeatureRegister(16, true, 0),
                PackFeatureRegister(17, false, 0),
                PackFeatureRegister(0, false, 0)
            };
        }

        public static byte[] PackVarintField(int tag, ulong val)
        {
            var w = new PbWriter();
            w.EmitVarint(tag, val);
            return w.ToArray();
        }

        public static byte[] PackBytesField(int tag, byte[] data)
        {
            var w = new PbWriter();
            w.EmitBytes(tag, data);
            return w.ToArray();
        }

        public static byte[] WrapMsg(int oneofTag, byte[] inner)
        {
            var w = new PbWriter();
            w.EmitMessage(oneofTag, inner);
            return w.ToArray();
        }

        public static byte[] PackPlanetCcMsg(PlanetCcHdr hdr, byte[] body)
        {
            var w = new PbWriter();
            w.EmitMessage(1, PackPlanetCcHdr(hdr));
            w.EmitMessage(2, body);
            return w.ToArray();
        }

        public static byte[] PackPlanetMsg(PlanetMsgHdr hdr, string kind, byte[] data)
        {
            var w = new PbWriter();
            w.EmitMessage(1, PackPlanetMsgHdr(hdr));
            int tag = kind == "sc" ? 2 : (kind == "cc" ? 3 : 4);
            w.EmitBytes(tag, data);
            return w.ToArray();
        }

        public static byte[] PackKeepalive(ulong tsMillis, bool isP2p = false)
        {
            var inner = new PbWriter();
            inner.EmitSfixed64(1, tsMillis);
            inner.EmitBool(2, isP2p);
            var outer = new PbWriter();
            outer.EmitMessage(1, inner.ToArray());
            return outer.ToArray();
        }

        public static byte[] PackBepiChannelOpen(ulong token)
        {
            var inner = new PbWriter();
            inner.EmitSfixed64(1, token);
            var mid = new PbWriter();
            mid.EmitMessage(3, inner.ToArray());
            var outer = new PbWriter();
            outer.EmitMessage(2, mid.ToArray());
            return outer.ToArray();
        }

        public static byte[] PackUeInfo(string userId)
        {
            var w = new PbWriter();
            w.EmitString(1, userId);
            return w.ToArray();
        }

        private static byte[] PackPortPair(uint primary, uint secondary)
        {
            var w = new PbWriter();
            w.EmitUInt32(1, primary);
            w.EmitUInt32(2, secondary);
            return w.ToArray();
        }

        private static byte[] PackOfferPath(uint rtpId, uint rtpPort, uint rtcpId)
        {
            var w = new PbWriter();
            w.EmitUInt32(1, rtpId);
            w.EmitUInt32(11, rtpPort);
            w.EmitMessage(12, PackPortPair(67, 6801));
            w.EmitUInt32(61, rtcpId);
            w.EmitMessage(62, PackPortPair(67, 13601));
            return w.ToArray();
        }

        private static byte[] PackOfferCodec(string name, uint enabled, uint bitrate, uint kind, uint? fps = null, uint? profile = null)
        {
            var w = new PbWriter();
            w.EmitBytes(1, Encoding.UTF8.GetBytes(name));
            w.EmitUInt32(2, 3);
            w.EmitUInt32(3, enabled);
            w.EmitUInt32(4, bitrate);
            if (fps.HasValue) w.EmitUInt32(5, fps.Value);
            if (profile.HasValue) w.EmitUInt32(6, profile.Value);
            w.EmitUInt32(50, kind);
            return w.ToArray();
        }

        private static byte[] PackAudioVideoOffer(byte[] codec, byte[] path, uint rtpPort, uint rtcpId)
        {
            var nested = new PbWriter();
            nested.EmitUInt32(1, 127);
            nested.EmitMessage(2, path);
            nested.EmitUInt32(11, rtpPort);
            nested.EmitUInt32(61, rtcpId);

            var w = new PbWriter();
            w.EmitMessage(1, codec);
            w.EmitMessage(2, path);
            w.EmitMessage(3, nested.ToArray());
            return w.ToArray();
        }

        private static byte[] PackDataOffer(byte[] codec, byte[] path)
        {
            var mode = new PbWriter();
            mode.EmitUInt32(1, 0);
            mode.EmitUInt32(2, 2);

            var w = new PbWriter();
            w.EmitMessage(1, codec);
            w.EmitMessage(2, path);
            w.EmitMessage(51, mode.ToArray());
            return w.ToArray();
        }

        public static byte[] PackNativeSetupOffer(PlanetSetupOfferMaterial m, string selectedCrypto = null)
        {
            var audioPath = PackOfferPath(96, 101, 201);
            var videoPath = PackOfferPath(97, 111, 211);
            var dataPath = PackOfferPath(98, 121, 221);

            var audio = PackAudioVideoOffer(PackOfferCodec("A", 1, 32, 1), audioPath, 101, 201);
            var video = PackAudioVideoOffer(PackOfferCodec("V", 0, 800, 2, 24, 2), videoPath, 111, 211);
            var data = PackDataOffer(PackOfferCodec("D", 1, 2000, 6), dataPath);

            var secAInner = new PbWriter();
            secAInner.EmitBytes(1, m.MediaPubKey);
            secAInner.EmitUInt32(2, m.MediaKeyId);
            secAInner.EmitBytes(3, m.MediaNonce);
            var secA = new PbWriter();
            secA.EmitMessage(3, secAInner.ToArray());

            var secBInner = new PbWriter();
            secBInner.EmitBytes(1, m.MediaSecret);
            var secB = new PbWriter();
            secB.EmitMessage(2, secBInner.ToArray());

            var version = new PbWriter();
            version.EmitUInt32(1, 0);
            version.EmitUInt32(2, 3);

            var o = new PbWriter();
            o.EmitMessage(1, audio);
            o.EmitMessage(1, video);
            o.EmitMessage(1, data);
            if (selectedCrypto != "simple") o.EmitMessage(2, secA.ToArray());
            if (selectedCrypto != "e2ee") o.EmitMessage(2, secB.ToArray());
            o.EmitMessage(3, version.ToArray());
            return o.ToArray();
        }

        public static byte[] PackCcSetupReq(
            string initiator, string responder, string iZone, string rZone,
            byte[] ua, string devId, byte[] offer, byte[] credential, string stid,
            List<byte[]> features)
        {
            var w = new PbWriter();
            w.EmitString(1, initiator);
            w.EmitString(2, responder);
            if (iZone != null) w.EmitString(3, iZone);
            if (rZone != null) w.EmitString(4, rZone);
            w.EmitMessage(5, ua);
            w.EmitString(6, devId);
            w.EmitEnum(7, 1); // AUDIO
            foreach (int c in new[] { 1, 2, 3, 6, 7 }) w.EmitEnum(8, c);
            w.EmitBytes(9, offer);
            w.EmitBytes(10, credential);
            w.EmitBool(11, false);
            w.EmitString(12, "freecall.audio");
            w.EmitEnum(14, 1);
            if (stid != null) w.EmitString(21, stid);
            foreach (var f in features) w.EmitMessage(25, f);
            w.EmitBool(53, false);
            w.EmitBool(105, false);
            return w.ToArray();
        }

        public static byte[] PackCcVerifyReq(
            string initiator, string responder, string iZone, string rZone,
            byte[] ua, string devId, byte[] credential, string stid)
        {
            var w = new PbWriter();
            w.EmitString(1, initiator);
            w.EmitString(2, responder);
            if (iZone != null) w.EmitString(3, iZone);
            if (rZone != null) w.EmitString(4, rZone);
            w.EmitMessage(5, ua);
            w.EmitString(6, devId);
            w.EmitEnum(7, 1);
            foreach (int c in new[] { 1, 2, 3, 6, 7 }) w.EmitEnum(8, c);
            w.EmitBytes(9, credential);
            w.EmitString(10, "freecall.audio");
            w.EmitBool(11, false);
            w.EmitEnum(12, 1);
            if (stid != null) w.EmitString(21, stid);
            w.EmitBool(105, false);
            return w.ToArray();
        }

        public static byte[] PackCcConnReq(byte[] answer, ulong mChanId, byte[] ua, string devId, List<byte[]> features)
        {
            var w = new PbWriter();
            w.EmitBytes(1, answer);
            w.EmitVarint(2, mChanId);
            w.EmitEnum(3, 1);
            w.EmitUInt32(4, 120);
            foreach (int c in new[] { 1, 2, 3, 6, 7 }) w.EmitEnum(5, c);
            foreach (var f in features) w.EmitMessage(8, f);
            w.EmitMessage(9, ua);
            w.EmitBool(51, false);
            w.EmitString(102, devId);
            return w.ToArray();
        }

        public static byte[] PackCcConnRsp(ulong mChanId, uint netType, uint unavailToSec, byte[] ua, string svcId, string tgtSvcId, bool? interDomain)
        {
            var w = new PbWriter();
            w.EmitUInt32(1, 0);
            w.EmitVarint(4, mChanId);
            w.EmitEnum(5, (int)netType);
            w.EmitUInt32(6, unavailToSec);
            w.EmitMessage(7, ua);
            if (svcId != null) w.EmitString(151, svcId);
            if (tgtSvcId != null) w.EmitString(152, tgtSvcId);
            if (interDomain.HasValue) w.EmitBool(153, interDomain.Value);
            return w.ToArray();
        }

        public static byte[] PackCcInfoReq(string bodyType, byte[] body, string source, string targetMid, string svcId, string tgtSvcId, bool? interDomain)
        {
            var w = new PbWriter();
            w.EmitString(1, bodyType);
            w.EmitBytes(2, body);
            w.EmitString(4, source);
            w.EmitMessage(6, PackUeInfo(targetMid));
            if (svcId != null) w.EmitString(151, svcId);
            if (tgtSvcId != null) w.EmitString(152, tgtSvcId);
            if (interDomain.HasValue) w.EmitBool(153, interDomain.Value);
            return w.ToArray();
        }

        public static byte[] PackCcInfoRsp(CcInfoReq req)
        {
            var w = new PbWriter();
            w.EmitUInt32(1, 0);
            if (req.BodyType != null) w.EmitString(4, req.BodyType);
            if (req.Body != null) w.EmitBytes(5, req.Body);
            if (req.SvcId != null) w.EmitString(151, req.SvcId);
            if (req.TgtSvcId != null) w.EmitString(152, req.TgtSvcId);
            if (req.InterDomain.HasValue) w.EmitBool(153, req.InterDomain.Value);
            return w.ToArray();
        }

        public static byte[] PackCcRelReq(uint relCode, string releaser, int commMediaFlags = 1)
        {
            var w = new PbWriter();
            w.EmitUInt32(1, relCode);
            w.EmitString(3, releaser);
            w.EmitEnum(4, commMediaFlags);
            return w.ToArray();
        }

        public static byte[] DefaultOneToOneStrmSpec()
        {
            var state = new PbWriter();
            state.EmitBool(1, false);
            state.EmitUInt32(2, 0);
            byte[] stateBytes = state.ToArray();

            var w = new PbWriter();
            // Stream 102 (audio)
            {
                var br = new PbWriter(); br.EmitUInt32(3, 32);
                var retx = new PbWriter(); retx.EmitBool(1, true); retx.EmitUInt32(2, 40);
                retx.EmitUInt32(3, 0); retx.EmitUInt32(3, 0); retx.EmitUInt32(3, 20);
                var s = new PbWriter();
                s.EmitUInt32(1, 102); s.EmitMessage(2, br.ToArray()); s.EmitMessage(3, stateBytes);
                s.EmitUInt32(5, 40); s.EmitMessage(6, retx.ToArray());
                w.EmitMessage(1, s.ToArray());
            }
            // Stream 112 (video)
            {
                var br = new PbWriter(); br.EmitUInt32(1, 100); br.EmitUInt32(2, 1200); br.EmitUInt32(3, 800);
                var retx = new PbWriter(); retx.EmitBool(1, false);
                var fec = new PbWriter(); fec.EmitUInt32(1, 0); fec.EmitUInt32(1, 1); fec.EmitUInt32(1, 10);
                var s = new PbWriter();
                s.EmitUInt32(1, 112); s.EmitMessage(2, br.ToArray()); s.EmitMessage(3, stateBytes);
                s.EmitMessage(6, retx.ToArray()); s.EmitMessage(7, fec.ToArray());
                w.EmitMessage(1, s.ToArray());
            }
            // Stream 122 (data)
            {
                var br = new PbWriter(); br.EmitUInt32(2, 2000);
                var retx = new PbWriter(); retx.EmitBool(1, false);
                var s = new PbWriter();
                s.EmitUInt32(1, 122); s.EmitMessage(2, br.ToArray()); s.EmitMessage(3, stateBytes);
                s.EmitMessage(6, retx.ToArray());
                w.EmitMessage(1, s.ToArray());
            }
            w.EmitUInt32(2, 200);
            w.EmitEnum(3, 1);
            w.EmitBool(5, true);
            {
                var rtx = new PbWriter(); rtx.EmitBool(1, true); rtx.EmitUInt32(2, 300);
                var t = new PbWriter(); t.EmitUInt32(1, 202); t.EmitMessage(2, stateBytes); t.EmitMessage(3, rtx.ToArray());
                w.EmitMessage(6, t.ToArray());
            }
            {
                var rtx = new PbWriter(); rtx.EmitBool(1, false);
                var t = new PbWriter(); t.EmitUInt32(1, 212); t.EmitMessage(2, stateBytes); t.EmitMessage(3, rtx.ToArray());
                w.EmitMessage(6, t.ToArray());
            }
            {
                var link = new PbWriter();
                link.EmitUInt32(1, 886); link.EmitUInt32(2, 3000);
                link.EmitFloat32(3, 0.2f); link.EmitUInt32(4, 200);
                w.EmitMessage(7, link.ToArray());
            }
            return w.ToArray();
        }

        public static byte[] PackMcDataSessionPayload(byte[] body, byte type = 2)
        {
            int pad = (4 - (body.Length % 4)) % 4;
            byte[] header = { 0x00, type, 0x00, 0x00, (byte)((body.Length >> 8) & 0xff), (byte)(body.Length & 0xff), 0x00, 0x00 };
            return PlanetCrypto.Concat(header, body, new byte[pad]);
        }

        public static byte[] PackMcSessionRsp(byte[] spec)
        {
            var w = new PbWriter();
            w.EmitUInt32(1, 0);
            w.EmitMessage(17, spec);
            return w.ToArray();
        }

        public static byte[] PackMcCheckRpt(byte[] spec)
        {
            var w = new PbWriter();
            w.EmitMessage(17, spec);
            return w.ToArray();
        }

        public static byte[] PackMcDataRsp(uint? dispatchId, byte[] data)
        {
            var w = new PbWriter();
            w.EmitUInt32(1, 0);
            w.EmitUInt32(2, 0);
            if (dispatchId.HasValue) w.EmitUInt32(11, dispatchId.Value);
            if (data != null) w.EmitBytes(12, data);
            return w.ToArray();
        }

        public static uint? DecodeMcDataReqDispatchId(byte[] bytes)
        {
            var fields = PbReader.DecodeFields(bytes);
            return PbReader.GetUInt(fields, 3);
        }

        public static DecodedPlanetMsg DecodePlanetMsg(byte[] plain)
        {
            var fields = PbReader.DecodeFields(plain);
            var msg = new DecodedPlanetMsg();
            byte[] hdrBytes = PbReader.GetBytes(fields, 1);
            if (hdrBytes != null)
            {
                var hf = PbReader.DecodeFields(hdrBytes);
                msg.Hdr = new PlanetMsgHdr
                {
                    UserId = PbReader.GetString(hf, 1),
                    MsgId = PbReader.GetUInt(hf, 2) ?? 0,
                    SessId = PbReader.GetBytes(hf, 3),
                    TranId = PbReader.GetBytes(hf, 4),
                    TranSeq = PbReader.GetUInt(hf, 5) ?? 0,
                    LocNonce = PbReader.GetULong(hf, 6) ?? 0,
                    RmtNonce = PbReader.GetULong(hf, 7) ?? 0
                };
            }
            msg.ScBytes = PbReader.GetBytes(fields, 2);
            byte[] ccBytes = PbReader.GetBytes(fields, 3);
            if (ccBytes != null) msg.Cc = DecodeCcOrMc(ccBytes);
            byte[] mcBytes = PbReader.GetBytes(fields, 4);
            if (mcBytes != null) msg.Mc = DecodeCcOrMc(mcBytes);
            return msg;
        }

        private static DecodedPlanetCcMsg DecodeCcOrMc(byte[] bytes)
        {
            var fields = PbReader.DecodeFields(bytes);
            var res = new DecodedPlanetCcMsg();
            byte[] hdrBytes = PbReader.GetBytes(fields, 1);
            if (hdrBytes != null)
            {
                var hf = PbReader.DecodeFields(hdrBytes);
                res.Hdr = new PlanetCcHdr
                {
                    Cid = PbReader.GetString(hf, 1),
                    SrcChanId = PbReader.GetULong(hf, 2) ?? 0,
                    DstChanId = PbReader.GetULong(hf, 3) ?? 0
                };
            }
            byte[] body = PbReader.GetBytes(fields, 2);
            if (body != null)
            {
                var bf = PbReader.DecodeFields(body);
                if (bf.Count > 0 && bf[0].WireType == PbWireType.LengthDelim)
                {
                    res.BodyTag = bf[0].Tag;
                    res.BodyBytes = bf[0].BytesValue;
                }
            }
            return res;
        }

        public static PlanetAddr DecodePlanetAddr(byte[] bytes)
        {
            if (bytes == null) return null;
            var f = PbReader.DecodeFields(bytes);
            return new PlanetAddr
            {
                Ver = PbReader.GetUInt(f, 1),
                Trpt = PbReader.GetUInt(f, 2),
                Ip = PbReader.GetString(f, 3),
                Ports = PbReader.GetString(f, 4),
                Port = PbReader.GetUInt(f, 5)
            };
        }

        public static CcSetupRsp DecodeCcSetupRsp(byte[] bytes)
        {
            var f = PbReader.DecodeFields(bytes);
            return new CcSetupRsp
            {
                Result = PbReader.GetUInt(f, 1),
                RelCode = PbReader.GetUInt(f, 2),
                RelPhrase = PbReader.GetString(f, 3),
                AliveRptInterval = PbReader.GetUInt(f, 101)
            };
        }

        public static CcVerifyRsp DecodeCcVerifyRsp(byte[] bytes)
        {
            var f = PbReader.DecodeFields(bytes);
            var rsp = new CcVerifyRsp
            {
                Result = PbReader.GetUInt(f, 1),
                RelCode = PbReader.GetUInt(f, 2),
                RelPhrase = PbReader.GetString(f, 3),
                Offer = PbReader.GetBytes(f, 6),
                AliveRptInterval = PbReader.GetUInt(f, 102)
            };
            rsp.OCapas.AddRange(PbReader.GetRepeatedUInt(f, 5));
            rsp.OFeatures.AddRange(PbReader.GetRepeatedBytes(f, 13));
            return rsp;
        }

        public static CcConnReq DecodeCcConnReq(byte[] bytes)
        {
            var f = PbReader.DecodeFields(bytes);
            var req = new CcConnReq
            {
                Answer = PbReader.GetBytes(f, 1),
                MChanId = PbReader.GetULong(f, 2),
                NetType = PbReader.GetUInt(f, 3),
                UnavailToSec = PbReader.GetUInt(f, 4),
                Ua = PbReader.GetBytes(f, 9),
                ReqRec = PbReader.GetBool(f, 51),
                MAddr = DecodePlanetAddr(PbReader.GetBytes(f, 101)),
                DevId = PbReader.GetString(f, 102),
                UePublicAddr = DecodePlanetAddr(PbReader.GetBytes(f, 103)),
                Offer = PbReader.GetBytes(f, 104),
                SvcId = PbReader.GetString(f, 151),
                TgtSvcId = PbReader.GetString(f, 152),
                InterDomain = PbReader.GetBool(f, 153)
            };
            req.OCapas.AddRange(PbReader.GetRepeatedUInt(f, 5));
            req.Features.AddRange(PbReader.GetRepeatedBytes(f, 8));
            return req;
        }

        public static CcConnRsp DecodeCcConnRsp(byte[] bytes)
        {
            var f = PbReader.DecodeFields(bytes);
            return new CcConnRsp
            {
                Result = PbReader.GetUInt(f, 1),
                RelCode = PbReader.GetUInt(f, 2),
                RelPhrase = PbReader.GetString(f, 3),
                MChanId = PbReader.GetULong(f, 4)
            };
        }

        public static CcInfoReq DecodeCcInfoReq(byte[] bytes)
        {
            var f = PbReader.DecodeFields(bytes);
            return new CcInfoReq
            {
                BodyType = PbReader.GetString(f, 1),
                Body = PbReader.GetBytes(f, 2),
                SvcId = PbReader.GetString(f, 151),
                TgtSvcId = PbReader.GetString(f, 152),
                InterDomain = PbReader.GetBool(f, 153)
            };
        }

        public static CcRelReq DecodeCcRelReq(byte[] bytes)
        {
            var f = PbReader.DecodeFields(bytes);
            return new CcRelReq
            {
                RelCode = PbReader.GetUInt(f, 1),
                RelPhrase = PbReader.GetString(f, 2),
                Releaser = PbReader.GetString(f, 3)
            };
        }

        public static NativeSetupOffer DecodeNativeSetupOffer(byte[] bytes)
        {
            if (bytes == null) return null;
            var top = PbReader.DecodeFields(bytes);
            var offer = new NativeSetupOffer();
            foreach (var f in top)
            {
                if (f.WireType != PbWireType.LengthDelim || f.BytesValue == null) continue;
                if (f.Tag == 1)
                {
                    var item = PbReader.DecodeFields(f.BytesValue);
                    var codecBytes = PbReader.GetBytes(item, 1);
                    var pathBytes = PbReader.GetBytes(item, 2);
                    var codec = codecBytes != null ? PbReader.DecodeFields(codecBytes) : new List<PbDecodedField>();
                    var path = pathBytes != null ? PbReader.DecodeFields(pathBytes) : new List<PbDecodedField>();
                    offer.Media.Add(new NativeSetupMediaRecord
                    {
                        Name = PbReader.GetString(codec, 1),
                        Enabled = PbReader.GetUInt(codec, 3),
                        Bitrate = PbReader.GetUInt(codec, 4),
                        Kind = PbReader.GetUInt(codec, 50),
                        RtpId = PbReader.GetUInt(path, 1),
                        RtpPort = PbReader.GetUInt(path, 11),
                        RtcpId = PbReader.GetUInt(path, 61)
                    });
                }
                else if (f.Tag == 2)
                {
                    var sec = PbReader.DecodeFields(f.BytesValue);
                    byte[] secA = PbReader.GetBytes(sec, 3);
                    if (secA != null)
                    {
                        var inner = PbReader.DecodeFields(secA);
                        offer.MediaPubKey = PbReader.GetBytes(inner, 1);
                        offer.MediaKeyId = PbReader.GetUInt(inner, 2);
                        offer.MediaNonce = PbReader.GetBytes(inner, 3);
                    }
                    byte[] secB = PbReader.GetBytes(sec, 2);
                    if (secB != null)
                    {
                        var inner = PbReader.DecodeFields(secB);
                        offer.MediaSecret = PbReader.GetBytes(inner, 1);
                    }
                }
            }
            return offer;
        }
    }
}
