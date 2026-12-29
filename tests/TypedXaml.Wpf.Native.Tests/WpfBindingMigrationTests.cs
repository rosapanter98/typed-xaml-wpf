using System;
using System.Collections.Generic;
using System.Linq;
using System.Xml;
using System.Xml.Linq;
using Microsoft.CodeAnalysis.Text;
using XamlToCSharpGenerator.Core.Models;
using TypedXaml.Wpf.Core.Binding;
using TypedXaml.Wpf.Core.Native;
using Xunit;

namespace TypedXaml.Wpf.Native.Tests;

public sealed class WpfBindingMigrationTests
{
    [Theory]
    [InlineData("PriorityBinding")]
    [InlineData("MultiBinding")]
    public void Baseline_identifies_the_actual_target_member_of_each_binding_in_a_collection(string collection)
    {
        var fixture = PrepareDisplayMigration($$"""
            <TextBlock x:Name="Contact">
              <TextBlock.Text><{{collection}}><Binding Path="Missing"/></{{collection}}></TextBlock.Text>
              <TextBlock.Tag><{{collection}}><Binding Path="Missing"/></{{collection}}></TextBlock.Tag>
            </TextBlock>
            """);
        var findings = WpfSemanticBinder.ClassifyMigrationBindings(fixture.ParseOriginal(),
            fixture.Input.Text, fixture.Compilation, TestContext.Current.CancellationToken);
        Assert.Equal(new[] { "Contact/TextBlock.Text", "Contact/TextBlock.Tag" },
            findings.Select(finding => finding.TargetMember));
    }

    [Fact]
    public void Baseline_distinguishes_different_target_types_with_the_same_simple_name()
    {
        var fixture = NativeTestSchema.Prepare("""
            <StackPanel xmlns:first="clr-namespace:First" xmlns:alias="clr-namespace:First" xmlns:second="clr-namespace:Second">
              <first:Caption Text="{Binding Missing}"/>
              <alias:Caption><alias:Caption.Text><Binding Path="Missing"/></alias:Caption.Text></alias:Caption>
              <second:Caption Text="{Binding Missing}"/>
            </StackPanel>
            """, extraSource: """
            namespace First { public sealed class Caption : System.Windows.Controls.TextBox { } }
            namespace Second { public sealed class Caption : System.Windows.Controls.TextBox { } }
            """);
        var findings = WpfSemanticBinder.ClassifyMigrationBindings(fixture.ParseOriginal(),
            fixture.Input.Text, fixture.Compilation, TestContext.Current.CancellationToken);
        Assert.Equal(3, findings.Length);
        Assert.All(findings, finding => Assert.NotNull(finding.TargetMember));
        Assert.Equal(findings[0].TargetMember, findings[1].TargetMember);
        Assert.NotEqual(findings[0].TargetMember, findings[2].TargetMember);
    }

    [Fact]
    public void Stock_bindings_distinguish_valid_paths_from_supported_conversions()
    {
        var fixture = PrepareDisplayMigration("""
            <StackPanel>
              <TextBlock Text="{Binding Name}" />
              <TextBlock Text="{Binding Child.Name}" />
              <TextBlock Text="{Binding Path=Name, StringFormat='Prefix {0}'}" />
              <TextBlock Text="{Binding Missing}" />
              <TextBlock Text="{Binding Tag, ElementName=Other}" />
              <TextBlock Text="{Binding Child[0].Name}" />
              <TextBlock Text="{Binding Path=Name, Mode=TwoWay}" />
              <TextBlock><TextBlock.Text><Binding Path="Name" Mode="OneWay" /></TextBlock.Text></TextBlock>
              <ui:SourceLabel Text="{Binding Name, Mode=OneWay}" />
              <TextBlock x:DataType="local:RowModel" Text="{Binding Name}" />
              <TextBlock Text="{Binding Name, BindsDirectlyToSource=True}" />
              <TextBlock><TextBlock.Text><Binding Path="Name" Mode="OneWay" BindsDirectlyToSource="True" /></TextBlock.Text></TextBlock>
            </StackPanel>
            """, declarations: " xmlns:ui=\"urn:native-tests:controls\"");
        var document = fixture.ParseOriginal();
        var token = TestContext.Current.CancellationToken;
        var findings = WpfSemanticBinder.ClassifyMigrationBindings(document, fixture.Input.Text, fixture.Compilation, token);

        Assert.Equal(new[]
        {
            WpfBindingMigrationKind.Convertible,
            WpfBindingMigrationKind.Valid,
            WpfBindingMigrationKind.Valid,
            WpfBindingMigrationKind.Broken,
            WpfBindingMigrationKind.Unverified,
            WpfBindingMigrationKind.Unverified,
            WpfBindingMigrationKind.Broken,
            WpfBindingMigrationKind.Valid,
            WpfBindingMigrationKind.Valid,
            WpfBindingMigrationKind.Valid,
            WpfBindingMigrationKind.Unverified,
            WpfBindingMigrationKind.Unverified
        }, findings.Select(finding => finding.Kind));
        Assert.Equal(new[] { "Name", "Child.Name", "Name", "Missing", "Tag", "Child[0].Name", "Name", "Name", "Name", "Name", "Name", "Name" },
            findings.Select(finding => finding.Path));
        AssertLocations(fixture, findings);
        var repeated = WpfSemanticBinder.ClassifyMigrationBindings(document, fixture.Input.Text, fixture.Compilation, token);
        Assert.Equal(findings.Select(finding => finding with { Edits = [] }),
            repeated.Select(finding => finding with { Edits = [] }));
        Assert.Equal(findings.SelectMany(finding => finding.Edits), repeated.SelectMany(finding => finding.Edits));

        var warnings = WpfSemanticBinder.ValidateNativeBindingPaths(document, fixture.Compilation, token);
        Assert.Equal(findings.Where(finding => finding.Kind == WpfBindingMigrationKind.Broken)
            .Select(finding => (finding.Line, finding.Column)), warnings.Select(warning => (warning.Line, warning.Column)));
        Assert.All(warnings, warning => Assert.Equal("TX0210", warning.Id));
        Assert.Contains("requires a public setter", warnings[1].Message);
        PrepareDisplayMigration("""<TextBlock Text="{wx:Bind Name, Mode=OneWay}" />""").AssertSuccess(1);
    }

    [Theory]
    [InlineData("{Binding Name}")]
    [InlineData("{Binding Path=Name, Mode=OneWay}")]
    public void Display_text_migration_requires_stable_runtime_property_identity(string binding)
    {
        var fixture = NativeTestSchema.Prepare($$"""
            <StackPanel>
              <TextBlock Text="{{binding}}" />
              <TextBlock x:DataType="local:SealedEjectionModel" Text="{{binding}}" />
            </StackPanel>
            """, extraSource: SealedEjectionModelSource + """

            namespace NativePrepareFixture
            {
                public sealed class DerivedDisplayModel : Model
                {
                    public new string Name => "Derived";
                }
            }
            """);
        var token = TestContext.Current.CancellationToken;
        var text = fixture.Input.Text;
        var findings = WpfSemanticBinder.ClassifyMigrationBindings(fixture.ParseOriginal(), text, fixture.Compilation, token);
        Assert.Equal(new[] { WpfBindingMigrationKind.Valid, WpfBindingMigrationKind.Convertible }, findings.Select(finding => finding.Kind));
        Assert.Empty(findings[0].Edits);
        var first = new TextSpan(text.IndexOf(binding, StringComparison.Ordinal), 0);
        var second = new TextSpan(text.LastIndexOf(binding, StringComparison.Ordinal), 0);
        Assert.Null(WpfBindingMigrationService.FindQuickFix(fixture.Input, fixture.Compilation, first, fixture.Options, token));
        var fix = WpfBindingMigrationService.FindQuickFix(fixture.Input, fixture.Compilation, second, fixture.Options, token);
        Assert.NotNull(fix);
        Assert.Equal(findings[1].Edits.ToArray(), fix.Edits.ToArray());
    }


