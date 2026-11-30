using System.Collections.Immutable;
using System.Text;
using System.Security.Cryptography;
using System.Xml.Linq;
using Microsoft.CodeAnalysis;
using Microsoft.CodeAnalysis.CSharp;
using Microsoft.CodeAnalysis.Diagnostics;
using Microsoft.CodeAnalysis.Text;
using XamlToCSharpGenerator.Compiler;
using XamlToCSharpGenerator.Build.Tasks;
using XamlToCSharpGenerator.Core.Configuration;
using XamlToCSharpGenerator.Core.Models;
using XamlToCSharpGenerator.Core.Parsing;
using XamlToCSharpGenerator.WPF.Binding;
using XamlToCSharpGenerator.WPF.Diagnostics;
using XamlToCSharpGenerator.WPF.Framework;
using XamlToCSharpGenerator.WPF.Native;

namespace XamlToCSharpGenerator.Native.WPF.Compiler;

internal static class Program
{
    private const string HostErrorCode = "WXSG0306";

    private static int Main(string[] args)
    {
        var manifestPath = "WXSG native compiler";
        NativePreparationTimings? timings = null;
        var succeeded = false;
        try
        {
            if (args.Length == 3 && args[0] == "--map-csharp-lines")
            {
                Encoding.RegisterProvider(CodePagesEncodingProvider.Instance);
                return NativeCSharpLineMapping.Run(args[1], args[2]);
            }
            const string usage = "Pass one native compilation XML manifest, optionally followed by --timings, --sequential-validation and --candidate <absoluteDirectory>.";
            if (args.Length == 0 || args[0].StartsWith("--", StringComparison.Ordinal))
                throw new ArgumentException(usage);
            manifestPath = Path.GetFullPath(args[0]);
            var includeTimings = false;
            var sequentialValidation = false;
            string? candidateOutputDirectory = null;
            for (var index = 1; index < args.Length; index++)
            {
                switch (args[index])
                {
                    case "--timings" when !includeTimings:
                        includeTimings = true;
                        break;
                    case "--sequential-validation" when !sequentialValidation:
                        sequentialValidation = true;
                        break;
                    case "--candidate" when candidateOutputDirectory is null:
                        if (++index == args.Length || !Path.IsPathFullyQualified(args[index]))
                            throw new ArgumentException("--candidate requires an absolute output directory.");
                        candidateOutputDirectory = args[index];
                        break;
                    default:
                        throw new ArgumentException(usage);
                }
            }
            Encoding.RegisterProvider(CodePagesEncodingProvider.Instance);
            using var cancellation = new CancellationTokenSource();
            var publicationGate = new object();
            ConsoleCancelEventHandler cancel = (_, e) =>
            {
                lock (publicationGate) { e.Cancel = true; cancellation.Cancel(); }
            };
            Console.CancelKeyPress += cancel;
            try
            {
                if (includeTimings) timings = new NativePreparationTimings();
                succeeded = Run(manifestPath, cancellation.Token, timings, candidateOutputDirectory, publicationGate, !sequentialValidation);
                return succeeded ? 0 : 1;
            }
            finally { Console.CancelKeyPress -= cancel; }
        }
        catch (Exception exception)
        {
            Write(manifestPath, 1, 1, "error", HostErrorCode, exception.Message);
            return 1;
        }
        finally
        {
            timings?.TryWrite(succeeded);
        }
    }

    private static bool Run(string manifestPath, CancellationToken cancellationToken, NativePreparationTimings? timings,
        string? candidateOutputDirectory = null, object? publicationGate = null, bool useBatchedValidation = true)
    {
        timings?.BeginPhase("read-manifest");
        var manifest = CompilationManifest.Read(manifestPath);
        if (Report(manifest.Arguments.Errors, manifestPath)) return false;
        if (candidateOutputDirectory is not null)
            return Prepare(manifest, manifestPath, cancellationToken, timings, candidateOutputDirectory, useBatchedValidation);

        timings?.BeginPhase("prepare-publication");
        var publication = new NativeCliPublication(manifestPath, manifest);
        try
        {
            if (!Prepare(manifest, manifestPath, cancellationToken, timings, publication.CandidateDirectory, useBatchedValidation)) return false;
            timings?.BeginPhase("commit-publication");
            publication.Publish(cancellationToken, publicationGate ?? new object());
            return true;
        }
        finally
        {
            publication.Dispose();
            if (publication.CleanupFailure is { } error)
                Write(manifestPath, 1, 1, "warning", HostErrorCode, "Native private staging cleanup: " + error.Message);
        }
    }

