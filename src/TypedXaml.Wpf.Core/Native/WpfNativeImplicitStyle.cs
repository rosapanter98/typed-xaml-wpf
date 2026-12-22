using System;
using System.Collections.Immutable;
using System.Linq;
using System.Xml.Linq;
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
            !ThemedTypes.Contains(type.ToDisplayString())) return;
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
}