    [Theory]
    [InlineData("public sealed")]
    [InlineData("internal")]
    public void One_way_migration_checks_stock_target_types_and_recompiles_each_edit(string modifiers)
    {
        var fixture = NativeTestSchema.Prepare("""
            <StackPanel>
              <Button Command="{Binding Save}" IsEnabled="{Binding Path=Ready, Mode=Default}" />
              <ListBox ItemsSource="{Binding Rows, Mode=OneWay}" />
              <DataGrid ItemsSource="{Binding Rows}" />
            </StackPanel>
            """, dataType: "local:ActionModel", extraSource: ActionModelSource(modifiers));
        var token = TestContext.Current.CancellationToken;
        var original = fixture.Input.Text;
        var findings = WpfSemanticBinder.ClassifyMigrationBindings(fixture.ParseOriginal(), original, fixture.Compilation, token);
        Assert.Equal(new[] { "Save", "Ready", "Rows", "Rows" }, findings.Select(finding => finding.Path));
        foreach (var finding in findings)
        {
            Assert.Equal(WpfBindingMigrationKind.Convertible, finding.Kind);
            var edit = Assert.Single(finding.Edits);
            Assert.Equal("{wx:Bind " + finding.Path + ", Mode=OneWay}", edit.NewText);
            var fix = WpfBindingMigrationService.FindQuickFix(fixture.Input, fixture.Compilation,
                new TextSpan(edit.Start, 0), fixture.Options, token);
            Assert.NotNull(fix);
            Assert.Equal(edit, Assert.Single(fix.Edits));
        }

        var migrated = Apply(original, findings.SelectMany(finding => finding.Edits));
        var result = new WpfNativeBindingCompiler().Prepare(fixture.Input with { Text = migrated }, fixture.Compilation, fixture.Options, token);
        (fixture with { Result = result }).AssertSuccess(4);
    }

    [Fact]
    public void Migration_keeps_parameterized_commands_that_would_add_a_typed_parameter_contract()
    {
        var fixture = NativeTestSchema.Prepare("""
            <StackPanel>
              <Button Command="{Binding Checkout}" CommandParameter="42" />
              <Button Command="{Binding Checkout}"><Button.CommandParameter><x:Null /></Button.CommandParameter></Button>
              <Button Command="{Binding Checkout}" />
            </StackPanel>
            """, dataType: "local:ActionModel",
            extraSource: ActionModelSource("public sealed",
                "public CommunityToolkit.Mvvm.Input.IRelayCommand<int> Checkout => null!;"),
            reference: NativeTestSchema.ControlReference("CommunityToolkit.Mvvm",
                "namespace CommunityToolkit.Mvvm.Input { public interface IRelayCommand<T> : System.Windows.Input.ICommand { } }"));
        var findings = WpfSemanticBinder.ClassifyMigrationBindings(fixture.ParseOriginal(), fixture.Input.Text,
            fixture.Compilation, TestContext.Current.CancellationToken);
        Assert.Equal(new[] { WpfBindingMigrationKind.Valid, WpfBindingMigrationKind.Valid, WpfBindingMigrationKind.Convertible },
            findings.Select(finding => finding.Kind));
    }

    [Fact]
    public void One_way_migration_keeps_runtime_conversions_custom_controls_and_nested_collections()
    {
        var fixture = NativeTestSchema.Prepare("""
            <StackPanel>
              <Button Command="{Binding Unknown}" IsEnabled="{Binding Optional}" />
              <Button Command="{Binding Save, Converter={StaticResource Convert}}" IsEnabled="{Binding Ready, Mode=OneTime}" />
              <Button Command="{Binding Save, ElementName=Other}" IsEnabled="{Binding Ready, Mode=TwoWay}" />
              <ListBox ItemsSource="{Binding Name}" />
              <ListBox ItemsSource="{Binding Unknown}" />
              <local:CustomButton Command="{Binding Save}" IsEnabled="{Binding Ready}" />
              <ItemsControl>
                <ItemsControl.ItemTemplate>
                  <DataTemplate DataType="{x:Type local:ActionModel}">
                    <ListBox ItemsSource="{Binding Rows}" />
                  </DataTemplate>
                </ItemsControl.ItemTemplate>
              </ItemsControl>
            </StackPanel>
            """, dataType: "local:ActionModel", extraSource: ActionModelSource("public sealed"));
        var findings = WpfSemanticBinder.ClassifyMigrationBindings(fixture.ParseOriginal(), fixture.Input.Text,
            fixture.Compilation, TestContext.Current.CancellationToken);
        Assert.Equal(11, findings.Length);
        Assert.All(findings, finding => Assert.Empty(finding.Edits));
    }

    [Theory]
    [InlineData("public", "", "")]
    [InlineData("internal", "public class Nested : ActionModel { public new bool Ready => false; }", "")]
    [InlineData("internal", "", "[assembly: System.Runtime.CompilerServices.InternalsVisibleTo(\"Friend\")]")]
    public void One_way_migration_rejects_an_open_model_even_for_nonvirtual_getters(string modifiers, string nested, string attribute)
    {
        var fixture = NativeTestSchema.Prepare("""<Button IsEnabled="{Binding Ready}" />""",
            dataType: "local:ActionModel", extraSource: attribute + ActionModelSource(modifiers, nested));
        var finding = Assert.Single(WpfSemanticBinder.ClassifyMigrationBindings(fixture.ParseOriginal(), fixture.Input.Text,
            fixture.Compilation, TestContext.Current.CancellationToken));
        Assert.Equal(WpfBindingMigrationKind.Valid, finding.Kind);
        Assert.Empty(finding.Edits);
    }

    private static string ActionModelSource(string modifiers, string nested = "") => $$"""
        namespace NativePrepareFixture
        {
            public class CustomButton : System.Windows.Controls.Button { }
            {{modifiers}} class ActionModel : System.ComponentModel.INotifyPropertyChanged
            {
                public event System.ComponentModel.PropertyChangedEventHandler? PropertyChanged;
                public System.Windows.Input.ICommand? Save => null;
                public string[] Rows => new string[0];
                public string Name => "test";
                public object Unknown => new object();
                public bool? Optional => null;
                public bool Ready => true;
                {{nested}}
            }
        }
        """;

