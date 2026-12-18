using System;
using System.Linq;
using System.Xml.Linq;
using Microsoft.CodeAnalysis.CSharp;
using XamlToCSharpGenerator.Core.Models;
using TypedXaml.Wpf.Core.Native;
using Xunit;

namespace TypedXaml.Wpf.Native.Tests;

public sealed class NativeClasslessTemplateBindingTests
{
    [Theory]
    [InlineData("Name")]
    [InlineData("Child.Name")]
    public void Typed_template_emits_a_factory_without_a_dictionary_class(string path)
    {
        var fixture = Prepare(Template("<TextBlock Text=\"{wx:Bind " + path + "}\" />"));
        Assert.True(fixture.Result.Success, string.Join(", ", fixture.Result.Diagnostics));
        Assert.Equal(1, fixture.Result.BindingCount);
        Assert.NotEmpty(fixture.Result.GeneratedSource);
        Assert.DoesNotContain("InitializeComponent", fixture.Result.GeneratedSource, StringComparison.Ordinal);
        Assert.DoesNotContain("wx:Bind", fixture.Result.PreparedXaml, StringComparison.Ordinal);
        var xml = XDocument.Parse(fixture.Result.PreparedXaml);
        Assert.Null(xml.Root!.Attribute(XName.Get("Class", NativeTestSchema.Xaml)));
        Assert.Empty(xml.Descendants().Attributes(XName.Get("DataType", NativeTestSchema.Xaml)));
        Assert.Equal(XName.Get("ResourceDictionary", NativeTestSchema.Presentation), xml.Root.Name);
        NativeFixture.AssertCompiles(fixture.Compilation.AddSyntaxTrees(CSharpSyntaxTree.ParseText(fixture.Result.GeneratedSource)));
    }

    [Theory]
    [InlineData("OneWay")]
    [InlineData("OneTime")]
    public void Classless_template_reads_can_validate_data_errors_on_transfer(string mode)
    {
        var fixture = Prepare(Template($$"""
            <StackPanel>
                <TextBlock Text="{wx:Bind Count, Mode={{mode}}, ValidatesOnDataErrors=True}" />
                <TextBlock>
                    <TextBlock.Text>
                        <MultiBinding StringFormat="{}{0}" Mode="OneWay">
                            <wx:Bind Path="Count" Mode="{{mode}}" ValidatesOnDataErrors="True" />
                        </MultiBinding>
                    </TextBlock.Text>
                </TextBlock>
            </StackPanel>
            """));

        fixture.AssertSuccess(2);
        Assert.Equal(2, fixture.Result.GeneratedSource.Split(
            "ValidatesOnDataErrors = true", StringSplitOptions.None).Length - 1);
    }

    private const string WritableRowSource = """
        namespace NativePrepareFixture
        {
            public sealed class EditableTemplateRow : Model
            {
                public string Caption { get; set; } = "";
            }

            public sealed class DeferredSink : System.Windows.FrameworkElement
            {
                public System.Windows.Data.BindingBase? Binding { get; set; }
            }

            public sealed class ReadOnlyTarget : System.Windows.FrameworkElement
            {
                private static readonly System.Windows.DependencyPropertyKey CaptionPropertyKey =
                    System.Windows.DependencyProperty.RegisterReadOnly(nameof(Caption), typeof(string),
                        typeof(ReadOnlyTarget), new System.Windows.PropertyMetadata(""));

                public static readonly System.Windows.DependencyProperty CaptionProperty = CaptionPropertyKey.DependencyProperty;
                public string Caption
                {
                    get => (string)GetValue(CaptionProperty);
                    set => SetValue(CaptionPropertyKey, value);
                }
            }
        }
        """;

    [Theory]
    [InlineData("TwoWay")]
    [InlineData("Default")]
    [InlineData("OneWayToSource")]
    public void Classless_template_direct_bindings_emit_a_typed_writer(string mode)
    {
        var fixture = Prepare($$"""
            <DataTemplate x:Key="Editor" x:DataType="local:EditableTemplateRow">
                <TextBox Text="{wx:Bind Caption, Mode={{mode}}}" />
            </DataTemplate>
            """, extraSource: WritableRowSource);

        fixture.AssertSuccess(1);
        Assert.Contains("BindingMode." + mode, fixture.Result.GeneratedSource, StringComparison.Ordinal);
        Assert.Contains("(__source, __value) => __source.@Caption = __value",
            fixture.Result.GeneratedSource, StringComparison.Ordinal);
        NativeFixture.AssertCompiles(fixture.Compilation.AddSyntaxTrees(CSharpSyntaxTree.ParseText(fixture.Result.GeneratedSource)));
    }

