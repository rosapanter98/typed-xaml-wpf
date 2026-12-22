using System;
using System.Collections.Immutable;
using System.Linq;
using System.Xml.Linq;
using Microsoft.CodeAnalysis;
using TypedXaml.Wpf.Core.Binding;
using TypedXaml.Wpf.Core.Framework;

namespace TypedXaml.Wpf.Core.Native;

/// <summary>Keeps implicit app and theme styles when a shorthand gives an element its own local Style.</summary>
internal static class WpfNativeImplicitStyle
{
    // WPF supplies a theme style under each of these type keys, on .NET Framework and .NET.
    // A StaticResource to any other type key throws when the app declares no implicit style.
    private static readonly ImmutableHashSet<string> ThemedTypes = (
        "Button Calendar CheckBox ComboBox ComboBoxItem ContentControl ContextMenu DataGrid DataGridCell DataGridRow " +
        "DatePicker DocumentViewer Expander Frame GridSplitter GridViewColumnHeader GroupBox GroupItem " +
        "HeaderedContentControl ItemsControl Label ListBox ListBoxItem Menu MenuItem Page PasswordBox ProgressBar " +
        "RadioButton RichTextBox ScrollViewer Separator Slider TabControl TabItem TextBlock TextBox ToolBar ToolBarTray " +
        "ToolTip TreeView TreeViewItem UserControl Primitives.CalendarButton Primitives.CalendarDayButton " +
        "Primitives.CalendarItem Primitives.DataGridCellsPresenter Primitives.DataGridColumnHeader " +
        "Primitives.DataGridColumnHeadersPresenter Primitives.DataGridRowHeader Primitives.DatePickerTextBox " +
        "Primitives.RepeatButton Primitives.ResizeGrip Primitives.ScrollBar Primitives.StatusBar Primitives.StatusBarItem " +
        "Primitives.Thumb Primitives.ToggleButton")
        .Split(' ').Select(name => "System.Windows.Controls." + name).ToImmutableHashSet(StringComparer.Ordinal);

    internal static void Extend(XElement style, XElement owner, BindingContext context)
    {
        var type = TypeResolver.ResolveTypeSymbol(owner.Name.NamespaceName, owner.Name.LocalName,
            ImmutableArray<string>.Empty, context);
        if (type is null || type.ContainingAssembly?.Name != "PresentationFramework" ||
            !ThemedTypes.Contains(type.ToDisplayString()) ||
            HasContainerStyle(owner, type, context) || LooksPastTemplate(owner, type)) return;
        var xaml = owner.GetPrefixOfNamespace(WpfXmlNamespaces.Xaml);
        if (string.IsNullOrEmpty(xaml))
        {
            xaml = "implicitXaml";
            for (var suffix = 1; owner.GetNamespaceOfPrefix(xaml) is not null; suffix++) xaml = "implicitXaml" + suffix;
            style.Add(new XAttribute(XNamespace.Xmlns + xaml, WpfXmlNamespaces.Xaml));
        }
        var wpf = owner.GetPrefixOfNamespace(WpfXmlNamespaces.Presentation);
        var element = owner.GetPrefixOfNamespace(owner.Name.Namespace);
        style.Add(new XAttribute("BasedOn", "{" + (string.IsNullOrEmpty(wpf) ? "" : wpf + ":") + "StaticResource {" + xaml +
            ":Type " + (string.IsNullOrEmpty(element) ? "" : element + ":") + owner.Name.LocalName + "}}"));
    }

    // These containers give their direct items a style of their own instead of the implicit one.
    // They set it as the item's theme style too, so a local Style without BasedOn keeps it.
    private static bool HasContainerStyle(XElement owner, INamedTypeSymbol type, BindingContext context)
    {
        var parent = owner.Parent;
        if (parent?.Name.LocalName.EndsWith(".Items", StringComparison.Ordinal) == true) parent = parent.Parent;
        if (parent is null || TypeResolver.ResolveTypeSymbol(parent.Name.NamespaceName, parent.Name.LocalName,
                ImmutableArray<string>.Empty, context) is not { } container) return false;
        for (INamedTypeSymbol? current = container; current is not null; current = current.BaseType)
            switch (current.ToDisplayString())
            {
                case "System.Windows.Controls.ToolBar":
                    return type.Name is "Button" or "ToggleButton" or "Separator" or "CheckBox" or "RadioButton" or
                        "ComboBox" or "TextBox" or "Menu";
                case "System.Windows.Controls.Primitives.MenuBase" or "System.Windows.Controls.MenuItem" or
                    "System.Windows.Controls.Primitives.StatusBar":
                    return type.Name == "Separator";
            }
        return false;
    }

    // In a template, WPF gives an element that is not a Control implicit styles from that template and
    // from the application only. StaticResource would also find one in the view around the template.
    private static bool LooksPastTemplate(XElement owner, INamedTypeSymbol type)
    {
        for (var current = type.BaseType; current is not null; current = current.BaseType)
            if (current.ToDisplayString() == "System.Windows.Controls.Control") return false;
        var outside = false;
        foreach (var ancestor in owner.Ancestors())
        {
            foreach (var resources in ancestor.Elements().Where(child => child.Name.LocalName.EndsWith(".Resources", StringComparison.Ordinal)))
            {
                if (resources.Descendants().Any(item => item.Name.LocalName == "Style" && IsImplicitFor(item, owner.Name.LocalName)))
                    return outside;
                if (outside && resources.Descendants().Any(item => item.Name.LocalName == "ResourceDictionary.MergedDictionaries")) return true;
            }
            outside |= ancestor.Name.LocalName is "DataTemplate" or "HierarchicalDataTemplate" or "ControlTemplate" ||
                WpfXmlNamespaces.IsTypedXaml(ancestor.Name.NamespaceName) &&
                ancestor.Name.LocalName is "If" or "For" or "Switch" or "Await" or "Template";
        }
        return false;
    }

    private static bool IsImplicitFor(XElement style, string typeName)
    {
        if (style.Attributes().Any(item => item.Name.NamespaceName == WpfXmlNamespaces.Xaml && item.Name.LocalName == "Key") ||
            (string?)style.Attribute("TargetType") is not { } target) return false;
        var name = target.Trim().TrimEnd('}').TrimEnd();
        return name.Substring(name.LastIndexOfAny([' ', ':']) + 1) == typeName;
    }
}
