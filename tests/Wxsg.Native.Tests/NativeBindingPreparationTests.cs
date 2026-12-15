using System;
using System.Linq;
using System.Xml.Linq;
using XamlToCSharpGenerator.Core.Models;
using XamlToCSharpGenerator.WPF.Binding;
using XamlToCSharpGenerator.WPF.Native;
using Xunit;

namespace Wxsg.Native.Tests;

public class NativeBindingPreparationTests
{
    private static readonly XNamespace Presentation = NativeTestSchema.Presentation;
    private static readonly XNamespace Xaml = NativeTestSchema.Xaml;
    private static readonly XNamespace TypedXaml = "urn:typed-xaml";

    [Theory]
    [InlineData("{!Flag}")]
    [InlineData("{= !Flag}")]
    [InlineData("{wx:Expression '!Flag'}")]
    public void InlineExpression_BecomesAStandardXamlFactoryWithoutConstructingAView(string value)
    {
        var fixture = NativeTestSchema.Prepare("<Button x:Name=\"Target\" IsEnabled=\"" + value + "\" />");
        fixture.AssertSuccess(1);
        var xml = XDocument.Parse(fixture.Result.PreparedXaml);
        var replacement = (string?)xml.Descendants(Presentation + "Button").Single().Attribute("IsEnabled");
        Assert.NotEqual(value, replacement);
        Assert.StartsWith("{", replacement, StringComparison.Ordinal);
        Assert.Empty(xml.Root!.DescendantsAndSelf().Attributes(Xaml + "DataType"));
        Assert.Equal("NativePrepareFixture.View", (string?)xml.Root.Attribute(Xaml + "Class"));
    }

    [Theory]
    [InlineData("Name")]
    [InlineData("Child.Name")]
    public void CompiledPath_EmitsACompilableFactoryAndConsumesOnlyTheCompilerAnnotation(string path)
    {
        var marker = "{wx:Bind " + path + "}";
        var fixture = NativeTestSchema.Prepare("<TextBlock Text=\"" + marker + "\" />");
        fixture.AssertSuccess(1);
        Assert.DoesNotContain("wx:Bind", fixture.Result.PreparedXaml, StringComparison.Ordinal);
        Assert.Contains("PropertyPath", fixture.Result.GeneratedSource, StringComparison.Ordinal);
        Assert.NotEmpty(fixture.Result.HintName);
    }

    private const string SupplierColumnModel = """
        namespace NativePrepareFixture
        {
            public sealed class SupplierRow : Model
            {
                public int? SupplierId { get; set; }
                public ChildModel? Supplier { get; set; }
                public string PickupRoute { get; set; } = "";
            }
            public sealed class DerivedCombo : System.Windows.Controls.DataGridComboBoxColumn { }
            public sealed class HiddenCombo : System.Windows.Controls.DataGridComboBoxColumn
            {
                public new System.Windows.Data.BindingBase? SelectedValueBinding { get; set; }
                public new System.Windows.Data.BindingBase? SelectedItemBinding { get; set; }
                public new System.Windows.Data.BindingBase? TextBinding { get; set; }
            }
        }
        """;

    [Theory]
    [InlineData("DataGridComboBoxColumn", "", "", "SupplierId")]
    [InlineData("DataGridComboBoxColumn", "SelectedItemBinding='{x:Null}'", "", "SupplierId")]
    [InlineData("DataGridComboBoxColumn", "", "<DataGridComboBoxColumn.SelectedItemBinding><x:Null /></DataGridComboBoxColumn.SelectedItemBinding>", "SupplierId")]
    [InlineData("DataGridComboBoxColumn", "SelectedItemBinding='{Binding Child}'", "", null)]
    [InlineData("DataGridComboBoxColumn", "", "<DataGridComboBoxColumn.SelectedItemBinding><Binding Path='Child' /></DataGridComboBoxColumn.SelectedItemBinding>", null)]
    [InlineData("DataGridComboBoxColumn", "SortMemberPath='Name'", "", "Name")]
    [InlineData("local:DerivedCombo", "", "", null)]
    public void ComboColumnSelectedValue_CompilesWritableRowPathAndRespectsNativeSortPrecedence(
        string column, string attributes, string values, string? sortPath)
    {
        var body = $"<DataGrid wx:RowType='local:SupplierRow'><DataGrid.Columns><{column} {attributes}" +
            $" SelectedValueBinding='{{wx:Bind SupplierId, Mode=TwoWay}}'>{values}</{column}></DataGrid.Columns></DataGrid>";
        var fixture = NativeTestSchema.Prepare(body, dataType: "local:ChildModel", extraSource: SupplierColumnModel);
        fixture.AssertSuccess(1);
        var prepared = XDocument.Parse(fixture.Result.PreparedXaml).Descendants()
            .Single(element => element.Attribute("SelectedValueBinding") is not null);
        Assert.Equal(sortPath, (string?)prepared.Attribute("SortMemberPath"));
        Assert.Contains("BindingMode.TwoWay", fixture.Result.GeneratedSource, StringComparison.Ordinal);
        Assert.Contains("__WXSG_WritableProperty", fixture.Result.GeneratedSource, StringComparison.Ordinal);
    }

