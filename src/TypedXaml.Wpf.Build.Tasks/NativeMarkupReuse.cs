#if NET8_0_OR_GREATER
using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Reflection;
using Microsoft.Build.Framework;
using Microsoft.Build.Utilities;

namespace TypedXaml.Wpf.Build.Tasks;

// WPF normally recompiles every local-type page when *any* source file changes.
// A retained build node can prove the smaller dependency set after the SDK has
// compiled the actual temporary assembly. Never predict that assembly from source.
internal sealed class NativeMarkupReuse
{
    private const RegisteredTaskObjectLifetime Request = RegisteredTaskObjectLifetime.Build;
    private const string First = "MarkupCompilePass1";
    private const string Second = "MarkupCompilePass2";
    private static readonly object Gate = new();
    private static readonly Dictionary<string, Snapshot> Completed = new(StringComparer.OrdinalIgnoreCase);

    private readonly ITask task;
    private readonly IReadOnlyDictionary<string, PropertyInfo> properties;
    private readonly Dictionary<string, object> inputs;
    private readonly IBuildEngine6 engine;
    private readonly string directory;
    private readonly string key;
    private readonly Dictionary<string, object> outputs = new(StringComparer.OrdinalIgnoreCase);

    private NativeMarkupReuse(IBuildEngine6 engine, ITask task, IReadOnlyDictionary<string, PropertyInfo> properties,
        Dictionary<string, object> inputs, string directory)
    {
        this.engine = engine;
        this.task = task;
        this.properties = properties;
        this.inputs = inputs;
        this.directory = directory;
        key = Path.Combine(directory, (string)inputs["AssemblyName"]);
    }

    internal static bool Execute(IBuildEngine6 engine, ITask task, IReadOnlyDictionary<string, PropertyInfo> properties,
        Dictionary<string, object> inputs, out IReadOnlyDictionary<string, object>? outputs)
    {
        outputs = null;
        if (task.GetType().Assembly.GetName().Version?.Major is not (10 or 11) ||
            inputs.GetValueOrDefault("OutputPath") is not string outputPath ||
            inputs.GetValueOrDefault("AssemblyName") is not string name || string.IsNullOrEmpty(name) ||
            Path.GetFileName(name) != name)
            return task.Execute();

        var directory = Path.TrimEndingDirectorySeparator(Path.GetFullPath(outputPath));
        if (!WxsgAcquireIntermediateLease.AllowsMarkupReuse(engine, directory)) return task.Execute();

        var invocation = new NativeMarkupReuse(engine, task, properties, inputs, directory);
        outputs = invocation.outputs;
        return task.GetType().Name switch
        {
            First => invocation.Pass1(),
            Second => invocation.Pass2(),
            _ => task.Execute()
        };
    }

    private object RequestKey => (typeof(NativeMarkupReuse), key.ToUpperInvariant());

