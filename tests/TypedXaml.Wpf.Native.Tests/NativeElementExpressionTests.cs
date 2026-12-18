using System;
using System.ComponentModel;
using System.IO;
using System.Linq;
using System.Reflection;
using System.Runtime.ExceptionServices;
using System.Threading;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Data;
using System.Windows.Threading;
using System.Xml;
using System.Xml.Linq;
using Microsoft.CodeAnalysis.CSharp;
using TypedXaml.Wpf.Core.Native;
using Xunit;

namespace TypedXaml.Wpf.Native.Tests;

public sealed class NativeElementExpressionTests
{
    private const string FocusValue =
        "{wx:Visible 'Name == &quot;&quot; &amp;&amp; !Element.IsKeyboardFocusWithin', ElementName=Editor, FallbackValue=Collapsed}";

    [Theory]
    [InlineData("readonly-focus-dp")]
    [InlineData("inline-style")]
    [InlineData("named-clr-event-and-normal-vm-member")]
    public void Page_named_elements_emit_compilable_observations_without_reading_getters(string shape)
    {
        string body, member;
        if (shape == "inline-style")
        {
            body = "<Grid><TextBox x:Name=\"Editor\" /><Border><Border.Style>"
                + "<Style TargetType=\"Border\" x:DataType=\"local:Model\"><Setter Property=\"Visibility\""
                + " Value=\"{e:Visible '!Element.IsKeyboardFocusWithin', ElementName='Editor'}\" />"
                + "</Style></Border.Style></Border></Grid>";
            member = "IsKeyboardFocusWithin";
        }
        else if (shape == "named-clr-event-and-normal-vm-member")
        {
            body = "<Grid><local:NotifyingEditor Name=\"Editor\" />"
                + "<Border Visibility=\"{wx:Visible Element.Ready, ElementName=Editor}\" /></Grid>";
            member = "Ready";
        }
        else
        {
            body = Page(FocusValue);
            member = "IsKeyboardFocusWithin";
        }

        var binding = Factory(Prepare(body));
        var named = binding.Bindings.OfType<Binding>().Where(item => item.ElementName == "Editor").ToArray();
        Assert.NotEmpty(named);
        Assert.Contains(named, item => Observes(item, member));
        if (member == "IsKeyboardFocusWithin")
            Assert.Contains(named.Where(item => item.Path is not null).SelectMany(item => item.Path.PathParameters).OfType<DependencyProperty>(),
                property => ReferenceEquals(property, UIElement.IsKeyboardFocusWithinProperty));
        if (shape == "readonly-focus-dp") Assert.Equal("Collapsed", binding.FallbackValue);
        Assert.Null(System.Windows.Application.Current);

        if (shape == "named-clr-event-and-normal-vm-member")
        {
            // Without ElementName, Element retains its existing meaning as a VM property.
            var ordinary = Prepare("<Border Visibility=\"{Element.Ready ? Visibility.Visible : Visibility.Collapsed}\" />",
                model: "local:VmElementModel");
            var vmBinding = Factory(ordinary);
            Assert.All(vmBinding.Bindings.OfType<Binding>(), item => Assert.True(string.IsNullOrEmpty(item.ElementName)));
            Assert.Contains(vmBinding.Bindings.OfType<Binding>(), item => Observes(item, "Element") || Observes(item, "Ready"));
        }
    }

    [Fact]
    public void Same_property_symbol_on_model_and_named_roots_keeps_both_observations()
    {
        var fixture = Prepare("""
            <Grid>
              <local:NotifyingEditor x:Name="Editor" />
              <Border Visibility="{wx:Visible 'Ready &amp;&amp; Element.Ready', ElementName=Editor}" />
            </Grid>
            """, model: "local:NotifyingEditor");
        var paths = Factory(fixture).Bindings.OfType<Binding>().ToArray();
        Assert.Contains(paths, item => string.IsNullOrEmpty(item.ElementName) && Observes(item, "Ready"));
        Assert.Contains(paths, item => item.ElementName == "Editor" && Observes(item, "Ready"));
    }

