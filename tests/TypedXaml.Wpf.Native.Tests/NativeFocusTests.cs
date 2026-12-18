using System;
using System.Xml;
using System.Xml.Linq;
using Xunit;

namespace TypedXaml.Wpf.Native.Tests;

public sealed class NativeFocusTests
{
    private static readonly XNamespace TypedXaml = "urn:typed-xaml";
    private static readonly XNamespace Xaml = NativeTestSchema.Xaml;

    private const string FocusTypes = """
        namespace NativePrepareFixture;

        public sealed class FocusModel : Model
        {
            public bool IsEditing => false;
            public bool? OptionalEditing => false;
            public FocusModel Nested => this;
        }

        public sealed class SilentFocusModel
        {
            public bool IsEditing => false;
        }

        public sealed class FocusEditor : System.Windows.Controls.TextBox
        {
        }
        """;

    [Theory]
    [InlineData("Focus.When", "TextBox", "IsEditing")]
    [InlineData("FocusWhen", "local:FocusEditor", "Path=IsEditing")]
    public void Lowers_to_an_attached_binding_independent_of_the_page_default(
        string directive, string control, string path)
    {
        var fixture = Prepare($$"""
            <{{control}} x:Name="Editor" Focusable="False" Visibility="Hidden"
                wx:{{directive}}="{wx:Bind {{path}}}" />
            """, declarations: """wx:Scope.DefaultBindMode="OneTime" """);
        fixture.AssertSuccess(1);

        var prepared = XDocument.Parse(fixture.Result.PreparedXaml);
        var host = Assert.Single(prepared.Descendants(), element => (string?)element.Attribute(Xaml + "Name") == "Editor");
        Assert.Equal("False", (string?)host.Attribute("Focusable"));
        Assert.Equal("Hidden", (string?)host.Attribute("Visibility"));
        Assert.Null(host.Attribute(TypedXaml + directive));

        var focus = Assert.Single(host.Attributes(), attribute =>
            attribute.Name.NamespaceName == "clr-namespace:NativePrepareFixture" &&
            attribute.Name.LocalName.EndsWith(".When", StringComparison.Ordinal));
        Assert.StartsWith("{", focus.Value, StringComparison.Ordinal);
        Assert.DoesNotContain("wx:Bind", focus.Value, StringComparison.Ordinal);
        Assert.Contains("BindingMode.OneWay", fixture.Result.GeneratedSource, StringComparison.Ordinal);
        Assert.DoesNotContain("BindingMode.OneTime", fixture.Result.GeneratedSource, StringComparison.Ordinal);
        Assert.Contains("IsEditing", fixture.Result.GeneratedSource, StringComparison.Ordinal);
    }

    [Theory]
    [InlineData("{wx:Bind MissingFlag}")]
    [InlineData("{wx:Bind Count}")]
    [InlineData("{wx:Bind OptionalEditing}")]
    [InlineData("{wx:Bind Nested.IsEditing}")]
    [InlineData("{wx:Bind IsEditing, Mode=OneTime}")]
    [InlineData("{Binding IsEditing}")]
    public void Requires_one_direct_nonnullable_Boolean_path(string binding)
    {
        AssertFocusFailure(Prepare($$"""<TextBox wx:Focus.When="{{binding}}" />"""));
    }

    [Theory]
    [InlineData(null)]
    [InlineData("local:SilentFocusModel")]
    public void Requires_a_typed_notifying_source(string? dataType)
    {
        AssertFocusFailure(Prepare("""<TextBox wx:Focus.When="{wx:Bind IsEditing}" />""", dataType));
    }

    [Theory]
    [InlineData("""
        <UserControl.Resources>
          <TextBox x:Key="Editor" wx:Scope.DataType="local:FocusModel" wx:Focus.When="{wx:Bind IsEditing}" />
        </UserControl.Resources>
        """)]
    [InlineData("""
        <UserControl.Resources>
          <DataTemplate x:Key="Editor" wx:Scope.DataType="local:FocusModel">
            <TextBox wx:Focus.When="{wx:Bind IsEditing}" />
          </DataTemplate>
        </UserControl.Resources>
        """)]
    [InlineData("""
        <TextBlock>
          <Run wx:Focus.When="{wx:Bind IsEditing}" />
        </TextBlock>
        """)]
    public void Rejects_deferred_and_non_FrameworkElement_targets(string markup)
    {
        AssertFocusFailure(Prepare(markup));
    }

    [Fact]
    public void Reports_the_second_focus_declaration()
    {
        var fixture = Prepare("""
            <TextBox wx:Focus.When="{wx:Bind IsEditing}"
                     wx:FocusWhen="{wx:Bind IsEditing}" />
            """);
        AssertFocusFailure(fixture, directive: "FocusWhen");
    }

    [Fact]
    public void Reports_the_authored_property_element()
    {
        var fixture = Prepare("""
            <TextBox>
              <wx:Focus.When>{wx:Bind IsEditing}</wx:Focus.When>
            </TextBox>
            """);
        AssertFocusFailure(fixture, propertyElement: true);
    }

    private static NativeFixture Prepare(string body, string? dataType = "local:FocusModel", string declarations = "") =>
        NativeTestSchema.Prepare(body, dataType: dataType, declarations: declarations, extraSource: FocusTypes);

    private static void AssertFocusFailure(NativeFixture fixture, string directive = "Focus.When",
        bool propertyElement = false)
    {
        fixture.AssertFailure("TX0218");
        var document = XDocument.Parse(fixture.Input.Text, LoadOptions.SetLineInfo);
        var name = TypedXaml + directive;
        var authored = propertyElement
            ? (XObject)Assert.Single(document.Descendants(name))
            : Assert.Single(document.Descendants().Attributes(name));
        var location = (IXmlLineInfo)authored;
        Assert.Contains(fixture.Result.Diagnostics, diagnostic =>
            diagnostic.Id == "TX0218" && diagnostic.IsError && diagnostic.FilePath == fixture.Input.FilePath &&
            diagnostic.Line == location.LineNumber && diagnostic.Column == location.LinePosition);
    }
}
