using System.Text.Encodings.Web;
using System.Text.Json;
using System.Text.RegularExpressions;
using System.Xml;
using System.Xml.Linq;
using TypedXaml.Wpf.Build.Tasks;

namespace TypedXaml.Wpf.Tool;

internal static partial class PerfAnalyzer
{
    internal enum PerfSeverity { High, Medium, Info }

    internal sealed record PerfRule(string Id, PerfSeverity Severity, string Title);

    internal sealed record PerfFinding(
        string RuleId,
        PerfSeverity Severity,
        string Project,
        string File,
        int Line,
        int Column,
        string Message,
        string Suggestion);

    internal sealed record PerfFileSummary(
        string Project,
        string File,
        int TotalFindings,
        IReadOnlyDictionary<string, int> BySeverity,
        IReadOnlyDictionary<string, int> ByRule);

    internal sealed record PerfReport(
        string Input,
        int ProjectsScanned,
        int XamlFilesScanned,
        IReadOnlyList<PerfFileSummary> Files,
        IReadOnlyList<PerfFinding> Findings,
        IReadOnlyList<string> ParseWarnings);

    internal static readonly PerfRule Perf001 = new("PERF001", PerfSeverity.High, "Unvirtualized list/grid");
    internal static readonly PerfRule Perf002 = new("PERF002", PerfSeverity.High, "DataTrigger inside DataTemplate");
    internal static readonly PerfRule Perf003 = new("PERF003", PerfSeverity.Medium, "DynamicResource inside DataTemplate");
    internal static readonly PerfRule Perf004 = new("PERF004", PerfSeverity.Medium, "MultiBinding, PriorityBinding or IValueConverter inside DataTemplate");
    internal static readonly PerfRule Perf005 = new("PERF005", PerfSeverity.Info, "Uncompiled Binding inside DataTemplate");

    private static readonly PerfRule[] AllRules = [Perf001, Perf002, Perf003, Perf004, Perf005];

    private static readonly HashSet<string> ListControlNames = new(StringComparer.Ordinal)
    {
        "ListBox", "ListView", "DataGrid", "ItemsControl"
    };

    private static readonly string[] VirtualizationFlags =
        ["ScrollViewer.CanContentScroll", "EnableRowVirtualization", "VirtualizingPanel.IsVirtualizing"];

    private static readonly HashSet<string> NonVirtualizingPanelNames = new(StringComparer.Ordinal)
    {
        "StackPanel", "WrapPanel"
    };

    private static readonly HashSet<string> SkippedDirectories = new(StringComparer.OrdinalIgnoreCase)
    {
        "bin", "obj", ".git", ".vs", "node_modules"
    };

    private static readonly JsonSerializerOptions JsonOptions = new()
    {
        WriteIndented = true,
        Encoder = JavaScriptEncoder.UnsafeRelaxedJsonEscaping
    };

    [GeneratedRegex(@"Project\([^)]+\)\s*=\s*""[^""]+"",\s*""([^""]+\.csproj)""", RegexOptions.IgnoreCase | RegexOptions.CultureInvariant)]
    private static partial Regex SlnProjectPattern();

    internal static int Run(string[] args)
    {
        if (!TryParseArgs(args, out var targetArg, out var json, out var showHelp))
        {
            Console.Error.WriteLine("Usage: dotnet typed-xaml analyze <project.csproj|solution.sln|solution.slnx> --perf [--json]");
            return 2;
        }

        if (showHelp)
        {
            Console.WriteLine("dotnet typed-xaml analyze <project.csproj|solution.sln|solution.slnx> --perf [--json]");
            return 0;
        }

        try
        {
            var input = ResolveInputPath(targetArg);
            if (input is null)
            {
                Console.Error.WriteLine("Pass an existing C# project, solution, XAML file, or directory.");
                return 2;
            }

            var report = AnalyzeTarget(input);
            foreach (var warning in report.ParseWarnings)
                Console.Error.WriteLine(warning);

            if (json)
                Console.WriteLine(FormatJsonReport(report));
            else
                Console.Write(FormatTextReport(report));

            return 0;
        }
        catch (Exception error) when (error is IOException or UnauthorizedAccessException or ArgumentException or
                                      InvalidDataException or XmlException)
        {
            Console.Error.WriteLine(error.Message);
            return 1;
        }
    }

    private static bool TryParseArgs(string[] args, out string? target, out bool json, out bool showHelp)
    {
        target = null;
        json = false;
        showHelp = false;
        var perfSeen = false;

        if (args.Length < 2 || args[0] != "analyze")
            return false;

        for (var i = 1; i < args.Length; i++)
        {
            var arg = args[i];
            if (arg is "--help" or "-h")
            {
                showHelp = true;
                return true;
            }
            if (arg == "--perf" && !perfSeen)
            {
                perfSeen = true;
                continue;
            }
            if (arg == "--json" && !json)
            {
                json = true;
                continue;
            }
            if (!arg.StartsWith("-", StringComparison.Ordinal) && target is null)
            {
                target = arg;
                continue;
            }
            return false;
        }

        return perfSeen;
    }

    private static string? ResolveInputPath(string? targetArg)
    {
        if (targetArg is not null)
        {
            var full = Path.GetFullPath(targetArg);
            if (File.Exists(full))
            {
                var ext = Path.GetExtension(full).ToLowerInvariant();
                return ext is ".csproj" or ".sln" or ".slnx" or ".xaml" ? full : null;
            }
            return Directory.Exists(full) ? full : null;
        }

        var cwd = Directory.GetCurrentDirectory();
        var projects = Directory.GetFiles(cwd, "*.csproj");
        if (projects.Length == 1) return Path.GetFullPath(projects[0]);

        var solutions = Directory.GetFiles(cwd, "*.slnx").Concat(Directory.GetFiles(cwd, "*.sln")).ToArray();
        if (solutions.Length == 1) return Path.GetFullPath(solutions[0]);

        return null;
    }

    internal static PerfReport AnalyzeTarget(string inputPath)
    {
        var fullInput = Path.GetFullPath(inputPath);
        var targets = DiscoverXamlTargets(fullInput, out var projectsScanned);
        var findings = new List<PerfFinding>();
        var warnings = new List<string>();

        foreach (var (project, file) in targets)
        {
            if (!File.Exists(file)) continue;
            string content;
            try
            {
                content = NativeInputFile.ReadAllText(file);
            }
            catch (Exception error) when (error is IOException or UnauthorizedAccessException)
            {
                warnings.Add($"Warning: Could not read {file}: {error.Message}");
                continue;
            }

            try
            {
                var fileFindings = AnalyzeXaml(content, file, project);
                findings.AddRange(fileFindings);
            }
            catch (XmlException error)
            {
                warnings.Add($"Warning: Could not parse XAML in {file}({error.LineNumber},{error.LinePosition}): {error.Message}");
            }
        }

        var sortedFindings = findings
            .OrderBy(f => f.File, StringComparer.OrdinalIgnoreCase)
            .ThenBy(f => f.Line)
            .ThenBy(f => f.Column)
            .ThenBy(f => f.RuleId, StringComparer.Ordinal)
            .ToArray();

        var fileSummaries = sortedFindings
            .GroupBy(f => f.File, StringComparer.OrdinalIgnoreCase)
            .OrderBy(g => g.Key, StringComparer.OrdinalIgnoreCase)
            .Select(group =>
            {
                var items = group.ToArray();
                return new PerfFileSummary(
                    items[0].Project,
                    group.Key,
                    items.Length,
                    CountBySeverity(items),
                    CountByRule(items));
            })
            .ToArray();

        return new PerfReport(fullInput, projectsScanned, targets.Count, fileSummaries, sortedFindings, warnings);
    }