    [Fact]
    public void Nested_named_element_chain_keeps_its_element_source_and_each_property_step()
    {
        var binding = Factory(Prepare("""
            <Grid>
              <TextBox x:Name="Editor" />
              <Border Visibility="{wx:Visible 'Element.Text.Length == 0', ElementName=Editor}" />
            </Grid>
            """));
        Assert.Contains(binding.Bindings.OfType<Binding>(), item => item.ElementName == "Editor"
            && Observes(item, "Text") && Observes(item, "Length"));
    }
    [Theory]
    [InlineData("unknown-name")]
    [InlineData("duplicate-page-name")]
    [InlineData("unknown-property")]
    [InlineData("invalid-operator")]
    [InlineData("empty-option")]
    [InlineData("malformed-option")]
    [InlineData("duplicate-option")]
    [InlineData("nonliteral-option")]
    [InlineData("unused-option")]
    [InlineData("missing-model")]
    [InlineData("vm-element-collision")]
    [InlineData("data-template")]
    [InlineData("control-template")]
    [InlineData("resource-object")]
    [InlineData("name-only-in-template")]
    [InlineData("custom-scope-target")]
    [InlineData("inherited-custom-scope-target")]
    [InlineData("custom-scope-source")]
    [InlineData("inherited-custom-scope-source")]
    public void Unsupported_element_sources_fail_at_the_original_attribute_without_outputs(string shape)
    {
        var value = FocusValue;
        var body = Page(value);
        string? model = "local:Model";
        switch (shape)
        {
            case "unknown-name":
                value = "{wx:Visible Element.IsKeyboardFocusWithin, ElementName=Missing}";
                body = Page(value);
                break;
            case "duplicate-page-name":
                body = "<Grid><TextBox x:Name=\"Editor\" /><TextBlock Name=\"Editor\" />"
                    + "<Border Visibility=\"" + value + "\" /></Grid>";
                break;
            case "unknown-property":
                value = "{wx:Visible Element.MissingProperty, ElementName=Editor}";
                body = Page(value);
                break;
            case "invalid-operator":
                value = "{wx:Visible 'Element.IsKeyboardFocusWithin + Count', ElementName=Editor}";
                body = Page(value);
                break;
            case "empty-option":
                value = "{wx:Visible Element.IsKeyboardFocusWithin, ElementName=''}";
                body = Page(value);
                break;
            case "malformed-option":
                value = "{wx:Visible Element.IsKeyboardFocusWithin, ElementName}";
                body = Page(value);
                break;
            case "duplicate-option":
                value = "{wx:Visible Element.IsKeyboardFocusWithin, ElementName=Editor, ElementName=Editor}";
                body = Page(value);
                break;
            case "nonliteral-option":
                value = "{wx:Visible Element.IsKeyboardFocusWithin, ElementName={Binding Name}}";
                body = Page(value);
                break;
            case "unused-option":
                value = "{wx:Visible Flag, ElementName=Editor}";
                body = Page(value);
                break;
            case "missing-model":
                value = "{wx:Visible Element.IsKeyboardFocusWithin, ElementName=Editor}";
                body = Page(value); model = null;
                break;
            case "vm-element-collision":
                value = "{wx:Visible Element.IsKeyboardFocusWithin, ElementName=Editor}";
                body = Page(value); model = "local:VmElementModel";
                break;
            case "data-template":
                body = "<UserControl.Resources><DataTemplate x:Key=\"T\" x:DataType=\"local:Model\">"
                    + "<Border Visibility=\"" + value + "\" /></DataTemplate></UserControl.Resources>"
                    + "<TextBox x:Name=\"Editor\" />";
                break;
            case "control-template":
                body = "<UserControl.Resources><ControlTemplate x:Key=\"T\" TargetType=\"Button\" x:DataType=\"local:Model\">"
                    + "<Border Visibility=\"" + value + "\" /></ControlTemplate></UserControl.Resources>"
                    + "<TextBox x:Name=\"Editor\" />";
                break;
            case "resource-object":
                body = "<UserControl.Resources><Border x:Key=\"R\" x:DataType=\"local:Model\" Visibility=\"" + value
                    + "\" /></UserControl.Resources><TextBox x:Name=\"Editor\" />";
                break;
            case "name-only-in-template":
                body = "<Grid><ContentControl><ContentControl.ContentTemplate><DataTemplate>"
                    + "<TextBox x:Name=\"Editor\" /></DataTemplate></ContentControl.ContentTemplate></ContentControl>"
                    + "<Border Visibility=\"" + value + "\" /></Grid>";
                break;
            case "custom-scope-target":
            case "inherited-custom-scope-target":
            case "custom-scope-source":
            case "inherited-custom-scope-source":
                var scopeType = shape.StartsWith("inherited-", StringComparison.Ordinal) ? "InheritedScope" : "CustomScope";
                var target = "<Border Visibility=\"" + value + "\" />";
                var editor = "<TextBox x:Name=\"Editor\" />";
                body = shape.EndsWith("-source", StringComparison.Ordinal)
                    ? "<Grid><local:" + scopeType + ">" + editor + "</local:" + scopeType + ">" + target + "</Grid>"
                    : "<Grid>" + editor + "<local:" + scopeType + ">" + target + "</local:" + scopeType + "></Grid>";
                break;
            default: throw new ArgumentOutOfRangeException(nameof(shape));
        }

        AssertAuthoredFailure(Prepare(body, model), value);
    }

