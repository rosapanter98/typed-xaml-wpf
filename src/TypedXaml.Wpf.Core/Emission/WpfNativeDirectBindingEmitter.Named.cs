using System.Collections.Generic;
using System.Linq;
using System.Text;
using Microsoft.CodeAnalysis.CSharp;
using TypedXaml.Wpf.Core.Native;

namespace TypedXaml.Wpf.Core.Emission;

internal static partial class WpfNativeDirectBindingEmitter
{
    // Observe the routed event on the view, never the original editor. A recycled
    // page can replace its names without retaining or listening to the old controls.
    private static void EmitNamedText(StringBuilder sb, string indent,
        IReadOnlyList<WpfNativeDirectBindingPlanner.DirectEntry> entries)
    {
        sb.AppendLine("""
                private static void ToggleNamedText(global::System.Windows.FrameworkElement view, bool attach)
                {
                    global::System.Windows.Controls.TextChangedEventHandler changed = OnNamedTextChanged;
                    var textEvent = global::System.Windows.Controls.Primitives.TextBoxBase.TextChangedEvent;
                    if (attach)
                    {
                        view.AddHandler(textEvent, changed, true);
                        view.Initialized += RefreshNamedText;
                        view.Loaded += RefreshNamedText;
                        view.DataContextChanged += OnNamedContextChanged;
                        if (view.IsInitialized) ApplyNamedText(view, null);
                    }
                    else
                    {
                        view.RemoveHandler(textEvent, changed);
                        view.Initialized -= RefreshNamedText;
                        view.Loaded -= RefreshNamedText;
                        view.DataContextChanged -= OnNamedContextChanged;
                    }
                }

                private static void RefreshNamedText(object? sender, global::System.EventArgs e)
                    => ApplyNamedText((global::System.Windows.FrameworkElement)sender!, null);

                private static void OnNamedContextChanged(object sender, global::System.Windows.DependencyPropertyChangedEventArgs e)
                    => ApplyNamedText((global::System.Windows.FrameworkElement)sender, null);

                private static void OnNamedTextChanged(object sender, global::System.Windows.Controls.TextChangedEventArgs e)
                {
                    if (e.OriginalSource is global::System.Windows.Controls.TextBox editor)
                        ApplyNamedText((global::System.Windows.FrameworkElement)sender, editor);
                }

                private static void ApplyNamedText(global::System.Windows.FrameworkElement view, global::System.Windows.Controls.TextBox? changed)
                {
            """);
        foreach (var group in entries.GroupBy(entry => entry.NamedSource!))
        {
            var name = SymbolDisplay.FormatLiteral(group.Key, true);
            sb.Append(indent).AppendLine("        {");
            sb.Append(indent).Append("            var editor = view.FindName(").Append(name)
                .AppendLine(") as global::System.Windows.Controls.TextBox;");
            sb.Append(indent).AppendLine("            if (changed is null || ReferenceEquals(changed, editor))");
            sb.Append(indent).AppendLine("            {");
            foreach (var entry in group)
            {
                var target = SymbolDisplay.FormatLiteral(entry.ElementName, true);
                sb.Append(indent).AppendLine("                {");
                sb.Append(indent).Append("                    if (view.FindName(").Append(target)
                    .AppendLine(") is global::System.Windows.Controls.TextBlock display)");
                if (entry.ProfileSite is { } site)
                {
                    sb.Append(indent).AppendLine("                    {");
                    sb.Append(indent).Append("                        if (changed != null) ").Append(site).AppendLine(".Notify();");
                    sb.Append(indent).Append("                        var __txSample = ").Append(site)
                        .AppendLine(".Begin(display, global::System.Windows.Controls.TextBlock.TextProperty);");
                    sb.Append(indent).AppendLine("                        try {");
                }
                sb.Append(indent).Append("                        display.Text = editor is not null && ReferenceEquals(display.FindName(")
                    .Append(name).Append("), editor) ? editor.Text")
                    .Append(entry.ReadLength ? ".Length.ToString(global::System.Globalization.CultureInfo.InvariantCulture)" : "")
                    .AppendLine(" : string.Empty;");
                if (entry.ProfileSite is not null)
                {
                    sb.Append(indent).AppendLine("                            __txSample.Wrote = true;");
                    sb.Append(indent).AppendLine("                        } catch { __txSample.Failed = true; throw; }");
                    sb.Append(indent).AppendLine("                        finally { __txSample.End(); }");
                    sb.Append(indent).AppendLine("                    }");
                }
                sb.Append(indent).AppendLine("                }");
            }
            sb.Append(indent).AppendLine("            }");
            sb.Append(indent).AppendLine("        }");
        }
        sb.Append(indent).AppendLine("    }");
    }
}
