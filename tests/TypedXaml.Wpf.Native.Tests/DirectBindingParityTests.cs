using System;
using System.Threading.Tasks;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Data;
using System.Windows.Interop;
using System.Windows.Threading;
using Xunit;

namespace TypedXaml.Wpf.Native.Tests;

public sealed partial class DirectBindingTests
{
    [Theory]
    [InlineData(false, false)]
    [InlineData(true, false)]
    [InlineData(true, true)]
    public void Mixed_case_INPC_matches_WPF_for_flat_shared_and_independent_paths(bool direct, bool sharedQueue)
    {
        var fixture = NativeTestSchema.Prepare("""
            <StackPanel>
                <TextBlock x:Name="Flat" Text="{Bind Title}" />
                <TextBlock x:Name="Lower" Text="{Bind title}" />
                <TextBlock x:Name="First" Text="{Bind Current.Name}" />
                <TextBlock x:Name="Second" Text="{Bind Current.name}" />
                <TextBlock x:Name="Unrelated" Text="{Bind Current.Code}" />
                <TextBlock x:Name="Independent" Text="{Bind Original.Name}" />
                <TextBlock x:Name="StockFlat" Text="{Binding Title}" />
                <TextBlock x:Name="StockLower" Text="{Binding title}" />
                <TextBlock x:Name="StockFirst" Text="{Binding Current.Name}" />
                <TextBlock x:Name="StockSecond" Text="{Binding Current.name}" />
                <TextBlock x:Name="StockUnrelated" Text="{Binding Current.Code}" />
                <TextBlock x:Name="StockIndependent" Text="{Binding Original.Name}" />
            </StackPanel>
            """, dataType: "local:CaseVm", extraSource: """
            using System.ComponentModel;
            namespace NativePrepareFixture;
            public sealed class CaseChild : INotifyPropertyChanged
            {
                public event PropertyChangedEventHandler? PropertyChanged;
                public string Name { get; private set; } = "First";
                public string name { get; private set; } = "Second";
                public string Code { get; private set; } = "Original";
                public void Rename(string value)
                {
                    Name = value;
                    name = value + " lower";
                    Code = "No notification";
                    PropertyChanged?.Invoke(this, new("nAmE"));
                }
            }
            public sealed class CaseVm : INotifyPropertyChanged
            {
                public event PropertyChangedEventHandler? PropertyChanged;
                public string Title { get; private set; } = "Title";
                public string title { get; private set; } = "Lower";
                public CaseChild Original { get; } = new();
                public CaseChild Current { get; private set; }
                public CaseVm() => Current = Original;
                public void ChangeTitle()
                {
                    Title = "Changed";
                    title = "Also changed";
                    PropertyChanged?.Invoke(this, new("TITLE"));
                }
                public void Replace()
                {
                    Current = new();
                    PropertyChanged?.Invoke(this, new("current"));
                }
            }
            """, implicitProperties: true, implicitExtensions: true, directBindings: direct);
        if (sharedQueue)
            fixture = fixture with { Result = fixture.Result with
                { GeneratedSource = "#define TYPEDXAML_WPF_SHARED_DISPATCHER_QUEUE\n" + fixture.Result.GeneratedSource } };
        fixture.AssertSuccess(6);
        RunOnSta(() =>
        {
            var (asm, view) = LoadLiveView(fixture);
            dynamic vm = Activator.CreateInstance(asm.GetType("NativePrepareFixture.CaseVm", true)!)!;
            view.DataContext = vm;
            using var host = new HwndSource(new HwndSourceParameters("NotificationCase")
                { WindowStyle = 0, Width = 400, Height = 400 });
            host.RootVisual = view;
            void Pump() => view.Dispatcher.Invoke(() => { }, DispatcherPriority.ApplicationIdle);
            void Check(string target, string expected)
            {
                var stock = (TextBlock)view.FindName("Stock" + target);
                var typed = (TextBlock)view.FindName(target);
                Assert.Equal(!direct, BindingOperations.IsDataBound(typed, TextBlock.TextProperty));
                Assert.Equal(expected, stock.Text);
                Assert.Equal(stock.Text, typed.Text);
            }
            Pump();
            vm.ChangeTitle();
            vm.Current.Rename("Live");
            Check("Flat", "Changed");
            Check("Lower", "Also changed");
            Check("First", "Live");
            Check("Second", "Live lower");
            Check("Unrelated", "Original");
            Check("Independent", "Live");
            Task.Run(() => { vm.Replace(); }).GetAwaiter().GetResult();
            Pump();
            Check("First", "First");
            Check("Second", "Second");
            Task.Run(() => { vm.Original.Rename("Old"); vm.Current.Rename("New"); }).GetAwaiter().GetResult();
            Pump();
            Check("Independent", "Old");
            Check("First", "New");
            Check("Second", "New lower");
            Check("Unrelated", "Original");
        });
    }

