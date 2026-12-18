using System;
using System.Linq;
using System.Xml.Linq;
using TypedXaml.Wpf.Core.Binding;
using Xunit;

namespace TypedXaml.Wpf.Native.Tests;

public class NativeOrdinaryBindingAdviceTests
{
    private static readonly XNamespace Presentation = NativeTestSchema.Presentation;
    private static readonly XNamespace Xaml = NativeTestSchema.Xaml;

    [Theory]
    [InlineData(" ")]
    [InlineData("&#x20;")]
    public void Native_keeps_literal_binding_text_and_reports_only_the_authored_binding(string space)
    {
        const string ancestor = "{Binding DataContext.Name, RelativeSource={RelativeSource AncestorType=ListBox}, x:DataType=local:RowModel}";
        var fixture = NativeTestSchema.Prepare($$$"""
            <StackPanel>
              <TextBlock Text="{{{space}}}{Binding LiteralMissing}" />
              <TextBlock Text="{{{space}}}{{{ancestor}}}" />
              <TextBlock Text="{{{space}}}{Binding Source={x:Type ui:SourceLabel}}" />
              <TextBlock Text="&#123;Binding ActualMissing}" />
            </StackPanel>
            """, declarations: "xmlns:ui=\"urn:native-tests:controls\"");
        fixture.AssertSuccess(0);
        var texts = XDocument.Parse(fixture.Result.PreparedXaml).Descendants(Presentation + "TextBlock")
            .Select(element => (string?)element.Attribute("Text")).ToArray();
        Assert.Equal(new[] { " {Binding LiteralMissing}", " " + ancestor, " {Binding Source={x:Type ui:SourceLabel}}", "{Binding ActualMissing}" }, texts);

        var issue = Assert.Single(WpfSemanticBinder.ValidateNativeBindingPaths(fixture.ParseOriginal(), fixture.Compilation,
            TestContext.Current.CancellationToken));
        Assert.Equal("TX0210", issue.Id);
        Assert.False(issue.IsError);
        Assert.Contains("ActualMissing", issue.Message, StringComparison.Ordinal);
        Assert.Equal(NativeTestSchema.FilePath, issue.FilePath);
        Assert.Equal(6, issue.Line);
        Assert.Equal(14, issue.Column);
    }

    [Theory]
    [InlineData("{wx:Self PlacementTarget.DataContext}", "{Binding PlacementTarget.DataContext, RelativeSource={RelativeSource Self}}")]
    [InlineData("{alias:Self Path=PlacementTarget, Converter={StaticResource C}, ConverterParameter='a,b'}",
        "{Binding Path=PlacementTarget, Converter={StaticResource C}, ConverterParameter='a,b', RelativeSource={RelativeSource Self}}")]
    [InlineData("{wx:Self Mode=OneTime}", "{Binding Mode=OneTime, RelativeSource={RelativeSource Self}}")]
    [InlineData("{wx:Self}", "{Binding RelativeSource={RelativeSource Self}}")]
    [InlineData("{}{wx:Self}", "{}{wx:Self}")]
    [InlineData("{wx:TemplatedParent DataContext.Title}",
        "{Binding DataContext.Title, RelativeSource={RelativeSource TemplatedParent}}")]
    [InlineData("{alias:TemplatedParent Path=DataContext.Title, Mode=TwoWay, FallbackValue='closed'}",
        "{Binding Path=DataContext.Title, Mode=TwoWay, FallbackValue='closed', RelativeSource={RelativeSource TemplatedParent}}")]
    public void Native_relative_source_shorthand_uses_the_same_wpf_binding(string authored, string expected)
    {
        var fixture = NativeTestSchema.Prepare($"""<Popup DataContext="{authored}" />""", dataType: null,
            declarations: "xmlns:alias=\"urn:typed-xaml\"");
        var native = NativeTestSchema.Prepare($"""<Popup DataContext="{expected}" />""", dataType: null,
            declarations: "xmlns:alias=\"urn:typed-xaml\"");
        fixture.AssertSuccess(0);
        native.AssertSuccess(0);
        Assert.Equal<XNode>(
            XDocument.Parse(native.Result.PreparedXaml),
            XDocument.Parse(fixture.Result.PreparedXaml),
            XNode.EqualityComparer);
    }

    [Fact]
    public void Native_self_shorthand_pins_both_types_when_the_default_namespace_is_shadowed()
    {
        var fixture = NativeTestSchema.Prepare("""
            <p:Popup xmlns="urn:other" xmlns:p="http://schemas.microsoft.com/winfx/2006/xaml/presentation"
                     DataContext="{wx:Self PlacementTarget.DataContext}" />
            """);
        fixture.AssertSuccess(0);
        var prepared = XDocument.Parse(fixture.Result.PreparedXaml).Root!.Element(Presentation + "Popup")!;
        var attribute = prepared.Attribute("DataContext")!;
        var prefix = attribute.Value[1..attribute.Value.IndexOf(':')];
        Assert.Equal(Presentation, prepared.GetNamespaceOfPrefix(prefix));
        Assert.Equal($"{{{prefix}:Binding PlacementTarget.DataContext, RelativeSource={{{prefix}:RelativeSource Self}}}}", attribute.Value);
    }

