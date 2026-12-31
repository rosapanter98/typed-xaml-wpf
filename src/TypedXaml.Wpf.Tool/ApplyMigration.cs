using System.Security.Cryptography;
using System.Text;
using System.Xml;
using TypedXaml.Wpf.Build.Tasks;

namespace TypedXaml.Wpf.Tool;

internal static partial class Program
{
    private sealed record TextEdit(int Start, string OldText, string NewText);
    private sealed record EditPlan(string SourceHash, IReadOnlyList<TextEdit> Edits);
    private sealed record FileMigration(int Bindings, EditPlan Plan);
    private sealed record PreparedMigration(string File, byte[]? Original, byte[] Updated);
    private sealed record MigrationStage(PreparedMigration Source, string Replacement, string Backup, string Displaced)
    {
        public bool Created { get; set; }
    }
    private sealed record SourceDocument(byte[] Bytes, string Text, Encoding Encoding, byte[] Preamble)
    {
        public byte[] Encode(string text)
        {
            var encoded = Encoding.GetBytes(text);
            if (Preamble.Length == 0) return encoded;
            return [.. Preamble, .. encoded];
        }
    }

    private static MigrationAnalysis SelectMigrationFiles(string entryPoint, MigrationAnalysis analysis, List<string> files)
    {
        var root = Path.GetDirectoryName(entryPoint)!;
        var selected = files.Select(file => Path.GetFullPath(file, root)).ToHashSet(StringComparer.OrdinalIgnoreCase);
        foreach (var file in selected)
        {
            if (!IsLocalXaml(Path.GetRelativePath(root, file)) || !analysis.Reports.Any(scan => scan.Files.Contains(file)))
                throw new InvalidDataException($"Selected file is not a scanned XAML file under {root}: {file}");
        }

        // Retain every scan, including Native projects with no selected files.
        // Ownership and post-apply verification still use the full project graph.
        return analysis with
        {
            Reports = analysis.Reports.Select(scan => scan with
            {
                Files = scan.Files.Where(selected.Contains).ToHashSet(StringComparer.OrdinalIgnoreCase),
                Findings = scan.Findings.Where(finding => selected.Contains(finding.File)).ToArray()
            }).ToArray()
        };
    }

