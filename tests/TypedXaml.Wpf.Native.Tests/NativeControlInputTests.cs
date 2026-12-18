using System;
using System.Linq;
using System.Xml.Linq;
using Microsoft.CodeAnalysis.CSharp;
using Xunit;

namespace TypedXaml.Wpf.Native.Tests;

public sealed class NativeControlInputTests
{
    private const string Source = """
        namespace NativePrepareFixture;
        public sealed class Search : System.ComponentModel.INotifyPropertyChanged
        {
            public event System.ComponentModel.PropertyChangedEventHandler? PropertyChanged;
            public System.Collections.ObjectModel.ObservableCollection<Row> Rows { get; } = new();
            public System.Collections.ObjectModel.ObservableCollection<Search> Groups { get; } = new();
            public System.Collections.ObjectModel.ObservableCollection<Row> Selection { get; } = new();
            public System.Collections.ObjectModel.ObservableCollection<string> Names { get; } = new();
            public System.Collections.ObjectModel.ReadOnlyObservableCollection<Row> Locked => new(Selection);
            public System.Collections.ObjectModel.ObservableCollection<int> Ids { get; } = new();
            public System.Collections.ObjectModel.ObservableCollection<long> LongIds { get; } = new();
            public System.Collections.Generic.List<Row> PlainList { get; } = new();
            public System.Windows.Input.ICommand FindCommand => throw new System.NotImplementedException();
            public bool Ready => true;
            public object? Current { get; set; }
            public System.Threading.Tasks.Task Find() => System.Threading.Tasks.Task.CompletedTask;
        }
        public sealed record Row(string Title);
        """;

    private static NativeFixture Prepare(string body, bool shorthand = false) =>
        NativeTestSchema.Prepare(body, "local:Search", extraSource: Source,
            implicitProperties: shorthand, implicitExtensions: shorthand);

    [Theory]
    [InlineData("wx:TextBox.Submit=\"{wx:Call Find(), When='Ready'}\"", false)]
    [InlineData("Submit=\"{Call Find(), When='Ready'}\"", true)]
    [InlineData("wx:TextBox.Submit='{wx:Bind FindCommand}'", false)]
    [InlineData("Submit='{Bind FindCommand}'", true)]
    public void Enter_reuses_the_typed_command_pipeline(string attribute, bool shorthand)
    {
        var fixture = Prepare("<TextBox " + attribute + " />", shorthand);
        fixture.AssertSuccess(1);
        AssertGenerated(fixture, "Submit");
    }

    [Theory]
    [InlineData("ListBox", "SelectionMode='Extended'", "{wx:Bind Selection}")]
    [InlineData("ListBox", "SelectionMode='Multiple'", "{Bind Selection, Mode=TwoWay}")]
    [InlineData("DataGrid", "SelectionUnit='FullRow'", "{wx:Bind Selection}")]
    public void Multiple_selection_uses_get_only_collection(string owner, string options, string value)
    {
        var fixture = Prepare($"<{owner} {options} ItemsSource='{{wx:Bind Rows}}' wx:{owner}.SelectedItems='{value}' />", true);
        fixture.AssertSuccess(2);
        AssertGenerated(fixture, "SelectedItems");
    }

    [Theory]
    [InlineData("ListBox", "SelectionMode='Extended'", "{Bind Selection}")]
    [InlineData("DataGrid", "SelectionUnit='FullRow'", "{wx:Bind Selection}")]
    public void Compact_selection_reuses_the_synchronization_behavior(string owner, string options, string value)
    {
        var fixture = Prepare($"<{owner} {options} ItemsSource='{{Bind Rows}}' SelectedItems='{value}' />", true);
        fixture.AssertSuccess(2);
        AssertGenerated(fixture, "SelectedItems");
    }

    [Fact]
    public void Compact_selection_preserves_stock_binding_and_checks_conflicts()
    {
        var stock = Prepare("<DataGrid SelectedItems='{Binding Selection}'/>", true);
        stock.AssertSuccess(0);
        Assert.Equal("{Binding Selection}", (string?)XDocument.Parse(stock.Result.PreparedXaml)
            .Descendants().Single(e => e.Name.LocalName == "DataGrid").Attribute("SelectedItems"));
        Prepare("<DataGrid SelectedItems='{Bind Selection}' wx:DataGrid.SelectedItems='{Bind Selection}'/>", true)
            .AssertFailure("TX0218");
        Prepare("<ListBox SelectionMode='Single' SelectedItems='{Bind Selection}'/>", true).AssertFailure("TX0218");
        Prepare("<DataGrid ItemsSource='{Bind Rows}' SelectedItems='{Bind Names}'/>", true).AssertFailure("TX0218");
    }

    [Theory]
    [InlineData("{wx:Bind Current}")]
    [InlineData("{wx:Bind Current, Mode=TwoWay}")]
    public void Tree_selection_and_scroll_following_can_share_a_helper(string value)
    {
        var fixture = Prepare($"""
            <StackPanel>
              <TreeView wx:TreeView.SelectedItem="{value}" />
              <ScrollViewer wx:ScrollViewer.AutoScroll="True" />
            </StackPanel>
            """);
        fixture.AssertSuccess(1);
        AssertGenerated(fixture, "SelectedItem");
        AssertGenerated(fixture, "AutoScroll");
    }

