using System.Speech.Recognition;
using System.Speech.Synthesis;

namespace PcAgent;

public static class Voice
{
    static readonly Lazy<SpeechSynthesizer> Speaker = new(() => new SpeechSynthesizer());
    static readonly Lock Gate = new();

    public static List<string> Names() => Speaker.Value.GetInstalledVoices().Where(v => v.Enabled).Select(v => v.VoiceInfo.Name).ToList();

    public static void Say(string text)
    {
        if (string.IsNullOrWhiteSpace(text)) return;
        lock (Gate)
        {
            var s = Speaker.Value;
            s.SpeakAsyncCancelAll();
            if (Store.S.Voice != "" && Names().Contains(Store.S.Voice)) s.SelectVoice(Store.S.Voice);
            s.Rate = Math.Clamp(Store.S.VoiceSpeed, -10, 10);
            s.SpeakAsync(text);
        }
    }

    public static void Hush() { if (Speaker.IsValueCreated) Speaker.Value.SpeakAsyncCancelAll(); }

    /// <summary>Listens once. Uses Windows' better online recogniser when it is switched on, otherwise the built-in one.</summary>
    public static async Task<string?> Listen(int seconds = 12)
    {
        Hush();
        try
        {
            using var r = new Windows.Media.SpeechRecognition.SpeechRecognizer();
            await r.CompileConstraintsAsync();
            var got = await r.RecognizeAsync();
            if (got.Status == Windows.Media.SpeechRecognition.SpeechRecognitionResultStatus.Success) return got.Text.Trim() == "" ? null : got.Text.Trim();
        }
        catch (Exception e) { Store.Log("Online speech is off, using the built-in one: " + e.Message.Split('\n')[0]); }
        return await Task.Run(() =>
        {
            var info = SpeechRecognitionEngine.InstalledRecognizers().OrderByDescending(i => i.Culture.Name == System.Globalization.CultureInfo.CurrentUICulture.Name).ThenByDescending(i => i.Culture.Name.StartsWith("en")).FirstOrDefault()
                ?? throw new InvalidOperationException("Windows speech is not installed. Add it in Settings > Time & language > Speech.");
            using var e = new SpeechRecognitionEngine(info);
            e.LoadGrammar(new DictationGrammar());
            e.SetInputToDefaultAudioDevice();
            e.EndSilenceTimeout = TimeSpan.FromSeconds(1.2);
            return e.Recognize(TimeSpan.FromSeconds(seconds))?.Text;
        });
    }
}
