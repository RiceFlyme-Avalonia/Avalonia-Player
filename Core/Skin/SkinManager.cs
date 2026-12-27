namespace Player.Core.Skin;

/// <summary>
/// 皮肤管理器：纯逻辑、不引用 Avalonia 类型。负责内置皮肤装载、当前皮肤切换与变更通知。
/// 持久化只存皮肤 id，由界面层读写设置项，本类不直接碰 settings 文件。
/// </summary>
public static class SkinManager
{
    /// <summary>当前生效皮肤。</summary>
    public static SkinTheme Current { get; private set; } = null!;

    /// <summary>全部可用皮肤（内置两套）。</summary>
    public static IReadOnlyList<SkinTheme> All => BuiltinSkins.All;

    /// <summary>皮肤切换后触发（参数为新皮肤 id）；适配层订阅以刷新配色。</summary>
    public static event Action<string>? Changed;

    /// <summary>启动装载：按保存的皮肤 id 定位当前皮肤；id 缺失/失效回退默认。</summary>
    public static void Initialize(string? savedId)
    {
        Apply(string.IsNullOrWhiteSpace(savedId) ? BuiltinSkins.DefaultId : savedId);
    }

    /// <summary>按 id 套用皮肤；找不到则回退默认皮肤。返回最终生效皮肤。</summary>
    public static SkinTheme Apply(string? id)
    {
        var theme = Find(id) ?? Find(BuiltinSkins.DefaultId) ?? BuiltinSkins.All[0];
        Current = theme;
        Changed?.Invoke(theme.Id);
        return theme;
    }

    /// <summary>按 id 查找皮肤（大小写不敏感）。</summary>
    public static SkinTheme? Find(string? id)
    {
        if (string.IsNullOrWhiteSpace(id)) return null;
        return BuiltinSkins.All.FirstOrDefault(s => string.Equals(s.Id, id, StringComparison.OrdinalIgnoreCase));
    }
}
