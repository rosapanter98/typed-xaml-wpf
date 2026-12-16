using System.Collections.Specialized;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using System.Windows.Input;

namespace TypedXaml.Wpf.Controls;

/// <summary>Root-to-leaf path. Ancestors invoke NavigateCommand with the original item.</summary>
[TemplatedControl]
public sealed partial class Breadcrumbs : ItemsControl
{
    [DependencyProperty] public partial ICommand? NavigateCommand { get; set; }

    private static readonly DependencyPropertyKey IsCurrentKey = DependencyProperty.RegisterAttachedReadOnly(
        "IsCurrent", typeof(bool), typeof(Breadcrumbs), new PropertyMetadata(false));
    public static readonly DependencyProperty IsCurrentProperty = IsCurrentKey.DependencyProperty;
    public static bool GetIsCurrent(DependencyObject item) => (bool)item.GetValue(IsCurrentProperty);

    private DependencyObject? current;

    public Breadcrumbs() => ItemContainerGenerator.StatusChanged += (_, _) =>
    {
        if (ItemContainerGenerator.Status == GeneratorStatus.ContainersGenerated)
            UpdateCurrent();
    };

    protected override bool IsItemItsOwnContainerOverride(object item) => false;
    protected override DependencyObject GetContainerForItemOverride() => new ContentControl();

    protected override void OnItemsChanged(NotifyCollectionChangedEventArgs e)
    {
        base.OnItemsChanged(e);
        // Removal and move can change the last item without generating any containers.
        UpdateCurrent();
    }

    private void UpdateCurrent()
    {
        var last = Items.Count == 0 ? null : ItemContainerGenerator.ContainerFromIndex(Items.Count - 1);
        if (last == current) return;
        current?.ClearValue(IsCurrentKey);
        current = last;
        current?.SetValue(IsCurrentKey, true);
    }
}