    private static void AssertAuthoredFailure(NativeFixture fixture, string value)
    {
        fixture.AssertFailure("TX0201");
        var rawValue = value.Replace("&quot;", "\"").Replace("&amp;", "&");
        var owner = Assert.Single(XDocument.Parse(fixture.Input.Text, LoadOptions.SetLineInfo).Descendants()
            .Attributes().Where(attribute => attribute.Value == rawValue));
        var location = (IXmlLineInfo)owner;
        var error = Assert.Single(fixture.Result.Diagnostics.Where(diagnostic => diagnostic.Id == "TX0201"
            && diagnostic.Line == location.LineNumber && diagnostic.Column == location.LinePosition));
        Assert.True(error.IsError);
        Assert.Equal(fixture.Input.FilePath, error.FilePath);
    }


    private const string NamedSearchExpression =
        "{= SearchBox.Text.Length > 0 &amp;&amp; FilterBox.Text.Length > 0 &amp;&amp; !IsBusy}";

    private static NativeFixture PrepareDirectSearch() => Prepare($$"""
        <Grid>
          <TextBox x:Name="SearchBox" />
          <TextBox Name="FilterBox" />
          <Border Tag="{{NamedSearchExpression}}" />
        </Grid>
        """, model: "local:SearchModel");

    [Fact]
    public void Direct_named_controls_keep_separate_paths_and_follow_live_changes()
    {
        ExceptionDispatchInfo? failure = null;
        var thread = new Thread(() =>
        {
            try
            {
                var binding = Factory(PrepareDirectSearch(), out var assembly);
                var paths = binding.Bindings.OfType<Binding>().ToArray();
                foreach (var name in new[] { "SearchBox", "FilterBox" })
                    Assert.Contains(paths, path => path.ElementName == name && Observes(path, "Text") && Observes(path, "Length"));
                Assert.Contains(paths, path => string.IsNullOrEmpty(path.ElementName) && Observes(path, "IsBusy"));

                var modelType = assembly.GetType("NativePrepareFixture.SearchModel", throwOnError: true)!;
                var model = Activator.CreateInstance(modelType)!;
                var busy = modelType.GetProperty("IsBusy")!;
                var root = new Grid { DataContext = model };
                NameScope.SetNameScope(root, new NameScope());
                var search = new TextBox();
                var filter = new TextBox();
                var target = new Border();
                root.Children.Add(search);
                root.Children.Add(filter);
                root.Children.Add(target);
                root.RegisterName("SearchBox", search);
                root.RegisterName("FilterBox", filter);

                try
                {
                    BindingOperations.SetBinding(target, FrameworkElement.TagProperty, binding);
                    AssertResult(false);
                    search.Text = "pump";
                    AssertResult(false);
                    filter.Text = "available";
                    AssertResult(true);
                    search.Text = string.Empty;
                    AssertResult(false);
                    search.Text = "valve";
                    AssertResult(true);
                    busy.SetValue(model, true);
                    AssertResult(false);
                    busy.SetValue(model, false);
                    AssertResult(true);
                    filter.Text = string.Empty;
                    AssertResult(false);
                    Assert.False(target.IsLoaded);
                    Assert.Null(PresentationSource.FromVisual(root));
                }
                finally
                {
                    BindingOperations.ClearBinding(target, FrameworkElement.TagProperty);
                    root.DataContext = null;
                }

                void AssertResult(bool expected)
                {
                    Dispatcher.CurrentDispatcher.Invoke(static () => { }, DispatcherPriority.ApplicationIdle);
                    Assert.Equal(expected, Assert.IsType<bool>(target.Tag));
                }
            }
            catch (Exception error)
            {
                failure = ExceptionDispatchInfo.Capture(error);
            }
            finally
            {
                Dispatcher.CurrentDispatcher.InvokeShutdown();
            }
        }) { IsBackground = true };
        thread.SetApartmentState(ApartmentState.STA);
        thread.Start();
        Assert.True(thread.Join(TimeSpan.FromSeconds(20)), "Detached WPF named-control expression checks timed out.");
        failure?.Throw();
    }