    private static bool IsLocalXaml(string relative) =>
        !Path.IsPathRooted(relative) && !relative.StartsWith(@"..\", StringComparison.Ordinal) &&
        Path.GetExtension(relative).Equals(".xaml", StringComparison.OrdinalIgnoreCase);

    private static async Task MigrateAsync(string entryPoint, MigrationAnalysis analysis, bool apply, string scratch, CancellationToken token)
    {
        var root = Path.GetDirectoryName(entryPoint)!;
        var nativeMigration = analysis.Reports.Any(scan => scan.NativePages is not null);
        var scansByFile = analysis.Reports.SelectMany(scan => scan.Files.Select(file => (file, scan)))
            .ToLookup(item => item.file, item => item.scan, StringComparer.OrdinalIgnoreCase);
        var knownOwners = analysis.KnownSources.ToLookup(source => source.File, StringComparer.OrdinalIgnoreCase);
        var findingsByLocation = analysis.Reports.SelectMany(scan => scan.Findings.Select(finding => (scan, finding)))
            .Where(item => item.finding.Plan is not null)
            .ToLookup(item => item.finding.File, StringComparer.OrdinalIgnoreCase);
        var migrations = new List<PreparedMigration>();
        var bindingCount = 0;
        foreach (var fileFindings in findingsByLocation.OrderBy(group => group.Key, StringComparer.OrdinalIgnoreCase))
        {
            token.ThrowIfCancellationRequested();
            var file = fileFindings.Key;
            var relative = Path.GetRelativePath(root, file);
            if (!IsLocalXaml(relative))
            {
                Console.WriteLine($"Skipping {file} because it is outside the XAML entry point directory.");
                continue;
            }

            var coveringScans = scansByFile[file];
            if (!HasScannedOwners(knownOwners[file], coveringScans))
            {
                Console.WriteLine($"Skipping {relative} because an evaluated WPF project or framework that includes it was not scanned.");
                continue;
            }
            if (nativeMigration && !coveringScans.All(scan => scan.NativePages?.Contains(file) == true))
            {
                Console.WriteLine($"Skipping {relative} because it is not compiled by Native in every consuming project and framework.");
                if (coveringScans.All(scan => scan.NativePages is not null)) ExplainMissingScope();
                continue;
            }

            var variants = fileFindings
                .Where(item => !nativeMigration || item.finding.Plan!.Edits is [{ OldText.Length: > 0, NewText.Length: > 0 }])
                .ToLookup(item => item.scan, item => item.finding.Plan!);
            if (variants.Count == 0)
            {
                Console.WriteLine($"Skipping {relative} because its conversions would add a namespace or type scope.");
                ExplainMissingScope();
                continue;
            }

            void ExplainMissingScope()
            {
                // A design hint can prove a path without giving Native a runtime type scope.
                var scope = fileFindings.SelectMany(item => item.finding.Plan!.Edits)
                    .FirstOrDefault(edit => edit.OldText.Length == 0 &&
                        edit.NewText.Contains(":Scope.DataType=", StringComparison.Ordinal));
                if (scope is null) return;
                // The migration plan already accounts for existing aliases and prefix collisions.
                var declaration = scope.NewText.Trim();
                var prefix = declaration[..declaration.IndexOf(':')];
                Console.WriteLine("  Native migration leaves type declarations to you. If the runtime model matches, " +
                    $"add {declaration} alongside d:DataContext. " +
                    $"Reuse or declare xmlns:{prefix}=\"urn:typed-xaml\", then preview again.");
            }

            var chosen = MergePlans(variants.First());
            if (coveringScans.Any(scan => !AgreeWith(chosen, variants[scan])))
            {
                Console.WriteLine($"Skipping {relative} because project or target framework scans disagree on its edits.");
                continue;
            }

            migrations.Add(PrepareMigration(file, chosen.Plan));
            bindingCount += chosen.Bindings;
            Console.WriteLine($"{relative} — {chosen.Bindings} binding(s) to convert.");
            if (!apply)
            {
                var locations = fileFindings.SelectMany(item => item.finding.Plan!.Edits
                    .Where(edit => edit.OldText.Length > 0).Select(edit => (edit, item.finding)))
                    .ToLookup(item => item.edit, item => item.finding);
                foreach (var edit in chosen.Plan.Edits.Reverse())
                {
                    var replacement = FormatPreview(edit.NewText);
                    if (edit.OldText.Length == 0)
                        Console.WriteLine($"  Add {replacement}");
                    else
                    {
                        var site = locations[edit].First();
                        Console.WriteLine($"  ({site.Line},{site.Column}) {FormatPreview(edit.OldText)} → {replacement}");
                    }
                }
            }
        }

        if (apply && migrations.Count != 0)
            await ApplyMigrationsAsync(migrations, token, nativeMigration ? VerifyNativeBuild : null);
        var status = apply ? "Converted" : "Would convert";
        Console.WriteLine($"{status} {bindingCount} binding(s) in {migrations.Count} XAML file(s).");
        if (!apply && migrations.Count > 0)
            Console.WriteLine("Review the source types and repeat this command with --apply to write these changes.");

        async Task VerifyNativeBuild(Action<PreparedMigration> _, CancellationToken verificationToken)
        {
            Console.WriteLine("Building and checking the migrated Native pages.");
            using var verification = new ToolRun(scratch);
            var verified = await verification.BuildAndReadAsync(entryPoint, verificationToken);
            var edited = migrations.Select(migration => migration.File).ToHashSet(StringComparer.OrdinalIgnoreCase);
            var verifiedOwners = verified.KnownSources.ToLookup(owner => owner.File, StringComparer.OrdinalIgnoreCase);
            var verifiedScans = verified.Reports.SelectMany(scan => scan.Files.Where(edited.Contains).Select(file => (file, scan)))
                .ToLookup(item => item.file, item => item.scan, StringComparer.OrdinalIgnoreCase);
            foreach (var file in edited)
            {
                var before = scansByFile[file];
                var after = verifiedScans[file].ToArray();
                if (!HasScannedOwners(verifiedOwners[file], after) ||
                    after.Any(scan => scan.NativePages?.Contains(file) != true) ||
                    !before.Select(OwnerKey).ToHashSet(StringComparer.OrdinalIgnoreCase).SetEquals(after.Select(OwnerKey)))
                    throw new InvalidDataException($"Native ownership changed for {file}. Reverting the migration edits.");
            }
        }
    }

    private static string OwnerKey(ProjectScan scan) => scan.Project + "|" + scan.Framework;

    private static bool HasScannedOwners(IEnumerable<ProjectFile> owners, IEnumerable<ProjectScan> coveringScans) =>
        owners.All(owner => coveringScans.Any(scan =>
            string.Equals(scan.Project, owner.Project, StringComparison.OrdinalIgnoreCase) &&
            (owner.Framework.Length == 0 || scan.Framework == owner.Framework)));

    private static string FormatPreview(string text) => text.Trim().Replace("\r", "\\r").Replace("\n", "\\n");

    private static bool AgreeWith(FileMigration chosen, IEnumerable<EditPlan> plans)
    {
        var candidates = plans.ToArray();
        if (candidates.Length != chosen.Bindings ||
            candidates.Any(candidate => candidate.SourceHash != chosen.Plan.SourceHash))
            return false;
        return MergePlans(candidates).Plan.Edits.SequenceEqual(chosen.Plan.Edits);
    }

    private static FileMigration MergePlans(IEnumerable<EditPlan> plans)
    {
        var candidates = plans.ToArray();
        var hash = candidates[0].SourceHash;
        if (candidates.Any(candidate => candidate.SourceHash != hash))
            throw new InvalidDataException("Bindings in the same XAML scan refer to different source snapshots.");
        var edits = candidates.SelectMany(candidate => candidate.Edits).Distinct()
            .OrderByDescending(edit => edit.Start)
            .ThenByDescending(edit => edit.OldText.Length)
            .ThenBy(edit => edit.NewText, StringComparer.Ordinal)
            .ToArray();
        return new FileMigration(candidates.Length, new EditPlan(hash, edits));
    }

    private static PreparedMigration PrepareMigration(string file, EditPlan plan, bool implicitNamespaces = false)
    {
        var input = ReadSourceDocument(file);
        var source = input.Text;
        if (Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(source))) != plan.SourceHash)
            throw new IOException($"{file} changed during analysis. Run the migration again.");

