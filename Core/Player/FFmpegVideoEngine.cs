using System.Diagnostics;
using System.Threading;
using FFmpeg.AutoGen;
using NAudio.Wave;
using Player.Core;

namespace Player.Core.Player;

/// <summary>
/// 一帧已转 BGRA（与 Avalonia Bgra8888 字节序一致）的视频画面。
/// </summary>
public sealed class VideoFrame
{
    /// <summary>BGRA 像素字节（宽×高×4）。</summary>
    public byte[] Bgra { get; init; } = Array.Empty<byte>();
    /// <summary>画面宽（像素）。</summary>
    public int Width { get; init; }
    /// <summary>画面高（像素）。</summary>
    public int Height { get; init; }
    /// <summary>该帧在媒体内的时间戳（秒）。</summary>
    public double Seconds { get; init; }
}

/// <summary>
/// FFmpeg 视频播放引擎：解封装 → 视频流解码 → swscale 转 BGRA 上屏；
/// 音频流解码 → swr 重采样 S16 立体声 → NAudio 波形输出。
/// 纯 FFmpeg 实现，无外部原生播放器依赖；对外通过事件把画面帧、播放状态、进度、错误交给 UI 层。
/// </summary>
public sealed unsafe class FFmpegVideoEngine : IDisposable
{
    // ---------- FFmpeg 句柄 ----------
    private AVFormatContext* _fmt;
    private AVCodecContext* _vCtx;
    private AVCodecContext* _aCtx;
    private SwsContext* _sws;
    private SwrContext* _swr;
    private AVPacket* _pkt;
    private AVFrame* _frame;
    private AVFrame* _swFrame;
    private AVBufferRef* _hwDevice;

    private int _vIdx = -1;
    private int _aIdx = -1;
    private string _source = "";

    // 视频流参数
    private int _srcW, _srcH;
    private AVRational _vTimeBase;
    private double _frameInterval = 1.0 / 30.0;

    // 音频流参数
    private int _audioRate = 44100;
    private int _audioChannels = 2;
    private bool _hasAudio;
    private int _audioBytesPerSec;

    // ---------- 解码缓冲队列 ----------
    private readonly object _vLock = new();
    private readonly Queue<VideoFrame> _vQueue = new();
    private const int MaxVideoFrames = 3;

    private readonly object _audioLock = new();
    private readonly Queue<byte[]> _audioQueue = new();
    private int _audioHeadPos;

    // ---------- NAudio 输出 ----------
    private IWavePlayer? _output;
    private VideoAudioProvider? _audioProvider;
    private VolumeWaveProvider? _volProvider;

    // ---------- 线程与状态 ----------
    private CancellationTokenSource? _cts;
    private Task? _demuxTask;
    private readonly object _commandLock = new();
    private volatile bool _playing;
    private volatile bool _stopped;

    private readonly Stopwatch _stopwatch = new();
    private double _seekBaseSec;

    // 渲染节奏定时器（30Hz 取应显示帧）
    private Timer? _renderTimer;
    private double _lastShownSeconds = double.NaN;

    private int _volume = 80;
    private double _lengthSec;

    // ---------- UI 广播事件 ----------
    /// <summary>一帧可上屏画面（后台线程触发，UI 自行切线程）。</summary>
    public event Action<VideoFrame>? FrameReady;
    /// <summary>播放/暂停状态变化。</summary>
    public event Action<bool>? PlayingStateChanged;
    /// <summary>进度变化（当前位置 / 总时长）。</summary>
    public event Action<TimeSpan, TimeSpan>? PositionChanged;
    /// <summary>出错提示。</summary>
    public event Action<string>? ErrorOccurred;
    /// <summary>媒体自然播完。</summary>
    public event Action? EndReached;

    /// <summary>是否含音频轨。</summary>
    public bool HasAudio => _hasAudio;
    /// <summary>当前是否正在播放。</summary>
    public bool IsPlaying => _playing;
    /// <summary>当前音量（0-100）。</summary>
    public int Volume => _volume;
    /// <summary>媒体总时长。</summary>
    public TimeSpan Length => TimeSpan.FromSeconds(Math.Max(0, _lengthSec));

    /// <summary>当前播放位置（秒）。</summary>
    public double CurrentSeconds => ClockSeconds();

    /// <summary>是否尝试硬件加速解码（默认 false；设备初始化或解码失败自动回退软解）。</summary>
    public bool EnableHardwareAccel { get; set; }

    /// <summary>硬件加速后端：自动选择 / DXVA2 / D3D11 / NVIDIA CUDA（默认自动选择）。</summary>
    public string HwBackend { get; set; } = "自动选择";

