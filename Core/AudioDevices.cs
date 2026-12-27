using NAudio.Wave;

namespace Player.Core;

/// <summary>
/// 音频输出设备枚举（NAudio WaveOutEvent 波形设备）。
/// 设备编号即 WaveOutEvent.DeviceNumber；空标识表示系统默认设备（不显式指定）。
/// </summary>
public static class AudioDevices
{
    /// <summary>一个波形输出设备。</summary>
    public sealed record Device(int Number, string Name);

    /// <summary>枚举当前可用的波形输出设备；失败返回空列表（下拉仅保留默认项）。</summary>
    public static IReadOnlyList<Device> List()
    {
        var list = new List<Device>();
        try
        {
            int count = WaveOutEvent.DeviceCount;
            for (int i = 0; i < count; i++)
            {
                var cap = WaveOutEvent.GetCapabilities(i);
                list.Add(new Device(i, string.IsNullOrWhiteSpace(cap.ProductName) ? $"设备 {i}" : cap.ProductName));
            }
        }
        catch { /* 枚举失败：调用方按空列表处理 */ }
        return list;
    }
}
