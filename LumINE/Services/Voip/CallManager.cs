using System;
using System.Threading.Tasks;
using Windows.System.Display;
using LumINE.Services.Vyline;

namespace LumINE.Services.Voip
{
    public enum ActiveCallState
    {
        Idle,
        Dialing,
        Ringing,
        Incoming,
        Connecting,
        Connected,
        Ended,
        Failed
    }

    public sealed class CallManager
    {
        public static CallManager Current { get; } = new CallManager();

        private PlanetAudioTransport _transport;
        private CallAudioEngine _audio;
        private DisplayRequest _displayRequest;
        private Windows.UI.Core.CoreDispatcher _uiDispatcher;
        private Windows.ApplicationModel.Calls.VoipPhoneCall _voipCall;
        private LineCallRoute _incomingRoute;
        private string _voipStatus = "";
        private LineSession _session;

        public void SetUiDispatcher(Windows.UI.Core.CoreDispatcher dispatcher)
        {
            _uiDispatcher = dispatcher;
        }

        public ActiveCallState State { get; private set; } = ActiveCallState.Idle;
        public string PeerMid { get; private set; } = "";
        public string PeerName { get; private set; } = "";
        public string StatusText { get; private set; } = "";
        public string DiagnosticsText { get; private set; } = "";
        public bool IsMuted { get; private set; }
        public bool IsIncoming { get; private set; }
        public DateTimeOffset? ConnectedAt { get; private set; }

        public event Action StateChanged;

        private CallManager() { }

        public string GetLiveDiagnostics()
        {
            if (State != ActiveCallState.Connected) return DiagnosticsText;
            var a = _audio;
            var t = _transport;
            string audioInfo = a != null
                ? (a.FormatInfo + " mf=" + a.MicFrames + " pk=" + a.MicPeak.ToString("0.00") +
                   (string.IsNullOrEmpty(a.MicErr) ? "" : " me=" + a.MicErr))
                : "";
            string voipPart = string.IsNullOrEmpty(_voipStatus) ? "" : (" [" + _voipStatus + "]");
            string stats = t != null
                ? ("TX:" + t.RtpTxCount + " RX:" + t.RtpRxCount + " fail:" + t.RtpDecryptFailCount +
                   (string.IsNullOrEmpty(t.ActiveKeyMode) ? "" : " [" + t.ActiveKeyMode + "]"))
                : "";
            return audioInfo + voipPart + "\n" + stats;
        }

        private void SetState(ActiveCallState state, string status, string diag = null)
        {
            State = state;
            StatusText = status ?? "";
            if (diag != null) DiagnosticsText = diag;
            StateChanged?.Invoke();
        }

        private void AppendDiag(string msg)
        {
            DiagnosticsText = msg ?? "";
            StateChanged?.Invoke();
        }

        public void PrepareIncoming(LineSession session, string callerMid, string callerName, LineCallRoute route = null)
        {
            if (State != ActiveCallState.Idle && State != ActiveCallState.Ended && State != ActiveCallState.Failed)
                return;
            _session = session;
            _incomingRoute = route;
            PeerMid = callerMid ?? "";
            PeerName = string.IsNullOrWhiteSpace(callerName) ? "着信" : callerName;
            IsIncoming = true;
            IsMuted = false;
            ConnectedAt = null;
            string routeInfo = (route != null && route.IsPlanet)
                ? ("Planet " + route.PrimaryHost + ":" + route.VoipUdpPort)
                : (route != null ? "非 Planet 着信" : "着信ルート待機");
            SetState(ActiveCallState.Incoming, "着信中…", routeInfo);
        }

        public void HandleIncomingCancel(string callerMid)
        {
            if (State != ActiveCallState.Incoming) return;
            if (!string.IsNullOrEmpty(callerMid) && !string.Equals(PeerMid, callerMid, StringComparison.Ordinal)) return;
            _incomingRoute = null;
            SetState(ActiveCallState.Ended, "相手が発信をキャンセルしました");
        }

