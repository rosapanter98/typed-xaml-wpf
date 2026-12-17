using System.Windows.Controls;
using System.Windows.Media;

namespace TypedXaml.Wpf.Controls;

/// <summary>A circular user avatar showing a photo or automatic initials from <see cref="DisplayName"/>.</summary>
[TemplatedControl]
public sealed partial class Avatar : Control
{
    [DependencyProperty] public partial string? DisplayName { get; set; }
    [DependencyProperty] public partial ImageSource? Source { get; set; }
    [DependencyProperty("?")] public partial string Initials { get; private set; }

    public Avatar() => UpdateInitials();

    partial void OnDisplayNameChanged(string? value) => UpdateInitials();

    private void UpdateInitials()
    {
        var name = DisplayName?.Trim();
        if (string.IsNullOrEmpty(name))
        {
            Initials = "?";
            return;
        }
        var parts = name.Split(' ', StringSplitOptions.RemoveEmptyEntries);
        if (parts.Length == 1)
            Initials = char.ToUpperInvariant(parts[0][0]).ToString();
        else
            Initials = string.Concat(char.ToUpperInvariant(parts[0][0]), char.ToUpperInvariant(parts[^1][0]));
    }
}
