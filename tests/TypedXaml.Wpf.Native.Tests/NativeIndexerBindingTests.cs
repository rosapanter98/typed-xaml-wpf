using System;
using Xunit;

namespace TypedXaml.Wpf.Native.Tests;

public sealed class NativeIndexerBindingTests
{
    private const string Model = """
        using System.Collections.Generic;
        using System.Collections.ObjectModel;
        using System.ComponentModel;

        namespace NativePrepareFixture
        {
            public sealed class Checkout : INotifyPropertyChanged
            {
                public ObservableCollection<Checkout> Rows { get; } = new();
                public Dictionary<string, Checkout> Bins { get; } = new();
                public string[] Codes { get; } = new string[2];
                public ReadOnlyCollection<string> FrozenCodes { get; } = new(new string[2]);
                public string[][] Nested { get; } = new string[2][];
                public IReadOnlyList<string> InterfaceCodes => Codes;
                public OverloadedCodes Overloaded { get; } = new();
                public InitCodes InitOnly { get; } = new();
                public string Name { get; set; } = "draft";
                public event PropertyChangedEventHandler? PropertyChanged { add {} remove {} }
            }

            public sealed class OverloadedCodes
            {
                public string this[int? key] => "nullable";
                public string this[int key] => "integer";
                public string this[object key] => "object";
                public string this[string key] => "string";
            }

            public sealed class InitCodes
            {
                public string this[int key] { get => "initial"; init { } }
            }
        }
        """;

    [Theory]
    [InlineData("Rows[0].Name, Mode=TwoWay", "(0).(1).(2)")]
    [InlineData("Bins[&quot;overflow&quot;].Name", "(0).(1).(2)")]
    [InlineData("Bins[&quot;101&quot;].Name", "(0).(1).(2)")]
    [InlineData("Bins[&quot;row, west]&quot;].Name", "(0).(1).(2)")]
    [InlineData("Codes[1], Mode=TwoWay", "(0).(1).(2)")]
    [InlineData("Nested[0][1]", "(0).(1).(2).(3)")]
    [InlineData("Overloaded[0], Mode=OneWay", "(0).(1).(2)")]
    [InlineData("Overloaded[&quot;overflow&quot;], Mode=OneWay", "(0).(1).(2)")]
    public void Uses_compiled_property_and_indexer_steps(string binding, string format)
    {
        var fixture = Prepare(binding);
        fixture.AssertSuccess(1);
        Assert.Contains("PropertyPath(\"" + format + "\"", fixture.Result.GeneratedSource, StringComparison.Ordinal);
        if (binding == "Rows[0].Name, Mode=TwoWay")
            Assert.Contains("new __WXSG_WritableProperty", fixture.Result.GeneratedSource, StringComparison.Ordinal);
        if (binding.StartsWith("Bins[", StringComparison.Ordinal))
            Assert.Contains("new __WXSG_ObservedProperty", fixture.Result.GeneratedSource, StringComparison.Ordinal);
    }

    [Fact]
    public void String_key_keeps_its_csharp_escapes_in_the_emitted_parameter()
    {
        var fixture = Prepare("""Bins[&quot;east\\rack\&quot;&quot;].Name""");
        fixture.AssertSuccess(1);
        Assert.Contains("""__source["east\\rack\""]""", fixture.Result.GeneratedSource, StringComparison.Ordinal);
    }

    [Fact]
    public void Indexer_can_follow_an_explicit_source_dependency_property()
    {
        var fixture = NativeTestSchema.Prepare(
            "<StackPanel><TextBox x:Name=\"Editor\" /><TextBlock Text=\"{wx:Bind Text[0], ElementName=Editor}\" /></StackPanel>",
            dataType: null);
        fixture.AssertSuccess(1);
        Assert.Contains("PropertyPath(\"Text.(0).(1)\"", fixture.Result.GeneratedSource, StringComparison.Ordinal);
    }

    [Theory]
    [InlineData("Rows[0].Missing", "Missing")]
    [InlineData("Rows[&quot;first&quot;].Name", "int")]
    [InlineData("Bins[0].Name", "string")]
    [InlineData("Rows[0,1].Name", "single nonnegative integer")]
    [InlineData("Rows[^1].Name", "single nonnegative integer")]
    [InlineData("Rows[Name].Name", "double-quoted")]
    [InlineData("Rows[(1 + 2)].Name", "double-quoted")]
    [InlineData("FrozenCodes[0], Mode=TwoWay", "public, non-init setter")]
    [InlineData("InterfaceCodes[0]", "concrete CLR type")]
    [InlineData("InitOnly[0], Mode=TwoWay", "public, non-init setter")]
    public void Reports_unsupported_keys_and_paths_in_the_original_xaml(string binding, string message)
    {
        var fixture = Prepare(binding);
        fixture.AssertFailure("TX0215");
        Assert.Contains(fixture.Result.Diagnostics, diagnostic => diagnostic.Id == "TX0215" &&
            diagnostic.FilePath == fixture.Input.FilePath && diagnostic.Message.Contains(message, StringComparison.Ordinal));
    }

    [Fact]
    public void An_init_only_indexer_can_be_read_but_cannot_write_to_a_stock_editable_default()
    {
        var editable = Prepare("InitOnly[0], Mode=Default");
        editable.AssertFailure("TX0215");
        Assert.Contains(editable.Result.Diagnostics, diagnostic => diagnostic.Id == "TX0215" &&
            diagnostic.Message.Contains("public, non-init setter", StringComparison.Ordinal) &&
            diagnostic.Message.Contains("Use Mode=OneWay to display the value", StringComparison.Ordinal));

        var display = Prepare("InitOnly[0], Mode=OneWay");
        display.AssertSuccess(1);
        Assert.Contains("__source[0]", display.Result.GeneratedSource, StringComparison.Ordinal);
        Assert.DoesNotContain("new __WXSG_WritableProperty", display.Result.GeneratedSource, StringComparison.Ordinal);
    }

    [Fact]
    public void An_indexed_data_context_starts_with_a_typed_observer()
    {
        var fixture = NativeTestSchema.Prepare("<TextBlock Text=\"{wx:Bind [0]}\" />",
            dataType: "local:OverloadedCodes", extraSource: Model);
        fixture.AssertSuccess(1);
        Assert.Contains("PropertyPath(\"(0).(1)\", new __WXSG_ObservedProperty<global::NativePrepareFixture.OverloadedCodes,",
            fixture.Result.GeneratedSource, StringComparison.Ordinal);
    }

    private static NativeFixture Prepare(string binding) =>
        NativeTestSchema.Prepare("<TextBox Text=\"{wx:Bind " + binding + "}\" />", dataType: "local:Checkout", extraSource: Model);
}