    private static bool Prepare(CompilationManifest manifest, string manifestPath, CancellationToken cancellationToken,
        NativePreparationTimings? timings, string candidateOutputDirectory, bool useBatchedValidation)
    {
        var failed = false;
        var stagingRoot = Path.GetFullPath(Path.Combine(manifest.IntermediateDirectory, "wxsg", "native-staging"))
            .TrimEnd(Path.DirectorySeparatorChar, Path.AltDirectorySeparatorChar) + Path.DirectorySeparatorChar;
        var outputRoot = Path.GetFullPath(candidateOutputDirectory)
            .TrimEnd(Path.DirectorySeparatorChar, Path.AltDirectorySeparatorChar);
        if (!outputRoot.StartsWith(stagingRoot, StringComparison.OrdinalIgnoreCase))
            throw new InvalidDataException("Native candidate output must be beneath the intermediate wxsg/native-staging directory.");
        var candidateStorage = new NativePublicationStore(manifest.IntermediateDirectory);
        candidateStorage.CheckPrivatePath(outputRoot);
        timings?.SetManifest(manifest);
        timings?.BeginPhase("read-analyzer-config");
        var optionsProvider = new ProjectAnalyzerConfigOptionsProvider(manifest);
        if (Report(optionsProvider.Diagnostics, manifestPath)) return false;
        var additionalFiles = manifest.AdditionalFiles.DistinctBy(item => item.Path, StringComparer.OrdinalIgnoreCase)
            .Select(item => (AdditionalText)new ProjectAdditionalText(item.Path)).ToImmutableArray();
        timings?.BeginPhase("parse-csharp");
        var trees = NativeCSharpSourceParser.Parse(manifest.Sources.Select(item => item.Path),
            path => ReadSource(path, manifest), manifest.Arguments.ParseOptions,
            Math.Min(4, Environment.ProcessorCount), cancellationToken);
        timings?.BeginPhase("register-references-and-compilation");
        var references = manifest.References.Select(item => MetadataReference.CreateFromFile(item.Path,
            MetadataReferenceProperties.Assembly.WithAliases(item.Get("Aliases").Split([',', ';'], StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries).ToImmutableArray())
                .WithEmbedInteropTypes(ParseBoolean(item.Get("EmbedInteropTypes"), "EmbedInteropTypes")))).ToImmutableArray();
        Compilation compilation = CSharpCompilation.Create(manifest.AssemblyName, trees, references, manifest.Arguments.CompilationOptions.WithSyntaxTreeOptionsProvider(optionsProvider.SyntaxTreeOptions));
        timings?.BeginPhase("read-pre-generation-options");
        var reportedConfigurationIssues = new HashSet<XamlSourceGenConfigurationIssue>();
        var generatorOptions = XamlSourceGeneratorCompilerHost.GetGeneratorOptions(compilation, optionsProvider, additionalFiles,
            out var configurationIssues, cancellationToken);
        if (ReportConfigurationIssues(configurationIssues, reportedConfigurationIssues, manifestPath)) return false;
        timings?.BeginPhase("parse-xaml-and-augment-compilation");
        var inputs = manifest.Pages.Select(page => (Page: page, Input: new XamlFileInput(page.Path, page.Get("TargetPath"),
            page.Get("SourceItemGroup"), File.ReadAllText(page.Path)))).ToArray();
        var profile = WpfFrameworkProfile.Instance;
        var parserSettings = profile.BuildParserSettings(compilation, generatorOptions);
        var parser = new SimpleXamlDocumentParser(parserSettings.GlobalXmlnsPrefixes, parserSettings.AllowImplicitDefaultXmlns,
            parserSettings.ImplicitDefaultXmlns, profile.CreateNativeDocumentEnrichers());
        // Canonical augmentation supplies real XAML-declared root bases before peer generators.
        // Real preparation below owns parse errors, including prefixes a peer may introduce.
        // Context-only native pages supply their XAML-declared base types, but
        // only selected inputs below are lowered, validated, or published.
        var documents = manifest.ContextPages.Concat(manifest.Pages)
            .DistinctBy(page => page.Path, StringComparer.OrdinalIgnoreCase)
            .Select(page => parser.Parse(new XamlFileInput(page.Path, page.Get("TargetPath"),
                page.Get("SourceItemGroup"), File.ReadAllText(page.Path))).Document)
            .OfType<XamlDocumentModel>().ToImmutableArray();
        compilation = profile.PrepareCompilation(compilation, documents, cancellationToken);

        timings?.BeginPhase("discover-peer-generators");
        var loader = new PeerAnalyzerAssemblyLoader();
        foreach (var analyzer in manifest.Analyzers) loader.AddDependencyLocation(analyzer.Path);
        var generators = ImmutableArray.CreateBuilder<ISourceGenerator>();
        var seen = new HashSet<Type>();
        foreach (var item in manifest.Analyzers.DistinctBy(item => item.Path, StringComparer.OrdinalIgnoreCase))
        {
            cancellationToken.ThrowIfCancellationRequested();
            var reference = new AnalyzerFileReference(item.Path, loader);
            reference.AnalyzerLoadFailed += (_, failure) =>
            {
                if (failure.ErrorCode == AnalyzerLoadFailureEventArgs.FailureErrorCode.NoAnalyzers) return;
                Write(item.Path, 1, 1, "error", HostErrorCode, "Cannot load peer generator: " + failure.Message);
                failed = true;
            };
            foreach (var generator in reference.GetGenerators(LanguageNames.CSharp))
            {
                var type = generator.GetGeneratorType();
                if (type.FullName == "XamlToCSharpGenerator.Generator.WPF.WpfXamlSourceGenerator" &&
                    type.Assembly.GetName().Name == "XamlToCSharpGenerator.Generator.WPF") continue;
                if (seen.Add(type)) generators.Add(generator);
            }
        }
        if (failed) return false;
        timings?.BeginPhase("run-peer-generators");
        if (generators.Count != 0)
        {
            GeneratorDriver driver = CSharpGeneratorDriver.Create(generators, additionalFiles,
                manifest.Arguments.ParseOptions, optionsProvider);
            driver = driver.RunGeneratorsAndUpdateCompilation(compilation, out var updated, out var diagnostics, cancellationToken);
            timings?.SetGeneratorTimings(driver.GetTimingInfo());
            failed |= Report(CompilationWithAnalyzers.GetEffectiveDiagnostics(diagnostics, updated), manifestPath);
            foreach (var result in driver.GetRunResult().Results)
            {
                if (result.Exception is null) continue;
                Write(manifestPath, 1, 1, "error", HostErrorCode,
                    "Peer generator " + result.Generator.GetGeneratorType().FullName + " failed: " + result.Exception.Message);
                failed = true;
            }
            if (failed) return false;
            compilation = updated;
        }
        timings?.BeginPhase("read-post-generation-options");
        generatorOptions = XamlSourceGeneratorCompilerHost.GetGeneratorOptions(compilation, optionsProvider, additionalFiles,
            out configurationIssues, cancellationToken);
        if (ReportConfigurationIssues(configurationIssues, reportedConfigurationIssues, manifestPath)) return false;
        var validateBindings = optionsProvider.GlobalOptions.TryGetValue("build_property.WpfXsgValidateBindings", out var validationText) &&
            bool.TryParse(validationText, out var validationEnabled) && validationEnabled;
        SimpleXamlDocumentParser? validationParser = null;
        if (validateBindings)
        {
            var postGenerationSettings = profile.BuildParserSettings(compilation, generatorOptions);
            validationParser = new SimpleXamlDocumentParser(postGenerationSettings.GlobalXmlnsPrefixes,
                postGenerationSettings.AllowImplicitDefaultXmlns, postGenerationSettings.ImplicitDefaultXmlns,
                profile.CreateNativeDocumentEnrichers());
        }
        timings?.BeginPhase("prepare-and-validate-bindings");
        var preparations = new List<(ManifestItem Page, WpfNativeBindingCompilation Result, bool NamespaceOnly)>();
        var compiler = new WpfNativeBindingCompiler(useBatchedValidation);
        foreach (var input in inputs)
        {
            cancellationToken.ThrowIfCancellationRequested();
            var namespaceOnly = ParseBoolean(input.Page.Get("NamespaceOnly"), "NamespaceOnly");
            WpfNativeBindingCompilation result;
            using (timings?.MeasureBindingStep("native-preparation"))
                result = namespaceOnly
                    ? compiler.PrepareResourceDictionary(input.Input, compilation, generatorOptions, cancellationToken)
                    : compiler.Prepare(input.Input, compilation, generatorOptions, cancellationToken);
            foreach (var diagnostic in result.Diagnostics)
            {
                var error = diagnostic.IsError || WpfDiagnosticCatalog.GetDescriptor(diagnostic.Id)?.DefaultSeverity == DiagnosticSeverity.Error;
                Write(diagnostic.FilePath, diagnostic.Line, diagnostic.Column, error ? "error" : "warning", diagnostic.Id, diagnostic.Message);
            }
            if (result.Success && validationParser is not null)
            {
                XamlDocumentModel? validationDocument;
                using (timings?.MeasureBindingStep("parse-validation-xaml"))
                    validationDocument = validationParser.Parse(input.Input).Document;
                if (validationDocument is { IsValid: true })
                {
                    ImmutableArray<DiagnosticInfo> validationDiagnostics;
                    using (timings?.MeasureBindingStep("validate-ordinary-paths"))
                        validationDiagnostics = namespaceOnly
                            ? WpfSemanticBinder.ValidateResourceDictionaryBindingPaths(validationDocument, compilation, cancellationToken)
                            : WpfSemanticBinder.ValidateNativeBindingPaths(validationDocument, compilation, cancellationToken);
                    foreach (var diagnostic in validationDiagnostics)
                    {
                        var error = diagnostic.IsError || WpfDiagnosticCatalog.GetDescriptor(diagnostic.Id)?.DefaultSeverity == DiagnosticSeverity.Error;
                        Write(diagnostic.FilePath, diagnostic.Line, diagnostic.Column, error ? "error" : "warning", diagnostic.Id, diagnostic.Message);
                        failed |= error;
                    }
                }
            }
            failed |= !result.Success;
            preparations.Add((input.Page, result, namespaceOnly));
        }
        if (failed) return false;

        timings?.BeginPhase("publish-outputs");
        // Write only private candidate outputs after all pages passed. Peer-generated
        // trees remain in-memory; normal temporary/final Csc still owns their output.
        var outputManifestPath = Confined(outputRoot, "outputs.xml");
        var output = new XElement("NativeOutputs");
        var files = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
        foreach (var (page, result, namespaceOnly) in preparations)
        {
            var physicalTarget = page.Get("PhysicalTargetPath");
            if (physicalTarget.Length == 0) physicalTarget = page.Get("TargetPath");
            // WPF flattens out-of-project generated filenames. A distinct storage
            // basename prevents A/View.xaml and B/View.xaml from overwriting each other;
            // Link/LogicalName still supply the authored native resource identity.
            var storageId = Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(
                page.Get("TargetPath") + "|" + result.HintName))).Substring(0, 24);
            var preparedPath = Confined(outputRoot, Path.Combine("prepared", "view_" + storageId + ".xaml"));
            if (!files.TryAdd(preparedPath, result.PreparedXaml)) throw new InvalidDataException("Duplicate native page output: " + physicalTarget);
            output.Add(new XElement("Page", new XAttribute("OriginalPath", page.Path), new XAttribute("Path", preparedPath),
                new XAttribute("TargetPath", page.Get("TargetPath")), new XAttribute("PhysicalTargetPath", physicalTarget),
                new XAttribute("SourceItemGroup", page.Get("SourceItemGroup")),
                new XAttribute("NamespaceOnly", namespaceOnly ? "true" : "false"),
                new XAttribute("SourceMap", result.SourceMap),
                new XAttribute("CSharpEventProof", namespaceOnly ? "" : NativeCSharpEventProof.Create(
                    compilation,
                    (string?)XDocument.Parse(result.PreparedXaml).Root?.Attribute(
                        XName.Get("Class", "http://schemas.microsoft.com/winfx/2006/xaml")) ?? "",
                    optionsProvider.GlobalOptions.TryGetValue("build_property.RootNamespace", out var rootNamespace)
                        ? rootNamespace : manifest.AssemblyName,
                    cancellationToken, result.EventReceivers))));
            if (result.GeneratedSource.Length == 0) continue;
            var sourcePath = Confined(outputRoot, Path.Combine("bindings", Relative(result.HintName)));
            if (!files.TryAdd(sourcePath, result.GeneratedSource)) throw new InvalidDataException("Duplicate binding source output: " + result.HintName);
            output.Add(new XElement("Source", new XAttribute("Path", sourcePath)));
        }
        foreach (var path in files.Keys) output.Add(new XElement("File", new XAttribute("Path", path)));
        output.Add(new XElement("File", new XAttribute("Path", outputManifestPath)));
        // Reject every pre-existing redirect before writing any candidate file.
        foreach (var path in files.Keys.Append(outputManifestPath)) candidateStorage.CheckPrivatePath(path);
        foreach (var file in files) { cancellationToken.ThrowIfCancellationRequested(); WriteIfChanged(file.Key, file.Value); }
        cancellationToken.ThrowIfCancellationRequested();
        WriteIfChanged(outputManifestPath, new XDocument(output).ToString(SaveOptions.DisableFormatting));
        return true;
    }

    private static SourceText ReadSource(string path, CompilationManifest manifest)
    {
        using var stream = File.OpenRead(path);
        return SourceText.From(stream, manifest.Arguments.Encoding, manifest.Arguments.ChecksumAlgorithm, throwIfBinaryDetected: true);
    }

    private static bool ParseBoolean(string value, string name) => value.Length == 0 ? false :
        bool.TryParse(value, out var parsed) ? parsed : throw new InvalidDataException("Invalid " + name + ": " + value);

    private static bool ReportConfigurationIssues(ImmutableArray<XamlSourceGenConfigurationIssue> issues,
        HashSet<XamlSourceGenConfigurationIssue> reported, string manifestPath)
    {
        var failed = false;
        foreach (var issue in issues)
        {
            failed |= issue.Severity == XamlSourceGenConfigurationIssueSeverity.Error;
            if (!reported.Add(issue)) continue;
            var severity = issue.Severity switch
            {
                XamlSourceGenConfigurationIssueSeverity.Error => "error",
                XamlSourceGenConfigurationIssueSeverity.Warning => "warning",
                _ => "info"
            };
            var sourceName = string.IsNullOrWhiteSpace(issue.SourceName) ? "Configuration" : issue.SourceName;
            Write(manifestPath, 1, 1, severity, issue.Code, "[" + sourceName + "] " + issue.Message);
        }
        return failed;
    }

    private static bool Report(IEnumerable<Diagnostic> diagnostics, string fallbackPath)
    {
        var failed = false;
        foreach (var diagnostic in diagnostics)
        {
            if (diagnostic.IsSuppressed || diagnostic.Severity is DiagnosticSeverity.Hidden or DiagnosticSeverity.Info) continue;
            var span = diagnostic.Location.GetMappedLineSpan();
            Write(span.IsValid && span.Path.Length != 0 ? span.Path : fallbackPath,
                span.IsValid ? span.StartLinePosition.Line + 1 : 1, span.IsValid ? span.StartLinePosition.Character + 1 : 1,
                diagnostic.Severity == DiagnosticSeverity.Error ? "error" : "warning", diagnostic.Id, diagnostic.GetMessage());
            failed |= diagnostic.Severity == DiagnosticSeverity.Error;
        }
        return failed;
    }

    private static void Write(string path, int line, int column, string severity, string code, string message) =>
        Console.Error.WriteLine(path + "(" + Math.Max(1, line) + "," + Math.Max(1, column) + "): " + severity + " " + code + ": " +
            message.Replace('\r', ' ').Replace('\n', ' '));

    private static string Relative(string path)
    {
        var normalized = path.Replace('\\', '/');
        if (normalized.Length == 0 || Path.IsPathRooted(path) || normalized.Split('/').Any(segment => segment is "" or "." or ".."))
            throw new InvalidDataException("Native output path must be a project-relative path: " + path);
        return normalized.Replace('/', Path.DirectorySeparatorChar);
    }

    private static string Confined(string root, string relative)
    {
        var prefix = root.TrimEnd(Path.DirectorySeparatorChar) + Path.DirectorySeparatorChar;
        var path = Path.GetFullPath(Path.Combine(root, relative));
        if (!path.StartsWith(prefix, StringComparison.OrdinalIgnoreCase)) throw new InvalidDataException("Native output escaped its owned directory.");
        return path;
    }

    private static void WriteIfChanged(string path, string content)
    {
        if (File.Exists(path) && File.ReadAllText(path) == content) return;
        Directory.CreateDirectory(Path.GetDirectoryName(path)!);
        File.WriteAllText(path, content, new UTF8Encoding(false));
    }
}
