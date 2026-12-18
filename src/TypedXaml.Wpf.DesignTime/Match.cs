using System.Collections.ObjectModel;
using System.Windows;
using System.Windows.Markup;
using System.Xaml;
using WpfContentControl = System.Windows.Controls.ContentControl;

namespace TypedXaml.Wpf.DesignTime;

/// <summary>Exposes the ordered match cases to the WPF editor schema.</summary>
/// <remarks>Native compilation selects the template. Designer metadata does not change the host.</remarks>
public static class Match
{
    private static readonly AttachableMemberIdentifier CasesMember = new(typeof(Match), "Cases");

    /// <summary>Gets the template cases declared on a content control.</summary>
    [AttachedPropertyBrowsableForType(typeof(WpfContentControl))]
    public static Collection<MatchBranch> GetCases(WpfContentControl control)
    {
        if (AttachablePropertyServices.TryGetProperty<Collection<MatchBranch>>(control, CasesMember, out var cases) &&
            cases is not null)
            return cases;

        cases = new Collection<MatchBranch>();
        SetCases(control, cases);
        return cases;
    }

    /// <summary>Stores the ordered cases without applying a content template.</summary>
    public static void SetCases(WpfContentControl control, Collection<MatchBranch> cases) =>
        AttachablePropertyServices.SetProperty(control, CasesMember, cases);
}

/// <summary>The template shared by the two Match branch shapes in the editor schema.</summary>
[ContentProperty(nameof(MatchBranch.Template))]
public abstract class MatchBranch
{
    /// <summary>Gets or sets the data template to display for this branch.</summary>
    public DataTemplate? Template { get; set; }
}

/// <summary>A template branch selected when its condition is true or its switch value matches.</summary>
public sealed class Case : MatchBranch
{
    /// <summary>Gets or sets the Boolean condition compiled by Typed XAML.</summary>
    public string When { get; set; } = string.Empty;

    /// <summary>Gets or sets the value matched against <see cref="Switch.Value"/>.</summary>
    public string Is { get; set; } = string.Empty;
}

/// <summary>The unconditional fallback template branch.</summary>
public sealed class Default : MatchBranch
{
}
