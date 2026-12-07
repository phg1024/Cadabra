using System.Diagnostics;
using System.IO.Compression;
using System.Net;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;

namespace Cadabra;

/// <summary>A release on GitHub: its version, page, and the Windows zip with the SHA-256 GitHub lists for it.</summary>
public sealed record UpdateRelease(string Version, string Page, string? ZipUrl, string? Sha256);

/// <summary>
/// Checks GitHub for a newer release, only when the user clicks Check for Updates or turned on the weekly
/// check. A newer one is downloaded in the background and checked against the SHA-256 GitHub lists for it,
/// then unpacked next to the models; nothing is replaced until the user clicks Restart and Update. Then a
/// small script waits for Cadabra to quit, copies the new files over the program folder and starts it again.
/// Settings, history and models live elsewhere (%APPDATA%, %LOCALAPPDATA%), so they stay.
/// </summary>
public sealed class Updater
{
    public static readonly Updater Shared = new();

    /// <summary>CADABRA_UPDATE_FEED: another address, or a JSON file in the same form (for the tests).</summary>
    public static string Feed =>
        Environment.GetEnvironmentVariable("CADABRA_UPDATE_FEED") ?? "https://api.github.com/repos/phg1024/Cadabra/releases/latest";

    public enum State { Idle, Checking, UpToDate, Downloading, Ready, Failed }

    public State Status { get; private set; } = State.Idle;
    public UpdateRelease? Release { get; private set; }
    public double Progress { get; private set; }
    public string? Error { get; private set; }
    /// <summary>The unpacked new version, once Ready.</summary>
    public string? ReadyFolder { get; private set; }
    public event Action? Changed;

    public static string Folder => Path.Combine(Paths.Local, "Updates");
    static string PendingFile => Path.Combine(Folder, "pending.txt");

    public static string Current =>
        (System.Reflection.Assembly.GetEntryAssembly()?.GetName().Version ?? new Version(0, 0, 0)).ToString(3);

    void Set(State state, string? error = null)
    {
        Status = state;
        Error = error;
        Changed?.Invoke();
    }

    /// <summary>1.10.0 is newer than 1.9.2; missing parts count as 0.</summary>
    public static bool IsNewer(string candidate, string current)
    {
        int[] Parts(string v) => v.TrimStart('v', 'V').Split('.').Select(p => int.TryParse(p, out var n) ? n : 0).ToArray();
        var (a, b) = (Parts(candidate), Parts(current));
        for (int i = 0; i < Math.Max(a.Length, b.Length); i++)
        {
            int x = i < a.Length ? a[i] : 0, y = i < b.Length ? b[i] : 0;
            if (x != y) return x > y;
        }
        return false;
    }

    /// <summary>The release in GitHub's "latest release" answer, with its Windows zip if it has one.</summary>
    public static UpdateRelease? Parse(string json)
    {
        try
        {
            using var doc = JsonDocument.Parse(json);
            var root = doc.RootElement;
            var tag = root.GetProperty("tag_name").GetString();
            if (string.IsNullOrEmpty(tag)) return null;
            var version = tag.TrimStart('v', 'V');
            var page = root.TryGetProperty("html_url", out var p) ? p.GetString() ?? "" : "";
            string? zip = null, sha = null;
            if (root.TryGetProperty("assets", out var assets))
            {
                foreach (var asset in assets.EnumerateArray())
                {
                    var name = asset.GetProperty("name").GetString() ?? "";
                    if (!name.EndsWith("-windows-x64.zip", StringComparison.OrdinalIgnoreCase)) continue;
                    zip = asset.TryGetProperty("browser_download_url", out var u) ? u.GetString() : null;
                    var digest = asset.TryGetProperty("digest", out var d) ? d.GetString() : null;
                    if (digest != null && digest.StartsWith("sha256:", StringComparison.Ordinal) && digest.Length == 7 + 64)
                        sha = digest[7..].ToLowerInvariant();
                    break;
                }
            }
            return new UpdateRelease(version, page, zip, sha);
        }
        catch (Exception e) when (e is JsonException or KeyNotFoundException or InvalidOperationException)
        {
            return null;
        }
    }

    static HttpClient Client(TimeSpan timeout)
    {
        var http = new HttpClient { Timeout = timeout };
        http.DefaultRequestHeaders.UserAgent.ParseAdd($"Cadabra/{Current}");
        http.DefaultRequestHeaders.Accept.ParseAdd("application/vnd.github+json");
        return http;
    }

