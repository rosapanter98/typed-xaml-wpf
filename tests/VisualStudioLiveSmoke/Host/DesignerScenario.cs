using System.Diagnostics;
using System.Security.Cryptography;
using System.Text.Json;
using EnvDTE;
using EnvDTE80;
using Process = System.Diagnostics.Process;
using Thread = System.Threading.Thread;

internal static partial class Program
{
    private static EnvDTE.Window OpenDesigner(DTE2 ide, Inputs inputs)
    {
        ProjectItem? item = null;
        var time = Stopwatch.StartNew();
        while (time.Elapsed < TimeSpan.FromSeconds(25))
        {
            item = RetryCom(() => ide.Solution.FindProjectItem(inputs.Xaml));
            if (item is not null && !string.IsNullOrEmpty(RetryCom(() => item.ContainingProject.FullName)))
                break;
            Thread.Sleep(300);
        }
        if (item is null || string.IsNullOrEmpty(RetryCom(() => item.ContainingProject.FullName)))
            throw new InvalidOperationException("The Designer page did not become an item of the loaded WPF project.");

        // A fresh project can have a populated solution before design-time compilation is ready.
        Thread.Sleep(6000);
        var view = RetryCom(() => item.Open(EnvDTE.Constants.vsViewKindDesigner));
        if (!CanUsePrivateDesktop(inputs.Suffix, Native.InputDesktopName(), Native.GetForegroundWindow()))
            throw new InvalidOperationException("The Designer is outside the private, non-input desktop.");

        RetryCom(() => { view.Visible = true; view.Activate(); return true; });
        var active = RetryCom(() => ide.ActiveDocument?.FullName);
        if (!RetryCom(() => view.Visible) || !string.Equals(active, inputs.Xaml, StringComparison.OrdinalIgnoreCase))
            throw new InvalidOperationException("The exact Designer page did not become active on the private desktop.");
        return view;
    }

    private static string WaitForDesigner(DTE2 dte, Inputs inputs, string trace, Process ide, IntPtr job)
    {
        var testCase = Path.GetFileNameWithoutExtension(inputs.Xaml);
        var legacyTypeLine = testCase == "Legacy" ? Array.FindIndex(File.ReadAllLines(inputs.Xaml),
            line => line.Contains(" x:DataType=\"", StringComparison.Ordinal)) + 1 : 0;
        var preview = Path.Combine(inputs.Run, "preview.png");
        var time = Stopwatch.StartNew();
        DesignerEvent? last = null;
        DesignerEvent? initialPreview = null;
        while (!ide.HasExited && time.Elapsed < TimeSpan.FromSeconds(55))
        {
            try
            {
                using var log = new StreamReader(new FileStream(trace, FileMode.Open, FileAccess.Read, FileShare.ReadWrite));
                while (log.ReadLine() is { } line)
                {
                    DesignerEvent? data;
                    try { data = JsonSerializer.Deserialize<DesignerEvent>(line); }
                    catch (JsonException) { continue; }
                    if (data is null || data.Case != testCase || !data.IsLoaded || !data.IsInDesignMode) continue;
                    last = data;
                    if (testCase == "WithData" && data.Text == "Title from d:DataContext" && data.ModelTitle == data.Text)
                        initialPreview = data;
                    if (!MatchesExpectedObservation(data) ||
                        testCase == "WithData" && initialPreview?.ProcessId != data.ProcessId)
                        continue;

                    using var surface = Process.GetProcessById(data.ProcessId);
                    RequireOwned(surface.Handle, job);
                    if (!surface.Threads.Cast<ProcessThread>().Any(thread =>
                        Native.HandleName(Native.GetThreadDesktop((uint)thread.Id)) == inputs.Suffix))
                        throw new InvalidOperationException("The rendering process did not use the owned private desktop.");

                    var samples = new List<DesignerSample>();
                    do
                    {
                        if (samples.Count != 0) Thread.Sleep(1000);
                        samples.Add(new DesignerSample(DateTime.UtcNow, ReadDesignerErrors(dte, inputs)));
                    } while (NeedsDesignerSample(samples, legacyTypeLine));

                    var errors = samples.SelectMany(sample => sample.ScopedErrors).Distinct().ToArray();
                    var unexpectedErrors = samples.TakeLast(2).SelectMany(sample => sample.ScopedErrors)
                        .Where(error => IsUnexpected(error, legacyTypeLine)).Distinct().ToArray();
                    var (previewHash, unavailableReason) = KeepVerifiedPreview(data, inputs.Run, preview);
                    WriteReceipt(inputs.Run, "designer-observation.json", new
                    {
                        Case = testCase, Event = data, InitialPreview = initialPreview, ProcessExecutable = surface.MainModule?.FileName,
                        HostOwnedByJob = true, HostDesktop = inputs.Suffix,
                        ObservationPassed = unexpectedErrors.Length == 0, ErrorListSamples = samples.Count,
                        ScopedErrorSamples = samples,
                        ScopedErrors = errors, UnexpectedErrors = unexpectedErrors,
                        Preview = previewHash is null ? null : preview, PreviewSHA256 = previewHash,
                        PreviewUnavailableReason = unavailableReason
                    });
                    if (unexpectedErrors.Length != 0)
                        throw new InvalidOperationException("The Designer reported an unexpected error on the XAML page.");
                    return $"Loaded {testCase} in the owned Designer process {data.ProcessId}.";
                }
            }
            catch (IOException) { /* The design surface can be creating or appending its receipt. */ }
            Thread.Sleep(250);
        }
        throw new TimeoutException($"The private Designer did not produce the expected {testCase} load observation. Last event: {JsonSerializer.Serialize(last)}");
    }

