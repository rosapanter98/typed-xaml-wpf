namespace TypedXaml.Wpf.DesignTime;

/// <summary>Design-time shape for a read-only typed column in a DataGrid.Columns collection.</summary>
public sealed class Column : System.Windows.Controls.DataGridTextColumn
{
    /// <summary>Member path relative to the row.</summary>
    public string? Bind { get; set; }
}
