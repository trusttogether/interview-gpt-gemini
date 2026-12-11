using System.Diagnostics;
using System.Runtime.InteropServices;
using System.Windows.Automation;

namespace InterviewGptBridge.Services;

public sealed class LiveCaptionWatcher : IDisposable
{
    private const int MaxCollectDepth = 12;
    private const int MaxCollectMilliseconds = 40;
    private const uint TimerResolutionMs = 1;
    private static readonly TimeSpan WaitingPollInterval = TimeSpan.FromSeconds(2);

    private readonly TimeSpan _activePollInterval;
    private readonly object _sync = new();
    private CancellationTokenSource? _cancellationTokenSource;
    private Task? _pollTask;
    private AutomationElement? _captionWindow;
    private AutomationElement? _captionContainer;
    private string _lastCaption = string.Empty;
    private string _lastStatus = string.Empty;
    private bool _timerResolutionRaised;
    private bool _following;

    public event EventHandler<string>? CaptionChanged;
    public event EventHandler<string>? StatusChanged;

    public LiveCaptionWatcher(TimeSpan pollInterval)
    {
        _activePollInterval = pollInterval < TimeSpan.FromMilliseconds(16)
            ? TimeSpan.FromMilliseconds(16)
            : pollInterval;
    }

    public void Start()
    {
        lock (_sync)
        {
            if (_pollTask is not null)
            {
                return;
            }

            if (!WindowsOsCapabilities.SupportsLiveCaptions)
            {
                SetStatus(WindowsOsCapabilities.LiveCaptionsUnavailableMessage);
                return;
            }

            _cancellationTokenSource = new CancellationTokenSource();
            _pollTask = Task.Run(() => PollLoopAsync(_cancellationTokenSource.Token));
        }
    }

    public void Dispose()
    {
        lock (_sync)
        {
            _cancellationTokenSource?.Cancel();
            _captionWindow = null;
            _captionContainer = null;
        }

        RestoreTimerResolution();
    }

    private async Task PollLoopAsync(CancellationToken cancellationToken)
    {
        while (!cancellationToken.IsCancellationRequested)
        {
            var pollStarted = Stopwatch.GetTimestamp();
            var following = false;
            try
            {
                // Cheap native title scan first. A full UIA FindAll over every top-level window
                // while Live Captions is closed is what froze Windows 10 when the feature is
                // missing or the window has not appeared yet.
                if (!LiveCaptionsLauncher.IsLiveCaptionsWindowOpen())
                {
                    _captionWindow = null;
                    _captionContainer = null;
                    _lastCaption = string.Empty;
                    SetFollowing(false);
                    SetStatus("Waiting for Windows Live Captions");
                }
                else
                {
                    var caption = ReadLiveCaptionSnapshot();
                    following = !string.IsNullOrWhiteSpace(caption) || _captionWindow is not null;
                    SetFollowing(following);

                    if (!string.IsNullOrWhiteSpace(caption) &&
                        !string.Equals(caption, _lastCaption, StringComparison.Ordinal))
                    {
                        _lastCaption = caption;
                        CaptionChanged?.Invoke(this, caption);
                    }
                    else if (string.IsNullOrWhiteSpace(caption))
                    {
                        _lastCaption = string.Empty;
                    }

                    SetStatus(string.IsNullOrWhiteSpace(caption)
                        ? "Waiting for Windows Live Captions"
                        : "Following Windows Live Captions");
                }
            }
            catch (OperationCanceledException)
            {
                break;
            }
            catch
            {
                _captionWindow = null;
                _captionContainer = null;
                SetFollowing(false);
                SetStatus("Waiting for Windows Live Captions");
            }

            var delay = _following ? _activePollInterval : WaitingPollInterval;
            var elapsed = Stopwatch.GetElapsedTime(pollStarted);
            var remaining = delay - elapsed;
            if (remaining < TimeSpan.FromMilliseconds(1))
            {
                remaining = TimeSpan.FromMilliseconds(1);
            }

            try
            {
                await Task.Delay(remaining, cancellationToken).ConfigureAwait(false);
            }
            catch (OperationCanceledException)
            {
                break;
            }
        }

        SetFollowing(false);
    }

