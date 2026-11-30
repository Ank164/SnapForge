using System;
using System.Collections.Concurrent;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.Runtime.InteropServices;
using System.Runtime.InteropServices.WindowsRuntime;
using System.Threading;
using System.Threading.Tasks;
using NAudio.CoreAudioApi;
using NAudio.Wave;
using NAudio.Wave.SampleProviders;
using Windows.Media.Core;
using Windows.Media.MediaProperties;
using Windows.Media.Transcoding;

namespace SnapForge
{
    /// <summary>
    /// Records a screen rectangle to H.264/AAC MP4 using Windows' built-in encoders
    /// (MediaStreamSource → MediaTranscoder). Video frames are grabbed with GDI on a timer thread;
    /// microphone and system audio come from WASAPI and are mixed against the same clock.
    /// </summary>
    public sealed class VideoRecorder
    {
        const int Rate = 48000;

        readonly System.Windows.Int32Rect _screen;
        readonly string _path;
        readonly int _fps;
        readonly bool _wantMic, _wantSys, _cursor;

        readonly BlockingCollection<(byte[] px, TimeSpan ts)> _video = new BlockingCollection<(byte[], TimeSpan)>(6);
        readonly BlockingCollection<(byte[] pcm, TimeSpan ts)> _audio = new BlockingCollection<(byte[], TimeSpan)>();
        readonly Stopwatch _clock = new Stopwatch();
        volatile bool _stopping, _paused;
        Thread _grabThread, _mixThread;
        Task _transcode;
        FileStream _file;
        Windows.Storage.Streams.IRandomAccessStream _ras;
        WasapiCapture _mic;
        WasapiLoopbackCapture _sys;
        MixingSampleProvider _mixer;
        long _audioFrames;
        int _framesWritten, _framesDropped, _requests;
        public static Action<string> Debug;
        /// <summary>Hardware H.264 encoders stall on some GPUs/drivers with this pipeline; the software encoder is reliable.</summary>
        public static bool HardwareEncoding = false;
        public static int MaxOutputWidth = 1920, MaxOutputHeight = 1080;

        /// <summary>The first recorded frame as a normal top-down image (for thumbnails).</summary>
        public System.Windows.Media.Imaging.BitmapSource FirstFrameImage()
        {
            if (FirstFrame == null) return null;
            int stride = Width * 4;
            var px = new byte[FirstFrame.Length];
            for (int y = 0; y < Height; y++) Buffer.BlockCopy(FirstFrame, (Height - 1 - y) * stride, px, y * stride, stride);
            for (int i = 3; i < px.Length; i += 4) px[i] = 255;
            var bmp = System.Windows.Media.Imaging.BitmapSource.Create(Width, Height, 96, 96, System.Windows.Media.PixelFormats.Bgra32, null, px, stride);
            bmp.Freeze();
            return bmp;
        }

        public VideoRecorder(System.Windows.Int32Rect screenRect, string path, int fps, bool mic, bool systemAudio, bool cursor)
        {
            // H.264 needs even dimensions.
            _screen = new System.Windows.Int32Rect(screenRect.X, screenRect.Y, screenRect.Width & ~1, screenRect.Height & ~1);
            _path = path;
            _fps = Math.Clamp(fps, 5, 60);
            _wantMic = mic;
            _wantSys = systemAudio;
            _cursor = cursor;
        }

        public string Path => _path;
        public TimeSpan Elapsed => _clock.Elapsed;
        public bool IsPaused => _paused;
        public bool HasAudio => _mixer != null;
        public bool HasMic => _mic != null;
        public bool HasSystemAudio => _sys != null;
        public int Width => _screen.Width;
        public int Height => _screen.Height;
        public byte[] FirstFrame { get; private set; }
        public string Warning { get; private set; }
        public int FramesWritten => _framesWritten;
        public int FramesDropped => _framesDropped;

