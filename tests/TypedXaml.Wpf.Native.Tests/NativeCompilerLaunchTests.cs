using System;
using System.IO;
using TypedXaml.Wpf.Build.Tasks;
using Xunit;

namespace TypedXaml.Wpf.Native.Tests;

public sealed class NativeCompilerLaunchTests
{
    [Theory]
    [InlineData(0x8664, true)]
    [InlineData(0x014c, false)]
    [InlineData(0xaa64, false)]
    [InlineData(0x0200, false)]
    public void Only_a_proven_x64_child_host_selects_the_packaged_native_payload(int machine, bool expected)
    {
        using var files = new LaunchFiles();
        var host = files.Host("dotnet.exe", machine);
        var plan = files.Resolve(sdkHost: host);
        Assert.Equal(expected, plan.UsedReadyToRun);
        Assert.Equal(expected ? files.Native : files.Portable, plan.CompilerAssembly);
        Assert.Equal(host, plan.Executable);
    }

    [Theory]
    [InlineData("")]
    [InlineData("true")]
    public void Empty_and_true_enable_automatic_selection(string option)
    {
        using var files = new LaunchFiles();
        Assert.True(files.Resolve(option: option, sdkHost: files.Host("dotnet.exe")).UsedReadyToRun);
    }

    [Fact]
    public void Opt_out_and_non_windows_hosts_keep_the_portable_payload()
    {
        using var files = new LaunchFiles();
        var host = files.Host("dotnet.exe");
        Assert.False(files.Resolve(option: "false", sdkHost: host).UsedReadyToRun);
        Assert.False(files.Resolve(sdkHost: host, isWindows: false).UsedReadyToRun);
    }

    [Theory]
    [InlineData(null)]
    [InlineData("")]
    [InlineData("dotnet")]
    [InlineData("missing")]
    public void Unresolved_sdk_host_keeps_bare_dotnet_and_portable_payload(string? sdkHost)
    {
        using var files = new LaunchFiles();
        if (sdkHost == "missing") sdkHost = Path.Combine(files.Root, "missing.exe");
        var plan = files.Resolve(sdkHost: sdkHost);
        Assert.Equal("dotnet", plan.Executable);
        Assert.Equal(files.Portable, plan.CompilerAssembly);
        Assert.False(plan.UsedReadyToRun);
    }

    [Fact]
    public void Explicit_host_wins_over_the_sdk_host_without_changing_its_architecture()
    {
        using var files = new LaunchFiles();
        var explicitHost = files.Host("x86.exe", 0x014c);
        var plan = files.Resolve(explicitHost: explicitHost, sdkHost: files.Host("x64.exe"));
        Assert.Equal(explicitHost, plan.Executable);
        Assert.False(plan.UsedReadyToRun);
    }

    [Theory]
    [InlineData("dotnet")]
    [InlineData("missing")]
    public void Invalid_explicit_host_fails_instead_of_ignoring_the_override(string explicitHost)
    {
        using var files = new LaunchFiles();
        if (explicitHost == "missing") explicitHost = Path.Combine(files.Root, "missing.exe");
        var error = Assert.Throws<IOException>(() =>
            files.Resolve(explicitHost: explicitHost, sdkHost: files.Host("valid.exe")));
        Assert.Contains("DotNetHostPath", error.Message);
    }

    [Fact]
    public void Missing_native_payload_and_missing_portable_package_each_keep_portable_selection()
    {
        using var files = new LaunchFiles();
        var host = files.Host("dotnet.exe");
        File.Delete(files.Native);
        Assert.Equal(files.Portable, files.Resolve(sdkHost: host).CompilerAssembly);
        File.WriteAllText(files.Native, "native");
        File.Delete(files.Portable);
        var plan = files.Resolve(sdkHost: host);
        Assert.Equal(files.Portable, plan.CompilerAssembly);
        Assert.False(plan.UsedReadyToRun);
    }

    [Fact]
    public void A_custom_compiler_without_a_packaged_candidate_remains_selected()
    {
        using var files = new LaunchFiles();
        var custom = Path.Combine(files.Root, "custom.dll");
        File.WriteAllText(custom, "custom");
        var plan = NativeCompilerLaunch.Resolve(custom, "", "", "", files.Host("dotnet.exe"), true);
        Assert.Equal(custom, plan.CompilerAssembly);
        Assert.False(plan.UsedReadyToRun);
    }

    [Theory]
    [InlineData(0)]
    [InlineData(2)]
    [InlineData(63)]
    [InlineData(64)]
    [InlineData(69)]
    [InlineData(87)]
    public void Truncated_host_images_do_not_select_ready_to_run(int length)
    {
        using var files = new LaunchFiles();
        var host = files.Host("dotnet.exe");
        using (var stream = File.OpenWrite(host)) stream.SetLength(length);
        Assert.False(files.Resolve(sdkHost: host).UsedReadyToRun);
    }