    [Theory]
    [InlineData("Self", "Source=other")]
    [InlineData("Self", "ElementName=Other")]
    [InlineData("Self", "RelativeSource={RelativeSource Self}")]
    [InlineData("Self", "x:DataType=local:Model")]
    [InlineData("TemplatedParent", "ElementName=Other")]
    [InlineData("TemplatedParent", "RelativeSource={RelativeSource Self}")]
    public void Native_relative_source_shorthand_reports_competing_source_options(string mode, string option)
    {
        var fixture = NativeTestSchema.Prepare($"<Popup DataContext=\"{{wx:{mode} Tag, {option}}}\" />");
        fixture.AssertFailure("TX0202");
        var error = Assert.Single(fixture.Result.Diagnostics);
        Assert.Equal(NativeTestSchema.FilePath, error.FilePath);
        Assert.Equal(2, error.Line);
        Assert.Equal(8, error.Column);
    }

    [Theory]
    [InlineData("PlacementTarget.DataContext", false)]
    [InlineData("PlacmentTarget.DataContext", true)]
    public void Native_self_shorthand_preserves_the_stock_self_path_advice(string path, bool warns)
    {
        var fixture = NativeTestSchema.Prepare($"<Popup DataContext=\"{{wx:Self {path}}}\" />", dataType: null);
        fixture.AssertSuccess(0);
        var original = fixture.ParseOriginal();
        var diagnostics = WpfSemanticBinder.ValidateNativeBindingPaths(original, fixture.Compilation, TestContext.Current.CancellationToken);
        if (!warns)
        {
            Assert.Empty(diagnostics);
            return;
        }
        var warning = Assert.Single(diagnostics);
        Assert.Equal("TX0219", warning.Id);
        Assert.Equal(2, warning.Line);
        Assert.Equal(8, warning.Column);
        Assert.False(warning.IsError);
    }

    [Theory]
    [InlineData("DisplayMemberPath", "local:Catalog", "Rows")]
    [InlineData("SelectedValuePath", "local:Catalog", "Rows")]
    [InlineData("DisplayMemberPath", "local:SelectorModel", "Catalog.Rows")]
    [InlineData("SelectedValuePath", "local:SelectorModel", "Catalog.Rows")]
    public void Selector_advice_defers_when_stock_ItemsSource_can_read_a_hidden_collection(
        string selector, string declaredType, string itemsPath)
    {
        var fixture = NativeTestSchema.Prepare(
            $"<ListBox ItemsSource='{{Binding {itemsPath}}}' {selector}='RuntimeOnly' />",
            dataType: declaredType, extraSource: """
                namespace NativePrepareFixture;
                public sealed class SelectorModel { public Catalog Catalog { get; } = new RuntimeCatalog(); }
                public class Catalog { public DeclaredRow[] Rows { get; } = []; }
                public sealed class RuntimeCatalog : Catalog { public new ActualRow[] Rows { get; } = []; }
                public sealed class DeclaredRow { }
                public sealed class ActualRow { public string RuntimeOnly => "actual"; }
                """);
        fixture.AssertSuccess(0);
        var diagnostics = WpfSemanticBinder.ValidateNativeBindingPaths(fixture.ParseOriginal(), fixture.Compilation,
            TestContext.Current.CancellationToken);
        Assert.Empty(diagnostics);
    }

