using System;
using System.Windows.Controls;
using System.Windows.Data;
using System.Windows.Threading;
using System.Windows.Controls.Primitives;
using Xunit;

namespace TypedXaml.Wpf.Native.Tests;

public sealed partial class DirectBindingTests
{
    private const string SelectionSource = """
        using System.Collections.ObjectModel;
        using System.ComponentModel;
        namespace NativePrepareFixture;
        public sealed class SelectionOption(int id)
        {
            public int Id { get; } = id;
            public int Mutable { get; set; }
            public string Caption => "Loan";
        }
        public sealed class SelectionModel : INotifyPropertyChanged
        {
            public event PropertyChangedEventHandler? PropertyChanged;
            public int Listeners => PropertyChanged?.GetInvocationList().Length ?? 0;
            public ObservableCollection<int> Numbers { get; } = [11, 22];
            public ObservableCollection<SelectionOption> Rows { get; private set; } = [];
            public void Replace() { Rows = []; PropertyChanged?.Invoke(this, new(nameof(Rows))); }
            public void Fill() { Rows.Add(new SelectionOption(11)); Rows.Add(new SelectionOption(22)); }
            private int? pick = 22;
            public bool Reject { get; set; }
            public bool Normalize { get; set; }
            public int? Pick
            {
                get => pick;
                set
                {
                    if (Reject) return;
                    pick = Normalize ? 33 : value;
                    PropertyChanged?.Invoke(this, new(nameof(Pick)));
                }
            }
            public void Add(int id) { Rows.Add(new SelectionOption(id)); Numbers.Add(id); }
            public int Required { get; set; }
        }
        """;

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void NullableSelection_matches_stock_for_collection_changes_and_restores_accepted_edits(bool keyed)
    {
        var fixture = PrepareSelection(keyed
            ? """<ComboBox x:Name="List" SelectedValue="{Bind Pick}" ItemsSource="{Bind Rows}" SelectedValuePath="Id" />"""
            : """<ListBox x:Name="List" ItemsSource="{Bind Numbers}" SelectedItem="{Bind Pick}" />""");
        fixture.AssertSuccess(2);
        RunOnSta(() =>
        {
            var (assembly, view) = LoadLiveView(fixture);
            var direct = (Selector)view.FindName("List");
            Selector stock = keyed ? new ComboBox { SelectedValuePath = "Id" } : new ListBox();
            var property = keyed ? Selector.SelectedValueProperty : Selector.SelectedItemProperty;
            Assert.Null(direct.GetBindingExpression(property));
            stock.SetBinding(ItemsControl.ItemsSourceProperty, keyed ? "Rows" : "Numbers");
            stock.SetBinding(property, new Binding("Pick") { Mode = BindingMode.TwoWay });
            var type = assembly.GetType("NativePrepareFixture.SelectionModel", true)!;
            dynamic expected = Activator.CreateInstance(type)!;
            dynamic actual = Activator.CreateInstance(type)!;
            expected.Fill();
            actual.Fill();
            view.DataContext = (object)actual;
            stock.DataContext = (object)expected;
            Compare("initial");
            expected.Pick = actual.Pick = 33;
            Compare("unmatched");
            expected.Add(33);
            actual.Add(33);
            Compare("added");
            expected.Pick = actual.Pick = 11;
            Compare("selected");
            CollectionViewSource.GetDefaultView(stock.ItemsSource).MoveCurrentToPosition(1);
            CollectionViewSource.GetDefaultView(direct.ItemsSource).MoveCurrentToPosition(1);
            Compare("current changed");
            expected.Pick = actual.Pick = 33;
            Compare("before removal");
            dynamic oldItems = keyed ? expected.Rows : expected.Numbers;
            dynamic newItems = keyed ? actual.Rows : actual.Numbers;
            oldItems.RemoveAt(2);
            newItems.RemoveAt(2);
            Compare("removed");
            expected.Add(33);
            actual.Add(33);
            Compare("re-added");

            // Direct writers always restore the setter's accepted value. A stock selector
            // can leave SelectedIndex at the clicked row after the bound property reverts.
            actual.Pick = 11;
            actual.Reject = true;
            direct.SetCurrentValue(Selector.SelectedIndexProperty, 1);
            Assert.Equal(11, (int?)actual.Pick);
            Assert.Equal(0, direct.SelectedIndex);
            actual.Reject = false;
            actual.Normalize = true;
            direct.SetCurrentValue(Selector.SelectedIndexProperty, 1);
            Assert.Equal(33, (int?)actual.Pick);
            Assert.Equal(2, direct.SelectedIndex);

            void Compare(string step)
            {
                Dispatcher.CurrentDispatcher.Invoke(static () => { }, DispatcherPriority.ContextIdle);
                Assert.Equal((step, stock.SelectedIndex, stock.SelectedValue, (int?)expected.Pick),
                             (step, direct.SelectedIndex, direct.SelectedValue, (int?)actual.Pick));
            }
        });
    }

    private static NativeFixture PrepareSelection(string body, bool twoWay = true) =>
        NativeTestSchema.Prepare(body, dataType: "local:SelectionModel", extraSource: SelectionSource,
            implicitProperties: true, implicitExtensions: true, directBindings: true, directTwoWay: twoWay);

