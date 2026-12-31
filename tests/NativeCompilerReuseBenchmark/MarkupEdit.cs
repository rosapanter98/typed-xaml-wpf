using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Security.Cryptography;
using Microsoft.Build.Evaluation;
using Microsoft.Build.Execution;
using Microsoft.Build.Framework;
using Microsoft.Build.Utilities;

// Exercise the installed WPF tasks across independent requests in the same node.
// The fixture is created inside the isolated consumer directory, never in the repo.
public sealed class MarkupEdit : Task
{
    private const int Count = 16;

    public override bool Execute()
    {
        var globals = ((IBuildEngine6)BuildEngine).GetGlobalProperties()
            .ToDictionary(p => p.Key, p => p.Value, StringComparer.OrdinalIgnoreCase);
        globals["UseSharedCompilation"] = "true";
        var folder = Path.Combine(Path.GetDirectoryName(Path.GetFullPath(BuildEngine.ProjectFileOfTaskNode)), "MarkupLibrary");
        string FileIn(string name) => Path.Combine(folder, name);
        var project = FileIn("MarkupLibrary.csproj");
        var obj = Path.Combine(globals["ArtifactsPath"], "obj", "MarkupLibrary", "release");
        var assembly = Path.Combine(globals["ArtifactsPath"], "bin", "MarkupLibrary", "release", "MarkupLibrary.dll");
        var model = FileIn("Model.cs");
        using var manager = new BuildManager();

        void Build(string label, int reused = 0, bool invalid = false, bool rebuild = false)
        {
            var logger = new ProbeLog();
            using var projects = new ProjectCollection();
            var parameters = new BuildParameters(projects)
            {
                MaxNodeCount = 1,
                EnableNodeReuse = false,
                Loggers = new ILogger[] { logger }
            };
            var request = new BuildRequestData(project, globals, null, new[] { rebuild ? "Rebuild" : "Build" }, null);
            var result = manager.Build(parameters, request);
            Log.LogMessage(MessageImportance.High, $"{label}: {result.OverallResult}, {logger.Marker ?? "ordinary WPF"}");
            if (invalid && result.OverallResult == BuildResultCode.Failure &&
                logger.Errors.Any(e => e.Contains("Badge") && e.Contains("View0.xaml"))) return;
            if (invalid || result.OverallResult != BuildResultCode.Success ||
                (reused == 0 ? logger.Marker != null : logger.Marker?.Contains($"| {reused} pages reused") != true))
                throw new InvalidOperationException($"Unexpected markup result for {label}: {string.Join(Environment.NewLine, logger.Errors)}");
        }

        string Outputs()
        {
            var paths = Directory.GetFiles(obj, "*.baml").OrderBy(path => path, StringComparer.Ordinal).ToArray();
            if (paths.Length != Count) throw new InvalidOperationException($"Expected {Count} BAML files, got {paths.Length}.");
            return string.Join("/", paths.Append(assembly).Select(path => Convert.ToHexString(SHA256.HashData(File.ReadAllBytes(path)))));
        }

        void Edit(int id, string tag)
        {
            var badge = id == 0 ? "Badge=\"ready\"" : "";
            File.WriteAllText(FileIn($"View{id}.xaml"), $$"""
                <UserControl x:Class="Example.View{{id}}" Tag="{{tag}}"
                  xmlns="http://schemas.microsoft.com/winfx/2006/xaml/presentation"
                  xmlns:x="http://schemas.microsoft.com/winfx/2006/xaml"
                  xmlns:local="clr-namespace:Example" xmlns:tx="urn:typed-xaml" x:DataType="local:Model">
                  <local:Caption {{badge}} Text="{tx:Bind Name, Mode=OneWay}" />
                </UserControl>
                """);
        }

        const string source = """
            namespace Example;
            public sealed class Model : System.ComponentModel.INotifyPropertyChanged
            {
                public string Name => "first";
                public event System.ComponentModel.PropertyChangedEventHandler PropertyChanged { add { } remove { } }
            }
            internal sealed class Caption : System.Windows.Controls.TextBlock
            {
                public string Badge { get; set; }
            }
            """;
        File.WriteAllText(model, source);
        File.WriteAllLines(FileIn("Views.cs"), Enumerable.Range(0, Count).Select(i =>
            $"namespace Example {{ public partial class View{i} : System.Windows.Controls.UserControl {{ }} }}"));
        for (int i = 0; i < Count; ++i) Edit(i, "original");
        Build("cold");
        var before = Outputs();

        var body = source.Replace("first", "other");
        File.WriteAllText(model, body);
        Build("method body", Count);
        if (Outputs() == before) throw new InvalidOperationException("C# edit lost.");
        Edit(2, "second");
        Build("single page", Count - 1);
        Edit(4, "third");
        Build("different page", Count - 1);
        var partial = Outputs();
        globals["TypedXamlReuseMarkup"] = "false";
        Build("ordinary WPF after a partial build");
        if (Outputs() != partial) throw new InvalidOperationException("Ordinary WPF could not resume a partial build.");
        globals.Remove("TypedXamlReuseMarkup");
        Edit(7, "reopen");
        Build("resume after opt-out");
        Edit(8, "next");
        Build("subsequent edit", Count - 1);

        // A change on another page cannot mask a now-invalid attribute in the first one.
        File.WriteAllText(model, body.Replace("Badge", "Renamed"));
        Edit(3, "fourth");
        Build("invalid local member on unchanged page", invalid: true);
        File.WriteAllText(model, body);
        Build("recovery");
        Edit(5, "fifth");
        Build("first page after recovery", Count - 1);
        File.WriteAllText(model, body + "\npublic sealed class Additional { }");
        Build("metadata change after partial compilation");
        Edit(6, "sixth");
        Build("after metadata change", Count - 1);
        var expected = Outputs();
        var compiled = Directory.GetFiles(obj, "*.baml")[0];
        var timestamp = File.GetLastWriteTimeUtc(compiled);
        var corrupted = File.ReadAllBytes(compiled);
        corrupted[^1] ^= 1;
        File.WriteAllBytes(compiled, corrupted);
        File.SetLastWriteTimeUtc(compiled, timestamp);
        Build("repair a same-stamp compiled page");
        if (Outputs() != expected) throw new InvalidOperationException("A changed compiled page survived verification.");
        Build("unchanged");
        if (Outputs() != expected) throw new InvalidOperationException("An unchanged request changed the output.");

        globals["TypedXamlReuseMarkup"] = "false";
        Build("full WPF rebuild", rebuild: true);
        if (Outputs() != expected) throw new InvalidOperationException("Warm BAML or assembly differs from a full WPF rebuild.");
        return true;
    }

    private sealed class ProbeLog : Logger
    {
        internal string Marker;
        internal readonly List<string> Errors = new();

        public override void Initialize(IEventSource events)
        {
            events.MessageRaised += (_, e) =>
            {
                if (e.Message?.StartsWith("Typed XAML WPF markup | ", StringComparison.Ordinal) == true) Marker = e.Message;
            };
            events.ErrorRaised += (_, e) => Errors.Add($"{e.File} {e.Code}: {e.Message}");
        }
    }
}
