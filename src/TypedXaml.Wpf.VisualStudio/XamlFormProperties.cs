using System;
using System.Linq;
using System.Threading;
using System.Xml.Linq;
using Microsoft.CodeAnalysis;
using Microsoft.CodeAnalysis.Text;
using XamlToCSharpGenerator.Core.Models;
using XamlToCSharpGenerator.Generator.WPF;
using XamlToCSharpGenerator.WPF.Binding;
using XamlToCSharpGenerator.WPF.Framework;

namespace TypedXaml.Wpf.VisualStudio;

internal static class XamlFormProperties
{
    // A newer VSIX may serve projects that use different versions of the compiler.
    // The owner matters: TextBox.Label predates ComboBox.Label and DatePicker.Label.
    internal static bool Supports(Project project, string? property)
    {
        var capability = property switch
        {
            "Grid.AutoRows" or "Grid.StackBelow" or "Grid.Spacing" or "TextBox.Label" or
                "TextBox.ShowValidation" or "Button.Shortcut" => "_TypedXamlSupportsForms",
            "Items.Search" or "Items.SearchMembers" or "Items.Filter" or "Items.GroupBy" or "Items.SortBy" or
                "Items.Loading" or "Items.LoadingText" or "Column.AutoHeader" or "Image.Phase" => "_TypedXamlSupportsCollectionViews",
            _ when Description(property) is not null => "_TypedXamlSupportsAdvancedForms",
            _ => null
        };
        return capability is null || WpfNativeDesignTimeOptions.IsTrue(
            project.AnalyzerOptions.AnalyzerConfigOptionsProvider.GlobalOptions, capability);
    }

    private static string? Description(string? property) => property switch
    {
        "Items.Search" => "Filters this view using a string bound on the view model. Specify SearchMembers to choose row properties.",
        "Items.SearchMembers" => "Comma-separated string properties of the row. A match in any of them passes the search.",
        "Items.SortBy" => "Sort by a row property. Append desc for descending order or asc for ascending order.",
        "Items.GroupBy" => "Group this view by one row property.",
        "Items.Filter" => "Show rows whose Boolean property is true and which also match the search.",
        "Items.Loading" => "Display the loading state while this Boolean value is true.",
        "Items.LoadingText" => "Customize the message shown while Loading is true.",
        "Image.Phase" => "Experimental. Set Phase to 1 to defer an image's direct WPF Source binding until the dispatcher is available.",
        "Column.AutoHeader" => "Split the bound property name into words for the column header. Omit an explicit Header.",
        "Grid.AutoRows" => "Creates automatic rows for children in declaration order.",
        "Grid.StackBelow" => "Stacks fields in one column below this width.",
        "Grid.Spacing" => "Sets the gap between rows and columns.",
        "Grid.MinColumnWidth" => "Fits as many columns as possible at this minimum width and creates rows automatically.",
        "Grid.LabelPosition" => "Top places labels above fields. Left aligns labels beside fields.",
        "Grid.LiveEditing" or "Scope.LiveEditing" => "Updates editable bindings as the value changes. An explicit UpdateSourceTrigger takes precedence.",
        "TextBox.Label" or "ComboBox.Label" or "DatePicker.Label" => "Associates a label with the field. Use an underscore to mark an access key.",
        "TextBox.Required" or "ComboBox.Required" or "DatePicker.Required" => "Marks the labeled field as required. The model supplies the validation rule.",
        "TextBox.ShowValidation" or "ComboBox.ShowValidation" or "DatePicker.ShowValidation" => "Displays the current validation error below the field.",
        "Button.Shortcut" => "Invokes the button command with a keyboard gesture such as Ctrl+S.",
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
        var canonical = colon < 0 ? WpfImplicitPropertyAliases.GetCanonicalName(name) : name.Substring(colon + 1);
        return name is "Spacing" or "AutoHeader" || Description(canonical) is not null ? TextSpan.FromBounds(start, end) : null;
    }

    internal static (TextSpan Span, string Content)? Hover(Project project, XamlFileInput input,
        Compilation compilation, GeneratorOptions options, int position, CancellationToken token)
    {
        if (PropertySpan(input.Text, position) is not { } span) return null;
        var prefixes = WpfFrameworkProfile.Instance.BuildParserSettings(compilation, options).GlobalXmlnsPrefixes;
        if (WpfBindingMigrationEdits.TryRead(input.Text, prefixes) is not { } xml) return null;
        var point = SourceText.From(input.Text).Lines.GetLinePosition(span.Start);
        var attribute = xml.Root.DescendantsAndSelf().Attributes().FirstOrDefault(a =>
            WpfBindingMigrationEdits.Position(a) == (point.Line + 1, point.Character + 1));
        if (attribute?.Parent is not { } element) return null;
        var name = attribute.Name;
        var qualified = name.NamespaceName == WpfXmlNamespaces.TypedXaml;
        var columnHeader = name == "AutoHeader" && element.Name.LocalName == "Column";
        if (!qualified && !columnHeader && (name.Namespace != XNamespace.None || !XamlBindingQuickFixProvider.UsesImplicitProperties(project)))
            return null;
        var alias = qualified ? WpfImplicitPropertyAliases.GetAlias(name.LocalName) : name.LocalName;
        if (alias is null) return null;
        var canonical = columnHeader ? "Column.AutoHeader" : WpfImplicitPropertyAliases.GetCanonicalName(alias, element.Name.LocalName);
        if (qualified && canonical != name.LocalName || Description(canonical) is not { } description ||
            !Supports(project, canonical)) return null;

        // Probe the compact spelling to verify the receiver, scope and shadowing.
        var probe = qualified ? input with { Text = input.Text.Remove(span.Start, span.Length).Insert(span.Start, alias) } : input;
        var members = WpfBindingMemberCompletion.Find(probe, compilation, options, false, span.Start + alias.Length, token,
            implicitProperties: qualified || XamlBindingQuickFixProvider.UsesImplicitProperties(project), attributeName: true, implicitExtensions: XamlBindingQuickFixProvider.UsesImplicitExtensions(project));
        return members is not null && members.Members.Contains(alias)
            ? (span, (columnHeader ? canonical : "tx:" + canonical) + Environment.NewLine + description) : null;
    }
}
