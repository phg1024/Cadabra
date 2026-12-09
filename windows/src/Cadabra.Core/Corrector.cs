using System.Diagnostics;
using System.Runtime.InteropServices;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json.Nodes;

namespace Cadabra;

/// <summary>
/// A Qwen model that Cadabra can download for correction. Pinned to one Hugging Face revision and
/// checked against its SHA-256 after downloading. The same files as the Mac version's.
/// </summary>
public enum CorrectionModel { Qwen4A3B, Qwen36bA3B, Qwen4B }

/// <summary>One file of a model: llama.cpp splits big ones (…-00001-of-00002.gguf), loaded from the first with the others next to it.</summary>
public sealed record ModelPart(string Name, string Sha256, long Bytes);

public static class CorrectionModels
{
    public static IReadOnlyList<ModelPart> Parts(this CorrectionModel m) => m switch
    {
        CorrectionModel.Qwen4A3B =>
        [
            new("Qwen4-35B-A3B-UD-Q4_K_XL-00001-of-00002.gguf", "c70ce391c1a6bb464837e52c5c5648292cb48b7ab38fb01b2238ed0676b97cb8", 24_719_106_144),
            new("Qwen4-35B-A3B-UD-Q4_K_XL-00002-of-00002.gguf", "419b93856e79a6f2338160d98d3b6b75042c57786af92c3010405b7b808dc4b4", 11_520_258_240),
        ],
        CorrectionModel.Qwen36bA3B => [new("Qwen3.6-35B-A3B-UD-Q4_K_M.gguf", "ac0e2c1189e055faa36eff361580e79c5bd6f8e76bffb4ce547f167d53e31a61", 22_134_528_992)],
        _ => [new("Qwen3.5-4B-Q4_K_M.gguf", "00fe7986ff5f6b463e62455821146049db6f9313603938a70800d1fb69ef11a4", 2_740_937_888)],
    };

    /// <summary>Where a part is downloaded from: pinned to one Hugging Face revision (the same files as the Mac version's).</summary>
    public static Uri Url(this CorrectionModel m, ModelPart part) => new(m switch
    {
        CorrectionModel.Qwen4A3B => $"https://huggingface.co/unsloth/Qwen4-35B-A3B-GGUF/resolve/85a51187d937d87d799be9a10fa30732ee31432c/UD-Q4_K_XL/{part.Name}",
        CorrectionModel.Qwen36bA3B => $"https://huggingface.co/unsloth/Qwen3.6-35B-A3B-GGUF/resolve/a483e9e6cbd595906af30beda3187c2663a1118c/{part.Name}",
        _ => $"https://huggingface.co/unsloth/Qwen3.5-4B-GGUF/resolve/e87f176479d0855a907a41277aca2f8ee7a09523/{part.Name}",
    });

    /// <summary>The file llama.cpp is pointed at.</summary>
    public static string FileName(this CorrectionModel m) => m.Parts()[0].Name;

    public static long Bytes(this CorrectionModel m) => m.Parts().Sum(p => p.Bytes);

    public static string Title(this CorrectionModel m)
    {
        var size = $"{m.Bytes() / 1e9:0.#} GB";
        return m switch
        {
            CorrectionModel.Qwen4A3B => S.T($"Qwen4 35B-A3B（{size}，最准，需要 64GB 以上内存）", $"Qwen4 35B-A3B ({size}, the most accurate, needs 64 GB of memory or more)"),
            CorrectionModel.Qwen36bA3B => S.T($"Qwen3.6 35B-A3B（{size}，需要 48GB 以上内存）", $"Qwen3.6 35B-A3B ({size}, needs 48 GB of memory or more)"),
            _ => S.T($"Qwen3.5 4B（{size}，适合内存较小的电脑）", $"Qwen3.5 4B ({size}, for computers with less memory)"),
        };
    }

    /// <summary>The biggest model this computer has room for (in memory and on the GPU together).</summary>
    public static CorrectionModel Recommended => RecommendedFor((ulong)GC.GetGCMemoryInfo().TotalAvailableMemoryBytes);

    public static CorrectionModel RecommendedFor(ulong memory) =>
        memory >= 64UL << 30 ? CorrectionModel.Qwen4A3B : memory >= 48UL << 30 ? CorrectionModel.Qwen36bA3B : CorrectionModel.Qwen4B;

