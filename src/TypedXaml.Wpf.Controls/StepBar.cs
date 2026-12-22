using System.Collections.Specialized;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using System.Windows.Input;

namespace TypedXaml.Wpf.Controls;

/// <summary>Completion state for an individual item in a <see cref="StepBar"/>.</summary>
public enum StepState
{
    Pending,
    Active,
    Completed
}

/// <summary>A horizontal multi-step progress indicator for wizards and workflows.</summary>
[TemplatedControl]
public sealed partial class StepBar : ItemsControl
{
    public static readonly RoutedUICommand SelectStepCommand = new("Select step", nameof(SelectStepCommand), typeof(StepBar));

    public static readonly DependencyProperty StepNumberProperty = DependencyProperty.RegisterAttached(
        "StepNumber", typeof(int), typeof(StepBar), new PropertyMetadata(1));

    public static readonly DependencyProperty StateProperty = DependencyProperty.RegisterAttached(
        "State", typeof(StepState), typeof(StepBar), new PropertyMetadata(StepState.Pending));

    public static int GetStepNumber(DependencyObject element) => (int)element.GetValue(StepNumberProperty);
    public static void SetStepNumber(DependencyObject element, int value) => element.SetValue(StepNumberProperty, value);

    public static StepState GetState(DependencyObject element) => (StepState)element.GetValue(StateProperty);
    public static void SetState(DependencyObject element, StepState value) => element.SetValue(StateProperty, value);

    [DependencyProperty(0, TwoWay = true)] public partial int StepIndex { get; set; }
    [DependencyProperty] public partial bool IsInteractive { get; set; }

    public event EventHandler<int>? StepClicked;

    public StepBar()
    {
        CommandBindings.Add(new CommandBinding(SelectStepCommand, OnSelectStepExecuted, OnSelectStepCanExecute));
        ItemContainerGenerator.StatusChanged += OnGeneratorStatusChanged;
    }

    private void OnSelectStepCanExecute(object sender, CanExecuteRoutedEventArgs e) => e.CanExecute = IsInteractive;

    private void OnSelectStepExecuted(object sender, ExecutedRoutedEventArgs e)
    {
        if (!IsInteractive || e.Parameter is not int stepNumber) return;
        var index = Math.Clamp(stepNumber - 1, 0, Math.Max(0, Items.Count - 1));
        SetCurrentValue(StepIndexProperty, index);
        StepClicked?.Invoke(this, index);
        e.Handled = true;
    }

    partial void OnIsInteractiveChanged(bool value) => CommandManager.InvalidateRequerySuggested();

    partial void OnStepIndexChanged(int value) => UpdateStepStates();

    protected override void OnItemsChanged(NotifyCollectionChangedEventArgs e)
    {
        base.OnItemsChanged(e);
        UpdateStepStates();
    }

    protected override void PrepareContainerForItemOverride(DependencyObject element, object item)
    {
        base.PrepareContainerForItemOverride(element, item);
        var index = ItemContainerGenerator.IndexFromContainer(element);
        if (index >= 0) ApplyStepMetadata(element, index);
    }

    private void OnGeneratorStatusChanged(object? sender, EventArgs e)
    {
        if (ItemContainerGenerator.Status == GeneratorStatus.ContainersGenerated)
            UpdateStepStates();
    }

    private void UpdateStepStates()
    {
        for (var i = 0; i < Items.Count; i++)
        {
            if (ItemContainerGenerator.ContainerFromIndex(i) is { } container)
                ApplyStepMetadata(container, i);
        }
    }

    private void ApplyStepMetadata(DependencyObject container, int index)
    {
        SetStepNumber(container, index + 1);
        var state = index < StepIndex ? StepState.Completed
            : index == StepIndex ? StepState.Active
            : StepState.Pending;
        SetState(container, state);
    }
}
