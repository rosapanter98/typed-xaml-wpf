using System;
using Microsoft.CodeAnalysis;
using TypedXaml.Wpf.Core.Binding;
using Xunit;

namespace TypedXaml.Wpf.Native.Tests;

public sealed class NativeSnapshotScopeTests
{
    private const string ControlsSource = """
        namespace TypedXaml.Wpf.Controls;
        public sealed class LatestSnapshot<T> : System.ComponentModel.INotifyPropertyChanged where T : class
        {
            public event System.ComponentModel.PropertyChangedEventHandler PropertyChanged;
            public T Current { get; }
        }
        """;
    private static readonly MetadataReference Controls = NativeTestSchema.ControlReference("TypedXaml.Wpf.Controls", ControlsSource);
    private const string Model = """
        namespace NativePrepareFixture;
        public sealed class Dashboard : System.ComponentModel.INotifyPropertyChanged
        {
            public event System.ComponentModel.PropertyChangedEventHandler? PropertyChanged;
            public TypedXaml.Wpf.Controls.LatestSnapshot<Reading> Feed { get; } = new();
            public string ParentOnly => "";
            public Dashboard Nested => this;
        }
        public sealed record Reading(string Label, bool Online);
        """;

    private static NativeFixture Prepare(string body, bool direct = false, MetadataReference? controls = null) =>
        NativeTestSchema.Prepare(body, "local:Dashboard", extraSource: Model, reference: controls ?? Controls,
            implicitExtensions: true, directBindings: direct);

    [Theory]
    [InlineData("{Bind Feed.Current}")]
    [InlineData("{wx:Bind Path=Nested.Feed.Current, Mode=OneWay}")]
    public void Snapshot_children_and_siblings_have_independent_types(string binding)
    {
        var fixture = Prepare($$"""
            <StackPanel>
                <StackPanel DataContext="{{binding}}" Tag="{Bind Label}">
                    <TextBlock Text="{Bind Label}"/>
                    <TextBlock Text="{= Online ? Label : &quot;Offline&quot;}"/>
                    <TextBlock Text="{Binding ParentOnly}"/>
                </StackPanel>
                <TextBlock Text="{Bind ParentOnly}"/>
            </StackPanel>
            """);
        fixture.AssertSuccess(5);
        var token = TestContext.Current.CancellationToken;
        var warning = Assert.Single(WpfSemanticBinder.ValidateNativeBindingPaths(fixture.ParseOriginal(),
            fixture.Compilation, fixture.Input.Text, false, fixture.Result, token)).Diagnostic;
        Assert.Equal("TX0210", warning.Id);
        Assert.Contains("ParentOnly", warning.Message);
        Assert.Contains("Reading", warning.Message);
    }

    [Fact]
    public void Invalid_snapshot_leaf_reports_the_actual_model()
    {
        var result = Prepare("""<StackPanel DataContext="{Bind Feed.Current}"><TextBlock Text="{Bind Lable}"/></StackPanel>""");
        result.AssertFailure("TX0215");
        Assert.Contains(result.Result.Diagnostics, d => d.Message.Contains("Reading", StringComparison.Ordinal));
    }

    [Theory]
    [InlineData("{Binding Feed.Current}")]
    [InlineData("{Bind Feed.Current, Converter={StaticResource Convert}}")]
    [InlineData("{Bind Feed.Current, TargetNullValue=Other}")]
    public void Ambiguous_context_is_not_inferred(string binding)
    {
        var result = Prepare($$"""<Grid DataContext="{{binding}}"><TextBlock Text="{Bind Label}"/></Grid>""");
        Assert.Contains(result.Result.Diagnostics, d => d.IsError && d.Message.Contains("DataType", StringComparison.Ordinal));
    }

    [Fact]
    public void Foreign_assembly_and_explicit_scope_are_respected()
    {
        const string body = """<Grid DataContext="{Bind Feed.Current}"><TextBlock Text="{Bind Label}"/></Grid>""";
        var foreign = Prepare(body, controls: NativeTestSchema.ControlReference("Foreign.Controls", ControlsSource));
        Assert.Contains(foreign.Result.Diagnostics, d => d.IsError && d.Message.Contains("DataType", StringComparison.Ordinal));
        var declared = Prepare(body.Replace("<Grid ", "<Grid x:DataType=\"local:Dashboard\" "));
        declared.AssertFailure("TX0215");
        Assert.Contains(declared.Result.Diagnostics, d => d.Message.Contains("Dashboard", StringComparison.Ordinal));
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public void Immutable_leaf_and_inline_trigger_use_separate_snapshot_context(bool direct)
    {
        const string body = """
            <StackPanel>
                <TextBlock Text="{Bind ParentOnly}"/>
                <StackPanel DataContext="{Bind Feed.Current}">
                    <TextBlock Text="{Bind Label}">
                        <TextBlock.Style>
                            <Style TargetType="TextBlock">
                                <Style.Triggers>
                                    <DataTrigger Binding="{Bind Online}" Value="True">
                                        <Setter Property="Foreground" Value="Green"/>
                                    </DataTrigger>
                                </Style.Triggers>
                            </Style>
                        </TextBlock.Style>
                    </TextBlock>
                    <TextBlock Text="{= Online ? Label : &quot;Offline&quot;}"/>
                </StackPanel>
            </StackPanel>
            """;
        var fixture = Prepare(body, direct);
        fixture.AssertSuccess(5);
        Assert.Equal(direct, fixture.Result.PreparedXaml.Contains("__TxDirectTemplate_", StringComparison.Ordinal));
        Assert.Equal(direct, fixture.Result.PreparedXaml.Contains("__WXSG_DirectTriggers_", StringComparison.Ordinal));
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public void Immutable_holder_must_own_a_fixed_getter_only_feed(bool direct)
    {
        const string body = """<StackPanel DataContext="{Bind Feed.Current}"><TextBlock Text="{Bind Label}"/></StackPanel>""";
        var source = Model.Replace(" : System.ComponentModel.INotifyPropertyChanged", "");
        NativeFixture Bind(string model) => NativeTestSchema.Prepare(body, "local:Dashboard", extraSource: model,
            reference: Controls, implicitExtensions: true, directBindings: direct);
        Bind(source).AssertSuccess(2);
        Bind(source.Replace("Feed { get; }", "Feed { get; set; }")).AssertFailure("TX0215");
        Bind(source.Replace("Feed { get; } = new();", "Feed => new();")).AssertFailure("TX0215");
        Bind(source.Replace("Feed { get; } = new();", "Feed { get => new(); }")).AssertFailure("TX0215");
        Prepare(body.Replace("Bind Label", "Bind Label, Mode=OneWay"), direct).AssertFailure("TX0215");
    }
}