    [Theory]
    [InlineData("MultiBinding", "Default", false)]
    [InlineData("MultiBinding", "TwoWay", true)]
    [InlineData("PriorityBinding", "Default", true)]
    [InlineData("PriorityBinding", "TwoWay", false)]
    [InlineData("MultiBinding", "OneWayToSource", true)]
    [InlineData("PriorityBinding", "OneWayToSource", false)]
    public void Classless_template_binding_collection_children_can_write_to_the_typed_source(
        string collection, string mode, bool explicitBindings)
    {
        var child = $"<wx:Bind Path='Caption' Mode='{mode}' />";
        var children = explicitBindings ? $"<{collection}.Bindings>{child}</{collection}.Bindings>" : child;
        var fixture = Prepare($$"""
            <DataTemplate x:Key="Editor" x:DataType="local:EditableTemplateRow">
                <TextBox>
                    <TextBox.Text>
                        <{{collection}}>{{children}}</{{collection}}>
                    </TextBox.Text>
                </TextBox>
            </DataTemplate>
            """, extraSource: WritableRowSource);

        fixture.AssertSuccess(1);
        Assert.Contains("BindingMode." + mode, fixture.Result.GeneratedSource, StringComparison.Ordinal);
        Assert.Contains("(__source, __value) => __source.@Caption = __value",
            fixture.Result.GeneratedSource, StringComparison.Ordinal);
    }

    [Theory]
    [InlineData("PriorityBinding", "Maybe", false)]
    [InlineData("PriorityBinding", "True", true)]
    [InlineData("MultiBinding", "Maybe", false)]
    [InlineData("MultiBinding", "True", true)]
    public void Classless_template_collection_replacements_use_the_direct_target_type(
        string collection, string replacement, bool valid)
    {
        var fixture = Prepare(Template($$"""
            <CheckBox>
                <CheckBox.IsChecked>
                    <{{collection}} StringFormat="{}{0}">
                        <wx:Bind Path="Flag" Mode="OneWay" TargetNullValue="{{replacement}}" />
                    </{{collection}}>
                </CheckBox.IsChecked>
            </CheckBox>
            """));

        if (valid)
            fixture.AssertSuccess(1);
        else
            fixture.AssertFailure("TX0215");
    }

    [Theory]
    [InlineData("""
        <local:DeferredSink>
            <local:DeferredSink.Binding>
                <PriorityBinding><wx:Bind Path="Caption" Mode="TwoWay" /></PriorityBinding>
            </local:DeferredSink.Binding>
        </local:DeferredSink>
        """)]
    [InlineData("""
        <local:ReadOnlyTarget>
            <local:ReadOnlyTarget.Caption>
                <PriorityBinding><wx:Bind Path="Caption" Mode="TwoWay" /></PriorityBinding>
            </local:ReadOnlyTarget.Caption>
        </local:ReadOnlyTarget>
        """)]
    [InlineData("""
        <TextBox xmlns:foreign="clr-namespace:UnresolvedFixture">
            <foreign:TextBox.Text>
                <PriorityBinding><wx:Bind Path="Caption" Mode="TwoWay" /></PriorityBinding>
            </foreign:TextBox.Text>
        </TextBox>
        """)]
    [InlineData("""
        <TextBox>
            <TextBox.Text>
                <MultiBinding>
                    <MultiBinding.Converter>
                        <PriorityBinding><wx:Bind Path="Caption" Mode="TwoWay" /></PriorityBinding>
                    </MultiBinding.Converter>
                </MultiBinding>
            </TextBox.Text>
        </TextBox>
        """)]
    public void Classless_collection_writes_require_a_direct_writable_dependency_property(string body)
    {
        var fixture = Prepare($$"""
            <DataTemplate x:Key="Editor" x:DataType="local:EditableTemplateRow">
                {{body}}
            </DataTemplate>
            """, extraSource: WritableRowSource);

        fixture.AssertFailure("TX0215");
        Assert.Contains(fixture.Result.Diagnostics, diagnostic => diagnostic.Message.Contains(
            "Mode=TwoWay requires", StringComparison.Ordinal));
    }

    [Fact]
    public void Classless_source_only_child_cannot_capture_through_a_deferred_clr_sink()
    {
        var fixture = Prepare("""
            <DataTemplate x:Key="Editor" x:DataType="local:EditableTemplateRow">
                <local:DeferredSink>
                    <local:DeferredSink.Binding>
                        <PriorityBinding>
                            <wx:Bind Path="Caption" Mode="OneWayToSource" />
                        </PriorityBinding>
                    </local:DeferredSink.Binding>
                </local:DeferredSink>
            </DataTemplate>
            """, extraSource: WritableRowSource);

        fixture.AssertFailure("TX0215");
        Assert.Contains(fixture.Result.Diagnostics, diagnostic => diagnostic.Message.Contains(
            "Mode=OneWayToSource requires", StringComparison.Ordinal));
    }

