using System;
using System.Collections.Generic;
using System.Runtime.InteropServices.WindowsRuntime;
using System.Text;
using System.Text.RegularExpressions;
using System.Threading;
using System.Threading.Tasks;
using Windows.Networking;
using Windows.Networking.Sockets;
using Windows.Storage.Streams;

namespace LumINE.Services.Voip
{
    /// <summary>
    /// 1:1 audio-only PLANET UDP transport ported from vyline-dev/vyline (MIT License).
    /// Handles bootstrap/SETUP_REQ, pinhole probes, keepalive, CONN_REQ/CONN_RSP,
    /// incoming VERIFY_REQ/VERIFY_RSP, INFO/MC responses, SRTP+EAS2 audio TX/RX, and REL.
    /// </summary>
    public sealed class PlanetAudioTransport : IDisposable
    {
        private sealed class MediaKeyCandidate
        {
            public string Mode;
            public SrtpCryptoContext SendCtx;
            public SrtpCryptoContext RecvCtx;
        }

        private sealed class IncomingMsg
        {
            public byte[] Plaintext;
            public DecodedPlanetMsg Message;
        }

        private const uint MsgIdSetupReq = 0x2141;
        private const uint MsgIdVerifyReq = 0x2142;
        private const uint MsgIdConnReq = 0x2144;
        private const uint MsgIdConnRsp = 0x2244;
        private const uint MsgIdRelReq = 0x2145;
        private const uint MsgIdRelRsp = 0x2245;
        private const uint MsgIdPushRsp = 0x2250;
        private const uint MsgIdInfoReq = 0x2147;
        private const uint MsgIdInfoRsp = 0x2247;
        private const uint MsgIdKeepalive = 0x1101;
        private const uint MsgIdBepiOpen = 0x1102;
        private const uint MsgIdMcJoinRsp = 0x3285;
        private const uint MsgIdMcChangeRsp = 0x3286;
        private const uint MsgIdMcCheckRpt = 0x3287;
        private const uint MsgIdMcDataRsp = 0x3289;

        private readonly string _localMid;
        private readonly PlanetUserAgent _userAgent;
        private readonly string _deviceId;
        private readonly Action<string> _log;

        private DatagramSocket _socket;
        private LineCallRoute _route;
        private string _host;
        private int _port;
        private byte[] _peerPub;
        private EphemeralKeypair _localKp;
        private TransportKeys _sendKeys;
        private TransportKeys _recvKeys;
        private byte[] _bootstrapSeed;
        private int _sendLabel;
        private byte[] _sessId = new byte[0];
        private string _callUuid;
        private string _negotiatedCallId;
        private string _targetMid;
        private bool _incomingCall;

        private ulong _srcChanId;
        private ulong _localMediaChanId;
        private ulong _remoteCcChanId;
        private ulong _remoteMediaChanId;
        private ulong _locNonce;
        private ulong _rmtNonce;
        private bool _nonceLearned;
        private uint _msgIdCounter;
        private uint _tranSeq;
        private int _nextSeq;
        private bool _setupSent;
        private bool _autoConnRspDuplicates;
        private bool _connRspDupInFlight;
        private volatile bool _closed = true;
        private volatile bool _remoteEnded;

        private EphemeralKeypair _mediaKeypair;
        private PlanetSetupOfferMaterial _mediaMaterial;
        private byte[] _localOfferBytes;

        private readonly List<MediaKeyCandidate> _candidates = new List<MediaKeyCandidate>();
        private SrtpCryptoContext _srtpSend;
        private SrtpCryptoContext _srtpRecv;
        private string _activeKeyMode;
        private string _rtpHost;
        private int _rtpPort;
        private int _rtpPayloadType = 96;
        private uint _rtpSsrc;
        private int _rtpSeq;
        private uint _rtpTimestamp;
        private bool _audioSent;

        private readonly object _waitLock = new object();
        private readonly Queue<IncomingMsg> _msgQueue = new Queue<IncomingMsg>();
        private readonly List<TaskCompletionSource<IncomingMsg>> _msgWaiters = new List<TaskCompletionSource<IncomingMsg>>();
        private readonly object _sendLock = new object();
        private readonly object _udpStreamLock = new object();
        private IOutputStream _cachedOutStream;
        private string _cachedOutKey;
        private CancellationTokenSource _keepaliveCts;

        public event Action<byte[]> OpusFrameReceived;
        public event Action<string> RemoteEnded;

        public int RtpTxCount { get; private set; }
        public int RtpRxCount { get; private set; }
        public int RtpDecryptFailCount { get; private set; }
        public string ActiveKeyMode { get { return _activeKeyMode ?? ""; } }

        public PlanetAudioTransport(string localMid, PlanetUserAgent userAgent, Action<string> log = null)
        {
            _localMid = localMid;
            _userAgent = userAgent;
            _deviceId = Convert.ToBase64String(PlanetCrypto.RandomBytes(32));
            _log = log;
        }

        private void Log(string msg)
        {
            try { _log?.Invoke(msg); } catch { }
        }

        public async Task ConnectAsync(LineCallRoute route, bool incoming = false)
        {
            if (route == null || !route.IsPlanet)
                throw new InvalidOperationException("CallRoute に mpkey がありません（非 Planet 経路）。");
            _route = route;
            _host = route.PrimaryHost;
            _port = route.VoipUdpPort;
            if (string.IsNullOrEmpty(_host) || _port <= 0)
                throw new InvalidOperationException("VoIP サーバーのホスト/ポートが不正です。");

            _peerPub = PlanetCrypto.DecodeMpKey(route.MpKeyBase64);
            _localKp = PlanetCrypto.GenerateEphemeralKeypair();
            _bootstrapSeed = PlanetCrypto.RandomBytes(16);
            _sendLabel = BitConverter.ToUInt16(PlanetCrypto.RandomBytes(2), 0);
            // For incoming calls, Planet expects the server-issued `vs` (route.Stid) as CID;
            // using a random UUID causes VERIFY rejected: DB_COMM_NOT_FOUND (210).
            _callUuid = (incoming && !string.IsNullOrEmpty(route.Stid)) ? route.Stid : Guid.NewGuid().ToString();
            _sessId = new byte[0];
            _msgIdCounter = RandomRange(0x2000, 0x3fff);
            _tranSeq = RandomBits(26, 30);
            _srcChanId = RandomBits(29, 30);
            _localMediaChanId = _srcChanId;
            _locNonce = RandomBits(29, 30);
            _rmtNonce = 0;
            _nonceLearned = false;
            _nextSeq = (int)RandomRange(1, 1023);
            _setupSent = false;
            _remoteEnded = false;
            _closed = false;

            byte[] secret = PlanetCrypto.Ecdh(_localKp.PrivateKey, _peerPub);
            byte[] stage1 = PlanetCrypto.PlanetHkdfStage1(secret, _peerPub, _localKp.PublicKey);
            _sendKeys = PlanetCrypto.PlanetHkdfStage2(stage1, _bootstrapSeed, PlanetCrypto.BuildDirectionLabel(_sendLabel));
            _recvKeys = null;

            _socket = new DatagramSocket();
            _socket.MessageReceived += OnDatagramReceived;
            await _socket.BindServiceNameAsync("").AsTask().ConfigureAwait(false);
            Log("UDP bound -> " + _host + ":" + _port);
        }

