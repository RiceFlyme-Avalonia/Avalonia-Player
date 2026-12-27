namespace Player.Core.Skin;

/// <summary>
/// 一套皮肤：语义令牌键 → #RRGGBB。播放器当前仅内置经典浅色/深色两套。
/// </summary>
public sealed class SkinTheme
{
    /// <summary>皮肤唯一标识（英文短 id）。</summary>
    public required string Id { get; init; }

    /// <summary>显示名（简体）。</summary>
    public required string Name { get; init; }

    /// <summary>令牌表：键为 <see cref="ThemeToken"/> 常量，值为 #RRGGBB（玻璃材质可带 alpha）。</summary>
    public IReadOnlyDictionary<string, string> Tokens { get; init; } = new Dictionary<string, string>();

    /// <summary>材质：solid（纯色，默认）/ glass（亚克力模糊 + 半透明叠层）。</summary>
    public string Material { get; init; } = "solid";

    /// <summary>
    /// 背景类别：solid 纯色 / image 图片壁纸 / texture 纹理 / pattern 图案 / gradient 渐变。
    /// 决定弹窗分组与窗口背景画笔的生成方式。
    /// </summary>
    public string BackKind { get; init; } = "solid";

    /// <summary>取令牌值，缺键自动回退经典浅色基线。</summary>
    public string this[string key] => ThemeToken.Resolve(Tokens, key);
}
