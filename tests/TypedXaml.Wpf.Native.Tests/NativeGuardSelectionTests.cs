using System;
using System.IO;
using System.Linq;
using System.Runtime.Loader;
using Microsoft.CodeAnalysis.CSharp;
using Xunit;

namespace TypedXaml.Wpf.Native.Tests;

public sealed class NativeGuardSelectionTests
{
    [Fact]
    public void Known_key_uses_typed_equality_only_for_the_original_row_contract()
    {
        var fixture = NativeTestSchema.Prepare("""
            <DataGrid xmlns:ui="clr-namespace:TypedXaml.Wpf.Controls;assembly=TypedXaml.Wpf.Controls"
                      wx:DataGrid.RowType="local:Loan" ui:Form.GuardSelection="{Binding ElementName=LoanForm}"
                      ui:Form.SelectionKeyPath="Id" />
            """, extraSource: """
                namespace NativePrepareFixture;
                public class Loan { public int Id => 42; }
                public sealed class OtherLoan : Loan { public new int Id => 7; }
                """, reference: NativeTestSchema.ControlReference("TypedXaml.Wpf.Controls", """
                namespace TypedXaml.Wpf.Controls;
                public sealed class Form { public static readonly object SelectionKeyMatcherProperty = new(); }
                """));
        Assert.True(fixture.Result.Success, string.Join(Environment.NewLine, fixture.Result.Diagnostics));
        Assert.Contains("Form.SelectionKeyMatcher=", fixture.Result.PreparedXaml);
        var compilation = fixture.Compilation.AddSyntaxTrees(CSharpSyntaxTree.ParseText(fixture.Result.GeneratedSource));
        using var image = new MemoryStream();
        var emitted = compilation.Emit(image, cancellationToken: TestContext.Current.CancellationToken);
        Assert.True(emitted.Success, string.Join(Environment.NewLine, emitted.Diagnostics));
        image.Position = 0;
        var assembly = AssemblyLoadContext.Default.LoadFromStream(image);
        var owner = assembly.GetTypes().Single(t => t.GetProperty("Match") != null);
        var compare = Assert.IsType<Func<string, object, object, bool?>>(owner.GetProperty("Match")!.GetValue(null));
        var row = assembly.CreateInstance("NativePrepareFixture.Loan")!;
        Assert.True(compare("Id", row, 42));
        Assert.False(compare("Id", row, 7));
        Assert.Null(compare("Other", row, 42));
        Assert.Null(compare("Id", row, "42"));
        Assert.Null(compare("Id", assembly.CreateInstance("NativePrepareFixture.OtherLoan")!, 42));
    }

    [Fact]
    public void Older_controls_still_get_the_literal_key_only()
    {
        var fixture = NativeTestSchema.Prepare("""
            <DataGrid xmlns:ui="clr-namespace:TypedXaml.Wpf.Controls;assembly=TypedXaml.Wpf.Controls"
                      wx:DataGrid.RowType="local:Model" ui:Form.GuardSelection="{Binding ElementName=LoanForm}"
                      ui:Form.SelectionKeyPath="Count" />
            """, reference: NativeTestSchema.ControlReference("TypedXaml.Wpf.Controls",
                "namespace TypedXaml.Wpf.Controls; public sealed class Form {}"));
        fixture.AssertSuccess(0);
        Assert.Contains("Form.SelectionKeyPath=\"Count\"", fixture.Result.PreparedXaml);
    }

    [Theory]
    [InlineData("[System.Obsolete(\"legacy\", true)] public int Id => 42;")]
    [InlineData("public int Id { [System.Obsolete] get => 42; }")]
    [InlineData("public int? Id => 42;")]
    public void Late_bound_keys_do_not_introduce_generated_CSharp_errors(string property)
    {
        var fixture = NativeTestSchema.Prepare("""
            <DataGrid xmlns:ui="clr-namespace:TypedXaml.Wpf.Controls;assembly=TypedXaml.Wpf.Controls"
                      wx:DataGrid.RowType="local:Loan" ui:Form.GuardSelection="{Binding ElementName=LoanForm}"
                      ui:Form.SelectionKeyPath="Id" />
            """, extraSource: $"namespace NativePrepareFixture; public class Loan {{ {property} }}",
            reference: NativeTestSchema.ControlReference("TypedXaml.Wpf.Controls", """
                namespace TypedXaml.Wpf.Controls;
                public sealed class Form { public static readonly object SelectionKeyMatcherProperty = new(); }
                """));
        fixture.AssertSuccess(0);
    }

    [Theory]
    [InlineData("Count")]
    [InlineData("Child.Name")]
    public void Selection_keys_read_scalar_properties_without_running_getters(string key) =>
        Grid($"wx:DataGrid.RowType='local:Model' ui:Form.SelectionKeyPath='{key}'").AssertSuccess(0);