        public async Task InviteAsync(string toMid, int timeoutMs = 12000)
        {
            _targetMid = toMid;
            _incomingCall = false;
            InitLocalMediaOffer();
            byte[] cred = ComputeSetupCredential(_localMid, toMid, _callUuid);
            byte[] setupBytes = PlanetSchema.PackCcSetupReq(
                _localMid, toMid, _route.FromZone, _route.ToZone,
                PlanetSchema.PackPlanetUserAgent(_userAgent), _deviceId,
                _localOfferBytes, cred, _route.Stid, PlanetSchema.DefaultSetupFeatures());
            byte[] ccBody = PlanetSchema.WrapMsg(CcMsg.SetupReq, setupBytes);
            byte[] ccMsg = PlanetSchema.PackPlanetCcMsg(new PlanetCcHdr { Cid = _callUuid, SrcChanId = _srcChanId, DstChanId = 0 }, ccBody);
            await SendEnvelopeAsync("cc", ccMsg, true, MsgIdSetupReq, null, null, null).ConfigureAwait(false);
            _setupSent = true;
            Log("SETUP_REQ sent");

            var reply = await WaitForCcAsync(CcMsg.SetupRsp, timeoutMs).ConfigureAwait(false);
            var rsp = PlanetSchema.DecodeCcSetupRsp(reply.Message.Cc.BodyBytes);
            uint code = (rsp.RelCode.HasValue && rsp.RelCode.Value != 0) ? rsp.RelCode.Value : (rsp.Result ?? 0);
            if (code != 0)
                throw new InvalidOperationException("SETUP rejected: " + (rsp.RelPhrase ?? "") + " (" + code + ")");
            Log("SETUP_RSP OK (alive=" + (rsp.AliveRptInterval ?? 0) + ")");

            await SendPinholeProbesAsync().ConfigureAwait(false);
            await SendKeepaliveAsync().ConfigureAwait(false);
            StartKeepalive(rsp.AliveRptInterval);
        }

        public async Task<bool> WaitForAnswerAsync(int timeoutMs = 60000)
        {
            var reply = await WaitForCcAsync(CcMsg.ConnReq, timeoutMs).ConfigureAwait(false);
            var connReq = PlanetSchema.DecodeCcConnReq(reply.Message.Cc.BodyBytes);
            NativeSetupOffer peerOffer = TryDecodeOffer(connReq.Answer) ?? TryDecodeOffer(connReq.Offer);
            bool ready = ConfigureMedia(peerOffer, connReq);
            if (reply.Message.Cc.Hdr != null) _remoteCcChanId = reply.Message.Cc.Hdr.SrcChanId;
            if (connReq.MChanId.HasValue) _remoteMediaChanId = connReq.MChanId.Value;
            await SendConnRspAsync(reply, connReq).ConfigureAwait(false);
            await SendExchangeAppStrDataAsync(reply, connReq).ConfigureAwait(false);
            _autoConnRspDuplicates = true;
            Log("CONN_RSP sent, mediaReady=" + ready);
            return ready;
        }