    public static string Directory => Path.Combine(Paths.Local, "Models");

    /// <summary>CADABRA_LLM_MODEL (a .gguf path) overrides the downloaded file, for the command line and tests.</summary>
    public static string LocalPath(this CorrectionModel m) =>
        Environment.GetEnvironmentVariable("CADABRA_LLM_MODEL") ?? Path.Combine(Directory, m.FileName());

    public static string PartPath(ModelPart part) => Path.Combine(Directory, part.Name);

    /// <summary>The parts still to download.</summary>
    public static List<ModelPart> Missing(this CorrectionModel m) => m.Parts().Where(p => !File.Exists(PartPath(p))).ToList();

    public static bool IsDownloaded(this CorrectionModel m) =>
        Environment.GetEnvironmentVariable("CADABRA_LLM_MODEL") != null ? File.Exists(m.LocalPath()) : m.Missing().Count == 0;
}

/// <summary>
/// Optional second pass that fixes misheard words from the sentence's context: a Qwen model run in this
/// process by llama.cpp (Vulkan where there is a GPU, otherwise the CPU). Nothing is sent anywhere; the only
/// network use is downloading the model, once, when the user clicks Download. Any failure, timeout or
/// implausible answer leaves the text as recognized.
/// </summary>
public sealed class Corrector : IDisposable
{
    public static readonly Corrector Shared = new();

    /// <summary>
    /// The Mac allows 8 s; a PC without a usable GPU runs the model on its CPU, so a little more.
    /// CADABRA_CORRECTION_TIMEOUT (seconds) overrides it, for the tests' tiny model on a slow runner.
    /// </summary>
    public static TimeSpan Timeout =>
        TimeSpan.FromSeconds(double.TryParse(Environment.GetEnvironmentVariable("CADABRA_CORRECTION_TIMEOUT"), out var s) ? s : 12);

    public enum State { Off, NeedsDownload, Downloading, Loading, Ready, Failed }

    public State Status { get; private set; } = State.Off;
    public double DownloadProgress { get; private set; }
    public string? Error { get; private set; }
    public event Action? Changed;

    readonly SemaphoreSlim gate = new(1, 1);
    IntPtr model, context, sampler;
    CorrectionModel? loaded;
    CorrectionModel? wanted;
    CancellationTokenSource? download;
    static bool backendReady;
    static Llama.LogCallback? logger;   // kept alive while llama.cpp holds it

    void Set(State state, string? error = null)
    {
        Status = state;
        Error = error;
        Changed?.Invoke();
    }

    /// <summary>Loads the model when correction is on and the file is here; frees it when off.</summary>
    public void Configure(bool enabled, CorrectionModel choice)
    {
        wanted = enabled ? choice : null;
        if (!enabled)
        {
            CancelDownload();
            Set(State.Off);
            _ = Task.Run(async () => { await gate.WaitAsync(); try { Unload(); } finally { gate.Release(); } });
            return;
        }
        if (Status == State.Downloading) return;
        if (!choice.IsDownloaded())
        {
            Set(State.NeedsDownload);
            _ = Task.Run(async () => { await gate.WaitAsync(); try { Unload(); } finally { gate.Release(); } });
            return;
        }
        Set(State.Loading);
        _ = Task.Run(async () =>
        {
            await gate.WaitAsync();
            string? error = null;
            try
            {
                if (loaded != choice)
                {
                    Unload();
                    error = Load(choice.LocalPath());
                    if (error == null) loaded = choice;
                }
            }
            finally { gate.Release(); }
            if (wanted != choice) return;
            if (error == null) Set(State.Ready); else Set(State.Failed, error);
        });
    }

    /// <summary>Loaded and not busy loading: correcting now won't wait behind a multi-GB load.</summary>
    public bool IsReady => Status == State.Ready;

    /// <summary>For the command line: loads a model file synchronously; returns the error, if any.</summary>
    public string? LoadForCommandLine(string path)
    {
        gate.Wait();
        try
        {
            var error = Load(path);
            if (error == null) { Status = State.Ready; loaded = CorrectionModel.Qwen4B; }
            return error;
        }
        finally { gate.Release(); }
    }

    // MARK: Downloading

