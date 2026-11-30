using System;
using System.Globalization;
using System.IO;
using System.Security;
using System.Security.Cryptography;

namespace XamlToCSharpGenerator.Build.Tasks;

/// <summary>Resolves one child host and compiler payload for cache identity and process launch.</summary>
internal sealed class NativeCompilerLaunch
{
    private NativeCompilerLaunch(string executable, string compilerAssembly, bool usedReadyToRun)
    {
        Executable = executable;
        CompilerAssembly = compilerAssembly;
        UsedReadyToRun = usedReadyToRun;
        Identity = "native-compiler-launch-v1\n" + executable + "\n" + (executable == "dotnet" ? "unresolved" : FileStamp(executable)) + "\n" +
            compilerAssembly + "\n" + FileHash(compilerAssembly);
    }

    internal string Executable { get; }
    internal string CompilerAssembly { get; }
    internal bool UsedReadyToRun { get; }
    internal string Identity { get; }

    internal static NativeCompilerLaunch Resolve(string compilerAssembly, string readyToRunCompilerAssembly,
        string dotNetHostPath, string readyToRun) =>
        Resolve(compilerAssembly, readyToRunCompilerAssembly, dotNetHostPath, readyToRun,
            Environment.GetEnvironmentVariable("DOTNET_HOST_PATH"),
            Environment.OSVersion.Platform == PlatformID.Win32NT);

    internal static NativeCompilerLaunch Resolve(string compilerAssembly, string readyToRunCompilerAssembly,
        string dotNetHostPath, string readyToRun, string? sdkDotNetHostPath, bool isWindows)
    {
        var enabled = true;
        if (!string.IsNullOrWhiteSpace(readyToRun) && !bool.TryParse(readyToRun, out enabled))
            throw new ArgumentException("WpfXsgNativeReadyToRun must be true, false, or empty.", nameof(readyToRun));

        string executable;
        if (!string.IsNullOrWhiteSpace(dotNetHostPath))
        {
            if (!IsAbsolutePath(dotNetHostPath) || !File.Exists(dotNetHostPath))
                throw new IOException("Explicit DotNetHostPath must name an existing absolute host file: " + dotNetHostPath);
            executable = Path.GetFullPath(dotNetHostPath);
        }
        else
            executable = !string.IsNullOrWhiteSpace(sdkDotNetHostPath) &&
                IsAbsolutePath(sdkDotNetHostPath!) && File.Exists(sdkDotNetHostPath)
                ? Path.GetFullPath(sdkDotNetHostPath!) : "dotnet";

        var portable = string.IsNullOrEmpty(compilerAssembly) ? "" : Path.GetFullPath(compilerAssembly);
        var native = string.IsNullOrEmpty(readyToRunCompilerAssembly) ? "" : Path.GetFullPath(readyToRunCompilerAssembly);
        var useReadyToRun = enabled && isWindows && executable != "dotnet" &&
            File.Exists(portable) && File.Exists(native) && IsWindowsX64Host(executable);
        return new NativeCompilerLaunch(executable, useReadyToRun ? native : portable, useReadyToRun);
    }

    private static bool IsAbsolutePath(string path)
    {
        if (!Path.IsPathRooted(path)) return false;
        if (Path.DirectorySeparatorChar != '\\') return true;
        return path.Length >= 2 && path[0] == '\\' && path[1] == '\\' ||
            path.Length >= 3 && path[1] == ':' && (path[2] == '\\' || path[2] == '/');
    }

    private static bool IsWindowsX64Host(string path)
    {
        try
        {
            using var stream = File.OpenRead(path);
            if (stream.Length < 64) return false;
            using var reader = new BinaryReader(stream);
            if (reader.ReadUInt16() != 0x5a4d) return false;
            stream.Position = 0x3c;
            var offset = reader.ReadInt32();
            // Require the PE signature and complete COFF header before reading Machine.
            if (offset < 64 || offset > stream.Length - 24) return false;
            stream.Position = offset;
            return reader.ReadUInt32() == 0x00004550 && reader.ReadUInt16() == 0x8664;
        }
        catch (Exception error) when (error is IOException or UnauthorizedAccessException or SecurityException)
        {
            return false;
        }
    }

    private static string FileStamp(string path)
    {
        var info = new FileInfo(path);
        return info.Exists ? info.Length.ToString(CultureInfo.InvariantCulture) + "|" +
            info.LastWriteTimeUtc.Ticks.ToString(CultureInfo.InvariantCulture) : "unresolved";
    }

    private static string FileHash(string path)
    {
        if (!File.Exists(path)) return "missing";
        using var stream = File.OpenRead(path);
        using var hash = SHA256.Create();
        return BitConverter.ToString(hash.ComputeHash(stream)).Replace("-", string.Empty);
    }
}
