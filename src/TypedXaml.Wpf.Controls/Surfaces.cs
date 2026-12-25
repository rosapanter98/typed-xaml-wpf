using System.Windows;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;

namespace TypedXaml.Wpf.Controls;

[TemplatedControl]
public sealed partial class Card : HeaderedContentControl { }

[TemplatedControl]
public sealed partial class Divider : Separator { }

[TemplatedControl]
public sealed partial class ExpandableSection : Expander
{
    [Part("HeaderSite")] private partial ToggleButton? HeaderSite { get; }
    [Part("Body")] private partial FrameworkElement? Body { get; }

    protected override void OnCollapsed()
    {
        if (Body?.IsKeyboardFocusWithin == true)
            HeaderSite?.Focus();
        base.OnCollapsed();
    }
}

[TemplatedControl]
public sealed partial class ToggleSwitch : CheckBox { }

/// <summary>A labeled setting with an editor on the right.</summary>
[TemplatedControl]
public sealed partial class SettingsCard : HeaderedContentControl
{
    [DependencyProperty] public partial string? Description { get; set; }
}

/// <summary>A settings group with a keyboard-accessible disclosure header.</summary>
[TemplatedControl]
public sealed partial class SettingsExpander : Expander
{
    [Part("HeaderSite")] private partial ToggleButton? HeaderSite { get; }
    [Part("Body")] private partial FrameworkElement? Body { get; }

    protected override void OnCollapsed()
    {
        if (Body?.IsKeyboardFocusWithin == true)
            HeaderSite?.Focus();
        base.OnCollapsed();
    }

    [DependencyProperty] public partial string? Description { get; set; }
}
