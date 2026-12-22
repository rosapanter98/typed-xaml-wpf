using System.Collections.ObjectModel;
using System.ComponentModel;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;

namespace TypedXaml.Wpf.Controls;

/// <summary>A single star entry displayed inside a <see cref="Rating"/> control.</summary>
public sealed class RatingStar : INotifyPropertyChanged
{
    private bool isFilled;
    private string label = string.Empty;

    public event PropertyChangedEventHandler? PropertyChanged;

    public int Index { get; init; }

    public bool IsFilled
    {
        get => isFilled;
        internal set
        {
            if (isFilled == value) return;
            isFilled = value;
            PropertyChanged?.Invoke(this, new PropertyChangedEventArgs(nameof(IsFilled)));
        }
    }

    public string Label
    {
        get => label;
        internal set
        {
            if (label == value) return;
            label = value;
            PropertyChanged?.Invoke(this, new PropertyChangedEventArgs(nameof(Label)));
        }
    }
}

/// <summary>A keyboard-accessible star rating control.</summary>
[TemplatedControl]
public sealed partial class Rating : Control
{
    public static readonly RoutedUICommand SelectStarCommand = new("Select rating", nameof(SelectStarCommand), typeof(Rating));

    private bool synchronizing;

    [DependencyProperty(0, TwoWay = true, Coerce = nameof(CoerceRating))] public partial int Value { get; set; }
    [DependencyProperty(5)] public partial int Maximum { get; set; }
    [DependencyProperty] public partial bool IsReadOnly { get; set; }
    [DependencyProperty(true)] public partial bool AllowClear { get; set; }
    [DependencyProperty] public partial ObservableCollection<RatingStar>? Stars { get; private set; }

    public event EventHandler<int>? ValueChanged;

    // Coercion keeps the requested value, so Value can be set or bound before Maximum.
    private int CoerceRating(int value) => Math.Clamp(value, 0, Math.Max(1, Maximum));

    public Rating()
    {
        CommandBindings.Add(new CommandBinding(SelectStarCommand, OnSelectStarExecuted, OnSelectStarCanExecute));
        Stars = new ObservableCollection<RatingStar>();
        RebuildStars(raiseEvent: false);
    }

    partial void OnValueChanged(int value) => RebuildStars(raiseEvent: true);
    partial void OnMaximumChanged(int value) => RebuildStars(raiseEvent: false);

    protected override void OnKeyDown(KeyEventArgs e)
    {
        base.OnKeyDown(e);
        if (e.Handled || IsReadOnly) return;

        switch (e.Key)
        {
            case Key.Right or Key.Up:
                SetCurrentValue(ValueProperty, Math.Min(Maximum, Value + 1));
                e.Handled = true;
                break;
            case Key.Left or Key.Down:
                SetCurrentValue(ValueProperty, Math.Max(0, Value - 1));
                e.Handled = true;
                break;
            case Key.Home:
                SetCurrentValue(ValueProperty, 0);
                e.Handled = true;
                break;
            case Key.End:
                SetCurrentValue(ValueProperty, Maximum);
                e.Handled = true;
                break;
        }
    }

    private void OnSelectStarCanExecute(object sender, CanExecuteRoutedEventArgs e) => e.CanExecute = !IsReadOnly;

    private void OnSelectStarExecuted(object sender, ExecutedRoutedEventArgs e)
    {
        if (IsReadOnly || e.Parameter is not int index) return;
        var next = AllowClear && index == Value ? 0 : index;
        SetCurrentValue(ValueProperty, next);
        e.Handled = true;
    }

    private void RebuildStars(bool raiseEvent)
    {
        if (synchronizing) return;
        synchronizing = true;
        var valueClamped = false;
        try
        {
            var max = Math.Max(1, Maximum);
            if (Maximum != max) SetCurrentValue(MaximumProperty, max);
            var previous = Value;
            CoerceValue(ValueProperty);
            var current = Value;
            valueClamped = current != previous;

            var list = Stars ?? (Stars = new ObservableCollection<RatingStar>());
            if (list.Count == max)
            {
                for (var i = 0; i < max; i++)
                {
                    list[i].IsFilled = i + 1 <= current;
                    list[i].Label = $"{i + 1} of {max}";
                }
            }
            else
            {
                list.Clear();
                for (var i = 1; i <= max; i++)
                    list.Add(new RatingStar { Index = i, IsFilled = i <= current, Label = $"{i} of {max}" });
            }
        }
        finally
        {
            synchronizing = false;
        }

        if (raiseEvent || valueClamped) ValueChanged?.Invoke(this, Value);
    }
}