    /// <summary>Only after the user clicked Download.</summary>
    /// <summary>Downloads the parts of <paramref name="choice"/> still missing, one after another, each checked against its SHA-256.</summary>
    public void StartDownload(CorrectionModel choice)
    {
        CancelDownload();
        var cancel = new CancellationTokenSource();
        download = cancel;
        DownloadProgress = 0;
        Set(State.Downloading);
        _ = Task.Run(async () =>
        {
            string? partial = null;
            try
            {
                System.IO.Directory.CreateDirectory(CorrectionModels.Directory);
                using var http = new HttpClient { Timeout = System.Threading.Timeout.InfiniteTimeSpan };
                long total = choice.Bytes(), done = total - choice.Missing().Sum(p => p.Bytes);
                foreach (var part in choice.Missing())
                {
                    partial = CorrectionModels.PartPath(part) + ".part";
                    using var response = await http.GetAsync(choice.Url(part), HttpCompletionOption.ResponseHeadersRead, cancel.Token);
                    response.EnsureSuccessStatusCode();
                    using var hasher = IncrementalHash.CreateHash(HashAlgorithmName.SHA256);
                    await using (var source = await response.Content.ReadAsStreamAsync(cancel.Token))
                    await using (var file = new FileStream(partial, FileMode.Create, FileAccess.Write, FileShare.None, 1 << 20, true))
                    {
                        var buffer = new byte[1 << 20];
                        long written = 0;
                        var lastReport = Stopwatch.StartNew();
                        int n;
                        while ((n = await source.ReadAsync(buffer, cancel.Token)) > 0)
                        {
                            hasher.AppendData(buffer, 0, n);
                            await file.WriteAsync(buffer.AsMemory(0, n), cancel.Token);
                            written += n;
                            if (lastReport.ElapsedMilliseconds > 250)
                            {
                                DownloadProgress = (double)(done + written) / total;
                                Changed?.Invoke();
                                lastReport.Restart();
                            }
                        }
                    }
                    var hash = Convert.ToHexStringLower(hasher.GetHashAndReset());
                    if (hash != part.Sha256)
                    {
                        File.Delete(partial);
                        download = null;
                        Set(State.Failed, S.T("下载的文件校验不对，已丢弃，请重新下载", "The download didn’t match its checksum and was discarded; please download again"));
                        return;
                    }
                    File.Move(partial, CorrectionModels.PartPath(part), overwrite: true);
                    partial = null;
                    done += part.Bytes;
                }
                download = null;
                if (wanted is { } w) { Status = State.Off; Configure(true, w); } else Set(State.Off);
            }
            catch (OperationCanceledException)
            {
                try { if (partial != null) File.Delete(partial); } catch (IOException) { }
            }
            catch (Exception e)
            {
                download = null;
                Log.Write($"model download failed: {e.Message}");
                Set(State.Failed, e.Message);
            }
        });
    }

    public void CancelDownload()
    {
        download?.Cancel();
        download = null;
        if (Status == State.Downloading) Set(wanted == null ? State.Off : State.NeedsDownload);
    }

    public void Dispose()
    {
        gate.Wait();
        try { Unload(); } finally { gate.Release(); }
    }

    // MARK: Correction

    /// <summary>
    /// <paramref name="learned"/>: the user's earlier fixes. <paramref name="keep"/>: words the answer may not take out.
    /// <paramref name="around"/>: the text around the cursor where this goes, for names and how they are written.
    /// </summary>
    public async Task<string> CorrectAsync(string text, string vocabulary, Hints learned = default, IReadOnlyList<string>? keep = null,
                                           FocusContext? around = null)
    {
        await gate.WaitAsync().ConfigureAwait(false);
        try
        {
            return await Task.Run(() => Run(text, vocabulary, learned, keep ?? [], around)).ConfigureAwait(false);
        }
        finally { gate.Release(); }
    }

    /// <summary>(system, user) for the model, from the core's <paramref name="op"/> (core/src/corrector.rs).</summary>
    static (string System, string User) PromptFor(string op, JsonObject request, FocusContext? around)
    {
        request["op"] = op;
        request["before"] = around?.Before ?? "";
        request["after"] = around?.After ?? "";
        var parts = CoreLib.Text(request);
        return (parts?["system"]?.GetValue<string>() ?? "", parts?["user"]?.GetValue<string>() ?? "");
    }

