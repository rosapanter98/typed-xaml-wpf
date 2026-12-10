using System.Windows.Data;

namespace TypedXaml.Wpf.DesignTime;

/// <summary>Designer schema for an ordinary WPF binding to the target itself.</summary>
public sealed class SelfExtension : Binding
{
    /// <summary>Creates a self binding with an optional named path.</summary>
    public SelfExtension() => RelativeSource = System.Windows.Data.RelativeSource.Self;

    /// <summary>Creates a self binding with a positional path.</summary>
    /// <param name="path">The property path on the target.</param>
    public SelfExtension(string path) : base(path) => RelativeSource = System.Windows.Data.RelativeSource.Self;
}

/// <summary>Designer schema for an ordinary WPF binding to the templated parent.</summary>
public sealed class TemplatedParentExtension : Binding
{
    /// <summary>Creates a templated-parent binding with an optional named path.</summary>
    public TemplatedParentExtension() => RelativeSource = System.Windows.Data.RelativeSource.TemplatedParent;

    /// <summary>Creates a templated-parent binding with a positional path.</summary>
    /// <param name="path">The property path on the templated parent.</param>
    public TemplatedParentExtension(string path) : base(path) =>
        RelativeSource = System.Windows.Data.RelativeSource.TemplatedParent;
}
