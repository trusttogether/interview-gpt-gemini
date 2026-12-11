using System.Text.Json;

namespace InterviewGptBridge.Services;

/// <summary>
/// Injected scripts that talk to the Gemini web UI inside WebView2.
/// Caption overlay Enter/Shift+Enter still use the same host callbacks;
/// only the page selectors changed from ChatGPT to Gemini.
/// </summary>
public static class GeminiDomBridge
{
    public const string AppUrl = "https://gemini.google.com/app";

    private static readonly JsonSerializerOptions ResultJsonOptions = new()
    {
        PropertyNameCaseInsensitive = true
    };

    public const string ProbeReadyScript =
        """
        (() => {
          const host = (location.hostname || '').toLowerCase();
          const onGemini = host === 'gemini.google.com' ||
            host.endsWith('.gemini.google.com') ||
            host === 'bard.google.com' ||
            host.endsWith('.bard.google.com');
          if (!onGemini) {
            return false;
          }

          const path = (location.pathname || '').toLowerCase();
          if (host.includes('accounts.google.') ||
              path.includes('/signin') ||
              path.includes('/login') ||
              path.includes('/auth')) {
            return false;
          }

          return !!findGeminiPrompt();

          function isGeminiVisible(element) {
            if (!element) return false;
            const rect = element.getBoundingClientRect();
            const style = window.getComputedStyle(element);
            return rect.width > 16 &&
              rect.height > 12 &&
              style.visibility !== 'hidden' &&
              style.display !== 'none' &&
              style.opacity !== '0';
          }

          function findGeminiPrompt() {
            const selectors = [
              '.ql-editor.textarea.new-input-ui[contenteditable="true"]',
              '[aria-label="Enter a prompt for Gemini"]',
              '[aria-label*="Ask Gemini"]',
              'rich-textarea .ql-editor[contenteditable="true"]',
              '.ql-editor[contenteditable="true"]',
              'rich-textarea [contenteditable="true"]',
              'div[contenteditable="true"][role="textbox"]',
              '[aria-label*="Enter a prompt"]',
              '[aria-label*="prompt for Gemini"]',
              'div[contenteditable="true"]',
              'textarea',
              '[role="textbox"]'
            ];
            const candidates = selectors
              .flatMap((selector) => Array.from(document.querySelectorAll(selector)))
              .filter((element) => isGeminiVisible(element) && !element.classList.contains('ql-clipboard'));
            return candidates[candidates.length - 1] || null;
          }
        })();
        """;

    public static string BuildSetPromptScript(string text)
    {
        return BuildComposerScript(text, submit: false);
    }

    public static string BuildSubmitScript(string text)
    {
        return BuildComposerScript(text, submit: true);
    }

    public static GeminiBridgeResult? ReadResult(string? json)
    {
        if (string.IsNullOrWhiteSpace(json) ||
            string.Equals(json, "null", StringComparison.OrdinalIgnoreCase))
        {
            return null;
        }

        try
        {
            using var document = JsonDocument.Parse(json);
            return ReadResult(document.RootElement);
        }
        catch (JsonException)
        {
            return null;
        }
    }

    private static GeminiBridgeResult? ReadResult(JsonElement element)
    {
        if (element.ValueKind == JsonValueKind.String)
        {
            return ReadResult(element.GetString());
        }

        if (element.ValueKind != JsonValueKind.Object)
        {
            return null;
        }

        return element.Deserialize<GeminiBridgeResult>(ResultJsonOptions);
    }