    string Run(string text, string vocabulary, Hints learned, IReadOnlyList<string> keep, FocusContext? around)
    {
        if (model == IntPtr.Zero) throw new InvalidOperationException("correction model not loaded");
        var vocab = Llama.llama_model_get_vocab(model);
        var (system, user) = PromptFor("correctPrompt", new JsonObject { ["text"] = text, ["vocabulary"] = vocabulary, ["sure"] = learned.Sure ?? "", ["once"] = learned.Once ?? "" }, around);
        int inputTokens = Tokenize(text, vocab).Length;
        var output = Generate(system, user, inputTokens * 2 + 64, Timeout);
        return Answer(output, text, keep) ?? throw new InvalidDataException("implausible correction");
    }

    // MARK: Translating into English

    /// <summary>Longer than a correction: the answer is a whole sentence in another language, maybe on the CPU.</summary>
    public static readonly TimeSpan TranslateTimeout = TimeSpan.FromSeconds(60);

    /// <summary>
    /// <paramref name="text"/> in English, whatever language it was said in. Same hints as a correction, so
    /// misheard names come out right; the text around the cursor shows how names are written there.
    /// </summary>
    public async Task<string> TranslateAsync(string text, string vocabulary, Hints learned = default, FocusContext? around = null)
    {
        await gate.WaitAsync().ConfigureAwait(false);
        try
        {
            return await Task.Run(() =>
            {
                if (model == IntPtr.Zero) throw new InvalidOperationException("correction model not loaded");
                var (system, user) = PromptFor("translatePrompt", new JsonObject { ["text"] = text, ["vocabulary"] = vocabulary, ["sure"] = learned.Sure ?? "" }, around);
                int tokens = Tokenize(text, Llama.llama_model_get_vocab(model)).Length;
                var output = Generate(system, user, Math.Min(2500, tokens * 4 + 100), TranslateTimeout);
                return Translation(output) ?? throw new InvalidDataException("not translated");
            }).ConfigureAwait(false);
        }
        finally { gate.Release(); }
    }

    /// <summary>The model's output as an English translation, or null when it left most of it in Chinese.</summary>
    public static string? Translation(string output) =>
        CoreLib.Text(new JsonObject { ["op"] = "translation", ["output"] = output })?.GetValue<string>();

    // MARK: Rewriting by voice

    /// <summary>A rewrite may take much longer than a correction: it can write paragraphs.</summary>
    public static readonly TimeSpan RewriteTimeout = TimeSpan.FromSeconds(90);

    /// <summary>
    /// Waits while the model loads (up to two minutes). Throws when correction is off, the model isn't
    /// downloaded or it failed to load.
    /// </summary>
    public async Task ReadyAsync(CancellationToken cancel = default)
    {
        var clock = Stopwatch.StartNew();
        while (clock.Elapsed < TimeSpan.FromSeconds(120))
        {
            switch (Status)
            {
                case State.Ready: return;
                case State.Loading: await Task.Delay(100, cancel).ConfigureAwait(false); break;
                default: throw new InvalidOperationException(Error ?? S.T("纠错模型没有加载", "The correction model isn’t loaded"));
            }
        }
        throw new TimeoutException(S.T("纠错模型加载太久", "The correction model took too long to load"));
    }

    /// <summary><paramref name="selection"/> rewritten as <paramref name="instruction"/> says, or with no selection, new text for the cursor.</summary>
    public async Task<string> RewriteAsync(string? selection, string instruction, FocusContext? context)
    {
        await gate.WaitAsync().ConfigureAwait(false);
        try
        {
            return await Task.Run(() =>
            {
                if (model == IntPtr.Zero) throw new InvalidOperationException("correction model not loaded");
                var vocab = Llama.llama_model_get_vocab(model);
                var (system, user) = PromptFor("rewritePrompt", new JsonObject { ["selection"] = selection ?? "", ["instruction"] = instruction }, context);
                int maxTokens = string.IsNullOrEmpty(selection) ? 800 : Math.Min(2500, Tokenize(selection, vocab).Length * 3 + 200);
                var text = CleanRewrite(Generate(system, user, maxTokens, RewriteTimeout));
                return text.Length > 0 ? text : throw new InvalidDataException("empty rewrite");
            }).ConfigureAwait(false);
        }
        finally { gate.Release(); }
    }