    internal static IReadOnlyList<PerfFinding> AnalyzeXaml(string xaml, string filePath, string projectPath = "")
    {
        var document = XDocument.Parse(xaml, LoadOptions.SetLineInfo | LoadOptions.PreserveWhitespace);
        const string design = "http://schemas.microsoft.com/expression/blend/2008";
        if (xaml.Contains(design, StringComparison.Ordinal))
        {
            document.Descendants().Where(e => e.Name.NamespaceName == design).Remove();
            document.Descendants().Attributes().Where(a => a.Name.NamespaceName == design).Remove();
        }
        if (document.Root is null) return [];

        var findings = new List<PerfFinding>();
        VisitElement(document.Root, insideDataTemplate: false, new PanelResources(), filePath, projectPath, findings);
        return findings;
    }

    private static readonly XNamespace Xaml = "http://schemas.microsoft.com/winfx/2006/xaml";
    private static readonly XNamespace Presentation = "http://schemas.microsoft.com/winfx/2006/xaml/presentation";
    private static readonly XNamespace TypedXamlNamespace = "urn:typed-xaml";

    // Standalone snippets may omit xmlns. An explicitly different namespace is not WPF.
    private static bool IsWpf(XNamespace? ns) => ns == Presentation || ns == XNamespace.None;

    private static string? WpfName(XElement? element) =>
        element is not null && IsWpf(element.Name.Namespace) ? element.Name.LocalName : null;

    private static string? ExtensionName(XElement owner, MarkupExtensionNode node)
    {
        var colon = node.Name.IndexOf(':');
        var ns = colon < 0 ? owner.GetDefaultNamespace() :
            colon > 0 ? owner.GetNamespaceOfPrefix(node.Name[..colon]) : null;
        return IsWpf(ns) || ns == TypedXamlNamespace && node.LocalName is "Bind" or "BindExtension" or "Resource"
            ? node.LocalName : null;
    }

    private static bool IsNullExtension(XElement owner, string? value) =>
        value is not null && ParseMarkupExtension(value) is { LocalName: "Null" } nil && IsXamlName(owner, nil.Name);

    private static bool IsXamlName(XElement owner, string name)
    {
        var colon = name.IndexOf(':');
        return colon > 0 && owner.GetNamespaceOfPrefix(name[..colon]) == Xaml;
    }

    private readonly record struct ResourceKey(string Name, XNamespace? TypeNamespace = null)
    {
        public override string ToString() => TypeNamespace is null ? Name : $"{{x:Type {Name}}}";

        public static ResourceKey? Read(XElement owner, string? token, bool type = false)
        {
            if (string.IsNullOrEmpty(token)) return null;
            if (token.StartsWith("{}", StringComparison.Ordinal)) token = token[2..];
            else if (token.StartsWith('{'))
            {
                var node = ParseMarkupExtension(token);
                if (node?.LocalName is not ("Type" or "TypeExtension") || !IsXamlName(owner, node.Name))
                    return null;
                token = node.Arguments.FirstOrDefault(a => a.Name is null or "TypeName")?.RawValue.Trim('\'', '"');
                if (string.IsNullOrEmpty(token)) return null;
                type = true;
            }
            if (!type) return new ResourceKey(token);
            var colon = token.IndexOf(':');
            if (colon < 0) return new ResourceKey(token, owner.GetDefaultNamespace());
            return colon > 0 && owner.GetNamespaceOfPrefix(token[..colon]) is { } ns
                ? new ResourceKey(token[(colon + 1)..], ns)
                : null;
        }
    }

    private readonly record struct ResourceMatch(XElement? Entry, bool Unknown = false);

    private sealed class ResourceScope
    {
        private readonly ResourceScope? _parent;
        private readonly XElement? _externalSource;
        private readonly Dictionary<ResourceKey, XElement> _entries = [];

        private ResourceScope(XElement dictionary, ResourceScope? outer)
        {
            // Keep each merge separate. A later declaration can be invisible at a static use site.
            foreach (var merged in dictionary.Elements().Where(e => WpfName(e) == "ResourceDictionary.MergedDictionaries").Elements())
                outer = new ResourceScope(merged, outer);
            _parent = outer;
            if (FindAttribute(dictionary, "Source") is not null) _externalSource = dictionary;
            foreach (var entry in dictionary.Elements())
            {
                var key = entry.Attribute(Xaml + "Key") is { } explicitKey
                    ? ResourceKey.Read(entry, explicitKey.Value)
                    : WpfName(entry) == "Style"
                        ? ReadStyleTargetType(entry)
                        : null;
                if (key is { } id) _entries[id] = entry;
            }
        }

        private static ResourceKey? ReadStyleTargetType(XElement style)
        {
            if (FindAttribute(style, "TargetType") is { } attribute)
                return ResourceKey.Read(style, attribute.Value.Trim(), type: true);

            var property = style.Elements().FirstOrDefault(e => WpfName(e) == "Style.TargetType");
            if (property is null) return null;

            if (property.Elements().FirstOrDefault() is { } child)
            {
                if (child.Name != Xaml + "Type" && child.Name != Xaml + "TypeExtension")
                    return null;
                if (child.Attribute("TypeName") is { } typeNameAttr)
                    return ResourceKey.Read(child, typeNameAttr.Value.Trim(), type: true);
                var typeNameElement = child.Elements().FirstOrDefault(e =>
                    e.Name == Xaml + "Type.TypeName" || e.Name == Xaml + "TypeExtension.TypeName");
                return typeNameElement is null
                    ? null
                    : ResourceKey.Read(typeNameElement, typeNameElement.Value.Trim(), type: true);
            }

            return ResourceKey.Read(property, property.Value.Trim(), type: true);
        }

        public static ResourceScope? Enter(XElement element, ResourceScope? outer)
        {
            if (!element.HasElements) return outer;
            var resources = WpfName(element) == "ResourceDictionary"
                ? element
                : element.Elements().FirstOrDefault(e => IsWpf(e.Name.Namespace) && e.Name.LocalName.EndsWith(".Resources", StringComparison.Ordinal));
            if (resources is null) return outer;
            if (resources.Elements().FirstOrDefault() is { } dictionary && WpfName(dictionary) == "ResourceDictionary" &&
                dictionary.Attribute(Xaml + "Key") is null)
                resources = dictionary;
            return new ResourceScope(resources, outer);
        }