    [Fact]
    public void Direct_named_controls_are_visible_from_a_direct_inline_style()
    {
        var binding = Factory(Prepare("""
            <Grid>
              <TextBox x:Name="SearchBox" />
              <Border>
                <Border.Style>
                  <Style TargetType="Border" x:DataType="local:Model">
                    <Setter Property="Tag" Value="{= SearchBox.Text.Length > 0}" />
                  </Style>
                </Border.Style>
              </Border>
            </Grid>
            """));
        Assert.Contains(binding.Bindings.OfType<Binding>(), path => path.ElementName == "SearchBox"
            && Observes(path, "Text") && Observes(path, "Length"));
    }

    [Fact]
    public void A_named_control_can_share_the_preset_brush_qualifier()
    {
        var fixture = Prepare("""
            <Grid>
              <TextBox x:Name="Brushes" />
              <Border Background="{= Brushes.Text.Length > 0 ? Brushes.IndianRed : Brushes.Transparent}" />
            </Grid>
            """);
        var binding = Factory(fixture);
        Assert.Contains(binding.Bindings.OfType<Binding>(), path => path.ElementName == "Brushes"
            && Observes(path, "Text") && Observes(path, "Length"));
    }

    [Fact]
    public void Inherited_model_members_take_precedence_over_a_named_control()
    {
        var binding = Factory(Prepare("""
            <Grid>
              <TextBox x:Name="SearchBox" />
              <Border Tag="{= SearchBox.Ready}" />
            </Grid>
            """, model: "local:SearchShadowModel"));
        var paths = binding.Bindings.OfType<Binding>().ToArray();
        Assert.All(paths, path => Assert.True(string.IsNullOrEmpty(path.ElementName)));
        Assert.Contains(paths, path => Observes(path, "SearchBox") && Observes(path, "Ready"));
    }

    [Theory]
    [InlineData("<Grid>target</Grid>")]
    [InlineData("<Grid><TextBox x:Name='SearchBox' /><TextBox Name='SearchBox' />target</Grid>")]
    [InlineData("<Grid><c:TextBox xmlns:c='http://schemas.microsoft.com/winfx/2006/xaml/presentation?true' x:Name='SearchBox' />target</Grid>")]
    [InlineData("<Grid><local:CustomScope><TextBox x:Name='SearchBox' /></local:CustomScope>target</Grid>")]
    [InlineData("<Grid><TextBox x:Name='SearchBox' /><local:InheritedScope>target</local:InheritedScope></Grid>")]
    [InlineData("<Grid><Grid.Resources><TextBox x:Key='Editor' x:Name='SearchBox' /></Grid.Resources>target</Grid>")]
    [InlineData("<Grid><Grid.Resources><Border x:Key='Target' x:DataType='local:Model' Tag='{= SearchBox.Text.Length > 0}' /></Grid.Resources><TextBox x:Name='SearchBox' /></Grid>")]
    [InlineData("<Grid><Grid.Resources><DataTemplate x:Key='T' x:DataType='local:Model'>target</DataTemplate></Grid.Resources><TextBox x:Name='SearchBox' /></Grid>")]
    [InlineData("<Grid><Grid.Resources><DataTemplate x:Key='T'><TextBox x:Name='SearchBox' /></DataTemplate></Grid.Resources>target</Grid>")]
    public void Direct_named_control_errors_report_the_authored_attribute(string layout)
    {
        const string value = "{= SearchBox.Text.Length > 0}";
        var fixture = Prepare(layout.Replace("target", "<Border Tag='" + value + "' />", StringComparison.Ordinal));
        AssertAuthoredFailure(fixture, value);
    }