        public async Task<bool> AnswerIncomingAsync(int timeoutMs = 15000)
        {
            string callerMid = _route.ToMid;
            if (string.IsNullOrEmpty(callerMid))
                throw new InvalidOperationException("着信 CallRoute.toMid がありません。");
            _incomingCall = true;
            _targetMid = callerMid;
            InitLocalMediaOffer();

            byte[] cred = ComputeSetupCredential(callerMid, _localMid, _callUuid);
            byte[] verifyBytes = PlanetSchema.PackCcVerifyReq(
                callerMid, _localMid, _route.FromZone, _route.ToZone,
                PlanetSchema.PackPlanetUserAgent(_userAgent), _deviceId, cred, _route.Stid);
            byte[] ccBody = PlanetSchema.WrapMsg(CcMsg.VerifyReq, verifyBytes);
            byte[] ccMsg = PlanetSchema.PackPlanetCcMsg(new PlanetCcHdr { Cid = _callUuid, SrcChanId = _srcChanId, DstChanId = 0 }, ccBody);
            await SendEnvelopeAsync("cc", ccMsg, true, MsgIdVerifyReq, null, null, null).ConfigureAwait(false);
            _setupSent = true;
            Log("VERIFY_REQ sent");

            var verifyReply = await WaitForCcAsync(CcMsg.VerifyRsp, timeoutMs).ConfigureAwait(false);
            var vr = PlanetSchema.DecodeCcVerifyRsp(verifyReply.Message.Cc.BodyBytes);
            if ((vr.Result ?? 0) != 0 || (vr.RelCode ?? 0) != 0)
                throw new InvalidOperationException("VERIFY rejected: " + (vr.RelPhrase ?? "") + " (" + (vr.RelCode ?? vr.Result ?? 0) + ")");
            if (verifyReply.Message.Cc.Hdr != null) _remoteCcChanId = verifyReply.Message.Cc.Hdr.SrcChanId;

            var peerOffer = TryDecodeOffer(vr.Offer);
            string selected = (peerOffer != null && peerOffer.MediaPubKey != null && peerOffer.MediaPubKey.Length == 33 &&
                               peerOffer.MediaNonce != null && peerOffer.MediaNonce.Length == 16 && peerOffer.MediaKeyId.HasValue)
                ? "e2ee"
                : (peerOffer != null && peerOffer.MediaSecret != null && peerOffer.MediaSecret.Length == 30 ? "simple" : null);
            if (selected == null)
                throw new InvalidOperationException("着信オファーに互換暗号方式がありません。");
            _localOfferBytes = PlanetSchema.PackNativeSetupOffer(_mediaMaterial, selected);
            if (selected == "e2ee") peerOffer.MediaSecret = null;
            else { peerOffer.MediaPubKey = null; peerOffer.MediaNonce = null; peerOffer.MediaKeyId = null; }

            var synthetic = new CcConnReq { Answer = vr.Offer, NetType = 1, UnavailToSec = 120 };
            if (!ConfigureMedia(peerOffer, synthetic))
                throw new InvalidOperationException("着信メディアネゴシエーションに失敗しました。");

            await SendPinholeProbesAsync().ConfigureAwait(false);
            await SendKeepaliveAsync().ConfigureAwait(false);
            StartKeepalive(vr.AliveRptInterval);

            byte[] connReqBytes = PlanetSchema.PackCcConnReq(
                _localOfferBytes, _localMediaChanId,
                PlanetSchema.PackPlanetUserAgent(_userAgent), _deviceId,
                PlanetSchema.DefaultSetupFeatures());
            byte[] connMsg = PlanetSchema.PackPlanetCcMsg(
                new PlanetCcHdr
                {
                    Cid = verifyReply.Message.Cc.Hdr?.Cid ?? _callUuid,
                    SrcChanId = _srcChanId,
                    DstChanId = _remoteCcChanId
                },
                PlanetSchema.WrapMsg(CcMsg.ConnReq, connReqBytes));
            await SendEnvelopeAsync("cc", connMsg, false, MsgIdConnReq, null, null, null).ConfigureAwait(false);
            Log("Incoming CONN_REQ sent");

            var connReply = await WaitForCcAsync(CcMsg.ConnRsp, timeoutMs).ConfigureAwait(false);
            var connRsp = PlanetSchema.DecodeCcConnRsp(connReply.Message.Cc.BodyBytes);
            if ((connRsp.Result ?? 0) != 0 || (connRsp.RelCode ?? 0) != 0)
                throw new InvalidOperationException("CONN rejected: " + (connRsp.RelPhrase ?? "") + " (" + (connRsp.RelCode ?? connRsp.Result ?? 0) + ")");
            if (connReply.Message.Cc.Hdr != null) _remoteCcChanId = connReply.Message.Cc.Hdr.SrcChanId;
            if (connRsp.MChanId.HasValue) _remoteMediaChanId = connRsp.MChanId.Value;
            await SendExchangeAppStrDataAsync(connReply, synthetic).ConfigureAwait(false);
            Log("Incoming call CONNECTED");
            return true;
        }

        private void InitLocalMediaOffer()
        {
            _mediaKeypair = PlanetCrypto.GenerateEphemeralKeypair();
            _mediaMaterial = new PlanetSetupOfferMaterial
            {
                MediaPubKey = _mediaKeypair.PublicKey,
                MediaKeyId = RandomBits(29, 30),
                MediaNonce = PlanetCrypto.RandomBytes(16),
                MediaSecret = PlanetCrypto.RandomBytes(30)
            };
            _localOfferBytes = PlanetSchema.PackNativeSetupOffer(_mediaMaterial, null);
        }

        private bool ConfigureMedia(NativeSetupOffer peerOffer, CcConnReq connReq)
        {
            if (peerOffer == null) return false;
            _candidates.Clear();

            if (peerOffer.MediaPubKey != null && peerOffer.MediaPubKey.Length == 33 &&
                peerOffer.MediaNonce != null && peerOffer.MediaNonce.Length == 16 &&
                peerOffer.MediaKeyId.HasValue)
            {
                var v = PlanetCrypto.DerivePlanetMediaKeyingVariants(
                    new PlanetMediaKeyLocal
                    {
                        PrivateKey = _mediaKeypair.PrivateKey,
                        PublicKey = _mediaMaterial.MediaPubKey,
                        MediaKeyId = _mediaMaterial.MediaKeyId,
                        MediaNonce = _mediaMaterial.MediaNonce
                    },
                    new PlanetMediaKeyPeer
                    {
                        PublicKey = peerOffer.MediaPubKey,
                        MediaKeyId = peerOffer.MediaKeyId.Value,
                        MediaNonce = peerOffer.MediaNonce
                    });
                AddKeyCandidate("audio-reverse-stage", PlanetCrypto.DerivePlanetMediaStreamKeying(v.PeerLocalLocal, "AUDIO"), PlanetCrypto.DerivePlanetMediaStreamKeying(v.LocalPeerPeer, "AUDIO"));
                AddKeyCandidate("audio-current", PlanetCrypto.DerivePlanetMediaStreamKeying(v.LocalPeerPeer, "AUDIO"), PlanetCrypto.DerivePlanetMediaStreamKeying(v.PeerLocalLocal, "AUDIO"));
                AddKeyCandidate("audio-sender-material", PlanetCrypto.DerivePlanetMediaStreamKeying(v.LocalPeerLocal, "AUDIO"), PlanetCrypto.DerivePlanetMediaStreamKeying(v.PeerLocalPeer, "AUDIO"));
                AddKeyCandidate("audio-sender-material-rev", PlanetCrypto.DerivePlanetMediaStreamKeying(v.PeerLocalPeer, "AUDIO"), PlanetCrypto.DerivePlanetMediaStreamKeying(v.LocalPeerLocal, "AUDIO"));
                AddKeyCandidate("reverse-stage", v.PeerLocalLocal, v.LocalPeerPeer);
                AddKeyCandidate("current", v.LocalPeerPeer, v.PeerLocalLocal);
                AddKeyCandidate("sender-material", v.LocalPeerLocal, v.PeerLocalPeer);
                AddKeyCandidate("sender-material-rev", v.PeerLocalPeer, v.LocalPeerLocal);
            }
            if (_mediaMaterial.MediaSecret != null && _mediaMaterial.MediaSecret.Length == 30 &&
                peerOffer.MediaSecret != null && peerOffer.MediaSecret.Length == 30)
            {
                AddKeyCandidate("audio-secret-sender", PlanetCrypto.DerivePlanetMediaStreamKeying(_mediaMaterial.MediaSecret, "AUDIO"), PlanetCrypto.DerivePlanetMediaStreamKeying(peerOffer.MediaSecret, "AUDIO"));
                AddKeyCandidate("audio-secret-receiver", PlanetCrypto.DerivePlanetMediaStreamKeying(peerOffer.MediaSecret, "AUDIO"), PlanetCrypto.DerivePlanetMediaStreamKeying(_mediaMaterial.MediaSecret, "AUDIO"));
                AddKeyCandidate("secret-sender", _mediaMaterial.MediaSecret, peerOffer.MediaSecret);
                AddKeyCandidate("secret-receiver", peerOffer.MediaSecret, _mediaMaterial.MediaSecret);
            }
            if (_candidates.Count == 0) return false;

            var initial = _candidates[0];
            _srtpSend = initial.SendCtx;
            _srtpRecv = initial.RecvCtx;
            _activeKeyMode = initial.Mode;

            string epHost;
            int epPort;
            if (!TryExtractAddr(connReq.MAddr, out epHost, out epPort) &&
                !TryExtractAddr(connReq.UePublicAddr, out epHost, out epPort))
            {
                epHost = _host;
                epPort = _port;
            }
            _rtpHost = epHost;
            _rtpPort = epPort;

            NativeSetupMediaRecord audio = peerOffer.Media.Find(m => m.Name == "A" && (m.Enabled ?? 0) != 0 && m.RtpId.HasValue)
                ?? peerOffer.Media.Find(m => m.Kind == 1 && (m.Enabled ?? 0) != 0 && m.RtpId.HasValue);
            NativeSetupMediaRecord localAudio = _incomingCall ? TryDecodeOffer(_localOfferBytes)?.Media.Find(m => m.Name == "A") : null;
            _rtpPayloadType = (int)(audio?.RtpId ?? 96u);
            _rtpSsrc = (_incomingCall ? localAudio?.RtpPort : audio?.RtcpId) ?? audio?.RtpPort ?? RandomBits(16, 31);
            _rtpSeq = (int)RandomRange(0, 0xffff);
            _rtpTimestamp = 0;
            _audioSent = false;
            Log("Media configured " + _rtpHost + ":" + _rtpPort + " pt=" + _rtpPayloadType + " mode=" + _activeKeyMode);
            return true;
        }