    [Theory]
    [InlineData("ComboBox", "DisplayMemberPath", "Rows", "Detail.Nmae", true)]
    [InlineData("ComboBox", "DisplayMemberPath", "Rows", "Detail.Name", false)]
    [InlineData("ListBox", "SelectedValuePath", "Array", "Misspelled", true)]
    [InlineData("ListView", "SelectedValuePath", "Rows", "Id", false)]
    [InlineData("ComboBox", "DisplayMemberPath", "Rows", "Hidden", true)]
    [InlineData("ComboBox", "DisplayMemberPath", "Rows", "Detail[0]", false)]
    [InlineData("ComboBox", "DisplayMemberPath", "DynamicRows", "Nmae", false)]
    [InlineData("ComboBox", "DisplayMemberPath", "OpenRows", "Nmae", false)]
    [InlineData("ComboBox", "DisplayMemberPath", "Rows, Converter={StaticResource Converter}", "Nmae", false)]
    [InlineData("ComboBox", "DisplayMemberPath", "Rows, FallbackValue={StaticResource Rows}", "Nmae", false)]
    [InlineData("ComboBox", "DisplayMemberPath", "Rows, Source={StaticResource Source}", "Nmae", false)]
    [InlineData("ComboBox", "DisplayMemberPath", "Rows, Mode=OneWayToSource", "Nmae", false)]
    [InlineData("local:CustomCombo", "DisplayMemberPath", "Rows", "Nmae", false)]
    public void Native_selector_item_path_advice_preserves_the_authored_binding(
        string control, string property, string binding, string path, bool warns)
    {
        var fixture = NativeTestSchema.Prepare(
            $"<{control} ItemsSource=\"{{Binding {binding}}}\" {property}=\"{path}\" />",
            dataType: "local:SelectionModel", extraSource: """
                namespace NativePrepareFixture
                {
                    public sealed class CustomCombo : System.Windows.Controls.ComboBox { }
                    public sealed class SelectionModel
                    {
                        public System.Collections.Generic.IReadOnlyList<Row> Rows { get; set; } = null!;
                        public Row[] Array => System.Array.Empty<Row>();
                        public System.Collections.Generic.IEnumerable<object> DynamicRows => Rows;
                        public System.Collections.Generic.IEnumerable<OpenRow> OpenRows => System.Array.Empty<OpenRow>();
                    }
                    public sealed class Row
                    {
                        public int Id => 0;
                        public RowDetail Detail { get; } = new RowDetail();
                        public string Hidden { private get; set; } = "";
                    }
                    public sealed class RowDetail { public string Name => ""; }
                    public class OpenRow { }
                }
                """);
        fixture.AssertSuccess(0);
        var prepared = XDocument.Parse(fixture.Result.PreparedXaml).Root!.Elements().Single();
        Assert.Equal(path, (string?)prepared.Attribute(property));
        Assert.Equal("{Binding " + binding + "}", (string?)prepared.Attribute("ItemsSource"));

        var original = fixture.ParseOriginal();
        var diagnostics = WpfSemanticBinder.ValidateNativeBindingPaths(original, fixture.Compilation, TestContext.Current.CancellationToken);
        Assert.Empty(WpfSemanticBinder.ValidateBindingPaths(original, fixture.Compilation, TestContext.Current.CancellationToken));
        if (!warns)
        {
            Assert.Empty(diagnostics);
            return;
        }

        var warning = Assert.Single(diagnostics);
        Assert.Equal("TX0230", warning.Id);
        Assert.False(warning.IsError);
        var authored = original.RootObject.ChildObjects.Single().PropertyAssignments
            .Single(assignment => assignment.PropertyName == property);
        Assert.Equal(authored.Line, warning.Line);
        Assert.Equal(authored.Column, warning.Column);
        Assert.Contains(property + " '" + path + "'", warning.Message, StringComparison.Ordinal);
    }