    [Theory]
    [InlineData("mz")]
    [InlineData("pe")]
    [InlineData("negative-offset")]
    [InlineData("early-offset")]
    [InlineData("large-offset")]
    public void Invalid_host_signatures_and_offsets_do_not_select_ready_to_run(string damage)
    {
        using var files = new LaunchFiles();
        var host = files.Host("dotnet.exe");
        var bytes = File.ReadAllBytes(host);
        if (damage == "mz") bytes[0] = 0;
        else if (damage == "pe") bytes[64] = 0;
        else BitConverter.GetBytes(damage switch
        {
            "negative-offset" => -1,
            "early-offset" => 32,
            _ => int.MaxValue
        }).CopyTo(bytes, 0x3c);
        File.WriteAllBytes(host, bytes);
        var plan = files.Resolve(explicitHost: host, sdkHost: files.Host("other.exe"));
        Assert.Equal(host, plan.Executable);
        Assert.False(plan.UsedReadyToRun);
    }

    [Fact]
    public void Payload_selection_changes_identity_even_when_compiler_bytes_match()
    {
        using var files = new LaunchFiles();
        File.Copy(files.Portable, files.Native, true);
        var host = files.Host("dotnet.exe");
        var automatic = files.Resolve(sdkHost: host);
        var portable = files.Resolve(option: "false", sdkHost: host);
        Assert.NotEqual(automatic.Identity, portable.Identity);
        Assert.Equal(automatic.Identity, files.Resolve(sdkHost: host).Identity);
    }

    [Fact]
    public void Child_host_path_and_file_stamp_participate_in_identity()
    {
        using var files = new LaunchFiles();
        var host = files.Host("first.exe");
        var first = files.Resolve(sdkHost: host);
        Assert.NotEqual(first.Identity, files.Resolve(sdkHost: files.Host("second.exe")).Identity);
        File.SetLastWriteTimeUtc(host, File.GetLastWriteTimeUtc(host).AddSeconds(5));
        Assert.NotEqual(first.Identity, files.Resolve(sdkHost: host).Identity);
    }

    [Fact]
    public void Selected_compiler_hash_detects_same_length_and_timestamp_replacement()
    {
        using var files = new LaunchFiles();
        var host = files.Host("dotnet.exe");
        var first = files.Resolve(sdkHost: host);
        var timestamp = File.GetLastWriteTimeUtc(files.Native);
        File.WriteAllText(files.Native, "Native");
        File.SetLastWriteTimeUtc(files.Native, timestamp);
        Assert.NotEqual(first.Identity, files.Resolve(sdkHost: host).Identity);
    }

    [Fact]
    public void Invalid_ready_to_run_option_is_reported()
    {
        using var files = new LaunchFiles();
        Assert.Throws<ArgumentException>(() => files.Resolve(option: "sometimes"));
    }

    private sealed class LaunchFiles : IDisposable
    {
        private static readonly string TaskRoot = Path.Combine(Path.GetTempPath(), "wxsg-native-compiler-launch");

        internal LaunchFiles()
        {

            Root = Path.Combine(TaskRoot, Guid.NewGuid().ToString("N"));
            Directory.CreateDirectory(Root);
            Portable = Path.Combine(Root, "portable.dll");
            Native = Path.Combine(Root, "native.dll");
            File.WriteAllText(Portable, "portable");
            File.WriteAllText(Native, "native");
        }

        internal string Root { get; }
        internal string Portable { get; }
        internal string Native { get; }

        internal string Host(string name, int machine = 0x8664)
        {
            var path = Path.Combine(Root, name);
            var bytes = new byte[88];
            bytes[0] = 0x4d;
            bytes[1] = 0x5a;
            BitConverter.GetBytes(64).CopyTo(bytes, 0x3c);
            bytes[64] = 0x50;
            bytes[65] = 0x45;
            BitConverter.GetBytes((ushort)machine).CopyTo(bytes, 68);
            File.WriteAllBytes(path, bytes);
            return path;
        }

        internal NativeCompilerLaunch Resolve(string option = "", string explicitHost = "",
            string? sdkHost = null, bool isWindows = true) =>
            NativeCompilerLaunch.Resolve(Portable, Native, explicitHost, option, sdkHost, isWindows);

        public void Dispose()
        {
            var fullRoot = Path.GetFullPath(Root);
            var prefix = Path.GetFullPath(TaskRoot).TrimEnd(Path.DirectorySeparatorChar) + Path.DirectorySeparatorChar;
            if (!fullRoot.StartsWith(prefix, StringComparison.OrdinalIgnoreCase))
                throw new InvalidOperationException("Native launch test cleanup escaped its task directory.");
            Directory.Delete(fullRoot, true);
        }
    }
}
