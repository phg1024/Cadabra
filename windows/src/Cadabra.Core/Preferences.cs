using System.Globalization;
using System.Text.Json.Serialization;

namespace Cadabra;

/// <summary>A key used on its own as the dictation key.</summary>
public enum Hotkey { RightAlt, RightCtrl, LeftAlt, LeftCtrl }

public enum TriggerMode { Auto, PushToTalk, Toggle }

/// <summary>Where the words recognized so far show while talking.</summary>
public enum LivePreview { Off, Bar, Field }

public enum Language { Auto, Zh, En, Yue, Ja, Ko }

/// <summary>The language of Cadabra's own windows and messages (not what it recognizes).</summary>
public enum UILanguage { System, Zh, En }

public static class Names
{
    public static int VirtualKey(this Hotkey key) => key switch
    {
        Hotkey.RightAlt => 0xA5,   // VK_RMENU
        Hotkey.RightCtrl => 0xA3,  // VK_RCONTROL
        Hotkey.LeftAlt => 0xA4,    // VK_LMENU
        _ => 0xA2,                 // VK_LCONTROL
    };

    public static string Title(this Hotkey key) => key switch
    {
        Hotkey.RightAlt => S.T("右 Alt", "Right Alt"),
        Hotkey.RightCtrl => S.T("右 Ctrl", "Right Ctrl"),
        Hotkey.LeftAlt => S.T("左 Alt", "Left Alt"),
        _ => S.T("左 Ctrl", "Left Ctrl"),
    };

    public static string Title(this TriggerMode mode) => mode switch
    {
        TriggerMode.Auto => S.T("自适应", "Adaptive"),
        TriggerMode.PushToTalk => S.T("按住说话", "Push to talk"),
        _ => S.T("单击开始 / 结束", "Press to start / stop"),
    };

    public static string Detail(this TriggerMode mode, Hotkey key) => mode switch
    {
        TriggerMode.Auto => S.T($"按住 {key.Title()} 说话、松开结束；或者短按一下开始，说完再按一下结束。",
                                $"Hold {key.Title()} while you talk and release to finish, or tap it to start and tap again when you’re done."),
        TriggerMode.PushToTalk => S.T($"按住 {key.Title()} 说话，松开就识别并输入。", $"Hold {key.Title()} while you talk; release to transcribe and insert."),
        _ => S.T($"按一下 {key.Title()} 开始，再按一下结束。", $"Press {key.Title()} to start and again to finish."),
    };

    public static string Title(this LivePreview mode) => mode switch
    {
        LivePreview.Off => S.T("不显示", "Off"),
        LivePreview.Bar => S.T("在录音条里", "In the recording bar"),
        _ => S.T("直接打进输入框", "Typed into the field"),
    };

    /// <summary>The name SenseVoice knows the language by.</summary>
    public static string Code(this Language language) => language.ToString().ToLowerInvariant();

    public static string Title(this Language language) => language switch
    {
        Language.Auto => S.T("自动识别（中英混说也行）", "Automatic (mixed Chinese and English works)"),
        Language.Zh => S.T("中文（普通话）", "Chinese (Mandarin)"),
        Language.En => "English",
        Language.Yue => S.T("粤语", "Cantonese"),
        Language.Ja => "日本語",
        _ => "한국어",
    };

    public static string Title(this UILanguage language) => language switch
    {
        UILanguage.System => S.T("跟随系统", "Same as system"),
        UILanguage.Zh => "简体中文",
        _ => "English",
    };
}

/// <summary>Picks the Chinese or English text for the current interface language.</summary>
public static class S
{
    /// <summary>For tests and screenshots: a language regardless of the setting.</summary>
    public static UILanguage? Override;

    public static bool English
    {
        get
        {
            var choice = Override ?? Preferences.Current?.UiLanguage ?? UILanguage.System;
            return choice switch
            {
                UILanguage.Zh => false,
                UILanguage.En => true,
                _ => !CultureInfo.CurrentUICulture.Name.StartsWith("zh", StringComparison.OrdinalIgnoreCase),
            };
        }
    }

    public static string T(string zh, string en) => English ? en : zh;
}

/// <summary>The user's settings, in %APPDATA%\Cadabra\settings.json.</summary>
public sealed class Preferences
{
    public static Preferences? Current { get; set; }

    public Hotkey Hotkey { get; set; } = Hotkey.RightAlt;
    /// <summary>
    /// The key for rewriting the selection by voice (or, with nothing selected, writing at the cursor);
    /// null when turned off. Never the same as <see cref="Hotkey"/> (see <see cref="RewriteKey"/>).
    /// </summary>
    public Hotkey? EditHotkey { get; set; } = Hotkey.RightCtrl;
    /// <summary>Where the words so far show while talking.</summary>
    public LivePreview LivePreview { get; set; } = LivePreview.Field;
    public TriggerMode Trigger { get; set; } = TriggerMode.Auto;
    public Language Language { get; set; } = Language.Auto;
    /// <summary>A waveIn device name, or empty for the system's default microphone.</summary>
    public string Microphone { get; set; } = "";
    /// <summary>Names and terms the user says often.</summary>
    public string Vocabulary { get; set; } = "";
    public bool Correction { get; set; }
    /// <summary>Dictations come out in English: the correction model translates them (Corrector.TranslateAsync).</summary>
    public bool TranslateToEnglish { get; set; }
    /// <summary>Favour the vocabulary and learned English words while recognizing (HotwordDecoder).</summary>
    public bool Hotwords { get; set; } = true;
    /// <summary>Read the text around the cursor for the decoder and the correction model.</summary>
    public bool UseContext { get; set; } = true;
    public CorrectionModel CorrectionModel { get; set; } = CorrectionModels.Recommended;
    public bool AutoPaste { get; set; } = true;
    public bool RestoreClipboard { get; set; } = true;
    public bool DropTrailingPeriod { get; set; }
    public bool Sounds { get; set; } = true;
    public bool SaveHistory { get; set; } = true;
    /// <summary>Learn from the user fixing a dictation right after it was typed.</summary>
    public bool LearnFromEdits { get; set; } = true;
    public bool Onboarded { get; set; }
    /// <summary>Ask GitHub once a week whether there is a newer release (Updater). Off unless turned on.</summary>
    public bool CheckUpdatesWeekly { get; set; }
    public DateTime? LastUpdateCheck { get; set; }
    public UILanguage UiLanguage { get; set; } = UILanguage.System;

    [JsonIgnore] public List<string> VocabularyTerms => TermsIn(Vocabulary);

    /// <summary>The rewrite key in effect: none when it is the dictation key too.</summary>
    [JsonIgnore] public Hotkey? RewriteKey => EditHotkey == Hotkey ? null : EditHotkey;

    public static List<string> TermsIn(string vocabulary) =>
        vocabulary.Split([',', '，', '、', ';', '；', '\n'], StringSplitOptions.None)
            .Select(Text.TrimBlanks).Select(s => s.Trim('\r')).Where(s => s.Length > 0).ToList();

    public static string DefaultPath => Path.Combine(Paths.Data, "settings.json");

    public static Preferences Load(string? path = null) => Storage.Load<Preferences>(path ?? DefaultPath) ?? new Preferences();

    public void Save(string? path = null) => Storage.Save(this, path ?? DefaultPath);
}