        public async Task StartAsync()
        {
            if (_screen.Width < 32 || _screen.Height < 32) throw new InvalidOperationException("The recording area is too small.");
            SetupAudio();

            var vprops = VideoEncodingProperties.CreateUncompressed(MediaEncodingSubtypes.Bgra8, (uint)_screen.Width, (uint)_screen.Height);
            var vdesc = new VideoStreamDescriptor(vprops);
            MediaStreamSource mss = HasAudio
                ? new MediaStreamSource(vdesc, new AudioStreamDescriptor(AudioEncodingProperties.CreatePcm(Rate, 2, 16)))
                : new MediaStreamSource(vdesc);
            mss.BufferTime = TimeSpan.Zero;
            mss.CanSeek = false;
            mss.Starting += (s, a) => a.Request.SetActualStartPosition(TimeSpan.Zero);
            mss.SampleRequested += OnSampleRequested;
            mss.Closed += (s, a) => Debug?.Invoke($"MSS closed: {a.Request.Reason}");
            mss.Paused += (s, a) => Debug?.Invoke("MSS paused");

            // Encode at up to MaxOutput (1080p by default); the transcoder scales bigger areas down.
            double scale = Math.Min(1.0, Math.Min((double)MaxOutputWidth / _screen.Width, (double)MaxOutputHeight / _screen.Height));
            uint outW = (uint)((int)(_screen.Width * scale) & ~1), outH = (uint)((int)(_screen.Height * scale) & ~1);
            var profile = MediaEncodingProfile.CreateMp4(VideoEncodingQuality.HD1080p);
            profile.Video.Width = outW;
            profile.Video.Height = outH;
            profile.Video.FrameRate.Numerator = (uint)_fps;
            profile.Video.FrameRate.Denominator = 1;
            profile.Video.PixelAspectRatio.Numerator = 1;
            profile.Video.PixelAspectRatio.Denominator = 1;
            profile.Video.Bitrate = (uint)Math.Clamp(outW * outH * _fps * 0.12, 1_500_000, 25_000_000);
            profile.Audio = HasAudio ? AudioEncodingProperties.CreateAac(Rate, 2, 192000) : null;
            profile.Container.Subtype = "MPEG4";

            File.Create(_path).Dispose();
            var storageFile = await Windows.Storage.StorageFile.GetFileFromPathAsync(_path);
            _ras = await storageFile.OpenAsync(Windows.Storage.FileAccessMode.ReadWrite);
            var transcoder = new MediaTranscoder { HardwareAccelerationEnabled = HardwareEncoding };
            var prep = await transcoder.PrepareMediaStreamSourceTranscodeAsync(mss, _ras, profile);
            if (!prep.CanTranscode)
            {
                Cleanup();
                throw new InvalidOperationException("Windows can't encode this video: " + prep.FailureReason);
            }

            Native.timeBeginPeriod(1);
            _clock.Start();
            _sys?.StartRecording();
            _mic?.StartRecording();
            _grabThread = new Thread(GrabLoop) { IsBackground = true, Name = "SnapForge video grab", Priority = ThreadPriority.AboveNormal };
            _grabThread.Start();
            if (HasAudio)
            {
                _mixThread = new Thread(MixLoop) { IsBackground = true, Name = "SnapForge audio mix" };
                _mixThread.Start();
            }
            _transcode = prep.TranscodeAsync().AsTask();
        }

        public void Pause()
        {
            if (_paused) return;
            _paused = true;
            _clock.Stop();
        }

        public void Resume()
        {
            if (!_paused) return;
            _clock.Start();
            _paused = false;
        }

        public async Task StopAsync()
        {
            _stopping = true;
            if (_paused) { _clock.Start(); _paused = false; }
            await Task.Run(() =>
            {
                _grabThread?.Join(3000);
                _mixThread?.Join(3000);
            });
            try { _sys?.StopRecording(); } catch { }
            try { _mic?.StopRecording(); } catch { }
            Native.timeEndPeriod(1);
            try
            {
                if (_transcode != null)
                {
                    var done = await Task.WhenAny(_transcode, Task.Delay(TimeSpan.FromSeconds(60)));
                    if (done != _transcode) throw new TimeoutException("The video encoder did not finish in time.");
                    await _transcode;
                }
            }
            finally { Cleanup(); }
        }

