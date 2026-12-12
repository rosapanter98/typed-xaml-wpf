using System.Text.Json;
using System.Xml;
using XamlToCSharpGenerator.WPF.Framework;

namespace TypedXaml.Wpf.Tool;

internal static partial class Program
{
    private sealed class SourceGenReport(bool switching = false)
    {
        public const string Properties = "TypedXamlEnabled,TypedXamlBackend,_TypedXamlSourceGenEnabled,TypedXamlDefaultCompile," +
            "TypedXamlInferClassFromPath,TypedXamlAutoMergeClasslessResources,TypedXamlGlobalXmlnsPrefixes";
        private const string Xaml = "http://schemas.microsoft.com/winfx/2006/xaml";
        private const string Presentation = "http://schemas.microsoft.com/winfx/2006/xaml/presentation";
        private readonly List<string> findings = [];

        private void Review(string message)
        {
            if (switching) throw new InvalidDataException(message.Trim());
            findings.Add(message);
        }

        public bool Inspect(Evaluation project, JsonElement properties, JsonElement items, CancellationToken token)
        {
            string Value(string name) => properties.GetProperty(name).GetString()?.Trim() ?? "";
            bool Is(string name, string value) => Value(name).Equals(value, StringComparison.OrdinalIgnoreCase);

            if (!project.Project.EndsWith(".csproj", StringComparison.OrdinalIgnoreCase) ||
                !Is("TypedXamlBackend", "SourceGen") || Is("TypedXamlEnabled", "false") ||
                Is("_TypedXamlSourceGenEnabled", "false")) return false;

            // Before restore the package targets may be absent. Require a direct reference
            // in that case so a solution-wide backend setting doesn't flag stock projects.
            if (!Is("_TypedXamlSourceGenEnabled", "true") && !items.GetProperty("PackageReference").EnumerateArray()
                    .Any(item => string.Equals(item.GetProperty("Identity").GetString(), "TypedXaml.Wpf", StringComparison.OrdinalIgnoreCase)))
                return false;

            findings.Add($"{project} selects TypedXamlBackend=SourceGen.");
            if (Is("TypedXamlInferClassFromPath", "true"))
                Review("  Remove TypedXamlInferClassFromPath and give each view with code-behind an explicit x:Class.");
            var autoMerge = Is("TypedXamlAutoMergeClasslessResources", "true");
            if (autoMerge)
                Review("  Replace TypedXamlAutoMergeClasslessResources with explicit resource merges where needed.");

            var aliases = WpfGlobalXmlnsPrefixes.Parse(Value("TypedXamlGlobalXmlnsPrefixes"));
            // SourceGen defaults to true before restore. Only Native accepts auto.
            var selection = Value("TypedXamlDefaultCompile");
            var defaultCompile = true;
            if (selection.Length != 0 && !bool.TryParse(selection, out defaultCompile))
                throw new InvalidDataException($"{project} requires TypedXamlDefaultCompile=true or false for SourceGen.");
            foreach (var kind in new[] { "Page", "ApplicationDefinition" })
            foreach (var item in items.GetProperty(kind).EnumerateArray())
            {
                token.ThrowIfCancellationRequested();
                var selected = defaultCompile;
                if (item.TryGetProperty("TypedXamlCompile", out var metadata) && !string.IsNullOrWhiteSpace(metadata.GetString()) &&
                    !bool.TryParse(metadata.GetString(), out selected))
                    throw new InvalidDataException($"Invalid TypedXamlCompile on {ProjectHookChecks.ReadFullPath(item)}.");
                // SourceGen can pass classless Page items to the theme loader even
                // when they aren't selected for generated C#.
                var checkDictionary = autoMerge && kind == "Page";
                if (selected || checkDictionary)
                    InspectXaml(ProjectHookChecks.ReadFullPath(item), selected, checkDictionary, aliases);
                else if (switching)
                    throw new InvalidDataException($"Review the opted-out XAML item {ProjectHookChecks.ReadFullPath(item)} manually.");
            }
            return true;
        }

        private void InspectXaml(string path, bool selected, bool checkDictionary, Dictionary<string, string> aliases)
        {
            // XAML permits omitted namespace declarations. Track just the prefixes needed
            // for directives, including nested declarations that shadow the project aliases.
            using var stream = File.OpenRead(path);
            using var reader = new XmlTextReader(path, stream)
                { Namespaces = false, DtdProcessing = DtdProcessing.Prohibit, XmlResolver = null };
            var namespaces = new XmlNamespaceManager(reader.NameTable);
            namespaces.AddNamespace("x", Xaml);
            namespaces.AddNamespace("", Presentation);
            foreach (var (prefix, uri) in aliases)
                if (prefix is not ("xml" or "xmlns")) namespaces.AddNamespace(prefix, uri);

            if (reader.MoveToContent() != XmlNodeType.Element)
                throw new InvalidDataException($"Missing XAML root in {path}.");
            do
            {
                if (reader.NodeType == XmlNodeType.EndElement) namespaces.PopScope();
                if (reader.NodeType != XmlNodeType.Element) continue;

                namespaces.PushScope();
                while (reader.MoveToNextAttribute())
                {
                    if (reader.Name == "xmlns") namespaces.AddNamespace("", reader.Value);
                    else if (reader.Name.StartsWith("xmlns:", StringComparison.Ordinal) && reader.Name is not ("xmlns:xml" or "xmlns:xmlns"))
                        namespaces.AddNamespace(reader.Name[6..], reader.Value);
                }
                reader.MoveToElement();
                var root = reader.Depth == 0;
                var hasClass = false;
                while (reader.MoveToNextAttribute())
                {
                    var colon = reader.Name.IndexOf(':');
                    if (colon < 1 || namespaces.LookupNamespace(reader.Name[..colon]) is not (Xaml or "http://schemas.microsoft.com/winfx/2009/xaml"))
                        continue;
                    var directive = reader.Name[(colon + 1)..];
                    if (root && directive == "Class") hasClass = !string.IsNullOrWhiteSpace(reader.Value);
                    if (!root && directive == "TypeArguments")
                        Review($"  {path}({reader.LineNumber},{reader.LinePosition}) Replace child x:TypeArguments with a concrete C# subclass.");
                }
                reader.MoveToElement();
                if (root && !hasClass)
                {
                    if (switching)
                        throw new InvalidDataException($"Review {path} manually. Automatic switching requires class-backed views.");
                    var colon = reader.Name.IndexOf(':');
                    if (checkDictionary && reader.Name[(colon + 1)..] == "ResourceDictionary" &&
                        namespaces.LookupNamespace(colon < 0 ? "" : reader.Name[..colon]) is Presentation or "clr-namespace:System.Windows;assembly=PresentationFramework")
                        findings.Add($"  {path}({reader.LineNumber},{reader.LinePosition}) Check whether this dictionary relies on automatic merging.");
                    return;
                }
                if (!selected) return;
                if (reader.IsEmptyElement) namespaces.PopScope();
            } while (reader.Read());
        }

        public void Print()
        {
            if (findings.Count == 0)
            {
                Console.WriteLine("No C# WPF projects selecting SourceGen found in this configuration.");
                return;
            }
            foreach (var finding in findings) Console.WriteLine(finding);
            Console.WriteLine("After review, remove the SourceGen setting or select Native. Rebuild and test your views and resources.");
        }
    }
}