    /// <summary>输出波形设备序号（-1 = 系统默认）。</summary>
    public int OutputDevice { get; set; } = -1;

    static FFmpegVideoEngine()
    {
        // 绑定在首帧解码前定位 exe 旁原生库
        ffmpeg.RootPath = Paths.BaseDir;
    }

    /// <summary>打开媒体（本地路径或在线网址）并启动解码线程。</summary>
    public void Open(string source)
    {
        lock (_commandLock)
        {
            _source = source;
            AVFormatContext* fmt = null;
            int rc = ffmpeg.avformat_open_input(&fmt, source, null, null);
            if (rc < 0) throw new InvalidOperationException($"打开媒体失败（{rc}）");
            _fmt = fmt;

            rc = ffmpeg.avformat_find_stream_info(_fmt, null);
            if (rc < 0) throw new InvalidOperationException("读取媒体信息失败");

            _vIdx = ffmpeg.av_find_best_stream(_fmt, AVMediaType.AVMEDIA_TYPE_VIDEO, -1, -1, null, 0);
            _aIdx = ffmpeg.av_find_best_stream(_fmt, AVMediaType.AVMEDIA_TYPE_AUDIO, -1, -1, null, 0);

            if (_vIdx < 0) throw new InvalidOperationException("未找到视频流");
            OpenVideoStream();
            if (_aIdx >= 0) OpenAudioStream();

            long durUs = _fmt->duration;
            _lengthSec = durUs > 0 ? durUs / 1_000_000.0 : 0;

            _pkt = ffmpeg.av_packet_alloc();
            _frame = ffmpeg.av_frame_alloc();
            _swFrame = ffmpeg.av_frame_alloc();

            _cts = new CancellationTokenSource();
            _demuxTask = Task.Run(() => DemuxLoop(_cts.Token));

            _renderTimer = new Timer(_ => OnRenderTick(), null, 33, 33);
        }
    }

    // ---------- 流打开 ----------

    private void OpenVideoStream()
    {
        var par = _fmt->streams[_vIdx]->codecpar;
        _srcW = par->width;
        _srcH = par->height;
        _vTimeBase = _fmt->streams[_vIdx]->time_base;
        if (_vTimeBase.den > 0 && _vTimeBase.num > 0)
            _frameInterval = (double)_vTimeBase.num / _vTimeBase.den;

        var codec = ffmpeg.avcodec_find_decoder(par->codec_id);
        if (codec == null) throw new InvalidOperationException("无对应视频解码器");
        _vCtx = ffmpeg.avcodec_alloc_context3(codec);
        ffmpeg.avcodec_parameters_to_context(_vCtx, par);

        // 硬件加速：开关开启时依次尝试 D3D11VA / DXVA2 / QSV；任一设备可用即绑定，全部失败则保持纯软解
        if (EnableHardwareAccel && TryInitHwDevice())
        {
            _vCtx->hw_device_ctx = ffmpeg.av_buffer_ref(_hwDevice);
        }

        int rc = ffmpeg.avcodec_open2(_vCtx, codec, null);
        if (rc < 0) throw new InvalidOperationException("视频解码器打开失败");

        _sws = ffmpeg.sws_getContext(
            _srcW, _srcH, (AVPixelFormat)par->format,
            _srcW, _srcH, AVPixelFormat.AV_PIX_FMT_BGRA,
            (int)SwsFlags.SWS_BILINEAR, null, null, null);
    }

    /// <summary>按所选后端创建硬件加速设备上下文；成功返回 true 并持有 _hwDevice，全部失败返回 false。</summary>
    private bool TryInitHwDevice()
    {
        var types = HwBackend switch
        {
            "DXVA2" => new[] { AVHWDeviceType.AV_HWDEVICE_TYPE_DXVA2 },
            "D3D11" => new[] { AVHWDeviceType.AV_HWDEVICE_TYPE_D3D11VA },
            "NVIDIA CUDA" => new[] { AVHWDeviceType.AV_HWDEVICE_TYPE_CUDA },
            _ => new[]
            {
                AVHWDeviceType.AV_HWDEVICE_TYPE_D3D11VA,
                AVHWDeviceType.AV_HWDEVICE_TYPE_DXVA2,
                AVHWDeviceType.AV_HWDEVICE_TYPE_QSV,
            },
        };
        foreach (var type in types)
        {
            AVBufferRef* dev = null;
            int rc = ffmpeg.av_hwdevice_ctx_create(&dev, type, null, null, 0);
            if (rc >= 0) { _hwDevice = dev; return true; }
        }
        return false;
    }

