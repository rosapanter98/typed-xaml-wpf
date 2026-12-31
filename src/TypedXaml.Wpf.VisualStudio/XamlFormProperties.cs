using System;
using System.Collections.Immutable;
using System.Linq;
using System.Threading;
using System.Xml.Linq;
using Microsoft.CodeAnalysis;
using Microsoft.CodeAnalysis.Text;
using XamlToCSharpGenerator.Core.Models;
using TypedXaml.Wpf.Generator;
using TypedXaml.Wpf.Core.Binding;
using TypedXaml.Wpf.Core.Framework;
using TypedXaml.Wpf.Core.Native;

namespace TypedXaml.Wpf.VisualStudio;

internal static class XamlFormProperties
{
    private const string Grid35Capability = "_TypedXamlSupportsGrid35";
    private const string Grid38Capability = "_TypedXamlSupportsGrid38";
    private const string Grid39Capability = "_TypedXamlSupportsGrid39";

    // A newer VSIX may serve projects that use different versions of the compiler.
    // The owner matters: TextBox.Label predates ComboBox.Label and DatePicker.Label.
    internal static bool IsColumnOption(string name) =>
        name is "AutoHeader" or "Editable" or "Format" or "Sort" or "Searchable" or "Filter" or "FilterHeader" or
            "FilterMin" or "FilterMax" or "Lookup" or "Editor" or "DisplayMemberPath" or "SelectedValuePath" or
            "ClipboardContentBinding" or "Summary";

    internal static bool Supports(Project project, string? property)
    {
        var capability = property switch
        {
            "DataGrid.CoalesceWheel" => "_TypedXamlSupportsCoalesceWheel",
            "ButtonStyle.Variant" or "ButtonStyle.Size" or "ButtonStyle.Icon" => "_TypedXamlSupportsButtonStyles",
            "Column.Summary" or "Column.ClipboardContentBinding" or "Form.IsDirty" => Grid35Capability,
            "Column.FilterHeader" or "DataGrid.FilterHeaders" or "DataGrid.DeferFilterRefresh" => Grid38Capability,
            "DataGrid.FilterHeaderDelay" or "DataGrid.SearchMode" or "Column.FilterMin" or "Column.FilterMax" or
                "GridPaste.FillDown" => Grid39Capability,
            "Column.Sort" or "Column.Searchable" or "Column.Filter" or "DataGrid.ShowValidation" or "DataGrid.RememberLayout" => "_TypedXamlSupportsGrid34",
            "Column.Editable" => "_TypedXamlSupportsEditableColumns",
            "Column.Lookup" or "Column.Editor" or "Column.DisplayMemberPath" or "Column.SelectedValuePath" => "_TypedXamlSupportsColumnEditors",
            "Grid.AutoRows" or "Grid.StackBelow" or "Grid.Spacing" or "WrapPanel.Spacing" or "TextBox.Label" or
                "TextBox.ShowValidation" or "Button.Shortcut" or "MenuItem.Shortcut" => "_TypedXamlSupportsForms",
            "Input.Icon" or "Input.Hint" or "Input.Prefix" or "Input.Suffix" or "Layout.HideBelow" or
                "State.Loading" or "State.LoadingText" or "State.Error" or "State.RetryCommand" => "_TypedXamlSupportsCollections25",
            "ContentControl.DetailOf" or "ContentControl.EmptyText" => "_TypedXamlSupportsCollections25",
            "Items.LiveSorting" or "Items.LiveGrouping" or "Items.LiveFiltering" or "Column.Format" => "_TypedXamlSupportsCollections25",
            "Items.Search" or "Items.SearchMembers" or "Items.Filter" or "Items.GroupBy" or "Items.SortBy" or
                "Items.Loading" or "Items.LoadingText" or "Column.AutoHeader" or "Image.Phase" => "_TypedXamlSupportsCollectionViews",
            "Items.Virtualize" => null,
            _ when Description(property) is not null => "_TypedXamlSupportsAdvancedForms",
            _ => null
        };
        return capability is null || WpfNativeDesignTimeOptions.IsTrue(
            project.AnalyzerOptions.AnalyzerConfigOptionsProvider.GlobalOptions, capability);
    }

