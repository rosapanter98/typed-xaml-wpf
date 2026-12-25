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

    /// <summary>Text bound to the grid view model to filter this string column.</summary>
    public static readonly System.Windows.DependencyProperty FilterProperty =
        System.Windows.DependencyProperty.Register(nameof(Filter), typeof(string), typeof(Column));

    /// <summary>Text bound to the grid view model to filter this string column.</summary>
    public string? Filter
    {
        get => (string?)GetValue(FilterProperty);
        set => SetValue(FilterProperty, value);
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
}