    private bool Pass1()
    {
        engine.UnregisterTaskObject(RequestKey, Request);
        Snapshot? prior;
        lock (Gate) Completed.Remove(key, out prior);
        if (inputs.GetValueOrDefault("PageMarkup") is not ITaskItem[] pages || pages.Length is < 16 or > 2048 ||
            !Equals(inputs.GetValueOrDefault("Language"), "C#") ||
            !Equals(inputs.GetValueOrDefault("OutputType"), "Library") ||
            !Equals(inputs.GetValueOrDefault("SupportCustomOutputPaths"), true) ||
            inputs.ContainsKey("ApplicationMarkup") || inputs.ContainsKey("ContentFiles") ||
            inputs.ContainsKey("SplashScreen") || inputs.ContainsKey("UICulture") ||
            inputs.GetValueOrDefault("LocalizationDirectivesToLocFile") is not (null or "None") ||
            inputs.GetValueOrDefault("IsRunningInVisualStudio") is true)
            return task.Execute();

        var current = TryRead(() => Inputs.Capture(inputs, pages, directory));
        if (current == null) return task.Execute();
        var unchanged = false;
        if (prior != null && current.SameProject(prior.Source) && Stamp.Match(prior.Outputs.State))
        {
            if (!prior.Code.Matches() || !Stamp.Match(prior.Outputs.Baml))
            {
                // Otherwise the SDK's timestamp-only no-op can preserve a missing
                // or modified product. This is the cache owned by this exact lease.
                InvalidateState();
                return task.Execute();
            }
            var edits = Enumerable.Range(0, pages.Length).Where(i => current.Pages[i] != prior.Source.Pages[i]).ToArray();
            // No-op requests belong to WPF, including its Pass1-only metadata and FileWrites.
            unchanged = edits.Length == 0 && current.Sources.SequenceEqual(prior.Source.Sources);
            if (edits.Length == 0 && !unchanged)
            {
                prior.Code.Apply(outputs);
                return Continue(current, prior.Code, prior, null);
            }

            // The native writer gives each changed object a different path. A same-path
            // mutation may be invisible to WPF's timestamp check, so never narrow it.
            if (edits.Length > 0 && edits.Length <= pages.Length / 4 &&
                edits.All(i => current.Pages[i].Path != prior.Source.Pages[i].Path))
            {
                var subset = edits.Select(i => pages[i]).ToArray();
                properties["PageMarkup"].SetValue(task, subset);
                if (!task.Execute()) return false;
                var delta = ReadCode(task, properties, subset);
                if (delta != null && prior.Code.Contains(delta))
                {
                    prior.Code.Apply(outputs);
                    return Continue(current, prior.Code.WithChanges(delta), prior, subset);
                }

                // A page gained/lost local types, a hookup, or another WPF output.
                // Restore normal full WPF processing before the temporary compilation.
                return Replay();
            }
        }

        if (!task.Execute()) return false;
        var code = ReadCode(task, properties, pages);
        if (!HasWarnings && code != null)
            return Continue(current, code, null, null);
        if (unchanged && !HasWarnings && properties["RequirePass2ForMainAssembly"].GetValue(task) is false)
            Remember(prior!);
        return true;
    }

    private bool Continue(Inputs current, Code code, Snapshot? prior, ITaskItem[]? subset)
    {
        // A task's logging host expires when Execute returns. Save inputs, never the task or the engine.
        var first = new Call(task.GetType(), properties, inputs);
        engine.RegisterTaskObject(RequestKey, new Pending(first, current, code, prior, subset, HasWarnings), Request, false);
        return true;
    }

    private bool Pass2()
    {
        if (engine.UnregisterTaskObject(RequestKey, Request) is not Pending pending) return task.Execute();
        var all = (ITaskItem[])pending.First.Inputs["PageMarkup"];
        var metadata = TryRead(() => Settings.Capture(inputs, key + ".dll"));
        var prior = pending.Prior;
        var replay = false;
        var reuse = prior != null && metadata != null && metadata.EqualsSettings(prior.Metadata);
        if (prior != null)
        {
            // AfterTargets on Pass1 can change a file before the temporary compilation.
            // Never adopt unrelated file writes as new proof of a successful WPF pass.
            if (!pending.Code.Matches()) return UnexpectedCode();
            if (reuse && !prior.Outputs.IntactBaml(pending.Subset)) reuse = false;
            replay = !reuse;
        }

        if (reuse)
        {
            if (pending.Subset != null)
            {
                if (!task.Execute()) return false;
                var delta = ReadBaml(task, pending.Subset);
                if (delta == null || !SubsetOf(delta, prior!.Baml) || !pending.Code.Matches()) replay = true;
            }
            if (!replay)
            {
                outputs["GeneratedBaml"] = Copy(prior!.Baml);
                Report("identical temporary assembly", all.Length - (pending.Subset?.Length ?? 0));
                return Complete(pending, metadata!, prior.Baml);
            }
        }

        // Let WPF build the full inventory and mark Pass2 pending before any
        // replacement BAML is written, even when only C# changed. This also
        // handles an interrupted build followed by a cold request.
        ITask full = task;
        if (replay)
        {
            InvalidateState();
            var first = pending.First.Create(task.BuildEngine);
            if (!first.Execute()) return false;
            var code = ReadCode(first, pending.First.Properties, all);
            if (code == null || !pending.Code.Contains(code) || !pending.Code.Matches()) return UnexpectedCode();
            full = new Call(task.GetType(), properties, inputs).Create(task.BuildEngine);
        }

        if (!full.Execute()) return false;
        if (replay) outputs["GeneratedBaml"] = properties["GeneratedBaml"].GetValue(full)!;
        var baml = ReadBaml(full, all);
        return baml == null || metadata == null || Complete(pending, metadata, baml);
    }

