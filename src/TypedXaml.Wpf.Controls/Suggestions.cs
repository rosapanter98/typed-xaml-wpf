using System.Collections;
using System.ComponentModel;
using System.Globalization;
using System.Windows;
using System.Windows.Automation.Peers;
using System.Windows.Controls;

namespace TypedXaml.Wpf.Controls;

public enum SuggestionState { Idle, Loading, Ready, Empty, Failed }

/// <summary>Compiler-supplied accessor for a specific literal DisplayMemberPath.</summary>
[EditorBrowsable(EditorBrowsableState.Never)]
public sealed class SuggestionDisplay(string path, Func<object, string?> read)
{
    // A null result means that this item needs descriptor lookup. A null
    // intermediate on a proven path is instead projected as an empty string.
    internal Func<object, string?>? ForPath(string? currentPath) => path == currentPath ? read : null;
}

internal static class ItemText
{
    public static string Get(object? item, string? path, SuggestionDisplay? display)
    {
        if (item == null) return "";
        if (display?.ForPath(path)?.Invoke(item) is { } text) return text;
        if (!string.IsNullOrWhiteSpace(path))
            foreach (string part in path.Split('.'))
            {
                if (item is null) return "";
                item = TypeDescriptor.GetProperties(item)[part]?.GetValue(item);
            }
        return item?.ToString() ?? "";
    }
}

/// <summary>One active query per control, including while an older provider ignores cancellation.</summary>
internal sealed class SuggestionSearch(Action<SuggestionState, IReadOnlyList<object>, Exception?> publish)
{
    private CancellationTokenSource? pending;
    private int revision;
    internal bool IsPending => pending != null;
    internal int Revision => revision;

    internal bool Cancel()
    {
        var current = ++revision;
        var retired = pending;
        pending = null;
        try { retired?.Cancel(); }
        catch (AggregateException) when (retired?.IsCancellationRequested == true)
        {
            // Cancellation registrations run inline. A retired provider's errors
            // must not abort a new query, popup dismissal or unloading the view.
        }
        return current == revision;
    }

    internal void Start(string query, IEnumerable? source, string? path, SuggestionDisplay? display,
        Func<string, CancellationToken, Task<IEnumerable>>? provider, int delay)
    {
        // A provider's cancellation callback can synchronously issue another query.
        if (!Cancel()) return;
        var current = revision;
        if (provider != null)
        {
            RequestAsync(provider, query, delay, current);
            return;
        }

        try
        {
            var matches = source?.OfType<object>() ?? [];
            if (query.Length > 0)
            {
                // Resolve the active path and culture once per query, even on a long list.
                var compare = CultureInfo.CurrentCulture.CompareInfo;
                var read = display?.ForPath(path);
                matches = matches.Where(item => compare.IndexOf(read?.Invoke(item) ?? ItemText.Get(item, path, null),
                    query, CompareOptions.IgnoreCase) >= 0);
            }
            Complete(current, matches.ToArray());
        }
        catch (Exception error)
        {
            if (current == revision) publish(SuggestionState.Failed, [], error);
        }
    }

    private async void RequestAsync(Func<string, CancellationToken, Task<IEnumerable>> provider,
        string query, int delay, int current)
    {
        using var request = new CancellationTokenSource();
        pending = request;
        Task<IEnumerable>? work = null;
        try
        {
            publish(SuggestionState.Loading, [], null);
            await Task.Delay(delay, request.Token);
            if (current != revision) return;
            work = provider(query, request.Token);
            var result = await work.WaitAsync(request.Token);
            if (current != revision) return;
            Complete(current, result?.OfType<object>().ToArray() ?? []);
        }
        catch (OperationCanceledException) when (request.IsCancellationRequested)
        {
            // A provider may ignore cancellation indefinitely. Observe any late
            // failure without retaining the control or the view that owns it.
            if (work != null) _ = work.ContinueWith(static t => _ = t.Exception, TaskContinuationOptions.OnlyOnFaulted);
        }
        catch (Exception error)
        {
            if (current == revision) publish(SuggestionState.Failed, [], error);
        }
        finally
        {
            if (pending == request) pending = null;
        }
    }

    private void Complete(int current, object[] items)
    {
        if (current == revision)
            publish(items.Length == 0 ? SuggestionState.Empty : SuggestionState.Ready, items, null);
    }

    internal static void ShowStatus(TextBlock? status, SuggestionState state)
    {
        if (status == null) return;
        var (key, fallback) = state switch
        {
            SuggestionState.Loading => ("LoadingSuggestions", "Loading suggestions…"),
            SuggestionState.Empty => ("NoMatches", "No matches"),
            SuggestionState.Failed => ("SuggestionsUnavailable", "Suggestions unavailable"),
            _ => ("", "")
        };
        if (key.Length == 0)
        {
            status.Visibility = Visibility.Collapsed;
            return;
        }
        ControlText.Bind(status, TextBlock.TextProperty, key, fallback);
        status.Visibility = Visibility.Visible;
        if (status.IsVisible && AutomationPeer.ListenerExists(AutomationEvents.LiveRegionChanged))
            UIElementAutomationPeer.CreatePeerForElement(status)?.RaiseAutomationEvent(AutomationEvents.LiveRegionChanged);
    }
}