    [Fact]
    public void Migration_and_native_advice_respect_known_default_target_mode()
    {
        var fixture = NativeTestSchema.Prepare("""
            <StackPanel>
              <TextBox Text="{Binding Name}" />
              <TextBox Text="{Binding Name, Mode=OneWay}" />
              <ui:SourceLabel Text="{Binding Name}" />
            </StackPanel>
            """, dataType: "local:ReadOnlyModel", extraSource: """
            namespace NativePrepareFixture
            {
                public sealed class ReadOnlyModel
                {
                    public string Name => "";
                }
            }
            """);
        var document = fixture.ParseOriginal();
        var token = TestContext.Current.CancellationToken;
        var findings = WpfSemanticBinder.ClassifyMigrationBindings(document, fixture.Input.Text, fixture.Compilation, token);

        Assert.Equal(new[]
        {
            WpfBindingMigrationKind.Broken, WpfBindingMigrationKind.Valid, WpfBindingMigrationKind.Unverified
        }, findings.Select(finding => finding.Kind));
        Assert.Contains("public setter for TwoWay", findings[0].Message);
        Assert.Contains("target metadata", findings[2].Message);

        var advisory = Assert.Single(WpfSemanticBinder.ValidateNativeBindingPaths(document, fixture.Compilation, token));
        Assert.Equal("TX0224", advisory.Id);
        Assert.False(advisory.IsError);
        Assert.Equal((findings[0].Line, findings[0].Column), (advisory.Line, advisory.Column));
        Assert.Empty(WpfSemanticBinder.ValidateBindingPaths(document, fixture.Compilation, token));
    }

    [Fact]
    public void Migration_leaves_default_write_on_a_polymorphic_source_unverified()
    {
        var fixture = NativeTestSchema.Prepare("""
            <StackPanel>
              <TextBox Text="{Binding Polymorphic.Name}" />
              <TextBox Text="{Binding Polymorphic.Name, Mode=TwoWay}" />
            </StackPanel>
            """, dataType: "local:MigrationRoot", extraSource: """
            namespace NativePrepareFixture
            {
                public sealed class MigrationRoot
                {
                    public ReadOnlyModel Polymorphic => new WritableModel();
                }

                public class ReadOnlyModel
                {
                    public string Name => "";
                }

                public sealed class WritableModel : ReadOnlyModel
                {
                    public new string Name { get; set; } = "";
                }
            }
            """);
        var findings = WpfSemanticBinder.ClassifyMigrationBindings(fixture.ParseOriginal(), fixture.Input.Text,
            fixture.Compilation, TestContext.Current.CancellationToken);
        Assert.Equal(new[] { WpfBindingMigrationKind.Unverified, WpfBindingMigrationKind.Broken },
            findings.Select(finding => finding.Kind));
        Assert.Contains("runtime source type", findings[0].Message, StringComparison.Ordinal);
        Assert.All(findings, finding => Assert.Empty(finding.Edits));
    }

    [Theory]
    [InlineData("{Binding Name}", "{wx:Bind Name}")]
    [InlineData("{Binding Path=Name, Mode=Default, UpdateSourceTrigger=Default}", "{wx:Bind Name, Mode=Default, UpdateSourceTrigger=Default}")]
    [InlineData("{Binding Name, Mode=TwoWay, UpdateSourceTrigger=PropertyChanged}", "{wx:Bind Name, Mode=TwoWay, UpdateSourceTrigger=PropertyChanged}")]
    [InlineData("{Binding Name, UpdateSourceTrigger=LostFocus}", "{wx:Bind Name, UpdateSourceTrigger=LostFocus}")]
    [InlineData("{Binding Name, Mode=TwoWay, UpdateSourceTrigger=Explicit}", "{wx:Bind Name, Mode=TwoWay, UpdateSourceTrigger=Explicit}")]
    [InlineData("{Binding Name}", "{wx:Bind Name, Mode=Default}", "wx:Scope.DefaultBindMode='OneTime'")]
    [InlineData("{Binding Name}", "{wx:Bind Name, UpdateSourceTrigger=Default}", "wx:Scope.DefaultUpdateSourceTrigger='PropertyChanged'")]
    [InlineData("{Binding Name, UpdateSourceTrigger=LostFocus}", "{wx:Bind Name, UpdateSourceTrigger=LostFocus}", "wx:Scope.DefaultUpdateSourceTrigger='Explicit'")]
    public void Editable_stock_text_binding_preserves_mode_and_trigger_in_batch_and_quick_actions(
        string before, string after, string pageMode = "")
    {
        var fixture = NativeTestSchema.Prepare($$"""<wpf:TextBox Tag="unchanged" Text="{{before}}" />""",
            dataType: "local:SealedEjectionModel", extraSource: SealedEjectionModelSource,
            declarations: """ xmlns:wpf="http://schemas.microsoft.com/winfx/2006/xaml/presentation" """ + pageMode);
        var token = TestContext.Current.CancellationToken;
        var original = fixture.Input.Text;
        var finding = Assert.Single(WpfSemanticBinder.ClassifyMigrationBindings(fixture.ParseOriginal(), original, fixture.Compilation, token));
        Assert.Equal(WpfBindingMigrationKind.Convertible, finding.Kind);
        Assert.Contains("TextBox.Text", finding.Message);
        AssertLocations(fixture, [finding]);

        var fix = WpfBindingMigrationService.FindQuickFix(fixture.Input, fixture.Compilation,
            new TextSpan(original.IndexOf(before, StringComparison.Ordinal), 0), fixture.Options, token);
        Assert.NotNull(fix);
        Assert.Equal(finding.Edits.ToArray(), fix.Edits.ToArray());
        Assert.True(fix.TryApply(original, out var migrated));
        Assert.Equal(original.Replace(before, after, StringComparison.Ordinal), migrated);
        Assert.Equal(migrated, Apply(original, finding.Edits));

        var result = new WpfNativeBindingCompiler().Prepare(fixture.Input with { Text = migrated }, fixture.Compilation, fixture.Options, token);
        (fixture with { Result = result }).AssertSuccess(1);
    }

    [Fact]
    public void Editable_text_binding_leaves_unproven_receivers_writers_targets_and_options_manual()
    {
        var fixture = NativeTestSchema.Prepare("""
            <StackPanel>
              <TextBox Text="{Binding Name, Mode=OneTime}" />
              <TextBox Text="{Binding Name, Mode=OneWayToSource}" />
              <TextBox Text="{Binding Name, Mode=OneWay}" />
              <TextBox Text="{Binding Name, UpdateSourceTrigger=Unknown}" />
              <TextBox Text="{Binding Name, UpdateSourceTrigger=LostFocus, UpdateSourceTrigger=Explicit}" />
              <TextBox Text="{Binding Name, Delay=100}" />
              <TextBox Text="{Binding Name, ElementName=Other}" />
              <TextBox Text="{Binding Child.Name}" />
              <TextBox Text="{Binding InitOnly}" />
              <TextBox Text="{Binding ReadOnly}" />
              <TextBox Text="{Binding PrivateSetter}" />
              <TextBox Text="{Binding Count}" />
              <TextBox x:DataType="local:UnsealedEditorModel" Text="{Binding Name}" />
              <TextBox x:DataType="local:ShadowedEditorModel" Text="{Binding Name}" />
              <local:CustomEditor Text="{Binding Name}" />
              <ComboBox IsEditable="True" Text="{Binding Name}" />
            </StackPanel>
            """, dataType: "local:SealedEjectionModel", extraSource: SealedEjectionModelSource + """

            namespace NativePrepareFixture
            {
                public class UnsealedEditorModel : System.ComponentModel.INotifyPropertyChanged
                {
                    public event System.ComponentModel.PropertyChangedEventHandler? PropertyChanged;
                    public string Name { get; set; } = "base";
                }
                public sealed class ShadowedEditorModel : UnsealedEditorModel
                {
                    public new string Name { get; set; } = "derived";
                }
                public sealed class CustomEditor : System.Windows.Controls.TextBox { }
            }
            """);
        var findings = WpfSemanticBinder.ClassifyMigrationBindings(fixture.ParseOriginal(), fixture.Input.Text,
            fixture.Compilation, TestContext.Current.CancellationToken);
        Assert.Equal(16, findings.Length);
        Assert.All(findings, finding =>
        {
            Assert.NotEqual(WpfBindingMigrationKind.Convertible, finding.Kind);
            Assert.Empty(finding.Edits);
        });
    }

