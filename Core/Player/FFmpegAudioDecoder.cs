using System;
using FFmpeg.AutoGen;

namespace Player.Core.Player;

/// <summary>
/// FFmpeg 音频解码：解封装 → 音频流解码 → swresample 重采样为 S16 立体声 PCM，
/// 供 NAudio 波形输出设备按需读取。对外暴露位置/时长接口，
/// 上层队列、事件、播放模式、音量逻辑无需改动。
/// </summary>
public sealed unsafe class FFmpegAudioDecoder : IDisposable
{
    private AVFormatContext* _fmt;
    private AVCodecContext* _codec;
    private SwrContext* _swr;
    private AVPacket* _pkt;
    private AVFrame* _frame;

    private int _streamIndex = -1;
    private int _sampleRate;
    private int _channels = 2;
    private TimeSpan _length;

    private readonly object _lock = new();
    private bool _eof;
    /// <summary>已进入解码器收尾冲刷阶段（av_read_frame 到 EOF，向解码器送空包取尾部帧）。</summary>
    private bool _flushing;

    // 已缓冲尚未被波形设备取走的 PCM
    private byte[] _pcm = Array.Empty<byte>();
    private int _pcmPos;
    private int _pcmLen;

    // 已解码采样计数（用于进度近似）
    private long _decodedSamples;

    /// <summary>采样率（输出 PCM）。</summary>
    public int SampleRate => _sampleRate;
    /// <summary>声道数（固定立体声输出）。</summary>
    public int Channels => _channels;
    /// <summary>媒体总时长。</summary>
    public TimeSpan Length => _length;
    /// <summary>当前播放位置。</summary>
    public TimeSpan CurrentTime => TimeSpan.FromSeconds(_decodedSamples / (double)Math.Max(1, _sampleRate));
    /// <summary>是否已读到文件尾。</summary>
    public bool IsEof => _eof;

    /// <summary>确保 AutoGen 能在 exe 旁定位原生共享库（dll 与 exe 同目录）。</summary>
    public static void EnsureNativeLoaded() => ffmpeg.RootPath = Paths.BaseDir;

    public FFmpegAudioDecoder(string path)
    {
        EnsureNativeLoaded();
        Open(path);
    }

    private void Open(string path)
    {
        AVFormatContext* fmtLocal = null;
        int rc = ffmpeg.avformat_open_input(&fmtLocal, path, null, null);
        _fmt = fmtLocal;
        if (rc < 0) throw new InvalidOperationException($"打开媒体失败（{rc}）");

        rc = ffmpeg.avformat_find_stream_info(_fmt, null);
        if (rc < 0) throw new InvalidOperationException("读取媒体信息失败");

        _streamIndex = ffmpeg.av_find_best_stream(_fmt, AVMediaType.AVMEDIA_TYPE_AUDIO, -1, -1, null, 0);
        if (_streamIndex < 0 || _streamIndex >= (int)_fmt->nb_streams)
            throw new InvalidOperationException("未找到音频流");

        var par = _fmt->streams[_streamIndex]->codecpar;
        // 失效直链落盘的 HTML/损坏片段会被容器误判出一条 codec 参数缺失的“音频流”，这里兜底识别
        if (par->codec_id == AVCodecID.AV_CODEC_ID_NONE || par->sample_rate <= 0 || par->ch_layout.nb_channels <= 0)
            throw new InvalidOperationException("无效音频文件（可能为错误页面或损坏片段）");

        var codec = ffmpeg.avcodec_find_decoder(par->codec_id);
        if (codec == null) throw new InvalidOperationException("无对应音频解码器");

        _codec = ffmpeg.avcodec_alloc_context3(codec);
        rc = ffmpeg.avcodec_open2(_codec, codec, null);
        if (rc < 0) throw new InvalidOperationException("解码器打开失败");

        _sampleRate = par->sample_rate;
        if (_sampleRate <= 0) _sampleRate = 44100;

        // 重采样：输出 S16 立体声，采样率沿用源；输入沿用解码帧格式与布局。
        AVChannelLayout outLayout;
        outLayout.order = AVChannelOrder.AV_CHANNEL_ORDER_NATIVE;
        outLayout.nb_channels = 2;
        outLayout.u.mask = ffmpeg.AV_CH_LAYOUT_STEREO;
        outLayout.opaque = null;

        SwrContext* swrLocal = null;
        rc = ffmpeg.swr_alloc_set_opts2(
            &swrLocal,
            &outLayout, AVSampleFormat.AV_SAMPLE_FMT_S16, _sampleRate,
            &par->ch_layout, (AVSampleFormat)par->format, par->sample_rate,
            0, null);
        if (rc < 0) throw new InvalidOperationException("重采样器创建失败");
        ffmpeg.swr_init(swrLocal);
        _swr = swrLocal;

        _pkt = ffmpeg.av_packet_alloc();
        _frame = ffmpeg.av_frame_alloc();

        long durUs = _fmt->duration;
        _length = durUs > 0 ? TimeSpan.FromMilliseconds(durUs / 1000.0) : TimeSpan.Zero;
    }