    internal static bool SupportsGrid35(Project project) => WpfNativeDesignTimeOptions.IsTrue(
        project.AnalyzerOptions.AnalyzerConfigOptionsProvider.GlobalOptions, Grid35Capability);

    internal static bool SupportsGrid37(Project project) => WpfNativeDesignTimeOptions.IsTrue(
        project.AnalyzerOptions.AnalyzerConfigOptionsProvider.GlobalOptions, "_TypedXamlSupportsGrid37");

    internal static bool SupportsGrid38(Project project) => WpfNativeDesignTimeOptions.IsTrue(
        project.AnalyzerOptions.AnalyzerConfigOptionsProvider.GlobalOptions, Grid38Capability);

    internal static bool SupportsGrid39(Project project) => WpfNativeDesignTimeOptions.IsTrue(
        project.AnalyzerOptions.AnalyzerConfigOptionsProvider.GlobalOptions, Grid39Capability);

    internal static Func<string, string?> ColumnDescriptions(Project[] projects)
    {
        // A linked view must be editable in every owning project.
        var grid34 = projects.All(project => Supports(project, "Column.Sort"));
        var grid35 = projects.All(SupportsGrid35);
        var grid37 = projects.All(SupportsGrid37);
        var grid38 = projects.All(SupportsGrid38);
        var grid39 = projects.All(SupportsGrid39);
        return name => name is "Editable" or "Format" or "Searchable" or "Filter" or "Summary" ||
            name == "FilterHeader" && grid38 || name is "FilterMin" or "FilterMax" && grid39
            ? Description("Column." + name, grid34, grid35, grid37) : null;
    }

