using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Security.Cryptography;
using System.Text;
using System.Xml;

namespace TypedXaml.Wpf.Build.Tasks;

// The worker can accept a C# edit, but the old binding decisions cannot.
// Partition the verified inputs once. Keep paths, aliases, ordering and all
// other item metadata in the worker key, including the C# file list.
internal sealed class NativeInputSignatures
{
    internal enum Group
    {
        Settings, SourceList, References, Analyzers, GeneratorInputs, Context, Configuration, Tools,
        // Only these last two groups can change independently of the worker.
        SourceText, PageText
    }

    private static readonly string[] Labels =
    {
        "project settings", "C# file list", "references", "analyzers", "generator inputs",
        "XAML context", "configuration", "build tools", "C# sources"
    };

    private readonly Dictionary<string, Group> groups = new(StringComparer.OrdinalIgnoreCase);
    private readonly StringBuilder[] inputs = Enumerable.Range(0, (int)Group.PageText + 1)
        .Select(_ => new StringBuilder()).ToArray();

    internal NativeInputSignatures(XmlElement root, string launchIdentity)
    {
        inputs[(int)Group.Settings].Append(root.CloneNode(deep: false).OuterXml);
        inputs[(int)Group.Tools].Append(launchIdentity);
    }

    internal Group AddSection(XmlElement section)
    {
        var group = section.Name switch
        {
            "Sources" => Group.SourceList,
            "References" => Group.References,
            "Analyzers" => Group.Analyzers,
            "AdditionalFiles" or "AnalyzerConfigs" => Group.GeneratorInputs,
            "Pages" or "ContextPages" or "ReferencedResourcePages" => Group.Context,
            _ => Group.Settings
        };
        inputs[(int)Group.Settings].Append('\n').Append(section.Name);
        // A section can contain thousands of items. Write directly to the
        // group buffer instead of materializing another full XML string.
        using var writer = new XmlTextWriter(new StringWriter(inputs[(int)group], CultureInfo.InvariantCulture));
        section.WriteTo(writer);
        return group;
    }

    internal void Register(Group group, string path)
    {
        // Treat a source also passed to a generator as a generator input.
        if (group != Group.SourceList) groups[path] = group;
        else if (!groups.ContainsKey(path) && path.EndsWith(".cs", StringComparison.OrdinalIgnoreCase))
            groups[path] = Group.SourceText;
    }

    internal void Configuration(string path) => groups[path] = Group.Configuration;

    internal void Add(string path, string metadata, string? digest, bool selected)
    {
        var group = selected ? Group.PageText :
            groups.TryGetValue(path, out var kind) ? kind : Group.Tools;
        var text = inputs[(int)group].Append('\n').Append(path).Append('|').Append(metadata);
        if (digest != null) text.Append('|').Append(digest);
    }

    internal string WorkerInputs { get; private set; } = "";
    internal string SharedInputs { get; private set; } = "";
    private string[] digests = Array.Empty<string>();

    internal string Finish(SHA256 hash)
    {
        string Digest(string text) => BitConverter.ToString(hash.ComputeHash(Encoding.UTF8.GetBytes(text))).Replace("-", "");
        digests = inputs.Take((int)Group.PageText).Select(value => Digest(value.ToString())).ToArray();
        WorkerInputs = Digest(string.Concat(digests.Take((int)Group.SourceText)));
        SharedInputs = Digest(WorkerInputs + digests[(int)Group.SourceText]);
        return Digest(SharedInputs + inputs[(int)Group.PageText]);
    }

    internal void Stamp(XmlElement output)
    {
        output.SetAttribute("SharedInputs", SharedInputs);
        output.SetAttribute("WorkerInputs", WorkerInputs);
        output.SetAttribute("InputGroups", string.Join(",", digests));
    }

    internal string DescribeChanges(XmlElement previous)
    {
        var before = previous.GetAttribute("InputGroups").Split(',');
        if (before.Length != digests.Length) return "shared inputs changed";
        var changed = string.Join(", ", Labels.Where((_, i) => before[i] != digests[i]));
        return changed.Length != 0 ? changed + " changed" : "shared inputs changed";
    }
}