        var result = new StringBuilder(source);
        var nextEdit = source.Length;
        var previousStart = -1;
        foreach (var edit in plan.Edits)
        {
            if (edit.Start > nextEdit || edit.Start == previousStart || edit.OldText.Length > nextEdit - edit.Start ||
                !source.AsSpan(edit.Start, edit.OldText.Length).SequenceEqual(edit.OldText))
                throw new InvalidDataException($"The migration plan has conflicting or stale edits in {file}.");
            result.Remove(edit.Start, edit.OldText.Length).Insert(edit.Start, edit.NewText);
            nextEdit = edit.Start;
            previousStart = edit.Start;
        }

        var updated = result.ToString();
        // Native views may import prefixes from the project. The repair transaction
        // rebuilds these pages with their actual namespace settings before committing.
        using (var xml = implicitNamespaces
            ? new XmlTextReader(new StringReader(updated)) { Namespaces = false, DtdProcessing = DtdProcessing.Prohibit, XmlResolver = null }
            : XmlReader.Create(new StringReader(updated), new XmlReaderSettings { DtdProcessing = DtdProcessing.Prohibit, XmlResolver = null }))
        {
            while (xml.Read()) { }
        }
        return new PreparedMigration(file, input.Bytes, input.Encode(updated));
    }

    private static byte[] ReadSourceBytes(string file)
    {
        EnsureOrdinaryFile(file);
        return File.ReadAllBytes(file);
    }

    private static SourceDocument ReadSourceDocument(string file) => DecodeSourceDocument(file, ReadSourceBytes(file));

    private static SourceDocument DecodeSourceDocument(string file, byte[] bytes)
    {
        using var reader = new StreamReader(new MemoryStream(bytes, writable: false), NativeInputFile.DeclaredEncoding(bytes, bytes.Length) ??
            new UTF8Encoding(encoderShouldEmitUTF8Identifier: false, throwOnInvalidBytes: true),
            detectEncodingFromByteOrderMarks: true);
        string text;
        try { text = reader.ReadToEnd(); }
        catch (DecoderFallbackException error)
        {
            throw new InvalidDataException($"Could not read {file}. Save it as UTF-8, or name its encoding in the XML declaration. {error.Message}", error);
        }
        var encoding = reader.CurrentEncoding;
        var preamble = encoding.GetPreamble();
        var document = new SourceDocument(bytes, text, encoding, bytes.AsSpan().StartsWith(preamble) ? preamble : []);
        if (!document.Encode(text).AsSpan().SequenceEqual(bytes))
            throw new InvalidDataException($"The encoding of {file} does not round-trip through the source reader.");
        return document;
    }

    // The compiler writes Windows line endings and no XML declaration. Keep the style of the authored file.
    private static string MatchSourceStyle(string original, string updated)
    {
        if (original.StartsWith("<?xml", StringComparison.Ordinal) && !updated.StartsWith("<?xml", StringComparison.Ordinal) &&
            original.IndexOf("?>", StringComparison.Ordinal) is > 0 and var end)
            updated = original[..(end + 2)] + updated;
        return original.Contains('\n') && !original.Contains("\r\n", StringComparison.Ordinal)
            ? updated.Replace("\r\n", "\n", StringComparison.Ordinal) : updated;
    }

    private static void EnsureOrdinaryFile(string file)
    {
        var entry = new FileInfo(file);
        if (!entry.Exists || (entry.Attributes & FileAttributes.ReparsePoint) != 0)
            throw new IOException($"Expected an ordinary file: {file}.");
        EnsureOrdinaryDirectory(entry.Directory!);
    }

    private static void EnsureOrdinaryDirectory(DirectoryInfo directory)
    {
        for (var entry = directory; entry is not null; entry = entry.Parent)
            if (!entry.Exists || (entry.Attributes & FileAttributes.ReparsePoint) != 0)
                throw new IOException($"Expected an ordinary parent directory: {entry.FullName}.");
    }

    private static async Task ApplyMigrationsAsync(IReadOnlyList<PreparedMigration> migrations, CancellationToken token,
        Func<Action<PreparedMigration>, CancellationToken, Task>? verify = null)
    {
        var stages = new List<MigrationStage>(migrations.Count);
        var completed = false;
        try
        {
            foreach (var source in migrations) Stage(source);
            foreach (var stage in stages) Apply(stage);
            if (verify is not null)
                await verify(source => Apply(Stage(source)), token);
            // A follow-up edit can replace an already staged file. Check its
            // latest content, while rollback still unwinds every edit in order.
            foreach (var stage in stages.AsEnumerable().Reverse().DistinctBy(stage => stage.Source.File, StringComparer.OrdinalIgnoreCase))
            {
                token.ThrowIfCancellationRequested();
                EnsureOrdinaryFile(stage.Source.File);
                if (!File.ReadAllBytes(stage.Source.File).AsSpan().SequenceEqual(stage.Source.Updated))
                    throw new IOException($"{stage.Source.File} changed before the transaction completed.");
            }
            completed = true;
        }
        catch (Exception failure)
        {
            var recoveryFailures = new List<string>();
            for (var index = stages.Count - 1; index >= 0; index--)
            {
                var stage = stages[index];
                if (!stage.Created && !File.Exists(stage.Backup)) continue;
                try
                {
                    if (stage.Created)
                    {
                        RemoveCreatedFile(stage);
                        continue;
                    }
                    if (!File.Exists(stage.Source.File))
                    {
                        File.Move(stage.Backup, stage.Source.File);
                        continue;
                    }

                    EnsureOrdinaryFile(stage.Source.File);
                    if (!File.ReadAllBytes(stage.Source.File).AsSpan().SequenceEqual(stage.Source.Updated))
                        throw new IOException("The destination changed before it could be restored.");
                    File.Replace(stage.Backup, stage.Source.File, stage.Displaced);
                    if (File.ReadAllBytes(stage.Displaced).AsSpan().SequenceEqual(stage.Source.Updated))
                        RemoveTemporaryFile(stage.Displaced);
                    else
                        recoveryFailures.Add($"{stage.Displaced}: The destination changed during rollback. This file contains those edits.");
                }
                catch (Exception recoveryFailure) when (recoveryFailure is IOException or UnauthorizedAccessException)
                {
                    var saved = File.Exists(stage.Displaced) ? stage.Displaced :
                        stage.Created ? stage.Source.File : stage.Backup;
                    recoveryFailures.Add($"{saved}: {recoveryFailure.Message}");
                }
            }

            if (recoveryFailures.Count > 0)
                throw new IOException(failure.Message + " Review the retained backups: " +
                    string.Join("; ", recoveryFailures), failure);
            throw;
        }
        finally
        {
            foreach (var stage in stages)
            {
                RemoveTemporaryFile(stage.Replacement);
                if (completed) RemoveTemporaryFile(stage.Backup);
            }
        }

        MigrationStage Stage(PreparedMigration source)
        {
            token.ThrowIfCancellationRequested();
            CheckCurrent(source);
            var prefix = Path.Combine(Path.GetDirectoryName(source.File)!, ".typed-xaml-" + Guid.NewGuid().ToString("N"));
            var stage = new MigrationStage(source, prefix + ".tmp", prefix + ".backup", prefix + ".displaced");
            using var stream = new FileStream(stage.Replacement, FileMode.CreateNew, FileAccess.Write, FileShare.None);
            stages.Add(stage);
            stream.Write(source.Updated);
            return stage;
        }

        void Apply(MigrationStage stage)
        {
            token.ThrowIfCancellationRequested();
            CheckCurrent(stage.Source);
            try
            {
                if (stage.Source.Original is null)
                {
                    File.Move(stage.Replacement, stage.Source.File);
                    stage.Created = true;
                    return;
                }
                File.Replace(stage.Replacement, stage.Source.File, stage.Backup);
            }
            catch (Exception error) when (error is IOException or UnauthorizedAccessException)
            {
                throw new IOException($"Could not write migrated XAML {stage.Source.File}. {error.Message}", error);
            }
            if (!File.ReadAllBytes(stage.Backup).AsSpan().SequenceEqual(stage.Source.Original))
                throw new IOException($"{stage.Source.File} changed during migration. Run the migration again.");
        }
    }

    private static void RemoveCreatedFile(MigrationStage stage)
    {
        if (!File.Exists(stage.Source.File)) return;
        EnsureOrdinaryFile(stage.Source.File);
        if (!File.ReadAllBytes(stage.Source.File).AsSpan().SequenceEqual(stage.Source.Updated))
            throw new IOException("The generated file changed and was retained.");
        File.Move(stage.Source.File, stage.Displaced);
        if (!File.ReadAllBytes(stage.Displaced).AsSpan().SequenceEqual(stage.Source.Updated))
        {
            File.Move(stage.Displaced, stage.Source.File);
            throw new IOException("The generated file changed during rollback and was retained.");
        }
        File.Delete(stage.Displaced);
    }

    private static void CheckCurrent(PreparedMigration source)
    {
        if (source.Original is null)
        {
            EnsureOrdinaryDirectory(new FileInfo(source.File).Directory!);
            if (File.Exists(source.File) || Directory.Exists(source.File))
                throw new IOException($"An existing file or folder blocks the generated source {source.File}.");
            return;
        }
        EnsureOrdinaryFile(source.File);
        if (!File.ReadAllBytes(source.File).AsSpan().SequenceEqual(source.Original))
            throw new IOException($"{source.File} changed during migration. Run the migration again.");
    }

    private static void RemoveTemporaryFile(string path)
    {
        try { File.Delete(path); }
        catch (Exception error) when (error is IOException or UnauthorizedAccessException)
        {
            Console.Error.WriteLine($"Could not remove the migration temporary file {path}. {error.Message}");
        }
    }
}