    [Fact]
    public void Same_basename_dictionaries_have_distinct_factory_owners_and_compile_together()
    {
        var body = Template("<TextBlock Text=\"{wx:Bind Name}\" />");
        var first = Prepare(body, "First/Rows.xaml");
        var second = Prepare(body, "Second/Rows.xaml");
        Assert.True(first.Result.Success, string.Join(", ", first.Result.Diagnostics));
        Assert.True(second.Result.Success, string.Join(", ", second.Result.Diagnostics));
        Assert.NotEqual(first.Result.HintName, second.Result.HintName);
        NativeFixture.AssertCompiles(first.Compilation.AddSyntaxTrees(
            CSharpSyntaxTree.ParseText(first.Result.GeneratedSource),
            CSharpSyntaxTree.ParseText(second.Result.GeneratedSource)));
    }

    [Fact]
    public void Ordinary_binding_and_dictionary_resource_metadata_remain_native()
    {
        var fixture = Prepare("""
            <SolidColorBrush x:Key="Accent" Color="#123456" />
            <DataTemplate x:Key="Summary" x:DataType="local:Model" DataType="{x:Type local:Model}">
              <TextBlock Text="{Binding Name, TargetNullValue='none'}" Foreground="{StaticResource Accent}" />
            </DataTemplate>
            """);
        Assert.True(fixture.Result.Success);
        Assert.Equal(0, fixture.Result.BindingCount);
        Assert.Empty(fixture.Result.GeneratedSource);
        var xml = XDocument.Parse(fixture.Result.PreparedXaml);
        var template = xml.Descendants(XName.Get("DataTemplate", NativeTestSchema.Presentation)).Single();
        Assert.Equal("Summary", (string?)template.Attribute(XName.Get("Key", NativeTestSchema.Xaml)));
        Assert.Equal("{x:Type local:Model}", (string?)template.Attribute("DataType"));
        Assert.Equal("{Binding Name, TargetNullValue='none'}",
            (string?)template.Descendants().Single().Attribute("Text"));
    }

    [Fact]
    public void Invalid_path_reports_the_authored_attribute_without_output()
    {
        var fixture = Prepare(Template("<TextBlock Text=\"{wx:Bind Missing}\" />"));
        Assert.False(fixture.Result.Success);
        Assert.Empty(fixture.Result.PreparedXaml);
        Assert.Empty(fixture.Result.GeneratedSource);
        var diagnostic = Assert.Single(fixture.Result.Diagnostics.Where(d => d.Id == "TX0215"));
        Assert.Contains("Missing", diagnostic.Message, StringComparison.Ordinal);
        Assert.Equal(fixture.Input.FilePath, diagnostic.FilePath);
        var lines = fixture.Input.Text.Split('\n');
        var index = Array.FindIndex(lines, line => line.Contains("Text=", StringComparison.Ordinal));
        Assert.Equal(index + 1, diagnostic.Line);
        Assert.Equal(lines[index].IndexOf("Text=", StringComparison.Ordinal) + 1, diagnostic.Column);
    }

    [Theory]
    [InlineData("<DataTemplate x:Key=\"T\"><TextBlock Text=\"{wx:Bind Name}\" /></DataTemplate>")]
    [InlineData("<Style x:Key=\"S\" TargetType=\"TextBlock\"><Setter Property=\"Text\" Value=\"{wx:Bind Name}\" /></Style>")]
    [InlineData("<ControlTemplate x:Key=\"T\" TargetType=\"Button\"><TextBlock Text=\"{wx:Bind Name}\" /></ControlTemplate>")]
    [InlineData("<DataTemplate x:Key=\"T\" x:DataType=\"local:Model\"><TextBlock DataContext=\"{Binding Child}\" Text=\"{wx:Bind Name}\" /></DataTemplate>")]
    [InlineData("<DataTemplate x:Key=\"T\" x:DataType=\"local:Model\"><Border><Border.Resources><TextBlock x:Key=\"R\" Text=\"{wx:Bind Name}\" /></Border.Resources></Border></DataTemplate>")]
    [InlineData("<DataTemplate x:Key=\"T\" x:DataType=\"local:Model\"><ContentControl><ContentControl.ContentTemplate><DataTemplate><TextBlock Text=\"{wx:Bind Name}\" /></DataTemplate></ContentControl.ContentTemplate></ContentControl></DataTemplate>")]
    public void Unsupported_or_untyped_scopes_fail_without_emitting_compiler_syntax(string body)
    {
        var fixture = Prepare(body);
        Assert.False(fixture.Result.Success);
        Assert.Empty(fixture.Result.PreparedXaml);
        Assert.Empty(fixture.Result.GeneratedSource);
        Assert.Contains(fixture.Result.Diagnostics, d => d.IsError);
    }

