using System.Collections;
using System.Windows;

namespace TypedXaml.Wpf.DesignTime;

/// <summary>Editor shape for conditionally mounted content in a Native view.</summary>
public sealed class If : System.Windows.Controls.ItemsControl
{
    /// <summary>Identifies the condition.</summary>
    public static readonly DependencyProperty WhenProperty =
        DependencyProperty.Register(nameof(When), typeof(bool), typeof(If));

    /// <summary>Determines whether the compiled view creates this subtree.</summary>
    public bool When { get => (bool)GetValue(WhenProperty); set => SetValue(WhenProperty, value); }
}

/// <summary>Editor shape for the optional fallback branch inside <see cref="If"/>.</summary>
public sealed class Else : System.Windows.Controls.ContentControl
{
}

/// <summary>Editor shape for a Native item template.</summary>
public sealed class For : System.Windows.Controls.ContentControl
{
    /// <summary>Identifies the collection.</summary>
    public static readonly DependencyProperty EachProperty =
        DependencyProperty.Register(nameof(Each), typeof(IEnumerable), typeof(For));

    /// <summary>Gets or sets the collection whose items supply the template's DataContext.</summary>
    public IEnumerable? Each { get => (IEnumerable?)GetValue(EachProperty); set => SetValue(EachProperty, value); }
}
