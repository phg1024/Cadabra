using System.Runtime.InteropServices;

namespace Cadabra.App;

/// <summary>
/// Records the microphone as 16 kHz mono through waveIn (the system converts from whatever the microphone
/// gives). CADABRA_TEST_AUDIO=file.wav plays that file instead, in real time, for the tests on machines
/// without a microphone.
/// </summary>
internal sealed class AudioRecorder
{
    const int Rate = AsrEngine.SampleRate;
    const int BufferSamples = Rate / 10;   // 100 ms
    const int Buffers = 4;
    const uint CALLBACK_EVENT = 0x50000;

    readonly object gate = new();
    readonly List<float> samples = [];
    IntPtr handle;
    IntPtr[] headers = [];
    Thread? worker;
    AutoResetEvent? signal;
    volatile bool recording;
    System.Threading.Timer? fake;

    /// <summary>A level 0…1 every 100 ms, on a worker thread.</summary>
    public Action<float>? OnLevel;

    public static List<string> Devices()
    {
        var list = new List<string>();
        uint n = Native.waveInGetNumDevs();
        for (uint i = 0; i < n; i++)
            if (Native.waveInGetDevCaps(i, out var caps, (uint)Marshal.SizeOf<Native.WAVEINCAPS>()) == 0) list.Add(caps.szPname);
        return list;
    }

    public void Start(string deviceName)
    {
        lock (gate) samples.Clear();
        recording = true;
        if (Environment.GetEnvironmentVariable("CADABRA_TEST_AUDIO") is { } file)
        {
            StartFake(AudioFile.Load16kMono(file));
            return;
        }
        int device = Native.WAVE_MAPPER;
        if (deviceName.Length > 0)
        {
            int i = Devices().IndexOf(deviceName);
            if (i >= 0) device = i;
        }
        var format = new Native.WAVEFORMATEX
        {
            wFormatTag = 1, nChannels = 1, nSamplesPerSec = Rate, nAvgBytesPerSec = Rate * 2, nBlockAlign = 2, wBitsPerSample = 16,
        };
        signal = new AutoResetEvent(false);
        uint flags = CALLBACK_EVENT | (device == Native.WAVE_MAPPER ? 0 : Native.WAVE_MAPPED);
        uint result = waveInOpenEvent(out handle, device, ref format, signal.SafeWaitHandle.DangerousGetHandle(), IntPtr.Zero, flags);
        if (result != 0)
        {
            recording = false;
            throw new InvalidOperationException(S.T($"打不开麦克风（错误 {result}）", $"Couldn’t open the microphone (error {result})"));
        }
        headers = new IntPtr[Buffers];
        int headerSize = Marshal.SizeOf<Native.WAVEHDR>();
        for (int i = 0; i < Buffers; i++)
        {
            var header = new Native.WAVEHDR { lpData = Marshal.AllocHGlobal(BufferSamples * 2), dwBufferLength = BufferSamples * 2 };
            headers[i] = Marshal.AllocHGlobal(headerSize);
            Marshal.StructureToPtr(header, headers[i], false);
            Native.waveInPrepareHeader(handle, headers[i], (uint)headerSize);
            Native.waveInAddBuffer(handle, headers[i], (uint)headerSize);
        }
        worker = new Thread(Pump) { IsBackground = true, Name = "Cadabra microphone" };
        worker.Start();
        Native.waveInStart(handle);
    }

    [DllImport("winmm.dll", EntryPoint = "waveInOpen")]
    static extern uint waveInOpenEvent(out IntPtr handle, int deviceId, ref Native.WAVEFORMATEX format, IntPtr callback, IntPtr instance, uint flags);

    /// <summary>Takes finished buffers, keeps their samples, and hands them back to the driver.</summary>
    void Pump()
    {
        int headerSize = Marshal.SizeOf<Native.WAVEHDR>();
        while (recording)
        {
            signal!.WaitOne(200);
            foreach (var h in headers)
            {
                var header = Marshal.PtrToStructure<Native.WAVEHDR>(h);
                if ((header.dwFlags & Native.WHDR_DONE) == 0) continue;
                int count = (int)header.dwBytesRecorded / 2;
                var chunk = new float[count];
                unsafe
                {
                    var data = (short*)header.lpData;
                    for (int i = 0; i < count; i++) chunk[i] = data[i] / 32768f;
                }
                Add(chunk);
                // Taken: Stop mustn't count it again.
                header.dwFlags &= ~Native.WHDR_DONE;
                header.dwBytesRecorded = 0;
                Marshal.StructureToPtr(header, h, false);
                if (!recording) continue;
                Native.waveInAddBuffer(handle, h, (uint)headerSize);
            }
        }
    }

    void Add(float[] chunk)
    {
        lock (gate) samples.AddRange(chunk);
        if (chunk.Length == 0) return;
        double sum = 0;
        foreach (var v in chunk) sum += v * v;
        // Roughly perceived loudness: −50 dB is silence, −10 dB loud.
        double db = 10 * Math.Log10(sum / chunk.Length + 1e-12);
        OnLevel?.Invoke((float)Math.Clamp((db + 50) / 40, 0, 1));
    }

    void StartFake(float[] audio)
    {
        int at = 0;
        fake = new System.Threading.Timer(_ =>
        {
            if (!recording) return;
            int n = Math.Min(BufferSamples, audio.Length - at);
            // Past the end of the file: silence, as a quiet room would give.
            Add(n > 0 ? audio[at..(at + n)] : new float[BufferSamples]);
            at += Math.Max(n, 0);
        }, null, 100, 100);
    }

    /// <summary>The last <paramref name="seconds"/> of what has been recorded so far.</summary>
    public float[] Recent(double seconds)
    {
        lock (gate)
        {
            int n = Math.Min(samples.Count, (int)(seconds * Rate));
            return samples.GetRange(samples.Count - n, n).ToArray();
        }
    }

    public float[] Stop()
    {
        if (!recording) return [];
        recording = false;
        if (fake != null)
        {
            fake.Dispose();
            fake = null;
            // The rest of the file at once: the test pressed and released the key without waiting for it.
            if (Environment.GetEnvironmentVariable("CADABRA_TEST_AUDIO") is { } file)
                lock (gate) { var all = AudioFile.Load16kMono(file); samples.Clear(); samples.AddRange(all); }
        }
        else if (handle != IntPtr.Zero)
        {
            // The worker first, so it queues no more buffers; then the driver hands back the ones still queued.
            signal?.Set();
            worker?.Join(1000);
            Native.waveInReset(handle);
            int headerSize = Marshal.SizeOf<Native.WAVEHDR>();
            foreach (var h in headers)
            {
                var header = Marshal.PtrToStructure<Native.WAVEHDR>(h);
                if ((header.dwFlags & Native.WHDR_DONE) != 0 && header.dwBytesRecorded > 0)
                {
                    var chunk = new float[header.dwBytesRecorded / 2];
                    unsafe { var data = (short*)header.lpData; for (int i = 0; i < chunk.Length; i++) chunk[i] = data[i] / 32768f; }
                    lock (gate) samples.AddRange(chunk);
                }
                Native.waveInUnprepareHeader(handle, h, (uint)headerSize);
                Marshal.FreeHGlobal(header.lpData);
                Marshal.FreeHGlobal(h);
            }
            Native.waveInClose(handle);
            handle = IntPtr.Zero;
            headers = [];
            signal?.Dispose();
            signal = null;
        }
        lock (gate) return [.. samples];
    }
}