    [Theory]
    [InlineData("DataTemplate", "")]
    [InlineData("ControlTemplate", " TargetType=\"ContentControl\"")]
    public void Relative_source_shorthand_preserves_templated_parent_in_classless_dictionaries(string template, string options)
    {
        var header = $"<{template} x:Key=\"T\"{options}>";
        const string element = "<TextBlock DataContext=\"{Binding Content}\" Text=\"";
        var close = "\" /></" + template + ">";
        var native = Prepare(header + element + "{Binding DataContext.Name, RelativeSource={RelativeSource TemplatedParent}}" + close);
        var shorthand = Prepare(header + element + "{wx:TemplatedParent DataContext.Name}" + close);
        native.AssertSuccess(0);
        shorthand.AssertSuccess(0);
        Assert.Equal(native.Result.PreparedXaml, shorthand.Result.PreparedXaml);
    }

    [Theory]
    [InlineData("x:DataType", "")]
    [InlineData("wxc:DataType", ", Mode=OneTime")]
    public void Non_shared_freezable_entry_uses_the_consumer_type_and_native_sharing(string annotation, string options)
    {
        var fixture = Prepare($$"""
            <SolidColorBrush x:Key="Status" x:Shared="False" {{annotation}}="local:Model"
                             Color="{wx:Bind Child.Name{{options}}}" />
            """);
        fixture.AssertSuccess(1);
        var root = XDocument.Parse(fixture.Result.PreparedXaml).Root!;
        var brush = Assert.Single(root.Elements());
        Assert.Null(root.Attribute(XName.Get("Class", NativeTestSchema.Xaml)));
        Assert.Equal("Status", (string?)brush.Attribute(XName.Get("Key", NativeTestSchema.Xaml)));
        Assert.Equal("False", (string?)brush.Attribute(XName.Get("Shared", NativeTestSchema.Xaml)));
        Assert.DoesNotContain(brush.Attributes(), attribute => attribute.Name.LocalName == "DataType");
        Assert.DoesNotContain("wx:Bind", brush.Attribute("Color")!.Value, StringComparison.Ordinal);
        Assert.Contains("PropertyPath", fixture.Result.GeneratedSource, StringComparison.Ordinal);
    }

    [Theory]
    [InlineData("<SolidColorBrush x:Key='Status' x:Shared='False' Color='{wx:Bind Name}' />", "TX0218")]
    [InlineData("<SolidColorBrush x:Key='Status' x:Shared='True' x:DataType='local:Model' Color='{wx:Bind Name}' />", "TX0218")]
    [InlineData("<TextBlock x:Key='Status' x:Shared='False' x:DataType='local:Model' Text='{wx:Bind Name}' />", "TX0218")]
    [InlineData("<SolidColorBrush x:Key='Status' x:Shared='False' x:DataType='local:Missing' Color='{wx:Bind Name}' />", "TX0200")]
    [InlineData("<SolidColorBrush x:Key='Status' x:Shared='False' x:DataType='local:Model' Color='{wx:Bind Missing}' />", "TX0215")]
    [InlineData("<SolidColorBrush x:Key='Status' x:Shared='False' x:DataType='local:Model' Color='{wx:Bind Name, Mode=TwoWay}' />", "TX0215")]
    [InlineData("<LinearGradientBrush x:Key='Status' x:Shared='False' x:DataType='local:Model'><GradientStop Color='{wx:Bind Name}' /></LinearGradientBrush>", "TX0218")]
    [InlineData("<ResourceDictionary.MergedDictionaries><ResourceDictionary><SolidColorBrush x:Key='Status' x:Shared='False' x:DataType='local:Model' Color='{wx:Bind Name}' /></ResourceDictionary></ResourceDictionary.MergedDictionaries>", "TX0218")]
    [InlineData("<SolidColorBrush x:Key='Status' x:Shared='False' x:DataType='' Color='{wx:Bind Name}' />", "TX0200")]
    public void Freezable_support_does_not_open_other_deferred_scopes(string body, string diagnostic)
    {
        var fixture = Prepare(body);
        fixture.AssertFailure(diagnostic);
    }