        private void AddKeyCandidate(string mode, byte[] sendKey30, byte[] recvKey30)
        {
            _candidates.Add(new MediaKeyCandidate
            {
                Mode = mode,
                SendCtx = PlanetSrtp.DeriveContext(sendKey30),
                RecvCtx = PlanetSrtp.DeriveContext(recvKey30)
            });
        }

        public async Task SendAudioFrameAsync(byte[] opusFrame)
        {
            if (_closed || _srtpSend == null || _socket == null || opusFrame == null || opusFrame.Length == 0)
                return;
            byte[] eas2;
            try { eas2 = PlanetFraming.PacketizeEas2(opusFrame); }
            catch { return; }

            int seq;
            uint ts;
            bool marker;
            byte[] wire;
            lock (_sendLock)
            {
                _rtpTimestamp += 960;
                ts = _rtpTimestamp;
                seq = _rtpSeq++ & 0xffff;
                marker = !_audioSent;
                _audioSent = true;
                byte[] rtp = PlanetSrtp.BuildRtp(_rtpPayloadType, seq, ts, _rtpSsrc, eas2, marker, 0x0240);
                wire = PlanetSrtp.Encrypt(_srtpSend, rtp);
            }
            await SendRawUdpAsync(wire, _rtpHost, _rtpPort).ConfigureAwait(false);
            RtpTxCount++;
        }

        private void OnDatagramReceived(DatagramSocket sender, DatagramSocketMessageReceivedEventArgs args)
        {
            if (_closed) return;
            try
            {
                byte[] wire;
                using (var reader = args.GetDataReader())
                {
                    uint len = reader.UnconsumedBufferLength;
                    if (len == 0) return;
                    wire = new byte[len];
                    reader.ReadBytes(wire);
                }

                string srcHost = args.RemoteAddress != null ? args.RemoteAddress.CanonicalName : null;
                int srcPort;
                int.TryParse(args.RemotePort, out srcPort);

                if (IsRtcpLike(wire)) return;

                if (_srtpRecv != null && IsRtpLike(wire))
                {
                    int pt = wire[1] & 0x7f;
                    if (pt == _rtpPayloadType)
                    {
                        HandleRtpAudio(wire, srcHost, srcPort);
                        return;
                    }
                }

                if (wire.Length < PlanetFraming.HeaderLen + 16) return;
                byte[] plain = DecryptWire(wire);
                if (plain == null) return;

                var decoded = PlanetSchema.DecodePlanetMsg(plain);
                if (!_nonceLearned && decoded.Hdr != null && decoded.Hdr.LocNonce != 0)
                {
                    _rmtNonce = decoded.Hdr.LocNonce;
                    _nonceLearned = true;
                }
                if (decoded.Hdr != null)
                {
                    if (decoded.Hdr.SessId != null && decoded.Hdr.SessId.Length > 0)
                        _sessId = decoded.Hdr.SessId;
                    if (decoded.Hdr.LocNonce != 0)
                    {
                        _rmtNonce = decoded.Hdr.LocNonce;
                        _nonceLearned = true;
                    }
                }

                var incoming = new IncomingMsg { Plaintext = plain, Message = decoded };

                if (decoded.Mc != null && decoded.Mc.BodyBytes != null)
                {
                    HandleMcMessage(incoming);
                }

                if (decoded.Cc != null && decoded.Cc.BodyBytes != null)
                {
                    if (decoded.Cc.BodyTag == CcMsg.SetupRsp || decoded.Cc.BodyTag == CcMsg.VerifyRsp)
                    {
                        if (_negotiatedCallId == null && decoded.Cc.Hdr != null)
                            _negotiatedCallId = decoded.Cc.Hdr.Cid;
                    }
                    else if (decoded.Cc.BodyTag == CcMsg.InfoReq)
                    {
                        _ = SendInfoRspAsync(incoming);
                    }
                    else if (decoded.Cc.BodyTag == CcMsg.PushReq)
                    {
                        _ = SendCcResultAsync(incoming, CcMsg.PushRsp, MsgIdPushRsp);
                        return;
                    }
                    else if (decoded.Cc.BodyTag == CcMsg.RelReq)
                    {
                        string cid = decoded.Cc.Hdr?.Cid;
                        if (cid == null || cid == _callUuid || cid == _negotiatedCallId)
                        {
                            _ = HandleRemoteReleaseAsync(incoming);
                            return;
                        }
                    }
                    else if (decoded.Cc.BodyTag == CcMsg.ConnReq && _autoConnRspDuplicates && !_connRspDupInFlight)
                    {
                        _ = SendDuplicateConnRspAsync(incoming);
                    }
                }

                EnqueueIncoming(incoming);
            }
            catch { }
        }

