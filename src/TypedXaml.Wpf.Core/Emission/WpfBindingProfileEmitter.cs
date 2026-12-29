using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;
using System.Text;
using Microsoft.CodeAnalysis.CSharp;
using TypedXaml.Wpf.Core.Binding;
using TypedXaml.Wpf.Core.Native;
using XamlToCSharpGenerator.Core.Models;

namespace TypedXaml.Wpf.Core.Emission;

// Every page contributes fields to one assembly-local partial type. Registering
// sites at type initialization also lists templates that have never been shown.
// There is no dictionary lookup, reflection over a view or event subscription.
internal sealed class WpfBindingProfileEmitter
{
    private const string Owner = "global::TypedXaml.Wpf.Diagnostics.BindingProfiler";
    private readonly string prefix;
    private readonly string file;
    private readonly StringBuilder fields = new();
    private int next;

    internal static bool Enabled(CSharpParseOptions? options) =>
        options?.PreprocessorSymbolNames.Contains("TYPEDXAML_WPF_BINDING_PROFILER") == true &&
        options.PreprocessorSymbolNames.Contains("DEBUG");

    internal WpfBindingProfileEmitter(string identity, string targetPath)
    {
        prefix = "Site_" + identity + "_";
        // TargetPath is the logical XAML path (including Link), never the source
        // path. Fall back to the leaf if a custom build supplied a rooted path.
        var path = targetPath.Replace('\\', '/');
        var parts = path.Split('/');
        if (path.IndexOf(':') >= 0 || parts.Any(p => p is "" or "." or ".."))
            path = parts[parts.Length - 1];
        file = string.IsNullOrWhiteSpace(path) || path.IndexOf(':') >= 0 || path.Any(char.IsControl) ? "View.xaml" : path;
    }

    internal void Describe(WpfNativeDirectBindingPlanner? planner, WpfNativeMarkupRewriter markup,
        WpfNativeDirectDataTriggers? triggers, IEnumerable<ResolvedPropertyAssignment> bindings)
    {
        if (planner is not null)
        {
            foreach (var entry in planner.RootEntries.Concat(planner.TemplateGroups.SelectMany(group => group.Entries)))
            {
                var (line, column) = WpfBindingMigrationEdits.Position(entry.Attribute);
                var member = entry.IsExpression ? "expression" :
                    entry.NamedSource is not null ? (entry.ReadLength ? "Text.Length" : "Text") :
                    string.Join(".", entry.Steps.Select(step => step.PropertyName));
                entry.ProfileSite = Add(line, column, member, entry.TargetOwnerType.Name + "." + entry.TargetPropertyName, "direct");
            }
        }
        markup.Profiler = this;
        var triggerSites = triggers?.DirectTriggers.Select(t => WpfBindingMigrationEdits.Position(t.BindingAttribute)).ToArray();
        foreach (var binding in bindings)
        {
            if (triggerSites?.Contains((binding.Line, binding.Column)) == true ||
                markup.TryGetDirectColumn(binding.Line, binding.Column, out _, out _)) continue;
            var type = binding.ClrPropertyOwnerTypeName ?? "Element";
            Add(binding.Line, binding.Column, "binding",
                type.Substring(type.LastIndexOf('.') + 1) + "." + binding.PropertyName, "wpf");
        }
    }

    internal string Add(int line, int column, string member, string target, string engine)
    {
        var field = prefix + (next++).ToString(CultureInfo.InvariantCulture);
        fields.Append("        internal static readonly Site ").Append(field)
            .Append(" = Register(").Append(SymbolDisplay.FormatLiteral(file, true)).Append(", ")
            .Append(Math.Max(1, line).ToString(CultureInfo.InvariantCulture)).Append(", ")
            .Append(Math.Max(1, column).ToString(CultureInfo.InvariantCulture)).Append(", ")
            .Append(SymbolDisplay.FormatLiteral(member, true)).Append(", ")
            .Append(SymbolDisplay.FormatLiteral(target, true)).Append(", ")
            .Append(SymbolDisplay.FormatLiteral(engine, true)).AppendLine(");");
        return Owner + "." + field;
    }

    internal string EmitFields() => fields.Length == 0 ? "" :
        "\nnamespace TypedXaml.Wpf.Diagnostics\n{\n    internal static partial class BindingProfiler\n    {\n" +
        fields + "    }\n}\n";

    internal const string Runtime = """
        #nullable enable
        namespace TypedXaml.Wpf.Diagnostics
        {
            internal static partial class BindingProfiler
            {
                // Partial type field order is unspecified. The backing store must
                // be initialized independently, before any page calls Register.
                private static class Store
                {
                    internal static readonly global::System.Collections.Generic.List<Site> Sites = new();
                    internal static readonly Site Overflow = new("", 0, 0, "", "", "");
                    internal static bool Truncated;
                }

                static BindingProfiler() { }

                private static Site Register(string file, int line, int column, string member, string target, string engine)
                {
                    if (Store.Sites.Count >= 4096)
                    {
                        Store.Truncated = true;
                        return Store.Overflow;
                    }
                    var site = new Site(file, line, column, member, target, engine);
                    Store.Sites.Add(site);
                    return site;
                }

                internal sealed class Site
                {
                    internal readonly string file, member, target, engine;
                    internal readonly int line, column;
                    internal long notifications, evaluations, writes, failures, elapsedTicks;

                    internal Site(string file, int line, int column, string member, string target, string engine)
                    {
                        this.file = file; this.line = line; this.column = column;
                        this.member = member; this.target = target; this.engine = engine;
                    }

                    internal void Notify() { lock (this) notifications++; }
                    internal Sample Begin() => new Sample(this);
                }

                internal struct Sample
                {
                    private readonly Site site;
                    private readonly long start;
                    internal bool Wrote, Failed;

                    internal Sample(Site site)
                    {
                        this.site = site;
                        Wrote = Failed = false;
                        start = global::System.Diagnostics.Stopwatch.GetTimestamp();
                    }

                    internal void End()
                    {
                        var elapsed = global::System.Diagnostics.Stopwatch.GetTimestamp() - start;
                        lock (site)
                        {
                            site.evaluations++;
                            if (Wrote) site.writes++;
                            if (Failed) site.failures++;
                            site.elapsedTicks += elapsed;
                        }
                    }
                }

                internal static void Reset()
                {
                    foreach (var site in Store.Sites)
                        lock (site)
                            site.notifications = site.evaluations = site.writes = site.failures = site.elapsedTicks = 0;
                }

                internal static void Save(string path)
                {
                    var bindings = new global::System.Collections.Generic.List<object>(Store.Sites.Count);
                    foreach (var site in Store.Sites)
                    {
                        lock (site)
                        {
                            long? Count(long value) => site.engine == "wpf" ? null : value;
                            bindings.Add(new
                            {
                                site.file, site.line, site.column, site.member, site.target, site.engine,
                                notifications = Count(site.notifications), evaluations = Count(site.evaluations),
                                writes = Count(site.writes), failures = Count(site.failures),
                                elapsedTicks = Count(site.elapsedTicks)
                            });
                        }
                    }
                    var report = new
                    {
                        schemaVersion = 1,
                        timestampFrequency = global::System.Diagnostics.Stopwatch.Frequency,
                        truncated = Store.Truncated,
                        bindings
                    };
                    global::System.IO.File.WriteAllText(path, global::System.Text.Json.JsonSerializer.Serialize(report));
                }
            }
        }
        #nullable restore
        """;
}