    [Fact]
    public void Editable_text_binding_does_not_promote_a_design_only_source_contract()
    {
        var fixture = NativeTestSchema.Prepare("""<TextBox Text="{Binding Name}" />""",
            dataType: null, extraSource: SealedEjectionModelSource,
            declarations: """
                xmlns:d="http://schemas.microsoft.com/expression/blend/2008"
                d:DataContext="{d:DesignInstance local:SealedEjectionModel}"
                """);
        var token = TestContext.Current.CancellationToken;
        var finding = Assert.Single(WpfSemanticBinder.ClassifyMigrationBindings(fixture.ParseOriginal(),
            fixture.Input.Text, fixture.Compilation, token));
        Assert.Equal(WpfBindingMigrationKind.Valid, finding.Kind);
        Assert.Empty(finding.Edits);
        Assert.Null(WpfBindingMigrationService.FindQuickFix(fixture.Input, fixture.Compilation,
            new TextSpan(fixture.Input.Text.IndexOf("{Binding Name}", StringComparison.Ordinal), 0),
            fixture.Options, token));
    }

    [Fact]
    public void DesignInstance_is_canonical_scoped_and_only_used_for_migration()
    {
        var fixture = PrepareDisplayMigration("""
            <StackPanel>
              <TextBlock Text="{Binding Name, Mode=OneWay}" />
              <TextBlock Text="{Binding Missing}" />
              <StackPanel design:DataContext="{design:DesignInstance local:MigrationParentModel}">
                <TextBlock Text="{Binding ParentOnly}" />
                <TextBlock Text="{Binding Name}" x:DataType="local:MigrationModel" />
              </StackPanel>
              <StackPanel design:DataContext="{local:DesignInstance local:MigrationModel}">
                <TextBlock Text="{Binding Name}" />
              </StackPanel>
              <StackPanel DataContext="{Binding Child, Mode=OneWay}">
                <TextBlock Text="{Binding Name}" />
              </StackPanel>
            </StackPanel>
            """, dataType: null, declarations: """
             xmlns:design="http://schemas.microsoft.com/expression/blend/2008"
             xmlns:mc="http://schemas.openxmlformats.org/markup-compatibility/2006"
             mc:Ignorable="design"
             design:DataContext="{design:DesignInstance Type=local:MigrationModel, IsDesignTimeCreatable=False}"
            """);
        var document = fixture.ParseOriginal();
        var findings = WpfSemanticBinder.ClassifyMigrationBindings(document, fixture.Input.Text, fixture.Compilation,
            TestContext.Current.CancellationToken);

        Assert.Equal(new[]
        {
            WpfBindingMigrationKind.Convertible,
            WpfBindingMigrationKind.Broken,
            WpfBindingMigrationKind.Convertible,
            WpfBindingMigrationKind.Convertible,
            WpfBindingMigrationKind.Unverified,
            WpfBindingMigrationKind.Valid,
            WpfBindingMigrationKind.Unverified
        }, findings.Select(finding => finding.Kind));
        Assert.Contains("Declare the design type with tx:Scope.DataType", findings[0].Message);
        Assert.Contains("d:DesignInstance", findings[1].Message);
        Assert.DoesNotContain("Declare the design type", findings[3].Message);
        Assert.Contains("NativePrepareFixture.MigrationModel", findings[5].Message);
        AssertLocations(fixture, findings);
        Assert.Empty(WpfSemanticBinder.ValidateNativeBindingPaths(document, fixture.Compilation,
            TestContext.Current.CancellationToken));
    }

    [Fact]
    public void Stock_data_template_source_does_not_depend_on_view_design_type()
    {
        var fixture = PrepareDisplayMigration("""
            <StackPanel>
              <StackPanel.Resources>
                <DataTemplate DataType="{x:Type local:MigrationParentModel}">
                  <StackPanel>
                    <TextBlock Text="{Binding ParentOnly}" />
                    <TextBlock Text="{Binding Flag}" />
                  </StackPanel>
                </DataTemplate>
              </StackPanel.Resources>
              <TextBlock Text="{Binding ParentOnly}" />
            </StackPanel>
            """, dataType: null, declarations: """
             xmlns:design="http://schemas.microsoft.com/expression/blend/2008"
             design:DataContext="{design:DesignInstance local:MigrationModel}"
            """);
        var findings = WpfSemanticBinder.ClassifyMigrationBindings(fixture.ParseOriginal(), fixture.Input.Text,
            fixture.Compilation, TestContext.Current.CancellationToken);

        Assert.Equal(new[]
        {
            WpfBindingMigrationKind.Convertible, WpfBindingMigrationKind.Broken, WpfBindingMigrationKind.Broken
        }, findings.Select(finding => finding.Kind));
        Assert.DoesNotContain("Declare the design type", findings[0].Message);
        Assert.Contains("NativePrepareFixture.MigrationParentModel", findings[1].Message);
        Assert.Contains("NativePrepareFixture.MigrationModel", findings[2].Message);
        AssertLocations(fixture, findings);
    }

    [Fact]
    public void Migration_edits_quote_delimited_values_and_actual_type_owners_only()
    {
        var fixture = PrepareDisplayMigration("""
            <StackPanel>
              <TextBlock Tag='😀 &amp; keep' Text ='{Binding Name, Mode=Default}' />
              <TextBlock xmlns:wx="urn:shadow-wx" Text='{Binding Path=Name}' />
              <StackPanel xmlns:x="urn:shadow-x" design:DataContext="{design:DesignInstance local:MigrationParentModel}">
                <TextBlock Text="{Binding ParentOnly}" />
                <TextBlock Text="{Binding ParentOnly, StringFormat='Name: {0}'}" />
              </StackPanel>
            </StackPanel>
            """, dataType: null, declarations: """
             xmlns:tx="urn:unrelated"
             xmlns:design="http://schemas.microsoft.com/expression/blend/2008"
             xmlns:mc="http://schemas.openxmlformats.org/markup-compatibility/2006"
             mc:Ignorable="design"
             design:DataContext="{design:DesignInstance Type=local:MigrationModel}"
            """);
        fixture = fixture with { Input = fixture.Input with { Text = fixture.Input.Text.ReplaceLineEndings("\r\n") } };
        var token = TestContext.Current.CancellationToken;
        var findings = WpfSemanticBinder.ClassifyMigrationBindings(fixture.ParseOriginal(), fixture.Input.Text, fixture.Compilation, token);
        Assert.Equal(new[] { WpfBindingMigrationKind.Convertible, WpfBindingMigrationKind.Convertible,
            WpfBindingMigrationKind.Convertible, WpfBindingMigrationKind.Valid }, findings.Select(finding => finding.Kind));
        Assert.Equal(findings[0].Edits[0], findings[1].Edits[1]);
        Assert.Empty(findings[3].Edits);

        var migrated = Apply(fixture.Input.Text, findings.SelectMany(finding => finding.Edits));
        var expected = fixture.Input.Text
            .Replace("<UserControl ", "<UserControl xmlns:tx1=\"urn:typed-xaml\" ", StringComparison.Ordinal)
            .Replace("design:DataContext=\"{design:DesignInstance Type=local:MigrationModel}\"",
                "design:DataContext=\"{design:DesignInstance Type=local:MigrationModel}\" wx:Scope.DataType=\"local:MigrationModel\"", StringComparison.Ordinal)
            .Replace("design:DataContext=\"{design:DesignInstance local:MigrationParentModel}\"",
                "design:DataContext=\"{design:DesignInstance local:MigrationParentModel}\"" +
                " wx:Scope.DataType=\"local:MigrationParentModel\"", StringComparison.Ordinal)
            .Replace("{Binding Name, Mode=Default}", "{wx:Bind Name, Mode=OneWay}", StringComparison.Ordinal)
            .Replace("{Binding Path=Name}", "{tx1:Bind Name, Mode=OneWay}", StringComparison.Ordinal)
            .Replace("{Binding ParentOnly}", "{wx:Bind ParentOnly, Mode=OneWay}", StringComparison.Ordinal);
        Assert.Equal(expected, migrated);

        var result = new WpfNativeBindingCompiler().Prepare(fixture.Input with { Text = migrated }, fixture.Compilation, fixture.Options, token);
        (fixture with { Result = result }).AssertSuccess(3);
    }

