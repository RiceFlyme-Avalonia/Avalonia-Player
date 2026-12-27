using NAudio.Wave;

namespace Player.Core.Player;

/// <summary>
/// 把 <see cref="FFmpegAudioDecoder"/> 适配为 NAudio <see cref="IWaveProvider"/>，
/// 供 WaveOutEvent 输出设备按 PCM 缓冲拉取。
/// 倍速通过提升输出采样率实现（变速变调）：WaveFormat 采样率 = 源采样率 × 速度。
/// </summary>
public sealed class FFmpegWaveProvider : IWaveProvider
{
    private readonly FFmpegAudioDecoder _decoder;
    private readonly double _speed;

    public FFmpegWaveProvider(FFmpegAudioDecoder decoder, double speed = 1.0)
    {
        _decoder = decoder;
        _speed = speed <= 0 ? 1.0 : speed;
    }

    public WaveFormat WaveFormat =>
        new((int)Math.Round(_decoder.SampleRate * _speed), 16, _decoder.Channels);

    public int Read(byte[] buffer, int offset, int count) => _decoder.Read(buffer, offset, count);
}