        public ResourceMatch Find(ResourceKey key, XElement use, bool isDynamic)
        {
            for (ResourceScope? scope = this; scope is not null; scope = scope._parent)
            {
                if (scope._entries.TryGetValue(key, out var entry) && Visible(entry))
                    return new ResourceMatch(entry);
                if (scope._externalSource is { } source && Visible(source))
                    return new ResourceMatch(null, Unknown: true);
            }
            return default;

            bool Visible(XElement entry) => isDynamic || XNode.CompareDocumentOrder(entry, use) < 0;
        }
    }

    private sealed class PanelResources
    {
        private readonly Dictionary<(XElement Owner, bool WithStyles), ResourceScope?> _scopes = [];
        private readonly Dictionary<XElement, Dictionary<string, PanelSetting>> _styleSettings = [];

        private ResourceScope? ScopeFor(XElement owner, bool withStyles)
        {
            if (_scopes.TryGetValue((owner, withStyles), out var cached)) return cached;
            var outer = owner.Parent is null ? null : ScopeFor(owner.Parent, withStyles);
            if (withStyles && !owner.Name.LocalName.Contains('.'))
            {
                // Dynamic lookup prefers local resources, then the applied style and its base styles,
                // then the parent. An unresolved base can hide a key on the parent.
                if (!TryStyleChain(owner, out var chain)) outer = null;
                if (chain is not null)
                    foreach (var applied in chain)
                        outer = ResourceScope.Enter(applied, outer);
            }
            return _scopes[(owner, withStyles)] = ResourceScope.Enter(owner, outer);
        }

        private ResourceMatch FindResource(ResourceScope? scope, ResourceKey key, XElement use, bool isDynamic)
        {
            var match = scope?.Find(key, use, isDynamic) ?? default;
            // A StaticResource alias captures its target at declaration time, even for a dynamic use.
            while (match.Entry is { } entry && WpfName(entry) is "StaticResource" or "StaticResourceExtension" &&
                   ResourceReference(null, entry).Key is { } alias)
                match = ScopeFor(entry, withStyles: false)?.Find(alias, entry, isDynamic: false) ?? default;
            return match;
        }

        public XElement? FindTemplate(ResourceKey key, XElement owner, XElement use, bool isDynamic, ResourceScope? setterScope)
        {
            var scope = isDynamic ? ScopeFor(owner, withStyles: true) : setterScope ?? ScopeFor(use, withStyles: false);
            var entry = FindResource(scope, key, use, isDynamic).Entry;
            if (entry is null || WpfName(entry) != "ItemsPanelTemplate") return null;
            if (isDynamic && owner.Ancestors().FirstOrDefault(e =>
                    WpfName(e) is "DataTemplate" or "HierarchicalDataTemplate") is { } template &&
                (WpfName(template.Parent) == "ResourceDictionary" ||
                 (template.Parent is { } parent && IsWpf(parent.Name.Namespace) &&
                  parent.Name.LocalName.EndsWith(".Resources", StringComparison.Ordinal))) &&
                !entry.Ancestors().Contains(template))
                return null; // A reusable template's consumer can override a dynamic key.
            return entry;
        }

        private bool TryStyleChain(XElement owner, out Stack<XElement>? chain)
        {
            chain = null;
            if (!TryStyle(owner, "Style", out var style)) return false;
            while (style is not null)
            {
                chain ??= new();
                if (chain.Contains(style)) return false;
                chain.Push(style);
                if (!TryStyle(style, "BasedOn", out style)) return false;
            }
            return true;
        }

        private bool TryStyle(XElement owner, string property, out XElement? style)
        {
            var attribute = FindAttribute(owner, property);
            var suffix = "." + property;
            var element = owner.Elements().FirstOrDefault(e => IsWpf(e.Name.Namespace) && e.Name.LocalName.EndsWith(suffix, StringComparison.Ordinal))
                ?.Elements().FirstOrDefault();
            style = null;
            if (WpfName(element) == "Style")
            {
                style = element;
                return true;
            }
            if (attribute is null && element is null)
            {
                if (property == "BasedOn") return true;
                var type = new ResourceKey(owner.Name.LocalName, owner.Name.Namespace);
                var implicitStyle = FindResource(ScopeFor(owner, withStyles: false), type, owner, isDynamic: true);
                style = implicitStyle.Entry;
                return !implicitStyle.Unknown && (style is null || WpfName(style) == "Style");
            }
            if (element?.Name == Xaml + "Null" || IsNullExtension(owner, attribute?.Value))
                return true;
            var (key, isDynamic) = ResourceReference(attribute, element);
            if (key is not { } id) return false;
            style = FindResource(ScopeFor(owner, withStyles: false), id, element ?? owner, isDynamic).Entry;
            return WpfName(style) == "Style";
        }

        // Resolve the style chain once for all settings. A missing key means
        // the default applies. A present but empty setting means the value is unknown.
        public Dictionary<string, PanelSetting> ReadSettings(XElement owner)
        {
            var settings = new Dictionary<string, PanelSetting>(StringComparer.Ordinal);
            // Only the default-panel check for a plain ItemsControl needs its source.
            var checkSource = owner.Name.LocalName == "ItemsControl";
            foreach (var attribute in owner.Attributes())
                if (IsWpf(attribute.Name.Namespace) && PanelProperty(attribute.Name.LocalName, checkSource) is { } name)
                    settings[name] = new PanelSetting(attribute, null);
            foreach (var child in owner.Elements())
                if (PanelProperty(WpfName(child), checkSource) is { } name)
                    settings[name] = new PanelSetting(null, child);

            if (!TryStyleChain(owner, out var chain))
            {
                settings.TryAdd("ItemsPanel", default);
                return settings;
            }
            if (chain is null) return settings;

            XElement? declaringStyle = null;
            foreach (var style in chain)
            {
                foreach (var (name, value) in StyleSettings(style))
                {
                    if (name == "ItemsSource" && !checkSource) continue;
                    // A local expression always wins. Conditional and ambiguous setters
                    // stay unknown even if another style supplies a constant value.
                    if (settings.TryGetValue(name, out var previous) && previous.Setter is null) continue;
                    settings[name] = value;
                    if (name == "ItemsPanel") declaringStyle = style;
                }
            }
            if (declaringStyle is null || settings["ItemsPanel"].Setter is null) return settings;

            // A static setter sees its own style's resources, including base styles, before
            // dictionaries around the declaration. A derived style cannot change that capture.
            var declaration = declaringStyle.Parent is { } parent ? ScopeFor(parent, withStyles: false) : null;
            foreach (var style in chain)
            {
                declaration = ResourceScope.Enter(style, declaration);
                if (style == declaringStyle) break;
            }
            settings["ItemsPanel"] = settings["ItemsPanel"] with { Scope = declaration };
            return settings;
        }

        private Dictionary<string, PanelSetting> StyleSettings(XElement style)
        {
            if (_styleSettings.TryGetValue(style, out var cached)) return cached;
            var settings = new Dictionary<string, PanelSetting>(StringComparer.Ordinal);
            foreach (var (name, setter) in PanelSetters(style))
            {
                settings[name] = settings.ContainsKey(name) || setter.Attribute("TargetName") is not null
                    ? default : new PanelSetting(setter.Attribute("Value"),
                        setter.Elements().FirstOrDefault(e => WpfName(e) == "Setter.Value"), setter);
            }
            foreach (var trigger in style.Elements().Where(e => WpfName(e) == "Style.Triggers").Elements())
                foreach (var (name, _) in PanelSetters(trigger))
                    settings[name] = default;
            return _styleSettings[style] = settings;
        }

