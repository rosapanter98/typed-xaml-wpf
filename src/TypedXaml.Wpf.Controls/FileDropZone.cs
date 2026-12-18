using System.IO;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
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
    [DependencyProperty] public partial IReadOnlyList<string>? SelectedFiles { get; set; }

    /// <summary>Raised when one or more matching files are dropped or picked via the file dialog.</summary>
    public event EventHandler<IReadOnlyList<string>>? FilesDropped;

    private bool pressedInside;

    public FileDropZone()
    {
        AllowDrop = true;
        Focusable = true;
        Cursor = Cursors.Hand;
        DragEnter += OnDragOverOrEnter;
        DragOver += OnDragOverOrEnter;
        DragLeave += OnDragLeave;
        Drop += OnDrop;
        MouseLeftButtonDown += OnMouseLeftButtonDown;
        MouseLeftButtonUp += OnMouseLeftButtonUp;
        MouseLeave += (_, _) => pressedInside = false;
        KeyDown += OnKeyDown;
    }

    private void OnDragOverOrEnter(object sender, DragEventArgs e)
    {
        var files = ExtractAcceptedFiles(e.Data);
        if (files.Count > 0)
        {
            e.Effects = DragDropEffects.Copy;
            SetCurrentValue(IsDragOverProperty, true);
        }
        else
        {
            e.Effects = DragDropEffects.None;
            SetCurrentValue(IsDragOverProperty, false);
        }
        e.Handled = true;
    }

    private void OnDragLeave(object sender, DragEventArgs e)
    {
        SetCurrentValue(IsDragOverProperty, false);
    }

    private void OnDrop(object sender, DragEventArgs e)
    {
        SetCurrentValue(IsDragOverProperty, false);
        var files = ExtractAcceptedFiles(e.Data);
        if (files.Count > 0)
            AcceptFiles(files);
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
            var files = FilterFiles(dialog.FileNames, Accept, AllowMultiple);
            if (files.Count > 0)
                AcceptFiles(files);
        }
    }

    /// <summary>Programmatically accepts a batch of files, applying <see cref="Accept"/> and <see cref="AllowMultiple"/>.</summary>
    public void AcceptFiles(IReadOnlyList<string> paths)
    {
        var filtered = FilterFiles(paths, Accept, AllowMultiple);
        if (filtered.Count == 0) return;
        SetCurrentValue(SelectedFilesProperty, filtered);
        FilesDropped?.Invoke(this, filtered);
        if (FilesDroppedCommand is { } command && command.CanExecute(filtered))
            command.Execute(filtered);
    }

    private IReadOnlyList<string> ExtractAcceptedFiles(IDataObject data)
    {
        if (!data.GetDataPresent(DataFormats.FileDrop)) return Array.Empty<string>();
        if (data.GetData(DataFormats.FileDrop) is not string[] raw || raw.Length == 0) return Array.Empty<string>();
        return FilterFiles(raw, Accept, AllowMultiple);
    }

    internal static IReadOnlyList<string> FilterFiles(IEnumerable<string> paths, string? accept, bool allowMultiple)
    {
        HashSet<string>? allowed = null;
        if (!string.IsNullOrWhiteSpace(accept))
        {
            allowed = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
            foreach (var token in accept.Split([',', ';', ' '], StringSplitOptions.RemoveEmptyEntries))
            {
                var trimmed = token.Trim();
                if (trimmed.Length == 0 || trimmed == "*" || trimmed == "*.*") { allowed = null; break; }
                if (trimmed.StartsWith("*.", StringComparison.Ordinal)) trimmed = trimmed.Substring(1);
                if (!trimmed.StartsWith(".", StringComparison.Ordinal)) trimmed = "." + trimmed;
                allowed.Add(trimmed);
            }
        }

        var result = new List<string>();
        foreach (var path in paths)
        {
            if (string.IsNullOrWhiteSpace(path)) continue;
            if (allowed is not null && !allowed.Contains(Path.GetExtension(path))) continue;
            result.Add(path);
            if (!allowMultiple) break;
        }
        return result;
    }

    private static string BuildDialogFilter(string? accept)
    {
        if (string.IsNullOrWhiteSpace(accept)) return "All files (*.*)|*.*";
        var patterns = accept.Split([',', ';', ' '], StringSplitOptions.RemoveEmptyEntries)
            .Select(t => t.Trim())
            .Where(t => t.Length > 0 && t != "*" && t != "*.*")
            .Select(t => t.StartsWith("*.", StringComparison.Ordinal) ? t : t.StartsWith(".", StringComparison.Ordinal) ? "*" + t : "*." + t)
            .Distinct(StringComparer.OrdinalIgnoreCase)
            .ToArray();
        if (patterns.Length == 0) return "All files (*.*)|*.*";
        var joined = string.Join(";", patterns);
        return $"Accepted files ({joined})|{joined}|All files (*.*)|*.*";
    }
}
