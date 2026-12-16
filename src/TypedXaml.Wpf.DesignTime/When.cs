namespace TypedXaml.Wpf.DesignTime;

/// <summary>Editor shape for a conditional declaration. The compiler checks setter names against the parent.</summary>
public sealed class When
{
    /// <summary>Gets or sets the name of an observed Boolean property for an inline condition.</summary>
    public string? Condition { get; set; }
}