    [Fact]
    public void Migration_declares_a_prefix_for_the_owner_and_reuses_a_targets_local_alias()
    {
        var fixture = PrepareDisplayMigration("""
            <StackPanel design:DataContext="{design:DesignInstance local:MigrationParentModel}">
              <TextBlock xmlns:typed="urn:typed-xaml" Text="{Binding ParentOnly}" />
              <TextBlock Text="{Binding ParentOnly}" />
            </StackPanel>
            """, dataType: null, declarations: """
             xmlns:tx="urn:unrelated"
             xmlns:design="http://schemas.microsoft.com/expression/blend/2008"
             xmlns:mc="http://schemas.openxmlformats.org/markup-compatibility/2006"
             mc:Ignorable="design"
            """);
        var source = fixture.Input.Text.Replace(" xmlns:wx=\"urn:typed-xaml\"", "", StringComparison.Ordinal);
        fixture = fixture with { Input = fixture.Input with { Text = source } };
        var token = TestContext.Current.CancellationToken;
        var findings = WpfSemanticBinder.ClassifyMigrationBindings(fixture.ParseOriginal(), source, fixture.Compilation, token);
        Assert.Equal(2, findings.Length);
        Assert.All(findings, finding => Assert.Equal(WpfBindingMigrationKind.Convertible, finding.Kind));
        Assert.Equal(findings[0].Edits.Take(2), findings[1].Edits.Take(2));
        var migrated = Apply(source, findings.SelectMany(finding => finding.Edits));
        var expected = source
            .Replace("<UserControl ", "<UserControl xmlns:tx1=\"urn:typed-xaml\" ", StringComparison.Ordinal)
            .Replace("design:DataContext=\"{design:DesignInstance local:MigrationParentModel}\"",
                "design:DataContext=\"{design:DesignInstance local:MigrationParentModel}\" tx1:Scope.DataType=\"local:MigrationParentModel\"", StringComparison.Ordinal)
            .Replace("xmlns:typed=\"urn:typed-xaml\" Text=\"{Binding ParentOnly}\"",
                "xmlns:typed=\"urn:typed-xaml\" Text=\"{typed:Bind ParentOnly, Mode=OneWay}\"", StringComparison.Ordinal)
            .Replace("Text=\"{Binding ParentOnly}\"", "Text=\"{tx1:Bind ParentOnly, Mode=OneWay}\"", StringComparison.Ordinal);
        Assert.Equal(expected, migrated);
        var result = new WpfNativeBindingCompiler().Prepare(fixture.Input with { Text = migrated }, fixture.Compilation, fixture.Options, token);
        (fixture with { Result = result }).AssertSuccess(2);
    }

    [Theory]
    [InlineData("x:DataType")]
    [InlineData("wx:Scope.DataType")]
    [InlineData("scope:DataType")]
    public void Authored_type_overrides_the_design_type_without_an_extra_declaration(string annotation)
    {
        var fixture = PrepareDisplayMigration($$"""
            <StackPanel {{annotation}}="local:MigrationModel">
              <TextBlock Text="{Binding Name}" />
            </StackPanel>
            """, dataType: null, declarations: """
             xmlns:scope="urn:typed-xaml:scope"
             xmlns:design="http://schemas.microsoft.com/expression/blend/2008"
             design:DataContext="{design:DesignInstance local:MigrationParentModel}"
            """);
        var token = TestContext.Current.CancellationToken;
        var document = WpfBindingMigrationService.CreateParser(fixture.Compilation, fixture.Options).Parse(fixture.Input).Document!;
        var finding = Assert.Single(WpfSemanticBinder.ClassifyMigrationBindings(document,
            fixture.Input.Text, fixture.Compilation, token));
        Assert.Equal(WpfBindingMigrationKind.Convertible, finding.Kind);
        var edit = Assert.Single(finding.Edits);
        Assert.Equal("{Binding Name}", edit.OldText);
        Assert.Equal("{wx:Bind Name, Mode=OneWay}", edit.NewText);
    }

    [Fact]
    public void Migration_requires_the_authored_text_to_match_the_proven_binding()
    {
        var fixture = PrepareDisplayMigration("""<TextBlock Text="{Binding Name}" />""");
        var unrelatedText = fixture.Input.Text.Replace("{Binding Name}", "{Binding Fake}", StringComparison.Ordinal);
        var finding = Assert.Single(WpfSemanticBinder.ClassifyMigrationBindings(fixture.ParseOriginal(),
            unrelatedText, fixture.Compilation, TestContext.Current.CancellationToken));
        Assert.Equal(WpfBindingMigrationKind.Valid, finding.Kind);
        Assert.Empty(finding.Edits);
    }

    [Fact]
    public void Stock_ejection_keeps_binding_adapters_in_markup_order_after_literal_replacements()
    {
        var fixture = NativeTestSchema.Prepare("""
            <StackPanel>
              <TextBlock Text="{wx:Bind Child.Name, Mode=OneWay}" />
              <TextBlock Text='{= Name + "!"}' />
              <wpf:TextBlock xmlns="clr-namespace:NativePrepareFixture" Text="{wx:Bind Name, Mode=OneWay}" />
              <TextBlock Text="{alias:Bind Name, Mode=OneWay}" />
            </StackPanel>
            """, dataType: "local:SealedEjectionModel",
            declarations: "xmlns:alias=\"urn:typed-xaml\" xmlns:wpf=\"" + NativeTestSchema.Presentation + "\"",
            extraSource: SealedEjectionModelSource);
        fixture.AssertSuccess(4);
        Assert.DoesNotContain("{Binding Path=Child.Name", fixture.Result.PreparedXaml, StringComparison.Ordinal);

        var ejected = PrepareStock(fixture);
        (fixture with { Result = ejected }).AssertSuccess(4);
        var text = XDocument.Parse(ejected.PreparedXaml).Descendants(XName.Get("TextBlock", NativeTestSchema.Presentation))
            .Select(element => element.Attribute("Text")!.Value).ToArray();
        Assert.Equal("{Binding Path=Child.Name, Mode=OneWay}", text[0]);
        Assert.EndsWith("MultiExtension Id=0}", text[1], StringComparison.Ordinal);
        Assert.EndsWith("Extension Id=1}", text[2], StringComparison.Ordinal);
        Assert.Equal("{Binding Path=Name, Mode=OneWay}", text[3]);
        Assert.Contains("case 0: return", ejected.GeneratedSource, StringComparison.Ordinal);
        Assert.Contains("case 1: return", ejected.GeneratedSource, StringComparison.Ordinal);
        Assert.DoesNotContain("case 2:", ejected.GeneratedSource, StringComparison.Ordinal);
    }