    [Theory]
    [InlineData("DataGridComboBoxColumn", "", "", "Supplier", 1)]
    [InlineData("DataGridComboBoxColumn", "SelectedValueBinding='{Binding SupplierId}'", "", "Supplier", 1)]
    [InlineData("DataGridComboBoxColumn", "SelectedValueBinding='{wx:Bind SupplierId, Mode=TwoWay}'", "", "Supplier", 2)]
    [InlineData("DataGridComboBoxColumn", "", "SelectedValueBinding='{wx:Bind SupplierId, Mode=TwoWay}'", "Supplier", 2)]
    [InlineData("DataGridComboBoxColumn", "SortMemberPath='Supplier.Name'", "", "Supplier.Name", 1)]
    [InlineData("local:DerivedCombo", "", "", null, 1)]
    public void ComboColumnSelectedItem_CompilesWritableRowPathAndTakesNativeSortPrecedence(
        string column, string before, string after, string? sortPath, int bindingCount)
    {
        var body = $"<DataGrid wx:RowType='local:SupplierRow'><DataGrid.Columns><{column} {before}" +
            $" SelectedItemBinding='{{wx:Bind Supplier, Mode=TwoWay}}' {after}/></DataGrid.Columns></DataGrid>";
        var fixture = NativeTestSchema.Prepare(body, dataType: "local:ChildModel", extraSource: SupplierColumnModel);
        fixture.AssertSuccess(bindingCount);
        var prepared = XDocument.Parse(fixture.Result.PreparedXaml).Descendants()
            .Single(element => element.Attribute("SelectedItemBinding") is not null);
        Assert.Equal(sortPath, (string?)prepared.Attribute("SortMemberPath"));
        Assert.Contains("BindingMode.TwoWay", fixture.Result.GeneratedSource, StringComparison.Ordinal);
        Assert.Contains("__WXSG_WritableProperty", fixture.Result.GeneratedSource, StringComparison.Ordinal);
    }

    [Theory]
    [InlineData("DataGridComboBoxColumn", "", "", "PickupRoute", 1)]
    [InlineData("DataGridComboBoxColumn", "SelectedItemBinding='{Binding Supplier}'", "", null, 1)]
    [InlineData("DataGridComboBoxColumn", "SelectedValueBinding='{Binding SupplierId}'", "", null, 1)]
    [InlineData("DataGridComboBoxColumn", "SelectedValueBinding='{wx:Bind SupplierId, Mode=TwoWay}'", "", "SupplierId", 2)]
    [InlineData("DataGridComboBoxColumn", "", "SelectedValueBinding='{wx:Bind SupplierId, Mode=TwoWay}'", "SupplierId", 2)]
    [InlineData("DataGridComboBoxColumn", "SelectedItemBinding='{wx:Bind Supplier, Mode=TwoWay}'", "SelectedValueBinding='{wx:Bind SupplierId, Mode=TwoWay}'", "Supplier", 3)]
    [InlineData("DataGridComboBoxColumn", "SelectedItemBinding='{x:Null}' SelectedValueBinding='{x:Null}'", "", "PickupRoute", 1)]
    [InlineData("DataGridComboBoxColumn", "SortMemberPath='Name'", "", "Name", 1)]
    [InlineData("local:DerivedCombo", "", "", null, 1)]
    public void ComboColumnText_CompilesWritableTextAndRespectsNativeSortPrecedence(
        string column, string before, string after, string? sortPath, int bindingCount)
    {
        var body = $"<DataGrid wx:RowType='local:SupplierRow'><DataGrid.Columns><{column} {before}" +
            $" TextBinding='{{wx:Bind PickupRoute, Mode=TwoWay}}' {after}/></DataGrid.Columns></DataGrid>";
        var fixture = NativeTestSchema.Prepare(body, dataType: "local:ChildModel", extraSource: SupplierColumnModel);
        fixture.AssertSuccess(bindingCount);
        var prepared = XDocument.Parse(fixture.Result.PreparedXaml).Descendants()
            .Single(element => element.Attribute("TextBinding") is not null);
        Assert.Equal(sortPath, (string?)prepared.Attribute("SortMemberPath"));
        Assert.Contains("BindingMode.TwoWay", fixture.Result.GeneratedSource, StringComparison.Ordinal);
        Assert.Contains("__WXSG_WritableProperty", fixture.Result.GeneratedSource, StringComparison.Ordinal);
    }

    [Theory]
    [InlineData("<DataGridComboBoxColumn SelectedValueBinding='{wx:Bind Name, Mode=TwoWay}' />")]
    [InlineData("<DataGridComboBoxColumn SelectedItemBinding='{wx:Bind Child, Mode=TwoWay}' />")]
    [InlineData("<local:HiddenCombo SelectedItemBinding='{wx:Bind Supplier, Mode=TwoWay}' />")]
    [InlineData("<local:HiddenCombo SelectedValueBinding='{wx:Bind SupplierId, Mode=TwoWay}' />")]
    [InlineData("<DataGridComboBoxColumn TextBinding='{wx:Bind Name, Mode=TwoWay}' />")]
    [InlineData("<local:HiddenCombo TextBinding='{wx:Bind PickupRoute, Mode=TwoWay}' />")]
    public void ComboColumn_RejectsReadOnlySourcesAndNoncanonicalSinks(string column)
        => NativeTestSchema.Prepare("<DataGrid wx:RowType='local:SupplierRow'><DataGrid.Columns>" +
            column + "</DataGrid.Columns></DataGrid>", extraSource: SupplierColumnModel).AssertFailure("TX0215");

    [Theory]
    [InlineData("MultiBinding", false)]
    [InlineData("PriorityBinding", true)]
    public void TextColumnCollection_UsesTheRowContractAndPreservesAuthoredSorting(string binding, bool localType)
    {
        var columnType = localType ? " x:DataType='local:ParentModel' SortMemberPath='ParentOnly'" : "";
        var children = localType ? "<PriorityBinding.Bindings><wx:Bind Path='ParentOnly' /></PriorityBinding.Bindings>" :
            "<wx:Bind Path='Child.Name' /><Binding Path='Count' />";
        var fixture = NativeTestSchema.Prepare($$"""
            <DataGrid wx:RowType="local:Model">
              <DataGrid.Columns>
                <DataGridTextColumn{{columnType}}>
                  <DataGridTextColumn.Binding>
                    <{{binding}}>{{children}}</{{binding}}>
                  </DataGridTextColumn.Binding>
                </DataGridTextColumn>
              </DataGrid.Columns>
            </DataGrid>
            """, dataType: "local:ChildModel");
        fixture.AssertSuccess(1);

        var column = XDocument.Parse(fixture.Result.PreparedXaml).Descendants(Presentation + "DataGridTextColumn").Single();
        Assert.Equal(localType ? "ParentOnly" : null, (string?)column.Attribute("SortMemberPath"));
        Assert.NotNull(column.Descendants(Presentation + binding).Single().Descendants().Single(element => element.Attribute("Id") is not null));
    }

