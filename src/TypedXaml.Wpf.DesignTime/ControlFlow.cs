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
public sealed class For : System.Windows.Controls.ItemsControl
{
    /// <summary>Identifies the collection.</summary>
    public static readonly DependencyProperty EachProperty =
        DependencyProperty.Register(nameof(Each), typeof(IEnumerable), typeof(For));

    /// <summary>Gets or sets the collection whose items supply the template's DataContext.</summary>
    public IEnumerable? Each { get => (IEnumerable?)GetValue(EachProperty); set => SetValue(EachProperty, value); }
}

/// <summary>Editor shape for the optional empty-state branch inside <see cref="For"/>.</summary>
public sealed class Empty : System.Windows.Controls.ContentControl
{
}

/// <summary>Editor shape for multi-branch conditional content in a Native view.</summary>
public sealed class Switch : System.Windows.Controls.ItemsControl
{
    /// <summary>Identifies the selector value.</summary>
    public static readonly DependencyProperty ValueProperty =
        DependencyProperty.Register(nameof(Value), typeof(object), typeof(Switch));

    /// <summary>Gets or sets the value matched against each <see cref="Case"/>.</summary>
    public object? Value { get => GetValue(ValueProperty); set => SetValue(ValueProperty, value); }
}

/// <summary>Editor shape for async task-driven loading, error, and loaded states in a Native view.</summary>
public sealed class Await : System.Windows.Controls.ItemsControl
{
    /// <summary>Identifies the observed task.</summary>
    public static readonly DependencyProperty TaskProperty =
        DependencyProperty.Register(nameof(Task), typeof(object), typeof(Await));

    /// <summary>Gets or sets the Task&lt;T&gt; observed by this view.</summary>
    public object? Task { get => GetValue(TaskProperty); set => SetValue(TaskProperty, value); }
}

/// <summary>Editor shape for the pending branch inside <see cref="Await"/>.</summary>
public sealed class Loading : System.Windows.Controls.ContentControl { }

/// <summary>Editor shape for the faulted branch inside <see cref="Await"/>.</summary>
public sealed class Error : System.Windows.Controls.ContentControl { }

/// <summary>Editor shape for the canceled task branch inside <see cref="Await"/>.</summary>
public sealed class Canceled : System.Windows.Controls.ContentControl { }

/// <summary>Editor shape for the completed result branch inside <see cref="Await"/>.</summary>
public sealed class Loaded : System.Windows.Controls.ContentControl { }