    private static string? Description(string? property, bool grid34 = false, bool grid35 = false, bool grid37 = false) => property switch
    {
        "ButtonStyle.Variant" => "Choose Secondary, Primary, Danger, Success or Ghost. An explicit button style takes precedence.",
        "ButtonStyle.Size" => "Choose Small, Normal or Large. Each size follows the current theme density.",
        "ButtonStyle.Icon" => "Show a leading Save, Delete, Add, Edit, Search or Check glyph next to the button content.",
        "Input.Icon" => "Show a leading glyph without changing the editable text. Choose Search, Person, Mail, Location, Calendar, Clock or None.",
        "Input.Hint" => "Show help below the input and provide the default automation help text.",
        "Input.Prefix" => "Show text before the editable value, such as a currency code.",
        "Input.Suffix" => "Show text after the editable value, such as a unit of measure.",
        "Layout.HideBelow" => "Collapse this panel child below the specified parent width.",
        "State.Loading" => "Block the contents of this grid while work is in progress.",
        "State.LoadingText" => "Describe the work in progress on this grid.",
        "State.Error" => "Show an error on this grid without rebuilding its contents.",
        "State.RetryCommand" => "Run a command when the user retries after an error.",
        "ContentControl.DetailOf" => "Shows the selected item of a named list. The child binds to the row type.",
        "ContentControl.EmptyText" => "Message shown when the named list has no selection.",
        "Items.Virtualize" => "Enable recycling UI virtualization on this list or grid. Omit explicit virtualization settings and ItemsPanel.",
        "Items.Search" when grid34 => "Filters this view using a string bound on the view model. Set Searchable on columns or specify SearchMembers on the grid.",
        "Items.Search" => "Filters this view using a string bound on the view model. Specify SearchMembers to choose row properties.",
        "Items.SearchMembers" => "Comma-separated string properties of the row. A match in any of them passes the search.",
        "Items.SortBy" => "Sort by a row property. Append desc for descending order or asc for ascending order.",
        "Items.GroupBy" => "Group this view by one row property.",
        "Items.LiveSorting" when grid34 => "Reorder rows when sort keys change, if the view supports live sorting. Requires SortBy on the grid or Sort on a column.",
        "Items.LiveSorting" => "Reorder rows when sort keys change, if the view supports live sorting. Requires SortBy.",
        "Items.LiveGrouping" => "Regroup rows when group keys change, if the view supports live grouping. Requires GroupBy.",
        "Items.LiveFiltering" when grid34 => "Recheck rows when filter or search properties change, if the view supports live filtering. Requires Filter or Search on the grid, or Filter on a column.",
        "Items.LiveFiltering" => "Recheck rows when filter or search properties change, if the view supports live filtering. Requires Filter or Search.",
        "DataGrid.ShowValidation" => "Expose validation errors on generated editors and rows as tooltips and automation help text.",
        "DataGrid.RememberLayout" => "Save column widths, order and visibility under a stable key unique to this grid.",
        "DataGrid.CoalesceWheel" => "Combine rapid wheel input over virtualized rows and accumulate partial notches.",
        "DataGrid.FilterHeaders" => "Show filters on compact text, enum and Boolean columns. Omit lookup columns and columns with a bound Filter.",
        "DataGrid.FilterHeaderDelay" => "Wait this many milliseconds after typing in a generated text filter before refreshing the grid. Use a non-negative integer. The default is 0.",
        "DataGrid.SearchMode" => "Filter (default) limits rows to matches. Find reveals the first match in the current view without changing selection or totals. Press F3 or Shift+F3 in the grid to move between matches.",
        "GridPaste.FillDown" => WpfTypedXamlSyntaxCompletion.DescribeMember("FillDown"),
        "Paging.Enabled" or "Paging.Search" or "Paging.Find" => WpfTypedXamlSyntaxCompletion.DescribeMember(property),
        "DataGrid.DeferFilterRefresh" => "Apply search and filter changes together on the next dispatcher turn. Enabled by default with filter headers.",
        "Column.FilterHeader" => "Show or hide a filter on this text, enum or Boolean column. Use a bound Filter instead for view-model state.",
        "Column.FilterMin" => "Bind an inclusive minimum on the grid view model for this numeric or DateOnly path. A null bound leaves the range open. Combine with FilterMax for a closed range.",
        "Column.FilterMax" => "Bind an inclusive maximum on the grid view model for this numeric or DateOnly path. A null bound leaves the range open. Combine with FilterMin for a closed range.",
        "Column.Sort" => "Initial sort direction, Ascending or Descending. Multiple columns sort in declaration order.",
        "Column.Searchable" when grid37 => "Search a string path or the displayed text of a bound lookup. Omit SearchMembers on the grid.",
        "Column.Searchable" => "Include this string column in the grid’s Search. Omit SearchMembers on the grid.",
        "Column.Filter" when grid37 => "Filter a row property or nested path. A lookup filter matches the stored key. A row must match every active filter.",
        "Column.Filter" when !grid35 => "Bind a string on the grid view model to filter this direct text column. A row must match every active filter.",
        "Column.Filter" => "Bind a value on the grid view model to filter this string, enum, Boolean, scalar, or key-backed lookup column. A row must match every active filter.",
        "Column.ClipboardContentBinding" => "Override the binding used when copying cells from this column to the clipboard. Bound lookups copy the displayed label. Formatted columns copy the displayed text.",
        "Column.Summary" when grid37 => "Show Count, Sum, Avg, Average, Min or Max below the header. Numeric expressions use unrounded values. Count ignores Format. Omit HeaderTemplate to use a summary.",
        "Column.Summary" => "Show Count, Sum, Avg, Average, Min or Max below the header. Count ignores Format. Omit HeaderTemplate to use a summary.",
        "Form.IsDirty" => "Track unsaved input in this container. Bind to a writable Boolean property. Set it back to false after saving to accept the current values.",
        "Column.Editable" when !grid34 => "Set True to edit a writable string, number or Boolean property on the row. Lookup and Editor enable editing by default. Omit IsReadOnly when using Editable.",
        "Column.Editable" when grid35 => "Infer an editor for a writable row path, including enums, dates and times. Use Format on numbers, dates and times. Lookup and Editor enable editing by default. Omit IsReadOnly when using Editable.",
        "Column.Editable" => "Infer an editor for a writable row path, including enums, dates and times. Lookup and Editor enable editing by default. Omit IsReadOnly when using Editable.",
        "Column.Lookup" when !grid34 => "Use a collection from {StaticResource ...} as choices for a WPF combo box column. Editing is enabled by default.",
        "Column.Lookup" => "Choose items from the view model with {Bind Departments} or from {StaticResource ...}. Omit SelectedValuePath to store whole items.",
        "Column.Editor" => "Use a DataTemplate from {StaticResource ...} to edit the row. Bind the editing control to the row property.",
        "Column.DisplayMemberPath" => "Show this property path on each Lookup item.",
        "Column.SelectedValuePath" => "Store this property of the selected Lookup item in the row. Omit to bind the whole item.",
        "Column.Format" when !grid34 => "Apply a .NET format such as N2 or yyyy-MM-dd to a read-only text column.",
        "Column.Format" when grid35 => "Apply a .NET display format such as N2 or yyyy-MM-dd to read-only text or editable numbers, dates and times. The editor uses the underlying value.",
        "Column.Format" => "Apply a .NET display format to read-only text or editable dates and times. The editor uses the underlying value.",
        "Items.Filter" => "Show rows whose Boolean property is true and which also match the search.",
        "Items.Loading" => "Display the loading state while this Boolean value is true.",
        "Items.LoadingText" => "Customize the message shown while Loading is true.",
        "Image.Phase" => "Experimental. Set Phase to 1 to defer an image's direct WPF Source binding until the dispatcher is available.",
        "Column.AutoHeader" => "Split the bound property name into words for the column header. Omit an explicit Header.",
        "Grid.AutoRows" => "Creates automatic rows for children in declaration order.",
        "Grid.StackBelow" => "Stacks fields in one column below this width.",
        "Grid.Spacing" => "Sets the gap between rows and columns.",
        "WrapPanel.Spacing" => "Sets the horizontal and vertical gap between wrapped children.",
        "Grid.MinColumnWidth" => "Fits as many columns as possible at this minimum width and creates rows automatically.",
        "Grid.LabelPosition" => "Top places labels above fields. Left aligns labels beside fields.",
        "Grid.LiveEditing" or "Scope.LiveEditing" => "Updates editable bindings as the value changes. An explicit UpdateSourceTrigger takes precedence.",
        "TextBox.Label" or "ComboBox.Label" or "DatePicker.Label" => "Associates a label with the field. Use an underscore to mark an access key.",
        "TextBox.Required" or "ComboBox.Required" or "DatePicker.Required" => "Marks the labeled field as required. The model supplies the validation rule.",
        "TextBox.ShowValidation" or "ComboBox.ShowValidation" or "DatePicker.ShowValidation" => "Displays the current validation error below the field.",
        "Button.Shortcut" => "Invokes the button command with a keyboard gesture such as Ctrl+S.",
        "MenuItem.Shortcut" => "Sets InputGestureText and invokes the menu item command or Click handler with a keyboard gesture such as Ctrl+S.",
        "Button.ShowShortcut" => "Shows the Shortcut gesture in the button tooltip.",
        "Form.ValidationSummary" => "Lists validation errors for the named form. Select an error to focus its field.",
        "Button.FocusFirstError" => "Moves focus to the first invalid field in the named form when clicked.",
        _ => null
    };