    [Fact]
    public void Stock_ejection_preserves_the_effective_view_update_trigger()
    {
        var fixture = NativeTestSchema.Prepare("""<TextBox Text="{wx:Bind Name}" />""",
            dataType: "local:SealedEjectionModel", extraSource: SealedEjectionModelSource,
            declarations: """wx:Scope.DefaultUpdateSourceTrigger="PropertyChanged" """);
        var ejected = PrepareStock(fixture);
        Assert.True(ejected.Success, string.Join(Environment.NewLine, ejected.Diagnostics));
        var textBox = Assert.Single(XDocument.Parse(ejected.PreparedXaml)
            .Descendants(XName.Get("TextBox", NativeTestSchema.Presentation)));
        Assert.Equal("{Binding Path=Name, Mode=Default, UpdateSourceTrigger=PropertyChanged}",
            (string?)textBox.Attribute("Text"));
    }

    [Fact]
    public void Stock_ejection_needs_no_factory_when_every_binding_can_be_literal()
    {
        var fixture = NativeTestSchema.Prepare("""<TextBlock Text="{wx:Bind Name, Mode=OneWay}" />""",
            dataType: "local:SealedEjectionModel", extraSource: SealedEjectionModelSource);
        var ejected = PrepareStock(fixture);
        Assert.True(ejected.Success, string.Join(Environment.NewLine, ejected.Diagnostics));
        Assert.Equal(1, ejected.BindingCount);
        Assert.Contains("{Binding Path=Name, Mode=OneWay}", ejected.PreparedXaml, StringComparison.Ordinal);
        Assert.DoesNotContain("__wxsg", ejected.PreparedXaml, StringComparison.Ordinal);
        Assert.Empty(ejected.GeneratedSource);
    }

    [Fact]
    public void Stock_ejection_keeps_the_Wpf_update_trigger_and_delay()
    {
        var fixture = NativeTestSchema.Prepare(
            """<TextBox Text="{wx:Bind Name, Mode=TwoWay, Debounce=250}" />""",
            dataType: "local:SealedEjectionModel", extraSource: SealedEjectionModelSource);

        var ejected = PrepareStock(fixture);
        Assert.True(ejected.Success, string.Join(Environment.NewLine, ejected.Diagnostics));
        var editor = Assert.Single(XDocument.Parse(ejected.PreparedXaml).Descendants(XName.Get("TextBox", NativeTestSchema.Presentation)));
        Assert.Equal("{Binding Path=Name, Mode=TwoWay, UpdateSourceTrigger=PropertyChanged, Delay=250}",
            (string?)editor.Attribute("Text"));
        Assert.Empty(ejected.GeneratedSource);
    }

    [Fact]
    public void Stock_ejection_keeps_typed_paths_with_unsealed_receivers()
    {
        var fixture = NativeTestSchema.Prepare("""
            <StackPanel>
              <TextBlock Text="{wx:Bind Name, Mode=OneWay}" />
              <TextBlock x:DataType="local:SealedEjectionHolder" Text="{wx:Bind Selected.Name, Mode=OneWay}" />
            </StackPanel>
            """, extraSource: """
            namespace NativePrepareFixture
            {
                public sealed class HiddenNameModel : Model
                {
                    public new string Name { get; } = "Derived";
                }

                public sealed class SealedEjectionHolder : Model
                {
                    public Model Selected { get; } = new HiddenNameModel();
                }
            }
            """);
        fixture.AssertSuccess(2);
        var ejected = PrepareStock(fixture);
        Assert.Equal(fixture.Result.PreparedXaml, ejected.PreparedXaml);
        Assert.Equal(fixture.Result.GeneratedSource, ejected.GeneratedSource);
    }

    [Fact]
    public void Stock_ejection_keeps_a_sealed_non_notifying_one_time_binding()
    {
        var fixture = NativeTestSchema.Prepare("""<TextBlock Text="{wx:Bind Name, Mode=OneTime}" />""",
            dataType: "local:ImmutableEjectionModel", extraSource: """
            namespace NativePrepareFixture
            {
                public sealed class ImmutableEjectionModel
                {
                    public string Name { get; } = "Model";
                }
            }
            """);
        fixture.AssertSuccess(1);
        var ejected = PrepareStock(fixture);
        Assert.Equal(fixture.Result.PreparedXaml, ejected.PreparedXaml);
        Assert.Equal(fixture.Result.GeneratedSource, ejected.GeneratedSource);
    }

    [Fact]
    public void Stock_ejection_keeps_nested_designer_markup_in_its_authored_compatibility_scope()
    {
        XNamespace design = "http://schemas.microsoft.com/expression/blend/2008";
        XNamespace compatibility = "http://schemas.openxmlformats.org/markup-compatibility/2006";
        XNamespace presentation = NativeTestSchema.Presentation;
        var fixture = NativeTestSchema.Prepare("""
            <StackPanel xmlns:design="http://schemas.microsoft.com/expression/blend/2008"
                        xmlns:compat="http://schemas.openxmlformats.org/markup-compatibility/2006"
                        compat:Ignorable="design">
              <StackPanel xmlns:design="urn:shadowed-design"
                          xmlns:preview="http://schemas.microsoft.com/expression/blend/2008">
                <TextBlock Text="Runtime" preview:Text="Designer" />
                <preview:TextBlock Text="Design only" />
              </StackPanel>
            </StackPanel>
            """);
        fixture.AssertSuccess(0);
        var normal = XDocument.Parse(fixture.Result.PreparedXaml);
        Assert.Null(Assert.Single(normal.Descendants(presentation + "TextBlock")).Attribute(design + "Text"));
        Assert.Empty(normal.Descendants(design + "TextBlock"));

        var ejected = PrepareStock(fixture);
        (fixture with { Result = ejected }).AssertSuccess(0);
        var stock = XDocument.Parse(ejected.PreparedXaml);
        Assert.Null(stock.Root!.Attribute(compatibility + "Ignorable"));
        var scope = Assert.Single(stock.Root.Elements(presentation + "StackPanel"));
        Assert.Equal("design", (string?)scope.Attribute(compatibility + "Ignorable"));
        Assert.Equal("Designer", (string?)Assert.Single(stock.Descendants(presentation + "TextBlock")).Attribute(design + "Text"));
        Assert.Equal("Design only", (string?)Assert.Single(stock.Descendants(design + "TextBlock")).Attribute("Text"));
    }