    [Theory]
    [InlineData("<DataGrid><DataGrid.Columns><DataGridTextColumn><DataGridTextColumn.Binding><PriorityBinding><wx:Bind Path='Name' /></PriorityBinding></DataGridTextColumn.Binding></DataGridTextColumn></DataGrid.Columns></DataGrid>")]
    [InlineData("<DataGrid wx:RowType='local:WritableRow'><DataGrid.Columns><DataGridTextColumn><DataGridTextColumn.ClipboardContentBinding><PriorityBinding><wx:Bind Path='Quantity' /></PriorityBinding></DataGridTextColumn.ClipboardContentBinding></DataGridTextColumn></DataGrid.Columns></DataGrid>")]
    [InlineData("<DataGrid wx:RowType='local:WritableRow'><DataGrid.Columns><DataGridTextColumn><DataGridTextColumn.Binding><PriorityBinding><PriorityBinding.FallbackValue><MultiBinding><wx:Bind Path='Quantity' /></MultiBinding></PriorityBinding.FallbackValue></PriorityBinding></DataGridTextColumn.Binding></DataGridTextColumn></DataGrid.Columns></DataGrid>")]
    [InlineData("<DataGrid wx:RowType='local:WritableRow'><DataGrid.Columns><DataGridTextColumn><DataGridTextColumn.Binding><MultiBinding><PriorityBinding><wx:Bind Path='Quantity' /></PriorityBinding></MultiBinding></DataGridTextColumn.Binding></DataGridTextColumn></DataGrid.Columns></DataGrid>")]
    public void TextColumnCollection_RequiresTheDirectTypedColumnBinding(string body)
        => NativeTestSchema.Prepare(body, extraSource: WritableTextColumnRow).AssertFailure("TX0215");

    [Theory]
    [InlineData("MultiBinding", "TwoWay", false)]
    [InlineData("MultiBinding", "Default", false)]
    [InlineData("PriorityBinding", "TwoWay", true)]
    [InlineData("PriorityBinding", "Default", true)]
    [InlineData("PriorityBinding", "OneWayToSource", true)]
    public void TextColumnCollection_EmitsWritersForTheColumnRowType(string binding, string mode, bool localType)
    {
        var gridType = localType ? "local:Model" : "local:WritableRow";
        var columnType = localType ? " x:DataType='local:WritableRow'" : "";
        var child = $"<wx:Bind Path='Quantity' Mode='{mode}' />";
        var bindings = localType ? $"<{binding}.Bindings>{child}</{binding}.Bindings>" : child;
        var fixture = NativeTestSchema.Prepare($$"""
            <DataGrid wx:RowType="{{gridType}}">
              <DataGrid.Columns>
                <DataGridTextColumn{{columnType}}>
                  <DataGridTextColumn.Binding>
                    <{{binding}}>{{bindings}}</{{binding}}>
                  </DataGridTextColumn.Binding>
                </DataGridTextColumn>
              </DataGrid.Columns>
            </DataGrid>
            """, dataType: "local:ParentModel", extraSource: WritableTextColumnRow);

        fixture.AssertSuccess(1);
        Assert.Contains("BindingMode." + mode, fixture.Result.GeneratedSource, StringComparison.Ordinal);
        Assert.Contains("(__source, __value) => __source.@Quantity = __value",
            fixture.Result.GeneratedSource, StringComparison.Ordinal);
        var column = XDocument.Parse(fixture.Result.PreparedXaml).Descendants(Presentation + "DataGridTextColumn").Single();
        Assert.Null(column.Attribute("SortMemberPath"));
    }

    private const string WritableTextColumnRow = """
        namespace NativePrepareFixture
        {
            public sealed class WritableRow : Model { public int Quantity { get; set; } }
        }
        """;

    [Theory]
    [InlineData("True", "true")]
    [InlineData("False", "false")]
    public void IsAsync_InitializesBothDirectAndCollectionBindings(string option, string expected)
    {
        var fixture = NativeTestSchema.Prepare($$"""
            <StackPanel>
              <TextBlock Text="{wx:Bind Name, IsAsync={{option}}}" />
              <TextBlock>
                <TextBlock.Text>
                  <PriorityBinding>
                    <wx:Bind Path="Child.Name" IsAsync="{{option}}" />
                    <Binding Path="Name" />
                  </PriorityBinding>
                </TextBlock.Text>
              </TextBlock>
            </StackPanel>
            """);
        fixture.AssertSuccess(2);

        var collection = XDocument.Parse(fixture.Result.PreparedXaml).Descendants(Presentation + "PriorityBinding").Single();
        var compiled = collection.Elements().First();
        Assert.NotNull(compiled.Attribute("Id"));
        Assert.Null(compiled.Attribute("IsAsync"));
        Assert.Equal(2, fixture.Result.GeneratedSource.Split(".IsAsync = " + expected + ";",
            StringSplitOptions.None).Length - 1);
    }

    [Theory]
    [InlineData("<TextBlock Text='{wx:Bind Name, IsAsync=maybe}' />")]
    [InlineData("<PriorityBinding><wx:Bind Path='Name' IsAsync='maybe' /></PriorityBinding>")]
    [InlineData("<PriorityBinding><wx:Bind Path='Name' wx:IsAsync='True' /></PriorityBinding>")]
    public void IsAsync_RejectsInvalidValuesAndQualifiedChildAttributes(string body)
        => NativeTestSchema.Prepare(body).AssertFailure("TX0215");

