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
    internal static readonly PerfRule Perf004 = new("PERF004", PerfSeverity.Medium, "MultiBinding or IValueConverter inside DataTemplate");
    internal static readonly PerfRule Perf005 = new("PERF005", PerfSeverity.Info, "Uncompiled Binding inside DataTemplate");

    private static readonly PerfRule[] AllRules = [Perf001, Perf002, Perf003, Perf004, Perf005];

    private static readonly HashSet<string> ListControlNames = new(StringComparer.Ordinal)
    {
        "ListBox", "ListView", "DataGrid", "ItemsControl"
    };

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
        if (document.Root is null) return [];

        var itemsPanelTemplates = CollectItemsPanelTemplates(document.Root);
        var findings = new List<PerfFinding>();
        VisitElement(document.Root, insideDataTemplate: false, itemsPanelTemplates, filePath, projectPath, findings);
        return findings;
    }

    private static Dictionary<string, XElement> CollectItemsPanelTemplates(XElement root)
    {
        var map = new Dictionary<string, XElement>(StringComparer.Ordinal);
        foreach (var element in root.DescendantsAndSelf())
        {
            if (element.Name.LocalName != "ItemsPanelTemplate") continue;
            var key = element.Attributes()
                .FirstOrDefault(a => a.Name.LocalName == "Key")?.Value;
            if (!string.IsNullOrWhiteSpace(key) && !map.ContainsKey(key))
                map[key] = element;
        }
        return map;
    }

    private static void VisitElement(
        XElement element,
        bool insideDataTemplate,
        IReadOnlyDictionary<string, XElement> itemsPanelTemplates,
        string filePath,
        string projectPath,
        List<PerfFinding> findings)
    {
        var localName = element.Name.LocalName;

        // PERF001: Unvirtualized list/grid controls (anywhere in XAML, including inside templates).
        if (ListControlNames.Contains(localName))
            CheckListVirtualization(element, itemsPanelTemplates, filePath, projectPath, findings);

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
                    $"<{localName}> inside <DataTemplate> allocates per-row BindingExpression and TriggerCondition objects on every scroll/realization.",
                    "Replace with a direct inline {= ...} expression or direct {Bind ...} binding."));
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
            if (localName is "MultiBinding" or "MultiBindingExtension" or "PriorityBinding" or "PriorityBindingExtension")
            {
                var (line, col) = GetLineInfo(element);
                findings.Add(new PerfFinding(
                    Perf004.Id,
                    Perf004.Severity,
                    projectPath,
                    filePath,
                    line,
                    col,
                    $"<{localName}> inside <DataTemplate> boxes values per row and creates multiple BindingExpressions on realization/scroll.",
                    "Replace with a compiled inline {= ...} expression or direct string interpolation."));
            }

            // PERF004 / PERF005: <Binding> element syntax inside DataTemplate.
            if (localName is "Binding" or "BindingExtension")
            {
                CheckBindingElementInTemplate(element, filePath, projectPath, findings);
            }

            // Check attributes on elements inside DataTemplate.
            CheckAttributesInTemplate(element, filePath, projectPath, findings);
        }

        var childInsideDataTemplate = insideDataTemplate || localName is "DataTemplate" or "HierarchicalDataTemplate";
        foreach (var child in element.Elements())
            VisitElement(child, childInsideDataTemplate, itemsPanelTemplates, filePath, projectPath, findings);
    }

    private static void CheckListVirtualization(
        XElement element,
        IReadOnlyDictionary<string, XElement> itemsPanelTemplates,
        string filePath,
        string projectPath,
        List<PerfFinding> findings)
    {
        var controlName = element.Name.LocalName;
        var flaggedOnControl = false;

        // 1. Check ScrollViewer.CanContentScroll="False" (attribute or property element).
        var canContentScrollAttr = FindAttribute(element, "ScrollViewer.CanContentScroll");
        if (canContentScrollAttr is not null &&
            string.Equals(canContentScrollAttr.Value.Trim(), "false", StringComparison.OrdinalIgnoreCase))
        {
            var (line, col) = GetLineInfo(canContentScrollAttr);
            findings.Add(new PerfFinding(
                Perf001.Id,
                Perf001.Severity,
                projectPath,
                filePath,
                line,
                col,
                $"<{controlName}> sets ScrollViewer.CanContentScroll=\"False\", which disables UI virtualization and realizes all items eagerly.",
                "Remove ScrollViewer.CanContentScroll=\"False\" (or set ScrollViewer.CanContentScroll=\"True\" and Virtualize=\"True\")."));
            flaggedOnControl = true;
        }
        else
        {
            var canContentScrollElem = element.Elements()
                .FirstOrDefault(e => e.Name.LocalName == "ScrollViewer.CanContentScroll");
            if (canContentScrollElem is not null &&
                string.Equals(canContentScrollElem.Value.Trim(), "false", StringComparison.OrdinalIgnoreCase))
            {
                var (line, col) = GetLineInfo(canContentScrollElem);
                findings.Add(new PerfFinding(
                    Perf001.Id,
                    Perf001.Severity,
                    projectPath,
                    filePath,
                    line,
                    col,
                    $"<{controlName}> sets ScrollViewer.CanContentScroll=\"False\", which disables UI virtualization and realizes all items eagerly.",
                    "Remove ScrollViewer.CanContentScroll=\"False\" (or set ScrollViewer.CanContentScroll=\"True\" and Virtualize=\"True\")."));
                flaggedOnControl = true;
            }
        }

        // 1b. Check explicit VirtualizingPanel.IsVirtualizing="False" / VirtualizingStackPanel.IsVirtualizing="False".
        if (!flaggedOnControl)
        {
            var isVirtualizingAttr = FindAttribute(element, "VirtualizingPanel.IsVirtualizing")
                ?? FindAttribute(element, "VirtualizingStackPanel.IsVirtualizing");
            if (isVirtualizingAttr is not null &&
                string.Equals(isVirtualizingAttr.Value.Trim(), "false", StringComparison.OrdinalIgnoreCase))
            {
                var (line, col) = GetLineInfo(isVirtualizingAttr);
                findings.Add(new PerfFinding(
                    Perf001.Id,
                    Perf001.Severity,
                    projectPath,
                    filePath,
                    line,
                    col,
                    $"<{controlName}> explicitly disables UI virtualization with {isVirtualizingAttr.Name.LocalName}=\"False\".",
                    "Remove IsVirtualizing=\"False\" (or set Virtualize=\"True\") so items are virtualized during scroll."));
                flaggedOnControl = true;
            }
        }

        // 2. Check ItemsPanel override (property element or attribute referencing an ItemsPanelTemplate).
        var hasVirtualizingPanel = false;
        var hasUnknownExternalPanel = false;
        var flaggedNonVirtualizingPanel = false;

        var itemsPanelProp = element.Elements().FirstOrDefault(e =>
            e.Name.LocalName == $"{controlName}.ItemsPanel" || e.Name.LocalName == "ItemsControl.ItemsPanel");
        if (itemsPanelProp is not null)
        {
            var template = itemsPanelProp.Elements().FirstOrDefault(e => e.Name.LocalName == "ItemsPanelTemplate");
            var panelElement = template?.Elements().FirstOrDefault() ?? itemsPanelProp.Elements().FirstOrDefault();
            if (panelElement is not null)
            {
                var panelName = panelElement.Name.LocalName;
                if (NonVirtualizingPanelNames.Contains(panelName))
                {
                    var (line, col) = GetLineInfo(panelElement);
                    findings.Add(new PerfFinding(
                        Perf001.Id,
                        Perf001.Severity,
                        projectPath,
                        filePath,
                        line,
                        col,
                        $"<{controlName}> overrides ItemsPanel with non-virtualizing <{panelName}>, defeating UI virtualization.",
                        $"Replace <{panelName}> with <VirtualizingStackPanel> (or use Virtualize=\"True\")."));
                    flaggedNonVirtualizingPanel = true;
                }
                else if (panelName.Contains("Virtualizing", StringComparison.OrdinalIgnoreCase))
                {
                    hasVirtualizingPanel = true;
                }
            }
        }
        else
        {
            var itemsPanelAttr = FindAttribute(element, "ItemsPanel");
            if (itemsPanelAttr is not null)
            {
                var key = TryExtractResourceKey(itemsPanelAttr.Value);
                if (key is not null && itemsPanelTemplates.TryGetValue(key, out var referencedTemplate))
                {
                    var panelElement = referencedTemplate.Elements().FirstOrDefault();
                    if (panelElement is not null)
                    {
                        var panelName = panelElement.Name.LocalName;
                        if (NonVirtualizingPanelNames.Contains(panelName))
                        {
                            var (line, col) = GetLineInfo(itemsPanelAttr);
                            findings.Add(new PerfFinding(
                                Perf001.Id,
                                Perf001.Severity,
                                projectPath,
                                filePath,
                                line,
                                col,
                                $"<{controlName}> uses ItemsPanel template '{key}' backed by non-virtualizing <{panelName}>.",
                                $"Replace <{panelName}> in ItemsPanelTemplate '{key}' with <VirtualizingStackPanel> (or use Virtualize=\"True\")."));
                            flaggedNonVirtualizingPanel = true;
                        }
                        else if (panelName.Contains("Virtualizing", StringComparison.OrdinalIgnoreCase))
                        {
                            hasVirtualizingPanel = true;
                        }
                    }
                }
                else
                {
                    hasUnknownExternalPanel = true;
                }
            }
        }

        // 3. For <ItemsControl>, require Virtualize="True" / tx:Items.Virtualize="True" or a virtualizing ItemsPanel when ItemsSource is set.
        if (controlName == "ItemsControl" && !flaggedOnControl && !flaggedNonVirtualizingPanel)
        {
            var hasItemsSource = FindAttribute(element, "ItemsSource") is not null ||
                element.Elements().Any(e => e.Name.LocalName == "ItemsControl.ItemsSource");
            if (!hasItemsSource) return;

            var virtualizeAttr = FindAttribute(element, "Virtualize") ?? FindAttribute(element, "Items.Virtualize");
            var hasVirtualizeTrue = virtualizeAttr is not null &&
                string.Equals(virtualizeAttr.Value.Trim(), "true", StringComparison.OrdinalIgnoreCase);

            if (!hasVirtualizeTrue && !hasVirtualizingPanel && !hasUnknownExternalPanel)
            {
                var (line, col) = GetLineInfo(element);
                findings.Add(new PerfFinding(
                    Perf001.Id,
                    Perf001.Severity,
                    projectPath,
                    filePath,
                    line,
                    col,
                    "<ItemsControl> with ItemsSource has no VirtualizingStackPanel or Virtualize=\"True\"; WPF defaults to a non-virtualizing StackPanel.",
                    "Add Virtualize=\"True\" (or tx:Items.Virtualize=\"True\"), set <VirtualizingStackPanel> in ItemsControl.ItemsPanel, or use <ListBox>."));
            }
        }
    }

    private static void CheckBindingElementInTemplate(
        XElement element,
        string filePath,
        string projectPath,
        List<PerfFinding> findings)
    {
        var parentLocalName = element.Parent?.Name.LocalName;
        var isInsideMultiBinding = parentLocalName is "MultiBinding" or "MultiBindingExtension" or "MultiBinding.Bindings"
            or "PriorityBinding" or "PriorityBindingExtension" or "PriorityBinding.Bindings";
        var isTriggerBinding = parentLocalName is "DataTrigger.Binding" or "Condition.Binding";

        var hasConverter = FindAttribute(element, "Converter") is not null ||
            element.Elements().Any(e => e.Name.LocalName == "Binding.Converter");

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
                "<Binding> with IValueConverter inside <DataTemplate> causes per-row boxing and converter allocations on scroll/realization.",
                "Replace with a compiled inline {= ...} expression or direct string interpolation."));
            return;
        }

        if (!isInsideMultiBinding && !isTriggerBinding)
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
        var elementLocalName = element.Name.LocalName;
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
        bool isTriggerBindingAttr,
        string filePath,
        string projectPath,
        List<PerfFinding> findings)
    {
        var ext = node.LocalName;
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
        else if (ext is "MultiBinding" or "MultiBindingExtension" or "PriorityBinding" or "PriorityBindingExtension")
        {
            findings.Add(new PerfFinding(
                Perf004.Id,
                Perf004.Severity,
                projectPath,
                filePath,
                line,
                col,
                $"{{{ext}}} on '{attribute.Name.LocalName}' inside <DataTemplate> boxes values per row on scroll/realization.",
                "Replace with a compiled inline {= ...} expression or direct string interpolation."));
        }
        else if (ext is "Binding" or "BindingExtension" or "Bind" or "BindExtension")
        {
            var hasConverter = node.Arguments.Any(a =>
                string.Equals(a.Name, "Converter", StringComparison.Ordinal));

            if (hasConverter)
            {
                findings.Add(new PerfFinding(
                    Perf004.Id,
                    Perf004.Severity,
                    projectPath,
                    filePath,
                    line,
                    col,
                    $"IValueConverter (Converter=) on '{attribute.Name.LocalName}' inside <DataTemplate> causes per-row boxing and converter overhead.",
                    "Replace with a compiled inline {= ...} expression or direct string interpolation."));
            }
            else if (ext is "Binding" or "BindingExtension" && !isTriggerBindingAttr)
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
            InspectMarkupExtension(nested, attribute, isTriggerBindingAttr: false, filePath, projectPath, findings);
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

    private static string? TryExtractResourceKey(string attributeValue)
    {
        var node = ParseMarkupExtension(attributeValue);
        if (node is null) return null;
        if (node.LocalName is not ("StaticResource" or "StaticResourceExtension" or "DynamicResource" or "DynamicResourceExtension" or "Resource"))
            return null;
        var keyArg = node.Arguments.FirstOrDefault(a => a.Name is null or "ResourceKey");
        return keyArg?.RawValue.Trim('\'', '"');
    }

    private static XAttribute? FindAttribute(XElement element, string localName) =>
        element.Attributes().FirstOrDefault(a => !a.IsNamespaceDeclaration && a.Name.LocalName == localName);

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
        var doc = XDocument.Load(projectPath);
        var root = doc.Root;

        var isSdkStyle = root is not null &&
            (root.Attribute("Sdk") is not null || root.Elements().Any(e => e.Name.LocalName == "Sdk"));

        string? ReadProp(string name) =>
            doc.Descendants()
                .Where(e => e.Name.LocalName == "PropertyGroup")
                .SelectMany(g => g.Elements())
                .LastOrDefault(e => e.Name.LocalName.Equals(name, StringComparison.OrdinalIgnoreCase))
                ?.Value.Trim();

        var useWpfValue = ReadProp("UseWPF");
        isWpfProject = bool.TryParse(useWpfValue, out var explicitUseWpf)
            ? explicitUseWpf
            : InheritsUseWpfFromDirectoryProps(projectDir);

        var enableDefaultItems = !string.Equals(ReadProp("EnableDefaultItems"), "false", StringComparison.OrdinalIgnoreCase);
        var enableDefaultPageItems = !string.Equals(ReadProp("EnableDefaultPageItems"), "false", StringComparison.OrdinalIgnoreCase);

        var files = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        if (isWpfProject && isSdkStyle && enableDefaultItems && enableDefaultPageItems)
        {
            foreach (var file in EnumerateXamlFilesInDirectory(projectDir, stopAtNestedProject: true))
                files.Add(file);
        }

        // Apply explicit Include / Remove items for Page and ApplicationDefinition.
        foreach (var item in doc.Descendants().Where(e => e.Name.LocalName is "Page" or "ApplicationDefinition"))
        {
            var removeSpec = (string?)item.Attribute("Remove");
            if (!string.IsNullOrWhiteSpace(removeSpec))
            {
                foreach (var pattern in SplitItemSpec(removeSpec))
                {
                    foreach (var match in ExpandItemPattern(projectDir, pattern))
                        files.Remove(match);
                }
            }

            var includeSpec = (string?)item.Attribute("Include");
            if (!string.IsNullOrWhiteSpace(includeSpec))
            {
                foreach (var pattern in SplitItemSpec(includeSpec))
                {
                    foreach (var match in ExpandItemPattern(projectDir, pattern))
                    {
                        if (match.EndsWith(".xaml", StringComparison.OrdinalIgnoreCase) && File.Exists(match))
                            files.Add(match);
                    }
                }
            }
        }

        return files.OrderBy(f => f, StringComparer.OrdinalIgnoreCase).ToList();
    }

    private static bool InheritsUseWpfFromDirectoryProps(string startDir)
    {
        var current = new DirectoryInfo(startDir);
        while (current is not null)
        {
            var props = Path.Combine(current.FullName, "Directory.Build.props");
            if (File.Exists(props))
            {
                var hasParentImport = false;
                try
                {
                    var doc = XDocument.Load(props);
                    var val = doc.Descendants()
                        .Where(e => e.Name.LocalName == "PropertyGroup")
                        .SelectMany(g => g.Elements())
                        .LastOrDefault(e => e.Name.LocalName.Equals("UseWPF", StringComparison.OrdinalIgnoreCase))
                        ?.Value.Trim();
                    if (string.Equals(val, "true", StringComparison.OrdinalIgnoreCase))
                        return true;
                    hasParentImport = doc.Descendants().Any(e => e.Name.LocalName == "Import");
                }
                catch { }
                if (!hasParentImport) break;
            }
            current = current.Parent;
        }
        return false;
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

    private static IEnumerable<string> ExpandItemPattern(string projectDir, string pattern)
    {
        var normalized = pattern.Replace('\\', Path.DirectorySeparatorChar).Replace('/', Path.DirectorySeparatorChar);
        if (!normalized.Contains('*') && !normalized.Contains('?'))
        {
            yield return Path.GetFullPath(Path.Combine(projectDir, normalized));
            yield break;
        }

        // Convert simple MSBuild glob (** / * / ?) into a regex against relative paths.
        var regexPattern = "^" + Regex.Escape(normalized.Replace('\\', '/'))
            .Replace(@"\*\*/", "(.*/)?")
            .Replace(@"\*\*", ".*")
            .Replace(@"\*", "[^/]*")
            .Replace(@"\?", "[^/]") + "$";
        var regex = new Regex(regexPattern, RegexOptions.IgnoreCase | RegexOptions.CultureInvariant);

        foreach (var file in EnumerateXamlFilesInDirectory(projectDir, stopAtNestedProject: false))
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
