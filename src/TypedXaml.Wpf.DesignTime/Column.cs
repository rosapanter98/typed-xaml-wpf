namespace TypedXaml.Wpf.DesignTime;

/// <summary>Design-time shape for a typed column. Set Editable to true to opt into editing.</summary>
public sealed class Column : System.Windows.Controls.DataGridTextColumn
{
    /// <summary>Member path relative to the row.</summary>
    public string? Bind { get; set; }

    /// <summary>Enable editing of a writable row property. Use either Editable or its inverse, IsReadOnly.</summary>
    public bool Editable { get; set; }

    /// <summary>Literal .NET display format for a read-only text column, such as N2 or yyyy-MM-dd.</summary>
    public string? Format { get; set; }

    /// <summary>Split the final property name into words for the WPF header.</summary>
    public bool AutoHeader { get; set; }

    /// <summary>Collection resource for a native combo box column.</summary>
    public System.Collections.IEnumerable? Lookup { get; set; }

    /// <summary>Property path to the visible label on a lookup item.</summary>
    public string? DisplayMemberPath { get; set; }

    /// <summary>Property path to the lookup key stored in the row. Omit to select whole items.</summary>
    public string? SelectedValuePath { get; set; }

    /// <summary>Cell editing template resource. The data context is the row.</summary>
    public System.Windows.DataTemplate? Editor { get; set; }
}