    internal static TextSpan? PropertySpan(string text, int position)
    {
        static bool Part(char c) => char.IsLetterOrDigit(c) || c is '_' or ':' or '.' or '-';
        if (position < 0 || position >= text.Length || !Part(text[position])) return null;
        var start = position;
        var end = position + 1;
        while (start > 0 && Part(text[start - 1])) start--;
        while (end < text.Length && Part(text[end])) end++;
        if (start == 0 || !char.IsWhiteSpace(text[start - 1])) return null;
        var equals = end;
        while (equals < text.Length && char.IsWhiteSpace(text[equals])) equals++;
        if (equals == text.Length || text[equals] != '=') return null;
        var name = text.Substring(start, end - start);
        var colon = name.IndexOf(':');
        var local = colon < 0 ? name : name.Substring(colon + 1);
        if (WpfNativeInlineStateSetters.TryParseStateAttribute(
                colon < 0 ? string.Empty : WpfXmlNamespaces.TypedXaml, local, implicitProperties: true,
                out _, out _, out _, out _))
            return TextSpan.FromBounds(start, end);
        var canonical = colon < 0 ? WpfImplicitPropertyAliases.GetCanonicalName(name) : local;
        return name is "Spacing" or "EmptyText" || IsColumnOption(name) || WpfImplicitPropertyAliases.OptionalNames.Contains(name) || Description(canonical) is not null ? TextSpan.FromBounds(start, end) : null;
    }

