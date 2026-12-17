using System.Collections.Specialized;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;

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
    public static readonly DependencyProperty StepNumberProperty = DependencyProperty.RegisterAttached(
        "StepNumber", typeof(int), typeof(StepBar), new PropertyMetadata(1));

    public static readonly DependencyProperty StateProperty = DependencyProperty.RegisterAttached(
        "State", typeof(StepState), typeof(StepBar), new PropertyMetadata(StepState.Pending));

    public static int GetStepNumber(DependencyObject element) => (int)element.GetValue(StepNumberProperty);
    public static void SetStepNumber(DependencyObject element, int value) => element.SetValue(StepNumberProperty, value);

    public static StepState GetState(DependencyObject element) => (StepState)element.GetValue(StateProperty);
    public static void SetState(DependencyObject element, StepState value) => element.SetValue(StateProperty, value);

    [DependencyProperty(0)] public partial int StepIndex { get; set; }

    public StepBar()
    {
        ItemContainerGenerator.StatusChanged += OnGeneratorStatusChanged;
    }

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