        public async Task StartOutgoingCallAsync(LineSession session, string peerMid, string peerName)
        {
            await CleanupAsync().ConfigureAwait(false);
            _session = session;
            PeerMid = peerMid ?? "";
            PeerName = string.IsNullOrWhiteSpace(peerName) ? "通話" : peerName;
            IsIncoming = false;
            IsMuted = false;
            ConnectedAt = null;
            RequestWakeLock();

            try
            {
                if (session == null || string.IsNullOrEmpty(session.Mid))
                    throw new InvalidOperationException("ログイン状態を確認できません。");

                SetState(ActiveCallState.Dialing, "発信準備中…", "acquireCallRoute 送信中");
                var signaling = new CallSignalingService(session.Request);
                var route = await signaling.AcquireCallRouteAsync(peerMid, CallSignalingService.CallTypeAudio).ConfigureAwait(false);
                if (!route.IsPlanet)
                    throw new NotSupportedException("この通話は非 Planet 経路です（未対応）。");

                AppendDiag("Planet " + route.PrimaryHost + ":" + route.VoipUdpPort);
                _transport = new PlanetAudioTransport(session.Mid, CallSignalingService.BuildPlanetUserAgent(), AppendDiag);
                _transport.RemoteEnded += OnRemoteEnded;

                await _transport.ConnectAsync(route).ConfigureAwait(false);
                await _transport.InviteAsync(peerMid).ConfigureAwait(false);
                SetState(ActiveCallState.Ringing, "呼び出し中…", "応答待機中 (CONN_REQ)");

                bool mediaReady = await _transport.WaitForAnswerAsync(60000).ConfigureAwait(false);
                if (!mediaReady)
                    throw new InvalidOperationException("音声メディアを確立できませんでした。");

                await StartAudioPipelineAsync().ConfigureAwait(false);
                ConnectedAt = DateTimeOffset.UtcNow;
                string audioInfo = _audio != null ? _audio.FormatInfo : "";
                SetState(ActiveCallState.Connected, "通話中", "Planet 音声接続 OK (" + audioInfo + ")");
            }
            catch (Exception ex)
            {
                if (State != ActiveCallState.Ended)
                    SetState(ActiveCallState.Failed, "通話に失敗しました", ex.Message);
                await CleanupAsync().ConfigureAwait(false);
            }
        }

        public async Task AcceptIncomingCallAsync()
        {
            if (_session == null || string.IsNullOrEmpty(PeerMid))
            {
                SetState(ActiveCallState.Failed, "着信情報が無効です");
                return;
            }
            RequestWakeLock();
            try
            {
                LineCallRoute route = _incomingRoute;
                _incomingRoute = null;
                if (route == null)
                {
                    SetState(ActiveCallState.Connecting, "接続中…", "acquireCallRoute 送信中");
                    var signaling = new CallSignalingService(_session.Request);
                    route = await signaling.AcquireCallRouteAsync(PeerMid, CallSignalingService.CallTypeAudio).ConfigureAwait(false);
                }
                else
                {
                    SetState(ActiveCallState.Connecting, "接続中…", "Planet " + route.PrimaryHost + ":" + route.VoipUdpPort + " (着信)");
                }
                if (!route.IsPlanet)
                    throw new NotSupportedException("この着信は非 Planet 経路です（未対応）。");

                _transport = new PlanetAudioTransport(_session.Mid, CallSignalingService.BuildPlanetUserAgent(), AppendDiag);
                _transport.RemoteEnded += OnRemoteEnded;
                await _transport.ConnectAsync(route, incoming: true).ConfigureAwait(false);
                bool ready = await _transport.AnswerIncomingAsync(15000).ConfigureAwait(false);
                if (!ready) throw new InvalidOperationException("着信音声の確立に失敗しました。");

                await StartAudioPipelineAsync().ConfigureAwait(false);
                ConnectedAt = DateTimeOffset.UtcNow;
                string audioInfo = _audio != null ? _audio.FormatInfo : "";
                SetState(ActiveCallState.Connected, "通話中", "Planet 着信接続 OK (" + audioInfo + ")");
            }
            catch (Exception ex)
            {
                if (State != ActiveCallState.Ended)
                    SetState(ActiveCallState.Failed, "応答に失敗しました", ex.Message);
                await CleanupAsync().ConfigureAwait(false);
            }
        }