    [Fact]
    public void An_unreadable_model_member_cannot_be_rebound_to_a_named_control()
    {
        const string value = "{= SearchBox.Text.Length > 0}";
        var fixture = Prepare("""
            <Grid>
              <TextBox x:Name="SearchBox" />
              <Border Tag="{= SearchBox.Text.Length > 0}" />
            </Grid>
            """, model: "local:UnreadableSearchShadowModel");
        AssertAuthoredFailure(fixture, value);
    }

    [Fact]
    public void Named_page_root_observes_a_readonly_code_behind_dependency_property_from_a_trigger()
    {
        var resolution = PrepareNamedRoot("Ready", "");
        var paths = Factory(resolution).Bindings.OfType<Binding>().ToArray();
        Assert.Contains(paths, binding => string.IsNullOrEmpty(binding.ElementName) && Observes(binding, "Flag"));
        Assert.Contains(paths, binding => binding.ElementName == "PageRoot" &&
            binding.Path?.PathParameters.OfType<DependencyProperty>().Any(property =>
                property.Name == "Ready" && property.ReadOnly &&
                property.OwnerType.FullName == "NativePrepareFixture.View") == true);
    }

    [Theory]
    [InlineData("MissingProperty", false, false)]
    [InlineData("Ready", true, false)]
    [InlineData("Ready", false, true)]
    public void Named_page_root_requires_a_known_member_and_a_unique_lexical_name(
        string member, bool customScope, bool duplicateName)
    {
        var fixture = PrepareNamedRoot(member, customScope ? "[System.Windows.Markup.NameScopeProperty(nameof(Scope))]" : "",
            duplicateName ? "<Border x:Name=\"PageRoot\" />" : "");
        fixture.AssertFailure("TX0201");
        var attribute = (IXmlLineInfo)XDocument.Parse(fixture.Input.Text, LoadOptions.SetLineInfo)
            .Descendants(XName.Get("DataTrigger", NativeTestSchema.Presentation)).Single().Attribute("Binding")!;
        var diagnostic = Assert.Single(fixture.Result.Diagnostics.Where(item => item.Id == "TX0201" && item.IsError));
        Assert.Equal(attribute.LineNumber, diagnostic.Line);
        Assert.Equal(attribute.LinePosition, diagnostic.Column);
        Assert.Equal(fixture.Input.FilePath, diagnostic.FilePath);
    }

    private static NativeFixture PrepareNamedRoot(string member, string classAttribute, string extraNode = "")
        => NativeTestSchema.Prepare($$"""
            <Grid>
              {{extraNode}}
              <ItemsControl>
                <ItemsControl.Style>
                  <Style TargetType="ItemsControl" x:DataType="local:Model">
                    <Style.Triggers>
                      <DataTrigger Binding="{wx:Expression 'Flag &amp;&amp; Element.{{member}}', ElementName=PageRoot}" Value="True">
                        <Setter Property="Visibility" Value="Collapsed" />
                      </DataTrigger>
                    </Style.Triggers>
                  </Style>
                </ItemsControl.Style>
              </ItemsControl>
            </Grid>
            """, declarations: "x:Name=\"PageRoot\"", extraSource: $$"""
            namespace NativePrepareFixture {
              {{classAttribute}}
              public partial class View {
                public System.Windows.Markup.INameScope Scope { get; } = new System.Windows.NameScope();
                private static readonly System.Windows.DependencyPropertyKey ReadyPropertyKey =
                    System.Windows.DependencyProperty.RegisterReadOnly(nameof(Ready), typeof(bool), typeof(View), new System.Windows.PropertyMetadata(false));
                public static readonly System.Windows.DependencyProperty ReadyProperty = ReadyPropertyKey.DependencyProperty;
                public bool Ready => (bool)GetValue(ReadyProperty);
              }
            }
            """);

