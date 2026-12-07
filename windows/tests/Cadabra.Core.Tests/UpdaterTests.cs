using Xunit;

namespace Cadabra.Tests;

public class UpdaterTests
{
    [Theory]
    [InlineData("1.5.8", "1.5.7", true)]
    [InlineData("1.10.0", "1.9.2", true)]
    [InlineData("v1.6", "1.5.9", true)]
    [InlineData("1.5.7", "1.5.7", false)]
    [InlineData("1.5.7.0", "1.5.7", false)]
    [InlineData("1.5.6", "1.5.7", false)]
    public void NewerVersions(string candidate, string current, bool newer) => Assert.Equal(newer, Updater.IsNewer(candidate, current));

    const string Latest = """
        { "tag_name": "v1.5.8", "html_url": "https://github.com/phg1024/Cadabra/releases/tag/v1.5.8",
          "assets": [
            { "name": "Cadabra-1.5.8.dmg", "browser_download_url": "https://example.invalid/a.dmg", "digest": "sha256:1111111111111111111111111111111111111111111111111111111111111111" },
            { "name": "Cadabra-1.5.8-windows-x64.zip", "browser_download_url": "https://example.invalid/w.zip", "digest": "sha256:B46C8E46B915A4137C4CE81D680DA9457E60F5F7E2E2EC3677E4FCE1D6095249" } ] }
        """;

    [Fact]
    public void ThePickedDownloadIsTheWindowsZipWithItsChecksum()
    {
        var release = Updater.Parse(Latest)!;
        Assert.Equal("1.5.8", release.Version);
        Assert.Equal("https://example.invalid/w.zip", release.ZipUrl);
        Assert.Equal("b46c8e46b915a4137c4ce81d680da9457e60f5f7e2e2ec3677e4fce1d6095249", release.Sha256);
    }

    [Fact]
    public void NoChecksumNoDownload()
    {
        var release = Updater.Parse("""{ "tag_name": "v2.0.0", "html_url": "x", "assets": [ { "name": "Cadabra-2.0.0-windows-x64.zip", "browser_download_url": "https://example.invalid/w.zip" } ] }""")!;
        Assert.Equal("2.0.0", release.Version);
        Assert.Null(release.Sha256);
        Assert.Null(Updater.Parse("not json"));
        Assert.Null(Updater.Parse("""{ "message": "API rate limit exceeded" }"""));
    }

    [Fact]
    public void TheInstallScriptWaitsCopiesOverAndStartsCadabra()
    {
        var script = Updater.InstallScript(4242, @"C:\Users\李\AppData\Local\Cadabra\Updates\1.5.8", @"D:\Tools\Cadabra", @"C:\u\install.log");
        Assert.Contains("PID eq 4242", script);
        Assert.Contains(@"robocopy ""C:\Users\李\AppData\Local\Cadabra\Updates\1.5.8"" ""D:\Tools\Cadabra"" /E", script);
        Assert.DoesNotContain("/MIR", script);   // never deletes what else is in the folder
        Assert.Contains(@"start """" ""D:\Tools\Cadabra\Cadabra.exe""", script);
        Assert.Contains("\r\n", script);
    }
}