    [Theory]
    [InlineData("Mode=")]
    [InlineData("Mode=''")]
    [InlineData("Mode=TwoWay, UpdateSourceTrigger=")]
    [InlineData("FallbackValue='unclosed")]
    [InlineData("TargetNullValue='unclosed")]
    public void Malformed_options_are_reported_in_xaml(string option) =>
        PrepareDirect($"<TextBox Text=\"{{Bind Title, {option}}}\" />").AssertFailure("TX0215");

    [Theory]
    [InlineData("Slice")]
    [InlineData("Old")]
    [InlineData("Hidden.Name")]
    [InlineData("Diamond.Name")]
    public void Invalid_members_are_diagnosed_in_xaml_before_emission(string path)
    {
        PrepareParity($"<Border Tag=\"{{Bind {path}}}\" />", """
            public class BaseRow { public string Name => "base"; }
            public class Row : BaseRow { public new int Name = 1; }
            public interface IA { string Name { get; } }
            public interface IB { string Name { get; } }
            public interface IBoth : IA, IB { }
            public class TransferVm : INotifyPropertyChanged
            {
                public System.ReadOnlySpan<char> Slice => "abc";
                [System.Obsolete("Use New", true)] public int Old => 1;
                public Row Hidden { get; } = new();
                public IBoth? Diamond { get; set; }
                public event PropertyChangedEventHandler? PropertyChanged;
            }
            """).AssertFailure("TX0215");
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void Grouped_editors_commit_with_stock_bindings_while_unrelated_fields_stay_direct(bool resource)
    {
        var attribute = resource ? "BindingGroup=\"{StaticResource Draft}\"" : "";
        var property = resource ? "" : "<StackPanel.BindingGroup><BindingGroup /></StackPanel.BindingGroup>";
        var fixture = PrepareDirect($$"""
            <StackPanel>
              <StackPanel.Resources><BindingGroup x:Key="Draft" /></StackPanel.Resources>
              <TextBox x:Name="Outside" Text="{Bind Title, Mode=TwoWay}"/>
              <StackPanel x:Name="Form" {{attribute}}>
                {{property}}
                <TextBox x:Name="Typed" Text="{Bind Title, Mode=TwoWay}"/>
                <TextBox x:Name="Stock" Text="{Binding Query, Mode=TwoWay}"/>
              </StackPanel>
            </StackPanel>
            """);
        fixture.AssertSuccess(2);
        RunOnSta(() =>
        {
            var (asm, view) = LoadLiveView(fixture);
            dynamic vm = Activator.CreateInstance(asm.GetType("NativePrepareFixture.DirectVm", true)!)!;
            view.DataContext = vm;
            PumpDispatcher(15);
            var group = ((StackPanel)view.FindName("Form")).BindingGroup;
            var typed = (TextBox)view.FindName("Typed");
            var stock = (TextBox)view.FindName("Stock");
            var outside = (TextBox)view.FindName("Outside");
            Assert.Null(outside.GetBindingExpression(TextBox.TextProperty));
            group.BeginEdit();
            typed.SetCurrentValue(TextBox.TextProperty, "changed");
            stock.SetCurrentValue(TextBox.TextProperty, "changed");
            Assert.Equal("Hello", (string)vm.Title);
            Assert.Empty((string)vm.Query);
            Assert.True(group.CommitEdit());
            Assert.Equal("changed", (string)vm.Query);
            Assert.Equal("changed", (string)vm.Title);
            Assert.Equal("changed", outside.Text);

            group.BeginEdit();
            typed.SetCurrentValue(TextBox.TextProperty, "discard");
            stock.SetCurrentValue(TextBox.TextProperty, "discard");
            group.CancelEdit();
            Assert.Equal("changed", stock.Text);
            Assert.Equal("changed", typed.Text);
        });
    }

    [Theory]
    [InlineData("ItemBindingGroup=\"{StaticResource Draft}\"", "")]
    [InlineData("", "<ListBox.ItemBindingGroup><BindingGroup /></ListBox.ItemBindingGroup>")]
    public void Inline_item_editors_participate_in_the_declared_group(string attribute, string property)
    {
        var fixture = PrepareDirect($$"""
            <StackPanel>
              <StackPanel.Resources><BindingGroup x:Key="Draft" /></StackPanel.Resources>
              <ListBox {{attribute}}>
                {{property}}
                <ListBox.ItemTemplate>
                  <DataTemplate DataType="{x:Type local:DirectVm}">
                    <TextBox Text="{Bind Title, Mode=TwoWay}"/>
                  </DataTemplate>
                </ListBox.ItemTemplate>
              </ListBox>
            </StackPanel>
            """);
        fixture.AssertSuccess(1);
        Assert.DoesNotContain("__TxDirectTemplate_", fixture.Result.PreparedXaml);
        Assert.Contains("__WXSG_Binding_", fixture.Result.PreparedXaml);
    }

    [Theory]
    [InlineData("UpdateSourceTrigger=LostFocus", "Customer")]
    [InlineData("Debounce=1000", "Customer")]
    [InlineData("UpdateSourceTrigger=LostFocus", "PlainCustomer")]
    [InlineData("Debounce=1000", "PlainCustomer")]
    public void Pending_edit_does_not_follow_a_background_row_replacement(string trigger, string rowType)
    {
        var fixture = PrepareParity($$"""
            <TextBox x:Name="Editor" Text="{Bind Row.Name, Mode=TwoWay, {{trigger}}}"/>
            """, $$"""
            public sealed class PlainCustomer { public string Name { get; set; } = "Ada"; }
            public sealed class TransferVm : INotifyPropertyChanged
            {
                private {{rowType}} row = new();
                public {{rowType}} Row
                {
                    get => row;
                    set { row = value; PropertyChanged?.Invoke(this, new(nameof(Row))); }
                }
                public event PropertyChangedEventHandler? PropertyChanged;
            }
            """);
        fixture.AssertSuccess(1);
        RunOnSta(() =>
        {
            var (asm, view) = LoadLiveView(fixture);
            dynamic vm = Activator.CreateInstance(asm.GetType("NativePrepareFixture.TransferVm", true)!)!;
            dynamic next = Activator.CreateInstance(asm.GetType("NativePrepareFixture." + rowType, true)!)!;
            next.Name = "incoming";
            view.DataContext = vm;
            var editor = (TextBox)view.FindName("Editor");
            Assert.Equal("Ada", editor.Text);
            editor.Text = "stale draft";

            // Focus can leave before the dispatcher handles the queued row change.
            var worker = new System.Threading.Thread(() => vm.Row = next);
            worker.Start();
            worker.Join();
            editor.RaiseEvent(new RoutedEventArgs(UIElement.LostFocusEvent));
            Assert.Equal("incoming", (string)next.Name);

            PumpDispatcher(15);
            Assert.Equal("incoming", editor.Text);
            editor.Text = "current draft";
            editor.RaiseEvent(new RoutedEventArgs(UIElement.LostFocusEvent));
            Assert.Equal("current draft", (string)next.Name);
        });
    }

    [Fact]
    public void Keywords_dynamic_selection_and_custom_trigger_metadata_compile_and_round_trip()
    {
        var fixture = PrepareParity("""
            <StackPanel>
              <local:Tile x:Name="Badge" class="{Bind Title, Mode=OneWay}" Level="{Bind Row.Level, Mode=OneWay, FallbackValue=default}" />
              <ListBox x:Name="Picker" SelectedItem="{Bind Pick, Mode=TwoWay}"/>
              <local:InstantBox x:Name="Quick" Text="{Bind Edit, Mode=TwoWay, UpdateSourceTrigger=Default}"/>
              <TextBox x:Name="CleanBox" Text="{Bind Row.Clean, Mode=TwoWay, UpdateSourceTrigger=PropertyChanged}"/>
            </StackPanel>
            """, """
            public enum Severity { @default, Warning }
            public class Tile : System.Windows.Controls.Control
            {
                public static readonly DependencyProperty classProperty = DependencyProperty.Register("class", typeof(string), typeof(Tile));
                public string @class { get => (string)GetValue(classProperty); set => SetValue(classProperty, value); }
                public static readonly DependencyProperty LevelProperty = DependencyProperty.Register("Level", typeof(Severity), typeof(Tile));
                public Severity Level { get => (Severity)GetValue(LevelProperty); set => SetValue(LevelProperty, value); }
            }
            public class InstantBox : System.Windows.Controls.TextBox
            {
                static InstantBox() => TextProperty.OverrideMetadata(typeof(InstantBox),
                    new FrameworkPropertyMetadata("", FrameworkPropertyMetadataOptions.BindsTwoWayByDefault,
                        null, null, false, System.Windows.Data.UpdateSourceTrigger.PropertyChanged));
            }
            public class Row
            {
                public Severity Level => Severity.Warning;
                private string clean = "SAFE";
                public string Clean { get => clean; set => clean = value.ToUpperInvariant(); }
            }
            public class TransferVm : INotifyPropertyChanged
            {
                public string Title => "Equipment";
                public Row Row { get; } = new Row();
                public dynamic Pick { get; set; }
                public string Edit { get; set; } = "before";
                public event PropertyChangedEventHandler? PropertyChanged;
            }
            """);
        fixture.AssertSuccess(5);
        RunOnSta(() =>
        {
            var (asm, view) = LoadLiveView(fixture);
            dynamic vm = Activator.CreateInstance(asm.GetType("NativePrepareFixture.TransferVm", true)!)!;
            view.DataContext = vm;
            PumpDispatcher(15);
            dynamic badge = view.FindName("Badge");
            Assert.Equal("Equipment", (string)badge.@class);
            Assert.Equal("Warning", (string)badge.Level.ToString());
            var picker = (ListBox)view.FindName("Picker");
            picker.Items.Add("A");
            picker.SelectedIndex = 0;
            ((TextBox)view.FindName("Quick")).SetCurrentValue(TextBox.TextProperty, "after");
            var box = (TextBox)view.FindName("CleanBox");
            box.SetCurrentValue(TextBox.TextProperty, "abc");
            PumpDispatcher(15);
            Assert.Equal("A", (string)vm.Pick);
            Assert.Equal("after", (string)vm.Edit);
            Assert.Equal("ABC", box.Text);
        });
    }

    [Fact]
    public void Rejected_reads_restore_defaults_unhook_stale_rows_and_recover()
    {
        var fixture = PrepareParity("""
            <StackPanel>
              <TextBlock x:Name="Status" Text="{Bind Row.Name, FallbackValue=Offline}"/>
              <TextBlock x:Name="Caption" Text="{Bind Row.Name}">
                <TextBlock.Style><Style TargetType="TextBlock"><Setter Property="Text" Value="styled"/></Style></TextBlock.Style>
              </TextBlock>
              <Border x:Name="Area" Width="{Bind Size, FallbackValue=22}"/>
              <ComboBox x:Name="Picker" SelectedIndex="{Bind Index, Mode=TwoWay}"/>
              <CheckBox x:Name="Flag" IsThreeState="True" IsChecked="{Bind Approved, Mode=TwoWay}"/>
              <TextBox x:Name="Note" Text="{Bind Notes, Mode=TwoWay, UpdateSourceTrigger=PropertyChanged}"/>
              <TextBlock x:Name="Snapshot" Text="{Bind Title, Mode=OneTime}"/>
            </StackPanel>
            """, """
            public class TransferVm : INotifyPropertyChanged
            {
                public string Title { get; set; } = "Original";
                public bool Approved { get; set; } = true;
                public bool Offline { get; set; }
                public Customer Item { get; } = new Customer();
                public Customer Row => Offline ? throw new System.InvalidOperationException() : Item;
                public int Index { get; set; } = -1;
                public double Size { get; set; } = 25;
                public string Notes { get => "safe"; set => throw new System.ComponentModel.DataAnnotations.ValidationException(); }
                public event PropertyChangedEventHandler? PropertyChanged;
                public void Refresh() => PropertyChanged?.Invoke(this, new PropertyChangedEventArgs(null));
            }
            """);
        fixture.AssertSuccess(7);
        RunOnSta(() =>
        {
            var (asm, view) = LoadLiveView(fixture);
            dynamic vm = Activator.CreateInstance(asm.GetType("NativePrepareFixture.TransferVm", true)!)!;
            using var host = new System.Windows.Interop.HwndSource(new System.Windows.Interop.HwndSourceParameters("Transfer") { WindowStyle = 0 });
            view.DataContext = vm;
            host.RootVisual = view;
            PumpDispatcher(20);
            var flag = (CheckBox)view.FindName("Flag");
            flag.SetCurrentValue(CheckBox.IsCheckedProperty, null);
            Assert.True((bool)vm.Approved);
            Assert.Null(flag.IsChecked);
            ((TextBox)view.FindName("Note")).SetCurrentValue(TextBox.TextProperty, "rejected");
            Assert.Equal("safe", (string)vm.Notes);
            var status = (TextBlock)view.FindName("Status");
            Assert.Equal("Ada", status.Text);
            vm.Offline = true;
            vm.Size = -3d;
            vm.Index = -5;
            vm.Refresh();
            vm.Item.Name = "Next";
            Assert.Equal("Offline", status.Text);
            Assert.Equal("", ((TextBlock)view.FindName("Caption")).Text);
            Assert.Equal(22d, ((Border)view.FindName("Area")).Width);
            Assert.Equal(-1, ((ComboBox)view.FindName("Picker")).SelectedIndex);
            Assert.Equal(-5, (int)vm.Index);
            vm.Offline = false;
            vm.Size = 42d;
            vm.Refresh();
            Assert.Equal("Next", status.Text);
            Assert.Equal(42d, ((Border)view.FindName("Area")).Width);
            host.RootVisual = null;
            vm.Title = "Changed";
            host.RootVisual = view;
            var snapshot = (TextBlock)view.FindName("Snapshot");
            Assert.Equal("Original", snapshot.Text);
            dynamic replacement = Activator.CreateInstance(vm.GetType())!;
            replacement.Title = "Replacement";
            view.DataContext = replacement;
            Assert.Equal("Replacement", snapshot.Text);
        });
    }

    [Fact]
    public void Wpf_conversion_and_native_change_signals_remain_live_in_mixed_views()
    {
        var fixture = PrepareParity("""
            <StackPanel Language="en-US">
              <TextBlock x:Name="Amount" Text="{Bind Fee, StringFormat=N2}"/>
              <TextBlock x:Name="Plain" Text="{Bind Fee}"/>
              <TextBlock x:Name="Bad" Text="{Bind Fee, StringFormat=Q7, FallbackValue=Invalid}"/>
              <TextBlock x:Name="Array" Text="{Bind Names, StringFormat=G}"/>
              <TextBlock x:Name="Special" Text="{Bind Payload, TargetNullValue=Empty, FallbackValue=Unavailable}"/>
              <TextBlock x:Name="Custom" Text="{Bind Item}"/>
              <TextBlock x:Name="Legacy" Text="{Bind Record.Name}"/>
              <TextBlock x:Name="Dependency" Text="{Bind Editor.Text}"/>
              <CheckBox x:Name="Ready" IsChecked="{Bind Ready, Mode=OneWay}"/>
            </StackPanel>
            """, """
            public class Record
            {
                private string name = "First";
                public string Name { get => name; set { name = value; NameChanged?.Invoke(this, System.EventArgs.Empty); } }
                public event System.EventHandler? NameChanged;
            }
            [TypeConverter(typeof(ItemConverter))]
            public class DisplayItem { public override string ToString() => "raw"; }
            public class ItemConverter : TypeConverter
            {
                public override bool CanConvertTo(ITypeDescriptorContext? context, System.Type? type) => type == typeof(string);
                public override object ConvertTo(ITypeDescriptorContext? context, System.Globalization.CultureInfo? culture,
                    object? value, System.Type type) => "display";
            }
            public class TransferVm : INotifyPropertyChanged
            {
                public bool Ready => true;
                private decimal fee = 1234.56m;
                public decimal Fee { get => fee; set { fee = value; PropertyChanged?.Invoke(this, new(nameof(Fee))); } }
                public string[] Names { get; } = new[] { "Ada", "Bob" };
                public Record Record { get; } = new Record();
                public System.Windows.Controls.TextBox Editor { get; } = new System.Windows.Controls.TextBox();
                public DisplayItem Item { get; } = new DisplayItem();
                private object payload = "start";
                public object Payload { get => payload; set { payload = value; PropertyChanged?.Invoke(this, new(nameof(Payload))); } }
                public event PropertyChangedEventHandler? PropertyChanged;
            }
            """);
        fixture.AssertSuccess(9);
        RunOnSta(() =>
        {
            var (asm, view) = LoadLiveView(fixture);
            dynamic vm = Activator.CreateInstance(asm.GetType("NativePrepareFixture.TransferVm", true)!)!;
            view.DataContext = vm;
            string Read(string name) => ((TextBlock)view.FindName(name)).Text;
            PumpDispatcher(20);
            Assert.True(((CheckBox)view.FindName("Ready")).IsChecked);
            Assert.False(System.Windows.Data.BindingOperations.IsDataBound((TextBlock)view.FindName("Amount"), TextBlock.TextProperty));
            Assert.False(System.Windows.Data.BindingOperations.IsDataBound((TextBlock)view.FindName("Plain"), TextBlock.TextProperty));
            Assert.Equal("1,234.56", Read("Amount"));
            ((StackPanel)view.Content).Language = System.Windows.Markup.XmlLanguage.GetLanguage("de-DE");
            vm.Record.Name = "Next";
            vm.Editor.Text = "Edited";
            vm.Payload = System.Windows.Data.Binding.DoNothing;
            PumpDispatcher(20);
            Assert.Equal("1.234,56", Read("Amount"));
            Assert.Equal("1234,56", Read("Plain"));
            vm.Fee = 9876.5m;
            Assert.Equal("9.876,50", Read("Amount"));
            Assert.Equal("9876,5", Read("Plain"));
            ((TextBlock)view.FindName("Amount")).Language = System.Windows.Markup.XmlLanguage.GetLanguage("en-US");
            PumpDispatcher(10);
            Assert.Equal("9,876.50", Read("Amount"));
            Assert.Equal("9876,5", Read("Plain"));
            Assert.Equal("Invalid", Read("Bad"));
            Assert.Equal("System.String[]", Read("Array"));
            Assert.Equal("display", Read("Custom"));
            Assert.Equal("Next", Read("Legacy"));
            Assert.Equal("Edited", Read("Dependency"));
            Assert.Equal("start", Read("Special"));
            vm.Payload = DependencyProperty.UnsetValue;
            Assert.Equal("Unavailable", Read("Special"));
            vm.Payload = DBNull.Value;
            Assert.Equal("Empty", Read("Special"));
        });
    }

    [Fact]
    public void A_pending_edit_survives_reparenting_but_never_moves_to_a_new_model()
    {
        var fixture = PrepareDirect("""
            <StackPanel>
              <TextBox x:Name="Draft" Text="{Bind Title, Mode=TwoWay, UpdateSourceTrigger=LostFocus}"/>
              <TextBlock x:Name="Snapshot" Text="{Bind Title, Mode=OneTime}"/>
            </StackPanel>
            """);
        fixture.AssertSuccess(2);
        RunOnSta(() =>
        {
            var (asm, view) = LoadLiveView(fixture);
            var type = asm.GetType("NativePrepareFixture.DirectVm", true)!;
            dynamic first = Activator.CreateInstance(type)!;
            dynamic second = Activator.CreateInstance(type)!;
            using var host = new System.Windows.Interop.HwndSource(new System.Windows.Interop.HwndSourceParameters("Draft") { WindowStyle = 0 });
            view.DataContext = first;
            host.RootVisual = view;
            PumpDispatcher(15);
            var draft = (TextBox)view.FindName("Draft");
            draft.SetCurrentValue(TextBox.TextProperty, "pending");
            host.RootVisual = null;
            draft.RaiseEvent(new RoutedEventArgs(UIElement.LostFocusEvent));
            host.RootVisual = view;
            Assert.Equal("pending", draft.Text);
            Assert.Equal("Hello", (string)first.Title);
            draft.RaiseEvent(new RoutedEventArgs(UIElement.LostFocusEvent));
            Assert.Equal("pending", (string)first.Title);
            draft.SetCurrentValue(TextBox.TextProperty, "private");
            host.RootVisual = null;
            second.Title = "untouched";
            view.DataContext = second;
            host.RootVisual = view;
            Assert.Equal("untouched", draft.Text);
            draft.RaiseEvent(new RoutedEventArgs(UIElement.LostFocusEvent));
            Assert.Equal("untouched", (string)second.Title);
            host.RootVisual = null;
            view.DataContext = first;
            second.Title = "fresh";
            view.DataContext = second;
            host.RootVisual = view;
            Assert.Equal("fresh", ((TextBlock)view.FindName("Snapshot")).Text);
        });
    }

    [Fact]
    public void Input_without_a_model_survives_reparenting_as_with_WPF()
    {
        var fixture = PrepareDirect("""
            <StackPanel>
              <TextBox x:Name="Draft" Text="{Bind Title, Mode=TwoWay}"/>
              <TextBox x:Name="Stock" Text="{Binding Title, Mode=TwoWay, UpdateSourceTrigger=PropertyChanged}"/>
            </StackPanel>
            """);
        fixture.AssertSuccess(1);
        RunOnSta(() =>
        {
            var (asm, view) = LoadLiveView(fixture);
            dynamic model = Activator.CreateInstance(asm.GetType("NativePrepareFixture.DirectVm", true)!)!;
            using var host = new System.Windows.Interop.HwndSource(new System.Windows.Interop.HwndSourceParameters("Empty") { WindowStyle = 0 });
            view.DataContext = null;
            host.RootVisual = view;
            PumpDispatcher(15);
            var editors = new[] { (TextBox)view.FindName("Draft"), (TextBox)view.FindName("Stock") };
            void Type(string text) { foreach (var editor in editors) editor.SetCurrentValue(TextBox.TextProperty, text); }
            void Expect(string text) { PumpDispatcher(15); foreach (var editor in editors) Assert.Equal(text, editor.Text); }

            Type("typed");
            host.RootVisual = null;
            host.RootVisual = view;
            Expect("typed");
            view.DataContext = model;
            Expect("Hello");
            view.DataContext = null;
            Expect("");
            Type("again");
            host.RootVisual = null;
            view.DataContext = model;
            view.DataContext = null;
            host.RootVisual = view;
            Expect("");
            Assert.Equal("Hello", (string)model.Title);
        });
    }

    [Fact]
    public void Init_only_targets_are_reported_at_the_binding()
    {
        PrepareParity("""
            <local:Tile Label="{Bind Title, Mode=OneWay}"/>
            """, """
            public class Tile : System.Windows.Controls.Control
            {
                public static readonly DependencyProperty LabelProperty = DependencyProperty.Register("Label", typeof(string), typeof(Tile));
                public string Label { get => (string)GetValue(LabelProperty); init => SetValue(LabelProperty, value); }
            }
            public class TransferVm : INotifyPropertyChanged
            {
                public string Title => "Title";
                public event PropertyChangedEventHandler? PropertyChanged;
            }
            """).AssertFailure("TX0215");
    }

    [Fact]
    public void Context_supplied_before_child_registration_works_without_loading_the_view()
    {
        var fixture = PrepareParity("""
            <Button x:Name="Reminder" Content="{Bind Title, Mode=OneTime}" IsEnabled="{Bind Ready}"/>
            """, """
            public class TransferVm : INotifyPropertyChanged
            {
                public static TransferVm Current { get; } = new();
                public string Title => "Laser level";
                public bool Ready { get; private set; }
                public void Activate() { Ready = true; PropertyChanged?.Invoke(this, new(nameof(Ready))); }
                public event PropertyChangedEventHandler? PropertyChanged;
            }
            """);
        fixture.AssertSuccess(2);
        RunOnSta(() =>
        {
            var (asm, _) = EmitAssembly(fixture);
            // As in ControlsSmoke.LoanPage, the context exists before the
            // binder attaches and before the child name has been registered.
            var view = ParseLiveView(asm, fixture.Result.PreparedXaml.Replace("<UserControl ",
                "<UserControl DataContext=\"{x:Static local:TransferVm.Current}\" "));
            var button = (Button)view.FindName("Reminder");
            Assert.False(view.IsLoaded);
            Assert.Equal("Laser level", button.Content);
            Assert.False(button.IsEnabled);
            ((dynamic)view.DataContext).Activate();
            Assert.True(button.IsEnabled);
        });
    }

    [Fact]
    public void Connected_editor_removed_before_loaded_releases_its_model_and_rebinds_on_return()
    {
        var fixture = PrepareDirect("""
            <TextBox x:Name="Edit" Text="{Bind Title, Mode=TwoWay, UpdateSourceTrigger=PropertyChanged}"/>
            """);
        fixture.AssertSuccess(1);
        RunOnSta(() =>
        {
            var (asm, view) = LoadLiveView(fixture);
            var type = asm.GetType("NativePrepareFixture.DirectVm", true)!;
            dynamic first = Activator.CreateInstance(type)!;
            dynamic next = Activator.CreateInstance(type)!;
            var editor = (TextBox)view.FindName("Edit");
            var panel = new Grid();
            using var host = new System.Windows.Interop.HwndSource(new System.Windows.Interop.HwndSourceParameters("Editor") { WindowStyle = 0 });
            host.RootVisual = panel;
            PumpDispatcher(20);

            panel.Children.Add(view);
            Assert.Same(host, PresentationSource.FromVisual(view));
            Assert.False(view.IsLoaded);
            view.DataContext = first;
            first.Title = "First";
            Assert.Equal("First", editor.Text);
            view.DataContext = next;
            Assert.Equal(0, (int)first.SubscriberCount);
            Assert.Equal(1, (int)next.SubscriberCount);
            editor.Text = "Next";
            Assert.Equal("Next", (string)next.Title);

            // The edit can finish before WPF delivers a single Loaded event.
            Assert.False(view.IsLoaded);
            panel.Children.Remove(view);
            Assert.Equal(0, (int)next.SubscriberCount);
            view.DataContext = first;
            editor.Text = "Detached";
            PumpDispatcher(20);
            Assert.Equal("First", (string)first.Title);
            Assert.Equal(0, (int)first.SubscriberCount);

            panel.Children.Add(view);
            PumpDispatcher(20);
            Assert.Equal("First", editor.Text);
            Assert.Equal(1, (int)first.SubscriberCount);
            view.DataContext = next;
            Assert.Equal("Next", editor.Text);
            Assert.Equal(0, (int)first.SubscriberCount);
            panel.Children.Remove(view);
            Assert.Equal(0, (int)next.SubscriberCount);
        });
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void Removing_the_view_inside_a_subscription_does_not_leave_a_live_handler(bool beforeMount)
    {
        var fixture = PrepareParity("""<TextBlock Text="{Bind Title}" />""", """
            public class TransferVm : INotifyPropertyChanged
            {
                public string Title => "Title";
                public System.Action? OnSubscribe { get; set; }
                public int Listeners => changed?.GetInvocationList().Length ?? 0;
                private PropertyChangedEventHandler? changed;
                public event PropertyChangedEventHandler? PropertyChanged
                {
                    add { OnSubscribe?.Invoke(); changed += value; }
                    remove { changed -= value; }
                }
            }
            """);
        fixture.AssertSuccess(1);
        RunOnSta(() =>
        {
            var (asm, view) = LoadLiveView(fixture);
            dynamic vm = Activator.CreateInstance(asm.GetType("NativePrepareFixture.TransferVm", true)!)!;
            var panel = new Grid();
            using var host = new System.Windows.Interop.HwndSource(new System.Windows.Interop.HwndSourceParameters("Editor") { WindowStyle = 0 });
            host.RootVisual = panel;
            PumpDispatcher(20);
            if (beforeMount) view.DataContext = vm;
            panel.Children.Add(view);
            Assert.False(view.IsLoaded);
            vm.OnSubscribe = new Action(() => panel.Children.Remove(view));
            if (!beforeMount) view.DataContext = vm;
            PumpDispatcher(20);
            Assert.Empty(panel.Children);
            Assert.Equal(0, (int)vm.Listeners);
        });
    }

    private static NativeFixture PrepareParity(string body, string model) =>
        NativeTestSchema.Prepare(body, dataType: "local:TransferVm", extraSource: ModelSource + "\n" + model,
            implicitProperties: true, implicitExtensions: true, directBindings: true);
}