    private bool Complete(Pending pending, Settings metadata, ITaskItem[] baml)
    {
        if (HasWarnings || pending.HasWarnings) return true;
        var files = TryRead(() => Artifacts.Capture(pending.Code, baml));
        if (files == null) return true;
        if (pending.Prior != null && ReferenceEquals(baml, pending.Prior.Baml) &&
            !pending.Prior.Outputs.SameBaml(files, pending.Subset)) return UnexpectedCode();

        Remember(new Snapshot(pending.Source, pending.Code, metadata, baml, files));
        return true;
    }

    private void InvalidateState() => File.Delete(key + "_MarkupCompile.cache");

    private bool HasWarnings => task.BuildEngine is not NativeBuildEngineProxy { HasWarnings: false };

    private sealed record Call(Type Type, IReadOnlyDictionary<string, PropertyInfo> Properties, Dictionary<string, object> Inputs)
    {
        internal ITask Create(IBuildEngine active)
        {
            var next = (ITask)Activator.CreateInstance(Type)!;
            next.BuildEngine = active;
            foreach (var (name, value) in Inputs) Properties[name].SetValue(next, value);
            return next;
        }
    }

    private bool Replay()
    {
        InvalidateState();
        var next = new Call(task.GetType(), properties, inputs).Create(task.BuildEngine);
        if (!next.Execute()) return false;
        foreach (var property in properties.Values.Where(p => p.IsDefined(typeof(OutputAttribute))))
            outputs[property.Name] = property.GetValue(next)!;
        return true;
    }

    private bool UnexpectedCode()
    {
        InvalidateState();
        engine.LogErrorEvent(new BuildErrorEventArgs(null, null, null, 0, 0, 0, 0,
            "WPF generated files changed between markup passes. Rebuild with TypedXamlReuseMarkup=false.", null, nameof(NativeMarkupReuse)));
        return false;
    }

    private void Remember(Snapshot snapshot)
    {
        lock (Gate)
        {
            if (Completed.Count >= 4) Completed.Remove(Completed.Keys.First());
            Completed[key] = snapshot;
        }
    }

    private void Report(string reason, int count) =>
        engine.LogMessageEvent(new BuildMessageEventArgs($"Typed XAML WPF markup | {count} pages reused ({reason})",
            null, nameof(NativeMarkupReuse), MessageImportance.Low));

    private Code? ReadCode(ITask source, IReadOnlyDictionary<string, PropertyInfo> contract, ITaskItem[] pages)
    {
        object? Get(string name) => contract[name].GetValue(source);
        if (Get("RequirePass2ForMainAssembly") is not true || Get("RequirePass2ForSatelliteAssembly") is true ||
            Get("GeneratedBamlFiles") is ITaskItem[] { Length: > 0 } ||
            Get("GeneratedLocalizationFiles") is ITaskItem[] { Length: > 0 } ||
            Get("GeneratedCodeFiles") is not ITaskItem[] files || files.Length != pages.Length + 1 ||
            Get("AllGeneratedFiles") is not ITaskItem[] all || all.Length != files.Length + 2 ||
            !PathEquals(all[^2].ItemSpec, key + "_MarkupCompile.cache") ||
            !PathEquals(all[^1].ItemSpec, key + "_MarkupCompile.lref") ||
            !MatchesPages(files, pages, ".g.cs") ||
            !PathEquals(files[^1].ItemSpec, Path.Combine(directory, "GeneratedInternalTypeHelper.g.cs")))
            return null;
        return TryRead(() => Code.Read(files, all));
    }

    private ITaskItem[]? ReadBaml(ITask source, ITaskItem[] pages) =>
        properties["GeneratedBaml"].GetValue(source) is ITaskItem[] files && files.Length == pages.Length &&
        MatchesPages(files, pages, ".baml") ? Copy(files) : null;

    private bool MatchesPages(ITaskItem[] files, ITaskItem[] pages, string suffix)
    {
        var names = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        foreach (var page in pages)
            names.Add(Path.Combine(directory, Path.GetFileNameWithoutExtension(page.ItemSpec) + suffix));
        for (var i = 0; i < pages.Length; i++)
            if (!names.Remove(files[i].ItemSpec)) return false;
        return true;
    }

    private static bool PathEquals(string left, string right) => StringComparer.OrdinalIgnoreCase.Equals(left, right);