        private static IEnumerable<(string Name, XElement Setter)> PanelSetters(XElement block)
        {
            var setters = block.Elements().Where(e => WpfName(e)?.EndsWith(".Setters", StringComparison.Ordinal) == true);
            foreach (var setter in block.Elements().Concat(setters.Elements()))
            {
                if (WpfName(setter) != "Setter") continue;
                var propertyElement = setter.Element(setter.Name.Namespace + "Setter.Property");
                var property = (setter.Attribute("Property")?.Value ?? propertyElement?.Value)?.Trim();
                if (string.IsNullOrEmpty(property)) continue;
                var colon = property.IndexOf(':');
                if (colon > 0 && (propertyElement ?? setter).GetNamespaceOfPrefix(property[..colon]) == Presentation)
                    property = property[(colon + 1)..];
                if (PanelProperty(property) is { } name) yield return (name, setter);
            }
        }

        private static string? PanelProperty(string? name, bool checkSource = true) => name switch
        {
            "ItemsSource" or "ItemsControl.ItemsSource" when checkSource => "ItemsSource",
            "ItemsPanel" or "ItemsControl.ItemsPanel" or "ListBox.ItemsPanel"
                or "ListView.ItemsPanel" or "DataGrid.ItemsPanel" => "ItemsPanel",
            "EnableRowVirtualization" or "DataGrid.EnableRowVirtualization" => "EnableRowVirtualization",
            "VirtualizingStackPanel.IsVirtualizing" or "VirtualizingPanel.IsVirtualizing" => "VirtualizingPanel.IsVirtualizing",
            "ScrollViewer.CanContentScroll" => name,
            _ => null
        };
    }

    private readonly record struct PanelSetting(XAttribute? Attribute, XElement? Element, XElement? Setter = null,
        ResourceScope? Scope = null);

    private static void VisitElement(
        XElement element,
        bool insideDataTemplate,
        PanelResources resources,
        string filePath,
        string projectPath,
        List<PerfFinding> findings)
    {
        var localName = WpfName(element);

        // PERF001: Unvirtualized list/grid controls (anywhere in XAML, including inside templates).
        if (localName is not null && ListControlNames.Contains(localName))
            CheckListVirtualization(element, resources, filePath, projectPath, findings);

        if (insideDataTemplate)
        {
            // PERF002: DataTrigger / MultiDataTrigger inside DataTemplate.
            if (localName is "DataTrigger" or "MultiDataTrigger")
            {
                var (line, col) = GetLineInfo(element);
                findings.Add(new PerfFinding(
                    Perf002.Id,
                    Perf002.Severity,
                    projectPath,
                    filePath,
                    line,
                    col,
                    $"<{localName}> inside <DataTemplate> can create binding expressions for each realized row.",
                    "Check the direct trigger report, or consider an inline {= ...} expression or direct {Bind ...} binding."));
            }

            // PERF003: <DynamicResource> element syntax inside DataTemplate.
            if (localName is "DynamicResource" or "DynamicResourceExtension")
            {
                var (line, col) = GetLineInfo(element);
                findings.Add(new PerfFinding(
                    Perf003.Id,
                    Perf003.Severity,
                    projectPath,
                    filePath,
                    line,
                    col,
                    "<DynamicResource> inside <DataTemplate> incurs per-row dynamic resource lookup and listener overhead on realization/scroll.",
                    "Use {StaticResource ...} or {tx:Resource ...} for static lookups, or hoist dynamic theme lookups outside the template."));
            }

            // PERF004: <MultiBinding> / <PriorityBinding> element syntax inside DataTemplate.
            if (IsCompositeBinding(localName))
            {
                var (line, col) = GetLineInfo(element);
                findings.Add(new PerfFinding(
                    Perf004.Id,
                    Perf004.Severity,
                    projectPath,
                    filePath,
                    line,
                    col,
                    $"<{localName}> inside <DataTemplate> can create multiple BindingExpressions for each realized row.",
                    CompositeBindingSuggestion(localName)));
            }

            // PERF004 / PERF005: <Binding> element syntax inside DataTemplate.
            if (localName is "Binding" or "BindingExtension")
                CheckBindingElementInTemplate(element, filePath, projectPath, findings);
        }

        // HierarchicalDataTemplate binds its own ItemsSource on each generated tree item.
        if (insideDataTemplate || localName == "HierarchicalDataTemplate")
            CheckAttributesInTemplate(element, filePath, projectPath, findings);

        var childInsideDataTemplate = insideDataTemplate || localName is "DataTemplate" or "HierarchicalDataTemplate";
        foreach (var child in element.Elements())
            VisitElement(child, childInsideDataTemplate, resources, filePath, projectPath, findings);
    }