    private static string Page(string value)
        => "<Grid>\n<TextBox x:Name=\"Editor\" />\n<Border Visibility=\"" + value + "\" />\n</Grid>";

    private static NativeFixture Prepare(string body, string? model = "local:Model")
        => NativeTestSchema.Prepare(body, dataType: model, declarations: "xmlns:e=\"urn:typed-xaml\"", extraSource: Models);

    private static MultiBinding Factory(NativeFixture fixture) => Factory(fixture, out _);

    private static MultiBinding Factory(NativeFixture fixture, out Assembly assembly)
    {
        fixture.AssertSuccess(1);
        using var image = new MemoryStream();
        var emitted = fixture.Compilation.AddSyntaxTrees(CSharpSyntaxTree.ParseText(fixture.Result.GeneratedSource))
            .Emit(image, cancellationToken: TestContext.Current.CancellationToken);
        Assert.True(emitted.Success, string.Join(Environment.NewLine, emitted.Diagnostics));
        assembly = Assembly.Load(image.ToArray());
        var factory = assembly.GetTypes().SelectMany(type => type.GetMethods(
            BindingFlags.Static | BindingFlags.Public | BindingFlags.NonPublic | BindingFlags.DeclaredOnly))
            .Single(method => method.Name.StartsWith("__WXSG_CreateNativeBinding_", StringComparison.Ordinal));
        return Assert.IsType<MultiBinding>(factory.Invoke(null, new object[] { 0 }));
    }

    private static bool Observes(Binding binding, string member)
        => binding.Path?.Path?.Contains(member, StringComparison.Ordinal) == true
            || binding.Path?.PathParameters.OfType<PropertyDescriptor>().Any(property => property.Name == member) == true
            || binding.Path?.PathParameters.OfType<DependencyProperty>().Any(property => property.Name == member) == true;

    private const string Models = """
        namespace NativePrepareFixture {
          [System.Windows.Markup.NameScopeProperty("Scope")]
          public class CustomScope : System.Windows.Controls.StackPanel {
            public System.Windows.Markup.INameScope Scope { get; } = new System.Windows.NameScope();
          }
          public class InheritedScope : CustomScope { }
          public class NotifyingEditor : System.Windows.FrameworkElement {
            public bool Ready => throw new System.InvalidOperationException("Schema getters must not run.");
            public event System.EventHandler ReadyChanged { add {} remove {} }
          }
          public class VmElementModel : System.ComponentModel.INotifyPropertyChanged {
            public ElementState Element => throw new System.InvalidOperationException("Schema getters must not run.");
            public string Name => throw new System.InvalidOperationException("Schema getters must not run.");
            public bool Flag => throw new System.InvalidOperationException("Schema getters must not run.");
            public event System.ComponentModel.PropertyChangedEventHandler? PropertyChanged { add {} remove {} }
          }

          public sealed class SearchModel : System.ComponentModel.INotifyPropertyChanged {
            private bool isBusy;
            public bool IsBusy {
              get => isBusy;
              set {
                if (isBusy == value) return;
                isBusy = value;
                PropertyChanged?.Invoke(this, new(nameof(IsBusy)));
              }
            }
            public event System.ComponentModel.PropertyChangedEventHandler? PropertyChanged;
          }
          public class SearchShadowBase {
            public ElementState SearchBox => throw new System.InvalidOperationException("Schema getters must not run.");
          }
          public sealed class SearchShadowModel : SearchShadowBase { }
          public sealed class UnreadableSearchShadowModel {
            public readonly System.Windows.Controls.TextBox SearchBox = new();
          }
          public class ElementState : System.ComponentModel.INotifyPropertyChanged {
            public bool Ready => throw new System.InvalidOperationException("Schema getters must not run.");
            public event System.ComponentModel.PropertyChangedEventHandler? PropertyChanged { add {} remove {} }
          }
        }
        """;
}