    private void OpenAudioStream()
    {
        var par = _fmt->streams[_aIdx]->codecpar;
        _audioRate = par->sample_rate > 0 ? par->sample_rate : 44100;
        _audioChannels = par->ch_layout.nb_channels > 0 ? par->ch_layout.nb_channels : 2;
        _hasAudio = true;
        _audioBytesPerSec = _audioRate * _audioChannels * 2;

        var codec = ffmpeg.avcodec_find_decoder(par->codec_id);
        if (codec == null) { _hasAudio = false; return; }
        _aCtx = ffmpeg.avcodec_alloc_context3(codec);
        ffmpeg.avcodec_parameters_to_context(_aCtx, par);
        int rc = ffmpeg.avcodec_open2(_aCtx, codec, null);
        if (rc < 0) { _hasAudio = false; _aCtx = null; return; }

        AVChannelLayout outLayout;
        outLayout.order = AVChannelOrder.AV_CHANNEL_ORDER_NATIVE;
        outLayout.nb_channels = 2;
        outLayout.u.mask = ffmpeg.AV_CH_LAYOUT_STEREO;
        outLayout.opaque = null;

        SwrContext* swr = null;
        rc = ffmpeg.swr_alloc_set_opts2(
            &swr,
            &outLayout, AVSampleFormat.AV_SAMPLE_FMT_S16, _audioRate,
            &par->ch_layout, (AVSampleFormat)par->format, par->sample_rate,
            0, null);
        if (rc < 0) { _hasAudio = false; _aCtx = null; return; }
        ffmpeg.swr_init(swr);
        _swr = swr;
    }

    // ---------- 解封装 / 解码线程 ----------

    private void DemuxLoop(CancellationToken ct)
    {
        try
        {
            while (!ct.IsCancellationRequested && !_stopped)
            {
                // 队列背压：满了短暂等待，避免缓冲无限增长
                if (VideoQueueCount >= MaxVideoFrames && AudioQueueCount > 4)
                {
                    Thread.Sleep(10);
                    continue;
                }

                int rc = ffmpeg.av_read_frame(_fmt, _pkt);
                if (rc < 0)
                {
                    DrainToEnd();
                    break;
                }

                if (_pkt->stream_index == _vIdx)
                {
                    DecodeVideoPacket();
                }
                else if (_pkt->stream_index == _aIdx && _aCtx != null)
                {
                    DecodeAudioPacket();
                }
                ffmpeg.av_packet_unref(_pkt);
            }
        }
        catch (Exception ex)
        {
            ErrorOccurred?.Invoke("视频解码异常：" + ex.Message);
        }
    }

    private void DecodeVideoPacket()
    {
        ffmpeg.avcodec_send_packet(_vCtx, _pkt);
        while (ffmpeg.avcodec_receive_frame(_vCtx, _frame) >= 0)
        {
            double sec = FrameSeconds(_frame->pts);
            if (_sws == null || _frame->width <= 0) continue;

            // 硬件加速帧位于 GPU 内存：先下载到系统内存帧再交给 swscale；下载失败则丢弃该帧
            AVFrame* src = _frame;
            if (_frame->hw_frames_ctx != null)
            {
                ffmpeg.av_frame_unref(_swFrame);
                if (ffmpeg.av_hwframe_transfer_data(_swFrame, _frame, 0) < 0) continue;
                src = _swFrame;
            }

            int w = src->width;
            int h = src->height;
            var bgra = new byte[w * h * 4];
            fixed (byte* dstBase = bgra)
            {
                byte* dstPtr = dstBase;
                byte*[] srcData = { src->data[0], src->data[1], src->data[2] };
                int[] srcStride = { src->linesize[0], src->linesize[1], src->linesize[2] };
                byte*[] dstData = { dstPtr };
                int[] dstStride = { w * 4 };
                ffmpeg.sws_scale(_sws, srcData, srcStride, 0, h, dstData, dstStride);
            }

            var frame = new VideoFrame { Bgra = bgra, Width = w, Height = h, Seconds = sec };
            lock (_vLock)
            {
                if (_vQueue.Count >= MaxVideoFrames) _vQueue.Dequeue();
                _vQueue.Enqueue(frame);
            }
        }
    }

