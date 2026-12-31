using System.IO;
using System.Windows;
using System.Windows.Automation;
using System.Windows.Automation.Peers;
using System.Windows.Automation.Provider;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Threading;
using Microsoft.Win32;

namespace TypedXaml.Wpf.Controls;

/// <summary>A themed drag-and-drop file drop zone with click-to-browse fallback and extension filtering.</summary>
[TemplatedControl]
public sealed partial class FileDropZone : Control
{
    [DependencyProperty("Drop files here or click to browse")] public partial string Title { get; set; }
    [DependencyProperty] public partial string? Subtitle { get; set; }
    [DependencyProperty] public partial string? Accept { get; set; }
    [DependencyProperty(true)] public partial bool AllowMultiple { get; set; }
    [DependencyProperty(false)] public partial bool IsDragOver { get; set; }
    [DependencyProperty] public partial ICommand? FilesDroppedCommand { get; set; }
    [DependencyProperty(TwoWay = true)] public partial IReadOnlyList<string>? SelectedFiles { get; set; }

    /// <summary>Raised when one or more matching files are dropped or picked via the file dialog.</summary>
    public event EventHandler<IReadOnlyList<string>>? FilesDropped;

    private bool pressedInside;

    public FileDropZone()
    {
        Cursor = Cursors.Hand;
        DragEnter += OnDragOverOrEnter;
        DragOver += OnDragOverOrEnter;
        DragLeave += OnDragLeave;
        Drop += OnDrop;
        MouseLeftButtonDown += OnMouseLeftButtonDown;
        MouseLeftButtonUp += OnMouseLeftButtonUp;
        MouseLeave += (_, _) => pressedInside = false;
        LostMouseCapture += (_, _) => pressedInside = false;
        IsEnabledChanged += (_, _) => pressedInside = false;
        KeyDown += OnKeyDown;
    }

    // Defaults rather than local values, so a style can still turn them off.
    static partial void OnStyleInitialized() =>
        AllowDropProperty.OverrideMetadata(typeof(FileDropZone), new FrameworkPropertyMetadata(true));

    protected override AutomationPeer OnCreateAutomationPeer() => new Peer(this);

    private sealed class Peer(FileDropZone owner) : FrameworkElementAutomationPeer(owner), IInvokeProvider
    {
        protected override string GetClassNameCore() => nameof(FileDropZone);
        protected override AutomationControlType GetAutomationControlTypeCore() => AutomationControlType.Button;
        protected override string GetNameCore() =>
            base.GetNameCore() is { Length: > 0 } name ? name : ((FileDropZone)Owner).Title ?? "";
        public override object? GetPattern(PatternInterface pattern) =>
            pattern == PatternInterface.Invoke ? this : base.GetPattern(pattern);

        public void Invoke()
        {
            if (!IsEnabled()) throw new ElementNotEnabledException();
            // The dialog is modal. Return to the screen reader first.
            Owner.Dispatcher.InvokeAsync(((FileDropZone)Owner).Browse, DispatcherPriority.Input);
        }
    }

    private void OnDragOverOrEnter(object sender, DragEventArgs e)
    {
        var files = ExtractAcceptedFiles(e);
        SetCurrentValue(IsDragOverProperty, files.Count > 0);
        e.Handled = true;
    }

    private void OnDragLeave(object sender, DragEventArgs e)
    {
        SetCurrentValue(IsDragOverProperty, false);
    }

    private void OnDrop(object sender, DragEventArgs e)
    {
        SetCurrentValue(IsDragOverProperty, false);
        var files = ExtractAcceptedFiles(e);
        if (files.Count > 0)
            PublishFiles(files);
        e.Handled = true;
    }

    private void OnMouseLeftButtonDown(object sender, MouseButtonEventArgs e)
    {
        if (!IsEnabled) return;
        pressedInside = true;
        Focus();
    }

    private void OnMouseLeftButtonUp(object sender, MouseButtonEventArgs e)
    {
        var wasPressed = pressedInside;
        pressedInside = false;
        if (!IsEnabled || !wasPressed) return;
        Browse();
        e.Handled = true;
    }