    [Fact]
    public void Stock_ejection_makes_implicit_designer_markup_ignorable()
    {
        XNamespace design = "http://schemas.microsoft.com/expression/blend/2008";
        XNamespace compatibility = "http://schemas.openxmlformats.org/markup-compatibility/2006";
        var fixture = NativeTestSchema.Prepare("""
            <StackPanel>
              <TextBlock d:Text="Designer" />
              <d:TextBlock Text="Design only" />
            </StackPanel>
            """, declarations: """xmlns:mc="urn:shadowed-compatibility" """);
        fixture.AssertSuccess(0);

        var ejected = PrepareStock(fixture);
        (fixture with { Result = ejected }).AssertSuccess(0);
        var stock = XDocument.Parse(ejected.PreparedXaml);
        Assert.Equal("urn:shadowed-compatibility", stock.Root!.GetNamespaceOfPrefix("mc")?.NamespaceName);
        var designAlias = (string?)stock.Root.Attribute(compatibility + "Ignorable");
        Assert.NotNull(designAlias);
        Assert.Equal(design, stock.Root.GetNamespaceOfPrefix(designAlias));
        Assert.Equal("Designer", (string?)Assert.Single(stock.Descendants(XName.Get("TextBlock", NativeTestSchema.Presentation)))
            .Attribute(design + "Text"));
        Assert.Equal("Design only", (string?)Assert.Single(stock.Descendants(design + "TextBlock")).Attribute("Text"));
    }

    [Fact]
    public void Stock_ejection_does_not_export_blend_subtrees_that_would_promote_runtime_content()
    {
        XNamespace design = "http://schemas.microsoft.com/expression/blend/2008";
        var fixture = NativeTestSchema.Prepare("""
            <StackPanel>
              <d:DesignWrapper><TextBlock Text="Never in the runtime tree" /></d:DesignWrapper>
              <d:TextBlock Text="Design only" />
            </StackPanel>
            """, declarations: """
             xmlns:d="http://schemas.microsoft.com/expression/blend/2008"
             xmlns:mc="http://schemas.openxmlformats.org/markup-compatibility/2006"
             mc:Ignorable="d" mc:ProcessContent="d:DesignWrapper"
            """);
        fixture.AssertSuccess(0);

        var ejected = PrepareStock(fixture);
        (fixture with { Result = ejected }).AssertSuccess(0);
        var stock = XDocument.Parse(ejected.PreparedXaml);
        Assert.Empty(stock.Descendants(design + "DesignWrapper"));
        Assert.Empty(stock.Descendants(XName.Get("TextBlock", NativeTestSchema.Presentation)));
        Assert.Equal("Design only", (string?)Assert.Single(stock.Descendants(design + "TextBlock")).Attribute("Text"));
    }

    [Fact]
    public void Stock_ejection_checks_the_nearest_ProcessContent_scope_for_the_Blend_namespace()
    {
        XNamespace design = "http://schemas.microsoft.com/expression/blend/2008";
        XNamespace presentation = NativeTestSchema.Presentation;
        var fixture = NativeTestSchema.Prepare("""
            <StackPanel>
              <StackPanel xmlns:d="urn:other-designer" xmlns:preview="http://schemas.microsoft.com/expression/blend/2008"
                          mc:Ignorable="preview" mc:ProcessContent="preview:Promoted">
                <StackPanel mc:Ignorable="d" mc:ProcessContent="d:*">
                  <preview:VisualOnly><TextBlock Text="Design only" /></preview:VisualOnly>
                  <preview:Promoted><TextBlock Text="Would be promoted by the override" /></preview:Promoted>
                </StackPanel>
              </StackPanel>
              <StackPanel mc:Ignorable="other" mc:ProcessContent="other:*">
                <d:VisualOnly><TextBlock Text="Would be promoted by the root rule" /></d:VisualOnly>
              </StackPanel>
            </StackPanel>
            """, declarations: """
             xmlns:d="http://schemas.microsoft.com/expression/blend/2008"
             xmlns:mc="http://schemas.openxmlformats.org/markup-compatibility/2006"
             xmlns:other="urn:other-designer"
             mc:Ignorable="d" mc:ProcessContent="d:*"
            """);
        fixture.AssertSuccess(0);
        Assert.Empty(XDocument.Parse(fixture.Result.PreparedXaml).Descendants(presentation + "TextBlock"));

        var ejected = PrepareStock(fixture);
        (fixture with { Result = ejected }).AssertSuccess(0);
        var stock = XDocument.Parse(ejected.PreparedXaml);
        Assert.Empty(stock.Descendants(design + "Promoted"));
        var preview = Assert.Single(stock.Descendants(design + "VisualOnly"));
        var text = Assert.Single(stock.Descendants(presentation + "TextBlock"));
        Assert.Same(preview, text.Parent);
        Assert.Equal("Design only", (string?)text.Attribute("Text"));
    }

    [Fact]
    public void Stock_ejection_preserves_classless_dictionary_compatibility_content()
    {
        XNamespace design = "http://schemas.microsoft.com/expression/blend/2008";
        var schema = NativeTestSchema.Prepare("<TextBlock />");
        var input = new XamlFileInput("Theme.xaml", "Theme.xaml", "Page", """
            <ResourceDictionary xmlns="http://schemas.microsoft.com/winfx/2006/xaml/presentation"
                                xmlns:x="http://schemas.microsoft.com/winfx/2006/xaml"
                                xmlns:d="http://schemas.microsoft.com/expression/blend/2008"
                                xmlns:mc="http://schemas.openxmlformats.org/markup-compatibility/2006"
                                mc:Ignorable="d" mc:ProcessContent="d:ResourceWrapper">
              <d:ResourceWrapper>
                <TextBlock x:Key="RuntimeResource" Text="Runtime" />
              </d:ResourceWrapper>
            </ResourceDictionary>
            """);
        var token = TestContext.Current.CancellationToken;
        var normal = new WpfNativeBindingCompiler().PrepareResourceDictionary(input, schema.Compilation, schema.Options, token);
        var ejected = new WpfNativeBindingCompiler(useBatchedValidation: true, resourceDocuments: [], referencedResources: [], preferStockBindings: true)
            .PrepareResourceDictionary(input, schema.Compilation, schema.Options, token);
        Assert.True(normal.Success, string.Join(Environment.NewLine, normal.Diagnostics));
        Assert.True(ejected.Success, string.Join(Environment.NewLine, ejected.Diagnostics));
        Assert.Equal(normal.PreparedXaml, ejected.PreparedXaml);
        var wrapper = Assert.Single(XDocument.Parse(ejected.PreparedXaml).Descendants(design + "ResourceWrapper"));
        Assert.Equal("RuntimeResource", (string?)Assert.Single(wrapper.Elements()).Attribute(XName.Get("Key", NativeTestSchema.Xaml)));
    }

    [Fact]
    public void Stock_ejection_does_not_use_design_DataContext_for_compiled_binding()
    {
        var fixture = NativeTestSchema.Prepare("""
            <StackPanel d:DataContext="{d:DesignInstance local:Model}">
              <TextBlock Text="{wx:Bind Name, Mode=OneWay}" />
            </StackPanel>
            """, dataType: null);
        Assert.False(fixture.Result.Success);

        var ejected = PrepareStock(fixture);
        Assert.False(ejected.Success);
        Assert.Equal(fixture.Result.Diagnostics.ToArray(), ejected.Diagnostics.ToArray());
    }

    internal static NativeFixture PrepareDisplayMigration(string body, string? dataType = "local:MigrationModel", string declarations = "") =>
        NativeTestSchema.Prepare(body, dataType, declarations, extraSource: """
            namespace NativePrepareFixture
            {
                public sealed class MigrationModel : System.ComponentModel.INotifyPropertyChanged
                {
                    public string Name => "Name";
                    public ChildModel Child => new();
                    public event System.ComponentModel.PropertyChangedEventHandler? PropertyChanged { add { } remove { } }
                }

                public sealed class MigrationParentModel : System.ComponentModel.INotifyPropertyChanged
                {
                    public string ParentOnly => "Parent";
                    public event System.ComponentModel.PropertyChangedEventHandler? PropertyChanged { add { } remove { } }
                }
            }
            """);

