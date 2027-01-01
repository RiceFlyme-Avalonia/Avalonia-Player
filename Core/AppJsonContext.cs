using System.Collections.Generic;
using System.Text.Encodings.Web;
using System.Text.Json;
using System.Text.Json.Serialization;
using Player.Core.Download;
using Player.Core.Local;
using Player.Core.Player;
using Player.Core.Playlist;

namespace Player.Core;

/// <summary>
/// 集中 JSON 源生成上下文（裁剪/AOT 友好）：替代默认的反射序列化。
/// .NET 10 在 PublishTrimmed 下默认禁用反射型 JSON 序列化（运行时抛 InvalidOperationException），
/// 这里在编译期为所有持久化类型生成类型信息，不依赖会被裁剪的反射元数据。
/// 通过 <see cref="Relaxed"/> 实例可在复用生成类型信息的同时，套用非 ASCII 不转义的编码器。
/// </summary>
[JsonSourceGenerationOptions(WriteIndented = true)]
[JsonSerializable(typeof(List<string>))]                       // 搜索记录：search-history.json
[JsonSerializable(typeof(List<DownloadHistory.RecordDto>))]  // 下载历史：downloads.json
[JsonSerializable(typeof(PlaybackStateStore.StateDto))]      // 播放状态：playback-state.json
[JsonSerializable(typeof(List<PlaylistManager.PlaylistDto>))]  // 我的歌单：playlists.json
[JsonSerializable(typeof(List<LocalSongStore.LocalSongRecord>))] // 本地歌曲库：local-songs.json
[JsonSerializable(typeof(FailedTrackFile))]                    // 失败曲目指纹：failed-tracks.json
internal partial class AppJsonContext : JsonSerializerContext
{
    /// <summary>缩进、非 ASCII（中文等）直接输出不转义的选项；不设置 TypeInfoResolver（上下文自身即 resolver）。</summary>
    private static readonly JsonSerializerOptions RelaxedJsonOptions = new()
    {
        WriteIndented = true,
        Encoder = JavaScriptEncoder.UnsafeRelaxedJsonEscaping,
    };

    /// <summary>
    /// 带自定义编码器的上下文实例：类型信息（属性映射等）仍由源生成器在编译期产出，
    /// 仅序列化选项套用 <see cref="RelaxedJsonOptions"/>，裁剪下不会触发反射。
    /// </summary>
    public static AppJsonContext Relaxed { get; } = new(RelaxedJsonOptions);
}
