using System.Speech.Synthesis;

namespace Player.Core;

/// <summary>
/// 启动问候音：设置开启后用 Windows SAPI5 文字转语音播报 “hello，<当前用户名>”。
/// 播放放在后台线程，失败静默，不影响启动流程。
/// </summary>
public static class GreetingPlayer
{
    /// <summary>按设置决定是否播放问候音。</summary>
    public static void PlayIfEnabled(PlayerSettings settings)
    {
        try
        {
            if (settings.问候音 != "是") return;
            // 当前 Windows 登录用户名；文本固定为 “hello，<用户名>”
            string name = Environment.UserName;
            string text = $"hello，{name}";

            // 同步朗读放在后台线程，避免 SAPI 阻塞启动；说完再释放合成器
            _ = Task.Run(() =>
            {
                try
                {
                    using var synth = new SpeechSynthesizer();
                    // 优先选用已安装的中文语音朗读用户名，缺失时回退系统默认语音
                    var zh = synth.GetInstalledVoices()
                        .FirstOrDefault(v => v.VoiceInfo.Culture.TwoLetterISOLanguageName == "zh");
                    if (zh is not null) synth.SelectVoice(zh.VoiceInfo.Name);
                    synth.Speak(text);
                }
                catch { /* 问候音朗读失败不阻断启动 */ }
            });
        }
        catch { /* 问候音播放失败不阻断启动 */ }
    }
}