    private static string BuildComposerScript(string text, bool submit)
    {
        var jsonText = JsonSerializer.Serialize(text);

        return $$"""
        (async () => {
          const text = {{jsonText}};
          const shouldSubmit = {{(submit ? "true" : "false")}};

          const prompt = findGeminiPrompt();
          if (!prompt) {
            return { ok: false, reason: 'Gemini prompt not found' };
          }

          fillGeminiPrompt(prompt, text);
          await new Promise((resolve) => window.requestAnimationFrame(resolve));
          await new Promise((resolve) => window.setTimeout(resolve, 60));

          if (!shouldSubmit) {
            return { ok: true, reason: 'Prompt updated' };
          }

          for (let attempt = 0; attempt < 10; attempt++) {
            const sendButton = findGeminiSendButton();
            if (sendButton) {
              sendButton.click();
              return { ok: true, reason: 'Clicked send button' };
            }

            await new Promise((resolve) => window.setTimeout(resolve, 80));
          }

          prompt.dispatchEvent(new KeyboardEvent('keydown', {
            key: 'Enter',
            code: 'Enter',
            keyCode: 13,
            which: 13,
            bubbles: true,
            cancelable: true
          }));
          prompt.dispatchEvent(new KeyboardEvent('keyup', {
            key: 'Enter',
            code: 'Enter',
            keyCode: 13,
            which: 13,
            bubbles: true,
            cancelable: true
          }));

          return { ok: true, reason: 'Sent Enter key event' };

          function isGeminiVisible(element) {
            if (!element) return false;
            const rect = element.getBoundingClientRect();
            const style = window.getComputedStyle(element);
            return rect.width > 16 &&
              rect.height > 12 &&
              style.visibility !== 'hidden' &&
              style.display !== 'none' &&
              style.opacity !== '0';
          }

          function findGeminiPrompt() {
            const selectors = [
              '.ql-editor.textarea.new-input-ui[contenteditable="true"]',
              '[aria-label="Enter a prompt for Gemini"]',
              '[aria-label*="Ask Gemini"]',
              'rich-textarea .ql-editor[contenteditable="true"]',
              '.ql-editor[contenteditable="true"]',
              'rich-textarea [contenteditable="true"]',
              'div[contenteditable="true"][role="textbox"]',
              '[aria-label*="Enter a prompt"]',
              '[aria-label*="prompt for Gemini"]',
              'div[contenteditable="true"]',
              'textarea',
              '[role="textbox"]'
            ];
            const candidates = selectors
              .flatMap((selector) => Array.from(document.querySelectorAll(selector)))
              .filter((element) => isGeminiVisible(element) && !element.classList.contains('ql-clipboard'));
            return candidates[candidates.length - 1] || null;
          }

          function fillGeminiPrompt(prompt, value) {
            prompt.focus();
            prompt.classList.remove('ql-blank');

            if (prompt instanceof HTMLTextAreaElement || prompt instanceof HTMLInputElement) {
              const setter = Object.getOwnPropertyDescriptor(Object.getPrototypeOf(prompt), 'value')?.set;
              if (setter) {
                setter.call(prompt, value);
              } else {
                prompt.value = value;
              }
            } else {
              const selection = window.getSelection();
              const range = document.createRange();
              range.selectNodeContents(prompt);
              selection.removeAllRanges();
              selection.addRange(range);

              let inserted = false;
              try {
                inserted = document.execCommand('insertText', false, value);
              } catch {
                inserted = false;
              }

              if (!inserted) {
                prompt.textContent = value;
              }

              if (selection) {
                selection.selectAllChildren(prompt);
                selection.collapseToEnd();
              }
            }

            prompt.dispatchEvent(new InputEvent('beforeinput', {
              bubbles: true,
              cancelable: true,
              inputType: 'insertText',
              data: value
            }));
            prompt.dispatchEvent(new InputEvent('input', {
              bubbles: true,
              inputType: 'insertText',
              data: value
            }));
            prompt.dispatchEvent(new Event('change', { bubbles: true }));
          }

          function isGeminiSendButton(button) {
            if (!button || !isGeminiVisible(button) || button.disabled) {
              return false;
            }
            if ((button.getAttribute('aria-disabled') || '').toLowerCase() === 'true') {
              return false;
            }

            const testId = (button.getAttribute('data-testid') || '').toLowerCase();
            const className = (button.className || '').toString().toLowerCase();
            const label = (button.getAttribute('aria-label') || button.title || button.textContent || '').toLowerCase();
            if (label.includes('feedback') || label.includes('microphone') || label.includes('attach') || label.includes('dictate')) {
              return false;
            }

            return className.includes('send-button') ||
              testId.includes('send') ||
              label === 'send' ||
              label.includes('send message') ||
              label.includes('submit');
          }

          function findGeminiSendButton() {
            const preferred = document.querySelector('button[aria-label="Send message"], button.send-button[aria-label="Send message"], button.send-button');
            if (preferred && isGeminiSendButton(preferred)) {
              return preferred;
            }

            const sendButtons = Array.from(document.querySelectorAll('button')).filter(isGeminiSendButton);
            return sendButtons[sendButtons.length - 1] || null;
          }
        })();
        """;
    }
}

public sealed class GeminiBridgeResult
{
    public bool Ok { get; set; }

    public string? Reason { get; set; }
}