        private void RegisterVoipCall()
        {
            EndVoipCall();
            try
            {
                if (!Windows.Foundation.Metadata.ApiInformation.IsTypePresent("Windows.ApplicationModel.Calls.VoipCallCoordinator"))
                {
                    _voipStatus = "voip=NA";
                    return;
                }
                var coord = Windows.ApplicationModel.Calls.VoipCallCoordinator.GetDefault();
                if (coord == null) { _voipStatus = "voip=null"; return; }
                string name = string.IsNullOrWhiteSpace(PeerName) ? "LINE" : PeerName;
                var call = coord.RequestNewOutgoingCall(
                    PeerMid ?? "line",
                    name,
                    "LumINE Classic",
                    Windows.ApplicationModel.Calls.VoipPhoneCallMedia.Audio);
                if (call != null)
                {
                    call.EndRequested += OnSystemCallEndRequested;
                    call.NotifyCallActive();
                    _voipCall = call;
                    _voipStatus = "voip=OK";
                }
                else
                {
                    _voipStatus = "voip=empty";
                }
            }
            catch (Exception ex)
            {
                _voipStatus = "voipErr=" + ex.HResult.ToString("X8");
            }
        }

        private void OnSystemCallEndRequested(Windows.ApplicationModel.Calls.VoipPhoneCall sender, Windows.ApplicationModel.Calls.CallStateChangeEventArgs args)
        {
            _ = HangUpAsync();
        }

        private void EndVoipCall()
        {
            var c = _voipCall;
            _voipCall = null;
            if (c != null)
            {
                try { c.EndRequested -= OnSystemCallEndRequested; } catch { }
                try { c.NotifyCallEnded(); } catch { }
            }
        }

        private async Task StartAudioPipelineAsync()
        {
            // Register an active VoipPhoneCall so Windows 10 Mobile unlocks the Communications/Earpiece audio endpoint.
            RegisterVoipCall();
            _audio = new CallAudioEngine();
            _audio.IsMuted = IsMuted;
            _audio.EncodedFrameReady += pkt =>
            {
                var t = _transport;
                if (t != null) _ = t.SendAudioFrameAsync(pkt);
            };
            _transport.OpusFrameReceived += frame =>
            {
                var a = _audio;
                if (a != null) a.PushIncomingOpus(frame);
            };
            await _audio.StartAsync().ConfigureAwait(false);
        }

        public void ToggleMute()
        {
            IsMuted = !IsMuted;
            if (_audio != null) _audio.IsMuted = IsMuted;
            StateChanged?.Invoke();
        }

        public async Task HangUpAsync()
        {
            string finalDiag = State == ActiveCallState.Connected ? GetLiveDiagnostics() : DiagnosticsText;
            SetState(ActiveCallState.Ended, "音声通話を終了しました", finalDiag);
            await CleanupAsync().ConfigureAwait(false);
        }

        private void OnRemoteEnded(string reason)
        {
            string finalDiag = State == ActiveCallState.Connected ? GetLiveDiagnostics() : DiagnosticsText;
            SetState(ActiveCallState.Ended, reason, finalDiag);
            _ = CleanupAsync();
        }

        private async Task CleanupAsync()
        {
            var a = _audio;
            _audio = null;
            if (a != null)
            {
                try { a.Dispose(); } catch { }
            }
            var t = _transport;
            _transport = null;
            if (t != null)
            {
                try { t.RemoteEnded -= OnRemoteEnded; } catch { }
                try { await t.CloseAsync().ConfigureAwait(false); } catch { }
                try { t.Dispose(); } catch { }
            }
            EndVoipCall();
            ReleaseWakeLock();
        }

        private void RequestWakeLock()
        {
            RunOnUi(() =>
            {
                try
                {
                    if (_displayRequest == null) _displayRequest = new DisplayRequest();
                    _displayRequest.RequestActive();
                }
                catch { }
            });
        }

        private void ReleaseWakeLock()
        {
            RunOnUi(() =>
            {
                try
                {
                    if (_displayRequest != null)
                    {
                        _displayRequest.RequestRelease();
                        _displayRequest = null;
                    }
                }
                catch { }
            });
        }

        private void RunOnUi(Action action)
        {
            var d = _uiDispatcher;
            if (d == null || d.HasThreadAccess)
            {
                action();
                return;
            }
            try { _ = d.RunAsync(Windows.UI.Core.CoreDispatcherPriority.Normal, () => action()); }
            catch { }
        }
    }
}
