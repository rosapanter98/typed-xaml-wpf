using System;
using System.Collections.Generic;
using System.Linq;
using System.Text;
using TypedXaml.Wpf.Core.Native;

namespace TypedXaml.Wpf.Core.Emission;

internal static partial class WpfNativeDirectBindingEmitter
{
    private readonly record struct Hop(int EntryIndex, int HopIndex, string FieldName, WpfNativeDirectBindingPlanner.DirectEntry Entry)
    {
        public string Prefix => string.Join(".", Entry.Steps.Take(HopIndex + 1).Select(step => step.PropertyName));
        public string NextProperty => Entry.Steps[HopIndex + 1].PropertyName;
    }

    // Keep the generated identity scans bounded. Only a writer ends a run:
    // sharing across a writer could reorder callbacks and cancel a pending edit,
    // while unrelated readers in between are unaffected by this prefix.
    private static bool HasWriterBetween(
        IReadOnlyList<WpfNativeDirectBindingPlanner.DirectEntry> entries, int previousEntryIndex, int nextEntryIndex)
    {
        for (var i = previousEntryIndex + 1; i < nextEntryIndex; i++)
            if (entries[i].TwoWay != WpfNativeDirectBindingPlanner.TwoWayKind.None)
                return true;
        return false;
    }

    private static IEnumerable<List<Hop>> ReaderGroups(
        List<Hop> hops, IReadOnlyList<WpfNativeDirectBindingPlanner.DirectEntry> entries)
    {
        foreach (var prefix in hops.Where(h => h.Entry.TwoWay == WpfNativeDirectBindingPlanner.TwoWayKind.None)
                     .GroupBy(h => h.Prefix, StringComparer.Ordinal))
        {
            var run = new List<Hop>(8);
            foreach (var hop in prefix)
            {
                if (run.Count == 8 || (run.Count > 0 && HasWriterBetween(entries, run[run.Count - 1].EntryIndex, hop.EntryIndex)))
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
    private static Dictionary<string, string>? EmitSharedHops(
        StringBuilder sb, string indent, string observation, List<Hop> hops,
        IReadOnlyList<WpfNativeDirectBindingPlanner.DirectEntry> entries, HashSet<string> twoWaySelectors)
    {
        if (hops.Count < 2) return null;
        Dictionary<string, string>? setters = null;
        foreach (var group in ReaderGroups(hops, entries))
        {
            var first = group[0].FieldName;
            var setter = "Set" + first;
            var handler = "Changed" + first;
            var names = group.Select(hop => hop.NextProperty).Distinct(StringComparer.OrdinalIgnoreCase).ToArray();
            int Route(Hop hop) => Array.FindIndex(names,
                name => string.Equals(name, hop.NextProperty, StringComparison.OrdinalIgnoreCase));
            EmitBindingQueue(sb, indent, observation, "_queue" + first, handler, names,
                twoWaySelectors.Count == 0 ? null : group
                    .Where(hop => RequiresSynchronousUpdate(hop.Entry, twoWaySelectors))
                    .Select(Route).Distinct().ToArray(), group.Count);
            setters ??= new(StringComparer.Ordinal);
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
            sb.Append(indent).Append("        else { slot = new(view, next, this, _queue").Append(first).AppendLine("); slot.Connect(view); }");
            sb.Append(indent).AppendLine("    }");
            sb.Append(indent).AppendLine("    finally");
            sb.Append(indent).AppendLine("    {");
            sb.Append(indent).Append("        if (old != null");
            foreach (var hop in group)
                sb.Append(" && !ReferenceEquals(old, ").Append(hop.FieldName).Append(')');
            sb.AppendLine(") old.Detach();");
            sb.Append(indent).AppendLine("    }");
            sb.Append(indent).AppendLine("}");
            sb.Append(indent).Append("private static void ").Append(handler)
                .AppendLine("(object target, object registration, int route, global::System.ComponentModel.PropertyChangedEventArgs? args)");
            sb.Append(indent).AppendLine("{");
            sb.Append(indent).AppendLine("    var session = (Session)target;");
            sb.Append(indent).AppendLine("    if (session.source is null) return;");
            sb.Append(indent).Append("    if (args != null) route = _queue").Append(first).AppendLine(".Match(args.PropertyName);");
            sb.Append(indent).Append("    bool all = route == ").Append(observation).AppendLine(".BindingQueue.All;");
            var ordinal = 0;
            foreach (var hop in group.OrderBy(h => h.Entry.TargetPropertyName == "ItemsSource" ? 0 : 1))
            {
                sb.Append(indent).Append("    if (ReferenceEquals(registration, session.").Append(hop.FieldName)
                    .Append(") && (all || route == ").Append(Route(hop)).AppendLine();
                sb.AppendLine("#if " + SharedDispatcherQueueSymbol);
                sb.Append(indent).Append("        || route == ").Append(observation)
                    .Append(".BindingQueue.BatchFirst - ").Append(ordinal++).AppendLine();
                sb.AppendLine("#endif");
                sb.Append(indent).Append("        )) ");
                EmitNotification(sb, hop.Entry, hop.EntryIndex);
            }
            sb.Append(indent).AppendLine("}");
        }
        return setters;
    }
}
