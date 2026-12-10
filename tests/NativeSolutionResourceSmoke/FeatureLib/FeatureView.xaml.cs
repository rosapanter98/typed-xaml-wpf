using System.Windows.Controls;

namespace Wxsg.SolutionResources.App
{
    public sealed partial class FeatureView : UserControl
    {
        public FeatureView()
        {
            InitializeComponent();
            DataContext = new FeatureLib.FeatureModel();
        }
    }
}

namespace Wxsg.SolutionResources.FeatureLib
{
    internal sealed class FeatureModel
    {
        internal static string AppLabel => "App compiled binding";

        public string Label { get; init; } = "FeatureLib compiled binding";
    }
}