    private static void CheckListVirtualization(
        XElement element,
        PanelResources resources,
        string filePath,
        string projectPath,
        List<PerfFinding> findings)
    {
        var controlName = element.Name.LocalName;
        var flaggedOnControl = false;
        var settings = resources.ReadSettings(element);

        var hasPreset = element.Attributes().Any(a =>
            (IsWpf(a.Name.Namespace) || a.Name.Namespace == TypedXamlNamespace) &&
            a.Name.LocalName is "Virtualize" or "Items.Virtualize" &&
            string.Equals(a.Value.Trim(), "true", StringComparison.OrdinalIgnoreCase));

        // The preset writes local values. It does not replace a panel supplied by a style.
        if (!hasPreset)
        {
            foreach (var flag in VirtualizationFlags)
            {
                if (flag == "EnableRowVirtualization" && controlName != "DataGrid") continue;
                // DataGrid coerces IsVirtualizing from EnableRowVirtualization.
                // Conflicting declarations can depend on property application order.
                if (flag == "VirtualizingPanel.IsVirtualizing" && controlName == "DataGrid" &&
                    settings.ContainsKey("EnableRowVirtualization")) continue;
                if (!settings.TryGetValue(flag, out var value) ||
                    !string.Equals((value.Attribute?.Value ?? value.Element?.Value)?.Trim(), "false",
                        StringComparison.OrdinalIgnoreCase)) continue;
                var reference = value.Setter is null ? (XObject?)value.Attribute ?? value.Element! : element;
                var (line, col) = GetLineInfo(reference);
                var subject = value.Setter is null ? $"<{controlName}>" : $"The style applied to <{controlName}>";
                var name = value.Attribute?.Name.LocalName ?? value.Element?.Name.LocalName;
                findings.Add(new PerfFinding(
                    Perf001.Id, Perf001.Severity, projectPath, filePath, line, col,
                    $"{subject} sets {(value.Setter is null ? name : flag)}=\"False\", which can disable UI virtualization.",
                    $"Remove the disabling value or set {flag}=\"True\" to allow row virtualization."));
                flaggedOnControl = true;
                break;
            }
        }

        if (settings.TryGetValue("ItemsPanel", out var setting))
        {
            var (itemsPanelAttr, itemsPanelProp, setter, setterScope) = setting;
            if (itemsPanelAttr is null && itemsPanelProp is null) return;
            var item = itemsPanelProp?.Elements().FirstOrDefault();
            var (key, isDynamic) = ResourceReference(itemsPanelAttr, item);
            var value = key is { } id
                ? resources.FindTemplate(id, element, item ?? setter ?? element, isDynamic, setterScope)
                : item;
            var panel = value is not null && WpfName(value) == "ItemsPanelTemplate"
                ? value.Elements().FirstOrDefault(e => !e.Name.LocalName.Contains('.'))
                : value;
            // An explicit but unresolved override (e.g. an application resource) is not the WPF default.
            if (panel is null || WpfName(panel) is not { } panelName || !NonVirtualizingPanelNames.Contains(panelName)) return;

            // Report shared setters at each affected control, since dynamic keys can vary per use.
            var reference = key is null ? panel : (XObject?)itemsPanelAttr ?? item!;
            var (line, col) = GetLineInfo(setter is null ? reference : element);
            var subject = setter is null ? $"<{controlName}>" : $"The style applied to <{controlName}>";
            findings.Add(new PerfFinding(
                Perf001.Id,
                Perf001.Severity,
                projectPath,
                filePath,
                line,
                col,
                key is null
                    ? $"{subject} overrides ItemsPanel with non-virtualizing <{panelName}>, defeating UI virtualization."
                    : $"{subject} uses ItemsPanel template '{key}' backed by non-virtualizing <{panelName}>.",
                key is null
                    ? $"Replace <{panelName}> with <VirtualizingStackPanel>."
                    : $"Replace <{panelName}> in ItemsPanelTemplate '{key}' with <VirtualizingStackPanel>."));
            return;
        }

        // An ItemsControl without an override defaults to a non-virtualizing StackPanel.
        if (controlName == "ItemsControl" && !flaggedOnControl && !hasPreset)
        {
            if (!settings.TryGetValue("ItemsSource", out var source) ||
                source.Attribute is null && source.Element is null ||
                source.Attribute is { } a && IsNullExtension(a.Parent!, a.Value) ||
                source.Element?.Element(Xaml + "Null") is not null) return;

            var (line, col) = GetLineInfo(element);
            findings.Add(new PerfFinding(
                Perf001.Id,
                Perf001.Severity,
                projectPath,
                filePath,
                line,
                col,
                "<ItemsControl> with ItemsSource defaults to a non-virtualizing StackPanel.",
                "Use <ListBox> or supply a virtualizing ItemsPanel and a scrolling template."));
        }
    }

    private static bool IsCompositeBinding([System.Diagnostics.CodeAnalysis.NotNullWhen(true)] string? name) =>
        name is "MultiBinding" or "MultiBindingExtension" or "PriorityBinding" or "PriorityBindingExtension";

    private static string CompositeBindingSuggestion(string name) =>
        name is "PriorityBinding" or "PriorityBindingExtension"
            ? "Consider a compiled inline {= ...} expression only if it preserves source priority and asynchronous fallback behavior."
            : "Replace with a compiled inline {= ...} expression or direct string interpolation.";

    private static void CheckBindingElementInTemplate(
        XElement element,
        string filePath,
        string projectPath,
        List<PerfFinding> findings)
    {
        var parentLocalName = WpfName(element.Parent);
        var isInsideComposite = IsCompositeBinding(parentLocalName) ||
            parentLocalName is "MultiBinding.Bindings" or "PriorityBinding.Bindings";
        var isTriggerBinding = parentLocalName is "DataTrigger.Binding" or "Condition.Binding";

        var hasConverter = FindAttribute(element, "Converter") is { } converter && !IsNullExtension(element, converter.Value) ||
            element.Elements().Any(e => WpfName(e) == "Binding.Converter" && e.Element(Xaml + "Null") is null);

        if (hasConverter)
        {
            var (line, col) = GetLineInfo(element);
            findings.Add(new PerfFinding(
                Perf004.Id,
                Perf004.Severity,
                projectPath,
                filePath,
                line,
                col,
                "<Binding> with IValueConverter inside <DataTemplate> can incur conversion and boxing costs for each realized row.",
                "Replace with a compiled inline {= ...} expression or direct string interpolation."));
            return;
        }

        if (!isInsideComposite && !isTriggerBinding)
        {
            var (line, col) = GetLineInfo(element);
            findings.Add(new PerfFinding(
                Perf005.Id,
                Perf005.Severity,
                projectPath,
                filePath,
                line,
                col,
                "Uncompiled reflection <Binding> inside <DataTemplate> allocates WPF BindingExpressions per row.",
                "Replace with compiled {Bind ...} on the TypedXaml direct binding engine."));
        }
    }

    private static void CheckAttributesInTemplate(
        XElement element,
        string filePath,
        string projectPath,
        List<PerfFinding> findings)
    {
        var elementLocalName = WpfName(element);
        foreach (var attribute in element.Attributes())
        {
            if (attribute.IsNamespaceDeclaration) continue;
            var raw = attribute.Value;
            if (raw.Length < 2 || raw[0] != '{' || raw[1] == '}') continue;

            var parsed = ParseMarkupExtension(raw);
            if (parsed is null) continue;

            var isTriggerBindingAttr =
                attribute.Name.LocalName == "Binding" &&
                elementLocalName is "DataTrigger" or "Condition";

            InspectMarkupExtension(parsed, attribute, isTriggerBindingAttr, filePath, projectPath, findings);
        }
    }

    private static void InspectMarkupExtension(
        MarkupExtensionNode node,
        XAttribute attribute,
        bool bindingAlreadyReported,
        string filePath,
        string projectPath,
        List<PerfFinding> findings)
    {
        var ext = ExtensionName(attribute.Parent!, node);
        var (line, col) = GetLineInfo(attribute);

        if (ext is "DynamicResource" or "DynamicResourceExtension")
        {
            findings.Add(new PerfFinding(
                Perf003.Id,
                Perf003.Severity,
                projectPath,
                filePath,
                line,
                col,
                $"{{DynamicResource}} on '{attribute.Name.LocalName}' inside <DataTemplate> incurs per-row dynamic resource lookup overhead on realization/scroll.",
                "Use {StaticResource ...} or {tx:Resource ...} for static lookups, or hoist dynamic theme lookups outside the template."));
        }
        else if (IsCompositeBinding(ext))
        {
            findings.Add(new PerfFinding(
                Perf004.Id,
                Perf004.Severity,
                projectPath,
                filePath,
                line,
                col,
                $"{{{ext}}} on '{attribute.Name.LocalName}' inside <DataTemplate> can create multiple BindingExpressions for each realized row.",
                CompositeBindingSuggestion(ext)));
        }
        else if (ext is "Binding" or "BindingExtension" or "Bind" or "BindExtension")
        {
            var hasConverter = node.Arguments.Any(a =>
                a.Name == "Converter" && !IsNullExtension(attribute.Parent!, a.RawValue));

            if (hasConverter)
            {
                findings.Add(new PerfFinding(
                    Perf004.Id,
                    Perf004.Severity,
                    projectPath,
                    filePath,
                    line,
                    col,
                    $"IValueConverter (Converter=) on '{attribute.Name.LocalName}' inside <DataTemplate> can incur per-row conversion and boxing costs.",
                    "Replace with a compiled inline {= ...} expression or direct string interpolation."));
            }
            else if (ext is "Binding" or "BindingExtension" && !bindingAlreadyReported)
            {
                findings.Add(new PerfFinding(
                    Perf005.Id,
                    Perf005.Severity,
                    projectPath,
                    filePath,
                    line,
                    col,
                    $"Uncompiled reflection {{Binding}} on '{attribute.Name.LocalName}' inside <DataTemplate> allocates WPF BindingExpressions per row.",
                    "Replace with compiled {Bind ...} on the TypedXaml direct binding engine."));
            }
        }

        foreach (var nested in node.NestedExtensions)
            InspectMarkupExtension(nested, attribute, IsCompositeBinding(ext), filePath, projectPath, findings);
    }