    private void SetFollowing(bool following)
    {
        if (_following == following)
        {
            return;
        }

        _following = following;
        if (following)
        {
            RaiseTimerResolution();
        }
        else
        {
            RestoreTimerResolution();
        }
    }

    private void SetStatus(string status)
    {
        if (string.Equals(status, _lastStatus, StringComparison.Ordinal))
        {
            return;
        }

        _lastStatus = status;
        StatusChanged?.Invoke(this, status);
    }

    private string ReadLiveCaptionSnapshot()
    {
        var window = GetLiveCaptionWindow();
        if (window is null)
        {
            return string.Empty;
        }

        var candidates = new List<string>();
        var discoveredLeaves = new List<AutomationElement>();
        var stopwatch = Stopwatch.StartNew();
        var container = GetCaptionContainer(window);

        // Newest caption lines sit at the bottom of the Live Captions tree. Walking last-child
        // first means a tight time budget still captures the live line instead of stalling on
        // older history and then dumping a completed sentence later.
        CollectText(container, candidates, discoveredLeaves, depth: 0, stopwatch);
        if (discoveredLeaves.Count > 1)
        {
            candidates.Reverse();
            discoveredLeaves.Reverse();
        }

        if (candidates.Count == 0)
        {
            var fallback = TryReadTextPattern(window);
            if (!string.IsNullOrWhiteSpace(fallback))
            {
                candidates.Add(fallback);
            }
        }

        if (discoveredLeaves.Count > 0)
        {
            _captionContainer = GetParentOrSelf(discoveredLeaves[0], container);
        }
        else if (candidates.Count == 0)
        {
            _captionContainer = null;
        }

        return LiveCaptionTextNormalizer.NormalizeSnapshot(candidates);
    }

    private AutomationElement GetCaptionContainer(AutomationElement window)
    {
        if (IsAvailable(_captionContainer))
        {
            return _captionContainer!;
        }

        _captionContainer = null;
        return window;
    }

    private AutomationElement? GetLiveCaptionWindow()
    {
        if (IsLiveCaptionWindow(_captionWindow))
        {
            return _captionWindow;
        }

        _captionWindow = null;
        _captionContainer = null;
        var windows = AutomationElement.RootElement.FindAll(
            TreeScope.Children,
            new PropertyCondition(AutomationElement.ControlTypeProperty, ControlType.Window));

        foreach (AutomationElement window in windows)
        {
            if (IsLiveCaptionWindow(window))
            {
                _captionWindow = window;
                return window;
            }
        }

        return null;
    }

    private static bool IsLiveCaptionWindow(AutomationElement? element)
    {
        if (element is null)
        {
            return false;
        }

        try
        {
            var name = element.Current.Name ?? string.Empty;
            if (name.Contains("Live Captions", StringComparison.OrdinalIgnoreCase) ||
                name.Contains("Live captions", StringComparison.OrdinalIgnoreCase))
            {
                return true;
            }

            var processId = element.Current.ProcessId;
            if (processId <= 0)
            {
                return false;
            }

            using var process = Process.GetProcessById(processId);
            var processName = process.ProcessName;
            return processName.Contains("LiveCaptions", StringComparison.OrdinalIgnoreCase) ||
                   processName.Contains("LiveCaption", StringComparison.OrdinalIgnoreCase);
        }
        catch
        {
            return false;
        }
    }

    private static bool IsAvailable(AutomationElement? element)
    {
        if (element is null)
        {
            return false;
        }

        try
        {
            _ = element.Current.ProcessId;
            return true;
        }
        catch
        {
            return false;
        }
    }