    private static bool SubsetOf(ITaskItem[] files, ITaskItem[] previous)
    {
        var paths = previous.ToDictionary(f => f.ItemSpec, StringComparer.OrdinalIgnoreCase);
        return files.All(f => paths.TryGetValue(f.ItemSpec, out var old) &&
            f.GetMetadata("Link") == old.GetMetadata("Link") &&
            f.GetMetadata("LogicalName") == old.GetMetadata("LogicalName") &&
            f.GetMetadata("Localizable") == old.GetMetadata("Localizable"));
    }

    private static ITaskItem[] Copy(ITaskItem[] items) => items.Select(item => (ITaskItem)new TaskItem(item)).ToArray();

    private sealed record Code(ITaskItem[] Files, ITaskItem[] All, Stamp[] Sources)
    {
        internal bool Contains(Code other) => SubsetOf(other.Files, Files) && SubsetOf(other.All, All);

        internal bool Matches() => Stamp.Match(Sources);

        internal Code WithChanges(Code delta)
        {
            var updated = delta.Sources.ToDictionary(f => f.Path, StringComparer.OrdinalIgnoreCase);
            return this with { Sources = Sources.Select(f => updated.GetValueOrDefault(f.Path, f)).ToArray() };
        }

        internal static Code? Read(ITaskItem[] files, ITaskItem[] all)
        {
            // WPF clears an unused helper by writing a newline. Such an inventory is
            // unsuitable if the next edit introduces an internal type.
            if (!File.ReadAllText(files[^1].ItemSpec).Contains("class GeneratedInternalTypeHelper ", StringComparison.Ordinal))
                return null;
            var paths = files.Select(f => f.ItemSpec).ToArray();
            var stamps = NativeFileBatch.Process(paths, path =>
            {
                var bytes = File.ReadAllBytes(path);
                if (WxsgMapNativeCSharp.HasHookupShape(System.Text.Encoding.UTF8.GetString(bytes))) return null;
                return new Stamp(path, Convert.ToHexString(System.Security.Cryptography.SHA256.HashData(bytes)));
            }).ToArray();
            if (stamps.Any(f => f == null)) return null;
            return new Code(Copy(files), Copy(all), stamps!);
        }

        internal void Apply(Dictionary<string, object> outputs)
        {
            outputs["GeneratedCodeFiles"] = Copy(Files);
            outputs["AllGeneratedFiles"] = Copy(All);
            outputs["GeneratedBamlFiles"] = Array.Empty<ITaskItem>();
            outputs["GeneratedLocalizationFiles"] = Array.Empty<ITaskItem>();
            outputs["RequirePass2ForMainAssembly"] = true;
            outputs["RequirePass2ForSatelliteAssembly"] = false;
        }
    }

    private sealed record Pending(Call First, Inputs Source, Code Code, Snapshot? Prior, ITaskItem[]? Subset, bool HasWarnings);
    private sealed record Snapshot(Inputs Source, Code Code, Settings Metadata, ITaskItem[] Baml, Artifacts Outputs);

    private sealed record Stamp(string Path, string Hash, long Written = 0)
    {
        internal static Stamp Read(string path, bool includeWriteTime = false)
        {
            using var stream = NativeInputFile.OpenRead(path);
            return new Stamp(path, NativeFileBatch.Hash(stream),
                includeWriteTime ? File.GetLastWriteTimeUtc(stream.SafeFileHandle).Ticks : 0);
        }

        internal static bool Match(Stamp[] files) =>
            TryRead(() => NativeFileBatch.Process(files, stamp => Read(stamp.Path) == stamp).All(ok => ok) ? files : null) != null;
    }

    private sealed record Artifacts(Stamp[] State, Stamp[] Baml)
    {
        private static HashSet<string> Changed(ITaskItem[]? subset) =>
            new((subset ?? Array.Empty<ITaskItem>()).Select(f => Path.GetFileNameWithoutExtension(f.ItemSpec)),
                StringComparer.OrdinalIgnoreCase);

        internal bool IntactBaml(ITaskItem[]? subset)
        {
            var changed = Changed(subset);
            return Stamp.Match(Baml.Where(f => !changed.Contains(Path.GetFileNameWithoutExtension(f.Path))).ToArray());
        }

        internal bool SameBaml(Artifacts current, ITaskItem[]? subset)
        {
            var changed = Changed(subset);
            return Baml.Length == current.Baml.Length && Baml.Select((f, i) => current.Baml[i] == f ||
                changed.Contains(Path.GetFileNameWithoutExtension(f.Path))).All(ok => ok);
        }

