namespace TypedXaml.Wpf.DesignTime;

/// <summary>Design-time shape for a typed column. Set Editable to true to opt into editing.</summary>
public sealed class Column : System.Windows.Controls.DataGridTextColumn
{
    /// <summary>Member path relative to the row.</summary>
    public string? Bind { get; set; }

    /// <summary>Enable editing of a writable row property. Use either Editable or its inverse, IsReadOnly.</summary>
    public bool Editable { get; set; }

    /// <summary>Literal .NET column display format, such as N2 or yyyy-MM-dd.</summary>
    public string? Format { get; set; }

    /// <summary>Initial sort direction, Ascending or Descending. Columns take priority in declaration order.</summary>
    public string? Sort { get; set; }

    /// <summary>Include this string property in the grid's Search.</summary>
    public bool Searchable { get; set; }

    /// <summary>Override the grid's filter header choice for a text, enum or Boolean column.</summary>
    public bool FilterHeader { get; set; }

    /// <summary>Value bound to the grid view model to filter this string, enum, Boolean, scalar, or key-backed lookup column.</summary>
    public static readonly System.Windows.DependencyProperty FilterProperty =
        System.Windows.DependencyProperty.Register(nameof(Filter), typeof(object), typeof(Column));

    /// <summary>Value bound to the grid view model to filter this string, enum, Boolean, scalar, or key-backed lookup column.</summary>
    public object? Filter
    {
        get => GetValue(FilterProperty);
        set => SetValue(FilterProperty, value);
    }

    /// <summary>Identifies the inclusive lower bound for a numeric or DateOnly column.</summary>
    public static readonly System.Windows.DependencyProperty FilterMinProperty =
        System.Windows.DependencyProperty.Register(nameof(FilterMin), typeof(object), typeof(Column));

    /// <summary>Bind the minimum on the grid view model. A null bound leaves the range open.</summary>
    public object? FilterMin
    {
        get => GetValue(FilterMinProperty);
        set => SetValue(FilterMinProperty, value);
    }

    /// <summary>Identifies the inclusive upper bound for a numeric or DateOnly column.</summary>
    public static readonly System.Windows.DependencyProperty FilterMaxProperty =
        System.Windows.DependencyProperty.Register(nameof(FilterMax), typeof(object), typeof(Column));

    /// <summary>Bind the maximum on the grid view model. A null bound leaves the range open.</summary>
    public object? FilterMax
    {
        get => GetValue(FilterMaxProperty);
        set => SetValue(FilterMaxProperty, value);
    }

    /// <summary>Override the binding used when copying cells from this column to the clipboard. Lookup and Format columns copy displayed or formatted text automatically.</summary>
    public static readonly System.Windows.DependencyProperty ClipboardContentBindingProperty =
        System.Windows.DependencyProperty.Register(nameof(ClipboardContentBinding), typeof(System.Windows.Data.BindingBase), typeof(Column));

    /// <summary>Override the binding used when copying cells from this column to the clipboard. Lookup and Format columns copy displayed or formatted text automatically.</summary>
    public override System.Windows.Data.BindingBase? ClipboardContentBinding
    {
        get => (System.Windows.Data.BindingBase?)GetValue(ClipboardContentBindingProperty);
        set => SetValue(ClipboardContentBindingProperty, value);
    }

    /// <summary>Split the final property name into words for the WPF header.</summary>
    public bool AutoHeader { get; set; }

    /// <summary>Choices from the enclosing view model or a static collection resource.</summary>
    public static readonly System.Windows.DependencyProperty LookupProperty =
        System.Windows.DependencyProperty.Register(nameof(Lookup), typeof(System.Collections.IEnumerable), typeof(Column));

    /// <summary>Choices from the enclosing view model or a static collection resource.</summary>
    public System.Collections.IEnumerable? Lookup
    {
        get => (System.Collections.IEnumerable?)GetValue(LookupProperty);
        set => SetValue(LookupProperty, value);
    }

    /// <summary>Property path to the visible label on a lookup item.</summary>
    public string? DisplayMemberPath { get; set; }

    /// <summary>Property path to the lookup key stored in the row. Omit to select whole items.</summary>
    public string? SelectedValuePath { get; set; }

    /// <summary>Cell editing template resource. The data context is the row.</summary>
    public System.Windows.DataTemplate? Editor { get; set; }

    /// <summary>Live column summary displayed below the column header: Sum, Count, Avg, Average, Min, or Max.</summary>
    public string? Summary { get; set; }
}
