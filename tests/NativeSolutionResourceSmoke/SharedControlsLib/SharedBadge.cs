using System.Windows.Controls;
using Wxsg.SolutionResources.SharedThemesLib;

namespace Wxsg.SolutionResources.SharedControlsLib;

public sealed class SharedBadge : Border
{
    public SharedBadge()
    {
        Tag = typeof(ThemeMarker).Assembly.GetName().Name;
    }
}
