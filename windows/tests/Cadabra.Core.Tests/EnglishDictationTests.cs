using Xunit;

namespace Cadabra.Tests;

/// <summary>
/// Translate into English: corrected first, exactly as without translation, then the corrected sentence translated.
/// The same cases as the Mac's EnglishDictationTests.
/// </summary>
public class EnglishDictationTests
{
    sealed class Failed : Exception { }

    [Fact]
    public async Task TranslatesTheCorrectedSentence()
    {
        var asked = new List<string>();
        var shown = new List<string>();
        var result = await EnglishDictation.MakeAsync("我用不许发上去", () => Task.CompletedTask,
            _ => Task.FromResult("我用push发上去"),
            text => { asked.Add(text); return Task.FromResult("I pushed it up"); },
            shown.Add);
        Assert.Equal(new[] { "我用push发上去" }, asked);
        Assert.Equal(new[] { "我用push发上去" }, shown);
        Assert.Equal(new EnglishDictation("我用push发上去", "I pushed it up", false), result);
        Assert.Equal("I pushed it up", result.Text("我用不许发上去"));
        Assert.False(EnglishDictation.Learnable(result.Translated));
    }

    [Fact]
    public async Task WithoutACorrectionTheRecognizedTextIsTranslated()
    {
        var asked = new List<string>();
        var shown = new List<string>();
        var result = await EnglishDictation.MakeAsync("你好", () => Task.CompletedTask,
            _ => Task.FromException<string>(new Failed()),
            text => { asked.Add(text); return Task.FromResult("Hello"); },
            shown.Add);
        Assert.Equal(new[] { "你好" }, asked);
        Assert.Empty(shown);
        Assert.False(result.Failed);
        Assert.Equal("Hello", result.Text("你好"));
    }

    [Fact]
    public async Task AFailedTranslationTypesTheCorrectedChineseAndLearnsFromIt()
    {
        var result = await EnglishDictation.MakeAsync("我用不许发上去", () => Task.CompletedTask,
            _ => Task.FromResult("我用push发上去"),
            _ => Task.FromException<string>(new Failed()));
        Assert.True(result.Failed);
        Assert.Null(result.Translated);
        Assert.Equal("我用push发上去", result.Text("我用不许发上去"));
        Assert.True(EnglishDictation.Learnable(result.Translated));
    }

    [Fact]
    public async Task AModelThatNeverGetsReadyLeavesTheTextAsHeard()
    {
        bool corrected = false, translated = false;
        var result = await EnglishDictation.MakeAsync("你好", () => Task.FromException(new Failed()),
            _ => { corrected = true; return Task.FromResult("您好"); },
            _ => { translated = true; return Task.FromResult("Hello"); });
        Assert.False(corrected || translated);
        Assert.True(result.Failed);
        Assert.Equal("你好", result.Text("你好"));
    }

    [Fact]
    public async Task CancellingGoesThrough()
    {
        await Assert.ThrowsAsync<OperationCanceledException>(() => EnglishDictation.MakeAsync("你好", () => Task.CompletedTask,
            _ => Task.FromResult("你好"),
            _ => Task.FromException<string>(new OperationCanceledException())));
    }
}