    private static (string? Hash, string? UnavailableReason) KeepVerifiedPreview(DesignerEvent data, string run, string preview)
    {
        if (!string.IsNullOrWhiteSpace(data.CaptureError))
            return (null, data.CaptureError);

        try
        {
            if (data.CaptureSHA256 is null || !TryGetCapture(data.Capture, run, out var capture))
                return (null, "The Designer did not produce a verified image in its private output directory.");

            var bytes = File.ReadAllBytes(capture);
            var hash = Convert.ToHexString(SHA256.HashData(bytes));
            if (!string.Equals(data.CaptureSHA256, hash, StringComparison.Ordinal))
                return (null, "The Designer image no longer matches the verified capture.");

            var temporary = preview + ".tmp";
            File.WriteAllBytes(temporary, bytes);
            File.Move(temporary, preview);
            return (hash, null);
        }
        catch (Exception error) when (error is IOException or UnauthorizedAccessException or ArgumentException)
        {
            return (null, $"The Designer image could not be retained: {error.Message}");
        }
    }

    private static bool TryGetCapture(string? path, string run, out string capture)
    {
        capture = "";
        if (path is null || !Path.IsPathFullyQualified(path)) return false;

        var candidate = Path.GetFullPath(path);
        var name = Path.GetFileNameWithoutExtension(candidate);
        if (!string.Equals(Path.GetDirectoryName(candidate), Path.Combine(run, "tmp"), StringComparison.OrdinalIgnoreCase) ||
            !name.StartsWith("preview-", StringComparison.Ordinal) || !Guid.TryParseExact(name["preview-".Length..], "N", out _) ||
            Path.GetExtension(candidate) != ".png" || !File.Exists(candidate))
            return false;

        var file = new FileInfo(candidate);
        if (file.Length <= 8 || file.Attributes.HasFlag(FileAttributes.ReparsePoint)) return false;
        capture = candidate;
        return true;
    }

    private static bool MatchesExpectedObservation(DesignerEvent data)
    {
        const string title = "Title from d:DataContext";
        var designModel = data.ModelType == "TypedXaml.DesignerSmoke.DesignerSampleModel" && data.ModelTitle == title;
        return data.Case switch
        {
            "Stock" => designModel && data.Text == title,
            "WithData" => data.ModelType == "TypedXaml.DesignerSmoke.DesignerSampleModel" &&
                data.ModelTitle == "Updated by the design model" && data.Text == data.ModelTitle &&
                data.BindingMode == "OneWay" && data.ValidationAccesses == 0,
            "WithoutData" => data.Text == "" && data.ModelType is null && data.ModelTitle is null,
            "Legacy" => designModel && data.Text == "Legacy design label",
            _ => false
        };
    }