    [Theory]
    [InlineData("ComboBox", "SelectedItem", "Name", "", "TX0224")]
    [InlineData("ComboBox", "SelectedItem", "Name", ", Mode=Default", "TX0224")]
    [InlineData("ComboBox", "SelectedItem", "Name", ", Mode=OneWay", null)]
    [InlineData("ComboBox", "SelectedItem", "Name", ", Mode=TwoWay", "TX0210")]
    [InlineData("ComboBox", "SelectedItem", "Writable", "", null)]
    [InlineData("ComboBox", "SelectedItem", "Missing", "", "TX0210")]
    [InlineData("ComboBox", "Tag", "Name", "", null)]
    [InlineData("local:CustomCombo", "SelectedItem", "Name", "", null)]
    [InlineData("TabControl", "SelectedValue", "Name", "", "TX0224")]
    [InlineData("DataGrid", "SelectedItem", "Name", ", Mode=Default", "TX0224")]
    [InlineData("DataGrid", "SelectedItem", "Name", ", Mode=OneWay", null)]
    [InlineData("Calendar", "SelectedDate", "ReadOnlyDate", "", "TX0224")]
    [InlineData("TextBox", "Text", "Name", "", "TX0224")]
    [InlineData("TextBox", "Text", "Name", ", Mode=Default, UpdateSourceTrigger=PropertyChanged", "TX0224")]
    [InlineData("TextBox", "Text", "Name", ", Mode=OneWay, UpdateSourceTrigger=PropertyChanged", null)]
    [InlineData("TextBox", "Text", "Name", ", Mode=TwoWay", "TX0210")]
    [InlineData("TextBox", "Text", "Writable", ", UpdateSourceTrigger=PropertyChanged", null)]
    [InlineData("TextBox", "Text", "Missing", "", "TX0210")]
    [InlineData("TextBox", "Tag", "Name", "", null)]
    [InlineData("TextBlock", "Text", "Name", "", null)]
    [InlineData("local:CustomTextBox", "Text", "Name", "", null)]
    [InlineData("CheckBox", "IsChecked", "ReadOnlyFlag", "", "TX0224")]
    [InlineData("CheckBox", "IsChecked", "ReadOnlyFlag", ", Mode=Default", "TX0224")]
    [InlineData("CheckBox", "IsChecked", "ReadOnlyFlag", ", Mode=OneWay", null)]
    [InlineData("CheckBox", "IsChecked", "ReadOnlyFlag", ", Mode=TwoWay", "TX0210")]
    [InlineData("CheckBox", "IsChecked", "WritableFlag", "", null)]
    [InlineData("CheckBox", "IsChecked", "UnknownFlag", "", "TX0210")]
    [InlineData("CheckBox", "Tag", "ReadOnlyFlag", "", null)]
    [InlineData("local:CustomCheckBox", "IsChecked", "ReadOnlyFlag", "", null)]
    [InlineData("ToggleButton", "IsChecked", "ReadOnlyFlag", "", "TX0224")]
    [InlineData("ToggleButton", "IsChecked", "ReadOnlyFlag", ", Mode=OneWay", null)]
    [InlineData("ToggleButton", "IsChecked", "WritableFlag", "", null)]
    [InlineData("local:CustomToggleButton", "IsChecked", "ReadOnlyFlag", "", null)]
    [InlineData("MenuItem", "IsChecked", "ReadOnlyFlag", "", "TX0224")]
    [InlineData("MenuItem", "IsChecked", "ReadOnlyFlag", ", Mode=OneWay", null)]
    [InlineData("MenuItem", "IsChecked", "ReadOnlyFlag", ", Mode=TwoWay", "TX0210")]
    [InlineData("MenuItem", "IsChecked", "WritableFlag", "", null)]
    [InlineData("local:CustomMenuItem", "IsChecked", "ReadOnlyFlag", "", null)]
    [InlineData("Popup", "IsOpen", "ReadOnlyFlag", "", "TX0224")]
    [InlineData("ContextMenu", "IsOpen", "ReadOnlyFlag", ", Mode=Default", "TX0224")]
    [InlineData("ToolTip", "IsOpen", "ReadOnlyFlag", "", "TX0224")]
    [InlineData("Popup", "IsOpen", "ReadOnlyFlag", ", Mode=OneWay", null)]
    [InlineData("ContextMenu", "IsOpen", "WritableFlag", "", null)]
    [InlineData("local:CustomToolTip", "IsOpen", "ReadOnlyFlag", "", null)]
    [InlineData("DataGridRow", "IsSelected", "ReadOnlyFlag", "", "TX0224")]
    [InlineData("Border", "Selector.IsSelected", "ReadOnlyFlag", "", "TX0224")]
    [InlineData("Border", "Selector.IsSelected", "ReadOnlyFlag", ", Mode=Default", "TX0224")]
    [InlineData("Border", "Selector.IsSelected", "ReadOnlyFlag", ", Mode=OneWay", null)]
    [InlineData("Border", "Selector.IsSelected", "ReadOnlyFlag", ", Mode=TwoWay", "TX0210")]
    [InlineData("Border", "Selector.IsSelected", "WritableFlag", "", null)]
    [InlineData("local:CustomBorder", "Selector.IsSelected", "ReadOnlyFlag", "", null)]
    [InlineData("Border", "Selector.IsSelected", "Nested.ReadOnlyFlag", "", "TX0224")]
    [InlineData("Border", "Selector.IsSelected", "Polymorphic.ReadOnlyFlag", "", null)]
    [InlineData("TextBox", "Text", "Nested.Name", "", "TX0224")]
    [InlineData("TextBox", "Text", "Polymorphic.Name", "", null)]
    public void NativeDefaultBindingMode_AdvisesOnlyForKnownStockTarget(
        string control, string property, string path, string options, string? expected)
    {
        var binding = "{Binding " + path + options + "}";
        var fixture = NativeTestSchema.Prepare("<" + control + " " + property + "=\"" + binding + "\" />",
            dataType: "local:SelectionModel", extraSource: """
                namespace NativePrepareFixture
                {
                    public sealed class CustomCombo : System.Windows.Controls.ComboBox { }
                    public sealed class CustomTextBox : System.Windows.Controls.TextBox { }
                    public sealed class CustomCheckBox : System.Windows.Controls.CheckBox { }
                    public sealed class CustomToggleButton : System.Windows.Controls.Primitives.ToggleButton { }
                    public sealed class CustomMenuItem : System.Windows.Controls.MenuItem { }
                    public sealed class CustomToolTip : System.Windows.Controls.ToolTip { }
                    public sealed class CustomBorder : System.Windows.Controls.Border { }
                    public class BaseSelectionModel
                    {
                        public bool ReadOnlyFlag => true;
                        public string Name => "Read-only";
                    }
                    public sealed class DerivedSelectionModel : BaseSelectionModel
                    {
                        public new bool ReadOnlyFlag { get; set; }
                        public new string Name { get; set; } = "";
                    }
                    public sealed class SelectionModel
                    {
                        public string Name => "Read-only";
                        public string? Writable { get; set; }
                        public System.DateTime? ReadOnlyDate => null;
                        public bool ReadOnlyFlag => true;
                        public bool WritableFlag { get; set; }
                        public SelectionModel Nested => this;
                        public BaseSelectionModel Polymorphic => new DerivedSelectionModel();
                    }
                }
                """);
        fixture.AssertSuccess(0);
        var prepared = XDocument.Parse(fixture.Result.PreparedXaml).Root!.Elements().Single();
        Assert.Equal(binding, (string?)prepared.Attribute(property));

        var original = fixture.ParseOriginal();
        var diagnostics = WpfSemanticBinder.ValidateNativeBindingPaths(original, fixture.Compilation, TestContext.Current.CancellationToken);
        if (expected is null)
        {
            Assert.Empty(diagnostics);
            return;
        }

        var diagnostic = Assert.Single(diagnostics);
        Assert.Equal(expected, diagnostic.Id);
        Assert.False(diagnostic.IsError);
        Assert.Equal(NativeTestSchema.FilePath, diagnostic.FilePath);
        Assert.Equal(2, diagnostic.Line);
        Assert.Equal(control.Length + 3, diagnostic.Column);
        Assert.Contains(path, diagnostic.Message, StringComparison.Ordinal);
        if (expected == "TX0224")
        {
            var expectedTarget = property.Contains('.') ? property : control + "." + property;
            Assert.Contains(expectedTarget, diagnostic.Message, StringComparison.Ordinal);
            Assert.Empty(WpfSemanticBinder.ValidateBindingPaths(original, fixture.Compilation, TestContext.Current.CancellationToken));
        }
    }