    /// <summary>The answer without thinking, tags, a code fence or quotes around the whole of it.</summary>
    public static string CleanRewrite(string output) =>
        CoreLib.Text(new JsonObject { ["op"] = "cleanRewrite", ["output"] = output })?.GetValue<string>() ?? output;

    /// <summary>Greedy generation from the model's chat template, up to <paramref name="maxTokens"/> or the end of the answer.</summary>
    unsafe string Generate(string system, string user, int maxTokens, TimeSpan timeout)
    {
        var vocab = Llama.llama_model_get_vocab(model);
        var tokens = Tokenize(Prompt(system, user), vocab);
        if (tokens.Length + maxTokens >= Llama.llama_n_ctx(context)) throw new InvalidDataException("too long");
        var deadline = Stopwatch.StartNew();
        Llama.llama_memory_clear(Llama.llama_get_memory(context), true);
        Llama.llama_sampler_reset(sampler);
        byte* batch = stackalloc byte[Llama.ParamsSize];
        fixed (int* p = tokens)
        {
            Llama.llama_batch_get_one(batch, p, tokens.Length);
            if (Llama.llama_decode(context, batch) != 0) throw new InvalidOperationException("decode failed");
        }
        var output = new List<byte>();
        byte* piece = stackalloc byte[256];
        for (int i = 0; i < maxTokens; i++)
        {
            if (deadline.Elapsed > timeout) throw new TimeoutException("correction timed out");
            int token = Llama.llama_sampler_sample(sampler, context, -1);
            if (Llama.llama_vocab_is_eog(vocab, token)) break;
            int n = Llama.llama_token_to_piece(vocab, token, piece, 256, 0, false);
            for (int k = 0; k < n; k++) output.Add(piece[k]);
            Llama.llama_batch_get_one(batch, &token, 1);
            if (Llama.llama_decode(context, batch) != 0) throw new InvalidOperationException("decode failed");
        }
        return Encoding.UTF8.GetString([.. output]);
    }

    /// <summary>The model's own chat template, with thinking switched off for templates that have it.</summary>
    unsafe string Prompt(string system, string user)
    {
        var template = Llama.llama_model_chat_template(model, IntPtr.Zero);
        // Qwen4's template opens with a system turn of its own that sets the reasoning effort, and with it off
        // closes the thinking at once (no newlines); llama.cpp's built-in templates don't know it.
        if (template != IntPtr.Zero && (Marshal.PtrToStringUTF8(template) ?? "").Contains("Reasoning effort is set to ", StringComparison.Ordinal))
            return QwenFourPrompt(system, user);
        var strings = new[] { Llama.Utf8("system"), Llama.Utf8(system), Llama.Utf8("user"), Llama.Utf8(user) };
        try
        {
            Llama.ChatMessage* messages = stackalloc Llama.ChatMessage[2];
            messages[0] = new Llama.ChatMessage { Role = strings[0], Content = strings[1] };
            messages[1] = new Llama.ChatMessage { Role = strings[2], Content = strings[3] };
            var buffer = new byte[8192];
            int n;
            fixed (byte* b = buffer) n = Llama.llama_chat_apply_template(template, messages, 2, true, b, buffer.Length);
            if (n > buffer.Length)
            {
                buffer = new byte[n + 1];
                fixed (byte* b = buffer) n = Llama.llama_chat_apply_template(template, messages, 2, true, b, buffer.Length);
            }
            if (n <= 0)
                return CoreLib.Text(new JsonObject { ["op"] = "chatmlPrompt", ["system"] = system, ["user"] = user })?.GetValue<string>() ?? "";
            var text = Encoding.UTF8.GetString(buffer, 0, n);
            if (template != IntPtr.Zero && (Marshal.PtrToStringUTF8(template) ?? "").Contains("<think>")) text += "<think>\n\n</think>\n\n";
            return text;
        }
        finally
        {
            foreach (var s in strings) Marshal.FreeHGlobal(s);
        }
    }

    public static string QwenFourPrompt(string system, string user) =>
        CoreLib.Text(new JsonObject { ["op"] = "qwenFourPrompt", ["system"] = system, ["user"] = user })?.GetValue<string>() ?? "";