    [Theory]
    [InlineData("OneWay")]
    [InlineData("OneTime")]
    public void Tree_selection_respects_the_read_only_scope(string mode)
    {
        var fixture = NativeTestSchema.Prepare("<TreeView wx:TreeView.SelectedItem='{wx:Bind Ready}' />",
            "local:Search", extraSource: Source, declarations: $"wx:Scope.DefaultBindMode='{mode}'");
        fixture.AssertSuccess(1);
        Assert.Contains("BindingMode." + mode, fixture.Result.GeneratedSource);
    }

    [Fact]
    public void Tree_selection_requires_a_writable_property_by_default() =>
        Prepare("<TreeView wx:TreeView.SelectedItem='{wx:Bind Ready}' />").AssertFailure("TX0215");

    [Fact]
    public void Stock_bindings_keep_their_paths_and_controls_can_share_the_helper()
    {
        var fixture = Prepare("""
            <StackPanel>
              <TextBox wx:TextBox.Submit="{Binding FindCommand}" wx:TextBox.SelectAllOnFocus="True" />
              <ListBox SelectionMode="Multiple" wx:ListBox.SelectedItems="{Binding Selection}" />
              <DataGrid wx:DataGrid.SelectedItems="{Binding Selection}" />
              <TreeView wx:TreeView.SelectedItem="{Binding Current}" />
            </StackPanel>
            """);
        Assert.True(fixture.Result.Success, string.Join(Environment.NewLine, fixture.Result.Diagnostics));
        Assert.Equal(0, fixture.Result.BindingCount);
        NativeFixture.AssertCompiles(fixture.Compilation.AddSyntaxTrees(CSharpSyntaxTree.ParseText(fixture.Result.GeneratedSource)));
        var attributes = XDocument.Parse(fixture.Result.PreparedXaml).Descendants().Attributes().ToArray();
        Assert.Equal(2, attributes.Count(a => a.Value == "{Binding Selection}"));
        Assert.Contains(attributes, a => a.Value == "{Binding FindCommand}");
        Assert.Contains(attributes, a => a.Value == "{Binding Current}");
    }

    [Theory]
    [InlineData("<TreeView wx:TreeView.SelectedItem='Current' />")]
    [InlineData("<TreeView wx:TreeView.SelectedItem='{wx:Bind Current, Mode=OneWayToSource}' />")]
    [InlineData("<TreeView wx:TreeView.SelectedItem='{Binding Current, Mode=OneWayToSource}' />")]
    [InlineData("<ListBox wx:TreeView.SelectedItem='{wx:Bind Current}' />")]
    [InlineData("<ScrollViewer wx:ScrollViewer.AutoScroll='sometimes' />")]
    [InlineData("<ListBox wx:ScrollViewer.AutoScroll='True' />")]
    [InlineData("<TextBox wx:TextBox.Submit='Find' />")]
    [InlineData("<TextBox wx:TextBox.Submit='{wx:Bind Ready}' />")]
    [InlineData("<Button wx:TextBox.Submit='{wx:Call Find()}' />")]
    [InlineData("<DataGrid wx:ListBox.SelectedItems='{wx:Bind Selection}' />")]
    [InlineData("<ListBox SelectionMode='Single' wx:ListBox.SelectedItems='{wx:Bind Selection}' />")]
    [InlineData("<DataGrid SelectionUnit='Cell' wx:DataGrid.SelectedItems='{wx:Bind Selection}' />")]
    [InlineData("<DataGrid wx:DataGrid.SelectedItems='{wx:Bind Locked}' />")]
    [InlineData("<DataGrid wx:DataGrid.SelectedItems='{wx:Bind PlainList}' />")]
    [InlineData("<ListBox SelectionMode='Multiple' ItemsSource='{wx:Bind Ids}' wx:ListBox.SelectedItems='{wx:Bind LongIds}' />")]
    [InlineData("<DataGrid wx:DataGrid.SelectedItems='{wx:Bind Names}' ItemsSource='{wx:Bind Rows}' />")]
    [InlineData("<ListBox wx:ListBox.SelectedItems='{wx:Call Find()}' />")]
    public void Invalid_control_inputs_report_the_original_attribute(string markup)
    {
        var fixture = Prepare(markup);
        fixture.AssertFailure("TX0218");
        Assert.Contains(fixture.Result.Diagnostics, d => d.FilePath == fixture.Input.FilePath && d.Line == 2);
    }

    [Theory]
    [InlineData("ListBox", "SelectionMode='Multiple' ItemsSource='{wx:Bind Groups[0].Rows}'")]
    [InlineData("DataGrid", "wx:DataGrid.RowType='local:Row'")]
    public void Selection_checks_the_resolved_row_type(string owner, string source)
    {
        string Markup(string property) =>
            $"<{owner} wx:{owner}.SelectedItems='{{wx:Bind {property}}}' {source} />";

        var invalid = Prepare(Markup("Names"));
        invalid.AssertFailure("TX0218");
        Assert.Contains(invalid.Result.Diagnostics, d => d.Message.Contains("cannot add rows", StringComparison.Ordinal));
        Assert.True(Prepare(Markup("Selection")).Result.Success);
    }

    [Fact]
    public void Missing_selection_member_is_a_typed_binding_error() =>
        Prepare("<DataGrid wx:DataGrid.SelectedItems='{wx:Bind Selction}' />").AssertFailure("TX0215");

    private static void AssertGenerated(NativeFixture fixture, string property)
    {
        var attributes = XDocument.Parse(fixture.Result.PreparedXaml).Descendants().Attributes();
        var attribute = Assert.Single(attributes, a => a.Name.LocalName.EndsWith("." + property, StringComparison.Ordinal));
        Assert.Equal("clr-namespace:NativePrepareFixture", attribute.Name.NamespaceName);
    }
}