    [Fact]
    public void NativeSelectorDefault_LeavesAClassBackedRootToWpf()
    {
        var fixture = NativeTestSchema.Prepare("");
        var view = fixture with
        {
            Input = fixture.Input with
            {
                Text = fixture.Input.Text.Replace(" x:Class=", " Selector.IsSelected='{Binding Flag}' x:Class=", StringComparison.Ordinal)
            }
        };

        Assert.Empty(WpfSemanticBinder.ValidateNativeBindingPaths(view.ParseOriginal(), view.Compilation,
            TestContext.Current.CancellationToken));
    }

    [Fact]
    public void NativeSelectorDefault_DoesNotInferWriteAccessFromADependencyPropertyWrapper()
    {
        var fixture = NativeTestSchema.Prepare("""
            <Border Selector.IsSelected="{Binding Flag}" />
            """, dataType: "local:SelectionDependencyModel", extraSource: """
            namespace NativePrepareFixture
            {
                public sealed class SelectionDependencyModel : System.Windows.DependencyObject
                {
                    public static readonly System.Windows.DependencyProperty FlagProperty =
                        System.Windows.DependencyProperty.Register(nameof(Flag), typeof(bool), typeof(SelectionDependencyModel));
                    public bool Flag => (bool)GetValue(FlagProperty);
                }
            }
            """);
        fixture.AssertSuccess(0);
        Assert.Empty(WpfSemanticBinder.ValidateNativeBindingPaths(fixture.ParseOriginal(), fixture.Compilation,
            TestContext.Current.CancellationToken));
    }

    [Theory]
    [InlineData("IsChecked", "Toggle", false)]
    [InlineData("IsCheked", "Toggle", true)]
    [InlineData("Path=IsCheked", "'Toggle'", true)]
    [InlineData("DataContext.RuntimeMember", "Toggle", false)]
    [InlineData("IsCheked[0]", "Toggle", false)]
    [InlineData("IsCheked", "RuntimeName", false)]
    public void NativeNamedBinding_ChecksFirstPropertyOfTheNamedStockElement(string path, string name, bool expectWarning)
    {
        var binding = "{Binding " + path + ", ElementName=" + name + ", Mode=TwoWay}";
        var fixture = NativeTestSchema.Prepare("""
            <StackPanel>
              <ToggleButton x:Name="Toggle" />
              <Popup IsOpen="VALUE" />
            </StackPanel>
            """.Replace("VALUE", binding, StringComparison.Ordinal), dataType: null);
        fixture.AssertSuccess(0);
        var popup = XDocument.Parse(fixture.Result.PreparedXaml).Descendants(Presentation + "Popup").Single();
        Assert.Equal(binding, (string?)popup.Attribute("IsOpen"));

        var original = fixture.ParseOriginal();
        Assert.Empty(WpfSemanticBinder.ValidateBindingPaths(original, fixture.Compilation, TestContext.Current.CancellationToken));
        var diagnostics = WpfSemanticBinder.ValidateNativeBindingPaths(original, fixture.Compilation, TestContext.Current.CancellationToken);
        if (!expectWarning)
        {
            Assert.Empty(diagnostics);
            return;
        }

        var warning = Assert.Single(diagnostics);
        Assert.Equal("TX0219", warning.Id);
        Assert.False(warning.IsError);
        Assert.Equal(NativeTestSchema.FilePath, warning.FilePath);
        Assert.Equal(4, warning.Line);
        Assert.Equal(10, warning.Column);
        Assert.Contains("ElementName 'Toggle'", warning.Message, StringComparison.Ordinal);
        Assert.Contains("System.Windows.Controls.Primitives.ToggleButton", warning.Message, StringComparison.Ordinal);
    }