    [Theory]
    [InlineData("Child")]
    [InlineData("Child.Unknown")]
    [InlineData("Child..Name")]
    [InlineData("Name[0]")]
    [InlineData("{Binding Name}")]
    public void Selection_keys_reject_invalid_members_and_non_scalar_values(string key)
    {
        var fixture = Grid($"wx:DataGrid.RowType='local:Model' ui:Form.SelectionKeyPath='{key}'");
        fixture.AssertFailure("TX0218");
        Assert.Contains(fixture.Result.Diagnostics, d => d.Message.Contains("Form.SelectionKeyPath"));
    }

    [Fact]
    public void A_selection_key_requires_an_active_guard()
    {
        foreach (var guard in new[] { "", "ui:Form.GuardSelection='{x:Null}'" })
            NativeTestSchema.Prepare($"""
                <DataGrid xmlns:ui="clr-namespace:TypedXaml.Wpf.Controls;assembly=TypedXaml.Wpf.Controls" {guard}>
                    <ui:Form.SelectionKeyPath>Id</ui:Form.SelectionKeyPath>
                </DataGrid>
                """).AssertFailure("TX0218");
    }

    [Theory]
    [InlineData("IsReadOnly='False'")]
    [InlineData("SelectionMode='Extended'")]
    [InlineData("SelectionUnit='Cell'")]
    [InlineData("IsSynchronizedWithCurrentItem='True'")]
    [InlineData("SelectedItem='{Binding Selected, Mode=TwoWay}'")]
    [InlineData("SelectedItem='{Binding Selected, Mode=OneWay, UpdateSourceTrigger=Explicit}'")]
    [InlineData("SelectedItem='{Binding Selected, Mode=TwoWay, UpdateSourceTrigger=PropertyChanged}'")]
    [InlineData("SelectedItem='{wpf:Binding Selected, Mode=TwoWay}'")]
    [InlineData("SelectedItem='{wx:Bind Name}'")]
    public void Guard_reports_explicit_options_that_would_bypass_protection(string option)
    {
        var fixture = Grid(option);
        fixture.AssertFailure("TX0218");
        Assert.Contains(fixture.Result.Diagnostics, d => d.Message.Contains("Form.GuardSelection") &&
            d.Message.Contains(option.Split('=')[0]));
    }

    [Theory]
    [InlineData("SelectedItem='{Binding Selected, UpdateSourceTrigger=Explicit, Mode=TwoWay}'")]
    [InlineData("SelectedItem='{wpf:Binding Selected, Mode=TwoWay, UpdateSourceTrigger=Explicit}'")]
    [InlineData("SelectedItem='{StaticResource SelectionBinding}'")]
    [InlineData("IsReadOnly='{Binding ReadOnly}' SelectionUnit='FullRow'")]
    [InlineData("Style='{StaticResource GuardedGrid}'")]
    public void Guard_preserves_runtime_configuration(string option) => Grid(option).AssertSuccess(0);

    [Theory]
    [InlineData("DataGrid.IsReadOnly", "False")]
    [InlineData("wpf:DataGrid.SelectionMode", "Extended")]
    [InlineData("DataGrid.SelectionUnit", "Cell")]
    [InlineData("wpf:Selector.IsSynchronizedWithCurrentItem", "True")]
    public void Guard_checks_owner_qualified_literals_in_attributes_and_elements(string option, string value)
    {
        var attribute = $"{option}='{value}'";
        var element = $"<{option}> {value} </{option}>";
        Grid(attribute).AssertFailure("TX0218");
        Grid("", content: element).AssertFailure("TX0218");
        NativeTestSchema.Prepare($"<DataGrid xmlns:wpf='{NativeTestSchema.Presentation}'>{element}</DataGrid>").AssertSuccess(0);
    }

    [Fact]
    public void Guard_accepts_matching_literals_runtime_bindings_and_unrelated_attached_properties() =>
        NativeTestSchema.Prepare("""
            <DataGrid xmlns:ui="clr-namespace:TypedXaml.Wpf.Controls;assembly=TypedXaml.Wpf.Controls"
                      ui:Form.GuardSelection="{Binding ElementName=LoanForm}">
              <DataGrid.SelectionMode> Single </DataGrid.SelectionMode>
              <DataGrid.IsReadOnly><Binding Path="ReadOnly" /></DataGrid.IsReadOnly>
              <local:Options.SelectionMode>Extended</local:Options.SelectionMode>
            </DataGrid>
            """, extraSource: """
            namespace NativePrepareFixture;
            public static class Options
            {
                public static void SetSelectionMode(System.Windows.DependencyObject target, string value) { }
                public static string GetSelectionMode(System.Windows.DependencyObject target) => "";
            }
            """).AssertSuccess(0);

    [Fact]
    public void Other_attached_properties_keep_their_own_contract() =>
        Grid("SelectionMode='Extended'", "clr-namespace:Other").AssertSuccess(0);

