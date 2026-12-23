using System;
using System.Collections.Generic;
using System.Linq;
using System.Text;
using Microsoft.CodeAnalysis.CSharp;
using TypedXaml.Wpf.Core.Native;

namespace TypedXaml.Wpf.Core.Emission;

internal static partial class WpfNativeDirectBindingEmitter
{
    private readonly record struct Hop(int EntryIndex, int HopIndex, string FieldName, WpfNativeDirectBindingPlanner.DirectEntry Entry)
    {
        public string Prefix => string.Join(".", Entry.Steps.Take(HopIndex + 1).Select(step => step.PropertyName));
        public string NextProperty => Entry.Steps[HopIndex + 1].PropertyName;
    }

    // Keep the generated identity scans bounded. A writer or gap ends a run:
    // sharing across it could reorder callbacks and cancel a pending edit.
    private static IEnumerable<List<Hop>> ReaderGroups(List<Hop> hops)
    {
        foreach (var prefix in hops.Where(h => h.Entry.TwoWay == WpfNativeDirectBindingPlanner.TwoWayKind.None)
                     .GroupBy(h => h.Prefix, StringComparer.Ordinal))
        {
            var run = new List<Hop>(8);
            foreach (var hop in prefix)
            {
                if (run.Count == 8 || (run.Count > 0 && run[run.Count - 1].EntryIndex + 1 != hop.EntryIndex))
                {
                    if (run.Count >= 2) yield return run;
                    run = new List<Hop>(8);
                }
                run.Add(hop);
            }
            if (run.Count >= 2) yield return run;
        }
    }

    // Within a session, readers can share a listener for the same intermediate.
    // Keep individual slots: a getter can fail, return different objects, or change
    // the source during notification. Writers retain their independent lifetimes.
    private static Dictionary<string, string>? EmitSharedHops(StringBuilder sb, string indent, string observation, List<Hop> hops)
    {
        if (hops.Count < 2) return null;
        Dictionary<string, string>? setters = null;
        foreach (var group in ReaderGroups(hops))
        {
            var first = group[0].FieldName;
            var setter = "Set" + first;
            var handler = "Changed" + first;
            EmitWorkerFilter(sb, indent, observation, "_filter" + first, group.Select(hop => hop.NextProperty));
            setters ??= new(StringComparer.Ordinal);
            // Cache only the session callback. A new registration still owns each source's queued deliveries.
            sb.Append(indent).Append("private global::System.ComponentModel.PropertyChangedEventHandler? _notify").Append(first).AppendLine(";");
            sb.Append(indent).Append("private void ").Append(setter).Append("(ref ").Append(observation)
                .AppendLine("? slot, global::System.ComponentModel.INotifyPropertyChanged? next)");
            sb.Append(indent).AppendLine("{");
            sb.Append(indent).AppendLine("    var old = slot;");
            sb.Append(indent).AppendLine("    if (ReferenceEquals(old?.Source, next)) return;");
            sb.Append(indent).AppendLine("    try");
            sb.Append(indent).AppendLine("    {");
            // Publish the new slot before either event accessor can reenter the path.
            sb.Append(indent).AppendLine("        if (next is null) slot = null;");
            foreach (var hop in group)
            {
                setters.Add(hop.FieldName, setter);
                sb.Append(indent).Append("        else if (ReferenceEquals(next, ").Append(hop.FieldName)
                    .Append("?.Source)) slot = ").Append(hop.FieldName).AppendLine(";");
            }
            sb.Append(indent).Append("        else { slot = new(view, next, _notify").Append(first).Append(" ??= ").Append(handler);
            sb.Append(", _filter").Append(first);
            sb.AppendLine("); slot.Connect(view); }");
            sb.Append(indent).AppendLine("    }");
            sb.Append(indent).AppendLine("    finally");
            sb.Append(indent).AppendLine("    {");
            sb.Append(indent).Append("        if (old != null");
            foreach (var hop in group)
                sb.Append(" && !ReferenceEquals(old, ").Append(hop.FieldName).Append(')');
            sb.AppendLine(") old.Detach();");
            sb.Append(indent).AppendLine("    }");
            sb.Append(indent).AppendLine("}");
            sb.Append(indent).Append("private void ").Append(handler)
                .AppendLine("(object? registration, global::System.ComponentModel.PropertyChangedEventArgs e)");
            sb.Append(indent).AppendLine("{");
            sb.Append(indent).AppendLine("    if (source is null) return;");
            sb.Append(indent).AppendLine("    var property = e.PropertyName;");
            sb.Append(indent).AppendLine("    bool all = string.IsNullOrEmpty(property);");
            foreach (var hop in group)
                sb.Append(indent).Append("    if (ReferenceEquals(registration, ").Append(hop.FieldName)
                    .Append(") && (all || property == ").Append(SymbolDisplay.FormatLiteral(hop.NextProperty, true))
                    .Append(")) Update_").Append(hop.EntryIndex).AppendLine("();");
            sb.Append(indent).AppendLine("}");
        }
        return setters;
    }
}
