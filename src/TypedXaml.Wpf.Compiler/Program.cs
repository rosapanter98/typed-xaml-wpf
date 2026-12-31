using System.Collections.Immutable;
using System.Text;
using System.Security.Cryptography;
using System.Xml.Linq;
using Microsoft.CodeAnalysis;
using Microsoft.CodeAnalysis.CSharp;
using Microsoft.CodeAnalysis.Diagnostics;
using Microsoft.CodeAnalysis.Text;
using XamlToCSharpGenerator.Compiler;
using TypedXaml.Wpf.Build.Tasks;
using XamlToCSharpGenerator.Core.Configuration;
using XamlToCSharpGenerator.Core.Models;
using XamlToCSharpGenerator.Core.Parsing;
using XamlToCSharpGenerator.Framework.Abstractions;
using TypedXaml.Wpf.Core.Binding;
using TypedXaml.Wpf.Core.Diagnostics;
using TypedXaml.Wpf.Core.Framework;
using TypedXaml.Wpf.Core.Native;

namespace TypedXaml.Wpf.Compiler;

internal static class Program
{
    private const string HostErrorCode = "TX0306";

    private static int Main(string[] args) =>
        args is ["--worker"] ? RunWorker() : Run(args, worker: null);

    // The owning build node supplies one preparation at a time over inherited handles.
    // Each request gets its own manifest, cancellation registration and peer loader.
    private static int RunWorker()
    {
        var utf8 = new UTF8Encoding(false, true);
        Console.InputEncoding = Console.OutputEncoding = utf8;
        var requests = Console.In;
        var sourceCache = new NativeCSharpSourceParser.WorkerCache();
        Console.SetIn(TextReader.Null);
        var stdout = Console.Out;
        var stderr = Console.Error;
        var workingDirectory = Environment.CurrentDirectory;
        var environment = Environment.GetEnvironmentVariables();
        try
        {
            while (requests.ReadLine() is { } request)
            {
                if (request.Split(' ') is not [var nonce, var input, var output, var signal] ||
                    nonce.Length != 32 || !Guid.TryParseExact(nonce, "N", out _)) return 1;
                var manifest = Decode(input);
                if (!Path.IsPathFullyQualified(manifest)) return 1;
                var status = Run([manifest, "--candidate", Decode(output), "--reuse-pages", "--cancel-event", Decode(signal)],
                    worker: sourceCache);

                // Collectible peer contexts do not isolate process-wide changes.
                // Restore the inherited state before acknowledging this request.
                if (!ReferenceEquals(Console.Out, stdout)) Console.SetOut(stdout);
                if (!ReferenceEquals(Console.Error, stderr)) Console.SetError(stderr);
                if (Environment.CurrentDirectory != workingDirectory) Environment.CurrentDirectory = workingDirectory;
                var current = Environment.GetEnvironmentVariables();
                foreach (string key in current.Keys)
                    if (!environment.Contains(key)) Environment.SetEnvironmentVariable(key, null);
                foreach (string key in environment.Keys)
                    if (!Equals(current[key], environment[key])) Environment.SetEnvironmentVariable(key, (string?)environment[key]);

                // A peer may have left a partial line. End both streams independently
                // so the build node drains diagnostics before publishing the candidate.
                End(stdout);
                End(stderr);
                if (status != 0) return status;

                void End(TextWriter writer)
                {
                    writer.Flush();
                    writer.WriteLine();
                    writer.WriteLine($"TXEND {nonce} {status}");
                    writer.Flush();
                }
            }
            return 0;
        }
        catch (Exception error) when (error is IOException or FormatException or ArgumentException)
        {
            // A broken pipe or malformed frame cannot be resynchronized.
            return 1;
        }

        string Decode(string value) => utf8.GetString(Convert.FromBase64String(value));
    }

    private static int Run(string[] args, NativeCSharpSourceParser.WorkerCache? worker)
    {
        if (worker is null)
            Console.OutputEncoding = new UTF8Encoding(encoderShouldEmitUTF8Identifier: false);
        var manifestPath = "WXSG native compiler";
        NativePreparationTimings? timings = null;
        FileStream? standaloneLease = null;
        var succeeded = false;
        try
        {
            if (args.Length != 0 && args[0] == "--map-csharp-lines")
            {
                if (args.Length != 3)
                    throw new ArgumentException("--map-csharp-lines requires an input and output path.");
                manifestPath = Path.GetFullPath(args[1]);
                Encoding.RegisterProvider(CodePagesEncodingProvider.Instance);
                return NativeCSharpLineMapping.Run(manifestPath, Path.GetFullPath(args[2]));
            }
            const string usage = "Pass one native compilation XML manifest, optionally followed by --timings, --sequential-validation and --candidate <absoluteDirectory>.";
            if (args.Length == 0 || args[0].StartsWith("--", StringComparison.Ordinal))
                throw new ArgumentException(usage);
            manifestPath = Path.GetFullPath(args[0]);
            var includeTimings = false;
            var sequentialValidation = false;
            var reusePages = false;
            string? candidateOutputDirectory = null;
            string? cancellationEventName = null;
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
                    case "--reuse-pages" when !reusePages:
                        reusePages = true;
                        break;
                    case "--cancel-event" when cancellationEventName is null:
                        if (++index == args.Length)
                            throw new ArgumentException("--cancel-event requires a Native preparation event name.");
                        cancellationEventName = args[index];
                        break;
                    default:
                        throw new ArgumentException(usage);
                }
            }
            Encoding.RegisterProvider(CodePagesEncodingProvider.Instance);
            if (reusePages && candidateOutputDirectory is null)
                throw new ArgumentException("--reuse-pages requires a Native build task candidate.");
            using var cancellation = new CancellationTokenSource();
            using var cancellationSignal = OpenCancellationSignal(cancellationEventName, candidateOutputDirectory);
            var publicationGate = new object();
            var finished = false;
            RegisteredWaitHandle? cancellationWait = null;
            ConsoleCancelEventHandler cancel = (_, e) =>
            {
                e.Cancel = true;
                RequestCancellation();
            };
            Console.CancelKeyPress += cancel;
            try
            {
                if (cancellationSignal is not null)
                {
                    if (cancellationSignal.WaitOne(0)) RequestCancellation();
                    else cancellationWait = ThreadPool.RegisterWaitForSingleObject(cancellationSignal,
                        (_, _) => RequestCancellation(), null, Timeout.Infinite, executeOnlyOnce: true);
                }
                if (includeTimings) timings = new NativePreparationTimings();
                cancellation.Token.ThrowIfCancellationRequested();
                timings?.BeginPhase("read-manifest");
                var manifest = CompilationManifest.Read(manifestPath, reusePages);
                if (Report(manifest.Arguments.Errors, manifestPath)) return 1;
                cancellation.Token.ThrowIfCancellationRequested();

                // A candidate request already has its caller's lease. A standalone
                // publisher must hold its own through staging cleanup and timings.
                if (candidateOutputDirectory is not null)
                {
                    succeeded = Prepare(manifest, manifestPath, cancellation.Token, timings, candidateOutputDirectory, !sequentialValidation, worker);
                }
                else
                {
                    timings?.BeginPhase("prepare-publication");
                    var request = NativeCliPublication.ReadRequest(manifestPath, manifest);
                    cancellation.Token.ThrowIfCancellationRequested();
                    standaloneLease = NativePublicationStore.OpenBuildLease(manifest.IntermediateDirectory, sharedRead: true);
                    var publication = new NativeCliPublication(request, manifest);
                    succeeded = Publish(publication, manifest, manifestPath, cancellation.Token, timings, publicationGate, !sequentialValidation);
                }
                return succeeded ? 0 : 1;
            }
            finally
            {
                lock (publicationGate) finished = true;
                cancellationWait?.Unregister(null);
                Console.CancelKeyPress -= cancel;
            }