    [Theory]
    [InlineData("CapturePreferences.TimelineSection.RunlineId", "", false)]
    [InlineData("CapturePreferences.MissingRuntimeMember", "", false)]
    [InlineData("CapturPreferences.TimelineSection.RunlineId", "", true)]
    [InlineData("UnknownMember", "[System.Windows.Markup.NameScopeProperty(nameof(CustomScope))]", false)]
    [InlineData("UnknownMember", "[System.ComponentModel.TypeDescriptionProvider(typeof(System.ComponentModel.TypeDescriptionProvider))]", false)]
    public void NativeNamedBinding_ChecksTheFirstPageRootProperty(string path, string classAttribute, bool expectWarning)
    {
        var binding = "{Binding " + path + ", ElementName=PageRoot}";
        var fixture = NativeTestSchema.Prepare("<Border Tag=\"" + binding + "\" />",
            dataType: null, declarations: "x:Name=\"PageRoot\"", extraSource: $$"""
                namespace NativePrepareFixture {
                    {{classAttribute}}
                    public partial class View {
                        public object? CapturePreferences { get; set; }
                        public System.Windows.Markup.INameScope CustomScope { get; } = new System.Windows.NameScope();
                    }
                }
                """);
        fixture.AssertSuccess(0);
        var prepared = XDocument.Parse(fixture.Result.PreparedXaml).Descendants(Presentation + "Border").Single();
        Assert.Equal(binding, (string?)prepared.Attribute("Tag"));
        var document = fixture.ParseOriginal();
        Assert.Empty(WpfSemanticBinder.ValidateBindingPaths(document, fixture.Compilation, TestContext.Current.CancellationToken));
        var diagnostics = WpfSemanticBinder.ValidateNativeBindingPaths(document, fixture.Compilation, TestContext.Current.CancellationToken);
        if (!expectWarning)
        {
            Assert.Empty(diagnostics);
            return;
        }

        var warning = Assert.Single(diagnostics);
        Assert.Equal("TX0219", warning.Id);
        Assert.False(warning.IsError);
        Assert.Equal(2, warning.Line);
        Assert.Equal(9, warning.Column);
        Assert.Equal(NativeTestSchema.FilePath, warning.FilePath);
        Assert.Contains("NativePrepareFixture.View", warning.Message, StringComparison.Ordinal);
        Assert.Contains("ElementName 'PageRoot'", warning.Message, StringComparison.Ordinal);
    }

    [Fact]
    public void NativeNamedBinding_LeavesDeferredAndCustomSourcesToWpf()
    {
        var fixture = NativeTestSchema.Prepare("""
            <StackPanel>
              <ToggleButton x:Name="Toggle" />
              <local:CustomToggle x:Name="Custom" />
              <ContentControl>
                <ContentControl.ContentTemplate>
                  <DataTemplate><Border Tag="{Binding UnknownMember, ElementName=Toggle}" /></DataTemplate>
                </ContentControl.ContentTemplate>
              </ContentControl>
              <Border Tag="{Binding UnknownMember, ElementName=Custom}" />
              <Border Tag="{Binding UnknownMember, ElementName=Toggle, RelativeSource={RelativeSource Self}}" />
            </StackPanel>
            """, dataType: null, declarations: "x:Name=\"Page\"",
            extraSource: "namespace NativePrepareFixture { public class CustomToggle : System.Windows.Controls.Primitives.ToggleButton { } }");
        fixture.AssertSuccess(0);
        Assert.Empty(WpfSemanticBinder.ValidateNativeBindingPaths(fixture.ParseOriginal(), fixture.Compilation,
            TestContext.Current.CancellationToken));
    }

