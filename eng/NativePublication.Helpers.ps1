#requires -Version 7.0
# Independent verifier for the package's on-disk publication format; no store API is used.

function Get-TypedXamlDiagnosticCodePattern([string]$Code) {
    # These helpers also run against previously released packages.
    if ($Code -cmatch '^TX[0-9]{4}$') { return '(?:TX|WXSG)' + $Code.Substring(2) }
    return [regex]::Escape($Code)
}

function Read-WxsgPublicationXml([byte[]]$Bytes) {
    $settings = [Xml.XmlReaderSettings]::new()
    $settings.DtdProcessing = [Xml.DtdProcessing]::Prohibit
    $settings.XmlResolver = $null
    $stream = [IO.MemoryStream]::new($Bytes, $false)
    $reader = $null
    try {
        $reader = [Xml.XmlReader]::Create($stream, $settings)
        $document = [Xml.XmlDocument]::new()
        $document.XmlResolver = $null
        $document.Load($reader)
        return ,$document
    } finally {
        if ($reader) { $reader.Dispose() }
        $stream.Dispose()
    }
}

function Get-WxsgPublicationHash([byte[]]$Bytes, [IO.Stream]$Stream) {
    $algorithm = [Security.Cryptography.SHA256]::Create()
    try {
        $hash = if ($Stream) { $algorithm.ComputeHash($Stream) } else { $algorithm.ComputeHash($Bytes) }
        return [BitConverter]::ToString($hash).Replace('-', '')
    } finally { $algorithm.Dispose() }
}

function Resolve-WxsgPublicationDependency([string]$Path, [string]$ContentRoot) {
    if (-not [IO.Path]::IsPathFullyQualified($Path)) { throw [IO.InvalidDataException]::new('Publication dependency paths must be absolute.') }
    try { $full = [IO.Path]::GetFullPath($Path) }
    catch [ArgumentException] { throw [IO.InvalidDataException]::new('Invalid publication dependency path.', $_.Exception) }
    if (-not $full.StartsWith($ContentRoot + [IO.Path]::DirectorySeparatorChar, [StringComparison]::OrdinalIgnoreCase)) {
        throw [IO.InvalidDataException]::new('A publication dependency escaped native-content.')
    }
    # Do not follow a reparse point out of the immutable content directory.
    $current = $full
    while ($current.Length -ge $ContentRoot.Length) {
        try { $attributes = [IO.File]::GetAttributes($current) }
        catch [IO.FileNotFoundException] { throw [IO.InvalidDataException]::new('Publication dependency is missing.', $_.Exception) }
        catch [IO.DirectoryNotFoundException] { throw [IO.InvalidDataException]::new('Publication dependency directory is missing.', $_.Exception) }
        if (($attributes -band [IO.FileAttributes]::ReparsePoint) -ne 0) {
            throw [IO.InvalidDataException]::new('Publication dependencies cannot traverse reparse points.')
        }
        if ($current.Equals($ContentRoot, [StringComparison]::OrdinalIgnoreCase)) { break }
        $current = [IO.Path]::GetDirectoryName($current)
    }
    return $full
}