        private void HandleRtpAudio(byte[] wire, string srcHost, int srcPort)
        {
            byte[] dec = PlanetSrtp.Decrypt(_srtpRecv, wire);
            if (dec == null)
            {
                foreach (var c in _candidates)
                {
                    if (ReferenceEquals(c.RecvCtx, _srtpRecv)) continue;
                    dec = PlanetSrtp.Decrypt(c.RecvCtx, wire);
                    if (dec != null)
                    {
                        _srtpSend = c.SendCtx;
                        _srtpRecv = c.RecvCtx;
                        _activeKeyMode = c.Mode;
                        Log("Selected SRTP mode: " + c.Mode);
                        break;
                    }
                }
            }
            if (dec == null) { RtpDecryptFailCount++; return; }
            RtpRxCount++;

            RtpPacket rtp;
            try { rtp = PlanetSrtp.ParseRtp(dec); }
            catch { return; }
            if (rtp.PayloadType != _rtpPayloadType || rtp.Payload.Length == 0) return;

            if (!string.IsNullOrEmpty(srcHost) && srcPort > 0)
            {
                _rtpHost = srcHost;
                _rtpPort = srcPort;
            }

            byte[][] frames = PlanetFraming.DepacketizeEas2(rtp.Payload);
            var handler = OpusFrameReceived;
            if (handler != null)
            {
                for (int i = 0; i < frames.Length; i++)
                    handler(frames[i]);
            }
        }

        private void HandleMcMessage(IncomingMsg incoming)
        {
            var mc = incoming.Message.Mc;
            string cid = mc.Hdr?.Cid ?? _callUuid;
            ulong dst = mc.Hdr?.SrcChanId ?? _remoteMediaChanId;
            if (mc.BodyTag == McMsg.JoinReq)
            {
                byte[] rsp = PlanetSchema.WrapMsg(McMsg.JoinRsp, PlanetSchema.PackMcSessionRsp(PlanetSchema.DefaultOneToOneStrmSpec()));
                byte[] mcMsg = PlanetSchema.PackPlanetCcMsg(new PlanetCcHdr { Cid = cid, SrcChanId = _localMediaChanId, DstChanId = dst }, rsp);
                _ = SendEnvelopeAsync("mc", mcMsg, false, MsgIdMcJoinRsp, incoming.Message.Hdr?.TranId, incoming.Message.Hdr?.TranSeq, incoming.Message.Hdr?.LocNonce)
                    .ContinueWith(_ =>
                    {
                        ulong tok = BitConverter.ToUInt64(PlanetCrypto.RandomBytes(8), 0);
                        _ = SendEnvelopeAsync("sc", PlanetSchema.PackBepiChannelOpen(tok), false, MsgIdBepiOpen, null, null, null);
                        byte[] rpt = PlanetSchema.WrapMsg(McMsg.CheckRpt, PlanetSchema.PackMcCheckRpt(PlanetSchema.DefaultOneToOneStrmSpec()));
                        byte[] rptMsg = PlanetSchema.PackPlanetCcMsg(new PlanetCcHdr { Cid = cid, SrcChanId = _localMediaChanId, DstChanId = dst }, rpt);
                        _ = SendEnvelopeAsync("mc", rptMsg, false, MsgIdMcCheckRpt, null, null, null);
                    });
            }
            else if (mc.BodyTag == McMsg.ChangeReq)
            {
                byte[] rsp = PlanetSchema.WrapMsg(McMsg.ChangeRsp, PlanetSchema.PackMcSessionRsp(PlanetSchema.DefaultOneToOneStrmSpec()));
                byte[] mcMsg = PlanetSchema.PackPlanetCcMsg(new PlanetCcHdr { Cid = cid, SrcChanId = _localMediaChanId, DstChanId = dst }, rsp);
                _ = SendEnvelopeAsync("mc", mcMsg, false, MsgIdMcChangeRsp, incoming.Message.Hdr?.TranId, incoming.Message.Hdr?.TranSeq, incoming.Message.Hdr?.LocNonce);
            }
            else if (mc.BodyTag == McMsg.DataReq)
            {
                uint? dispatchId = PlanetSchema.DecodeMcDataReqDispatchId(mc.BodyBytes);
                byte[] dataPayload = PlanetSchema.PackMcDataSessionPayload(PlanetSchema.DefaultOneToOneStrmSpec(), 2);
                byte[] rsp = PlanetSchema.WrapMsg(McMsg.DataRsp, PlanetSchema.PackMcDataRsp(dispatchId, dataPayload));
                byte[] mcMsg = PlanetSchema.PackPlanetCcMsg(new PlanetCcHdr { Cid = cid, SrcChanId = _localMediaChanId, DstChanId = dst }, rsp);
                _ = SendEnvelopeAsync("mc", mcMsg, false, MsgIdMcDataRsp, incoming.Message.Hdr?.TranId, incoming.Message.Hdr?.TranSeq, incoming.Message.Hdr?.LocNonce);
            }
        }

        private async Task SendConnRspAsync(IncomingMsg req, CcConnReq connReq)
        {
            byte[] inner = PlanetSchema.PackCcConnRsp(_localMediaChanId, connReq.NetType ?? 1, connReq.UnavailToSec ?? 120,
                PlanetSchema.PackPlanetUserAgent(_userAgent), connReq.SvcId, connReq.TgtSvcId, connReq.InterDomain);
            byte[] ccMsg = PlanetSchema.PackPlanetCcMsg(
                new PlanetCcHdr { Cid = req.Message.Cc.Hdr?.Cid ?? _callUuid, SrcChanId = _srcChanId, DstChanId = req.Message.Cc.Hdr?.SrcChanId ?? 0 },
                PlanetSchema.WrapMsg(CcMsg.ConnRsp, inner));
            await SendEnvelopeAsync("cc", ccMsg, false, MsgIdConnRsp, req.Message.Hdr?.TranId, req.Message.Hdr?.TranSeq, req.Message.Hdr?.LocNonce).ConfigureAwait(false);
        }

