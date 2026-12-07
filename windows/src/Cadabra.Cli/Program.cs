using System.Diagnostics;
using System.Text;
using System.Text.Json;
using Cadabra;

Console.OutputEncoding = Encoding.UTF8;
S.Override = UILanguage.En;
if (args.Length == 0) return Usage();

switch (args[0])
{
    case "transcribe": return await Transcribe(args[1..]);
    case "golden" when args.Length >= 2: return await Golden(args[1], args.Length > 2 ? args[2] : null);
    case "correct" when args.Length >= 2: return await Correct(args[1..]);
    case "translate" when args.Length >= 2: return await Correct(args[1..], translate: true);
    case "update": return await Update(args[1..]);
    case "key" when args.Length >= 2:
        foreach (var text in args[1..]) Console.WriteLine($"{text}\t{Phonetic.Key(text)}");
        return 0;
    default: return Usage();
}

static int Usage()
{
    Console.WriteLine("""
        cadabra-cli transcribe [--hotwords "a, b"] [--language auto|zh|en|yue|ja|ko] files.wav...
        cadabra-cli golden tests/golden.json [model dir]   compare with the Mac version's transcripts
        cadabra-cli correct "text" [--vocabulary "a, b"]    run the correction model (CADABRA_LLM_MODEL=path.gguf)
        cadabra-cli translate "text" [--vocabulary "a, b"]  what Translate into English would type (same model)
        cadabra-cli key text...                             the sound-alike key
        cadabra-cli update [--install folder]               check for a newer release and download it (CADABRA_UPDATE_FEED
                                                            for another feed); --install copies it into folder and starts it
        The SenseVoice model: CADABRA_MODEL_DIR, or the model folder next to the program.
        """);
    return 2;
}

static string? Option(List<string> args, string name)
{
    int i = args.IndexOf(name);
    if (i < 0 || i + 1 >= args.Count) return null;
    var value = args[i + 1];
    args.RemoveRange(i, 2);
    return value;
}

static async Task<AsrEngine> LoadEngine(string? modelDir, Language language)
{
    var engine = new AsrEngine();
    var clock = Stopwatch.StartNew();
    await engine.LoadAsync(modelDir ?? AsrEngine.DefaultModelDirectory(), language);
    Console.WriteLine($"model loaded in {clock.Elapsed.TotalSeconds:0.00} s (language {language.Code()})");
    return engine;
}

static async Task<int> Transcribe(string[] arguments)
{
    var files = arguments.ToList();
    var hotwords = Preferences.TermsIn(Option(files, "--hotwords") ?? "");
    var language = Enum.TryParse<Language>(Option(files, "--language") ?? "auto", true, out var l) ? l : Language.Auto;
    using var engine = await LoadEngine(null, language);
    foreach (var file in files)
    {
        var t = await engine.TranscribeAsync(AudioFile.Load16kMono(file), hotwords);
        var text = LearnedFixes.Shared.Apply(RepeatedEnding.Fix(t.Text));
        Console.WriteLine($"{t.Duration:0.0}s audio, {t.Latency * 1000:0} ms | {text}");
    }
    return 0;
}

/// <summary>
/// Transcribes every recording in the golden file and compares the text with the Mac version's, word for
/// word. Files are relative to the golden file; "model:" ones to the model folder.
/// </summary>
static async Task<int> Golden(string goldenPath, string? modelDir)
{
    modelDir ??= AsrEngine.DefaultModelDirectory();
    var cases = JsonSerializer.Deserialize<List<GoldenCase>>(File.ReadAllText(goldenPath), new JsonSerializerOptions { PropertyNameCaseInsensitive = true })!;
    using var engine = await LoadEngine(modelDir, Language.Auto);
    var root = Path.GetDirectoryName(Path.GetFullPath(goldenPath))!;
    int failed = 0;
    var learned = new LearnedFixes(null);
    foreach (var c in cases)
    {
        var path = c.File.StartsWith("model:") ? Path.Combine(modelDir!, c.File["model:".Length..]) : Path.Combine(root, c.File);
        var t = await engine.TranscribeAsync(AudioFile.Load16kMono(path), Preferences.TermsIn(c.Hotwords));
        var text = learned.Apply(RepeatedEnding.Fix(t.Text));
        bool ok = text == c.Text;
        if (!ok) failed++;
        Console.WriteLine($"{(ok ? "ok  " : "FAIL")} {c.File} [{c.Hotwords}] {t.Latency * 1000:0} ms | {text}");
        if (!ok) Console.WriteLine($"     expected: {c.Text}");
    }
    Console.WriteLine($"{cases.Count - failed}/{cases.Count} match the Mac version");
    return failed == 0 ? 0 : 1;
}

static async Task<int> Correct(string[] arguments, bool translate = false)
{
    var rest = arguments.ToList();
    var vocabulary = Option(rest, "--vocabulary") ?? "";
    var path = Environment.GetEnvironmentVariable("CADABRA_LLM_MODEL");
    if (path == null) { Console.WriteLine("set CADABRA_LLM_MODEL to a .gguf file"); return 2; }
    var clock = Stopwatch.StartNew();
    if (Corrector.Shared.LoadForCommandLine(path) is { } error) { Console.WriteLine($"load failed: {error}"); return 1; }
    Console.WriteLine($"correction model loaded in {clock.Elapsed.TotalSeconds:0.0} s");
    int status = 0;
    foreach (var text in rest)
    {
        clock.Restart();
        try
        {
            var fixedText = translate ? await Corrector.Shared.TranslateAsync(text, vocabulary)
                                      : await Corrector.Shared.CorrectAsync(text, vocabulary, keep: Preferences.TermsIn(vocabulary));
            Console.WriteLine($"{clock.ElapsedMilliseconds} ms | {text} -> {fixedText}");
        }
        catch (Exception e)
        {
            Console.WriteLine($"{clock.ElapsedMilliseconds} ms | {text} -> left as it was ({e.GetType().Name}: {e.Message})");
            if (e is not InvalidDataException and not TimeoutException) status = 1;
        }
    }
    // Not freed: the process ends here, and llama.cpp's teardown on the way out sometimes failed the exit code.
    return status;
}

static async Task<int> Update(string[] arguments)
{
    var rest = arguments.ToList();
    var install = Option(rest, "--install");
    var updater = Updater.Shared;
    var last = "";
    updater.Changed += () =>
    {
        var line = $"{updater.Status} {updater.Release?.Version} {(updater.Status == Updater.State.Downloading ? $"{updater.Progress:P0}" : "")} {updater.Error}".Trim();
        if (line != last) { Console.WriteLine(line); last = line; }
    };
    Console.WriteLine($"this is {Updater.Current}");
    await updater.CheckAsync(manual: true);
    if (updater.Status != Updater.State.Ready) return updater.Status == Updater.State.UpToDate ? 0 : 1;
    Console.WriteLine($"unpacked in {updater.ReadyFolder}");
    if (install == null) return 0;
    Directory.CreateDirectory(install);
    if (!updater.Install(Path.GetFullPath(install))) { Console.WriteLine("can't write to that folder"); return 1; }
    Console.WriteLine("install script started; it copies once this process has quit");
    return 0;
}

sealed record GoldenCase(string File, string Hotwords, string Text);