    [Theory]
    [InlineData("MultiBinding", false)]
    [InlineData("MultiBinding", true)]
    [InlineData("PriorityBinding", false)]
    [InlineData("PriorityBinding", true)]
    public void BindingCollection_CompilesOnlyTheMarkedChildrenAndPreservesOrder(string binding, bool explicitCollection)
    {
        const string children = """
            <wx:Bind Path="Child.Name" />
            <Binding Path="Count" />
            <wx:Bind Path="Flag" Mode="OneTime" />
            """;
        var options = binding == "MultiBinding" ? "StringFormat='{}{0} {1} {2}'" : "FallbackValue='Unavailable'";
        var fixture = NativeTestSchema.Prepare($"<TextBlock><TextBlock.Text><{binding} {options}>" +
            (explicitCollection ? $"<{binding}.Bindings>{children}</{binding}.Bindings>" : children) +
            $"</{binding}></TextBlock.Text></TextBlock>");
        fixture.AssertSuccess(2);

        var parent = XDocument.Parse(fixture.Result.PreparedXaml).Descendants(Presentation + binding).Single();
        var collection = explicitCollection ? parent.Element(Presentation + (binding + ".Bindings"))! : parent;
        Assert.Collection(collection.Elements(),
            compiled =>
            {
                Assert.Equal("0", (string?)compiled.Attribute("Id"));
                Assert.Null(compiled.Attribute("Path"));
            },
            native =>
            {
                Assert.Equal(Presentation + "Binding", native.Name);
                Assert.Equal("Count", (string?)native.Attribute("Path"));
            },
            compiled =>
            {
                Assert.Equal("1", (string?)compiled.Attribute("Id"));
                Assert.Null(compiled.Attribute("Mode"));
            });
        Assert.Contains("BindingMode.OneTime", fixture.Result.GeneratedSource, StringComparison.Ordinal);
        Assert.Contains("PropertyPath", fixture.Result.GeneratedSource, StringComparison.Ordinal);
    }

    [Theory]
    [InlineData("<TextBlock><TextBlock.Text><wx:Bind Path='Name' /></TextBlock.Text></TextBlock>")]
    [InlineData("<PriorityBinding><PriorityBinding.FallbackValue><wx:Bind Path='Name' /></PriorityBinding.FallbackValue></PriorityBinding>")]
    [InlineData("<PriorityBinding><MultiBinding.Bindings><wx:Bind Path='Name' /></MultiBinding.Bindings></PriorityBinding>")]
    [InlineData("<local:PriorityBinding><wx:Bind Path='Name' /></local:PriorityBinding>")]
    [InlineData("<MultiBinding><MultiBinding.Converter><wx:Bind Path='Name' /></MultiBinding.Converter></MultiBinding>")]
    [InlineData("<MultiBinding><wx:Bind Path='Name' Mode='TwoWay' /></MultiBinding>")]
    [InlineData("<MultiBinding><wx:Bind Path='Name, Mode=TwoWay' /></MultiBinding>")]
    [InlineData("<MultiBinding><wx:Bind Path='Name' Source='{StaticResource Model}' /></MultiBinding>")]
    [InlineData("<MultiBinding><wx:Bind Path='Name' x:DataType='local:ChildModel' /></MultiBinding>")]
    [InlineData("<MultiBinding><wx:Bind Path='Name'><x:Arguments /></wx:Bind></MultiBinding>")]
    [InlineData("<MultiBinding><wx:Bind><wx:Bind.Path>Name</wx:Bind.Path></wx:Bind></MultiBinding>")]
    public void BindingCollection_RejectsUnsupportedPlacementsAndChildContracts(string body)
    {
        NativeTestSchema.Prepare(body, extraSource: """
            namespace NativePrepareFixture
            {
                public sealed class PriorityBinding : System.Windows.Data.PriorityBinding { }
            }
            """).AssertFailure("TX0215");
    }

    [Fact]
    public void NonSharedFreezableResource_UsesItsOwnConsumerTypeAndPreservesNativeSharing()
    {
        var fixture = NativeTestSchema.Prepare("""
            <UserControl.Resources>
              <SolidColorBrush x:Key="Accent" x:Shared="False" x:DataType="local:Model" Color="{wx:Bind Child.Name}" />
            </UserControl.Resources>
            <Border Background="{StaticResource Accent}" />
            """, dataType: "local:ChildModel");
        fixture.AssertSuccess(1);
        var brush = XDocument.Parse(fixture.Result.PreparedXaml).Descendants(Presentation + "SolidColorBrush").Single();
        Assert.Equal("False", (string?)brush.Attribute(Xaml + "Shared"));
        Assert.Equal("Accent", (string?)brush.Attribute(Xaml + "Key"));
        Assert.Null(brush.Attribute(Xaml + "DataType"));
        Assert.DoesNotContain("wx:Bind", brush.Attribute("Color")!.Value, StringComparison.Ordinal);
        Assert.Contains("PropertyPath", fixture.Result.GeneratedSource, StringComparison.Ordinal);
    }

    [Theory]
    [InlineData("<SolidColorBrush x:Key='Accent' x:Shared='False' Color='{wx:Bind Name}' />")]
    [InlineData("<SolidColorBrush x:Key='Accent' x:DataType='local:Model' Color='{wx:Bind Name}' />")]
    [InlineData("<SolidColorBrush x:Key='Accent' x:Shared='True' x:DataType='local:Model' Color='{wx:Bind Name}' />")]
    [InlineData("<TextBlock x:Key='Accent' x:Shared='False' x:DataType='local:Model' Text='{wx:Bind Name}' />")]
    [InlineData("<SolidColorBrush x:Key='Accent' x:Shared='False' x:DataType='local:Model' Color='{wx:Bind Name, Mode=TwoWay}' />")]
    [InlineData("<LinearGradientBrush x:Key='Accent' x:Shared='False' x:DataType='local:Model'><GradientStop Color='{wx:Bind Name}' /></LinearGradientBrush>")]
    [InlineData("<SolidColorBrush x:Key='Accent' x:Shared='False' x:DataType='local:Model' Color='{Binding Name, FallbackValue={wx:Bind Name}}' />")]
    public void NonSharedFreezableResource_LeavesOtherDeferredBindingsOutsideTheScope(string resource)
    {
        var fixture = NativeTestSchema.Prepare("<UserControl.Resources>" + resource + "</UserControl.Resources>");
        fixture.AssertFailure("TX0215");
    }

