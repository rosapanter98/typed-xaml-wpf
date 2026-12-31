using System.IO;
using System.Windows;
using System.Windows.Controls;
using Microsoft.Win32;

namespace TypedXaml.Wpf.Controls;

/// <summary>Picker dialog mode for <see cref="FilePathBox"/>.</summary>
public enum FilePathMode
{
    OpenFile,
    SaveFile,
    Folder
}

/// <summary>A themed file or folder path input with a Browse button and drag-and-drop support.</summary>
[TemplatedControl]
public sealed partial class FilePathBox : Control
{
    [Part] private partial Button? BrowseButton { get; }

    [DependencyProperty(TwoWay = true)] public partial string? Path { get; set; }
    [DependencyProperty(FilePathMode.OpenFile)] public partial FilePathMode Mode { get; set; }
    [DependencyProperty("All files (*.*)|*.*")] public partial string? Filter { get; set; }
    [DependencyProperty("Select a path...")] public partial string? Placeholder { get; set; }
    [DependencyProperty("Browse...")] public partial string BrowseText { get; set; }
    [DependencyProperty] public partial string? DialogTitle { get; set; }
    [DependencyProperty(true)] public partial bool AllowDropPath { get; set; }

    public FilePathBox()
    {
        AllowDrop = true;
        PreviewDragOver += OnPreviewDragOver;
        Drop += OnDrop;
    }

    [OnClick(nameof(BrowseButton))]
    private void OnBrowseClick()
    {
        var selected = ShowPickerDialog();
        if (!string.IsNullOrEmpty(selected))
            SetCurrentValue(PathProperty, selected);
    }

    private string? ShowPickerDialog()
    {
        var initialDir = TryGetInitialDirectory(Path);
        string DialogFilter() => Filter != null &&
            DependencyPropertyHelper.GetValueSource(this, FilterProperty).BaseValueSource != BaseValueSource.Default
                ? Filter : ControlText.FileFilter(this, "AllFiles", "All files", "*.*");
        switch (Mode)
        {
            case FilePathMode.Folder:
            {
                var dialog = new OpenFolderDialog
                {
                    Title = DialogTitle ?? ControlText.Get(this, "SelectFolder", "Select folder"),
                    InitialDirectory = initialDir ?? string.Empty
                };
                return dialog.ShowDialog(Window.GetWindow(this)) == true ? dialog.FolderName : null;
            }
            case FilePathMode.SaveFile:
            {
                var fileName = !string.IsNullOrWhiteSpace(Path) && !Directory.Exists(Path)
                    ? System.IO.Path.GetFileName(Path)
                    : string.Empty;
                var dialog = new SaveFileDialog
                {
                    Title = DialogTitle ?? ControlText.Get(this, "SaveFile", "Save file"),
                    Filter = DialogFilter(),
                    InitialDirectory = initialDir ?? string.Empty,
                    FileName = fileName
                };
                return dialog.ShowDialog(Window.GetWindow(this)) == true ? dialog.FileName : null;
            }
            default:
            {
                var dialog = new OpenFileDialog
                {
                    Title = DialogTitle ?? ControlText.Get(this, "OpenFile", "Open file"),
                    Filter = DialogFilter(),
                    InitialDirectory = initialDir ?? string.Empty
                };
                return dialog.ShowDialog(Window.GetWindow(this)) == true ? dialog.FileName : null;
            }
        }
    }

    private static string? TryGetInitialDirectory(string? path)
    {
        if (string.IsNullOrWhiteSpace(path)) return null;
        try
        {
            // The Windows dialogs reject relative paths and forward slashes.
            path = System.IO.Path.GetFullPath(path);
            if (Directory.Exists(path)) return path;
            var dir = System.IO.Path.GetDirectoryName(path);
            return !string.IsNullOrEmpty(dir) && Directory.Exists(dir) ? dir : null;
        }
        catch
        {
            return null;
        }
    }

    private void OnPreviewDragOver(object sender, DragEventArgs e)
    {
        if (!IsEnabled || !AllowDropPath || (e.AllowedEffects & DragDropEffects.Copy) == 0) return;
        try
        {
            if (!e.Data.GetDataPresent(DataFormats.FileDrop)) return;
        }
        catch (Exception ex) when (ex is System.Runtime.InteropServices.COMException or System.Runtime.InteropServices.ExternalException)
        {
            return;
        }
        e.Effects = DragDropEffects.Copy;
        e.Handled = true;
    }

    private void OnDrop(object sender, DragEventArgs e)
    {
        if (!IsEnabled || !AllowDropPath || (e.AllowedEffects & DragDropEffects.Copy) == 0) return;
        string[]? files;
        try
        {
            if (!e.Data.GetDataPresent(DataFormats.FileDrop)) return;
            files = e.Data.GetData(DataFormats.FileDrop) as string[];
        }
        catch (Exception ex) when (ex is System.Runtime.InteropServices.COMException or System.Runtime.InteropServices.ExternalException)
        {
            return;
        }
        if (files is { Length: > 0 })
        {
            var candidate = files[0];
            if (Mode == FilePathMode.Folder && File.Exists(candidate))
                candidate = System.IO.Path.GetDirectoryName(candidate) ?? candidate;
            SetCurrentValue(PathProperty, candidate);
            e.Handled = true;
        }
    }
}
