using System.Runtime.InteropServices;
using System.Text;

namespace Cadabra;

/// <summary>
/// The few llama.cpp calls correction needs, against llama.dll from llama.cpp's own Windows release
/// (pinned in fetch-deps.ps1).
///
/// llama.cpp's parameter structs grow from release to release, so they are not declared here. On x64
/// Windows a struct bigger than 8 bytes is returned through a pointer the caller passes first, and passed
/// as a pointer to the caller's copy; so each struct is an opaque buffer (with room to spare) that only
/// has the fields Cadabra sets written into it, at offsets that have stayed put for a long time.
/// </summary>
internal static unsafe partial class Llama
{
    const string Lib = "llama";
    const string Ggml = "ggml";
    const string GgmlBase = "ggml-base";

    /// <summary>Room for llama_model_params, llama_context_params and llama_batch, whatever their size.</summary>
    public const int ParamsSize = 1024;

    // llama_model_params: devices (pointer), tensor_buft_overrides (pointer), n_gpu_layers (int32).
    public const int ModelOverridesOffset = 8;
    public const int ModelGpuLayersOffset = 16;
    // llama_context_params: n_ctx (uint32), n_batch (uint32), ...
    public const int ContextNCtxOffset = 0;
    public const int ContextNBatchOffset = 4;

    [UnmanagedFunctionPointer(CallingConvention.Cdecl)]
    public delegate void LogCallback(int level, IntPtr text, IntPtr userData);

    [LibraryImport(Ggml, StringMarshalling = StringMarshalling.Utf8)]
    public static partial void ggml_backend_load_all_from_path(string dirPath);

    // Devices (after ggml_backend_load_all_from_path). Types: 0 CPU, 1 GPU, 2 integrated GPU, 3 accelerator.
    [LibraryImport(Ggml)]
    public static partial nuint ggml_backend_dev_count();

    [LibraryImport(Ggml)]
    public static partial IntPtr ggml_backend_dev_get(nuint index);

    [LibraryImport(Ggml)]
    public static partial IntPtr ggml_backend_dev_by_type(int type);

    [LibraryImport(GgmlBase)]
    public static partial int ggml_backend_dev_type(IntPtr device);

    [LibraryImport(GgmlBase)]
    public static partial IntPtr ggml_backend_dev_description(IntPtr device);

    [LibraryImport(GgmlBase)]
    public static partial void ggml_backend_dev_memory(IntPtr device, nuint* free, nuint* total);

    [LibraryImport(GgmlBase)]
    public static partial IntPtr ggml_backend_dev_buffer_type(IntPtr device);

    [LibraryImport(Lib)]
    public static partial void llama_backend_init();

    [LibraryImport(Lib)]
    public static partial void llama_log_set(IntPtr callback, IntPtr userData);

    // Struct returns: the hidden result pointer comes first (x64 Windows).
    [LibraryImport(Lib)]
    public static partial IntPtr llama_model_default_params(byte* result);

    [LibraryImport(Lib)]
    public static partial IntPtr llama_context_default_params(byte* result);

    [LibraryImport(Lib)]
    public static partial IntPtr llama_model_load_from_file(byte* path, byte* modelParams);

    [LibraryImport(Lib)]
    public static partial IntPtr llama_init_from_model(IntPtr model, byte* contextParams);

    [LibraryImport(Lib)]
    public static partial void llama_model_free(IntPtr model);

    [LibraryImport(Lib)]
    public static partial void llama_free(IntPtr context);

    [LibraryImport(Lib)]
    public static partial IntPtr llama_model_get_vocab(IntPtr model);

    [LibraryImport(Lib)]
    public static partial IntPtr llama_model_chat_template(IntPtr model, IntPtr name);

    [LibraryImport(Lib)]
    public static partial int llama_chat_apply_template(IntPtr template, ChatMessage* chat, nuint count,
        [MarshalAs(UnmanagedType.U1)] bool addAssistant, byte* buffer, int length);

    [LibraryImport(Lib)]
    public static partial int llama_tokenize(IntPtr vocab, byte* text, int textLength, int* tokens, int maxTokens,
        [MarshalAs(UnmanagedType.U1)] bool addSpecial, [MarshalAs(UnmanagedType.U1)] bool parseSpecial);

    [LibraryImport(Lib)]
    public static partial int llama_token_to_piece(IntPtr vocab, int token, byte* buffer, int length, int lstrip,
        [MarshalAs(UnmanagedType.U1)] bool special);

    [LibraryImport(Lib)]
    public static partial uint llama_n_ctx(IntPtr context);

    [LibraryImport(Lib)]
    public static partial IntPtr llama_get_memory(IntPtr context);

    [LibraryImport(Lib)]
    public static partial void llama_memory_clear(IntPtr memory, [MarshalAs(UnmanagedType.U1)] bool data);

    [LibraryImport(Lib)]
    public static partial IntPtr llama_batch_get_one(byte* result, int* tokens, int count);

    [LibraryImport(Lib)]
    public static partial int llama_decode(IntPtr context, byte* batch);

    [LibraryImport(Lib)]
    [return: MarshalAs(UnmanagedType.U1)]
    public static partial bool llama_vocab_is_eog(IntPtr vocab, int token);

    // llama_sampler_chain_params is one bool: passed in a register.
    [LibraryImport(Lib)]
    public static partial IntPtr llama_sampler_chain_init(byte noPerf);

    [LibraryImport(Lib)]
    public static partial void llama_sampler_chain_add(IntPtr chain, IntPtr sampler);

    [LibraryImport(Lib)]
    public static partial IntPtr llama_sampler_init_greedy();

    [LibraryImport(Lib)]
    public static partial void llama_sampler_reset(IntPtr sampler);

    [LibraryImport(Lib)]
    public static partial int llama_sampler_sample(IntPtr sampler, IntPtr context, int index);

    [LibraryImport(Lib)]
    public static partial void llama_sampler_free(IntPtr sampler);

    [StructLayout(LayoutKind.Sequential)]
    public struct ChatMessage
    {
        public IntPtr Role;
        public IntPtr Content;
    }

    /// <summary>NUL-terminated UTF-8 in unmanaged memory; free with Marshal.FreeHGlobal.</summary>
    public static IntPtr Utf8(string s)
    {
        var bytes = Encoding.UTF8.GetBytes(s);
        var p = Marshal.AllocHGlobal(bytes.Length + 1);
        Marshal.Copy(bytes, 0, p, bytes.Length);
        Marshal.WriteByte(p, bytes.Length, 0);
        return p;
    }
}