    internal static XAttribute? AttributeAt(XamlFileInput input, Compilation compilation, GeneratorOptions options, int start)
    {
        var prefixes = WpfFrameworkProfile.Instance.BuildParserSettings(compilation, options).GlobalXmlnsPrefixes;
        if (WpfBindingMigrationEdits.TryRead(input.Text, prefixes) is not { } xml) return null;
        var point = SourceText.From(input.Text).Lines.GetLinePosition(start);
        return xml.Root.DescendantsAndSelf().Attributes().FirstOrDefault(a =>
            WpfBindingMigrationEdits.Position(a) == (point.Line + 1, point.Character + 1));
    }

    internal static (TextSpan Span, string Content)? Hover(Project project, XamlFileInput input,
        Compilation compilation, GeneratorOptions options, int position, CancellationToken token)
    {
        if (PropertySpan(input.Text, position) is not { } span) return null;
        var attribute = AttributeAt(input, compilation, options, span.Start);
        if (attribute?.Parent is not { } element) return null;
        var name = attribute.Name;
        if (name.NamespaceName == WpfNativeImplicitProperties.ControlsNamespace &&
            name.LocalName is "Paging.Enabled" or "Paging.Search" or "Paging.Find")
        {
            if (!XamlBindingQuickFixProvider.SupportsEditor310(project) ||
                element.Name != XName.Get("DataGrid", WpfXmlNamespaces.Presentation) ||
                !WpfTypedXamlSyntaxCompletion.SupportsPagingMember(compilation, name.LocalName.Substring("Paging.".Length)))
                return null;
            return (span, input.Text.Substring(span.Start, span.Length) + Environment.NewLine + Description(name.LocalName));
        }
        if (name == XName.Get("GridPaste.FillDown", WpfNativeImplicitProperties.ControlsNamespace))
        {
            if (!SupportsGrid39(project) || element.Name != XName.Get("DataGrid", WpfXmlNamespaces.Presentation) ||
                element.Attribute(name.Namespace + "GridPaste.Handler") is null ||
                !WpfTypedXamlSyntaxCompletion.SupportsFillDown(compilation)) return null;
            return (span, input.Text.Substring(span.Start, span.Length) + Environment.NewLine + Description(name.LocalName));
        }
        // Form.IsDirty only has an attached spelling. There is no compact alias to probe.
        if (name == XName.Get("Form.IsDirty", WpfXmlNamespaces.TypedXaml))
        {
            if (!Supports(project, name.LocalName)) return null;
            var parser = WpfFrameworkProfile.Instance.CreateNativeParser(compilation, options);
            if (parser.Parse(input).Document is not { IsClassBacked: true } document) return null;
            var context = new BindingContext(document, compilation, XmlnsDefinitionCache.GetOrBuildXmlnsDefinitionMap(compilation),
                ImmutableArray.CreateBuilder<DiagnosticInfo>(), options.StrictMode, options.CSharpExpressionsEnabled,
                options.ImplicitCSharpExpressionsEnabled);
            if (TypeResolver.ResolveTypeSymbol(element.Name.NamespaceName, element.Name.LocalName,
                    ImmutableArray<string>.Empty, context) is not { } host) return null;
            bool Is(string ns, string type) => WpfKnownTypeResolver.TryResolveControl(ns, type, compilation, out var expected)
                && expected is not null && TypeMemberFinder.IsSameOrDerivedFrom(host, expected);
            return WpfExpressionBinding.IsFormContainer(host, compilation) ||
                   Is("System.Windows.Controls", "ScrollViewer") || Is("System.Windows.Controls", "UserControl") ||
                   Is("System.Windows", "Window")
                ? (span, "tx:Form.IsDirty" + Environment.NewLine + Description(name.LocalName)) : null;
        }
        if (WpfNativeInlineStateSetters.TryParseStateAttribute(name.NamespaceName, name.LocalName,
                XamlBindingQuickFixProvider.UsesImplicitProperties(project),
                out var stateName, out var triggerProp, out var triggerVal, out var targetProp))
        {
            var header = WpfXmlNamespaces.IsTypedXaml(name.NamespaceName)
                ? "tx:" + stateName + "." + targetProp
                : stateName + "." + targetProp;
            return (span, header + Environment.NewLine +
                $"Inline {stateName} state setter. Sets {targetProp} while {triggerProp} is {triggerVal} (expands to Style.Triggers).");
        }
        var optionalNamespace = name.NamespaceName == WpfNativeImplicitProperties.ControlsNamespace;
        var qualified = name.NamespaceName == WpfXmlNamespaces.TypedXaml || optionalNamespace;
        var columnOption = name.Namespace == XNamespace.None && IsColumnOption(name.LocalName) && element.Name.LocalName == "Column";
        if (!qualified && !columnOption && (name.Namespace != XNamespace.None || !XamlBindingQuickFixProvider.UsesImplicitProperties(project)))
            return null;
        var alias = optionalNamespace ? name.LocalName.Substring(name.LocalName.LastIndexOf('.') + 1) : qualified ? WpfImplicitPropertyAliases.GetAlias(name.LocalName) : name.LocalName;
        if (alias is null) return null;
        var optional = optionalNamespace || (!qualified && element.GetPrefixOfNamespace(
            WpfNativeImplicitProperties.ControlsNamespace) is { Length: > 0 })
            ? WpfImplicitPropertyAliases.OptionalControlProperty(alias, element.Name.LocalName) : null;
        var canonical = optional ?? (columnOption ? "Column." + alias : WpfImplicitPropertyAliases.GetCanonicalName(alias, element.Name.LocalName));
        var grid34 = (columnOption || element.Name.LocalName == "DataGrid") && Supports(project, "Column.Sort");
        var grid35 = columnOption && SupportsGrid35(project);
        var grid37 = columnOption && SupportsGrid37(project);
        if (qualified && canonical != name.LocalName || Description(canonical, grid34, grid35, grid37) is not { } description ||
            !Supports(project, canonical)) return null;
        if (!grid34)
        {
            if (columnOption)
            {
                if (alias == "Editable" && element.Attribute("Format") is not null) return null;
                if (alias == "Format" &&
                    (bool.TryParse(element.Attribute("Editable")?.Value, out var editable) && editable ||
                     bool.TryParse(element.Attribute("IsReadOnly")?.Value, out var readOnly) && !readOnly))
                    return null;
            }
            else if (canonical == "Items.LiveSorting" &&
                element.Attribute("SortBy") is null &&
                element.Attribute(XName.Get("Items.SortBy", WpfXmlNamespaces.TypedXaml)) is null)
                return null;
            else if (canonical == "Items.LiveFiltering" &&
                element.Attribute("Search") is null &&
                element.Attribute(XName.Get("Items.Search", WpfXmlNamespaces.TypedXaml)) is null &&
                element.Attribute("Filter") is null &&
                element.Attribute(XName.Get("Items.Filter", WpfXmlNamespaces.TypedXaml)) is null)
                return null;
        }

        if (canonical is "Items.SortBy" or "Items.GroupBy" && Supports(project, "Items.LiveSorting"))
            description = canonical == "Items.SortBy"
                ? "Comma-separated row properties in priority order. Append asc or desc to each property as needed."
                : "Comma-separated row properties, from outermost to innermost group.";
        if (element.Name.LocalName == "DataGrid" && SupportsGrid39(project))
        {
            var find = WpfBindingMemberCompletion.UsesFind(element);
            if (canonical == "Items.Search" && find)
                description = "Find rows in the current view without hiding other rows. Use F3 or Shift+F3 in the grid to move between matches.";
            if (canonical == "Items.LiveFiltering")
                description = "Recheck rows when filter properties change, including range bounds. Find needs a separate row or column filter.";
            if (canonical == "DataGrid.DeferFilterRefresh" && find)
                description = "Apply column filter changes together on the next dispatcher turn. Enabled by default with filter headers.";
        }

        var implicitProperties = qualified || XamlBindingQuickFixProvider.UsesImplicitProperties(project);
        var implicitExtensions = XamlBindingQuickFixProvider.UsesImplicitExtensions(project);
        var prefix = optional != null ? element.GetPrefixOfNamespace(
            WpfNativeImplicitProperties.ControlsNamespace) : "tx";
        if (canonical == "Column.ClipboardContentBinding")
        {
            return IsCompactColumnAt(input, compilation, options, span.Start, span.Length,
                implicitProperties, implicitExtensions, token)
                ? (span, canonical + Environment.NewLine + description) : null;
        }

        // Probe the compact spelling to verify the receiver, scope and shadowing.
        var probe = qualified ? input with { Text = input.Text.Remove(span.Start, span.Length).Insert(span.Start, alias) } : input;
        var members = WpfBindingMemberCompletion.Find(probe, compilation, options, false, span.Start + alias.Length, token,
            implicitProperties: implicitProperties, attributeName: true, implicitExtensions: implicitExtensions,
            supportsGrid35: grid35, supportsEditor36: XamlBindingQuickFixProvider.SupportsEditor36(project),
            supportsGrid37: grid37, supportsEditor37: XamlBindingQuickFixProvider.SupportsEditor37(project),
            supportsGrid38: SupportsGrid38(project), supportsEditor38: XamlBindingQuickFixProvider.SupportsEditor38(project),
            supportsGrid39: SupportsGrid39(project), supportsEditor39: XamlBindingQuickFixProvider.SupportsEditor39(project),
            supportsEditor310: XamlBindingQuickFixProvider.SupportsEditor310(project),
            supportsEditor311: XamlBindingQuickFixProvider.SupportsEditor311(project));
        return members is not null && members.Members.Contains(alias)
            ? (span, (columnOption ? canonical : prefix + ":" + canonical) + Environment.NewLine + description) : null;
    }

