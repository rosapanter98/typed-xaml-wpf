using System.Windows;
using System.Windows.Controls;
using System.Windows.Threading;

namespace TypedXaml.Wpf.Controls;

/// <summary>A button that copies <see cref="Value"/> to the clipboard and briefly displays a copied state.</summary>
[TemplatedControl]
public sealed partial class CopyButton : Button
{
    private readonly DispatcherTimer resetTimer;
    private object? originalContent;

    [DependencyProperty] public partial string? Value { get; set; }
    [DependencyProperty("Copied")] public partial string CopiedText { get; set; }
    [DependencyProperty(1500)] public partial int ResetDelayMilliseconds { get; set; }
    [DependencyProperty] public partial bool IsCopied { get; set; }

    public event EventHandler<string>? Copied;

    public CopyButton()
    {
        Content = "Copy";
        resetTimer = new DispatcherTimer(DispatcherPriority.Background, Dispatcher);
        resetTimer.Tick += (_, _) => ResetState();
        Unloaded += (_, _) => ResetState();
        PresentationSource.AddSourceChangedHandler(this, OnSourceChanged);
    }

    private void OnSourceChanged(object? sender, SourceChangedEventArgs e)
    {
        if (e.NewSource is null) ResetState();
    }

    protected override void OnClick()
    {
        base.OnClick();
        if (string.IsNullOrEmpty(Value)) return;

        if (!TryCopyToClipboard(Value)) return;

        if (!IsCopied) originalContent = Content;
        IsCopied = true;
        Content = CopiedText;
        Copied?.Invoke(this, Value);

        resetTimer.Stop();
        if (ResetDelayMilliseconds > 0)
        {
            resetTimer.Interval = TimeSpan.FromMilliseconds(ResetDelayMilliseconds);
            resetTimer.Start();
        }
    }

    private void ResetState()
    {
        resetTimer.Stop();
        if (!IsCopied) return;
        IsCopied = false;
        if (originalContent is not null)
        {
            Content = originalContent;
            originalContent = null;
        }
    }

    private static bool TryCopyToClipboard(string text)
    {
        try
        {
            Clipboard.SetText(text);
            return true;
        }
        catch
        {
            return false;
        }
    }
}
