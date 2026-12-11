using System;
using System.Linq;
using System.Xml.Linq;
using Microsoft.CodeAnalysis.CSharp;
using Xunit;

namespace Wxsg.Native.Tests;

public sealed class NativeTypedCallTests
{
    private const string CallModel = """
        using System.ComponentModel;
        using System.Threading.Tasks;
        using System.Windows;
        using System.Windows.Controls;
        using System.Windows.Input;

        namespace NativePrepareFixture;

        public sealed class CallModel : INotifyPropertyChanged
        {
            public bool CanEdit => true;
            public string Selection => "Thermal camera";
            public event PropertyChangedEventHandler? PropertyChanged { add { } remove { } }
            public void Record(Button sender, RoutedEventArgs args) { }
            public Task SearchAsync(TextBox sender, KeyEventArgs args) => Task.CompletedTask;
            public ValueTask Remember(string equipment, int quantity) => default;
            public int Count() => 1;
        }
        """;

    [Theory]
    [InlineData("""<Button Click="{wx:Call Record(sender, args)}" />""", "Button", "Click", false)]
    [InlineData("""<TextBox KeyDown="{wx:Call SearchAsync(sender, args)}" />""", "TextBox", "KeyDown", false)]
    [InlineData("""<Button Click='{wx:Call Remember("camera, thermal", 2), When="CanEdit && Selection.Length > 0"}' />""", "Button", "Click", true)]
    public void Rewrites_a_valid_call_to_a_stock_event_and_compilable_partial_handler(
        string markup, string control, string eventName, bool guarded)
    {
        var fixture = NativeTestSchema.Prepare(markup.Replace("&&", "&amp;&amp;", StringComparison.Ordinal),
            dataType: "local:CallModel", extraSource: CallModel);
        Assert.True(fixture.Result.Success, string.Join(Environment.NewLine, fixture.Result.Diagnostics));
        Assert.Empty(fixture.Result.Diagnostics.Where(diagnostic => diagnostic.IsError));
        var document = XDocument.Parse(fixture.Result.PreparedXaml);
        var target = Assert.Single(document.Descendants(XName.Get(control, NativeTestSchema.Presentation)));
        var handler = Assert.IsType<XAttribute>(target.Attribute(eventName)).Value;
        Assert.Matches(@"^[A-Za-z_][A-Za-z0-9_]*$", handler);
        Assert.Contains(handler, fixture.Result.GeneratedSource, StringComparison.Ordinal);
        Assert.Equal(guarded, target.Attribute("IsEnabled") is not null);
        NativeFixture.AssertCompiles(fixture.Compilation.AddSyntaxTrees(CSharpSyntaxTree.ParseText(fixture.Result.GeneratedSource)));
    }

    [Theory]
    [InlineData("""<Button Click="{wx:Call Missing()}" />""", "local:CallModel")]
    [InlineData("""<TextBox KeyDown="{wx:Call Record(sender, args)}" />""", "local:CallModel")]
    [InlineData("""<Button Click="{wx:Call Count()}" />""", "local:CallModel")]
    [InlineData("""<Button Click="{wx:Call Record(sender, args)}" />""", null)]
    [InlineData("""<Button IsEnabled="False" Click="{wx:Call Record(sender, args), When=CanEdit}" />""", "local:CallModel")]
    [InlineData("""<Button Content="{wx:Call Record(sender, args)}" />""", "local:CallModel")]
    public void Rejects_an_unsupported_event_or_guard_in_authored_xaml(string markup, string? dataType)
    {
        var fixture = NativeTestSchema.Prepare(markup, dataType: dataType, extraSource: CallModel);
        fixture.AssertFailure("TX0233");
        var diagnostic = Assert.Single(fixture.Result.Diagnostics, item => item.Id == "TX0233" && item.IsError);
        Assert.Equal(NativeTestSchema.FilePath, diagnostic.FilePath);
    }
}
