using System.Runtime.InteropServices;
using System.Text;
using System.Text.Json;
using System.Text.Json.Nodes;

namespace Cadabra;

/// <summary>
/// Calls into the shared core (Rust, core/ at the top of the repository; cadabra_core.dll next to the app): a JSON
/// request in, a JSON answer out. The Mac version makes the same calls, so both decide the same way.
/// See docs/rust-core.md.
/// </summary>
internal static class CoreLib
{
    const string Dll = "cadabra_core";

    [DllImport(Dll, CallingConvention = CallingConvention.Cdecl)] static extern IntPtr cadabra_core_version();
    [DllImport(Dll, CallingConvention = CallingConvention.Cdecl)] static extern void cadabra_free_string(IntPtr s);
    [DllImport(Dll, CallingConvention = CallingConvention.Cdecl)] internal static extern IntPtr cadabra_keys_new();
    [DllImport(Dll, CallingConvention = CallingConvention.Cdecl)] internal static extern void cadabra_keys_free(IntPtr keys);
    [DllImport(Dll, CallingConvention = CallingConvention.Cdecl)] internal static extern IntPtr cadabra_keys_handle(IntPtr keys, byte[] request);
    [DllImport(Dll, CallingConvention = CallingConvention.Cdecl)] internal static extern IntPtr cadabra_dictations_new();
    [DllImport(Dll, CallingConvention = CallingConvention.Cdecl)] internal static extern void cadabra_dictations_free(IntPtr dictations);
    [DllImport(Dll, CallingConvention = CallingConvention.Cdecl)] internal static extern IntPtr cadabra_dictations_handle(IntPtr dictations, byte[] request);
    [DllImport(Dll, CallingConvention = CallingConvention.Cdecl)] internal static extern IntPtr cadabra_text(byte[] request);
    [DllImport(Dll, CallingConvention = CallingConvention.Cdecl)] internal static extern IntPtr cadabra_hotwords_new(byte[] request);
    [DllImport(Dll, CallingConvention = CallingConvention.Cdecl)] internal static extern void cadabra_hotwords_free(IntPtr hotwords);
    [DllImport(Dll, CallingConvention = CallingConvention.Cdecl)] [return: MarshalAs(UnmanagedType.U1)]
    internal static extern bool cadabra_hotwords_is_empty(IntPtr hotwords);
    [DllImport(Dll, CallingConvention = CallingConvention.Cdecl)]
    internal static extern unsafe IntPtr cadabra_hotwords_decode(IntPtr hotwords, float* logp, nuint frames, nuint vocabulary, nuint blank);

    [DllImport(Dll, CallingConvention = CallingConvention.Cdecl)]
    internal static extern unsafe IntPtr cadabra_pieces(float* samples, nuint count);
    [DllImport(Dll, CallingConvention = CallingConvention.Cdecl)]
    internal static extern unsafe IntPtr cadabra_ctc_times(float* logp, nuint frames, nuint vocabulary, nuint blank, nuint* tokens, nuint count);

    /// <summary>A function of the core that answers a JSON value (or null) as text: that value, parsed.</summary>
    internal static JsonNode? Answer(IntPtr answer)
    {
        if (answer == IntPtr.Zero) return null;
        try { return JsonNode.Parse(Marshal.PtrToStringUTF8(answer) ?? "null"); }
        catch (JsonException) { return null; }
        finally { cadabra_free_string(answer); }
    }

    public static string Version => Marshal.PtrToStringUTF8(cadabra_core_version()) ?? "?";

    internal static void FreeString(IntPtr s) => cadabra_free_string(s);

    /// <summary>Null when the core didn't understand the request (logged): a bug, never the user's doing.</summary>
    public static JsonObject? Call(JsonObject request, Func<byte[], IntPtr> function)
    {
        var bytes = Encoding.UTF8.GetBytes(request.ToJsonString() + "\0");
        var answer = function(bytes);
        if (answer == IntPtr.Zero) return null;
        try
        {
            var reply = JsonNode.Parse(Marshal.PtrToStringUTF8(answer) ?? "") as JsonObject;
            if (reply?["error"] is JsonNode error)
            {
                Log.Write($"core: {error.GetValue<string>()}");
                return null;
            }
            return reply;
        }
        catch (JsonException) { return null; }
        finally { cadabra_free_string(answer); }
    }

    /// <summary>One piece of text logic (cadabra_text, ops in core/src/ffi.rs): {"op": "fixes", ...} → its result.</summary>
    public static JsonNode? Text(JsonObject request) => Call(request, cadabra_text)?["result"];
}