    /// <summary>
    /// 向目标缓冲填充 PCM 字节；返回本次实际写入的字节数，0 表示已到文件尾。
    /// 由 NAudio 输出设备在其播放线程调用。
    /// </summary>
    public int Read(byte[] buffer, int offset, int count)
    {
        lock (_lock)
        {
            int filled = 0;
            while (count > 0)
            {
                // 先取已缓冲的 PCM
                while (_pcmPos < _pcmLen && count > 0)
                {
                    buffer[offset + filled] = _pcm[_pcmPos];
                    _pcmPos++;
                    filled++;
                    count--;
                }
                if (count == 0) break;

                // 缓冲耗尽：解下一帧并重采样；文件尾则结束
                if (!DecodeNextFrame()) break;
            }
            return filled;
        }
    }

    /// <summary>解码下一帧并填充内部 PCM 缓冲；false 表示已到文件尾。</summary>
    private bool DecodeNextFrame()
    {
        while (true)
        {
            if (!_flushing)
            {
                int rc = ffmpeg.av_read_frame(_fmt, _pkt);
                if (rc < 0)
                {
                    // 文件读完：进入收尾冲刷，向解码器送空包取出内部缓冲的尾部帧，
                    // 否则解码器缓存的最后一段 PCM 会被丢弃，导致播不到歌曲末尾。
                    _flushing = true;
                    if (ffmpeg.avcodec_send_packet(_codec, null) < 0)
                    {
                        _eof = true;
                        return false;
                    }
                }
                else
                {
                    if (_pkt->stream_index != _streamIndex)
                    {
                        ffmpeg.av_packet_unref(_pkt);
                        continue;
                    }

                    rc = ffmpeg.avcodec_send_packet(_codec, _pkt);
                    ffmpeg.av_packet_unref(_pkt);
                    if (rc < 0) continue;
                }
            }

            while (ffmpeg.avcodec_receive_frame(_codec, _frame) >= 0)
            {
                ResampleFrame();
                return true;
            }

            // 冲刷阶段已无尾帧可取：结束。普通阶段 receive 未出帧则继续读下一包。
            if (_flushing)
            {
                _eof = true;
                return false;
            }
        }
    }

    /// <summary>把解码帧重采样进内部 PCM 缓冲。</summary>
    private void ResampleFrame()
    {
        int dstSamples = ffmpeg.swr_get_out_samples(_swr, _frame->nb_samples);
        if (dstSamples <= 0) return;
        int dstBytes = dstSamples * _channels * 2;

        byte[] outPcm = new byte[dstBytes];
        fixed (byte* outBuffer = outPcm)
        {
            byte* outPtr = outBuffer;
            ffmpeg.swr_convert(_swr, &outPtr, dstSamples, (byte**)_frame->extended_data, _frame->nb_samples);
        }

        _pcm = outPcm;
        _pcmPos = 0;
        _pcmLen = outPcm.Length;
        _decodedSamples += _frame->nb_samples;
    }

    /// <summary>按时间点 seek（目标为绝对时刻）。</summary>
    public void Seek(TimeSpan target)
    {
        lock (_lock)
        {
            if (_fmt == null || _streamIndex < 0) return;
            // avformat_seek_file 的时间戳以所选流的 time_base 为单位，不能直接喂微秒；
            // 先把微秒换算到流时间基，否则断点定位会偏到文件头尾或原地不动。
            var tb = _fmt->streams[_streamIndex]->time_base;
            var usTb = new AVRational { num = 1, den = 1_000_000 };
            long targetTs = ffmpeg.av_rescale_q((long)target.TotalMicroseconds, usTb, tb);
            ffmpeg.avformat_seek_file(_fmt, _streamIndex, 0, targetTs, long.MaxValue, 0);
            ffmpeg.avcodec_flush_buffers(_codec);
            _pcmPos = 0;
            _pcmLen = 0;
            _eof = false;
            _flushing = false;
            // 以落点位置为采样基准：进度不是从 0 重算，后续每解码一帧在基准上累加，
            // 时间文本与进度条从落点继续走（对齐视频引擎的 _seekBaseSec 思路）。
            double baseSec = Math.Max(0, target.TotalSeconds);
            long maxSamples = (long)(_length.TotalSeconds * _sampleRate);
            long baseSamples = (long)(baseSec * _sampleRate);
            if (maxSamples > 0 && baseSamples > maxSamples) baseSamples = maxSamples;
            _decodedSamples = baseSamples;
        }
    }

    public void Dispose()
    {
        lock (_lock)
        {
            if (_frame != null) { var f = _frame; ffmpeg.av_frame_free(&f); }
            if (_pkt != null) { var p = _pkt; ffmpeg.av_packet_free(&p); }
            if (_swr != null) { var s = _swr; ffmpeg.swr_free(&s); }
            if (_codec != null) { var c = _codec; ffmpeg.avcodec_free_context(&c); }
            if (_fmt != null) { var f = _fmt; ffmpeg.avformat_close_input(&f); }
            _frame = null;
            _pkt = null;
            _swr = null;
            _codec = null;
            _fmt = null;
        }
    }
}