    static unsafe int[] Tokenize(string text, IntPtr vocab)
    {
        var utf8 = Encoding.UTF8.GetBytes(text);
        var tokens = new int[utf8.Length + 16];
        int n;
        fixed (byte* t = utf8)
        {
            fixed (int* p = tokens) n = Llama.llama_tokenize(vocab, t, utf8.Length, p, tokens.Length, false, true);
            if (n < 0)
            {
                tokens = new int[-n];
                fixed (int* p = tokens) n = Llama.llama_tokenize(vocab, t, utf8.Length, p, tokens.Length, false, true);
            }
        }
        return tokens[..Math.Max(n, 0)];
    }

    // MARK: Loading (under the gate)

    unsafe string? Load(string path)
    {
        try
        {
            if (!backendReady)
            {
                // llama.cpp's warnings and errors go to Cadabra's log (it says why a model didn't load); the rest is dropped.
                logger = (level, text, _) =>
                {
                    if (level is not (3 or 4)) return;
                    var line = Marshal.PtrToStringUTF8(text)?.TrimEnd();
                    if (!string.IsNullOrEmpty(line)) Log.Write($"llama.cpp: {line}");
                };
                Llama.llama_log_set(Marshal.GetFunctionPointerForDelegate(logger), IntPtr.Zero);
                Llama.ggml_backend_load_all_from_path(AppContext.BaseDirectory.TrimEnd('\\', '/'));
                Llama.llama_backend_init();
                backendReady = true;
            }
            var info = GgufInfo.Read(path);
            long gpuFree = GpuMemory(out var gpus);
            Log.Write($"correction model: {info?.Architecture ?? "?"}, {info?.Blocks ?? 0} layers, {(info?.Bytes ?? 0) / 1e9:0.0} GB; " +
                      (gpus.Length > 0 ? $"GPU {gpus}, {gpuFree / 1e9:0.0} GB free" : "no GPU"));
            var pathBytes = Encoding.UTF8.GetBytes(path + "\0");
            foreach (var plan in LoadPlan.For(info, gpuFree))
            {
                if (TryLoad(pathBytes, plan))
                {
                    Log.Write($"correction model loaded {plan}");
                    sampler = Llama.llama_sampler_chain_init(0);
                    Llama.llama_sampler_chain_add(sampler, Llama.llama_sampler_init_greedy());
                    return null;
                }
                Log.Write($"correction model didn't load {plan}");
            }
            return S.T("纠错模型加载失败（原因见日志）", "Could not load the correction model (the log says why)");
        }
        catch (Exception e) when (e is DllNotFoundException or EntryPointNotFoundException or BadImageFormatException)
        {
            Log.Write($"llama.cpp unavailable: {e.Message}");
            return S.T("找不到 llama.cpp 运行库", "llama.cpp is missing") + $" ({e.Message})";
        }
    }

    /// <summary>The model and its context <paramref name="plan"/>'s way; false (and nothing loaded) when either fails.</summary>
    unsafe bool TryLoad(byte[] path, LoadPlan plan)
    {
        byte* modelParams = stackalloc byte[Llama.ParamsSize];
        Llama.llama_model_default_params(modelParams);
        *(int*)(modelParams + Llama.ModelGpuLayersOffset) = plan.GpuLayers;
        IntPtr pattern = IntPtr.Zero, overrides = IntPtr.Zero;
        try
        {
            if (plan.ExpertsOnCpu)
            {
                // { "_exps", CPU buffer type }, { NULL, NULL }: every expert tensor stays in system memory.
                pattern = Llama.Utf8("_exps");
                overrides = Marshal.AllocHGlobal(4 * IntPtr.Size);
                var cpu = Llama.ggml_backend_dev_buffer_type(Llama.ggml_backend_dev_by_type(0));
                Marshal.WriteIntPtr(overrides, 0, pattern);
                Marshal.WriteIntPtr(overrides, IntPtr.Size, cpu);
                Marshal.WriteIntPtr(overrides, 2 * IntPtr.Size, IntPtr.Zero);
                Marshal.WriteIntPtr(overrides, 3 * IntPtr.Size, IntPtr.Zero);
                *(IntPtr*)(modelParams + Llama.ModelOverridesOffset) = overrides;
            }
            fixed (byte* p = path) model = Llama.llama_model_load_from_file(p, modelParams);
        }
        finally
        {
            if (overrides != IntPtr.Zero) Marshal.FreeHGlobal(overrides);
            if (pattern != IntPtr.Zero) Marshal.FreeHGlobal(pattern);
        }
        if (model == IntPtr.Zero) return false;
        byte* contextParams = stackalloc byte[Llama.ParamsSize];
        Llama.llama_context_default_params(contextParams);
        *(uint*)(contextParams + Llama.ContextNCtxOffset) = 4096;
        *(uint*)(contextParams + Llama.ContextNBatchOffset) = 4096;
        context = Llama.llama_init_from_model(model, contextParams);
        if (context != IntPtr.Zero) return true;
        Llama.llama_model_free(model);
        model = IntPtr.Zero;
        return false;
    }