        private async Task SendDuplicateConnRspAsync(IncomingMsg req)
        {
            _connRspDupInFlight = true;
            try
            {
                var connReq = PlanetSchema.DecodeCcConnReq(req.Message.Cc.BodyBytes);
                await SendConnRspAsync(req, connReq).ConfigureAwait(false);
            }
            catch { }
            finally { _connRspDupInFlight = false; }
        }

        private async Task SendExchangeAppStrDataAsync(IncomingMsg req, CcConnReq connReq)
        {
            if (string.IsNullOrEmpty(_targetMid)) return;
            byte[] body = Encoding.UTF8.GetBytes("{\"csv\":1}\0");
            byte[] inner = PlanetSchema.PackCcInfoReq("exchange_app_str_data", body, _localMid, _targetMid, connReq.SvcId, connReq.TgtSvcId, connReq.InterDomain);
            byte[] ccMsg = PlanetSchema.PackPlanetCcMsg(
                new PlanetCcHdr { Cid = req.Message.Cc.Hdr?.Cid ?? _callUuid, SrcChanId = _srcChanId, DstChanId = req.Message.Cc.Hdr?.SrcChanId ?? _remoteCcChanId },
                PlanetSchema.WrapMsg(CcMsg.InfoReq, inner));
            await SendEnvelopeAsync("cc", ccMsg, false, MsgIdInfoReq, null, null, null).ConfigureAwait(false);
        }

        private async Task SendInfoRspAsync(IncomingMsg req)
        {
            try
            {
                var infoReq = PlanetSchema.DecodeCcInfoReq(req.Message.Cc.BodyBytes);
                byte[] ccMsg = PlanetSchema.PackPlanetCcMsg(
                    new PlanetCcHdr { Cid = req.Message.Cc.Hdr?.Cid ?? _callUuid, SrcChanId = _srcChanId, DstChanId = req.Message.Cc.Hdr?.SrcChanId ?? 0 },
                    PlanetSchema.WrapMsg(CcMsg.InfoRsp, PlanetSchema.PackCcInfoRsp(infoReq)));
                await SendEnvelopeAsync("cc", ccMsg, false, MsgIdInfoRsp, req.Message.Hdr?.TranId, req.Message.Hdr?.TranSeq, req.Message.Hdr?.LocNonce).ConfigureAwait(false);
            }
            catch { }
        }

        private async Task SendCcResultAsync(IncomingMsg req, int bodyTag, uint msgId)
        {
            byte[] ccMsg = PlanetSchema.PackPlanetCcMsg(
                new PlanetCcHdr { Cid = req.Message.Cc.Hdr?.Cid ?? _callUuid, SrcChanId = _srcChanId, DstChanId = req.Message.Cc.Hdr?.SrcChanId ?? 0 },
                PlanetSchema.WrapMsg(bodyTag, PlanetSchema.PackVarintField(1, 0)));
            await SendEnvelopeAsync("cc", ccMsg, false, msgId, req.Message.Hdr?.TranId, req.Message.Hdr?.TranSeq, req.Message.Hdr?.LocNonce).ConfigureAwait(false);
        }

        private async Task HandleRemoteReleaseAsync(IncomingMsg req)
        {
            if (_remoteEnded) return;
            _remoteEnded = true;
            _setupSent = false;
            string reason = "相手が通話を終了しました";
            try
            {
                var rel = PlanetSchema.DecodeCcRelReq(req.Message.Cc.BodyBytes);
                if (!string.IsNullOrEmpty(rel.RelPhrase))
                    reason = "通話終了: " + rel.RelPhrase + " (" + (rel.RelCode ?? 0) + ")";
                else if (rel.RelCode.HasValue && rel.RelCode.Value != 0)
                    reason = "通話終了 (" + rel.RelCode.Value + ")";
            }
            catch { }
            Log(reason);
            try { await SendCcResultAsync(req, CcMsg.RelRsp, MsgIdRelRsp).ConfigureAwait(false); } catch { }
            _closed = true;
            StopKeepalive();
            FailWaiters(new OperationCanceledException(reason));
            RemoteEnded?.Invoke(reason);
            DisposeSocket();
        }

        private void StartKeepalive(uint? intervalSec)
        {
            StopKeepalive();
            int delayMs = (intervalSec.HasValue && intervalSec.Value > 0) ? (int)Math.Min(intervalSec.Value * 1000u, 15000u) : 5000;
            _keepaliveCts = new CancellationTokenSource();
            var ct = _keepaliveCts.Token;
            Task.Run(async () =>
            {
                while (!ct.IsCancellationRequested && !_closed)
                {
                    try { await Task.Delay(delayMs, ct).ConfigureAwait(false); }
                    catch { break; }
                    if (_closed) break;
                    try { await SendKeepaliveAsync().ConfigureAwait(false); }
                    catch { }
                }
            });
        }

        private void StopKeepalive()
        {
            if (_keepaliveCts != null)
            {
                try { _keepaliveCts.Cancel(); _keepaliveCts.Dispose(); } catch { }
                _keepaliveCts = null;
            }
        }

        private Task SendKeepaliveAsync()
        {
            ulong ts = (ulong)DateTimeOffset.UtcNow.ToUnixTimeMilliseconds();
            return SendEnvelopeAsync("sc", PlanetSchema.PackKeepalive(ts, false), false, MsgIdKeepalive, null, null, null);
        }

        private async Task SendPinholeProbesAsync()
        {
            for (int i = 0; i < 16; i++)
            {
                ulong id = (((ulong)DateTimeOffset.UtcNow.ToUnixTimeMilliseconds() * 1000000ul) & ((1ul << 48) - 1)) | (1ul << 47);
                var inner = new PbWriter();
                inner.EmitUInt32(1, 16);
                inner.EmitVarint(2, id + (ulong)i);
                inner.EmitUInt32(3, 300);
                inner.EmitBytes(4, PlanetCrypto.RandomBytes(500));
                await SendTransportPlaintextAsync(PlanetSchema.PackBytesField(3, inner.ToArray()), false, true).ConfigureAwait(false);
            }
            var report = new PbWriter();
            report.EmitUInt32(1, 500);
            report.EmitUInt32(2, 16);
            report.EmitUInt32(3, 300);
            await SendTransportPlaintextAsync(PlanetSchema.PackBytesField(1, report.ToArray()), false, true).ConfigureAwait(false);
        }

