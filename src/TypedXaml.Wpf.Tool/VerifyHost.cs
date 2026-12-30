#nullable enable
using System;
using System.IO;
using System.Reflection;
using System.Reflection.Metadata;
using System.Reflection.Metadata.Ecma335;
using System.Reflection.PortableExecutable;
using System.Text.Json;

namespace TypedXaml.Wpf.Tool;

// MSBuild properties describe the requested configuration. Inspect the actual CLR
// entry point independently so an overridden StartupObject cannot launch the app.
internal static class VerifyHost
{
    private const string Namespace = "TypedXaml.Wpf.Diagnostics";
    private const string Host = "BindingScenarioHost";

    internal static bool SupportsProject(JsonElement properties, string framework)
    {
        string Value(string name) => properties.GetProperty(name).GetString() ?? "";
        bool IsTrue(string name) => Value(name).Equals("true", StringComparison.OrdinalIgnoreCase);
        var version = Value("TargetFrameworkVersion");
        return IsTrue("UsingMicrosoftNETSdk") && IsTrue("UseWPF") &&
            Value("OutputType").ToLowerInvariant() is "exe" or "winexe" &&
            Value("TargetFrameworkIdentifier") == ".NETCoreApp" && version.StartsWith('v') &&
            Version.TryParse(version.AsSpan(1), out var target) && target.Major >= 8 &&
            Value("TargetFramework").Equals(framework, StringComparison.OrdinalIgnoreCase) &&
            Value("Configuration") == "Debug";
    }

    internal static bool Matches(JsonElement properties, string framework, bool direct)
    {
        string? Value(string name) => properties.GetProperty(name).GetString();
        return SupportsProject(properties, framework) &&
            string.Equals(Value("TypedXamlBindingProfiler"), "true", StringComparison.OrdinalIgnoreCase) &&
            string.Equals(Value("TypedXamlDirectBindings"), direct.ToString(), StringComparison.OrdinalIgnoreCase) &&
            Value("_TypedXamlVerificationMode") == (direct ? "Direct" : "Wpf") && Value("StartupObject") == Namespace + "." + Host;
    }

    internal static bool InsideBuild(string root, string? path) =>
        !string.IsNullOrWhiteSpace(path) && Path.IsPathFullyQualified(path) &&
        Path.GetFullPath(path).StartsWith(Path.TrimEndingDirectorySeparator(root) + Path.DirectorySeparatorChar,
            StringComparison.OrdinalIgnoreCase);

    internal static bool IsIsolatedFile(string root, string path)
    {
        if (!InsideBuild(root, path)) return false;
        var file = new FileInfo(path);
        if (!file.Exists) return false;
        for (FileSystemInfo? current = file; current is not null;
             current = current is FileInfo f ? f.Directory : ((DirectoryInfo)current).Parent)
            if (current.Attributes.HasFlag(FileAttributes.ReparsePoint)) return false;
        return true;
    }

    internal static bool IsScenarioHost(Stream assembly)
    {
        using var pe = new PEReader(assembly, PEStreamOptions.LeaveOpen);
        if (!pe.HasMetadata || pe.PEHeaders.CorHeader is not { } header ||
            (header.Flags & CorFlags.NativeEntryPoint) != 0) return false;
        var handle = MetadataTokens.EntityHandle(header.EntryPointTokenOrRelativeVirtualAddress);
        if (handle.IsNil || handle.Kind != HandleKind.MethodDefinition) return false;
        var metadata = pe.GetMetadataReader();
        var method = metadata.GetMethodDefinition((MethodDefinitionHandle)handle);
        var type = metadata.GetTypeDefinition(method.GetDeclaringType());
        if (type.IsNested || metadata.GetString(type.Namespace) != Namespace || metadata.GetString(type.Name) != Host ||
            metadata.GetString(method.Name) != "Main" || (method.Attributes & MethodAttributes.Static) == 0) return false;
        // The shipped host has one synchronous int Main(string[] args).
        var signature = metadata.GetBlobReader(method.Signature);
        return signature.ReadSignatureHeader().RawValue == 0 && signature.ReadCompressedInteger() == 1 &&
            signature.ReadSignatureTypeCode() == SignatureTypeCode.Int32 &&
            signature.ReadSignatureTypeCode() == SignatureTypeCode.SZArray &&
            signature.ReadSignatureTypeCode() == SignatureTypeCode.String && signature.RemainingBytes == 0;
    }
}