    [Theory]
    [InlineData("PlacementTargt.DataContext", "{RelativeSource Self}", true)]
    [InlineData("Path=PlacementTargt.DataContext", "{RelativeSource Mode=Self}", true)]
    [InlineData("PlacementTarget.DataContext.IsReady", "{RelativeSource Self}", false)]
    [InlineData("DataContext.RuntimeMember", "{RelativeSource Self}", false)]
    [InlineData("PlacementTargt[0]", "{RelativeSource Self}", false)]
    [InlineData("(Grid.Row)", "{RelativeSource Self}", false)]
    [InlineData("PlacementTargt.DataContext", "{RelativeSource TemplatedParent}", false)]
    [InlineData("PlacementTargt.DataContext", "{RelativeSource AncestorType=ContextMenu}", false)]
    public void NativeSelfBinding_ChecksTheFirstSimplePropertyOnTheActualControl(string path, string relativeSource, bool expectWarning)
    {
        var binding = "{Binding " + path + ", RelativeSource=" + relativeSource + "}";
        var fixture = NativeTestSchema.Prepare("<ContextMenu DataContext=\"" + binding + "\" />", dataType: null);
        fixture.AssertSuccess(0);
        var prepared = XDocument.Parse(fixture.Result.PreparedXaml).Descendants(Presentation + "ContextMenu").Single();
        Assert.Equal(binding, (string?)prepared.Attribute("DataContext"));

        var original = fixture.ParseOriginal();
        Assert.Empty(WpfSemanticBinder.ValidateBindingPaths(original, fixture.Compilation, TestContext.Current.CancellationToken));
        var diagnostics = WpfSemanticBinder.ValidateNativeBindingPaths(original, fixture.Compilation, TestContext.Current.CancellationToken);
        if (!expectWarning)
        {
            Assert.Empty(diagnostics);
            return;
        }

        var warning = Assert.Single(diagnostics);
        Assert.Equal("TX0219", warning.Id);
        Assert.False(warning.IsError);
        Assert.Equal(NativeTestSchema.FilePath, warning.FilePath);
        Assert.Equal(2, warning.Line);
        Assert.Equal(14, warning.Column);
        Assert.Contains("PlacementTargt.DataContext", warning.Message, StringComparison.Ordinal);
        Assert.Contains("System.Windows.Controls.ContextMenu", warning.Message, StringComparison.Ordinal);
    }

    [Fact]
    public void NativeSelfBinding_LeavesCustomControlsRootAndIndirectTargetsToWpf()
    {
        var fixture = NativeTestSchema.Prepare("""
            <StackPanel>
              <StackPanel.Resources>
                <Style TargetType="ContextMenu">
                  <Setter Property="Tag" Value="{Binding RuntimeProperty, RelativeSource={RelativeSource Self}}" />
                </Style>
              </StackPanel.Resources>
              <local:CustomMenu Tag="{Binding RuntimeProperty, RelativeSource={RelativeSource Self}}" />
              <ContextMenu Tag="{Binding RuntimeProperty, RelativeSource={RelativeSource Self}, ElementName=Other}" />
            </StackPanel>
            """, dataType: null, declarations: "Tag=\"{Binding CodeBehindMember, RelativeSource={RelativeSource Self}}\"",
            extraSource: "namespace NativePrepareFixture { public class CustomMenu : System.Windows.Controls.ContextMenu { } }");
        fixture.AssertSuccess(0);
        Assert.Empty(WpfSemanticBinder.ValidateNativeBindingPaths(fixture.ParseOriginal(), fixture.Compilation,
            TestContext.Current.CancellationToken));
    }

    [Theory]
    [InlineData("{RelativeSource AncestorType=DataGrid}", true)]
    [InlineData("{RelativeSource FindAncestor, AncestorType=DataGrid, AncestorLevel=2}", true)]
    [InlineData("{RelativeSource Mode=FindAncestor, AncestorType=DataGrid}", true)]
    [InlineData("{RelativeSource Self}", false)]
    public void NativeBindingObject_ExplicitDataTypeChecksOnlyAncestorDataContext(string relative, bool checksAncestor)
    {
        var fixture = NativeTestSchema.Prepare("""
            <Border>
              <Border.Tag>
                <Binding x:DataType="local:RowModel" Path="DataContext.Missing"
                         RelativeSource="RELATIVE" FallbackValue="fallback" Mode="OneWay" />
              </Border.Tag>
            </Border>
            """.Replace("RELATIVE", relative, StringComparison.Ordinal));
        fixture.AssertSuccess(0);
        var binding = XDocument.Parse(fixture.Result.PreparedXaml).Descendants(Presentation + "Binding").Single();
        Assert.Null(binding.Attribute(Xaml + "DataType"));
        Assert.Equal("DataContext.Missing", (string?)binding.Attribute("Path"));
        Assert.Equal(relative, (string?)binding.Attribute("RelativeSource"));
        Assert.Equal("fallback", (string?)binding.Attribute("FallbackValue"));
        Assert.Equal("OneWay", (string?)binding.Attribute("Mode"));

        var original = fixture.ParseOriginal();
        var diagnostics = WpfSemanticBinder.ValidateNativeBindingPaths(original, fixture.Compilation, TestContext.Current.CancellationToken);
        Assert.Empty(WpfSemanticBinder.ValidateBindingPaths(original, fixture.Compilation, TestContext.Current.CancellationToken));
        if (!checksAncestor)
        {
            Assert.Empty(diagnostics);
            return;
        }

        var error = Assert.Single(diagnostics);
        Assert.Equal("TX0210", error.Id);
        Assert.Equal(NativeTestSchema.FilePath, error.FilePath);
        Assert.Equal(4, error.Line);
        Assert.Contains("DataContext.Missing", error.Message, StringComparison.Ordinal);
        Assert.Contains("NativePrepareFixture.RowModel", error.Message, StringComparison.Ordinal);
    }