        private Task SendEnvelopeAsync(string kind, byte[] data, bool bootstrap, uint? msgId, byte[] tranId, uint? tranSeq, ulong? rmtNonce)
        {
            var hdr = new PlanetMsgHdr
            {
                UserId = _localMid,
                MsgId = msgId ?? _msgIdCounter++,
                SessId = _sessId,
                TranId = (tranId != null && tranId.Length > 0) ? tranId : PlanetCrypto.RandomBytes(16),
                TranSeq = tranSeq ?? _tranSeq++,
                LocNonce = _locNonce,
                RmtNonce = rmtNonce ?? _rmtNonce
            };
            byte[] plain = PlanetSchema.PackPlanetMsg(hdr, kind, data);
            return SendTransportPlaintextAsync(plain, bootstrap, false);
        }

        private async Task SendTransportPlaintextAsync(byte[] plaintext, bool bootstrap, bool raw)
        {
            if (_socket == null || _closed) return;
            byte[] datagram;
            lock (_sendLock)
            {
                int seq = _nextSeq++;
                byte[] prefix = bootstrap
                    ? PlanetCrypto.Concat(PlanetCrypto.BuildDirectionLabel(_sendLabel), _bootstrapSeed, _localKp.PublicKey)
                    : new byte[0];
                byte[] sec = bootstrap ? PlanetFraming.BuildBootstrapSecHeader(plaintext.Length) : new byte[0];
                byte[] ct = PlanetCrypto.AesCtrCrypt(_sendKeys.EncKey, PlanetCrypto.BuildPlanetCtrIv(_sendKeys.CtrBase, seq & 0xffff), plaintext);
                int bodyLen = prefix.Length + sec.Length + ct.Length + 16;
                int totalLen = PlanetFraming.HeaderLen + bodyLen;
                int chunkLogical = (((totalLen - 4) << 5) | (bootstrap ? 0x1d : 0x0d)) & 0xffff;
                int tail16 = bootstrap ? 0x0602 : PlanetFraming.RegularTail16(plaintext.Length, raw);
                byte[] hdr = PlanetFraming.BuildObservedFrameHeader(chunkLogical, seq & 0xffff, tail16);
                byte[] macInput = PlanetCrypto.Concat(hdr, prefix, sec, ct);
                byte[] tag = PlanetCrypto.HmacTag16(_sendKeys.MacKey, macInput);
                datagram = PlanetCrypto.Concat(macInput, tag);
            }
            await SendRawUdpAsync(datagram, _host, _port).ConfigureAwait(false);
        }

        private async Task SendRawUdpAsync(byte[] bytes, string host, int port)
        {
            var sock = _socket;
            if (sock == null || _closed || string.IsNullOrEmpty(host) || port <= 0) return;
            string key = host + ":" + port;
            try
            {
                IOutputStream stream;
                lock (_udpStreamLock)
                {
                    stream = (_cachedOutKey == key) ? _cachedOutStream : null;
                }
                if (stream == null)
                {
                    var created = await sock.GetOutputStreamAsync(new HostName(host), port.ToString()).AsTask().ConfigureAwait(false);
                    lock (_udpStreamLock)
                    {
                        if (_cachedOutStream != null) { try { _cachedOutStream.Dispose(); } catch { } }
                        _cachedOutStream = created;
                        _cachedOutKey = key;
                        stream = created;
                    }
                }
                await stream.WriteAsync(bytes.AsBuffer()).AsTask().ConfigureAwait(false);
            }
            catch
            {
                lock (_udpStreamLock)
                {
                    if (_cachedOutKey == key)
                    {
                        try { _cachedOutStream?.Dispose(); } catch { }
                        _cachedOutStream = null;
                        _cachedOutKey = null;
                    }
                }
            }
        }

        private byte[] DecryptWire(byte[] wire)
        {
            if (PlanetFraming.LooksBootstrapFrame(wire))
            {
                byte[] bs = DecryptBootstrap(wire);
                if (bs != null) return bs;
                return _recvKeys != null ? DecryptWithKeys(wire, _recvKeys, PlanetFraming.HeaderLen) : null;
            }
            byte[] reg = _recvKeys != null ? DecryptWithKeys(wire, _recvKeys, PlanetFraming.HeaderLen) : null;
            if (reg != null) return reg;
            return DecryptBootstrap(wire);
        }

        private byte[] DecryptBootstrap(byte[] wire)
        {
            if (wire.Length < PlanetFraming.BootstrapCipherOffset + 16) return null;
            int label = ((wire[PlanetFraming.HeaderLen] << 8) | wire[PlanetFraming.HeaderLen + 1]) & 0xffff;
            byte[] seed = new byte[16];
            System.Buffer.BlockCopy(wire, PlanetFraming.HeaderLen + 2, seed, 0, 16);
            byte[] secret = PlanetCrypto.Ecdh(_localKp.PrivateKey, _peerPub);
            byte[] stage1 = PlanetCrypto.PlanetHkdfStage1(secret, _localKp.PublicKey, _peerPub);
            var keys = PlanetCrypto.PlanetHkdfStage2(stage1, seed, PlanetCrypto.BuildDirectionLabel(label));
            byte[] pt = DecryptWithKeys(wire, keys, PlanetFraming.BootstrapCipherOffset);
            if (pt != null) _recvKeys = keys;
            return pt;
        }

        private byte[] DecryptWithKeys(byte[] wire, TransportKeys keys, int cipherOffset)
        {
            if (wire.Length < cipherOffset + 16) return null;
            int seq = PlanetFraming.ReadObservedSequence(wire);
            int macLen = wire.Length - 16;
            byte[] macInput = new byte[macLen];
            byte[] tag = new byte[16];
            byte[] ct = new byte[macLen - cipherOffset];
            System.Buffer.BlockCopy(wire, 0, macInput, 0, macLen);
            System.Buffer.BlockCopy(wire, macLen, tag, 0, 16);
            System.Buffer.BlockCopy(wire, cipherOffset, ct, 0, ct.Length);
            byte[] expected = PlanetCrypto.HmacTag16(keys.MacKey, macInput);
            if (!PlanetCrypto.TagEquals(tag, expected)) return null;
            return PlanetCrypto.AesCtrCrypt(keys.EncKey, PlanetCrypto.BuildPlanetCtrIv(keys.CtrBase, seq), ct);
        }