    private sealed record MarkupArgument(string? Name, string RawValue);

    private sealed record MarkupExtensionNode(
        string Name,
        string LocalName,
        IReadOnlyList<MarkupArgument> Arguments,
        IReadOnlyList<MarkupExtensionNode> NestedExtensions);

    private static MarkupExtensionNode? ParseMarkupExtension(string text)
    {
        var trimmed = text.Trim();
        if (trimmed.Length < 2 || trimmed[0] != '{' || trimmed[1] == '}' || trimmed[^1] != '}')
            return null;

        var inner = trimmed.AsSpan(1, trimmed.Length - 2).Trim();
        if (inner.IsEmpty) return null;

        // Read extension name up to whitespace or comma.
        var nameEnd = 0;
        while (nameEnd < inner.Length && !char.IsWhiteSpace(inner[nameEnd]) && inner[nameEnd] != ',')
            nameEnd++;
        if (nameEnd == 0) return null;

        var fullName = inner[..nameEnd].ToString();
        var colonIndex = fullName.IndexOf(':');
        var localName = colonIndex >= 0 ? fullName[(colonIndex + 1)..] : fullName;

        // Inline C# expression {= ...} is not XAML comma/named-argument syntax; skip nested XAML parsing
        // so C# string interpolation like $"{Prop}" is never misinterpreted as a XAML markup extension.
        if (localName == "=")
            return new MarkupExtensionNode(fullName, localName, [], []);

        var rest = inner[nameEnd..].Trim();
        if (rest.IsEmpty)
            return new MarkupExtensionNode(fullName, localName, [], []);

        var arguments = new List<MarkupArgument>();
        var nested = new List<MarkupExtensionNode>();

        foreach (var segment in SplitTopLevelArguments(rest))
        {
            var part = segment.Trim();
            if (part.Length == 0) continue;

            var eqIndex = FindTopLevelEquals(part);
            string? argName = null;
            string argValue;
            if (eqIndex > 0)
            {
                var candidateName = part[..eqIndex].Trim();
                if (IsValidPropertyName(candidateName))
                {
                    argName = candidateName;
                    argValue = part[(eqIndex + 1)..].Trim();
                }
                else
                {
                    argValue = part;
                }
            }
            else
            {
                argValue = part;
            }

            arguments.Add(new MarkupArgument(argName, argValue));

            if (argValue.Length >= 2 && argValue[0] == '{' && argValue[1] != '}')
            {
                var child = ParseMarkupExtension(argValue);
                if (child is not null)
                    nested.Add(child);
            }
        }

        return new MarkupExtensionNode(fullName, localName, arguments, nested);
    }

    private static List<string> SplitTopLevelArguments(ReadOnlySpan<char> span)
    {
        var parts = new List<string>();
        var start = 0;
        var braceDepth = 0;
        var inSingle = false;
        var inDouble = false;

        for (var i = 0; i < span.Length; i++)
        {
            var ch = span[i];
            if (ch == '\\' && i + 1 < span.Length)
            {
                i++;
                continue;
            }
            if (ch == '\'' && !inDouble) { inSingle = !inSingle; continue; }
            if (ch == '"' && !inSingle) { inDouble = !inDouble; continue; }
            if (inSingle || inDouble) continue;

            if (ch == '{') braceDepth++;
            else if (ch == '}' && braceDepth > 0) braceDepth--;
            else if (ch == ',' && braceDepth == 0)
            {
                parts.Add(span[start..i].ToString());
                start = i + 1;
            }
        }

        if (start <= span.Length)
            parts.Add(span[start..].ToString());
        return parts;
    }

    private static int FindTopLevelEquals(string part)
    {
        var braceDepth = 0;
        var inSingle = false;
        var inDouble = false;
        for (var i = 0; i < part.Length; i++)
        {
            var ch = part[i];
            if (ch == '\\' && i + 1 < part.Length) { i++; continue; }
            if (ch == '\'' && !inDouble) { inSingle = !inSingle; continue; }
            if (ch == '"' && !inSingle) { inDouble = !inDouble; continue; }
            if (inSingle || inDouble) continue;

            if (ch == '{') braceDepth++;
            else if (ch == '}' && braceDepth > 0) braceDepth--;
            else if (ch == '=' && braceDepth == 0) return i;
        }
        return -1;
    }

    private static bool IsValidPropertyName(string candidate)
    {
        if (candidate.Length == 0) return false;
        foreach (var ch in candidate)
        {
            if (!char.IsLetterOrDigit(ch) && ch is not ('_' or '.' or ':'))
                return false;
        }
        return true;
    }

    private static (ResourceKey? Key, bool IsDynamic) ResourceReference(XAttribute? attribute, XElement? element)
    {
        var node = attribute is null ? null : ParseMarkupExtension(attribute.Value);
        var name = node is null ? WpfName(element) : ExtensionName(attribute!.Parent!, node);
        if (node is null && element?.Name == TypedXamlNamespace + "Resource") name = "Resource";
        var isDynamic = name is "DynamicResource" or "DynamicResourceExtension";
        if (!isDynamic && name is not ("StaticResource" or "StaticResourceExtension" or "Resource"))
            return default;
        var keyName = name == "Resource" ? "Key" : "ResourceKey";
        var key = node is null
            ? element?.Attribute(keyName)?.Value
            : node.Arguments.FirstOrDefault(a => a.Name is null || a.Name == keyName)?.RawValue.Trim('\'', '"').Replace(@"\,", ",");
        return (ResourceKey.Read(attribute?.Parent ?? element!, key), isDynamic);
    }

    private static XAttribute? FindAttribute(XElement element, string localName) =>
        element.Attributes().FirstOrDefault(a => a.Name.LocalName == localName && IsWpf(a.Name.Namespace));

    private static (int Line, int Column) GetLineInfo(IXmlLineInfo info) =>
        info.HasLineInfo() ? (info.LineNumber, info.LinePosition) : (1, 1);

