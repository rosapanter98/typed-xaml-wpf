using System.Resources;
using System.Windows;
using System.Windows.Controls;

namespace SourceGenDesktopSigningSmoke;

internal static class Program
{
    [STAThread]
    private static void Main()
    {
        if (new View().Content is not GeneratedCaption { Text: "Generated view" })
            throw new InvalidOperationException("The SourceGen view did not initialize.");

        var assembly = typeof(Program).Assembly;
        var manifestName = assembly.GetManifestResourceNames()
            .Single(name => name.EndsWith(".g.resources", StringComparison.OrdinalIgnoreCase));
        using var resources = new ResourceReader(assembly.GetManifestResourceStream(manifestName)!);
        resources.GetResourceData("palette.baml", out var resourceType, out _);
        if (resourceType != "ResourceTypeCode.Stream")
            throw new InvalidOperationException("Expected the deferred palette BAML stream.");

        var palette = new ResourceDictionary
        {
            Source = new Uri("pack://application:,,,/SourceGenDesktopSigningSmoke;component/Palette.xaml")
        };
        if (palette["PaletteValue"] is not LocalResource { Text: "Deferred dictionary" })
            throw new InvalidOperationException("WPF did not load the local type from deferred BAML.");
        Console.WriteLine("SourceGen view and deferred BAML passed.");
    }
}

public partial class View
{
    public View() => InitializeComponent();
}

public sealed class GeneratedCaption : TextBlock
{
}

public sealed class LocalResource
{
    public string? Text { get; set; }
}