        internal static Artifacts? Capture(Code code, ITaskItem[] baml)
        {
            if (!code.Matches()) return null;
            return new Artifacts(ReadItems(code.All.Skip(code.Files.Length).ToArray()), ReadItems(baml));
        }
    }

    private sealed record Inputs(Settings Configuration, string[] Identities, Stamp[] Pages, Stamp[] Sources)
    {
        internal bool SameProject(Inputs earlier) =>
            Configuration.EqualsSettings(earlier.Configuration) && Identities.SequenceEqual(earlier.Identities);

        internal static Inputs? Capture(Dictionary<string, object> inputs, ITaskItem[] pages, string directory)
        {
            var objects = Path.Combine(directory, "wxsg", "native-content", "objects") + Path.DirectorySeparatorChar;
            var names = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
            var identity = new List<string>();
            foreach (var page in pages)
            {
                var name = Path.GetFileName(page.ItemSpec);
                if (!page.ItemSpec.StartsWith(objects, StringComparison.OrdinalIgnoreCase) ||
                    !name.StartsWith("view_", StringComparison.Ordinal) || !names.Add(name) ||
                    page.GetMetadata("WxsgOriginalPath").Length == 0 || page.GetMetadata("SourceItemGroup") != "Page")
                    return null;

                identity.Add(name);
                identity.Add(page.GetMetadata("WxsgOriginalPath"));
                identity.Add(page.GetMetadata("Link"));
                identity.Add(page.GetMetadata("LogicalName"));
                identity.Add(page.GetMetadata("Localizable"));
            }

            var settings = Settings.Capture(inputs);
            if (settings == null || inputs.GetValueOrDefault("SourceCodeFiles") is not ITaskItem[] sources) return null;
            return new Inputs(settings, identity.ToArray(), ReadItems(pages), ReadItems(sources));
        }
    }

    private static Stamp[] ReadItems(ITaskItem[] items) =>
        NativeFileBatch.Process(items.Select(i => i.GetMetadata("FullPath")).ToArray(), path => Stamp.Read(path)).ToArray();

    private sealed record Settings(string[] Values, Stamp[] References)
    {
        internal bool EqualsSettings(Settings other) =>
            Values.SequenceEqual(other.Values) && References.SequenceEqual(other.References);

        internal static Settings? Capture(Dictionary<string, object> inputs, string? temporary = null)
        {
            if (temporary != null && (inputs.GetValueOrDefault("References") is not ITaskItem[] { Length: > 0 } refs ||
                !PathEquals(refs[^1].GetMetadata("FullPath"), temporary))) return null;
            var values = new List<string>();
            var files = new List<ITaskItem>();
            foreach (var pair in inputs.OrderBy(p => p.Key, StringComparer.Ordinal))
            {
                if (pair.Key is "PageMarkup" or "SourceCodeFiles") continue;
                values.Add(pair.Key);
                switch (pair.Value)
                {
                    case string text:
                        values.Add(text);
                        break;
                    case bool flag:
                        values.Add(flag.ToString());
                        break;
                    case string[] paths:
                        values.Add(paths.Length.ToString(System.Globalization.CultureInfo.InvariantCulture));
                        values.AddRange(paths);
                        break;
                    case ITaskItem[] items when pair.Key is "References" or "ExtraBuildControlFiles":
                        values.Add(items.Length.ToString(System.Globalization.CultureInfo.InvariantCulture));
                        files.AddRange(items);
                        break;
                    default:
                        return null;
                }
            }
            // WPF treats even a touch of an external reference as a clean build.
            // The temporary assembly itself is expected to be rewritten on every edit.
            if (files.Count == 0) return null;
            var references = files.Select(i => i.GetMetadata("FullPath")).ToArray();
            return new Settings(values.ToArray(), NativeFileBatch.Process(references,
                path => Stamp.Read(path, temporary == null || !PathEquals(path, temporary))).ToArray());
        }
    }

    // Reuse is optional. Missing or locked inputs are handled by the installed WPF task.
    private static T? TryRead<T>(Func<T?> read) where T : class
    {
        try { return read(); }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException or
            ArgumentException or NotSupportedException or System.Security.SecurityException) { return null; }
    }
}
#endif