    [Theory]
    [InlineData("""<ListBox SelectedItem="{Bind Pick}" ItemsSource="{Bind Numbers}" />""", false)]
    [InlineData("""<ListBox SelectedItem="{Bind Pick}" ItemsSource="{Binding Numbers}" />""")]
    [InlineData("""<ListBox SelectedItem="{Bind Pick}" ItemsSource="{Bind Rows}" />""")]
    [InlineData("""<ListBox SelectedItem="{Bind Required}" ItemsSource="{Bind Numbers}" />""")]
    [InlineData("""<ListBox SelectedItem="{Bind Pick}" ItemsSource="{Bind Numbers}" SelectionMode="Multiple" />""")]
    [InlineData("""<ListBox SelectedItem="{Bind Pick}" ItemsSource="{Bind Numbers}" ListBox.SelectionMode="Multiple" />""")]
    [InlineData("""<ComboBox SelectedItem="{Bind Pick}" ItemsSource="{Bind Numbers}" IsEditable="True" />""")]
    [InlineData("""<ComboBox SelectedItem="{Bind Pick}" ItemsSource="{Bind Numbers}" ComboBox.IsEditable="True" />""")]
    [InlineData("""<ListBox SelectedItem="{Bind Pick}" ItemsSource="{Bind Numbers}"><ListBox.SelectionMode>Multiple</ListBox.SelectionMode></ListBox>""")]
    [InlineData("""<Grid><Grid.Resources><Style TargetType="ListBox"><Setter Property="SelectionMode" Value="Multiple"/></Style></Grid.Resources><ListBox SelectedItem="{Bind Pick}" ItemsSource="{Bind Numbers}" /></Grid>""")]
    [InlineData("""<ComboBox SelectedValue="{Bind Pick}" ItemsSource="{Bind Rows}" SelectedValuePath="Caption" />""")]
    [InlineData("""<ComboBox SelectedValue="{Bind Pick}" ItemsSource="{Bind Rows}" SelectedValuePath="Mutable" />""")]
    [InlineData("""<ComboBox SelectedValue="{Bind Pick}" ItemsSource="{Bind Rows}" SelectedValuePath="Id" IsSynchronizedWithCurrentItem="True" />""")]
    [InlineData("""<ComboBox SelectedValue="{Bind Pick}" ItemsSource="{Bind Rows}" SelectedValuePath="Id" Selector.IsSynchronizedWithCurrentItem="True" />""")]
    [InlineData("""<ComboBox SelectedValue="{Bind Pick, UpdateSourceTrigger=Explicit}" ItemsSource="{Bind Rows}" SelectedValuePath="Id" />""")]
    public void NullableSelection_keeps_incompatible_pairs_on_WPF(string body, bool twoWay = true)
    {
        var fixture = PrepareSelection(body, twoWay);
        fixture.AssertSuccess(body.Contains("{Binding", StringComparison.Ordinal) ? 1 : 2);
        Assert.DoesNotContain("__TxDirectBinder_", fixture.Result.PreparedXaml);
        Assert.Contains("__WXSG_Binding_", fixture.Result.PreparedXaml);
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void NullableSelection_tracks_WPF_through_edits_replacement_and_context_swaps(bool keyed)
    {
        var fixture = PrepareSelection(keyed
            ? """<ComboBox x:Name="List" ItemsSource="{Bind Rows}" SelectedValuePath="Id" SelectedValue="{Bind Pick}" />"""
            : """<ListBox x:Name="List" SelectedItem="{Bind Pick, Mode=TwoWay}" ItemsSource="{Bind Numbers}" />""");
        fixture.AssertSuccess(2);
        Assert.DoesNotContain("__WXSG_Binding_", fixture.Result.PreparedXaml);
        RunOnSta(() =>
        {
            var (assembly, view) = LoadLiveView(fixture);
            var modelType = assembly.GetType("NativePrepareFixture.SelectionModel", true)!;
            dynamic model = Activator.CreateInstance(modelType)!;
            var list = (Selector)view.FindName("List");
            Assert.Null(list.GetBindingExpression(ItemsControl.ItemsSourceProperty));
            Assert.Null(list.GetBindingExpression(keyed ? Selector.SelectedValueProperty : Selector.SelectedItemProperty));
            view.DataContext = (object)model;
            if (keyed)
            {
                Check(-1, 22);
                model.Fill();
            }
            Check(1, 22);
            list.SetCurrentValue(Selector.SelectedIndexProperty, 0);
            Check(0, 11);
            dynamic prior = model;
            model = Activator.CreateInstance(modelType)!;
            model.Fill();
            view.DataContext = (object)model;
            Check(1, 22);
            Assert.Equal(11, (int?)prior.Pick);
            Assert.Equal(0, (int)prior.Listeners);
            list.SetCurrentValue(Selector.SelectedIndexProperty, -1);
            Check(-1, null);
            model.Pick = 11;
            Check(0, 11);
            dynamic items = keyed ? model.Rows : model.Numbers;
            items.Move(0, 1);
            Check(1, 11);
            items.RemoveAt(1);
            Check(-1, null);
            model.Pick = 22;
            Check(0, 22);
            if (keyed) model.Replace();
            else items.Clear();
            Check(-1, null);
            dynamic first = model;
            model = Activator.CreateInstance(modelType)!;
            model.Fill();
            view.DataContext = (object)model;
            Check(1, 22);
            Assert.Equal(0, (int)first.Listeners);
            first.Pick = 11;
            Check(1, 22);
            view.DataContext = null;
            Assert.Null(list.ItemsSource);
            Assert.Equal(-1, list.SelectedIndex);
            Assert.Equal(22, (int?)model.Pick);
            Assert.Equal(0, (int)model.Listeners);

            void Check(int index, int? value)
            {
                Assert.Equal(index, list.SelectedIndex);
                Assert.Equal(value, (int?)model.Pick);
            }
        });
    }
}