    [Theory]
    [InlineData("x:DataType", "")]
    [InlineData("wxc:DataType", "x:Shared='True'")]
    public void Shared_collection_view_entry_preserves_the_owner_contract(string annotation, string sharing)
    {
        var fixture = Prepare($$"""
            <CollectionViewSource x:Key="SortedDrafts" {{sharing}} {{annotation}}="local:DraftListModel"
                                  Source="{wx:Bind Rows}"
                                  IsLiveSortingRequested="{wx:Bind Flag}"
                                  CollectionViewSource.IsLiveGroupingRequested="{wx:Bind Flag}"
                                  IsLiveFilteringRequested="{wx:Bind Flag, Mode=OneTime}">
              <CollectionViewSource.GroupDescriptions>
                <PropertyGroupDescription PropertyName="Length" />
              </CollectionViewSource.GroupDescriptions>
            </CollectionViewSource>
            """, extraSource: """
                namespace NativePrepareFixture
                {
                    public sealed class DraftListModel : Model
                    {
                        public System.Collections.ObjectModel.ObservableCollection<string> Rows { get; } = new();
                    }
                }
                """);
        fixture.AssertSuccess(4);
        var root = XDocument.Parse(fixture.Result.PreparedXaml).Root!;
        var resource = Assert.Single(root.Elements());
        Assert.Null(root.Attribute(XName.Get("Class", NativeTestSchema.Xaml)));
        Assert.Equal("SortedDrafts", (string?)resource.Attribute(XName.Get("Key", NativeTestSchema.Xaml)));
        Assert.Equal(sharing.Length == 0 ? null : "True", (string?)resource.Attribute(XName.Get("Shared", NativeTestSchema.Xaml)));
        Assert.DoesNotContain(resource.Attributes(), attribute =>
            attribute.Name.LocalName == "DataType" || attribute.Value.Contains("wx:Bind", StringComparison.Ordinal));
        Assert.NotNull(resource.Element(XName.Get("CollectionViewSource.GroupDescriptions", NativeTestSchema.Presentation)));
    }

    [Theory]
    [InlineData("<CollectionViewSource x:Key='Drafts' Source='{wx:Bind Name}' />", "TX0218")]
    [InlineData("<CollectionViewSource x:Key='Drafts' x:DataType='' Source='{wx:Bind Name}' />", "TX0200")]
    [InlineData("<CollectionViewSource x:Key='Drafts' x:Shared='False' x:DataType='local:Model' Source='{wx:Bind Name}' />", "TX0218")]
    [InlineData("<CollectionViewSource x:Key='Drafts' x:DataType='local:Model' CollectionViewType='{wx:Bind Child}' />", "TX0218")]
    [InlineData("<CollectionViewSource x:Key='Drafts' x:DataType='local:Model' IsLiveSortingRequested='{wx:Bind Flag, Mode=TwoWay}' />", "TX0215")]
    [InlineData("<ResourceDictionary.MergedDictionaries><ResourceDictionary><CollectionViewSource x:Key='Drafts' x:DataType='local:Model' Source='{wx:Bind Name}' /></ResourceDictionary></ResourceDictionary.MergedDictionaries>", "TX0218")]
    public void Shared_collection_view_entry_leaves_other_deferred_shapes_outside_the_scope(string body, string diagnostic)
        => Prepare(body).AssertFailure(diagnostic);

    private static string Template(string body)
        => "<DataTemplate x:Key=\"T\" x:DataType=\"local:Model\">\n  " + body + "\n</DataTemplate>";

    private static NativeFixture Prepare(string body, string target = "Resources/Rows.xaml", string extraSource = "")
    {
        var schema = NativeTestSchema.Prepare("<TextBlock />", extraSource: extraSource);
        var text = "<ResourceDictionary xmlns=\"" + NativeTestSchema.Presentation + "\" xmlns:x=\"" + NativeTestSchema.Xaml
            + "\" xmlns:local=\"clr-namespace:NativePrepareFixture\" xmlns:wx=\"urn:typed-xaml\" xmlns:wxc=\"urn:typed-xaml:scope\">\n" + body + "\n</ResourceDictionary>";
        var input = new XamlFileInput("E:/TestSpace/wxsg/classless/" + target, target, "Page", text);
        var result = new WpfNativeBindingCompiler().PrepareResourceDictionary(input, schema.Compilation,
            schema.Options, TestContext.Current.CancellationToken);
        return new NativeFixture(schema.Compilation, input, schema.Options, result);
    }
}