    [Fact]
    public void ExplicitElementResourceDictionary_UsesOwnConsumerTypeAndPreservesMergedSources()
    {
        var fixture = NativeTestSchema.Prepare("""
            <UserControl.Resources>
              <ResourceDictionary>
                <ResourceDictionary.MergedDictionaries>
                  <ResourceDictionary Source="SharedTheme.xaml" />
                </ResourceDictionary.MergedDictionaries>
                <SolidColorBrush x:Key="Status" x:Shared="False" x:DataType="local:Model" Color="{wx:Bind Child.Name}" />
              </ResourceDictionary>
            </UserControl.Resources>
            <Border Background="{StaticResource Status}" />
            """, dataType: "local:ChildModel");
        fixture.AssertSuccess(1);
        var root = XDocument.Parse(fixture.Result.PreparedXaml).Root!;
        var dictionary = root.Element(Presentation + "UserControl.Resources")!.Element(Presentation + "ResourceDictionary")!;
        Assert.Equal("SharedTheme.xaml", (string?)dictionary.Element(Presentation + "ResourceDictionary.MergedDictionaries")!
            .Element(Presentation + "ResourceDictionary")!.Attribute("Source"));
        var brush = dictionary.Element(Presentation + "SolidColorBrush")!;
        Assert.Equal("False", (string?)brush.Attribute(Xaml + "Shared"));
        Assert.Equal("Status", (string?)brush.Attribute(Xaml + "Key"));
        Assert.Null(brush.Attribute(Xaml + "DataType"));
    }

    [Theory]
    [InlineData("""
        <UserControl.Resources>
          <ResourceDictionary x:Key="Nested">
            <SolidColorBrush x:Key="Status" x:Shared="False" x:DataType="local:Model" Color="{wx:Bind Name}" />
          </ResourceDictionary>
        </UserControl.Resources>
        """)]
    [InlineData("""
        <UserControl.Resources>
          <ResourceDictionary>
            <ResourceDictionary.MergedDictionaries>
              <ResourceDictionary>
                <SolidColorBrush x:Key="Status" x:Shared="False" x:DataType="local:Model" Color="{wx:Bind Name}" />
              </ResourceDictionary>
            </ResourceDictionary.MergedDictionaries>
          </ResourceDictionary>
        </UserControl.Resources>
        """)]
    public void ExplicitElementResourceDictionary_DoesNotOpenNestedDictionaries(string body)
    {
        NativeTestSchema.Prepare(body).AssertFailure("TX0215");
    }

    [Theory]
    [InlineData(false, "")]
    [InlineData(true, "x:Shared='True'")]
    public void CollectionViewSourceResource_UsesAnExplicitOwnerTypeForSourceAndLiveRequests(bool wrapped, string sharing)
    {
        var declaration = $$"""
            <CollectionViewSource x:Key="SortedDrafts" {{sharing}} x:DataType="local:DraftListModel" Source="{wx:Bind Rows}"
                                  IsLiveSortingRequested="{wx:Bind Flag}"
                                  CollectionViewSource.IsLiveGroupingRequested="{wx:Bind Flag}"
                                  IsLiveFilteringRequested="{wx:Bind Flag, Mode=OneTime}">
              <CollectionViewSource.GroupDescriptions>
                <PropertyGroupDescription PropertyName="Length" />
              </CollectionViewSource.GroupDescriptions>
            </CollectionViewSource>
            """;
        if (wrapped) declaration = "<ResourceDictionary>" + declaration + "</ResourceDictionary>";
        var fixture = NativeTestSchema.Prepare(
            "<UserControl.Resources>" + declaration + "</UserControl.Resources>",
            dataType: "local:ChildModel",
            extraSource: """
                namespace NativePrepareFixture
                {
                    public sealed class DraftListModel : Model
                    {
                        public System.Collections.ObjectModel.ObservableCollection<string> Rows { get; } = new();
                    }
                }
                """);
        fixture.AssertSuccess(4);
        var resource = XDocument.Parse(fixture.Result.PreparedXaml).Descendants(Presentation + "CollectionViewSource").Single();
        Assert.Equal("SortedDrafts", (string?)resource.Attribute(Xaml + "Key"));
        Assert.Equal(wrapped ? "True" : null, (string?)resource.Attribute(Xaml + "Shared"));
        Assert.Null(resource.Attribute(Xaml + "DataType"));
        Assert.DoesNotContain(resource.Attributes(), attribute => attribute.Value.Contains("wx:Bind", StringComparison.Ordinal));
        Assert.NotNull(resource.Element(Presentation + "CollectionViewSource.GroupDescriptions"));
    }

    [Theory]
    [InlineData("<CollectionViewSource x:Key='Drafts' Source='{wx:Bind Name}' />")]
    [InlineData("<CollectionViewSource x:Key='Drafts' x:Shared='False' x:DataType='local:Model' Source='{wx:Bind Name}' />")]
    [InlineData("<CollectionViewSource x:Key='Drafts' x:DataType='local:Model' CollectionViewType='{wx:Bind Child}' />")]
    [InlineData("<CollectionViewSource x:Key='Drafts' IsLiveSortingRequested='{wx:Bind Flag}' />")]
    [InlineData("<CollectionViewSource x:Key='Drafts' x:DataType='local:Model' IsLiveFilteringRequested='{wx:Bind Flag, Mode=TwoWay}' />")]
    [InlineData("<CollectionViewSource x:Key='Drafts' x:DataType='local:Model' Source='{wx:Bind Name, Mode=TwoWay}' />")]
    public void CollectionViewSourceResource_LeavesOtherDeferredAttributesOutsideTheScope(string resource)
        => NativeTestSchema.Prepare("<UserControl.Resources>" + resource + "</UserControl.Resources>").AssertFailure("TX0215");