    [Theory]
    [InlineData("DataContext.Name", true, false)]
    [InlineData("DataContext.Missing", true, true)]
    [InlineData("DataContext.Missing", false, false)]
    [InlineData("Missing", true, false)]
    public void NativeBindingObject_AcceptsAncestorPropertyElementAndKeepsTheOptInLocal(
        string path, bool declareModel, bool expectError)
    {
        var annotation = declareModel ? " x:DataType=\"local:RowModel\"" : "";
        var fixture = NativeTestSchema.Prepare("""
            <Border x:DataType="local:RowModel">
              <Border.Tag>
                <Binding TYPE_HINT Path="BINDING_PATH">
                  <Binding.RelativeSource>
                    <RelativeSource AncestorType="{x:Type DataGrid}" />
                  </Binding.RelativeSource>
                </Binding>
              </Border.Tag>
            </Border>
            """.Replace("TYPE_HINT", annotation, StringComparison.Ordinal)
                .Replace("BINDING_PATH", path, StringComparison.Ordinal));
        fixture.AssertSuccess(0);
        var diagnostics = WpfSemanticBinder.ValidateNativeBindingPaths(fixture.ParseOriginal(), fixture.Compilation,
            TestContext.Current.CancellationToken);
        if (expectError)
            Assert.Contains(diagnostics, error => error.Id == "TX0210" && error.Message.Contains(path, StringComparison.Ordinal));
        else
            Assert.Empty(diagnostics);
    }

    [Theory]
    [InlineData("x:DataType", "Name", false)]
    [InlineData("x:DataType", "Missing", true)]
    [InlineData("hint:DataType", "Missing", true)]
    public void CompactAncestorBinding_ConsumesOnlyItsTypeOption(string annotation, string member, bool expectError)
    {
        const string options = "RelativeSource={RelativeSource AncestorType={x:Type DataGrid}, AncestorLevel=2}, "
            + "Mode=OneWay, FallbackValue='x:DataType=opaque, value'";
        var fixture = NativeTestSchema.Prepare("<Border Tag=\"{Binding Path=DataContext." + member + ", "
            + annotation + "=local:RowModel, " + options + "}\" />", dataType: null,
            declarations: "xmlns:hint=\"" + NativeTestSchema.Xaml + "\"");
        fixture.AssertSuccess(0);
        var prepared = XDocument.Parse(fixture.Result.PreparedXaml).Descendants(Presentation + "Border").Single();
        Assert.Equal("{Binding Path=DataContext." + member + ", " + options + "}", (string?)prepared.Attribute("Tag"));
        var original = fixture.ParseOriginal();
        var diagnostics = WpfSemanticBinder.ValidateNativeBindingPaths(original, fixture.Compilation, TestContext.Current.CancellationToken);
        Assert.Empty(WpfSemanticBinder.ValidateBindingPaths(original, fixture.Compilation, TestContext.Current.CancellationToken));
        if (!expectError)
        {
            Assert.Empty(diagnostics);
            return;
        }
        var error = Assert.Single(diagnostics);
        Assert.Equal("TX0210", error.Id);
        Assert.Equal(NativeTestSchema.FilePath, error.FilePath);
        Assert.Equal(2, error.Line);
        Assert.Contains("DataContext.Missing", error.Message, StringComparison.Ordinal);
        Assert.Contains("NativePrepareFixture.RowModel", error.Message, StringComparison.Ordinal);
    }

    [Theory]
    [InlineData("DataContext.Name, RelativeSource={RelativeSource Self}, x:DataType=local:RowModel", "TX0218")]
    [InlineData("DataContext.Name, RelativeSource={RelativeSource AncestorType=ListBox}, ElementName=Other, x:DataType=local:RowModel", "TX0218")]
    [InlineData("DataContext.Name, RelativeSource={RelativeSource AncestorType=ListBox}, x:DataType=local:RowModel, x:DataType=local:Model", "TX0218")]
    [InlineData("DataContext.Names[0], RelativeSource={RelativeSource AncestorType=ListBox}, x:DataType=local:RowModel", "TX0218")]
    [InlineData("DataContext.Name, RelativeSource={RelativeSource AncestorType=ListBox}, x:DataType=local:Missing", "TX0200")]
    public void CompactAncestorBinding_InvalidContractFailsDuringPreparation(string arguments, string diagnostic)
        => NativeTestSchema.Prepare("<Border Tag=\"{Binding " + arguments + "}\" />", dataType: null).AssertFailure(diagnostic);
}
