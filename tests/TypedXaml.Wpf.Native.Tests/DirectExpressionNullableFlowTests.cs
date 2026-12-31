using System;
using System.Linq;
using Microsoft.CodeAnalysis;
using Microsoft.CodeAnalysis.CSharp;
using TypedXaml.Wpf.Core.Native;
using Xunit;

namespace TypedXaml.Wpf.Native.Tests;

public sealed class DirectExpressionNullableFlowTests
{
    [Theory]
    [InlineData(false, false)]
    [InlineData(false, true)]
    [InlineData(true, false)]
    [InlineData(true, true)]
    public void Guarded_conversions_keep_their_CSharp_proof_in_direct_expressions(bool profile, bool active)
    {
        const string owner = "global::__SharedDescriptors";
        var fixture = NativeTestSchema.Prepare("""
            <StackPanel>
                <TextBlock Text="{= Days is not null ? (int)Days : Other}" />
                <TextBlock Text="{= Days == null ? Other : (long)Days}" />
                <TextBlock Text="{= Ready ? (Days != null ? (int)Days : Other) : 0}" />
                <Button IsEnabled="{= Days is not null &amp;&amp; (int)Days > Other}" />
                <Button IsEnabled="{= Days is null || (int)Days > Other}" />
                <TextBlock Text="{= Payload is not null ? (int)Payload : Other}" />
                <TextBlock Text="{= (int)(Days is not null ? Days : Other)}" />
                <TextBlock Text="{= (int)(Payload is not null ? Payload : Other)}" />
                <TextBlock Text="{= Ready ? (long)Other : 0}" />
            </StackPanel>
            """, "local:Reading", extraSource: """
            namespace NativePrepareFixture;
            public sealed class Reading : Model
            {
                public int? Days { get; set; }
                public object? Payload { get; set; }
                public int Other { get; set; }
                public bool Ready { get; set; }
            }
            """, implicitExtensions: true, defines: ["DEBUG", profile ? "TYPEDXAML_WPF_BINDING_PROFILER" : "NO_PROFILE",
                active ? WpfNativeBindingCompiler.ActiveBranchesSymbol : "NO_BRANCHES"]);
        var compiler = new WpfNativeBindingCompiler(true, [], [], false, owner, null, implicitExtensions: true)
            { DirectBindings = true, DirectBindingsReport = true };
        var token = TestContext.Current.CancellationToken;
        var result = compiler.Prepare(fixture.Input, fixture.Compilation, fixture.Options, token);
        Assert.True(result.Success, string.Join(Environment.NewLine, result.Diagnostics));
        Assert.Equal(9, result.BindingExplanations.Length);
        Assert.All(result.BindingExplanations, explanation => Assert.Equal("Direct", explanation.Engine));
        if (active) Assert.Contains("inactive branches", result.BindingExplanations.Last().Message);

        var parse = (CSharpParseOptions)fixture.Compilation.SyntaxTrees.First().Options;
        var support = WpfNativeBindingCompiler.EmitSharedBindingSupport(owner, result.BindingSupport);
        var compilation = fixture.Compilation.AddSyntaxTrees(CSharpSyntaxTree.ParseText(result.GeneratedSource, parse),
            CSharpSyntaxTree.ParseText(support, parse));
        NativeFixture.AssertCompiles(compilation.WithOptions(compilation.Options.WithGeneralDiagnosticOption(ReportDiagnostic.Error)));
    }
}
