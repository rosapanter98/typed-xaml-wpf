using System.IO;
using TypedXaml.Wpf.Compiler;
using Xunit;

namespace TypedXaml.Wpf.Native.Tests;

public sealed class GeneratorWorkerPolicyTests
{
    private const string Package = @"C:\packages\typedxaml.wpf\3.9.0";
    private const string Sdk = "System.Text.Json.SourceGeneration";
    private const string Json = Sdk + ".JsonSourceGenerator";
    private const string SdkToken = "CC7B13FFCD2DDD51";
    private const string Toolkit = "CommunityToolkit.Mvvm.SourceGenerators";

    private static GeneratorWorkerPolicy Policy(bool readyToRun = false) =>
        new(Path.Combine(Package, "buildTransitive", "native", readyToRun ? "win-x64" : "", "net8.0"));

    [Theory]
    [InlineData(10, false)]
    [InlineData(11, true)]
    public void Known_sdk_and_bundled_generators_can_share_a_worker_until_toolkit_is_seen(int major, bool readyToRun)
    {
        var policy = Policy(readyToRun);
        Assert.False(policy.SdkEligible);
        Assert.False(policy.ToolkitEligible);
        policy.Observe(Json, Sdk + ".dll", Sdk, major, SdkToken, null);
        foreach (var (name, generator) in new[]
        {
            ("TypedXaml.Wpf.Components", "WpfComponentGenerator"),
            ("TypedXaml.Wpf.Generator", "WpfXamlSourceGenerator")
        })
            policy.Observe(name + "." + generator, Path.Combine(Package, "tools", "netstandard2.0", name + ".dll"),
                name, 3, "", null);
        Assert.True(policy.SdkEligible);
        Assert.False(policy.ToolkitEligible);

        policy.Observe(Toolkit + ".ObservablePropertyGenerator", Toolkit + ".dll", Toolkit, 8, "4AFF67A105548EE2", "8.4.2.1");
        Assert.False(policy.SdkEligible);
        Assert.True(policy.ToolkitEligible);
        Assert.Null(policy.RejectedGenerator);
    }

    [Theory]
    [InlineData("Acme.Generator", "Acme", "Acme.dll", 10, SdkToken, null)]
    [InlineData(Json, Sdk, Sdk + ".dll", 12, SdkToken, null)]
    [InlineData(Json, Sdk, Sdk + ".dll", 11, "different", null)]
    [InlineData(Json, Sdk, "renamed.dll", 10, SdkToken, null)]
    [InlineData(Sdk + ".OtherGenerator", Sdk, Sdk + ".dll", 10, SdkToken, null)]
    [InlineData("TypedXaml.Wpf.Components.WpfComponentGenerator", "TypedXaml.Wpf.Components",
        @"C:\other\TypedXaml.Wpf.Components.dll", 3, "", null)]
    [InlineData(Toolkit + ".ObservablePropertyGenerator", Toolkit, Toolkit + ".dll", 8, "4AFF67A105548EE2", "8.4.1.0")]
    public void Unknown_generators_disqualify_both_automatic_scopes_even_between_known_peers(
        string generator, string name, string path, int major, string token, string? version)
    {
        var policy = Policy();
        policy.Observe(Json, Sdk + ".dll", Sdk, 10, SdkToken, null);
        policy.Observe(generator, path, name, major, token, version);
        policy.Observe(Toolkit + ".RelayCommandGenerator", Toolkit + ".dll", Toolkit, 8, "4AFF67A105548EE2", "8.4.2.1");
        Assert.False(policy.SdkEligible);
        Assert.False(policy.ToolkitEligible);
        Assert.Equal(generator + " in " + Path.GetFileName(path), policy.RejectedGenerator);
    }
}