    /// <summary>
    /// Asks for the latest release; a newer one is downloaded. <paramref name="manual"/>: the user clicked, so
    /// failures are shown; the weekly check fails quietly (it is in the log).
    /// </summary>
    public async Task CheckAsync(bool manual)
    {
        if (Status is State.Checking or State.Downloading) return;
        if (Status == State.Ready) { Changed?.Invoke(); return; }
        Set(State.Checking);
        UpdateRelease? release;
        try
        {
            string json;
            if (File.Exists(Feed)) json = await File.ReadAllTextAsync(Feed);
            else
            {
                using var http = Client(TimeSpan.FromSeconds(20));
                using var response = await http.GetAsync(Feed);
                if (response.StatusCode is HttpStatusCode.Forbidden or HttpStatusCode.TooManyRequests)
                    throw new IOException(S.T("GitHub 暂时限制了查询次数，过一会儿再试。", "GitHub is limiting requests for now. Try again in a while."));
                if (!response.IsSuccessStatusCode)
                    throw new IOException(S.T($"GitHub 出错了（{(int)response.StatusCode}），稍后再试。", $"GitHub returned an error ({(int)response.StatusCode}). Try again later."));
                json = await response.Content.ReadAsStringAsync();
            }
            release = Parse(json) ?? throw new IOException(S.T("读不懂 GitHub 的回复，稍后再试。", "Couldn't read GitHub's reply. Try again later."));
        }
        catch (HttpRequestException)
        {
            Fail(manual, S.T("没连上 GitHub，检查一下网络再试。", "Couldn't reach GitHub. Check your connection and try again."));
            return;
        }
        catch (TaskCanceledException)
        {
            Fail(manual, S.T("没连上 GitHub，检查一下网络再试。", "Couldn't reach GitHub. Check your connection and try again."));
            return;
        }
        catch (IOException e)
        {
            Fail(manual, e.Message);
            return;
        }
        Release = release;
        Log.Write($"update check: latest is {release.Version}, this is {Current}");
        if (!IsNewer(release.Version, Current)) { Set(State.UpToDate); return; }
        if (release.ZipUrl == null || release.Sha256 == null)
        {
            // Nothing to check a download against: only the page.
            Fail(manual, S.T($"有新版本 {release.Version}，但没找到能校验的 Windows 安装包：请到网页上下载。", $"Version {release.Version} is out, but without a Windows zip that can be checked: download it from the page."));
            return;
        }
        await DownloadAsync(release);
    }

    void Fail(bool manual, string message)
    {
        Log.Write($"update check failed: {message}");
        Set(manual ? State.Failed : State.Idle, message);
    }

    static string VersionFolder(string version) => Path.Combine(Folder, version);
    static bool Unpacked(string folder) => File.Exists(Path.Combine(folder, "Cadabra.exe")) && File.Exists(Path.Combine(folder, ".checked"));

    async Task DownloadAsync(UpdateRelease release)
    {
        var target = VersionFolder(release.Version);
        if (Unpacked(target)) { ReadyFolder = target; Set(State.Ready); return; }
        Progress = 0;
        Set(State.Downloading);
        var zip = Path.Combine(Folder, $"Cadabra-{release.Version}-windows-x64.zip");
        var partial = zip + ".part";
        try
        {
            Directory.CreateDirectory(Folder);
            using (var http = Client(System.Threading.Timeout.InfiniteTimeSpan))
            using (var response = await http.GetAsync(release.ZipUrl, HttpCompletionOption.ResponseHeadersRead))
            {
                response.EnsureSuccessStatusCode();
                long total = response.Content.Headers.ContentLength ?? 0;
                using var hasher = IncrementalHash.CreateHash(HashAlgorithmName.SHA256);
                await using (var source = await response.Content.ReadAsStreamAsync())
                await using (var file = new FileStream(partial, FileMode.Create, FileAccess.Write, FileShare.None, 1 << 20, true))
                {
                    var buffer = new byte[1 << 20];
                    long written = 0;
                    var lastReport = Stopwatch.StartNew();
                    int n;
                    while ((n = await source.ReadAsync(buffer)) > 0)
                    {
                        hasher.AppendData(buffer, 0, n);
                        await file.WriteAsync(buffer.AsMemory(0, n));
                        written += n;
                        if (total > 0 && lastReport.ElapsedMilliseconds > 500)
                        {
                            Progress = (double)written / total;
                            Changed?.Invoke();
                            lastReport.Restart();
                        }
                    }
                }
                if (Convert.ToHexStringLower(hasher.GetHashAndReset()) != release.Sha256)
                {
                    File.Delete(partial);
                    Fail(true, S.T("下载的更新校验不对，已丢弃。", "The downloaded update didn't match its checksum and was discarded."));
                    return;
                }
            }
            File.Move(partial, zip, overwrite: true);
            var unpacking = target + ".part";
            if (Directory.Exists(unpacking)) Directory.Delete(unpacking, true);
            await Task.Run(() => ZipFile.ExtractToDirectory(zip, unpacking));
            if (!File.Exists(Path.Combine(unpacking, "Cadabra.exe")))
            {
                Fail(true, S.T("更新包里没有 Cadabra.exe。", "The update has no Cadabra.exe in it."));
                return;
            }
            File.WriteAllText(Path.Combine(unpacking, ".checked"), release.Sha256);
            if (Directory.Exists(target)) Directory.Delete(target, true);
            Directory.Move(unpacking, target);
            File.Delete(zip);
            ReadyFolder = target;
            Log.Write($"update {release.Version} downloaded and unpacked");
            Set(State.Ready);
        }
        catch (Exception e) when (e is IOException or HttpRequestException or UnauthorizedAccessException or InvalidDataException or TaskCanceledException)
        {
            try { if (File.Exists(partial)) File.Delete(partial); } catch (IOException) { }
            Fail(true, S.T($"下载更新失败：{e.Message}", $"Couldn't download the update: {e.Message}"));
        }
    }

