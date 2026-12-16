namespace TypedXaml.Wpf.DesignTime;

/// <summary>Design-time shape for a typed column. Set IsReadOnly to false to opt into editing.</summary>
public sealed class Column : System.Windows.Controls.DataGridTextColumn
{
    /// <summary>Member path relative to the row.</summary>
    public string? Bind { get; set; }

    /// <summary>Split the final property name into words for the WPF header.</summary>
    public bool AutoHeader { get; set; }
}