    private void DecodeAudioPacket()
    {
        ffmpeg.avcodec_send_packet(_aCtx, _pkt);
        while (ffmpeg.avcodec_receive_frame(_aCtx, _frame) >= 0)
        {
            int dstSamples = ffmpeg.swr_get_out_samples(_swr, _frame->nb_samples);
            if (dstSamples <= 0) continue;
            var pcm = new byte[dstSamples * 2 * 2];
            fixed (byte* dstBase = pcm)
            {
                byte* dstPtr = dstBase;
                ffmpeg.swr_convert(_swr, &dstPtr, dstSamples, (byte**)_frame->extended_data, _frame->nb_samples);
            }
            lock (_audioLock) _audioQueue.Enqueue(pcm);
        }
    }

    private double FrameSeconds(long pts)
    {
        if (pts == long.MinValue || _vTimeBase.den <= 0) return 0;
        return pts * _vTimeBase.num / (double)_vTimeBase.den;
    }

    /// <summary>读到 EOF 后等待音视频缓冲排空，再上报播完。</summary>
    private void DrainToEnd()
    {
        while (!_stopped && VideoQueueCount > 0) Thread.Sleep(20);
        while (!_stopped && AudioQueueCount > 0) Thread.Sleep(20);
        if (!_stopped) EndReached?.Invoke();
    }

    // ---------- 渲染节奏 ----------

    private void OnRenderTick()
    {
        if (!_playing || _stopped) return;
        double clock = ClockSeconds();

        VideoFrame? best = null;
        lock (_vLock)
        {
            foreach (var f in _vQueue)
            {
                if (f.Seconds <= clock) best = f;
                else break;
            }
        }
        if (best is null) return;
        if (double.IsNaN(_lastShownSeconds) || best.Seconds != _lastShownSeconds)
        {
            _lastShownSeconds = best.Seconds;
            FrameReady?.Invoke(best);
        }
    }

    // ---------- 时钟 ----------

    private double ClockSeconds()
    {
        if (_stopped) return _seekBaseSec;

        if (_hasAudio && _output is { } outp)
        {
            long posBytes = ((IWavePosition)outp).GetPosition();
            return _seekBaseSec + posBytes / (double)_audioBytesPerSec;
        }
        return _seekBaseSec + _stopwatch.Elapsed.TotalSeconds;
    }

    // ---------- 控制 ----------

    /// <summary>开始/继续播放。</summary>
    public void Play()
    {
        lock (_commandLock)
        {
            if (_stopped) return;
            StartOutputIfNeeded();
            try { _output?.Play(); } catch { }
            if (!_stopwatch.IsRunning) _stopwatch.Start();
            _playing = true;
            PlayingStateChanged?.Invoke(true);
        }
    }

    /// <summary>暂停。</summary>
    public void Pause()
    {
        lock (_commandLock)
        {
            try { _output?.Pause(); } catch { }
            _stopwatch.Stop();
            _playing = false;
            PlayingStateChanged?.Invoke(false);
        }
    }

    /// <summary>暂停/继续切换。</summary>
    public void TogglePause()
    {
        if (_playing) Pause();
        else Play();
    }

    private void StartOutputIfNeeded()
    {
        if (_output != null || !_hasAudio) return;
        var provider = new VideoAudioProvider(_audioLock, _audioQueue, () => _audioHeadPos, v => _audioHeadPos = v, _audioRate, _audioChannels);
        _audioProvider = provider;
        _volProvider = new VolumeWaveProvider(_audioProvider) { Volume = (float)(_volume / 100.0) };
        _output = new WaveOutEvent { DeviceNumber = OutputDevice };
        try { _output.Init(_volProvider); } catch { }
    }

    /// <summary>按秒 seek；清空缓冲并重建音频输出，避免旧缓冲与位置错位。</summary>
    public void SeekTo(double seconds)
    {
        lock (_commandLock)
        {
            if (_stopped || _fmt == null) return;
            seconds = Math.Clamp(seconds, 0, _lengthSec > 0 ? _lengthSec : seconds);
            long targetUs = (long)(seconds * 1_000_000);

            StopOutput();
            ClearQueues();

            int stream = _vIdx >= 0 ? _vIdx : _aIdx;
            // 时间戳以所选流的 time_base 为单位，需把微秒换算到该时间基后再 seek
            var tb = _fmt->streams[stream]->time_base;
            var usTb = new AVRational { num = 1, den = 1_000_000 };
            long targetTs = ffmpeg.av_rescale_q((long)targetUs, usTb, tb);
            ffmpeg.avformat_seek_file(_fmt, stream, 0, targetTs, long.MaxValue, 0);
            if (_vCtx != null) ffmpeg.avcodec_flush_buffers(_vCtx);
            if (_aCtx != null) ffmpeg.avcodec_flush_buffers(_aCtx);

            _seekBaseSec = seconds;
            _stopwatch.Restart();
            _lastShownSeconds = double.NaN;

            StartOutputIfNeeded();
            if (_playing)
            {
                try { _output?.Play(); } catch { }
            }
        }
    }