    private void OnKeyDown(object sender, KeyEventArgs e)
    {
        if (!IsEnabled || e.Key is not (Key.Enter or Key.Space)) return;
        Browse();
        e.Handled = true;
    }

    /// <summary>Opens the system file picker using the current <see cref="Accept"/> and <see cref="AllowMultiple"/> settings.</summary>
    public void Browse()
    {
        var dialog = new OpenFileDialog
        {
            Title = Title,
            Multiselect = AllowMultiple,
            Filter = BuildDialogFilter(Accept)
        };
        if (dialog.ShowDialog(Window.GetWindow(this)) == true && dialog.FileNames.Length > 0)
        {
            AcceptFiles(dialog.FileNames);
        }
    }

    /// <summary>Programmatically accepts a batch of files, applying <see cref="Accept"/> and <see cref="AllowMultiple"/>.</summary>
    public void AcceptFiles(IReadOnlyList<string> paths)
    {
        ArgumentNullException.ThrowIfNull(paths);
        var filtered = FilterFiles(paths, Accept, AllowMultiple);
        if (filtered.Count > 0) PublishFiles(filtered);
    }

    private void PublishFiles(IReadOnlyList<string> filtered)
    {
        SetCurrentValue(SelectedFilesProperty, filtered);
        FilesDropped?.Invoke(this, filtered);
        if (FilesDroppedCommand is { } command && command.CanExecute(filtered))
            command.Execute(filtered);
    }

    private IReadOnlyList<string> ExtractAcceptedFiles(DragEventArgs e)
    {
        e.Effects = DragDropEffects.None;
        if (!IsEnabled || (e.AllowedEffects & DragDropEffects.Copy) == 0)
            return Array.Empty<string>();
        string[]? raw;
        try
        {
            if (!e.Data.GetDataPresent(DataFormats.FileDrop))
                return Array.Empty<string>();
            raw = e.Data.GetData(DataFormats.FileDrop) as string[];
        }
        catch (Exception ex) when (ex is System.Runtime.InteropServices.COMException or System.Runtime.InteropServices.ExternalException)
        {
            return Array.Empty<string>();
        }
        if (raw is not { Length: > 0 })
            return Array.Empty<string>();
        var files = FilterFiles(raw, Accept, AllowMultiple);
        if (files.Count > 0) e.Effects = DragDropEffects.Copy;
        return files;
    }

    internal static IReadOnlyList<string> FilterFiles(IEnumerable<string> paths, string? accept, bool allowMultiple)
    {
        var allowed = AcceptedExtensions(accept);

        var result = new List<string>();
        foreach (var path in paths)
        {
            if (string.IsNullOrWhiteSpace(path)) continue;
            if (allowed.Length > 0 && !allowed.Any(extension => path.EndsWith(extension, StringComparison.OrdinalIgnoreCase))) continue;
            result.Add(path);
            if (!allowMultiple) break;
        }
        return result;
    }

    private static string[] AcceptedExtensions(string? accept)
    {
        if (string.IsNullOrWhiteSpace(accept)) return [];
        var tokens = accept.Split([',', ';', ' '], StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries);
        if (tokens.Any(t => t is "*" or "*.*")) return [];
        return tokens.Select(t => t.StartsWith("*.", StringComparison.Ordinal) ? t[1..] : t.StartsWith('.') ? t : "." + t)
            .Distinct(StringComparer.OrdinalIgnoreCase).ToArray();
    }

    private string BuildDialogFilter(string? accept)
    {
        var extensions = AcceptedExtensions(accept);
        var all = ControlText.FileFilter(this, "AllFiles", "All files", "*.*");
        if (extensions.Length == 0 || extensions.Any(e => e.Contains('|'))) return all;
        var joined = string.Join(";", extensions.Select(e => "*" + e));
        return ControlText.FileFilter(this, "AcceptedFiles", "Accepted files", joined) + "|" + all;
    }
}