    private static List<(string Project, string File)> DiscoverXamlTargets(string fullInput, out int projectsScanned)
    {
        var results = new List<(string Project, string File)>();
        var seenFiles = new HashSet<string>(StringComparer.OrdinalIgnoreCase);

        if (Directory.Exists(fullInput))
        {
            projectsScanned = 0;
            foreach (var file in EnumerateXamlFilesInDirectory(fullInput, stopAtNestedProject: false))
            {
                if (seenFiles.Add(file))
                    results.Add((fullInput, file));
            }
            return results;
        }

        var ext = Path.GetExtension(fullInput).ToLowerInvariant();
        if (ext == ".xaml")
        {
            projectsScanned = 0;
            results.Add((Path.GetDirectoryName(fullInput) ?? fullInput, fullInput));
            return results;
        }

        var projectPaths = DiscoverProjects(fullInput);
        var scannedCount = 0;
        foreach (var projectPath in projectPaths)
        {
            if (!File.Exists(projectPath)) continue;
            var files = DiscoverProjectXamlFiles(projectPath, out var isWpfProject);
            if (!isWpfProject && files.Count == 0) continue;
            scannedCount++;
            foreach (var file in files)
            {
                if (seenFiles.Add(file))
                    results.Add((projectPath, file));
            }
        }

        projectsScanned = scannedCount;
        return results;
    }

    private static List<string> DiscoverProjects(string input)
    {
        var ext = Path.GetExtension(input).ToLowerInvariant();
        if (ext == ".csproj") return [input];

        var root = Path.GetDirectoryName(input)!;
        var results = new List<string>();
        if (ext == ".sln")
        {
            foreach (Match match in SlnProjectPattern().Matches(File.ReadAllText(input)))
            {
                var rel = match.Groups[1].Value.Replace('\\', Path.DirectorySeparatorChar);
                results.Add(Path.GetFullPath(Path.Combine(root, rel)));
            }
        }
        else if (ext == ".slnx")
        {
            var doc = XDocument.Load(input);
            foreach (var elem in doc.Descendants("Project"))
            {
                var rel = (string?)elem.Attribute("Path");
                if (!string.IsNullOrWhiteSpace(rel) && rel.EndsWith(".csproj", StringComparison.OrdinalIgnoreCase))
                    results.Add(Path.GetFullPath(Path.Combine(root, rel.Replace('\\', Path.DirectorySeparatorChar))));
            }
        }
        return results.Distinct(StringComparer.OrdinalIgnoreCase).ToList();
    }

    private static List<string> DiscoverProjectXamlFiles(string projectPath, out bool isWpfProject)
    {
        var projectDir = Path.GetDirectoryName(projectPath)!;
        var project = XDocument.Load(projectPath);
        var root = project.Root!;
        var isSdkStyle = root.Attribute("Sdk") is not null || root.Elements().Any(e => e.Name.LocalName == "Sdk");

        // This is a source scan, not an MSBuild invocation. Don't run targets or treat
        // their private item lists and property assignments as project declarations.
        static bool Enabled(XElement element) =>
            !bool.TryParse(((string?)element.Attribute("Condition"))?.Trim().Trim('\''), out var enabled) || enabled;
        static IEnumerable<XElement> Members(XDocument source, string group) =>
            source.Root!.Elements().Where(e => e.Name.LocalName == group && Enabled(e)).Elements().Where(Enabled);

        var properties = DirectoryProps(projectDir).Reverse().Append(project)
            .SelectMany(doc => Members(doc, "PropertyGroup")).ToArray();
        string? ReadProp(string name) => properties.LastOrDefault(e =>
            e.Name.LocalName.Equals(name, StringComparison.OrdinalIgnoreCase))?.Value.Trim();
        bool DefaultEnabled(string name) => !string.Equals(ReadProp(name), "false", StringComparison.OrdinalIgnoreCase);

        isWpfProject = bool.TryParse(ReadProp("UseWPF"), out var useWpf) && useWpf;
        var defaultItems = isWpfProject && isSdkStyle && DefaultEnabled("EnableDefaultItems");
        var defaultPages = defaultItems && DefaultEnabled("EnableDefaultPageItems");
        var defaultApp = defaultItems && DefaultEnabled("EnableDefaultApplicationDefinition");

        var pages = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        var application = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        var allFiles = new Lazy<string[]>(() => EnumerateXamlFilesInDirectory(projectDir, stopAtNestedProject: false).ToArray());
        IEnumerable<string> Matches(string? spec) =>
            string.IsNullOrWhiteSpace(spec) ? [] :
            SplitItemSpec(spec).SelectMany(pattern => ExpandItemPattern(projectDir, pattern, allFiles));

        // The SDK globs App.xaml separately. Removing a Page cannot remove an ApplicationDefinition.
        var app = Path.Combine(projectDir, "App.xaml");
        if (defaultApp && File.Exists(app)) application.Add(app);
        if (defaultPages)
        {
            pages.UnionWith(EnumerateXamlFilesInDirectory(projectDir, stopAtNestedProject: true));
            pages.ExceptWith(application);
            pages.ExceptWith(Matches(ReadProp("DefaultItemExcludes")));
            pages.ExceptWith(Matches(ReadProp("DefaultExcludesInProjectFolder")));
        }

        var resources = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        var content = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        var none = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        foreach (var item in Members(project, "ItemGroup"))
        {
            var files = item.Name.LocalName switch
            {
                "Page" => pages,
                "ApplicationDefinition" => application,
                "Resource" when defaultPages => resources,
                "Content" when defaultPages => content,
                "None" when defaultPages && defaultApp => none,
                _ => null
            };
            if (files is null) continue;
            files.ExceptWith(Matches((string?)item.Attribute("Remove")));
            if (item.Attribute("Include") is { } include)
            {
                // Exclude applies only to its own Include, not to other declarations.
                var additions = Matches(include.Value);
                if (item.Attribute("Exclude") is { } exclude)
                    additions = additions.Except(Matches(exclude.Value), StringComparer.OrdinalIgnoreCase);
                files.UnionWith(additions);
            }
        }

        pages.ExceptWith(resources);
        pages.ExceptWith(content);
        pages.ExceptWith(none);
        pages.UnionWith(application);
        return pages.OrderBy(f => f, StringComparer.OrdinalIgnoreCase).ToList();
    }

    private static IEnumerable<XDocument> DirectoryProps(string startDir)
    {
        for (var current = new DirectoryInfo(startDir); current is not null; current = current.Parent)
        {
            var path = Path.Combine(current.FullName, "Directory.Build.props");
            if (!File.Exists(path)) continue;
            XDocument doc;
            try
            {
                doc = XDocument.Load(path);
            }
            catch (Exception error) when (error is IOException or UnauthorizedAccessException or XmlException)
            {
                yield break;
            }
            yield return doc;
            if (!doc.Descendants().Any(e => e.Name.LocalName == "Import" &&
                ((string?)e.Attribute("Project"))?.Contains("Directory.Build.props", StringComparison.OrdinalIgnoreCase) == true))
                yield break;
        }
    }