        void Cleanup()
        {
            try { _ras?.Dispose(); } catch { }
            try { _file?.Dispose(); } catch { }
            try { _sys?.Dispose(); } catch { }
            try { _mic?.Dispose(); } catch { }
            _ras = null; _file = null;
        }

        // ------------------------------------------------------------------ encoder pull
        void OnSampleRequested(MediaStreamSource sender, MediaStreamSourceSampleRequestedEventArgs args)
        {
            var req = args.Request;
            int n = Interlocked.Increment(ref _requests);
            if (n <= 12) Debug?.Invoke($"request #{n} {(req.StreamDescriptor is VideoStreamDescriptor ? "video" : "audio")} thread={Environment.CurrentManagedThreadId} queued={_video.Count} t={_clock.Elapsed.TotalMilliseconds:0}");
            try
            {
                if (req.StreamDescriptor is VideoStreamDescriptor)
                {
                    if (_video.TryTake(out var f, Timeout.Infinite))
                    {
                        var sample = MediaStreamSample.CreateFromBuffer(f.px.AsBuffer(), f.ts);
                        sample.Duration = TimeSpan.FromSeconds(1.0 / _fps);
                        req.Sample = sample;
                        Interlocked.Increment(ref _framesWritten);
                    }
                    else req.Sample = null; // end of stream
                }
                else
                {
                    if (_audio.TryTake(out var a, Timeout.Infinite))
                    {
                        var sample = MediaStreamSample.CreateFromBuffer(a.pcm.AsBuffer(), a.ts);
                        sample.Duration = TimeSpan.FromSeconds(a.pcm.Length / 4.0 / Rate);
                        req.Sample = sample;
                    }
                    else req.Sample = null;
                }
            }
            catch (InvalidOperationException) { req.Sample = null; }
        }

        // ------------------------------------------------------------------ video
        void GrabLoop()
        {
            using var grabber = new ScreenGrabber(_screen, _cursor);
            double interval = 1.0 / _fps;
            double next = 0;
            TimeSpan last = TimeSpan.MinValue;
            try
            {
                while (true)
                {
                    bool stopping = _stopping;
                    if (_paused) { Thread.Sleep(15); continue; }
                    double t = _clock.Elapsed.TotalSeconds;
                    if (!stopping && FirstFrame != null && t < next)
                    {
                        Thread.Sleep(Math.Max(1, (int)((next - t) * 1000)));
                        continue;
                    }
                    var px = grabber.Grab();
                    var ts = _clock.Elapsed;
                    if (ts <= last) ts = last + TimeSpan.FromMilliseconds(1);
                    last = ts;
                    if (FirstFrame == null)
                    {
                        FirstFrame = px;
                        _video.Add((px, TimeSpan.Zero));
                        last = TimeSpan.Zero;
                    }
                    else if (!_video.TryAdd((px, ts))) Interlocked.Increment(ref _framesDropped); // encoder is behind: drop
                    if (stopping) break; // one last frame so the video lasts to the stop time
                    next += interval;
                    if (next < t) next = t + interval;
                }
            }
            finally { _video.CompleteAdding(); }
        }

        // ------------------------------------------------------------------ audio
        void SetupAudio()
        {
            var inputs = new List<ISampleProvider>();
            if (_wantSys)
            {
                try
                {
                    _sys = new WasapiLoopbackCapture();
                    inputs.Add(Hook(_sys, _sys.WaveFormat));
                }
                catch (Exception ex) { _sys = null; Warning += "System audio unavailable: " + ex.Message + " "; }
            }
            if (_wantMic)
            {
                try
                {
                    _mic = new WasapiCapture();
                    inputs.Add(Hook(_mic, _mic.WaveFormat));
                }
                catch (Exception ex) { _mic = null; Warning += "Microphone unavailable: " + ex.Message + " "; }
            }
            if (inputs.Count == 0) return;
            _mixer = new MixingSampleProvider(WaveFormat.CreateIeeeFloatWaveFormat(Rate, 2)) { ReadFully = true };
            foreach (var i in inputs) _mixer.AddMixerInput(i);
        }