    /// <summary>
    /// Free memory on the GPUs llama.cpp will use: the dedicated ones, or where there is none, the integrated
    /// ones (which share system memory). <paramref name="names"/> describes them for the log.
    /// </summary>
    static unsafe long GpuMemory(out string names)
    {
        long dedicated = 0, integrated = 0;
        var found = new List<string>();
        for (nuint i = 0; i < Llama.ggml_backend_dev_count(); i++)
        {
            var device = Llama.ggml_backend_dev_get(i);
            int type = Llama.ggml_backend_dev_type(device);
            if (type is not (1 or 2)) continue;
            nuint free = 0, total = 0;
            Llama.ggml_backend_dev_memory(device, &free, &total);
            if (type == 1) dedicated += (long)free; else integrated += (long)free;
            found.Add($"{Marshal.PtrToStringUTF8(Llama.ggml_backend_dev_description(device))} ({(long)free / 1e9:0.0}/{(long)total / 1e9:0.0} GB)");
        }
        names = string.Join(", ", found);
        return dedicated > 0 ? dedicated : integrated;
    }

    void Unload()
    {
        if (sampler != IntPtr.Zero) Llama.llama_sampler_free(sampler);
        if (context != IntPtr.Zero) Llama.llama_free(context);
        if (model != IntPtr.Zero) Llama.llama_model_free(model);
        sampler = context = model = IntPtr.Zero;
        loaded = null;
    }

    // MARK: Checking the answer

    /// <summary>
    /// The model's output as a correction of <paramref name="text"/>, or null when it is something else. Changes that
    /// don't look like fixing a mishearing are undone, and so is one that takes out one of the <paramref name="keep"/> words.
    /// </summary>
    public static string? Answer(string output, string text, IReadOnlyList<string>? keep = null) =>
        CoreLib.Text(new JsonObject
        {
            ["op"] = "answer", ["output"] = output, ["text"] = text, ["keep"] = new JsonArray([.. (keep ?? []).Select(k => (JsonNode)k)]),
        })?.GetValue<string>();

    /// <summary>Only a model that takes more than a third of the memory is put to rest.</summary>
    public static bool Rests(ulong modelBytes, ulong memory) => modelBytes > memory / 3;
}

/// <summary>
/// Translate into English, as a dictation goes through it: corrected first, exactly as without translation, then
/// the corrected sentence translated; if that fails, the text goes in untranslated. The model steps are passed in.
/// </summary>
public sealed record EnglishDictation(string? Corrected, string? Translated, bool Failed)
{
    /// <summary>What gets typed.</summary>
    public string Text(string recognized) => Translated ?? Corrected ?? recognized;

    /// <summary>The user's edits to what was typed are mishearings to learn from, unless it's a translation (not what was said).</summary>
    public static bool Learnable(string? translated) => translated == null;

    /// <summary><paramref name="translating"/> is told the sentence being translated when correction changed it. Cancelling goes through.</summary>
    public static async Task<EnglishDictation> MakeAsync(string recognized, Func<Task> ready, Func<string, Task<string>> correct,
                                                         Func<string, Task<string>> translate, Action<string>? translating = null)
    {
        string? corrected = null;
        try
        {
            await ready();
            try { corrected = await correct(recognized); }
            catch (OperationCanceledException) { throw; }
            catch (Exception e) { Log.Write($"correction left the text as it was: {e.GetType().Name}"); }
            var source = corrected ?? recognized;
            if (source != recognized) translating?.Invoke(source);
            return new(corrected, await translate(source), false);
        }
        catch (OperationCanceledException) { throw; }
        catch (Exception e)
        {
            Log.Write($"translation left the text in Chinese: {e.GetType().Name}");
            return new(corrected, null, true);
        }
    }
}