    /// <summary>Whether Cadabra can write to its own folder (not when it was put under Program Files).</summary>
    public static bool CanWrite(string folder)
    {
        try
        {
            var probe = Path.Combine(folder, $".cadabra-write-test-{Environment.ProcessId}");
            File.WriteAllText(probe, "");
            File.Delete(probe);
            return true;
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException) { return false; }
    }

    /// <summary>
    /// The script that puts the update in place: waits for this process to quit, copies the new files over the
    /// program folder (files only in the old one stay: the folder may hold other things) and starts Cadabra.
    /// </summary>
    public static string InstallScript(int pid, string from, string to, string log) => $"""
        @echo off
        chcp 65001 >nul
        set /a tries=0
        :wait
        tasklist /FI "PID eq {pid}" /NH 2>nul | find " {pid} " >nul || goto copy
        set /a tries+=1
        if %tries% geq 60 goto copy
        ping -n 2 127.0.0.1 >nul
        goto wait
        :copy
        robocopy "{from}" "{to}" /E /XF .checked /R:10 /W:1 /NFL /NDL /NJH /NP > "{log}"
        echo robocopy exit %ERRORLEVEL% >> "{log}"
        start "" "{to}\Cadabra.exe"
        """.Replace("\n", "\r\n");

    /// <summary>
    /// Starts the script; the caller quits right after. False when the program folder can't be written to (the
    /// update stays unpacked in <see cref="ReadyFolder"/> for copying by hand).
    /// </summary>
    public bool Install(string programFolder)
    {
        if (Status != State.Ready || ReadyFolder == null || Release == null) return false;
        if (!CanWrite(programFolder)) return false;
        var script = Path.Combine(Folder, "install.cmd");
        File.WriteAllText(script, InstallScript(Environment.ProcessId, ReadyFolder.TrimEnd('\\'), programFolder.TrimEnd('\\'),
                                                Path.Combine(Folder, "install.log")), new UTF8Encoding(false));
        File.WriteAllText(PendingFile, Release.Version);
        Process.Start(new ProcessStartInfo("cmd.exe", $"/c \"{script}\"") { CreateNoWindow = true, UseShellExecute = false, WindowStyle = ProcessWindowStyle.Hidden });
        Log.Write($"installing update {Release.Version}");
        return true;
    }

    /// <summary>
    /// At start: the outcome of an update started last time (the version it was meant to bring, and whether this
    /// is it), and the unpacked copies of versions this one has caught up with tidied away.
    /// </summary>
    public static (string Version, bool Done)? FinishPending()
    {
        (string, bool)? result = null;
        try
        {
            if (File.Exists(PendingFile))
            {
                var version = File.ReadAllText(PendingFile).Trim();
                File.Delete(PendingFile);
                result = (version, !IsNewer(version, Current));
                Log.Write(result.Value.Item2 ? $"updated to {version}" : $"the update to {version} didn't take; still {Current}");
            }
            if (Directory.Exists(Folder))
            {
                foreach (var dir in Directory.GetDirectories(Folder))
                {
                    var name = Path.GetFileName(dir);
                    if (name.EndsWith(".part", StringComparison.Ordinal) || !IsNewer(name, Current)) Directory.Delete(dir, true);
                }
            }
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException) { Log.Write($"tidying updates: {e.Message}"); }
        return result;
    }
}