    private sealed record DesignerSample(DateTime StartedUtc, DesignerError[] ScopedErrors);

    private static bool IsUnexpected(DesignerError error, int legacyTypeLine) =>
        error.Level == vsBuildErrorLevel.vsBuildErrorLevelHigh && !IsExpectedLegacyTypeError(error, legacyTypeLine);

    // The renderer can load before VS resolves the root assembly in its Error List.
    // Allow up to three extra samples only for that startup failure. A different
    // error, a new error after a clean sample, or an uncleared error still fails.
    private static bool NeedsDesignerSample(List<DesignerSample> samples, int legacyTypeLine)
    {
        if (samples.Count < 2) return true;
        if (samples.Count >= 5) return false;
        var clean = 0;
        foreach (var sample in samples)
        {
            var errors = sample.ScopedErrors.Where(error => IsUnexpected(error, legacyTypeLine)).ToArray();
            if (errors.Length == 0)
                clean++;
            else if (clean != 0 || errors.Any(error => error.Line != 1 || error.Column != 2 ||
                error.Description != "The type 'System.Object' was not found. Verify that you are not missing an assembly reference and that all referenced assemblies have been built."))
                return false;
        }
        return clean < 2;
    }

    private static bool IsExpectedLegacyTypeError(DesignerError error, int legacyTypeLine)
    {
        if (legacyTypeLine <= 0 || error.Line != legacyTypeLine)
            return false;
        return error.Description.Trim().TrimEnd('.') is
            "DataType is only valid in the XAML 2009 namespace" or
            "The attribute 'DataType' from the XAML namespace is not defined" or
            "The property \"DataType\" does not exist in the \"http://schemas.microsoft.com/winfx/2006/xaml\" namespace";
    }


    private static DesignerError[] ReadDesignerErrors(DTE2 ide, Inputs inputs)
    {
        var result = new List<DesignerError>();
        var items = RetryCom(() => ide.ToolWindows.ErrorList.ErrorItems);
        var count = RetryCom(() => items.Count);
        for (var index = 1; index <= count; index++)
        {
            var item = RetryCom(() => items.Item(index));
            var itemFile = RetryCom(() => item.FileName);
            if (MatchesDesignerFile(itemFile, RetryCom(() => item.Project), inputs))
            {
                result.Add(RetryCom(() => new DesignerError(item.FileName, item.Line, item.Column, item.ErrorLevel, item.Description)));
            }
        }
        return result.ToArray();
    }

    private static bool MatchesDesignerFile(string? file, string? project, Inputs inputs)
    {
        if (string.IsNullOrWhiteSpace(file)) return false;
        try
        {
            if (Path.IsPathFullyQualified(file))
                return string.Equals(Path.GetFullPath(file), inputs.Xaml, StringComparison.OrdinalIgnoreCase);

            return string.Equals(project, "DesignerProbe", StringComparison.OrdinalIgnoreCase) &&
                (string.Equals(file, Path.GetFileName(inputs.Xaml), StringComparison.OrdinalIgnoreCase) ||
                 string.Equals(Path.GetFullPath(file, Path.GetDirectoryName(inputs.Solution)!), inputs.Xaml,
                     StringComparison.OrdinalIgnoreCase));
        }
        catch (ArgumentException) { return false; }
    }

    private sealed record DesignerEvent(string Case, string Text, string? ModelType, string? ModelTitle,
        int? ValidationAccesses, string? BindingMode, bool IsLoaded,
        bool IsInDesignMode, int ProcessId, string ProcessName, string? Capture, string? CaptureSHA256, string? CaptureError);

    private sealed record DesignerError(string File, int Line, int Column, vsBuildErrorLevel Level, string Description);
}
