using System.Text.Json;
using InterviewGptBridge.Services;
using Xunit;

namespace InterviewGptBridge.Tests;

public sealed class GeminiDomBridgeTests
{
    [Fact]
    public void AppUrl_PointsAtTheGeminiWebApp()
    {
        Assert.Equal("https://gemini.google.com/app", GeminiDomBridge.AppUrl);
        Assert.DoesNotContain("chatgpt.com", GeminiDomBridge.AppUrl, StringComparison.OrdinalIgnoreCase);
    }

    [Fact]
    public void ProbeReadyScript_RequiresAGeminiHostAndComposer()
    {
        var script = GeminiDomBridge.ProbeReadyScript;

        Assert.Contains("gemini.google.com", script, StringComparison.Ordinal);
        Assert.Contains("Enter a prompt for Gemini", script, StringComparison.Ordinal);
        Assert.Contains("ql-editor", script, StringComparison.Ordinal);
        Assert.DoesNotContain("chatgpt.com", script, StringComparison.OrdinalIgnoreCase);
    }

    [Fact]
    public void BuildSetPromptScript_EscapesCaptionTextAndTargetsGeminiComposer()
    {
        var script = GeminiDomBridge.BuildSetPromptScript("say \"hello\"\nand goodbye");

        Assert.Contains(JsonSerializer.Serialize("say \"hello\"\nand goodbye"), script, StringComparison.Ordinal);
        Assert.Contains("hello", script, StringComparison.Ordinal);
        Assert.Contains("ql-blank", script, StringComparison.Ordinal);
        Assert.Contains("Gemini prompt not found", script, StringComparison.Ordinal);
        Assert.Contains("shouldSubmit = false", script, StringComparison.Ordinal);
        Assert.DoesNotContain("ChatGPT", script, StringComparison.Ordinal);
    }

    [Fact]
    public void BuildSubmitScript_ClicksGeminiSendAfterFillingTheComposer()
    {
        var script = GeminiDomBridge.BuildSubmitScript("interview question");

        Assert.Contains("interview question", script, StringComparison.Ordinal);
        Assert.Contains("shouldSubmit = true", script, StringComparison.Ordinal);
        Assert.Contains("send-button", script, StringComparison.Ordinal);
        Assert.Contains("Send message", script, StringComparison.Ordinal);
        Assert.Contains("Clicked send button", script, StringComparison.Ordinal);
        Assert.Contains("new-input-ui", script, StringComparison.Ordinal);
    }

    [Fact]
    public void ReadResult_AcceptsDirectAndWrappedJson()
    {
        var direct = GeminiDomBridge.ReadResult("""{"ok":true,"reason":"Clicked send button"}""");
        Assert.True(direct?.Ok);
        Assert.Equal("Clicked send button", direct?.Reason);

        var wrapped = GeminiDomBridge.ReadResult("\"{\\\"ok\\\":true,\\\"reason\\\":\\\"Prompt updated\\\"}\"");
        Assert.True(wrapped?.Ok);
        Assert.Equal("Prompt updated", wrapped?.Reason);

        Assert.Null(GeminiDomBridge.ReadResult("null"));
        Assert.False(GeminiDomBridge.ReadResult("{}")?.Ok ?? true);
    }
}