    private const string SealedEjectionModelSource = """
        namespace NativePrepareFixture
        {
            public sealed class SealedEjectionModel : System.ComponentModel.INotifyPropertyChanged
            {
                public event System.ComponentModel.PropertyChangedEventHandler? PropertyChanged;
                public string Name { get; set; } = "";
                public SealedEjectionModel? Child { get; set; }
                public string InitOnly { get; init; } = "";
                public string ReadOnly { get; } = "";
                public string PrivateSetter { get; private set; } = "";
                public int Count { get; set; }
            }
        }
        """;

    [Fact]
    public void Unverified_bindings_report_specific_reasons()
    {
        var fixture = PrepareDisplayMigration("""
            <StackPanel>
              <TextBlock Text="{Binding Tag, RelativeSource={RelativeSource Self}}" />
              <TextBlock Text="{Binding Tag, ElementName=Other}" />
              <TextBlock Text="{Binding Tag, Source={x:Static System.String.Empty}}" />
              <TextBlock Text="{Binding Name, BindsDirectlyToSource=True}" />
              <TextBlock Text="{Binding}" />
              <TextBlock Text="{Binding (Grid.Row)}" />
            </StackPanel>
            """);
        var findings = WpfSemanticBinder.ClassifyMigrationBindings(
            fixture.ParseOriginal(), fixture.Input.Text, fixture.Compilation, TestContext.Current.CancellationToken);

        Assert.All(findings, finding => Assert.Equal(WpfBindingMigrationKind.Unverified, finding.Kind));
        Assert.Equal(new[]
        {
            "The binding uses RelativeSource.",
            "The binding uses ElementName.",
            "The binding uses an explicit Source.",
            "The binding uses BindsDirectlyToSource.",
            "The binding targets the current DataContext directly.",
            "The binding uses an attached-property path."
        }, findings.Select(finding => finding.Message));
    }

    [Theory]
    [InlineData("public View() { DataContext = new InferredModel(); }")]
    [InlineData("private InferredModel? Current => DataContext as InferredModel;")]
    [InlineData("public View() { DataContextChanged += OnChanged; } private void OnChanged(object s, System.Windows.DependencyPropertyChangedEventArgs e) { _ = e.NewValue as InferredModel; }")]
    public void Analyze_infers_root_DataContext_from_code_behind_without_planning_edits(string viewBody)
    {
        var fixture = NativeTestSchema.Prepare("""
            <StackPanel>
              <TextBlock Text="{Binding Title}" ToolTip="{Binding Summary}" />
              <TextBlock Text="{Binding Missing}" />
            </StackPanel>
            """, dataType: null, extraSource: $$"""
            namespace NativePrepareFixture
            {
                public sealed class InferredModel
                {
                    public string Title => "Ok";
                    public string Summary => "Summary";
                }

                public partial class View
                {
                    {{viewBody}}
                }
            }
            """);
        var findings = WpfSemanticBinder.ClassifyMigrationBindings(
            fixture.ParseOriginal(), fixture.Input.Text, fixture.Compilation, TestContext.Current.CancellationToken);

        Assert.Equal(new[] { WpfBindingMigrationKind.Valid, WpfBindingMigrationKind.Valid, WpfBindingMigrationKind.Broken },
            findings.Select(finding => finding.Kind));
        Assert.All(findings, finding =>
        {
            Assert.Empty(finding.Edits);
            Assert.Contains("inferred from code-behind DataContext", finding.Message);
        });
    }

    [Fact]
    public void Analyze_verifies_get_only_paths_on_stock_one_way_display_properties()
    {
        var fixture = PrepareDisplayMigration("""
            <StackPanel>
              <Border Visibility="{Binding Name}" Opacity="{Binding Name}" ToolTip="{Binding Name}"
                      AutomationProperties.Name="{Binding Name}" ToolTipService.ToolTip="{Binding Name}" />
              <Button Content="{Binding Name}" CommandParameter="{Binding Name}" />
            </StackPanel>
            """);
        var findings = WpfSemanticBinder.ClassifyMigrationBindings(
            fixture.ParseOriginal(), fixture.Input.Text, fixture.Compilation, TestContext.Current.CancellationToken);

        Assert.Equal(7, findings.Length);
        Assert.All(findings, finding =>
        {
            Assert.Equal(WpfBindingMigrationKind.Valid, finding.Kind);
            Assert.Empty(finding.Edits);
        });
    }

    [Fact]
    public void Analyze_treats_ContextMenu_children_as_scope_boundary_without_InheritDataContext()
    {
        var fixture = PrepareDisplayMigration("""
            <Button Content="{Binding Name}">
              <Button.ContextMenu>
                <ContextMenu>
                  <MenuItem Header="Action" Command="{Binding ParentCommand}" />
                </ContextMenu>
              </Button.ContextMenu>
            </Button>
            """);
        var findings = WpfSemanticBinder.ClassifyMigrationBindings(
            fixture.ParseOriginal(), fixture.Input.Text, fixture.Compilation, TestContext.Current.CancellationToken);

        Assert.Equal(new[] { WpfBindingMigrationKind.Valid, WpfBindingMigrationKind.Unverified },
            findings.Select(finding => finding.Kind));
        Assert.Equal("The binding has no statically declared source type.", findings[1].Message);
    }

    private static WpfNativeBindingCompilation PrepareStock(NativeFixture fixture) =>
        new WpfNativeBindingCompiler(useBatchedValidation: true, resourceDocuments: [], referencedResources: [], preferStockBindings: true)
            .Prepare(fixture.Input, fixture.Compilation, fixture.Options, TestContext.Current.CancellationToken);


    private static string Apply(string text, IEnumerable<WpfBindingMigrationEdit> edits)
    {
        foreach (var edit in edits.Distinct().OrderByDescending(edit => edit.Start))
        {
            Assert.Equal(edit.OldText, text.Substring(edit.Start, edit.OldText.Length));
            text = text.Remove(edit.Start, edit.OldText.Length).Insert(edit.Start, edit.NewText);
        }
        return text;
    }

    private static void AssertLocations(NativeFixture fixture, IEnumerable<WpfBindingMigrationFinding> findings)
    {
        var source = XDocument.Parse(fixture.Input.Text, LoadOptions.SetLineInfo);
        var authored = source.Descendants().SelectMany(element => element.Attributes())
            .Where(attribute => attribute.Value.StartsWith("{Binding ", System.StringComparison.Ordinal) ||
                (attribute.Parent!.Name.LocalName == "Binding" && attribute.Name.LocalName == "Path"))
            .Select(attribute => ((IXmlLineInfo)attribute).LineNumber)
            .ToArray();
        Assert.Equal(authored.Length, findings.Count());
        foreach (var finding in findings)
        {
            Assert.Equal(fixture.Input.FilePath, finding.FilePath);
            Assert.Contains(finding.Line, authored);
            var attribute = source.Descendants().SelectMany(element => element.Attributes())
                .Single(item => ((IXmlLineInfo)item).LineNumber == finding.Line &&
                    ((IXmlLineInfo)item).LinePosition == finding.Column);
            Assert.Contains(finding.Path, attribute.Value);
        }
    }
}
