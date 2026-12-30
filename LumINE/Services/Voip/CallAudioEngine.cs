using System;
using System.Collections.Generic;
using System.Runtime.InteropServices;
using System.Threading.Tasks;
using Concentus.Enums;
using Concentus.Structs;
using Windows.Foundation;
using Windows.Media;
using Windows.Media.Audio;
using Windows.Media.Capture;
using Windows.Media.Devices;
using Windows.Media.MediaProperties;
using Windows.Media.Render;

namespace LumINE.Services.Voip
{
    [ComImport]
    [Guid("5B0D3235-4DBA-4D44-865E-8F1D0E4FD04D")]
    [InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
    internal unsafe interface IMemoryBufferByteAccess
    {
        void GetBuffer(out byte* buffer, out uint capacity);
    }

    /// <summary>
    /// Full-duplex 48 kHz mono Opus voice engine using UWP AudioGraph + Concentus (pure C#).
    /// Handles 20 ms (960-sample) framing, basic resampling when device rate != 48 kHz, and mute.
    /// </summary>
    public sealed class CallAudioEngine : IDisposable
    {
        public const int SampleRate = 48000;
        public const int FrameSamples = 960; // 20 ms @ 48 kHz

        private AudioGraph _graph;
        private AudioDeviceInputNode _micNode;
        private AudioFrameOutputNode _captureNode;
        private AudioFrameInputNode _renderInputNode;
        private AudioDeviceOutputNode _speakerNode;
        private OpusEncoder _encoder;
        private OpusDecoder _decoder;

        private readonly object _capLock = new object();
        private readonly float[] _capBuf = new float[FrameSamples * 4];
        private int _capLen;
        private readonly short[] _encPcm = new short[FrameSamples];
        private readonly byte[] _encOut = new byte[1276];

        private readonly object _playLock = new object();
        private readonly Queue<float> _playQueue = new Queue<float>(FrameSamples * 16);
        private readonly short[] _decPcm = new short[FrameSamples * 2];

        private int _graphRate = SampleRate;
        private int _graphChannels = 1;
        private volatile bool _muted;
        private volatile bool _running;

        public string FormatInfo { get; private set; } = "";
        public int MicFrames { get; private set; }
        public int MicEncoded { get; private set; }
        public float MicPeak { get; private set; }
        public string MicErr { get; private set; } = "";

        public event Action<byte[]> EncodedFrameReady;

        public bool IsMuted
        {
            get { return _muted; }
            set { _muted = value; }
        }

        public async Task StartAsync()
        {
            if (_running) return;
            _encoder = OpusEncoder.Create(SampleRate, 1, OpusApplication.OPUS_APPLICATION_VOIP);
            _encoder.Bitrate = 24000;
            _encoder.Complexity = 5;
            _encoder.UseDTX = false;
            _encoder.UseVBR = true;
            _decoder = OpusDecoder.Create(SampleRate, 1);

            // Try Communications first (earpiece with voipCall), then fall back to Media / Other / device enumeration.
            string chosenCategory = "";
            string lastErr = "";
            AudioRenderCategory[] cats = new[] { AudioRenderCategory.Communications, AudioRenderCategory.Media, AudioRenderCategory.Other };
            AudioProcessing[] procs = new[] { AudioProcessing.Default, AudioProcessing.Raw };
            foreach (var cat in cats)
            {
                foreach (var proc in procs)
                {
                    if (await TryInitGraphAndOutputAsync(cat, proc, null).ConfigureAwait(false))
                    {
                        chosenCategory = cat + "/" + proc;
                        break;
                    }
                    lastErr = _lastInitErr;
                    if (cat == AudioRenderCategory.Other) break;
                }
                if (_graph != null) break;
            }
            if (_graph == null)
            {
                try
                {
                    var devices = await Windows.Devices.Enumeration.DeviceInformation.FindAllAsync(MediaDevice.GetAudioRenderSelector()).AsTask().ConfigureAwait(false);
                    foreach (var dev in devices)
                    {
                        if (await TryInitGraphAndOutputAsync(AudioRenderCategory.Media, AudioProcessing.Default, dev).ConfigureAwait(false))
                        {
                            chosenCategory = "Media/Dev:" + dev.Name;
                            break;
                        }
                        lastErr = _lastInitErr;
                    }
                }
                catch (Exception ex) { lastErr = ex.Message; }
            }
            if (_graph == null || _speakerNode == null)
                throw new InvalidOperationException("AudioGraph 初期化失敗: " + lastErr);

            string subtype = "";
            if (_graph.EncodingProperties != null)
            {
                _graphRate = _graph.EncodingProperties.SampleRate > 0 ? (int)_graph.EncodingProperties.SampleRate : SampleRate;
                _graphChannels = Math.Max(1, (int)_graph.EncodingProperties.ChannelCount);
                subtype = _graph.EncodingProperties.Subtype ?? "";
            }

            _renderInputNode = _graph.CreateFrameInputNode();
            _renderInputNode.AddOutgoingConnection(_speakerNode);
            _renderInputNode.QuantumStarted += OnRenderQuantumStarted;

            MediaCategory[] micCats = chosenCategory.StartsWith("Communications", StringComparison.Ordinal)
                ? new[] { MediaCategory.Communications, MediaCategory.Speech, MediaCategory.Media, MediaCategory.Other }
                : new[] { MediaCategory.Other, MediaCategory.Media, MediaCategory.Speech, MediaCategory.Communications };
            string micStatus = "NoMic";
            foreach (var mc in micCats)
            {
                var micResult = await _graph.CreateDeviceInputNodeAsync(mc).AsTask().ConfigureAwait(false);
                if (micResult.Status == AudioDeviceNodeCreationStatus.Success)
                {
                    _micNode = micResult.DeviceInputNode;
                    _captureNode = _graph.CreateFrameOutputNode();
                    _micNode.AddOutgoingConnection(_captureNode);
                    micStatus = "OK(" + mc + ")";
                    break;
                }
                micStatus = micResult.Status.ToString();
            }

            FormatInfo = chosenCategory + " " + _graphRate + "Hz/" + _graphChannels + "ch " + subtype + " mic=" + micStatus;
            _graph.QuantumProcessed += OnQuantumProcessed;
            _graph.Start();
            _running = true;
        }

        private string _lastInitErr = "";

        private async Task<bool> TryInitGraphAndOutputAsync(AudioRenderCategory cat, AudioProcessing proc, Windows.Devices.Enumeration.DeviceInformation dev)
        {
            AudioGraph g = null;
            try
            {
                var settings = new AudioGraphSettings(cat)
                {
                    DesiredRenderDeviceAudioProcessing = proc
                };
                if (dev != null) settings.PrimaryRenderDevice = dev;
                var graphResult = await AudioGraph.CreateAsync(settings).AsTask().ConfigureAwait(false);
                if (graphResult.Status != AudioGraphCreationStatus.Success)
                {
                    _lastInitErr = cat + " graph=" + graphResult.Status;
                    return false;
                }
                g = graphResult.Graph;
                var outResult = await g.CreateDeviceOutputNodeAsync().AsTask().ConfigureAwait(false);
                if (outResult.Status != AudioDeviceNodeCreationStatus.Success)
                {
                    _lastInitErr = cat + " out=" + outResult.Status;
                    try { g.Dispose(); } catch { }
                    return false;
                }
                _graph = g;
                _speakerNode = outResult.DeviceOutputNode;
                return true;
            }
            catch (Exception ex)
            {
                _lastInitErr = cat + " ex=" + ex.Message;
                if (g != null) { try { g.Dispose(); } catch { } }
                return false;
            }
        }

        public void PushIncomingOpus(byte[] opusFrame)
        {
            if (!_running || _decoder == null || opusFrame == null || opusFrame.Length == 0)
                return;
            try
            {
                int decoded = _decoder.Decode(opusFrame, 0, opusFrame.Length, _decPcm, 0, FrameSamples, false);
                if (decoded <= 0) return;
                lock (_playLock)
                {
                    // Cap jitter buffer at ~240 ms so latency stays low
                    while (_playQueue.Count > FrameSamples * 12)
                        _playQueue.Dequeue();
                    for (int i = 0; i < decoded; i++)
                        _playQueue.Enqueue(_decPcm[i] / 32768f);
                }
            }
            catch { }
        }

        private void OnQuantumProcessed(AudioGraph sender, object args)
        {
            if (!_running || _captureNode == null || _encoder == null) return;
            try
            {
                using (AudioFrame frame = _captureNode.GetFrame())
                {
                    if (frame == null) return;
                    ProcessCapturedFrame(frame);
                }
            }
            catch (Exception ex) { MicErr = ex.GetType().Name; }
        }

        private unsafe void ProcessCapturedFrame(AudioFrame frame)
        {
            using (AudioBuffer buf = frame.LockBuffer(AudioBufferAccessMode.Read))
            using (IMemoryBufferReference refBuf = buf.CreateReference())
            {
                byte* data;
                uint cap;
                ((IMemoryBufferByteAccess)refBuf).GetBuffer(out data, out cap);
                int floatCount = (int)(buf.Length / sizeof(float));
                if (floatCount <= 0) return;
                MicFrames++;
                float* samples = (float*)data;
                int ch = _graphChannels;
                int monoFrames = floatCount / ch;

                // Simple linear resample to 48 kHz if device native rate differs
                double ratio = (double)_graphRate / SampleRate;
                int outCount = Math.Abs(ratio - 1.0) < 0.01 ? monoFrames : (int)(monoFrames / ratio);
                if (outCount <= 0) return;

                lock (_capLock)
                {
                    for (int i = 0; i < outCount; i++)
                    {
                        float s;
                        if (_muted) s = 0f;
                        else
                        {
                            int srcIdx = Math.Min(monoFrames - 1, (int)(i * ratio));
                            float sum = 0f;
                            for (int c = 0; c < ch; c++) sum += samples[srcIdx * ch + c];
                            s = sum / ch;
                            float a = s < 0f ? -s : s;
                            if (a > MicPeak) MicPeak = a;
                        }
                        if (_capLen < _capBuf.Length) _capBuf[_capLen++] = s;
                    }

                    while (_capLen >= FrameSamples)
                    {
                        for (int i = 0; i < FrameSamples; i++)
                        {
                            float v = _capBuf[i];
                            if (v > 1f) v = 1f;
                            else if (v < -1f) v = -1f;
                            _encPcm[i] = (short)(v * 32767f);
                        }
                        int rem = _capLen - FrameSamples;
                        if (rem > 0) Array.Copy(_capBuf, FrameSamples, _capBuf, 0, rem);
                        _capLen = rem;

                        int encLen = _encoder.Encode(_encPcm, 0, FrameSamples, _encOut, 0, _encOut.Length);
                        if (encLen > 0)
                        {
                            MicEncoded++;
                            byte[] pkt = new byte[encLen];
                            Buffer.BlockCopy(_encOut, 0, pkt, 0, encLen);
                            EncodedFrameReady?.Invoke(pkt);
                        }
                    }
                }
            }
        }

        private void OnRenderQuantumStarted(AudioFrameInputNode sender, FrameInputNodeQuantumStartedEventArgs args)
        {
            if (!_running) return;
            int neededMono48 = (int)Math.Ceiling(args.RequiredSamples * ((double)SampleRate / _graphRate));
            if (neededMono48 <= 0 || args.RequiredSamples <= 0) return;
            try
            {
                AudioFrame frame = GenerateRenderFrame(args.RequiredSamples, neededMono48);
                sender.AddFrame(frame);
            }
            catch { }
        }

        private unsafe AudioFrame GenerateRenderFrame(int requiredSamples, int mono48Count)
        {
            int ch = _graphChannels;
            uint byteLen = (uint)(requiredSamples * ch * sizeof(float));
            var frame = new AudioFrame(byteLen);
            float[] src = new float[mono48Count];
            lock (_playLock)
            {
                for (int i = 0; i < mono48Count; i++)
                    src[i] = _playQueue.Count > 0 ? _playQueue.Dequeue() : 0f;
            }
            using (AudioBuffer buf = frame.LockBuffer(AudioBufferAccessMode.Write))
            using (IMemoryBufferReference refBuf = buf.CreateReference())
            {
                byte* data;
                uint cap;
                ((IMemoryBufferByteAccess)refBuf).GetBuffer(out data, out cap);
                float* dst = (float*)data;
                double ratio = (double)mono48Count / requiredSamples;
                for (int i = 0; i < requiredSamples; i++)
                {
                    int si = Math.Min(mono48Count - 1, (int)(i * ratio));
                    float s = src[si];
                    for (int c = 0; c < ch; c++) dst[i * ch + c] = s;
                }
            }
            return frame;
        }

        public void Stop()
        {
            _running = false;
            var g = _graph;
            _graph = null;
            if (g != null)
            {
                try { g.QuantumProcessed -= OnQuantumProcessed; } catch { }
                try { g.Stop(); } catch { }
                try { g.Dispose(); } catch { }
            }
            _micNode = null;
            _captureNode = null;
            _renderInputNode = null;
            _speakerNode = null;
            _encoder = null;
            _decoder = null;
            lock (_playLock) { _playQueue.Clear(); }
            lock (_capLock) { _capLen = 0; }
        }

        public void Dispose()
        {
            Stop();
        }
    }
}
