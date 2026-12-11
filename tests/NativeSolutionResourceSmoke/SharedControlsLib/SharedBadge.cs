using System.Windows.Controls;
using System.Windows.Markup;
using Wxsg.SolutionResources.SharedThemesLib;

[assembly: XmlnsDefinition("urn:typed-xaml-solution-controls", "Wxsg.SolutionResources.SharedControlsLib")]

namespace Wxsg.SolutionResources.SharedControlsLib;

public sealed class SharedBadge : Border
{
    public string Caption => "Shared controls caption";

    public SharedBadge()
    {
        Tag = typeof(ThemeMarker).Assembly.GetName().Name;
    }
}
