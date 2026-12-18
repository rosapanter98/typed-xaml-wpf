using System;
using System.Linq;
using System.Xml.Linq;
using Microsoft.CodeAnalysis.CSharp;
using Xunit;

namespace TypedXaml.Wpf.Native.Tests;

public sealed class NativeRowActionTests
{
    private const string Source = """
        namespace NativePrepareFixture;
        public sealed class Search : System.ComponentModel.INotifyPropertyChanged
        {
            public event System.ComponentModel.PropertyChangedEventHandler? PropertyChanged;
            public System.Collections.ObjectModel.ObservableCollection<Loan> Rows { get; } = new();
            public System.Collections.ObjectModel.ObservableCollection<Search> Groups { get; } = new();
            public System.Collections.ObjectModel.ObservableCollection<int> Numbers { get; } = new();
            public System.Windows.Input.ICommand OpenCommand => throw new System.NotImplementedException();
            public bool Enabled => true;
            public void Open(Loan item) { }
            public void Select(int number) { }
            public System.Threading.Tasks.ValueTask Edit(string title) => default;
        }
        public sealed record Loan(string Title, bool Ready);
        """;

    private static NativeFixture Prepare(string body, bool shorthand = false) =>
        NativeTestSchema.Prepare(body, "local:Search", extraSource: Source,
            implicitProperties: shorthand, implicitExtensions: shorthand);

    [Theory]
    [InlineData("ListBox", "DoubleClick", "Open(Item)", false)]
    [InlineData("DataGrid", "RowDoubleClick", "Open(Item)", true)]
    [InlineData("ListBox", "DoubleClick", "Edit(Item.Title)", true)]
    [InlineData("DataGrid", "RowDoubleClick", "Edit(Item.Title)", false)]
    public void Row_actions_bind_the_actual_item_and_guard(string owner, string property, string call, bool shorthand)
    {
        var prefix = shorthand ? "" : "wx:";
        var attribute = shorthand ? property : "wx:" + owner + "." + property;
        var fixture = Prepare($$"""
            <{{owner}} {{attribute}}="{{{prefix}}Call {{call}}, When='Enabled &amp;&amp; Item.Ready'}"
                       ItemsSource="{{{prefix}}Bind Rows}" />
            """, shorthand);
        fixture.AssertSuccess(2);
        var action = Assert.Single(XDocument.Parse(fixture.Result.PreparedXaml).Descendants().Attributes(),
            a => a.Name.LocalName.EndsWith("." + property, StringComparison.Ordinal));
        Assert.Equal("clr-namespace:NativePrepareFixture", action.Name.NamespaceName);
    }

    [Theory]
    [InlineData("<ListBox wx:ListBox.DoubleClick='{wx:Call Open(Item)}' ItemsSource='{wx:Bind Groups[0].Rows}' />", 2)]
    [InlineData("<DataGrid wx:DataGrid.RowDoubleClick='{wx:Call Open(Item)}' wx:DataGrid.RowType='local:Loan' />", 1)]
    [InlineData("<ListBox ItemsSource='{wx:Bind Numbers}' wx:ListBox.DoubleClick='{wx:Call Select(Item)}' />", 2)]
    [InlineData("<ListBox wx:ListBox.DoubleClick='{wx:Bind OpenCommand}' />", 1)]
    public void Row_type_is_available_after_source_resolution(string markup, int count) =>
        Prepare(markup).AssertSuccess(count);

    [Theory]
    [InlineData("<ListBox ItemsSource='{wx:Bind Rows}' wx:ListBox.DoubleClick='{wx:Call Select(Item)}' />", "TX0233")]
    [InlineData("<DataGrid ItemsSource='{wx:Bind Rows}' wx:DataGrid.RowDoubleClick='{wx:Call Open(Item.Missing)}' />", "TX0233")]
    [InlineData("<ListBox wx:ListBox.DoubleClick='{wx:Call Open(Item)}' />", "TX0218")]
    [InlineData("<ListBox wx:DataGrid.RowDoubleClick='{Binding Command}' />", "TX0218")]
    [InlineData("<Grid wx:ListBox.ScrollToSelection='True' />", "TX0218")]
    [InlineData("<TextBlock wx:TextBlock.AutoToolTip='Sometimes' />", "TX0218")]
    [InlineData("<TextBox wx:TextBox.ClearButton='True' ClearButton='False' />", "TX0218")]
    [InlineData("<TextBox wx:TextBlock.Selectable='True' />", "TX0218")]
    [InlineData("<TextBlock wx:TextBlock.Selectable='Sometimes' />", "TX0218")]
    [InlineData("<UserControl wx:Window.RememberPlacement='True' />", "TX0218")]
    [InlineData("<Window wx:Window.RememberPlacement='{Binding Save}' />", "TX0218")]
    public void Invalid_row_and_control_markup_reports_the_view(string markup, string id)
    {
        var fixture = Prepare(markup, true);
        fixture.AssertFailure(id);
        Assert.Contains(fixture.Result.Diagnostics, error => error.FilePath == fixture.Input.FilePath && error.Line == 2);
    }

    [Theory]
    [InlineData("TextBox", "ClearButton")]
    [InlineData("TextBlock", "AutoToolTip")]
    [InlineData("ScrollViewer", "AutoScroll")]
    [InlineData("TextBlock", "Selectable")]
    [InlineData("Window", "RememberPlacement")]
    [InlineData("ListBox", "ScrollToSelection")]
    public void Shorthand_requires_the_switch_and_emits_only_the_requested_helper(string control, string feature)
    {
        var body = $"<{control} {feature}='True' />";
        var enabled = Prepare(body, true);
        Assert.True(enabled.Result.Success, string.Join(Environment.NewLine, enabled.Result.Diagnostics));
        NativeFixture.AssertCompiles(enabled.Compilation.AddSyntaxTrees(CSharpSyntaxTree.ParseText(enabled.Result.GeneratedSource)));
        foreach (var name in new[] { "ClearButton", "ScrollToSelection", "AutoScroll", "AutoToolTip", "DoubleClick", "Selectable", "RememberPlacement", "Searchable" })
            Assert.Equal(name == feature, enabled.Result.GeneratedSource.Contains("Get" + name + "(", StringComparison.Ordinal));
        var disabled = Prepare(body);
        Assert.Equal("True", (string?)XDocument.Parse(disabled.Result.PreparedXaml).Descendants()
            .Single(e => e.Name.LocalName == control).Attribute(feature));
    }
}