    private static void CollectText(
        AutomationElement root,
        List<string> candidates,
        List<AutomationElement> discoveredLeaves,
        int depth,
        Stopwatch stopwatch)
    {
        if (depth > MaxCollectDepth || stopwatch.ElapsedMilliseconds > MaxCollectMilliseconds)
        {
            return;
        }

        try
        {
            if (TryAppendElementText(root, candidates, discoveredLeaves))
            {
                return;
            }

            var walker = TreeWalker.ControlViewWalker;
            for (var child = walker.GetLastChild(root); child is not null; child = walker.GetPreviousSibling(child))
            {
                CollectText(child, candidates, discoveredLeaves, depth + 1, stopwatch);
                if (stopwatch.ElapsedMilliseconds > MaxCollectMilliseconds)
                {
                    return;
                }
            }
        }
        catch (ElementNotAvailableException)
        {
        }
        catch
        {
        }
    }

    private static bool TryAppendElementText(
        AutomationElement element,
        List<string> candidates,
        List<AutomationElement> discoveredLeaves)
    {
        try
        {
            var controlType = element.Current.ControlType;
            if (controlType == ControlType.Button ||
                controlType == ControlType.Menu ||
                controlType == ControlType.MenuBar ||
                controlType == ControlType.MenuItem ||
                controlType == ControlType.ScrollBar ||
                controlType == ControlType.Separator)
            {
                return true;
            }

            if (controlType == ControlType.Document)
            {
                return false;
            }

            if (IsCaptionTextLeaf(controlType))
            {
                if (TryReadCaptionTextLeaf(element, out var text))
                {
                    candidates.Add(text);
                    discoveredLeaves.Add(element);
                    return true;
                }

                return false;
            }
        }
        catch
        {
        }

        return false;
    }

    private static bool IsCaptionTextLeaf(ControlType controlType)
    {
        return controlType == ControlType.Text ||
               controlType == ControlType.Edit;
    }

    private static bool TryReadCaptionTextLeaf(AutomationElement element, out string text)
    {
        text = string.Empty;

        try
        {
            var cacheRequest = new CacheRequest();
            cacheRequest.Add(AutomationElement.NameProperty);
            try
            {
                var cached = element.GetUpdatedCache(cacheRequest);
                text = cached.Cached.Name;
            }
            catch
            {
                text = element.Current.Name;
            }

            if (!string.IsNullOrWhiteSpace(text))
            {
                return true;
            }

            text = TryReadTextPattern(element);
            return !string.IsNullOrWhiteSpace(text);
        }
        catch (ElementNotAvailableException)
        {
            return false;
        }
        catch
        {
            return false;
        }
    }

    private static string TryReadTextPattern(AutomationElement element)
    {
        try
        {
            if (element.TryGetCurrentPattern(TextPattern.Pattern, out var pattern) &&
                pattern is TextPattern textPattern)
            {
                return textPattern.DocumentRange.GetText(-1) ?? string.Empty;
            }
        }
        catch
        {
        }

        return string.Empty;
    }

    private static AutomationElement GetParentOrSelf(AutomationElement leaf, AutomationElement fallback)
    {
        try
        {
            return TreeWalker.ControlViewWalker.GetParent(leaf) ?? fallback;
        }
        catch
        {
            return fallback;
        }
    }

    private void RaiseTimerResolution()
    {
        if (_timerResolutionRaised)
        {
            return;
        }

        if (timeBeginPeriod(TimerResolutionMs) == 0)
        {
            _timerResolutionRaised = true;
        }
    }

    private void RestoreTimerResolution()
    {
        if (!_timerResolutionRaised)
        {
            return;
        }

        timeEndPeriod(TimerResolutionMs);
        _timerResolutionRaised = false;
    }

    [DllImport("winmm.dll")]
    private static extern uint timeBeginPeriod(uint period);

    [DllImport("winmm.dll")]
    private static extern uint timeEndPeriod(uint period);
}
