using System;
using NAudio.Dsp;
using NAudio.Wave;

namespace FanPilot.Lighting
{
    /// <summary>
    /// Listens to whatever the PC is playing (WASAPI loopback, nothing is recorded or stored) and
    /// turns it into 16 log-spaced spectrum bands, an overall level, a bass level and beat detection.
    /// Only runs while an effect needs it.
    /// </summary>
    internal sealed class AudioAnalyzer
    {
        private const int FftSize = 2048, FftM = 11;
        private readonly object _gate = new object();
        private WasapiLoopbackCapture _capture;
        private readonly float[] _ring = new float[FftSize];
        private int _ringPos;
        private int _sampleRate = 48000;
        private readonly float[] _bands = new float[16];
        private readonly float[] _bandPeak = new float[16];
        private float _level, _levelPeak = 0.05f, _bass, _bassAvg;
        private double _lastBeat;
        private DateTime _retryAfter = DateTime.MinValue;

        public bool Running { get { return _capture != null; } }

        public void Start()
        {
            if (_capture != null || DateTime.UtcNow < _retryAfter) return;
            try
            {
                _capture = new WasapiLoopbackCapture();
                _sampleRate = _capture.WaveFormat.SampleRate;
                _capture.DataAvailable += OnData;
                _capture.RecordingStopped += (s, e) =>
                {
                    if (e.Exception != null) Log.Write("Audio capture stopped: " + e.Exception.Message);
                    // default output device changed or was unplugged: restart shortly
                    lock (_gate) { DisposeCapture(); _retryAfter = DateTime.UtcNow.AddSeconds(2); }
                };
                _capture.StartRecording();
            }
            catch (Exception ex)
            {
                Log.Write("Audio capture unavailable: " + ex.Message);
                DisposeCapture();
                _retryAfter = DateTime.UtcNow.AddSeconds(15);
            }
        }

        public void Stop()
        {
            if (_capture == null) return;
            try { _capture.StopRecording(); } catch { }
            lock (_gate) DisposeCapture();
            Array.Clear(_bands, 0, _bands.Length);
            _level = _bass = 0f;
        }

        private void DisposeCapture()
        {
            if (_capture == null) return;
            try { _capture.DataAvailable -= OnData; _capture.Dispose(); } catch { }
            _capture = null;
        }

        private void OnData(object sender, WaveInEventArgs e)
        {
            WaveFormat fmt = ((WasapiLoopbackCapture)sender).WaveFormat;
            int channels = Math.Max(1, fmt.Channels);
            lock (_gate)
            {
                if (fmt.Encoding == WaveFormatEncoding.IeeeFloat && fmt.BitsPerSample == 32)
                {
                    int frames = e.BytesRecorded / (4 * channels);
                    for (int i = 0; i < frames; i++)
                    {
                        float sum = 0f;
                        for (int c = 0; c < channels; c++) sum += BitConverter.ToSingle(e.Buffer, (i * channels + c) * 4);
                        Push(sum / channels);
                    }
                }
                else if (fmt.BitsPerSample == 16)
                {
                    int frames = e.BytesRecorded / (2 * channels);
                    for (int i = 0; i < frames; i++)
                    {
                        float sum = 0f;
                        for (int c = 0; c < channels; c++) sum += BitConverter.ToInt16(e.Buffer, (i * channels + c) * 2) / 32768f;
                        Push(sum / channels);
                    }
                }
            }
        }

        private void Push(float v)
        {
            _ring[_ringPos] = v;
            _ringPos = (_ringPos + 1) % FftSize;
        }

        /// <summary>Analyzes the latest audio and writes the results into the frame.</summary>
        public void Fill(EffectFrame f)
        {
            if (_capture == null) return;
            var data = new Complex[FftSize];
            double rms = 0;
            lock (_gate)
            {
                for (int i = 0; i < FftSize; i++)
                {
                    float s = _ring[(_ringPos + i) % FftSize];
                    rms += s * s;
                    double w = 0.5 * (1 - Math.Cos(2 * Math.PI * i / (FftSize - 1))); // Hann window
                    data[i].X = (float)(s * w);
                    data[i].Y = 0;
                }
            }
            FastFourierTransform.FFT(true, FftM, data);

            // 16 log-spaced bands from 40 Hz to 16 kHz
            double binHz = _sampleRate / (double)FftSize;
            for (int b = 0; b < _bands.Length; b++)
            {
                double lo = 40 * Math.Pow(400, b / 16.0), hi = 40 * Math.Pow(400, (b + 1) / 16.0);
                int i0 = Math.Max(1, (int)(lo / binHz)), i1 = Math.Min(FftSize / 2 - 1, Math.Max(i0, (int)(hi / binHz)));
                double sum = 0;
                for (int i = i0; i <= i1; i++) sum += Math.Sqrt(data[i].X * data[i].X + data[i].Y * data[i].Y);
                float mag = (float)(sum / (i1 - i0 + 1));
                // auto gain per band: compare against a slowly decaying peak
                _bandPeak[b] = Math.Max(mag, _bandPeak[b] * (float)Math.Pow(0.6, f.Dt) + 1e-6f);
                float v = (float)Math.Sqrt(mag / Math.Max(_bandPeak[b], 0.002f));
                _bands[b] = v > _bands[b] ? v : _bands[b] + (v - _bands[b]) * Math.Min(1f, f.Dt * 10);
            }

            float lvl = (float)Math.Sqrt(rms / FftSize);
            _levelPeak = Math.Max(lvl, _levelPeak * (float)Math.Pow(0.7, f.Dt) + 1e-5f);
            float level = Math.Min(1f, lvl / Math.Max(_levelPeak, 0.01f));
            _level += (level - _level) * Math.Min(1f, f.Dt * 12);

            float bass = (_bands[0] + _bands[1] + _bands[2] + _bands[3]) / 4f;
            _bass += (bass - _bass) * Math.Min(1f, f.Dt * 15);
            _bassAvg += (_bass - _bassAvg) * Math.Min(1f, f.Dt * 1.5f);
            bool beat = _bass > 0.45f && _bass > _bassAvg * 1.35f && f.Time - _lastBeat > 0.22;
            if (beat) _lastBeat = f.Time;

            Array.Copy(_bands, f.AudioBands, Math.Min(_bands.Length, f.AudioBands.Length));
            f.AudioLevel = rms < 1e-8 ? 0f : _level;
            f.AudioBass = rms < 1e-8 ? 0f : _bass;
            f.AudioBeat = beat && rms > 1e-8;
        }
    }
}