    /// <summary>停止并释放当前媒体（不保留状态）。</summary>
    public void Stop()
    {
        lock (_commandLock)
        {
            _stopped = true;
            _playing = false;
            try { _cts?.Cancel(); } catch { }
            StopOutput();
            ClearQueues();
            _stopwatch.Stop();
        }
    }

    /// <summary>设置音量（0-100）。</summary>
    public void SetVolume(int volume)
    {
        _volume = Math.Clamp(volume, 0, 100);
        if (_volProvider != null) _volProvider.Volume = (float)(_volume / 100.0);
    }

    /// <summary>广播一次当前进度（供外部轮询兜底）。</summary>
    public void RaisePosition() => PositionChanged?.Invoke(TimeSpan.FromSeconds(CurrentSeconds), Length);

    private int VideoQueueCount { get { lock (_vLock) return _vQueue.Count; } }
    private int AudioQueueCount { get { lock (_audioLock) return _audioQueue.Count; } }

    private void ClearQueues()
    {
        lock (_vLock) _vQueue.Clear();
        lock (_audioLock) { _audioQueue.Clear(); _audioHeadPos = 0; }
    }

    private void StopOutput()
    {
        try { _output?.Stop(); } catch { }
        try { _output?.Dispose(); } catch { }
        _output = null;
        _audioProvider = null;
        _volProvider = null;
    }

    // ---------- 释放 ----------

    public void Dispose()
    {
        Stop();
        try { _demuxTask?.Wait(500); } catch { }
        try { _renderTimer?.Dispose(); } catch { }

        if (_frame != null) { var f = _frame; ffmpeg.av_frame_free(&f); }
        if (_swFrame != null) { var f = _swFrame; ffmpeg.av_frame_free(&f); }
        if (_pkt != null) { var p = _pkt; ffmpeg.av_packet_free(&p); }
        if (_hwDevice != null) { var d = _hwDevice; ffmpeg.av_buffer_unref(&d); }
        if (_swr != null) { var s = _swr; ffmpeg.swr_free(&s); }
        if (_sws != null) { ffmpeg.sws_freeContext(_sws); }
        if (_vCtx != null) { var c = _vCtx; ffmpeg.avcodec_free_context(&c); }
        if (_aCtx != null) { var c = _aCtx; ffmpeg.avcodec_free_context(&c); }
        if (_fmt != null) { var f = _fmt; ffmpeg.avformat_close_input(&f); }

        _frame = null; _pkt = null; _swr = null; _sws = null;
        _vCtx = null; _aCtx = null; _fmt = null;
        _swFrame = null; _hwDevice = null;
    }
}

/// <summary>
/// 视频音频 PCM 拉取提供器：从解码线程填充的字节块队列顺序喂给 NAudio 输出。
/// </summary>
internal sealed class VideoAudioProvider : IWaveProvider
{
    private readonly object _lock;
    private readonly Queue<byte[]> _queue;
    private readonly Func<int> _getHeadPos;
    private readonly Action<int> _setHeadPos;
    private readonly WaveFormat _format;

    public VideoAudioProvider(object lockObj, Queue<byte[]> queue, Func<int> getHeadPos, Action<int> setHeadPos, int rate, int channels)
    {
        _lock = lockObj;
        _queue = queue;
        _getHeadPos = getHeadPos;
        _setHeadPos = setHeadPos;
        _format = new WaveFormat(rate, 16, channels);
    }

    public WaveFormat WaveFormat => _format;

    public int Read(byte[] buffer, int offset, int count)
    {
        int read = 0;
        lock (_lock)
        {
            while (read < count && _queue.Count > 0)
            {
                var head = _queue.Peek();
                int headPos = _getHeadPos();
                int avail = head.Length - headPos;
                int n = Math.Min(avail, count - read);
                Array.Copy(head, headPos, buffer, offset + read, n);
                headPos += n;
                _setHeadPos(headPos);
                read += n;
                if (headPos >= head.Length) { _queue.Dequeue(); _setHeadPos(0); }
            }
        }
        // 缓冲未就绪时填静音并返回满长度，避免 NAudio 把短读/0 读误判为流结束而停止设备
        if (read < count)
        {
            Array.Clear(buffer, offset + read, count - read);
            read = count;
        }
        return read;
    }
}