    [Theory]
    [InlineData("'allocation, draft'", "\"allocation, draft\"")]
    [InlineData("''", "\"\"")]
    [InlineData("{x:Null}", "null")]
    [InlineData(@"'\{allocation}'", "\"{allocation}\"")]
    public void BindingGroupName_PreservesNativeNameAndOptOutValues(string option, string expectedValue)
    {
        var fixture = NativeTestSchema.Prepare("<TextBlock Text=\"{wx:Bind Name, BindingGroupName=" + option + "}\" />");
        fixture.AssertSuccess(1);
        Assert.Contains(".BindingGroupName = " + expectedValue + ";", fixture.Result.GeneratedSource, StringComparison.Ordinal);
    }

    [Theory]
    [InlineData("BindingGroupName={StaticResource AllocationName}")]
    [InlineData("BindingGroupName=first, BindingGroupName=second")]
    public void BindingGroupName_RejectsNestedResourceLookupAndDuplicateOptions(string options)
        => NativeTestSchema.Prepare("<TextBlock Text=\"{wx:Bind Name, " + options + "}\" />").AssertFailure("TX0215");

    [Theory]
    [InlineData("en-US", "global::System.Globalization.CultureInfo.GetCultureInfoByIetfLanguageTag(\"en-US\")")]
    [InlineData("'nb-NO'", "global::System.Globalization.CultureInfo.GetCultureInfoByIetfLanguageTag(\"nb-NO\")")]
    [InlineData("''", "global::System.Globalization.CultureInfo.GetCultureInfoByIetfLanguageTag(\"\")")]
    [InlineData("{x:Null}", "null")]
    public void ConverterCulture_UsesWpfLanguageTagConversionAndKeepsNullDistinct(string option, string expected)
    {
        var fixture = NativeTestSchema.Prepare("<TextBlock Text=\"{wx:Bind Name, ConverterCulture=" + option + "}\" />");
        fixture.AssertSuccess(1);
        Assert.Contains(".ConverterCulture = " + expected + ";", fixture.Result.GeneratedSource, StringComparison.Ordinal);
    }

    [Fact]
    public void ConverterCulture_RejectsUnsupportedNestedResourceLookup()
        => NativeTestSchema.Prepare("<TextBlock Text=\"{wx:Bind Name, ConverterCulture={StaticResource Culture}}\" />")
            .AssertFailure("TX0215");

    [Fact]
    public void ResourceConverter_PreservesNativeResourceScopeAndLiteralParameters()
    {
        var fixture = NativeTestSchema.Prepare("""
            <StackPanel>
              <TextBlock Text="{wx:Bind Name, ConverterParameter={StaticResource Units}, Converter={p:StaticResource ResourceKey='distance, display'}}" />
              <TextBlock Text="{wx:Bind Name, Converter='{StaticResource Distance}', ConverterParameter=' cm'}" />
              <TextBlock Text="{wx:Bind Name, Converter={x:Null}, ConverterParameter='{}{StaticResource Literal}'}" />
              <TextBlock Text="{wx:Bind Name, Converter={StaticResource ResourceKey=' {wx:Bind Literal}'}}" />
              <TextBlock Text="{wx:Bind Name, Converter={StaticResource ResourceKey='{x:Type local:Model}'}}" />
            </StackPanel>
            """, declarations: " xmlns:p=\"" + Presentation + "\"");
        fixture.AssertSuccess(5);
        var options = XDocument.Parse(fixture.Result.PreparedXaml).Descendants(Presentation + "TextBlock")
            .Select(text => text.Attribute("Text")!.Value).ToArray();
        Assert.Contains(", ConverterParameter={StaticResource Units}, Converter={p:StaticResource ResourceKey='distance, display'}", options[0], StringComparison.Ordinal);
        Assert.Contains(", Converter={StaticResource Distance}", options[1], StringComparison.Ordinal);
        Assert.DoesNotContain("ConverterParameter", options[1], StringComparison.Ordinal);
        Assert.DoesNotContain("Converter=", options[2], StringComparison.Ordinal);
        Assert.Contains("ResourceKey=' {wx:Bind Literal}'", options[3], StringComparison.Ordinal);
        Assert.Contains("ResourceKey={x:Type ", options[4], StringComparison.Ordinal);
        Assert.Contains(".ConverterParameter = \" cm\";", fixture.Result.GeneratedSource, StringComparison.Ordinal);
        Assert.Contains(".ConverterParameter = \"{StaticResource Literal}\";", fixture.Result.GeneratedSource, StringComparison.Ordinal);
        Assert.Contains(".Converter = null;", fixture.Result.GeneratedSource, StringComparison.Ordinal);
    }

    [Fact]
    public void StaticConverter_QualifiesTheDeclaredMemberAndPreservesNativeLookup()
    {
        var fixture = NativeTestSchema.Prepare("""
            <TextBlock Text="{wx:Bind Name, Converter={x:Static units:ConversionValues.Converter}, ConverterParameter={lang:Static Member=units:ConversionValues.Suffix}}" />
            """, declarations: " xmlns:units=\"urn:native-prepare:conversion\" xmlns:lang=\"" + NativeTestSchema.Xaml + "\"",
            extraSource: """
                [assembly: System.Windows.Markup.XmlnsDefinition("urn:native-prepare:conversion", "NativePrepareFixture.Conversion")]
                namespace NativePrepareFixture.Conversion
                {
                    public static class ConversionValues
                    {
                        public static object Converter => throw new System.InvalidOperationException("Preparation must not invoke the getter.");
                        public const string Suffix = " cm";
                    }
                }
                """);
        fixture.AssertSuccess(1);
        var root = XDocument.Parse(fixture.Result.PreparedXaml).Root!;
        var alias = Assert.Single(root.Attributes().Where(attribute => attribute.IsNamespaceDeclaration &&
            attribute.Value == "clr-namespace:NativePrepareFixture.Conversion")).Name.LocalName;
        var markup = root.Descendants(Presentation + "TextBlock").Single().Attribute("Text")!.Value;
        Assert.Contains("Converter={x:Static " + alias + ":ConversionValues.Converter}", markup, StringComparison.Ordinal);
        Assert.Contains("ConverterParameter={lang:Static Member=" + alias + ":ConversionValues.Suffix}", markup, StringComparison.Ordinal);
        Assert.DoesNotContain(".Converter =", fixture.Result.GeneratedSource, StringComparison.Ordinal);
    }

