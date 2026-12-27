using NAudio.Wave;

namespace Player.Core.Player;

/// <summary>
/// 16 位 PCM 音量波形提供器：在 <see cref="IWaveProvider"/> 链路上按比例缩放样本，
/// 同时采集最近一批 PCM 的峰值电平（供波纹动画订阅），并支持起播淡入斜坡。
/// 替代 NAudio 的 VolumeSampleProvider（后者要求 ISampleProvider，与我们的波形链路不匹配）。
/// </summary>
public sealed class VolumeWaveProvider : IWaveProvider
{
    private readonly IWaveProvider _inner;

    /// <summary>目标音量系数 0~1。</summary>
    public float Volume { get; set; } = 1f;

    /// <summary>起播淡入时长（毫秒，0=不淡入）。</summary>
    public float FadeInMs { get; set; } = 0f;

    private long _startedTick = DateTime.UtcNow.Ticks;
    private volatile float _level;

    /// <summary>最近一批 PCM 的峰值电平（0~1），供 UI 波纹动画读取。</summary>
    public float Level => _level;

    public VolumeWaveProvider(IWaveProvider inner) => _inner = inner;

    public WaveFormat WaveFormat => _inner.WaveFormat;

    /// <summary>重置淡入起点（起播 / 恢复播放时调用）。</summary>
    public void BeginFadeIn() => _startedTick = DateTime.UtcNow.Ticks;

    public int Read(byte[] buffer, int offset, int count)
    {
        int read = _inner.Read(buffer, offset, count);
        if (read <= 0) return read;

        // 淡入系数：从起点 FadeInMs 内线性 0→1
        float ramp = 1f;
        if (FadeInMs > 0)
        {
            double elapsedMs = (DateTime.UtcNow.Ticks - _startedTick) / 10000.0;
            if (elapsedMs < FadeInMs) ramp = (float)(elapsedMs / FadeInMs);
        }

        int samples = read / 2;
        int peak = 0;
        for (int i = 0; i < samples; i++)
        {
            int o = offset + i * 2;
            short s = (short)(buffer[o] | (buffer[o + 1] << 8));
            // 先按 int 取绝对值：short.MinValue(-32768) 取负会溢出 short 抛 OverflowException，
            // 偶发满幅低音样本即触发播放线程中断、曲目被误判失败置灰。
            int abs = Math.Abs((int)s);
            if (abs > peak) peak = abs;
        }
        _level = peak / 32768f;

        float factor = Volume * ramp;
        if (factor < 1f)
        {
            for (int i = 0; i < samples; i++)
            {
                int o = offset + i * 2;
                short s = (short)(buffer[o] | (buffer[o + 1] << 8));
                int scaled = Math.Clamp((int)(s * factor), short.MinValue, short.MaxValue);
                s = (short)scaled;
                buffer[o] = (byte)(s & 0xff);
                buffer[o + 1] = (byte)((s >> 8) & 0xff);
            }
        }
        return read;
    }
}