        ISampleProvider Hook(IWaveIn capture, WaveFormat fmt)
        {
            var buf = new BufferedWaveProvider(fmt) { DiscardOnBufferOverflow = true, BufferDuration = TimeSpan.FromSeconds(3), ReadFully = true };
            capture.DataAvailable += (s, e) => { if (!_paused && !_stopping) buf.AddSamples(e.Buffer, 0, e.BytesRecorded); };
            ISampleProvider sp = buf.ToSampleProvider();
            if (sp.WaveFormat.Channels == 1) sp = new MonoToStereoSampleProvider(sp);
            else if (sp.WaveFormat.Channels > 2) sp = new MultiplexingSampleProvider(new[] { sp }, 2);
            if (sp.WaveFormat.SampleRate != Rate) sp = new WdlResamplingSampleProvider(sp, Rate);
            return sp;
        }

        void MixLoop()
        {
            const double lag = 0.15; // let device buffers arrive before we mix them
            var fbuf = new float[Rate * 2];
            try
            {
                while (true)
                {
                    bool stopping = _stopping;
                    if (!stopping) Thread.Sleep(20);
                    double elapsed = _clock.Elapsed.TotalSeconds - (stopping ? 0 : lag);
                    long need = (long)(elapsed * Rate) - _audioFrames;
                    while (need > 0)
                    {
                        int frames = (int)Math.Min(need, Rate / 2);
                        int n = _mixer.Read(fbuf, 0, frames * 2);
                        if (n <= 0) break;
                        var pcm = new byte[n * 2];
                        for (int i = 0; i < n; i++)
                        {
                            short v = (short)Math.Clamp((int)(fbuf[i] * 32767f), short.MinValue, short.MaxValue);
                            pcm[i * 2] = (byte)v;
                            pcm[i * 2 + 1] = (byte)(v >> 8);
                        }
                        _audio.Add((pcm, TimeSpan.FromSeconds(_audioFrames / (double)Rate)));
                        _audioFrames += n / 2;
                        need -= n / 2;
                    }
                    if (stopping) break;
                }
            }
            finally { _audio.CompleteAdding(); }
        }
    }

    /// <summary>Reusable GDI grabber for one screen rectangle (Bgra32 bytes, bottom-up for Media Foundation).</summary>
    sealed class ScreenGrabber : IDisposable
    {
        readonly System.Windows.Int32Rect _r;
        readonly bool _cursor;
        readonly System.Drawing.Bitmap _bmp;
        readonly System.Drawing.Graphics _g;

        public ScreenGrabber(System.Windows.Int32Rect r, bool cursor)
        {
            _r = r;
            _cursor = cursor;
            _bmp = new System.Drawing.Bitmap(r.Width, r.Height, System.Drawing.Imaging.PixelFormat.Format32bppRgb);
            _g = System.Drawing.Graphics.FromImage(_bmp);
        }

        public byte[] Grab()
        {
            try
            {
                _g.CopyFromScreen(_r.X, _r.Y, 0, 0, new System.Drawing.Size(_r.Width, _r.Height), System.Drawing.CopyPixelOperation.SourceCopy);
                if (_cursor) ScreenCapture.DrawCursor(_g, _r);
            }
            catch (System.ComponentModel.Win32Exception) { /* secure desktop / UAC prompt: keep last image */ }
            var data = _bmp.LockBits(new System.Drawing.Rectangle(0, 0, _r.Width, _r.Height),
                System.Drawing.Imaging.ImageLockMode.ReadOnly, System.Drawing.Imaging.PixelFormat.Format32bppRgb);
            try
            {
                // Media Foundation reads uncompressed RGB bottom-up, so store the rows flipped.
                int stride = _r.Width * 4;
                var px = new byte[stride * _r.Height];
                for (int y = 0; y < _r.Height; y++) Marshal.Copy(data.Scan0 + y * data.Stride, px, (_r.Height - 1 - y) * stride, stride);
                return px;
            }
            finally { _bmp.UnlockBits(data); }
        }

        public void Dispose()
        {
            _g.Dispose();
            _bmp.Dispose();
        }
    }
}