    [Theory]
    [InlineData("Converter=literal")]
    [InlineData("Converter={Static local:Model.Missing}")]
    [InlineData("Converter={x:Static NotATypeAndMember}")]
    [InlineData("ConverterParameter={x:Static Wrong=local:Model.Missing}")]
    [InlineData("Converter={DynamicResource Distance}")]
    [InlineData("Converter={StaticResource Bad=Distance}")]
    [InlineData("Converter={StaticResource {wx:Bind Name}}")]
    [InlineData("Converter={StaticResource ResourceKey='{wx:Bind Name}'}")]
    [InlineData("Converter={StaticResource ResourceKey=}")]
    [InlineData("ConverterParameter={DynamicResource Units}")]
    public void ResourceConverter_RejectsUnsupportedConverterForms(string options)
        => NativeTestSchema.Prepare("<TextBlock Text=\"{wx:Bind Name, " + options + "}\" />").AssertFailure("TX0215");

    [Fact]
    public void OrdinaryBindings_PreserveAuthoredOptionsWithoutGeneratingFactories()
    {
        var fixture = NativeTestSchema.Prepare("""
            <StackPanel>
              <TextBox Text="{Binding Name, Mode=TwoWay, UpdateSourceTrigger=PropertyChanged}" />
              <Border Tag="{Binding Missing, ElementName=Other}" />
            </StackPanel>
            """);
        fixture.AssertSuccess(0);
        var xml = XDocument.Parse(fixture.Result.PreparedXaml);
        Assert.Equal("{Binding Name, Mode=TwoWay, UpdateSourceTrigger=PropertyChanged}", (string?)xml.Descendants(Presentation + "TextBox").Single().Attribute("Text"));
        Assert.Equal("{Binding Missing, ElementName=Other}", (string?)xml.Descendants(Presentation + "Border").Single().Attribute("Tag"));
    }

    [Fact]
    public void OmittedHeaders_UseAssemblyPrefixesAndPublishStandardWpfNamespaces()
    {
        var fixture = NativeTestSchema.Prepare("<TextBlock Text=\"{wx:Bind Name}\" />", omittedHeaders: true);
        fixture.AssertSuccess(1);
        var root = XDocument.Parse(fixture.Result.PreparedXaml).Root!;
        Assert.Equal(Presentation + "UserControl", root.Name);
        Assert.Equal(NativeTestSchema.Presentation, root.GetDefaultNamespace().NamespaceName);
        Assert.Equal(Xaml, root.GetNamespaceOfPrefix("x"));
        Assert.Equal("clr-namespace:NativePrepareFixture", (string?)root.Attribute(XNamespace.Xmlns + "local"));
    }

    [Theory]
    [InlineData("<TextBlock Text=\"{Binding Name}\" />", false)]
    [InlineData("<TextBlock Tag=\"{x:Type local:Model}\" />", true)]
    [InlineData("<TextBlock Tag=\"{x:Type loc&#97;l:Model}\" />", true)]
    [InlineData("<local:View />", true)]
    [InlineData("<x:Code><![CDATA[public Model Item { get; set; }]]></x:Code>", true)]
    public void OmittedHeaders_EmitLocalOnlyWhenNeededByWpf(string body, bool needed)
    {
        var fixture = NativeTestSchema.Prepare(body, omittedHeaders: true);
        fixture.AssertSuccess(0);
        var root = XDocument.Parse(fixture.Result.PreparedXaml).Root!;
        Assert.Equal(needed, root.GetNamespaceOfPrefix("local") is not null);
    }

    [Theory]
    [InlineData("Button", false)]
    [InlineData("local:View", true)]
    public void Dictionary_ResolvesImplicitLocalPrefixInStyleTarget(string target, bool needed)
    {
        var fixture = NativeTestSchema.Prepare("<Border />");
        var input = new XamlFileInput("Theme.xaml", "Theme.xaml", "Page",
            "<ResourceDictionary><Style TargetType=\"{x:Type " + target + "}\" /></ResourceDictionary>");
        var result = new WpfNativeBindingCompiler().PrepareResourceDictionary(input, fixture.Compilation, fixture.Options,
            TestContext.Current.CancellationToken);
        Assert.True(result.Success, string.Join(Environment.NewLine, result.Diagnostics));
        var root = XDocument.Parse(result.PreparedXaml).Root!;
        Assert.Equal(needed, root.GetNamespaceOfPrefix("local") is not null);
    }

    [Fact]
    public void AuthoredLocalPrefix_SurvivesEvenWhenUnused()
    {
        var fixture = NativeTestSchema.Prepare("<TextBlock />");
        fixture.AssertSuccess(0);
        var root = XDocument.Parse(fixture.Result.PreparedXaml).Root!;
        Assert.Equal("clr-namespace:NativePrepareFixture", root.GetNamespaceOfPrefix("local")?.NamespaceName);
    }

    [Fact]
    public void AssemblyNamespaceMapping_QualifiesSourceElementsWhilePreservingNativeBindings()
    {
        var fixture = NativeTestSchema.Prepare("<ui:SourceLabel Text=\"{Binding Name}\" />", omittedHeaders: true);
        fixture.AssertSuccess(0);
        var element = XDocument.Parse(fixture.Result.PreparedXaml).Descendants().Single(item => item.Name.LocalName == "SourceLabel");
        Assert.Equal("clr-namespace:NativePrepareFixture.Mapped", element.Name.NamespaceName);
        Assert.Equal("{Binding Name}", (string?)element.Attribute("Text"));
    }