    private static IEnumerable<string> EnumerateXamlFilesInDirectory(string rootDir, bool stopAtNestedProject)
    {
        var pending = new Queue<string>();
        pending.Enqueue(rootDir);

        while (pending.Count > 0)
        {
            var dir = pending.Dequeue();
            IEnumerable<string> subdirs;
            IEnumerable<string> xamlFiles;
            try
            {
                xamlFiles = Directory.EnumerateFiles(dir, "*.xaml");
                subdirs = Directory.EnumerateDirectories(dir);
            }
            catch (Exception error) when (error is IOException or UnauthorizedAccessException)
            {
                continue;
            }

            foreach (var file in xamlFiles)
                yield return Path.GetFullPath(file);

            foreach (var sub in subdirs)
            {
                var name = Path.GetFileName(sub);
                if (SkippedDirectories.Contains(name) || name.StartsWith(".", StringComparison.Ordinal))
                    continue;
                if (stopAtNestedProject)
                {
                    try
                    {
                        if (Directory.EnumerateFiles(sub, "*.csproj").Any())
                            continue;
                    }
                    catch (Exception error) when (error is IOException or UnauthorizedAccessException)
                    {
                        continue;
                    }
                }
                pending.Enqueue(sub);
            }
        }
    }

    private static IEnumerable<string> SplitItemSpec(string spec) =>
        spec.Split(';', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries);

    private static IEnumerable<string> ExpandItemPattern(string projectDir, string pattern, Lazy<string[]> allFiles)
    {
        if (pattern.Contains("$(") || pattern.Contains("@(") || pattern.Contains("%(")) yield break;
        var normalized = pattern.Replace('\\', Path.DirectorySeparatorChar).Replace('/', Path.DirectorySeparatorChar);
        if (!normalized.Contains('*') && !normalized.Contains('?'))
        {
            if (!normalized.EndsWith(".xaml", StringComparison.OrdinalIgnoreCase)) yield break;
            var path = Path.GetFullPath(Path.Combine(projectDir, normalized));
            if (File.Exists(path)) yield return path;
            yield break;
        }

        // Convert simple MSBuild glob (** / * / ?) into a regex against relative paths.
        normalized = Path.GetRelativePath(projectDir, Path.GetFullPath(Path.Combine(projectDir, normalized)));
        var regexPattern = "^" + Regex.Escape(normalized.Replace('\\', '/'))
            .Replace(@"\*\*/", "(.*/)?")
            .Replace(@"\*\*", ".*")
            .Replace(@"\*", "[^/]*")
            .Replace(@"\?", "[^/]") + "$";
        var regex = new Regex(regexPattern, RegexOptions.IgnoreCase | RegexOptions.CultureInvariant);

        foreach (var file in allFiles.Value)
        {
            var relative = Path.GetRelativePath(projectDir, file).Replace('\\', '/');
            if (regex.IsMatch(relative))
                yield return file;
        }
    }

    private static Dictionary<string, int> CountBySeverity(IEnumerable<PerfFinding> items)
    {
        var list = items as IReadOnlyList<PerfFinding> ?? items.ToArray();
        return new Dictionary<string, int>(StringComparer.Ordinal)
        {
            [nameof(PerfSeverity.High)] = list.Count(f => f.Severity == PerfSeverity.High),
            [nameof(PerfSeverity.Medium)] = list.Count(f => f.Severity == PerfSeverity.Medium),
            [nameof(PerfSeverity.Info)] = list.Count(f => f.Severity == PerfSeverity.Info)
        };
    }

    private static Dictionary<string, int> CountByRule(IEnumerable<PerfFinding> items)
    {
        var list = items as IReadOnlyList<PerfFinding> ?? items.ToArray();
        var counts = new Dictionary<string, int>(StringComparer.Ordinal);
        foreach (var rule in AllRules)
            counts[rule.Id] = list.Count(f => f.RuleId == rule.Id);
        return counts;
    }

    internal static string FormatTextReport(PerfReport report)
    {
        using var writer = new StringWriter();
        var totalBySeverity = CountBySeverity(report.Findings);
        var totalByRule = CountByRule(report.Findings);

        writer.WriteLine("Typed XAML Performance & Allocation Analysis (--perf)");
        writer.WriteLine($"Target: {report.Input}");
        writer.WriteLine($"Projects scanned: {report.ProjectsScanned} | XAML files scanned: {report.XamlFilesScanned} | Total findings: {report.Findings.Count}");
        writer.WriteLine();

        if (report.Findings.Count == 0)
        {
            writer.WriteLine("No performance or allocation issues found.");
            writer.WriteLine();
        }
        else
        {
            var findingsByFile = report.Findings
                .GroupBy(f => f.File, StringComparer.OrdinalIgnoreCase)
                .ToDictionary(g => g.Key, g => g.ToArray(), StringComparer.OrdinalIgnoreCase);

            foreach (var fileSummary in report.Files)
            {
                var ruleBreakdown = string.Join(", ",
                    fileSummary.ByRule.Where(kv => kv.Value > 0).Select(kv => $"{kv.Key}: {kv.Value}"));
                writer.WriteLine(
                    $"{fileSummary.File} — {fileSummary.TotalFindings} finding(s) ({ruleBreakdown}) " +
                    $"[High: {fileSummary.BySeverity["High"]}, Medium: {fileSummary.BySeverity["Medium"]}, Info: {fileSummary.BySeverity["Info"]}]");

                foreach (var finding in findingsByFile[fileSummary.File])
                {
                    writer.WriteLine($"  {finding.File}({finding.Line},{finding.Column}) [{finding.Severity}] {finding.RuleId}: {finding.Message}");
                    writer.WriteLine($"    Suggestion: {finding.Suggestion}");
                }

                writer.WriteLine();
            }
        }

        writer.WriteLine("Summary:");
        writer.WriteLine(
            $"  Total findings: {report.Findings.Count} " +
            $"(High: {totalBySeverity["High"]}, Medium: {totalBySeverity["Medium"]}, Info: {totalBySeverity["Info"]})");
        writer.WriteLine("  By rule:");
        foreach (var rule in AllRules)
        {
            var count = totalByRule[rule.Id];
            writer.WriteLine($"    {rule.Id} [{rule.Severity,-6}] {rule.Title}: {count}");
        }

        return writer.ToString();
    }

    internal static string FormatJsonReport(PerfReport report)
    {
        var payload = new
        {
            schemaVersion = 1,
            mode = "perf",
            input = report.Input,
            summary = new
            {
                projectsScanned = report.ProjectsScanned,
                xamlFilesScanned = report.XamlFilesScanned,
                filesWithFindings = report.Files.Count,
                totalFindings = report.Findings.Count,
                bySeverity = CountBySeverity(report.Findings),
                byRule = CountByRule(report.Findings)
            },
            files = report.Files.Select(f => new
            {
                project = f.Project,
                file = f.File,
                totalFindings = f.TotalFindings,
                bySeverity = f.BySeverity,
                byRule = f.ByRule
            }).ToArray(),
            findings = report.Findings.Select(f => new
            {
                ruleId = f.RuleId,
                severity = f.Severity.ToString(),
                project = f.Project,
                file = f.File,
                line = f.Line,
                column = f.Column,
                message = f.Message,
                suggestion = f.Suggestion
            }).ToArray()
        };

        return JsonSerializer.Serialize(payload, JsonOptions);
    }
}
