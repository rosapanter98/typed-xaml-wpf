using System.Windows.Controls;

namespace TypedXaml.Wpf.Controls;

/// <summary>A compact horizontal segmented selector with full keyboard navigation.</summary>
[TemplatedControl]
public sealed partial class SegmentedControl : ListBox
{
    public SegmentedControl()
    {
        SelectionMode = SelectionMode.Single;
    }
}