    [Theory]
    [InlineData(null, "Name", "TX0215")]
    [InlineData("local:Missing", "Name", "TX0200")]
    [InlineData("local:Model", "Missing", "TX0215")]
    public void InvalidCompiledTypeOrPath_FailsClosedWithAnOwningDiagnostic(string? type, string path, string diagnostic)
    {
        var fixture = NativeTestSchema.Prepare("<TextBlock Text=\"{wx:Bind " + path + "}\" />", dataType: type);
        fixture.AssertFailure(diagnostic);
        Assert.All(fixture.Result.Diagnostics, item => { Assert.Equal(NativeTestSchema.FilePath, item.FilePath); Assert.True(item.Line > 0); Assert.True(item.Column > 0); });
    }

    [Theory]
    [InlineData("Name", false)]
    [InlineData("Missing", true)]
    public void RowType_HintsOnlyNativeColumnBindingValidationAndIsConsumedFromPreparedXaml(string path, bool invalid)
    {
        var fixture = NativeTestSchema.Prepare("<DataGrid wx:RowType=\"local:RowModel\"><DataGrid.Columns><DataGridTextColumn Binding=\"{Binding " + path + "}\" /></DataGrid.Columns></DataGrid>");
        fixture.AssertSuccess(0);
        Assert.Empty(XDocument.Parse(fixture.Result.PreparedXaml).Descendants().Attributes(TypedXaml + "RowType"));
        var diagnostics = WpfSemanticBinder.ValidateNativeBindingPaths(fixture.ParseOriginal(), fixture.Compilation, TestContext.Current.CancellationToken);
        if (!invalid) Assert.Empty(diagnostics);
        else
        {
            var warning = Assert.Single(diagnostics);
            Assert.Equal("TX0210", warning.Id);
            Assert.False(warning.IsError);
            Assert.Contains("NativePrepareFixture.RowModel", warning.Message, StringComparison.Ordinal);
            Assert.Contains("Missing", warning.Message, StringComparison.Ordinal);
        }
    }

    [Fact]
    public void RowType_OnAnUnrelatedOwnerFailsAtTheAuthoredAttribute()
    {
        var fixture = NativeTestSchema.Prepare("<Border wx:RowType=\"local:RowModel\" />");
        fixture.AssertFailure("TX0218");
        var error = Assert.Single(fixture.Result.Diagnostics);
        Assert.Contains("tx:DataGrid.RowType", error.Message, StringComparison.Ordinal);
        var lines = fixture.Input.Text.Split('\n');
        var line = Array.FindIndex(lines, value => value.Contains("wx:RowType=", StringComparison.Ordinal));
        Assert.Equal(line + 1, error.Line);
        Assert.Equal(lines[line].IndexOf("wx:RowType=", StringComparison.Ordinal) + 1, error.Column);
    }

    [Theory]
    [InlineData("Flag ? Choice.Active : Choice.Normal", true)]
    [InlineData("Name", false)]
    public void QualifiedBaseEnumTarget_UsesItsRegisteredTypePastTheDerivedStringProperty(string expression, bool valid)
    {
        var fixture = NativeTestSchema.Prepare("<local:EnumDerived local:EnumBase.Value=\"{" + expression + "}\" />");
        if (!valid) fixture.AssertFailure("TX0201");
        else
        {
            fixture.AssertSuccess(1);
            var target = XDocument.Parse(fixture.Result.PreparedXaml).Descendants().Single(item => item.Name.LocalName == "EnumDerived");
            Assert.Contains(target.Attributes(), attribute => attribute.Name.LocalName == "EnumBase.Value");
        }
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public void ExplicitFrameworkDataContext_UsesInheritedEvaluationScopeAndClearsUntypedChildren(bool typedChild)
    {
        var body = typedChild
            ? "<local:ShadowPanel x:DataType=\"local:ChildModel\" p:FrameworkElement.DataContext=\"{Child}\"><TextBlock Text=\"{wx:Bind Name}\" /></local:ShadowPanel>"
            : "<local:ShadowPanel p:FrameworkElement.DataContext=\"{Binding Child}\"><TextBlock Text=\"{wx:Bind ParentOnly}\" /></local:ShadowPanel>";
        var fixture = NativeTestSchema.Prepare(body, "local:ParentModel", "xmlns:p=\"" + NativeTestSchema.Presentation + "\" ");
        if (typedChild) fixture.AssertSuccess(2);
        else
        {
            fixture.AssertFailure("TX0215");
            Assert.Contains(fixture.Result.Diagnostics, diagnostic => diagnostic.Message.Contains("x:DataType", StringComparison.Ordinal));
        }
    }

    [Theory]
    [InlineData("metadata", "{!Flag}")]
    [InlineData("metadata", "{wx:Bind Flag}")]
    [InlineData("helper", "{!Flag}")]
    [InlineData("helper", "{wx:Bind Flag}")]
    public void UnqualifiedCustomDependencyTargets_KeepLegacyWrapperValidationWhenRegistrationIsUnproved(string shape, string value)
    {
        var library = "NativeControlLibrary_" + Guid.NewGuid().ToString("N");
        var reference = shape == "metadata" ? NativeTestSchema.ControlReference(library) : null;
        var declarations = "xmlns:c=\"clr-namespace:NativeFallbackControls" + (reference is null ? "" : ";assembly=" + library) + "\" ";
        var fixture = NativeTestSchema.Prepare("<c:OwnedControl Value=\"" + value + "\" />", declarations: declarations,
            extraSource: reference is null ? NativeTestSchema.ControlSource(helper: true) : "", reference: reference);
        Assert.DoesNotContain(fixture.Result.Diagnostics, diagnostic => diagnostic.Id == "TX0223");
        fixture.AssertSuccess(1);
    }
}
