using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Linq;
using System.Xml;
using Microsoft.Build.Framework;
using Microsoft.Build.Utilities;

namespace TypedXaml.Wpf.Build.Tasks;

// Observe the task's existing decisions. Profiling must not change the manifest,
// cache key, compiler request or worker identity, or need another file read.
internal sealed class NativeBuildProfile
{
    private readonly Stopwatch elapsed = Stopwatch.StartNew();
    private long inputs, cache, compilerStart, compiler;
    private string reason = "";
    private string process = "compiler skipped";
    private int reused;
    private bool hit, edited;

    internal void InputsReady() => inputs = elapsed.ElapsedMilliseconds;

    internal void Checked(bool skipped, bool repair, NativePublication? previous, NativeInputSignatures? signatures)
    {
        cache = elapsed.ElapsedMilliseconds - inputs;
        hit = skipped;
        if (hit) return;
        if (repair) reason = "repair requested";
        else if (previous is null) reason = "no valid publication";
        else if (signatures is null) reason = "shared inputs changed";
        else if (previous.Document.DocumentElement!.GetAttribute("SharedInputs") != signatures.SharedInputs)
            reason = signatures.DescribeChanges(previous.Document.DocumentElement);
        else
        {
            reason = "XAML changed";
            edited = true;
        }
    }

    internal void StartingCompiler(bool automatic)
    {
        process = !automatic ? "standalone (reuse disabled)" :
            edited ? "standalone (generator policy)" : "standalone (no matching generator evidence)";
        compilerStart = elapsed.ElapsedMilliseconds;
    }

    internal void Worker(string description) => process = description;
    internal void CompilerFinished() => compiler = elapsed.ElapsedMilliseconds - compilerStart;

    internal void Prepared(XmlDocument candidate, int reuseCount, NativePublication? previous)
    {
        reused = reuseCount;
        if (!edited || previous is null) return;
        // The compiler can recheck unchanged pages when the edit changes the
        // binding context. Only name pages whose input actually changed.
        var hashes = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
        foreach (var page in previous.Outputs.Where(e => e.Name == "Page"))
            hashes[page.GetAttribute("OriginalPath")] = page.GetAttribute("InputHash");
        var names = new List<string>(3);
        int changed = 0, rechecked = 0;
        bool recheckedWarning = false;
        foreach (XmlElement page in candidate.SelectNodes("/NativeOutputs/Page")!)
        {
            if (hashes.TryGetValue(page.GetAttribute("OriginalPath"), out var prior) &&
                prior.Length != 0 && prior == page.GetAttribute("InputHash"))
            {
                rechecked++;
                recheckedWarning |= previous.NeedsWarningCheck(page.GetAttribute("OriginalPath"));
                continue;
            }
            changed++;
            if (names.Count < 3) names.Add(Leaf(page.GetAttribute("TargetPath")));
        }
        if (names.Count != 0) reason += " " + string.Join(", ", names);
        if (changed > names.Count) reason += $" +{changed - names.Count} more";
        if (rechecked != 0)
        {
            string cause = previous.HasBlockingWarnings ? "previous warnings" :
                previous.Document.DocumentElement!.GetAttribute("BindingContext") !=
                candidate.DocumentElement!.GetAttribute("BindingContext") ? "binding context changed" :
                recheckedWarning ? "previous warnings" : "reuse unavailable";
            reason += $", {rechecked} rechecked, {cause}";
        }

        static string Leaf(string path)
        {
            var name = path.Substring(Math.Max(path.LastIndexOf('/'), path.LastIndexOf('\\')) + 1);
            return name.Length <= 64 && name.EndsWith(".xaml", StringComparison.OrdinalIgnoreCase) &&
                name.All(c => char.IsLetterOrDigit(c) || c is '.' or '-' or '_' or ' ') ? name : "<page>";
        }
    }

    internal void Report(TaskLoggingHelper log, int count)
    {
        var total = elapsed.ElapsedMilliseconds;
        int retained = hit ? count : reused;
        log.LogMessage(MessageImportance.High,
            "Typed XAML build | {0} | {1}, {2} reused, {3} regenerated | {4} | {5} ms (inputs {6}, cache {7}, compiler {8}, other {9})",
            hit ? "cache hit" : "cache miss (" + reason + ")", count == 1 ? "1 page" : count + " pages", retained, count - retained, process,
            total, inputs, cache, compiler, total - inputs - cache - compiler);
    }
}