    [Theory]
    [InlineData("Bind", false)]
    [InlineData("wx:Bind", true)]
    public void Typed_explicit_selection_keeps_an_updatable_WPF_binding(string extension, bool direct)
    {
        var fixture = NativeTestSchema.Prepare($$"""
            <DataGrid xmlns:ui="clr-namespace:TypedXaml.Wpf.Controls;assembly=TypedXaml.Wpf.Controls"
                      IsReadOnly="True" SelectionMode="Single" IsSynchronizedWithCurrentItem="False"
                      ItemsSource="{wx:Bind Items}" SelectedItem="{{{extension}} Selection, Mode=TwoWay, UpdateSourceTrigger=Explicit}"
                      ui:Form.GuardSelection="{Binding ElementName=LoanForm}"/>
            """, dataType: "local:SelectionModel", extraSource: """
            namespace NativePrepareFixture;
            public sealed class SelectionModel : Model
            {
                public ChildModel[] Items { get; } = [];
                public ChildModel? Selection { get; set; }
            }
            """, implicitExtensions: true, directBindings: direct);
        Assert.True(fixture.Result.Success, string.Join("\n", fixture.Result.Diagnostics));
        Assert.Contains("UpdateSourceTrigger.Explicit", fixture.Result.GeneratedSource);
        Assert.Contains("BindingMode.TwoWay", fixture.Result.GeneratedSource);
    }

    [Fact]
    public void A_property_element_guard_protects_a_stock_selection_binding() =>
        NativeTestSchema.Prepare("""
            <DataGrid xmlns:ui="clr-namespace:TypedXaml.Wpf.Controls;assembly=TypedXaml.Wpf.Controls" SelectedItem="{Binding Selected}">
              <ui:Form.GuardSelection><Binding ElementName="LoanForm" /></ui:Form.GuardSelection>
            </DataGrid>
            """).AssertFailure("TX0218");

    [Fact]
    public void A_cleared_guard_leaves_an_ordinary_selection_binding_alone() =>
        NativeTestSchema.Prepare("""
            <DataGrid xmlns:ui="clr-namespace:TypedXaml.Wpf.Controls;assembly=TypedXaml.Wpf.Controls"
                      SelectedItem="{Binding Selected}" ui:Form.GuardSelection="{x:Null}" />
            """).AssertSuccess(0);

    [Fact]
    public void A_custom_extension_named_Binding_is_not_an_ordinary_selection_binding() =>
        NativeTestSchema.Prepare("""
            <DataGrid xmlns:ui="clr-namespace:TypedXaml.Wpf.Controls;assembly=TypedXaml.Wpf.Controls"
                      SelectedItem="{local:Binding}" ui:Form.GuardSelection="{Binding ElementName=LoanForm}" />
            """, extraSource: """
            namespace NativePrepareFixture;
            public sealed class BindingExtension : System.Windows.Markup.MarkupExtension
            {
                public override object ProvideValue(System.IServiceProvider provider) => new System.Windows.Data.Binding("Selected")
                    { Mode = System.Windows.Data.BindingMode.TwoWay, UpdateSourceTrigger = System.Windows.Data.UpdateSourceTrigger.Explicit };
            }
            """).AssertSuccess(0);

    [Theory]
    [InlineData("<Binding Path='Selected' Mode='TwoWay'/>")]
    [InlineData("<wpf:Binding Path='Selected' Mode='OneWay' UpdateSourceTrigger='Explicit'/>")]
    [InlineData("<Binding Path='Selected' Mode='TwoWay'><Binding.UpdateSourceTrigger>PropertyChanged</Binding.UpdateSourceTrigger></Binding>")]
    [InlineData("<MultiBinding><Binding Path='Selected'/></MultiBinding>")]
    [InlineData("<PriorityBinding><Binding Path='Selected'/></PriorityBinding>")]
    public void Guard_rejects_object_bindings_that_would_bypass_protection(string binding)
    {
        var fixture = Grid("", content: $"<DataGrid.SelectedItem>{binding}</DataGrid.SelectedItem>");
        fixture.AssertFailure("TX0218");
        Assert.Contains(fixture.Result.Diagnostics, d => d.Message.Contains("Form.GuardSelection") && d.Message.Contains("SelectedItem"));
    }

    [Theory]
    [InlineData("<Binding Path='Selected' Mode='TwoWay' UpdateSourceTrigger='Explicit'/>")]
    [InlineData("<wpf:Binding Path='Selected' Mode='TwoWay'><Binding.UpdateSourceTrigger>Explicit</Binding.UpdateSourceTrigger></wpf:Binding>")]
    public void Guard_preserves_explicit_stock_object_bindings(string binding) =>
        Grid("", content: $"<DataGrid.SelectedItem>{binding}</DataGrid.SelectedItem>").AssertSuccess(0);

    private static NativeFixture Grid(string option,
        string ns = "clr-namespace:TypedXaml.Wpf.Controls;assembly=TypedXaml.Wpf.Controls", string content = "") =>
        NativeTestSchema.Prepare($"<DataGrid xmlns:ui='{ns}' xmlns:wpf='{NativeTestSchema.Presentation}' {option} " +
            $"ui:Form.GuardSelection='{{Binding ElementName=LoanForm}}'>{content}</DataGrid>");
}