            void RequestCancellation()
            {
                lock (publicationGate)
                {
                    if (finished || cancellation.IsCancellationRequested) return;
                    try { cancellation.Cancel(); }
                    catch (AggregateException error)
                    {
                        Write(manifestPath, 1, 1, "warning", HostErrorCode,
                            "A Native cancellation callback failed: " + error.GetBaseException().Message);
                    }
                }
            }
        }
        catch (NativeBuildLeaseContentionException exception)
        {
            Write(manifestPath, 1, 1, "error", NativePublicationStore.BuildLeaseDiagnosticCode, exception.Message);
            return 1;
        }
        catch (NativeInputChangedException exception)
        {
            Write(exception.InputPath, 1, 1, "error", HostErrorCode, exception.Message);
            return 1;
        }
        catch (OperationCanceledException exception)
        {
            Write(manifestPath, 1, 1, "error", HostErrorCode, exception.Message);
            return 1;
        }
        catch (Exception exception)
        {
            Write(manifestPath, 1, 1, "error", HostErrorCode, exception.ToString());
            return 1;
        }
        finally
        {
            using (standaloneLease)
                timings?.TryWrite(succeeded);
        }
    }

    private static (string Hint, string Source)[] ReadKeyDeclarations(IEnumerable<XamlDocumentModel> documents,
        CancellationToken cancellationToken)
    {
        var declarations = new List<(string Hint, string Source)>();
        foreach (var document in documents)
        {
            var source = WpfNativeResourceKeyClass.GetDeclarations(document, cancellationToken);
            if (source.Length != 0) declarations.Add((WpfNativeResourceKeyClass.HintName(document), source));
        }
        return declarations.OrderBy(key => key.Hint, StringComparer.Ordinal).ToArray();
    }

    private static bool SameNamespaces(XamlFrameworkParserSettings left, XamlFrameworkParserSettings right) =>
        left.ImplicitDefaultXmlns == right.ImplicitDefaultXmlns && left.AllowImplicitDefaultXmlns == right.AllowImplicitDefaultXmlns &&
        left.GlobalXmlnsPrefixes.Count == right.GlobalXmlnsPrefixes.Count && left.GlobalXmlnsPrefixes.All(pair =>
            right.GlobalXmlnsPrefixes.TryGetValue(pair.Key, out var uri) && pair.Value == uri);

    private static EventWaitHandle? OpenCancellationSignal(string? name, string? candidate)
    {
        const string prefix = @"Local\TypedXaml.NativeCancel.";
        if (name is null) return null;
        if (candidate is null || !name.StartsWith(prefix, StringComparison.Ordinal) ||
            !Guid.TryParseExact(name.AsSpan(prefix.Length), "N", out _))
            throw new ArgumentException("--cancel-event is only supported for Native preparation with a valid local event name.");
        if (!OperatingSystem.IsWindows())
            throw new PlatformNotSupportedException("Native preparation cancellation events require Windows.");
        return EventWaitHandle.OpenExisting(name);
    }

    private static bool Publish(NativeCliPublication publication, CompilationManifest manifest, string manifestPath,
        CancellationToken cancellationToken, NativePreparationTimings? timings, object publicationGate, bool useBatchedValidation)
    {
        try
        {
            if (!Prepare(manifest, manifestPath, cancellationToken, timings, publication.CandidateDirectory, useBatchedValidation, worker: null)) return false;
            timings?.BeginPhase("commit-publication");
            publication.Publish(cancellationToken, publicationGate);
            return true;
        }
        finally
        {
            publication.Dispose();
            if (publication.CleanupFailure is { } error)
                Write(manifestPath, 1, 1, "warning", HostErrorCode, "Native private staging cleanup: " + error.Message);
        }
    }

    private static string ComputeXamlCacheKey(string sharedInputs, XamlFrameworkParserSettings settings,
        bool implicitProjectNamespaces)
    {
        using var hash = IncrementalHash.CreateHash(HashAlgorithmName.SHA256);
        void Append(string? text)
        {
            var bytes = Encoding.UTF8.GetBytes(text ?? "");
            hash.AppendData(bytes);
            hash.AppendData([0]);
        }

        // The task already hashed the project settings, sources and reference contents.
        Append(sharedInputs);
        Append(implicitProjectNamespaces ? "1" : "0");
        Append(settings.AllowImplicitDefaultXmlns ? "1" : "0");
        Append(settings.ImplicitDefaultXmlns);
        foreach (var pair in settings.GlobalXmlnsPrefixes.OrderBy(p => p.Key, StringComparer.Ordinal))
        {
            Append(pair.Key);
            Append(pair.Value);
        }
        return Convert.ToHexString(hash.GetHashAndReset());
    }

    private static ImmutableArray<XamlDocumentModel> ParseContext((ManifestItem Page, XamlFileInput Input)[] inputs,
        SimpleXamlDocumentParser parser, NativeCSharpSourceParser.WorkerCache? worker, string? cacheKey,
        CancellationToken cancellationToken)
    {
        var results = new NativePageBatch<XamlDocumentModel?>(inputs.Length,
            index =>
            {
                var (page, input) = inputs[index];
                if (worker is not null && cacheKey is not null &&
                    worker.TryGetCachedXaml(cacheKey, page.Path, page.SnapshotHash, input.TargetPath, input.SourceItemGroup, out var cached))
                    return cached;
                return parser.Parse(input).Document;
            }, cancellationToken);
        var parsed = ImmutableArray.CreateBuilder<XamlDocumentModel>(inputs.Length);
        var cacheEntries = worker is not null && cacheKey is not null
            ? new (string Path, string Hash, string TargetPath, string SourceItemGroup, XamlDocumentModel? Document)[inputs.Length]
            : null;
        for (var index = 0; index < inputs.Length; index++)
        {
            cancellationToken.ThrowIfCancellationRequested();
            var document = results.GetResult(index);
            if (cacheEntries is not null)
            {
                var (page, input) = inputs[index];
                cacheEntries[index] = (page.Path, page.SnapshotHash, input.TargetPath, input.SourceItemGroup, document);
            }
            if (document is null) continue;
            parsed.Add(document);
        }
        if (worker is not null && cacheKey is not null && cacheEntries is not null)
            worker.SaveXamlCache(cacheKey, cacheEntries);
        return parsed.ToImmutable();
    }

    private static bool Prepare(CompilationManifest manifest, string manifestPath, CancellationToken cancellationToken,
        NativePreparationTimings? timings, string candidateOutputDirectory, bool useBatchedValidation, NativeCSharpSourceParser.WorkerCache? worker)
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
        timings?.BeginPhase("read-configuration-and-csharp-inputs");
        // Selected XAML is also an AdditionalFile for peer generators. Share the
        // verified text within this preparation only, keeping each item's metadata.
        var pageText = new Dictionary<(string Path, string SnapshotHash), string>();
        (ManifestItem Item, string Text) ReadAdditionalFile(ManifestItem item)
        {
            cancellationToken.ThrowIfCancellationRequested();
            return (item, item.ReadInputText());
        }

        // These inputs are independent until compilation creation. The worker only reads
        // manifest snapshots and owns its source map. Keep configuration diagnostics first.
        using var inputCancellation = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
        var csharp = Environment.ProcessorCount > 1
            ? Task.Run(() => ReadCSharpInputs(manifest, worker, inputCancellation.Token), inputCancellation.Token)
            : null;
        ProjectAnalyzerConfigOptionsProvider optionsProvider;
        ImmutableArray<AdditionalText> additionalFiles;
        var configurationRead = false;
        try
        {
            optionsProvider = new ProjectAnalyzerConfigOptionsProvider(manifest, worker);
            if (Report(optionsProvider.Diagnostics, manifestPath)) return false;
            // Parallelize snapshot verification on large projects. Fold in manifest
            // order so generator input order and the first read error stay deterministic.
            var items = manifest.AdditionalFiles.DistinctBy(item => item.Path, StringComparer.OrdinalIgnoreCase).ToArray();
            var additional = ImmutableArray.CreateBuilder<AdditionalText>(items.Length);
            foreach (var (item, text) in NativeFileBatch.Process(items, ReadAdditionalFile))
            {
                if (item.SnapshotHash.Length != 0) pageText.Add((item.Path, item.SnapshotHash), text);
                additional.Add(new ProjectAdditionalText(item.Path, text));
            }
            additionalFiles = additional.MoveToImmutable();
            configurationRead = true;
        }
        finally
        {
            if (!configurationRead && csharp is not null)
            {
                inputCancellation.Cancel();
                // Join speculative reads without replacing the original configuration failure.
                ((Task)csharp).ConfigureAwait(ConfigureAwaitOptions.SuppressThrowing).GetAwaiter().GetResult();
            }
        }

        var (trees, references) = csharp is null
            ? ReadCSharpInputs(manifest, worker, cancellationToken)
            : csharp.GetAwaiter().GetResult();
        timings?.BeginPhase("create-compilation");
        Compilation compilation = CSharpCompilation.Create(manifest.AssemblyName, trees, references, manifest.Arguments.CompilationOptions.WithSyntaxTreeOptionsProvider(optionsProvider.SyntaxTreeOptions));
        timings?.BeginPhase("read-pre-generation-options");
        var reportedConfigurationIssues = new HashSet<XamlSourceGenConfigurationIssue>();
        var profile = WpfFrameworkProfile.Instance;
        // Roslyn binds references lazily. Populate the profile's per-compilation prefix
        // cache while configuration reads assembly metadata from the same snapshot.
        var initialCompilation = compilation;
        Task? prefixes = Environment.ProcessorCount > 1
            ? Task.Run(() => WpfFrameworkProfile.GetAssemblyPrefixes(initialCompilation), cancellationToken)
            : null;
        GeneratorOptions generatorOptions;
        ImmutableArray<XamlSourceGenConfigurationIssue> configurationIssues;
        try
        {
            generatorOptions = XamlSourceGeneratorCompilerHost.GetGeneratorOptions(compilation, optionsProvider, additionalFiles,
                profile, out configurationIssues, cancellationToken);
            if (ReportConfigurationIssues(configurationIssues, reportedConfigurationIssues, manifestPath)) return false;
        }
        finally
        {
            // Preserve configuration errors. BuildParserSettings observes any cached
            // prefix failure at the same point as the serial path.
            prefixes?.ConfigureAwait(ConfigureAwaitOptions.SuppressThrowing).GetAwaiter().GetResult();
        }
        timings?.BeginPhase("read-xaml-inputs");
        // The context and selected items can carry different metadata for the same file.
        // Parse each item in its own role against the same snapshot of the authored text.
        var replayHashes = new Dictionary<string, string>(StringComparer.Ordinal);
        XamlFileInput ReadPage(ManifestItem page, bool selected)
        {
            cancellationToken.ThrowIfCancellationRequested();
            var key = (page.Path, page.SnapshotHash);
            if (!pageText.TryGetValue(key, out var text))
            {
                if (selected && manifest.Pages.Length > 1 && page.SnapshotHash.Length == 0)
                {
                    // Standalone replay has no MSBuild snapshot. Hash the same bytes we parse.
                    var bytes = NativeInputFile.ReadAllBytes(page.Path);
                    replayHashes[page.Path] = Convert.ToHexString(SHA256.HashData(bytes));
                    text = NativeInputFile.ReadText(new MemoryStream(bytes, writable: false));
                }
                else
                {
                    text = page.ReadInputText();
                }
                if (selected) pageText[key] = text;
            }
            return new XamlFileInput(page.Path, page.Get("TargetPath"), page.Get("SourceItemGroup"), text);
        }

        var inputs = manifest.Pages.Select(page => (Page: page, Input: ReadPage(page, selected: true))).ToArray();
        // Canonical augmentation supplies real XAML-declared root bases before peer generators.
        // Real preparation below owns parse errors, including prefixes a peer may introduce.
        // Context-only native pages supply their XAML-declared base types, but
        // only selected inputs below are lowered, validated, or published.
        var contextEntries = manifest.ContextPages.Concat(manifest.Pages)
            .DistinctBy(page => page.Path, StringComparer.OrdinalIgnoreCase)
            .Select(page => (Page: page, Input: ReadPage(page, selected: false))).ToArray();
        var contextInputs = contextEntries.Select(entry => entry.Input).ToArray();
        var validateBindings = optionsProvider.GlobalOptions.TryGetValue("build_property.TypedXamlValidateBindings", out var validationText) &&
            bool.TryParse(validationText, out var validationEnabled) && validationEnabled;
        optionsProvider.GlobalOptions.TryGetValue("build_property.TypedXamlSkipGenerators", out var skipPeerAssemblies);
        var skippedPeers = skipPeerAssemblies?.Split(',', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries)
            .ToHashSet(StringComparer.OrdinalIgnoreCase);
        // A resource-only audit reads WPF dictionary declarations and does not
        // need generated model members.
        var peerCandidates = inputs.Length != 0 && skippedPeers?.Contains("*") != true
            ? manifest.Analyzers : ImmutableArray<ManifestItem>.Empty;
        using var loader = new PeerAnalyzerAssemblyLoader(manifest.PeerHashes, collectible: worker is not null);
        var generators = ImmutableArray.CreateBuilder<ISourceGenerator>();
        var reusePolicy = new GeneratorWorkerPolicy(AppContext.BaseDirectory);

        (XamlFrameworkParserSettings Settings, SimpleXamlDocumentParser Parser,
            ImmutableArray<XamlDocumentModel> Documents, Compilation Compilation) PrepareContext()
        {
            var settings = profile.BuildParserSettings(compilation, generatorOptions);
            var reader = profile.CreateNativeParser(compilation, generatorOptions, settings);
            var cacheKey = worker is not null && manifest.SharedInputs is { Length: 64 } sharedInputs
                ? ComputeXamlCacheKey(sharedInputs, settings, generatorOptions.ImplicitProjectNamespacesEnabled)
                : null;
            var parsed = ParseContext(contextEntries, reader, worker, cacheKey, cancellationToken);
            return (settings, reader, parsed, profile.PrepareCompilation(compilation, parsed, cancellationToken));
        }

        // Generator discovery only needs the analyzer paths. Keep generator
        // constructors and execution on the calling thread. Always join the XAML
        // worker before consuming the augmented compilation or releasing its inputs.
        timings?.BeginPhase("prepare-context-and-discover-peer-generators");
        var context = !peerCandidates.IsEmpty && Environment.ProcessorCount > 1
            ? Task.Run(PrepareContext, cancellationToken) : null;
        var preparedContext = context is null ? PrepareContext() : default;
        try
        {
            // Skipped assemblies can still be dependencies of generators that run.
            foreach (var analyzer in peerCandidates) loader.AddDependencyLocation(analyzer.Path);
            var seen = new HashSet<Type>();
            foreach (var item in peerCandidates.DistinctBy(item => item.Path, StringComparer.OrdinalIgnoreCase))
            {
                cancellationToken.ThrowIfCancellationRequested();
                if (skippedPeers?.Contains(Path.GetFileName(item.Path)) == true) continue;
                // Roslyn reads the metadata before deciding whether to invoke the loader.
                using var pin = loader.PinForDiscovery(item.Path);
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
                    reusePolicy.Observe(type, item.Path);
                    if (type.FullName == "TypedXaml.Wpf.Generator.WpfXamlSourceGenerator" &&
                        type.Assembly.GetName().Name == "TypedXaml.Wpf.Generator") continue;
                    if (seen.Add(type)) generators.Add(generator);
                }
            }
        }
        finally
        {
            if (context is not null) preparedContext = context.GetAwaiter().GetResult();
        }
        if (failed) return false;
        var (parserSettings, parser, documents, augmented) = preparedContext;
        compilation = augmented;
        var selectedPaths = inputs.Select(input => input.Page.Path).ToHashSet(StringComparer.OrdinalIgnoreCase);
        (string Hint, string Source)[] ReadSelectedKeys() => ReadKeyDeclarations(
            documents.Where(document => selectedPaths.Contains(document.FilePath)), cancellationToken);
        var keyDeclarations = ReadSelectedKeys();
        var peerInput = compilation;
        GeneratorDriver? driver = generators.Count == 0 ? null : CSharpGeneratorDriver.Create(generators,
            additionalFiles, manifest.Arguments.ParseOptions, optionsProvider);
        timings?.BeginPhase("run-peer-generators");
        var priorKeys = new List<(string Hint, string Source)[]>();
        while (true)
        {
            cancellationToken.ThrowIfCancellationRequested();
            // Final WPF Csc sees the published key classes as ordinary source files.
            compilation = peerInput.AddSyntaxTrees(keyDeclarations.Select(key => CSharpSyntaxTree.ParseText(
                key.Source, manifest.Arguments.ParseOptions, key.Hint, Encoding.UTF8, cancellationToken)));
            ImmutableArray<Diagnostic> diagnostics = [];
            if (driver is not null)
            {
                driver = driver.RunGeneratorsAndUpdateCompilation(compilation, out compilation, out diagnostics, cancellationToken);
                timings?.AddGeneratorTimings(driver.GetTimingInfo());
            }

            if (driver is not null || keyDeclarations.Length != 0)
            {
                generatorOptions = XamlSourceGeneratorCompilerHost.GetGeneratorOptions(compilation, optionsProvider, additionalFiles,
                    profile, out configurationIssues, cancellationToken);
                var finalSettings = profile.BuildParserSettings(compilation, generatorOptions);
                if (!SameNamespaces(parserSettings, finalSettings))
                {
                    parserSettings = finalSettings;
                    parser = profile.CreateNativeParser(compilation, generatorOptions, finalSettings);
                    documents = ParseContext(contextEntries, parser, worker: null, cacheKey: null, cancellationToken);
                    var updatedKeys = ReadSelectedKeys();
                    // A peer may supply the XML prefix that makes a dictionary readable.
                    // Replay only if that changed the C# declarations seen by the peers.
                    if (!keyDeclarations.SequenceEqual(updatedKeys))
                    {
                        // Stop immediately on an oscillating generator; also bound chains of
                        // distinct states by the number of pages that can contribute a class.
                        if (priorKeys.Count >= selectedPaths.Count || priorKeys.Any(previous => previous.SequenceEqual(updatedKeys)))
                        {
                            Write(manifestPath, 1, 1, "error", HostErrorCode,
                                "Native resource key declarations and peer-generated XAML namespaces did not stabilize. " +
                                "Declare the namespace used by the dictionary explicitly in XAML.");
                            return false;
                        }
                        priorKeys.Add(keyDeclarations);
                        keyDeclarations = updatedKeys;
                        continue;
                    }
                }
            }
            if (driver is not null)
            {
                failed |= Report(CompilationWithAnalyzers.GetEffectiveDiagnostics(diagnostics, compilation), manifestPath);
                foreach (var result in driver.GetRunResult().Results)
                {
                    if (result.Exception is null) continue;
                    Write(manifestPath, 1, 1, "error", HostErrorCode,
                        "Peer generator " + result.Generator.GetGeneratorType().FullName + " failed: " + result.Exception.Message);
                    failed = true;
                }
            }
            if (ReportConfigurationIssues(configurationIssues, reportedConfigurationIssues, manifestPath) || failed) return false;
            break;
        }
        timings?.BeginPhase("prepare-and-validate-bindings");
        var referencedResources = ImmutableArray.CreateBuilder<WpfNativeReferencedResourceDictionary>();
        foreach (var page in manifest.ReferencedResourcePages)
        {
            cancellationToken.ThrowIfCancellationRequested();
            string assemblyName = page.Get("AssemblyName");
            var authors = compilation.SourceModule.ReferencedAssemblySymbols.Where(assembly =>
                string.Equals(assembly.Identity.Name, assemblyName, StringComparison.OrdinalIgnoreCase)).ToArray();
            if (authors.Length != 1 || !string.Equals(authors[0].Identity.GetDisplayName(), page.Get("AssemblyIdentity"),
                    StringComparison.OrdinalIgnoreCase))
                continue;
            if (TryReadReferencedResource(page) is { } source &&
                parser.Parse(new XamlFileInput(page.Path, page.Get("TargetPath"), "Page", source)).Document is { IsValid: true } dictionary)
                referencedResources.Add(new WpfNativeReferencedResourceDictionary(assemblyName, dictionary));
        }
        var preferStockBindings = optionsProvider.GlobalOptions.TryGetValue("build_property.TypedXamlStockEjection", out var ejectionText) &&
            bool.TryParse(ejectionText, out var ejectionEnabled) && ejectionEnabled;
        var resources = referencedResources.ToImmutable();
        var supportOwner = preferStockBindings ? null : GetSharedBindingSupportOwner(compilation);
        Dictionary<string, bool>? pageBranches = null;
        if (manifest.DirectBindings && !manifest.HotReload)
            foreach (var page in manifest.Pages)
                if (page.Get("TypedXamlActiveBranches") is { Length: > 0 } setting)
                    (pageBranches ??= new(StringComparer.OrdinalIgnoreCase))[page.Path] = ParseBoolean(setting, "TypedXamlActiveBranches");
        var compiler = new WpfNativeBindingCompiler(useBatchedValidation, documents, resources, preferStockBindings,
            supportOwner, manifest.ResourceConstantFingerprints, manifest.ImplicitProperties,
            implicitExtensions: manifest.ImplicitExtensions)
        {
            // A peer can introduce a compact model without changing any XML namespace.
            // Validate the authored page parsed against the final compilation.
            CaptureValidationDocument = validateBindings,
            PageBranchSettings = pageBranches,
            DirectBindings = manifest.DirectBindings,
            DirectTwoWayBindings = manifest.DirectTwoWayBindings,
            DirectBindingsReport = manifest.DirectBindingsReport
        };
        if (manifest.ValidateResourceKeys)
        {
            foreach (var diagnostic in compiler.ValidateResourceKeys(compilation, cancellationToken))
            {
                var error = diagnostic.IsError;
                if (!error && WpfDiagnosticCatalog.GetDescriptor(diagnostic.Id) is { } descriptor)
                {
                    var warning = Diagnostic.Create(descriptor, Location.None, diagnostic.Message);
                    var effective = CompilationWithAnalyzers.GetEffectiveDiagnostics([warning], compilation).SingleOrDefault();
                    if (effective is null) continue;
                    error = effective.Severity == DiagnosticSeverity.Error;
                }
                Write(diagnostic.FilePath, diagnostic.Line, diagnostic.Column, error ? "error" : "warning",
                    diagnostic.Id, diagnostic.Message);
                failed |= error;
            }
            if (failed) return false;
        }
        else
        {
            foreach (var diagnostic in WpfNativeThemeParity.Analyze(documents, resources, compilation,
                WpfNativeThemeParity.ParseResourceConstants(manifest.ResourceConstantFingerprints), cancellationToken))
            {
                Write(diagnostic.FilePath, diagnostic.Line, diagnostic.Column, diagnostic.IsError ? "error" : "warning",
                    diagnostic.Id, diagnostic.Message);
                failed |= diagnostic.IsError;
            }
            if (failed) return false;
        }
        // Peer generators can read any XAML file. Check their actual output and
        // the shared resources before skipping even an untouched page.
        var bindingContext = manifest.Pages.Length > 1
            ? ComputeBindingContext(compilation.SyntaxTrees.Skip(trees.Length), documents, contextInputs, cancellationToken)
            : null;
        var reused = new Dictionary<string, WpfNativeBindingSupport>(StringComparer.OrdinalIgnoreCase);
        if (bindingContext is not null && bindingContext == manifest.PreviousBindingContext)
        {
            var seenPaths = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
            var duplicatePaths = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
            foreach (var page in manifest.Pages)
                if (!seenPaths.Add(page.Path)) duplicatePaths.Add(page.Path);
            foreach (var page in manifest.Pages)
                if (!duplicatePaths.Contains(page.Path) && page.SnapshotHash.Length == 64 &&
                    Enum.TryParse<WpfNativeBindingSupport>(page.PreviousSupport, out var support))
                    reused[page.Path] = support;
            inputs = inputs.Where(input => !reused.ContainsKey(input.Page.Path)).ToArray();
        }

        (WpfNativeBindingCompilation Result, bool NamespaceOnly) PreparePage(int index)
        {
            var input = inputs[index];
            var namespaceOnly = ParseBoolean(input.Page.Get("NamespaceOnly"), "NamespaceOnly");
            using var measurement = timings?.MeasureBindingStep("native-preparation");
            var result = namespaceOnly
                ? compiler.PrepareResourceDictionary(input.Input, compilation, generatorOptions, cancellationToken)
                : compiler.Prepare(input.Input, compilation, generatorOptions, cancellationToken);
            return (result, namespaceOnly);
        }

        var preparedPages = new NativePageBatch<(WpfNativeBindingCompilation Result, bool NamespaceOnly)>(
            inputs.Length, PreparePage, cancellationToken);
        var preparations = new (WpfNativeBindingCompilation Result, bool NamespaceOnly)[inputs.Length];
        var repairReport = BindingRepairCollector.Create(optionsProvider);
        // A skipped generator can supply the missing member during the final C# build.
        // Keep the page snapshots for target agreement, but offer no edits on partial symbols.
        var repairs = skippedPeers is { Count: > 0 } &&
            (skippedPeers.Contains("*") || manifest.Analyzers.Any(item => skippedPeers.Contains(Path.GetFileName(item.Path))))
            ? null : repairReport;
        // Report diagnostics and stage outputs in manifest order on the calling thread.
        for (var index = 0; index < inputs.Length; index++)
        {
            cancellationToken.ThrowIfCancellationRequested();
            var input = inputs[index];
            var (result, namespaceOnly) = preparedPages.GetResult(index);
            repairReport?.BeginPage(input.Input, result);
            SourceText? authoredText = null;
            foreach (var diagnostic in result.Diagnostics)
            {
                var error = diagnostic.IsError || WpfDiagnosticCatalog.GetDescriptor(diagnostic.Id)?.DefaultSeverity == DiagnosticSeverity.Error;
                LinePositionSpan? range = null;
                if ((error || diagnostic.Id is "TX0241" or "TX0246" or "TX0247") && result.DiagnosticSpans.TryGetValue(diagnostic, out var span))
                {
                    authoredText ??= SourceText.From(input.Input.Text);
                    range = authoredText.Lines.GetLinePositionSpan(span);
                }
                if (repairs is not null && diagnostic.Id == "TX0215" && error &&
                    diagnostic.Line > 0 && diagnostic.Column > 0 && diagnostic.FilePath == input.Input.FilePath)
                {
                    authoredText ??= SourceText.From(input.Input.Text);
                    if (diagnostic.Line <= authoredText.Lines.Count && diagnostic.Column <= authoredText.Lines[diagnostic.Line - 1].Span.Length)
                    {
                        var selection = range is { } location ? authoredText.Lines.GetTextSpan(location)
                            : new TextSpan(authoredText.Lines[diagnostic.Line - 1].Start + diagnostic.Column - 1, 0);
                        range = repairs.Record(diagnostic.Id, authoredText, selection, WpfBindingMigrationService.FindTypoFix(
                            input.Input, compilation, selection, generatorOptions, namespaceOnly, manifest.ImplicitExtensions,
                            manifest.ImplicitProperties, cancellationToken)) ?? range;
                    }
                }
                Write(diagnostic.FilePath, diagnostic.Line, diagnostic.Column, error ? "error" : "warning",
                    WpfDiagnosticCatalog.MapDiagnosticId(diagnostic.Id), diagnostic.Message, range);
            }
            if (result.ValidationDocument is { } validationDocument)
            {
                ImmutableArray<(DiagnosticInfo Diagnostic, TextSpan? Span)> validationDiagnostics;
                using (timings?.MeasureBindingStep("validate-ordinary-paths"))
                    validationDiagnostics = WpfSemanticBinder.ValidateNativeBindingPaths(validationDocument, compilation,
                        input.Input.Text, namespaceOnly, result, cancellationToken);
                foreach (var (diagnostic, memberSpan) in validationDiagnostics)
                {
                    if (repairs is not null && diagnostic.Id == "TX0210" && memberSpan is { } span)
                        repairs.Record(diagnostic.Id, authoredText ??= SourceText.From(input.Input.Text), span, WpfBindingMigrationService.FindOrdinaryTypoFix(
                            input.Input, compilation, span, generatorOptions, cancellationToken));
                    var error = diagnostic.IsError || WpfDiagnosticCatalog.GetDescriptor(diagnostic.Id)?.DefaultSeverity == DiagnosticSeverity.Error;
                    Write(diagnostic.FilePath, diagnostic.Line, diagnostic.Column, error ? "error" : "warning",
                        WpfDiagnosticCatalog.MapDiagnosticId(diagnostic.Id), diagnostic.Message);
                    failed |= error;
                }
            }
            failed |= !result.Success;
            preparations[index] = (result, namespaceOnly);
        }
        repairReport?.Write();
        if (failed) return false;

        timings?.BeginPhase("prove-event-mappings");
        var rootNamespace = optionsProvider.GlobalOptions.TryGetValue("build_property.RootNamespace", out var configuredRoot)
            ? configuredRoot : manifest.AssemblyName;
        string ProveEvents(int index)
        {
            var (result, namespaceOnly) = preparations[index];
            return namespaceOnly || !result.RequiresEventProof
                ? string.Empty
                : NativeCSharpEventProof.Create(compilation, result.PreparedClassName,
                    result.EventProofImports.Contains(rootNamespace) ? rootNamespace : string.Empty,
                    cancellationToken, result.EventReceivers);
        }

        // Finish every proof before publication. Replay failures alongside output path checks.
        var eventProofs = new NativePageBatch<string>(preparations.Length, ProveEvents, cancellationToken,
            bufferSequential: true);

        timings?.BeginPhase("publish-outputs");
        // Write only private candidate outputs after all pages passed. Peer-generated
        // trees remain in-memory; normal temporary/final Csc still owns their output.
        var outputManifestPath = Confined(outputRoot, "outputs.xml");
        var output = new XElement("NativeOutputs");
        if (peerCandidates.IsEmpty) output.SetAttributeValue("PeerFree", "true");
        else if (reusePolicy.ToolkitEligible) output.SetAttributeValue("ToolkitReuse", "true");
        else if (reusePolicy.SdkEligible && manifest.PeerHashes.Count != 0) output.SetAttributeValue("SdkReuse", "true");
        else output.SetAttributeValue("ReuseBlockedBy", reusePolicy.RejectedGenerator);
        var files = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
        var bindingSupport = WpfNativeBindingSupport.None;
        if (bindingContext is not null) output.SetAttributeValue("BindingContext", bindingContext);
        var preparedIndex = 0;
        foreach (var page in manifest.Pages)
        {
            if (reused.TryGetValue(page.Path, out var previousSupport))
            {
                bindingSupport |= previousSupport;
                output.Add(new XElement("Reuse", new XAttribute("OriginalPath", page.Path),
                    new XAttribute("InputHash", page.SnapshotHash)));
                continue;
            }

            var index = preparedIndex++;
            var (result, namespaceOnly) = preparations[index];
            var physicalTarget = page.Get("PhysicalTargetPath");
            if (physicalTarget.Length == 0) physicalTarget = page.Get("TargetPath");
            // WPF flattens out-of-project generated filenames. A distinct storage
            // basename prevents A/View.xaml and B/View.xaml from overwriting each other;
            // Link/LogicalName still supply the authored native resource identity.
            var storageId = Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(
                page.Get("TargetPath") + "|" + result.HintName))).Substring(0, 24);
            var preparedPath = Confined(outputRoot, Path.Combine("prepared", "view_" + storageId + ".xaml"));
            if (!files.TryAdd(preparedPath, result.PreparedXaml)) throw new InvalidDataException("Duplicate native page output: " + physicalTarget);
            var eventProof = eventProofs.GetResult(index);
            var entry = new XElement("Page", new XAttribute("OriginalPath", page.Path), new XAttribute("Path", preparedPath),
                new XAttribute("TargetPath", page.Get("TargetPath")), new XAttribute("PhysicalTargetPath", physicalTarget),
                new XAttribute("SourceItemGroup", page.Get("SourceItemGroup")),
                new XAttribute("NamespaceOnly", namespaceOnly ? "true" : "false"),
                new XAttribute("SourceMap", result.SourceMap),
                new XAttribute("CSharpEventProof", eventProof));
            foreach (var format in result.LocalizedFormats)
                entry.Add(new XElement("LocFormat", new XAttribute("BaseName", format.BaseName),
                    new XAttribute("Key", format.Key), new XAttribute("Arguments", format.Arguments)));
            output.Add(entry);
            if (bindingContext is not null)
            {
                entry.SetAttributeValue("InputHash", page.SnapshotHash.Length == 0 ? replayHashes[page.Path] : page.SnapshotHash);
                entry.SetAttributeValue("BindingSupport", result.BindingSupport);
            }
            // A static named control can use the shared Debug inspector even
            // when the page has no binding sites or per-page generated code.
            bindingSupport |= result.BindingSupport;
            if (result.GeneratedSource.Length == 0) continue;
            var sourcePath = Confined(outputRoot, Path.Combine("bindings", Relative(result.HintName)));
            if (!files.TryAdd(sourcePath, result.GeneratedSource)) throw new InvalidDataException("Duplicate binding source output: " + result.HintName);
            output.Add(new XElement("Source", new XAttribute("Path", sourcePath),
                bindingContext is null ? null : new XAttribute("OriginalPath", page.Path)));
        }
        if (supportOwner is not null && bindingSupport != WpfNativeBindingSupport.None)
        {
            var supportPath = Confined(outputRoot, Path.Combine("bindings", "typed-xaml.binding-support.g.cs"));
            files.Add(supportPath, WpfNativeBindingCompiler.EmitSharedBindingSupport(supportOwner, bindingSupport));
            output.Add(new XElement("Source", new XAttribute("Path", supportPath), new XAttribute("Kind", "BindingSupport")));
        }
        if (manifest.HotReload)
        {
            var hotReloadPath = Confined(outputRoot, Path.Combine("bindings", "typed-xaml.hot-reload.g.cs"));
            files.Add(hotReloadPath, WpfNativeBindingCompiler.EmitHotReloadBindSupport());
            output.Add(new XElement("Source", new XAttribute("Path", hotReloadPath), new XAttribute("Kind", "HotReloadSupport")));
        }
        // Reject every pre-existing redirect before writing any candidate file.
        var candidates = NativeFileBatch.Process(files.ToArray(), file =>
        {
            cancellationToken.ThrowIfCancellationRequested();
            candidateStorage.CheckPrivatePath(file.Key);
            return file;
        }).ToArray();
        candidateStorage.CheckPrivatePath(outputManifestPath);
        // Csc applies /codepage to BOM-free sources, including generated binding accessors.
        var needsCSharpPreamble = manifest.Arguments.Encoding is { } encoding && encoding.CodePage != Encoding.UTF8.CodePage;
        XElement WriteCandidate(KeyValuePair<string, string> file)
        {
            cancellationToken.ThrowIfCancellationRequested();
            var entry = new XElement("File", new XAttribute("Path", file.Key));
            var preamble = needsCSharpPreamble && file.Key.EndsWith(".cs", StringComparison.OrdinalIgnoreCase);
            // Compare the regenerated bytes, not the XAML inputs. For non-default
            // codepages let the normal writer handle the C# BOM.
            if (!preamble && manifest.PreviousObjects is { Count: > 0 } objects &&
                objects.TryGetValue(Path.GetRelativePath(outputRoot, file.Key), out var digest) &&
                Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(file.Value))) == digest)
                entry.SetAttributeValue("PreviousSHA256", digest);
            else
                WriteIfChanged(file.Key, file.Value, preamble);
            return entry;
        }
        foreach (var entry in NativeFileBatch.Process(candidates, WriteCandidate)) output.Add(entry);
        output.Add(new XElement("File", new XAttribute("Path", outputManifestPath)));
        cancellationToken.ThrowIfCancellationRequested();
        WriteIfChanged(outputManifestPath, new XDocument(output).ToString(SaveOptions.DisableFormatting));
        return true;
    }

    private static string ComputeBindingContext(IEnumerable<SyntaxTree> generatedTrees,
        ImmutableArray<XamlDocumentModel> documents, XamlFileInput[] contextInputs, CancellationToken cancellationToken)
    {
        // The task has already matched all original C# inputs, references, settings,
        // tooling and page identities. Include generated partial bases and resource keys.
        using var hash = SHA256.Create();
        using var buffer = new CryptoStream(Stream.Null, hash, CryptoStreamMode.Write);
        using var writer = new BinaryWriter(buffer, Encoding.UTF8, leaveOpen: true);
        foreach (var tree in generatedTrees)
        {
            cancellationToken.ThrowIfCancellationRequested();
            writer.Write(true);
            writer.Write(tree.FilePath);
            writer.Write(tree.GetText(cancellationToken).ToString());
        }
        writer.Write(false);

        // View and layout roots own local resources. Generated declarations above still
        // cover changes to the partial class. Keep applications, resource dictionaries,
        // unknown roots and parse failures in the cross-page fingerprint.
        var localViews = documents.Where(document => document.IsValid && document.RootObject is
            { XmlNamespace: "http://schemas.microsoft.com/winfx/2006/xaml/presentation",
              XmlTypeName: "Window" or "Page" or "UserControl" or
                  "Grid" or "StackPanel" or "WrapPanel" or "DockPanel" or "Canvas" or
                  "UniformGrid" or "VirtualizingStackPanel" or "Border" or "Viewbox" or "ScrollViewer" })
            .Select(document => document.FilePath).ToHashSet(StringComparer.OrdinalIgnoreCase);
        foreach (var input in contextInputs)
        {
            if (localViews.Contains(input.FilePath)) continue;
            writer.Write(input.FilePath);
            writer.Write(input.Text);
        }
        writer.Flush();
        buffer.FlushFinalBlock();
        return Convert.ToHexString(hash.Hash!);
    }

    private static string GetSharedBindingSupportOwner(Compilation compilation)
    {
        var digest = Convert.ToHexString(SHA256.HashData(
            Encoding.UTF8.GetBytes(compilation.AssemblyName ?? string.Empty))).Substring(0, 24);
        var stem = "__TypedXamlNativeDescriptors_" + digest;
        var name = stem;
        for (var suffix = 1; compilation.GlobalNamespace.GetMembers(name).Any(); suffix++)
            name = stem + "_" + suffix.ToString(System.Globalization.CultureInfo.InvariantCulture);
        return "global::" + name;
    }

    private static (ImmutableArray<SyntaxTree> Trees, ImmutableArray<PortableExecutableReference> References)
        ReadCSharpInputs(CompilationManifest manifest, NativeCSharpSourceParser.WorkerCache? worker, CancellationToken cancellationToken)
    {
        var sourceItems = new Dictionary<string, ManifestItem>(StringComparer.OrdinalIgnoreCase);
        foreach (var item in manifest.Sources) sourceItems.TryAdd(item.Path, item);
        var paths = manifest.Sources.Select(item => item.Path);
        var trees = worker is null
            ? NativeCSharpSourceParser.Parse(paths, path => ReadSource(sourceItems[path], manifest),
                manifest.Arguments.ParseOptions, cancellationToken)
            : worker.Parse(paths, path => sourceItems[path].OpenInput(), path => sourceItems[path].SnapshotHash,
                manifest.Arguments.Encoding, manifest.Arguments.ChecksumAlgorithm, manifest.Arguments.ParseOptions, cancellationToken);
        cancellationToken.ThrowIfCancellationRequested();
        static MetadataReferenceProperties Properties(ManifestItem item) =>
            MetadataReferenceProperties.Assembly.WithAliases(item.Get("Aliases").Split([',', ';'], StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries).ToImmutableArray())
                .WithEmbedInteropTypes(ParseBoolean(item.Get("EmbedInteropTypes"), "EmbedInteropTypes"));
        var references = worker is null
            ? manifest.References.Select(item => MetadataReference.CreateFromFile(item.Path, Properties(item))).ToImmutableArray()
            : worker.References.Read(manifest.References, item => (item.Path, Properties(item)), cancellationToken);
        return (trees, references);
    }

    private static SourceText ReadSource(ManifestItem item, CompilationManifest manifest)
    {
        using var stream = item.OpenInput();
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
            Write(manifestPath, 1, 1, severity, WpfDiagnosticCatalog.MapDiagnosticId(issue.Code),
                "[" + sourceName + "] " + WpfDiagnosticCatalog.MapConfigurationMessage(issue));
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

    private static void Write(string path, int line, int column, string severity, string code, string message,
        LinePositionSpan? range = null)
    {
        var location = range is { } span
            ? FormattableString.Invariant($"{span.Start.Line + 1},{span.Start.Character + 1},{span.End.Line + 1},{span.End.Character + 1}")
            : FormattableString.Invariant($"{Math.Max(1, line)},{Math.Max(1, column)}");
        Console.Error.WriteLine($"{path}({location}): {severity} {code}: " + message.Replace('\r', ' ').Replace('\n', ' '));
    }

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

    private static string? TryReadReferencedResource(ManifestItem page)
    {
        var encoded = page.Get("CatalogContent");
        if (encoded.Length == 0) return null;
        try
        {
            var content = Convert.FromBase64String(encoded);
            var digest = Convert.ToBase64String(System.Security.Cryptography.SHA256.HashData(content));
            if (!string.Equals(digest, page.Get("CatalogDigest"), StringComparison.Ordinal)) return null;
            return NativeInputFile.ReadText(new MemoryStream(content, writable: false));
        }
        catch (FormatException)
        {
            return null;
        }
    }

    private static void WriteIfChanged(string path, string content, bool emitUtf8Preamble = false)
    {
        var encoding = new UTF8Encoding(emitUtf8Preamble);
        if (File.Exists(path))
        {
            var existing = File.ReadAllBytes(path).AsSpan();
            var preamble = encoding.Preamble;
            if (existing.StartsWith(preamble) && existing[preamble.Length..].SequenceEqual(encoding.GetBytes(content))) return;
        }
        Directory.CreateDirectory(Path.GetDirectoryName(path)!);
        File.WriteAllText(path, content, encoding);
    }
}