        private void EnqueueIncoming(IncomingMsg msg)
        {
            TaskCompletionSource<IncomingMsg> waiter = null;
            lock (_waitLock)
            {
                if (_msgWaiters.Count > 0)
                {
                    waiter = _msgWaiters[0];
                    _msgWaiters.RemoveAt(0);
                }
                else
                {
                    _msgQueue.Enqueue(msg);
                }
            }
            waiter?.TrySetResult(msg);
        }

        private void FailWaiters(Exception ex)
        {
            List<TaskCompletionSource<IncomingMsg>> copy;
            lock (_waitLock)
            {
                copy = new List<TaskCompletionSource<IncomingMsg>>(_msgWaiters);
                _msgWaiters.Clear();
            }
            foreach (var w in copy) w.TrySetException(ex);
        }

        private async Task<IncomingMsg> WaitForCcAsync(int bodyTag, int timeoutMs)
        {
            var deadline = DateTime.UtcNow.AddMilliseconds(timeoutMs);
            while (true)
            {
                int remaining = (int)(deadline - DateTime.UtcNow).TotalMilliseconds;
                if (remaining <= 0) throw new TimeoutException("PLANET 応答タイムアウト (tag=" + bodyTag + ")");

                IncomingMsg msg = null;
                TaskCompletionSource<IncomingMsg> tcs = null;
                lock (_waitLock)
                {
                    if (_msgQueue.Count > 0) msg = _msgQueue.Dequeue();
                    else
                    {
                        tcs = new TaskCompletionSource<IncomingMsg>();
                        _msgWaiters.Add(tcs);
                    }
                }
                if (msg == null)
                {
                    using (var cts = new CancellationTokenSource(remaining))
                    {
                        var delayTask = Task.Delay(Timeout.Infinite, cts.Token);
                        var completed = await Task.WhenAny(tcs.Task, delayTask).ConfigureAwait(false);
                        if (completed != tcs.Task)
                        {
                            lock (_waitLock) { _msgWaiters.Remove(tcs); }
                            throw new TimeoutException("PLANET 応答タイムアウト (tag=" + bodyTag + ")");
                        }
                        cts.Cancel();
                        msg = await tcs.Task.ConfigureAwait(false);
                    }
                }
                if (msg?.Message?.Cc != null && msg.Message.Cc.BodyTag == bodyTag && msg.Message.Cc.BodyBytes != null)
                    return msg;
            }
        }

        public async Task CloseAsync()
        {
            if (_closed) return;
            _closed = true;
            StopKeepalive();
            try
            {
                if (_setupSent && _socket != null)
                {
                    _setupSent = false;
                    byte[] relBody = PlanetSchema.PackCcRelReq(2, _incomingCall ? "responder" : "initiator", 1);
                    byte[] ccMsg = PlanetSchema.PackPlanetCcMsg(
                        new PlanetCcHdr { Cid = _callUuid ?? "rel", SrcChanId = _srcChanId, DstChanId = _remoteCcChanId },
                        PlanetSchema.WrapMsg(CcMsg.RelReq, relBody));
                    // Temporarily allow sending REL_REQ
                    _closed = false;
                    await SendEnvelopeAsync("cc", ccMsg, false, MsgIdRelReq, null, null, null).ConfigureAwait(false);
                    _closed = true;
                }
            }
            catch { _closed = true; }
            FailWaiters(new OperationCanceledException("通話を終了しました"));
            DisposeSocket();
        }

        private void DisposeSocket()
        {
            lock (_udpStreamLock)
            {
                try { _cachedOutStream?.Dispose(); } catch { }
                _cachedOutStream = null;
                _cachedOutKey = null;
            }
            var s = _socket;
            _socket = null;
            if (s != null)
            {
                try { s.MessageReceived -= OnDatagramReceived; } catch { }
                try { s.Dispose(); } catch { }
            }
        }

        public void Dispose()
        {
            _closed = true;
            StopKeepalive();
            DisposeSocket();
        }

        private byte[] ComputeSetupCredential(string initiator, string responder, string cid)
        {
            return PlanetCrypto.Sha256(Encoding.UTF8.GetBytes(initiator + "::" + responder + "::" + (_route.FromToken ?? "") + "::" + cid));
        }

        private static NativeSetupOffer TryDecodeOffer(byte[] bytes)
        {
            try { return PlanetSchema.DecodeNativeSetupOffer(bytes); }
            catch { return null; }
        }

        private static bool TryExtractAddr(PlanetAddr addr, out string host, out int port)
        {
            host = null;
            port = 0;
            if (addr == null || string.IsNullOrEmpty(addr.Ip)) return false;
            if (addr.Trpt.HasValue && addr.Trpt.Value != 0 && addr.Trpt.Value != 1) return false;
            if (addr.Port.HasValue && addr.Port.Value > 0 && addr.Port.Value <= 65535)
            {
                host = addr.Ip;
                port = (int)addr.Port.Value;
                return true;
            }
            if (!string.IsNullOrEmpty(addr.Ports))
            {
                var m = Regex.Match(addr.Ports, @"\d+");
                int p;
                if (m.Success && int.TryParse(m.Value, out p) && p > 0 && p <= 65535)
                {
                    host = addr.Ip;
                    port = p;
                    return true;
                }
            }
            return false;
        }

        private static bool IsRtpLike(byte[] wire)
        {
            if (wire.Length < 12 || (wire[0] & 0xc0) != 0x80) return false;
            int pt = wire[1];
            return pt < 200 || pt > 211;
        }

        private static bool IsRtcpLike(byte[] wire)
        {
            return wire.Length >= 8 && (wire[0] & 0xc0) == 0x80 && wire[1] >= 200 && wire[1] <= 211;
        }

        private static uint RandomU32()
        {
            return BitConverter.ToUInt32(PlanetCrypto.RandomBytes(4), 0);
        }

        private static uint RandomRange(uint min, uint max)
        {
            return min + (RandomU32() % (max - min + 1));
        }

        private static uint RandomBits(int minBits, int maxBits)
        {
            int bits = (int)RandomRange((uint)minBits, (uint)maxBits);
            uint b = 1u << (bits - 1);
            return b | (RandomU32() & (b - 1));
        }
    }
}