function Read-WxsgCommittedPublication([string]$Path, [string]$WxsgRoot, [string[]]$RecordPaths) {
    if (([IO.File]::GetAttributes($Path) -band [IO.FileAttributes]::ReparsePoint) -ne 0) { throw [IO.InvalidDataException]::new('Publication records cannot be reparse points.') }
    $bytes = [IO.File]::ReadAllBytes($Path)
    if ($bytes.Length -ge 3 -and $bytes[0] -eq 0xEF -and $bytes[1] -eq 0xBB -and $bytes[2] -eq 0xBF) {
        throw [IO.InvalidDataException]::new('Publication records must be UTF-8 without a BOM.')
    }
    $utf8 = [Text.UTF8Encoding]::new($false, $true)
    $text = $utf8.GetString($bytes)
    $commit = [regex]::Match($text, '\n<!-- WXSG-COMMIT:(?<hash>[0-9A-Fa-f]{64}) -->\n\z')
    if (-not $commit.Success) { throw [IO.InvalidDataException]::new('Publication record has no complete commit marker.') }
    $xmlBytes = $utf8.GetBytes($text.Substring(0, $commit.Index))
    if ((Get-WxsgPublicationHash -Bytes $xmlBytes) -cne $commit.Groups['hash'].Value) {
        throw [IO.InvalidDataException]::new('Publication commit hash does not match its XML bytes.')
    }
    $document = Read-WxsgPublicationXml $xmlBytes
    $root = $document.DocumentElement
    if ($root.Name -cne 'NativeOutputs' -or $root.NamespaceURI -ne '' -or $root.GetAttribute('SchemaVersion') -cne '2' -or
        $root.GetAttribute('InputSignature') -notmatch '^[0-9A-Fa-f]{64}$') { throw [IO.InvalidDataException]::new('Invalid v2 publication metadata.') }
    $content = Join-Path $WxsgRoot 'native-content'
    $dependencies = [Collections.Generic.Dictionary[string, object]]::new([StringComparer]::OrdinalIgnoreCase)
    $state = [Xml.XmlDocument]::new()
    $stateRoot = $state.CreateElement('NativePreparationState')
    $stateRoot.SetAttribute('InputSignature', $root.GetAttribute('InputSignature'))
    [void]$state.AppendChild($stateRoot)
    foreach ($node in $root.ChildNodes) {
        if ($node -isnot [Xml.XmlElement]) { continue }
        if ($node.NamespaceURI -ne '' -or $node.Name -cnotin @('Page','Source','File','Warning')) { throw [IO.InvalidDataException]::new('Unknown publication entry.') }
        if ($node.Name -cne 'File') { continue }
        $file = Resolve-WxsgPublicationDependency $node.GetAttribute('Path') $content
        if ($dependencies.ContainsKey($file)) { throw [IO.InvalidDataException]::new('Duplicate publication dependency.') }
        $length = 0L; $ticks = 0L
        if ($node.GetAttribute('SHA256') -notmatch '^[0-9A-Fa-f]{64}$' -or
            -not [long]::TryParse($node.GetAttribute('Length'), [Globalization.NumberStyles]::None, [Globalization.CultureInfo]::InvariantCulture, [ref]$length) -or
            -not [long]::TryParse($node.GetAttribute('UtcTicks'), [Globalization.NumberStyles]::None, [Globalization.CultureInfo]::InvariantCulture, [ref]$ticks) -or
            $length -lt 0 -or $ticks -lt 0 -or $ticks -gt [DateTime]::MaxValue.Ticks) { throw [IO.InvalidDataException]::new('Invalid dependency hash, length or timestamp.') }
        try { $stream = [IO.File]::Open($file, [IO.FileMode]::Open, [IO.FileAccess]::Read, [IO.FileShare]::Read) }
        catch [IO.FileNotFoundException] { throw [IO.InvalidDataException]::new('Publication dependency is missing.', $_.Exception) }
        catch [IO.DirectoryNotFoundException] { throw [IO.InvalidDataException]::new('Publication dependency directory is missing.', $_.Exception) }
        try {
            if ($node.GetAttribute('Length') -cne $stream.Length.ToString([Globalization.CultureInfo]::InvariantCulture) -or
                $node.GetAttribute('UtcTicks') -cne [IO.File]::GetLastWriteTimeUtc($file).Ticks.ToString([Globalization.CultureInfo]::InvariantCulture) -or
                (Get-WxsgPublicationHash -Stream $stream) -cne $node.GetAttribute('SHA256')) { throw [IO.InvalidDataException]::new('Publication dependency bytes or metadata changed.') }
        } finally { $stream.Dispose() }
        $dependencies.Add($file, $node)
        $entry = $state.CreateElement('File')
        $entry.SetAttribute('Path', $file)
        $entry.SetAttribute('Signature', "$length|$ticks")
        [void]$stateRoot.AppendChild($entry)
    }
    $context = Resolve-WxsgPublicationDependency $root.GetAttribute('ContextSourcePath') $content
    $inputs = Resolve-WxsgPublicationDependency $root.GetAttribute('ContextManifestPath') $content
    if (-not $dependencies.ContainsKey($context) -or -not $dependencies.ContainsKey($inputs) -or
        -not [IO.Path]::GetDirectoryName($context).Equals([IO.Path]::GetDirectoryName($inputs), [StringComparison]::OrdinalIgnoreCase) -or
        [IO.Path]::GetFileName($context) -cne 'native.context.g.cs' -or [IO.Path]::GetFileName($inputs) -cne 'native.inputs.xml') {
        throw [IO.InvalidDataException]::new('Declared context files must be the adjacent native.context.g.cs/native.inputs.xml pair.')
    }
    $references = [Collections.Generic.HashSet[string]]::new([StringComparer]::OrdinalIgnoreCase)
    [void]$references.Add($context); [void]$references.Add($inputs)
    $inputDocument = Read-WxsgPublicationXml ([IO.File]::ReadAllBytes($inputs))
    $inputRoot = $inputDocument.DocumentElement
    if ($inputRoot.Name -cne 'NativeCompilation' -or $inputRoot.NamespaceURI -ne '' -or
        $inputRoot.GetAttribute('PublicationSchemaVersion') -cne '2' -or
        [IO.Path]::GetFullPath($inputRoot.GetAttribute('ContextSourcePath')) -ine $context) {
        throw [IO.InvalidDataException]::new('Publication context does not identify its declared carrier.')
    }
    foreach ($attribute in @('ProjectDirectory','IntermediateDirectory')) {
        $declared = $root.GetAttribute($attribute)
        $actual = $inputRoot.GetAttribute($attribute)
        if (-not [IO.Path]::IsPathFullyQualified($declared) -or -not [IO.Path]::IsPathFullyQualified($actual) -or
            [IO.Path]::GetFullPath($declared).TrimEnd('\','/') -ine [IO.Path]::GetFullPath($actual).TrimEnd('\','/')) {
            throw [IO.InvalidDataException]::new('Publication context project paths do not match the committed owner.')
        }
    }
    if ([IO.Path]::GetFullPath($root.GetAttribute('IntermediateDirectory')).TrimEnd('\','/') -ine
        [IO.Path]::GetDirectoryName($WxsgRoot).TrimEnd('\','/')) { throw [IO.InvalidDataException]::new('Publication intermediate identity does not match its storage pivot.') }
    foreach ($attribute in @('ProjectName','AssemblyName')) {
        if ([string]::IsNullOrWhiteSpace($root.GetAttribute($attribute)) -or
            $root.GetAttribute($attribute) -cne $inputRoot.GetAttribute($attribute)) {
            throw [IO.InvalidDataException]::new('Publication context project identity does not match its committed owner.')
        }
    }
    $expectedCarrier = [Text.UTF8Encoding]::new($false).GetBytes('// <auto-generated/>' + [string][char]10)
    if ((Get-WxsgPublicationHash -Bytes ([IO.File]::ReadAllBytes($context))) -cne (Get-WxsgPublicationHash -Bytes $expectedCarrier)) {
        throw [IO.InvalidDataException]::new('Publication context carrier is not the declared empty C# carrier.')
    }
    foreach ($entry in $root.SelectNodes('Page | Source')) {
        $file = Resolve-WxsgPublicationDependency $entry.GetAttribute('Path') $content
        if (-not $dependencies.ContainsKey($file) -or -not $references.Add($file)) { throw [IO.InvalidDataException]::new('Page/Source is missing from dependencies or duplicates a reference.') }
    }
    if ($references.Count -ne $dependencies.Count) { throw [IO.InvalidDataException]::new('Dependency coverage must equal Page/Source references and the context pair.') }
    [pscustomobject]@{
        Version = 2; Document = $document; ManifestPath = $Path; ContextPath = $context; InputsPath = $inputs
        InputSignature = $root.GetAttribute('InputSignature'); Root = (Join-Path $WxsgRoot 'native'); StorageRoot = $WxsgRoot
        OwnedFiles = @(@($dependencies.Keys) + @($Path)); DependencyFiles = @($dependencies.Keys)
        StatePath = $Path; StateDocument = $state; RecordPaths = $RecordPaths
    }
}

function Read-WxsgPublication {
    [CmdletBinding()]
    param([Parameter(Mandatory)][string]$WxsgRoot)
    if (-not [IO.Path]::IsPathFullyQualified($WxsgRoot)) { throw [ArgumentException]::new('WxsgRoot must be absolute.') }
    $WxsgRoot = [IO.Path]::GetFullPath($WxsgRoot).TrimEnd('\','/')
    $native = Join-Path $WxsgRoot 'native'
    # Missing dependencies make a record incomplete; other I/O/access failures propagate.
    $files = [IO.Directory]::GetFiles($native)
    $records = [string[]]@($files | Where-Object { [IO.Path]::GetFileName($_) -cmatch '^publication_[0-9A-F]{16}\.xml$' })
    [Array]::Sort($records, [StringComparer]::Ordinal)
    for ($i = $records.Count - 1; $i -ge 0; $i--) {
        try { return Read-WxsgCommittedPublication $records[$i] $WxsgRoot $records }
        catch [IO.InvalidDataException] { continue }
        catch [Xml.XmlException] { continue }
        catch [Text.DecoderFallbackException] { continue }
    }
    $legacy = Join-Path $native 'outputs.xml'
    if ($files -inotcontains $legacy) { throw [IO.InvalidDataException]::new('No valid committed publication or legacy outputs.xml exists.') }
    $document = Read-WxsgPublicationXml ([IO.File]::ReadAllBytes($legacy))
    if ($document.DocumentElement.Name -cne 'NativeOutputs') { throw [IO.InvalidDataException]::new('Invalid legacy output manifest.') }
    $statePath = Join-Path $native 'preparation.state.xml'
    $state = Read-WxsgPublicationXml ([IO.File]::ReadAllBytes($statePath))
    if ($state.DocumentElement.Name -cne 'NativePreparationState') { throw [IO.InvalidDataException]::new('Invalid legacy preparation state.') }
    $dependencies = @($document.SelectNodes('/NativeOutputs/Page | /NativeOutputs/Source | /NativeOutputs/File') |
        ForEach-Object { [IO.Path]::GetFullPath($_.GetAttribute('Path')) } | Where-Object { $_ -ine $legacy } | Sort-Object -Unique)
    [pscustomobject]@{
        Version = 1; Document = $document; ManifestPath = $legacy; ContextPath = (Join-Path $WxsgRoot 'native.context.g.cs')
        InputsPath = (Join-Path $WxsgRoot 'native.inputs.xml'); InputSignature = $state.DocumentElement.GetAttribute('InputSignature')
        Root = $native; StorageRoot = $WxsgRoot; OwnedFiles = @($dependencies + @($legacy,$statePath))
        DependencyFiles = $dependencies; StatePath = $statePath; StateDocument = $state; RecordPaths = $records
    }
}

function Get-CscPeerTimings([string]$Log, [string[]]$ProjectPatterns, [string[]]$ExpectedGenerators) {
    $content = Get-Content -LiteralPath $Log -Raw
    $task = '(?ms)^Task "Csc"\r?\n(?<Output>(?:(?!^Task "Csc"\r?$).)*?)^Done executing task "Csc"\.\r?\n^Done building target "CoreCompile" in project "(?<Project>[^"]+)"\.'
    $cscTasks = [regex]::Matches($content, $task)
    foreach ($project in $ProjectPatterns) {
        $reportedTasks = @($cscTasks | Where-Object { $_.Groups['Project'].Value -clike $project })
        if ($reportedTasks.Count -ne 1) { throw "Expected one Csc report for $project. See $Log." }
        $output = $reportedTasks[0].Groups['Output'].Value
        $headers = [regex]::Matches($output, '(?m)^[ \t]*Total generator execution time: (?<Total>\d+\.\d+) seconds\.\r?$')
        if ($headers.Count -ne 1) { throw "Expected one generator timing table in the Csc report for $project." }
        $timing = $headers[0]
        $table = $output.Substring($timing.Index + $timing.Length)
        $row = '(?m)^[ \t]*(?<Seconds><?\d+\.\d+)[ \t]+<?\d+[ \t]+(?<Name>[\w.]+)[ \t]*\r?$'
        $generators = @(foreach ($item in [regex]::Matches($table, $row)) {
            $name = $item.Groups['Name'].Value
            if ($name -cin $ExpectedGenerators) {
                [pscustomobject]@{ Name = $name; ReportedSeconds = $item.Groups['Seconds'].Value }
            }
        })
        if ($generators.Count -ne $ExpectedGenerators.Count -or
            @($generators.Name | Sort-Object -Unique).Count -ne $ExpectedGenerators.Count) {
            throw "The Csc report for $project did not contain exactly one row for each observed peer generator."
        }
        [pscustomobject]@{
            Project = $reportedTasks[0].Groups['Project'].Value
            TotalGeneratorSeconds = $timing.Groups['Total'].Value
            ComparablePeerGenerators = $generators
        }
    }
}