    internal static bool IsCompactColumnAt(XamlFileInput input, Compilation compilation, GeneratorOptions options,
        int nameStart, int nameLength, bool implicitProperties, bool implicitExtensions, CancellationToken token)
    {
        var text = input.Text;
        if (nameStart <= 0 || nameStart + nameLength > text.Length) return false;
        var tagStart = text.LastIndexOf('<', nameStart - 1);
        if (tagStart < 0) return false;
        var chars = text.ToCharArray();
        var i = tagStart + 1;
        while (i < chars.Length && !char.IsWhiteSpace(chars[i]) && chars[i] is not ('>' or '/')) i++;
        while (i < chars.Length)
        {
            while (i < chars.Length && char.IsWhiteSpace(chars[i])) i++;
            if (i >= chars.Length || chars[i] is '>' or '/') break;
            var attrStart = i;
            while (i < chars.Length && !char.IsWhiteSpace(chars[i]) && chars[i] is not ('=' or '>' or '/')) i++;
            var attrName = text.Substring(attrStart, i - attrStart);
            while (i < chars.Length && char.IsWhiteSpace(chars[i])) i++;
            if (i >= chars.Length || chars[i] != '=') continue;
            i++;
            while (i < chars.Length && char.IsWhiteSpace(chars[i])) i++;
            if (i >= chars.Length || chars[i] is not ('"' or '\'')) continue;
            var quote = chars[i++];
            while (i < chars.Length && chars[i] != quote) i++;
            if (i >= chars.Length) break;
            i++;
            if (attrStart != nameStart && attrName is "Header" or "AutoHeader")
                for (var k = attrStart; k < i; k++) chars[k] = ' ';
        }
        var probed = new string(chars).Remove(nameStart, nameLength).Insert(nameStart, "AutoHeader");
        var members = WpfBindingMemberCompletion.Find(input with { Text = probed }, compilation, options, false,
            nameStart + "AutoHeader".Length, token, implicitProperties: implicitProperties, attributeName: true,
            implicitExtensions: implicitExtensions);
        return members is not null && members.Members.Contains("AutoHeader");
    }
}
