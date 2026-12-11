using System.Collections.ObjectModel;
using System.ComponentModel;
using System.Windows;

namespace NativeElementSourceProbe;

public sealed class Model : INotifyPropertyChanged
{
    private string name = "";
    private ChildModel? child = new();

    public string Name
    {
        get => name;
        set
        {
            if (name == value) return;
            name = value;
            PropertyChanged?.Invoke(this, new PropertyChangedEventArgs(nameof(Name)));
        }
    }

    public ChildModel? Child
    {
        get => child;
        set
        {
            if (ReferenceEquals(child, value)) return;
            child = value;
            PropertyChanged?.Invoke(this, new PropertyChangedEventArgs(nameof(Child)));
        }
    }

    public event PropertyChangedEventHandler? PropertyChanged;
}

public class FileSelection : DependencyObject
{
    public static readonly DependencyProperty SelectedFileProperty =
        DependencyProperty.Register(nameof(SelectedFile), typeof(string), typeof(FileSelection));
    public static readonly DependencyProperty ChildProperty =
        DependencyProperty.Register(nameof(Child), typeof(FileSelection), typeof(FileSelection));

    public string? SelectedFile
    {
        get => (string?)GetValue(SelectedFileProperty);
        set => SetValue(SelectedFileProperty, value);
    }

    public FileSelection? Child
    {
        get => (FileSelection?)GetValue(ChildProperty);
        set => SetValue(ChildProperty, value);
    }
}

public sealed class DerivedFileSelection : FileSelection
{
    public static readonly DependencyProperty FilesProperty =
        DependencyProperty.Register(nameof(Files), typeof(ObservableCollection<ChildModel>), typeof(DerivedFileSelection));

    public ObservableCollection<ChildModel> Files
    {
        get => (ObservableCollection<ChildModel>)GetValue(FilesProperty);
        set => SetValue(FilesProperty, value);
    }

    public new static readonly DependencyProperty SelectedFileProperty =
        DependencyProperty.Register(nameof(SelectedFile), typeof(string), typeof(DerivedFileSelection));

    public new string? SelectedFile
    {
        get => (string?)GetValue(SelectedFileProperty);
        set => SetValue(SelectedFileProperty, value);
    }
}

// Getter instrumentation is fixture-only: it detects stale notifications causing reevaluation.
public sealed class ChildModel : INotifyPropertyChanged
{
    private string name = "";
    internal int NameReadCount { get; private set; }

    public string Name
    {
        get { NameReadCount++; return name; }
        set
        {
            if (name == value) return;
            name = value;
            PropertyChanged?.Invoke(this, new PropertyChangedEventArgs(nameof(Name)));
        }
    }

    public event PropertyChangedEventHandler? PropertyChanged;
}
