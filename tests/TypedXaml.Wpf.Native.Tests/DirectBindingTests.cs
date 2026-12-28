using System;
using System.IO;
using System.Linq;
using System.Reflection;
using System.Runtime.CompilerServices;
using System.Text.RegularExpressions;
using System.Threading;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Markup;
using System.Windows.Threading;
using Microsoft.CodeAnalysis;
using Microsoft.CodeAnalysis.CSharp;
using Xunit;

namespace TypedXaml.Wpf.Native.Tests;

public sealed partial class DirectBindingTests
{
    private const string ModelSource = """
        using System.Collections.ObjectModel;
        using System.ComponentModel;
        using System.Windows;
        namespace NativePrepareFixture;
        public readonly record struct MetricPoint(string Label, double Value);
        public sealed class Customer : INotifyPropertyChanged
        {
            private string name = "Ada";
            private bool isActive = true;
            private double score = 95.0;
            public int SubscriberCount => PropertyChanged?.GetInvocationList().Length ?? 0;
            public string Name { get => name; set { name = value; PropertyChanged?.Invoke(this, new(nameof(Name))); } }
            public bool IsActive { get => isActive; set { isActive = value; PropertyChanged?.Invoke(this, new(nameof(IsActive))); } }
            public double Score { get => score; set { score = value; PropertyChanged?.Invoke(this, new(nameof(Score))); } }
            public event PropertyChangedEventHandler? PropertyChanged;
        }
        public sealed class Order : INotifyPropertyChanged
        {
            private Customer? customer = new();
            public Customer? Customer { get => customer; set { customer = value; PropertyChanged?.Invoke(this, new(nameof(Customer))); } }
            public event PropertyChangedEventHandler? PropertyChanged;
        }
        public sealed class DirectVm : INotifyPropertyChanged
        {
            private string title = "Hello";
            private string query = "";
            private int count = 3;
            private double progress = 42.5;
            private bool canSave = true;
            private bool? isPinned = true;
            private Visibility bannerVisibility = Visibility.Visible;
            private Order? currentOrder = new();
            private Customer? selectedCustomer;
            private int selectedIndex;
            private System.DateTime? dueDate = new System.DateTime(2026, 6, 1);
            private bool isExpanded = true;
            private bool isDropdownOpen;
            private int? optionalRank;
            private double? optionalScore;
            private string _event = "Launch";
            public MetricPoint Metric => new("Speed", 42);
            public string InitOnlyCode { get; init; } = "INIT";

            public string Title { get => title; set { title = value; Raise(nameof(Title)); } }
            public string Query { get => query; set { query = value; Raise(nameof(Query)); } }
            public int Count { get => count; set { count = value; Raise(nameof(Count)); } }
            public double Progress { get => progress; set { progress = value; Raise(nameof(Progress)); } }
            public bool CanSave { get => canSave; set { canSave = value; Raise(nameof(CanSave)); } }
            public bool? IsPinned { get => isPinned; set { isPinned = value; Raise(nameof(IsPinned)); } }
            public Visibility BannerVisibility { get => bannerVisibility; set { bannerVisibility = value; Raise(nameof(BannerVisibility)); } }
            public Order? CurrentOrder { get => currentOrder; set { currentOrder = value; Raise(nameof(CurrentOrder)); } }
            public ObservableCollection<Customer> Customers { get; private set; } = new();
            public void ReplaceCustomers() { Customers = new(); Raise(nameof(Customers)); }
            public ObservableCollection<MetricPoint> Metrics { get; } = new();
            public Customer? SelectedCustomer { get => selectedCustomer; set { selectedCustomer = value; Raise(nameof(SelectedCustomer)); } }
            public int SelectedIndex { get => selectedIndex; set { selectedIndex = value; Raise(nameof(SelectedIndex)); } }
            public System.DateTime? DueDate { get => dueDate; set { dueDate = value; Raise(nameof(DueDate)); } }
            public bool IsExpanded { get => isExpanded; set { isExpanded = value; Raise(nameof(IsExpanded)); } }
            public bool IsDropdownOpen { get => isDropdownOpen; set { isDropdownOpen = value; Raise(nameof(IsDropdownOpen)); } }
            public int? OptionalRank { get => optionalRank; set { optionalRank = value; Raise(nameof(OptionalRank)); } }
            public double? OptionalScore { get => optionalScore; set { optionalScore = value; Raise(nameof(OptionalScore)); } }
            public string @event { get => _event; set { _event = value; Raise("event"); } }
            public int SubscriberCount => PropertyChanged?.GetInvocationList().Length ?? 0;
            public void RaiseAll() => PropertyChanged?.Invoke(this, new(""));
            public event PropertyChangedEventHandler? PropertyChanged;
            private void Raise(string name) => PropertyChanged?.Invoke(this, new(name));
        }
        """;

    [Fact]
    public void Direct_OneWay_bindings_strip_wpf_bindings_and_emit_zero_boxing_switch()
    {
        var fixture = PrepareDirect("""
            <StackPanel>
                <TextBlock Text="{Bind Title}" />
                <ProgressBar Value="{Bind Progress, Mode=OneWay}" />
                <Button IsEnabled="{Bind CanSave}" Visibility="{Bind BannerVisibility}" />
            </StackPanel>
            """);

        fixture.AssertSuccess(4);
        Assert.DoesNotContain("__WXSG_Binding_", fixture.Result.PreparedXaml);
        Assert.Contains("__TxDirectBinder_", fixture.Result.PreparedXaml);
        Assert.Contains("Attach=\"True\"", fixture.Result.PreparedXaml);
        Assert.Contains("case \"Title\":", fixture.Result.GeneratedSource);
        Assert.Contains("case \"Progress\":", fixture.Result.GeneratedSource);
        Assert.Contains("__target.Value = __value;", fixture.Result.GeneratedSource);
        Assert.Contains("__target.IsEnabled = __value;", fixture.Result.GeneratedSource);
        Assert.Contains("__target.Visibility = __value;", fixture.Result.GeneratedSource);
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void Nested_readers_share_only_without_interleaved_editor(bool writer)
    {
        var editor = writer
            ? """<TextBox x:Name="Edit" Text="{Bind CurrentOrder.Customer.Name, Mode=TwoWay, UpdateSourceTrigger=PropertyChanged, Debounce=200}" />"""
            : "";
        var fixture = PrepareDirect($$"""
            <StackPanel>
                <TextBlock x:Name="First" Text="{Bind CurrentOrder.Customer.Name}" />
                {{editor}}
                <TextBlock x:Name="Last" Text="{Bind CurrentOrder.Customer.Name}" />
            </StackPanel>
            """);
        fixture.AssertSuccess(writer ? 3 : 2);
        RunOnSta(() =>
        {
            var (asm, view) = LoadLiveView(fixture);
            dynamic vm = Activator.CreateInstance(asm.GetType("NativePrepareFixture.DirectVm", true)!)!;
            var first = (TextBlock)view.FindName("First");
            var last = (TextBlock)view.FindName("Last");
            view.DataContext = vm;
            dynamic old = vm.CurrentOrder.Customer;
            Assert.Equal(writer ? 3 : 1, (int)old.SubscriberCount);
            if (writer) ((TextBox)view.FindName("Edit")).Text = "pending";
            old.Name = "Morgan";
            Assert.Equal("Morgan", first.Text);
            Assert.Equal("Morgan", last.Text);
            vm.CurrentOrder.Customer = null;
            Assert.Equal(0, (int)old.SubscriberCount);
            vm.CurrentOrder.Customer = old;
            Assert.Equal("Morgan", last.Text);
            view.DataContext = null;
            Assert.Equal(0, (int)old.SubscriberCount);
        });
    }

    [Fact]
    public void Multi_hop_path_emits_intermediate_hop_subscriptions_and_null_guard()
    {
        var fixture = PrepareDirect("""
            <TextBlock Text="{Bind CurrentOrder.Customer.Name, FallbackValue='Unknown'}" />
            """);

        fixture.AssertSuccess(1);
        Assert.Contains("_hop_0_0", fixture.Result.GeneratedSource);
        Assert.Contains("_hop_0_1", fixture.Result.GeneratedSource);
        Assert.Contains("if (__v0 is null)", fixture.Result.GeneratedSource);
        Assert.Contains("Unknown", fixture.Result.GeneratedSource);
    }

    [Fact]
    public void Unsupported_bindings_fall_back_cleanly_to_stock_wpf_binding()
    {
        var fixture = PrepareDirect("""
            <StackPanel>
                <TextBlock Text="{Bind Title}" />
                <TextBox Text="{Bind Title, ValidatesOnDataErrors=True}" />
            </StackPanel>
            """);

        fixture.AssertSuccess(2);
        Assert.Contains("__TxDirectBinder_", fixture.Result.PreparedXaml);
        Assert.Contains("__WXSG_Binding_", fixture.Result.PreparedXaml);
    }

    [Fact]
    public void OneTime_direct_binding_does_not_subscribe_to_PropertyChanged()
    {
        var fixture = PrepareDirect("""
            <TextBlock Text="{Bind Title, Mode=OneTime}" />
            """);

        fixture.AssertSuccess(1);
        Assert.DoesNotContain("OnSourcePropertyChanged", fixture.Result.GeneratedSource);
        Assert.Contains("UpdateAll();", fixture.Result.GeneratedSource);
    }

    [Fact]
    public void TwoWay_direct_controls_write_back_through_their_own_events()
    {
        var fixture = PrepareDirect("""
            <StackPanel>
                <TextBox x:Name="TitleEditor" Text="{Bind Title}" />
                <CheckBox x:Name="Pin" IsChecked="{Bind IsPinned}" />
                <Slider x:Name="Level" Maximum="100" Value="{Bind Progress}" />
                <ListBox x:Name="People" ItemsSource="{Bind Customers}" SelectedItem="{Bind SelectedCustomer}" />
            </StackPanel>
            """);

        fixture.AssertSuccess(5);
        Assert.DoesNotContain("__WXSG_Binding_", fixture.Result.PreparedXaml);
        RunOnSta(() =>
        {
            var (asm, view) = LoadLiveView(fixture);
            dynamic vm = Activator.CreateInstance(asm.GetType("NativePrepareFixture.DirectVm", true)!)!;
            dynamic customer = Activator.CreateInstance(asm.GetType("NativePrepareFixture.Customer", true)!)!;
            vm.Customers.Add(customer);
            view.DataContext = vm;
            var editor = (TextBox)view.FindName("TitleEditor");
            editor.Text = "Changed";
            editor.RaiseEvent(new RoutedEventArgs(UIElement.LostFocusEvent) { Handled = true });
            Assert.Equal("Hello", (string)vm.Title);
            editor.RaiseEvent(new RoutedEventArgs(UIElement.LostFocusEvent));
            Assert.Equal("Changed", (string)vm.Title);
            var pin = (CheckBox)view.FindName("Pin");
            pin.IsChecked = false;
            Assert.False((bool)vm.IsPinned);
            pin.IsChecked = true;
            Assert.True((bool)vm.IsPinned);
            ((Slider)view.FindName("Level")).Value = 67;
            Assert.Equal(67d, (double)vm.Progress);
            ((ListBox)view.FindName("People")).SelectedIndex = 0;
            Assert.Same((object)customer, (object?)vm.SelectedCustomer);
        });
    }

    [Fact]
    public void TwoWay_TextBox_with_PropertyChanged_and_Debounce_emits_reusable_timer_and_stops_on_unsubscribe()
    {
        var fixture = PrepareDirect("""
            <StackPanel>
                <TextBox Text="{Bind Title, UpdateSourceTrigger=PropertyChanged}" />
                <TextBox Text="{Bind Query, Debounce=150}" />
            </StackPanel>
            """);

        fixture.AssertSuccess(2);
        Assert.DoesNotContain("__WXSG_Binding_", fixture.Result.PreparedXaml);
        Assert.Contains("TextBoxBase.TextChangedEvent", fixture.Result.GeneratedSource);
        Assert.Contains("DispatcherTimer", fixture.Result.GeneratedSource);
        Assert.Contains("FromMilliseconds(150)", fixture.Result.GeneratedSource);
        Assert.Contains(".Stop();", fixture.Result.GeneratedSource);
    }

    [Fact]
    public void DataTemplate_direct_bindings_emit_per_template_binder_with_disconnected_guard()
    {
        var fixture = PrepareDirect("""
            <ItemsControl ItemsSource="{Bind Customers}">
                <ItemsControl.ItemTemplate>
                    <DataTemplate DataType="{x:Type local:Customer}">
                        <StackPanel>
                            <TextBlock Text="{Bind Name}" />
                        </StackPanel>
                    </DataTemplate>
                </ItemsControl.ItemTemplate>
            </ItemsControl>
            """);

        fixture.AssertSuccess(2);
        Assert.DoesNotContain("__WXSG_Binding_", fixture.Result.PreparedXaml);
        Assert.Contains("__TxDirectTemplate_", fixture.Result.PreparedXaml);
        Assert.Contains("DisconnectedSource", fixture.Result.GeneratedSource);
        RunOnSta(() =>
        {
            var (assembly, view) = LoadLiveView(fixture);
            var list = Assert.IsType<ItemsControl>(view.Content);
            var row = Assert.IsType<StackPanel>(list.ItemTemplate.LoadContent());
            AssertQueuedCustomerName(assembly, row, Assert.IsType<TextBlock>(row.Children[0]));
        });
    }

    [Fact]
    public void Component_view_auto_infers_root_DataType_without_explicit_DataType_attribute()
    {
        const string componentSource = """
            using System;
            namespace TypedXaml.Wpf
            {
                [AttributeUsage(AttributeTargets.Class)]
                public sealed class ComponentAttribute : Attribute { }
            }
            namespace NativePrepareFixture
            {
                [TypedXaml.Wpf.Component]
                public partial class View
                {
                    public string Heading { get; set; } = "Auto-Inferred";
                }
            }
            """;

        var fixture = NativeTestSchema.Prepare("""
            <TextBlock Text="{Bind Heading}" />
            """, dataType: null, extraSource: componentSource,
            implicitProperties: true, implicitExtensions: true, directBindings: true);

        fixture.AssertSuccess(1);
        Assert.DoesNotContain("__WXSG_Binding_", fixture.Result.PreparedXaml);
        var (assembly, _) = EmitAssembly(fixture);
        RunOnSta(() =>
        {
            // Instantiate the component itself, as the BAML loader does for a class-backed root.
            var xaml = fixture.Result.PreparedXaml
                .Replace("<UserControl ", "<local:View ")
                .Replace("</UserControl>", "</local:View>");
            var view = ParseLiveView(assembly, xaml);
            var heading = Assert.IsType<TextBlock>(view.Content);
            Assert.Null(heading.GetBindingExpression(TextBlock.TextProperty));
            Assert.Equal("Auto-Inferred", heading.Text);
            view.DataContext = new object();
            Assert.Equal("Auto-Inferred", heading.Text);
        });
    }

    [Fact]
    public void Direct_inline_expressions_and_Visible_Not_emit_zero_MultiBinding_and_update_live()
    {
        var fixture = PrepareDirect("""
            <StackPanel>
                <TextBlock x:Name="StatusText" Text='{= Count > 0 ? $"{Count} active" : "Empty"}' />
                <Border x:Name="SaveBanner" Visibility="{Visible CanSave}" />
                <Button x:Name="BusyBtn" IsEnabled="{wx:Not CanSave}" />
                <ProgressBar x:Name="ScoreBar" Value="{Bind CurrentOrder.Customer.Score, Mode=OneWay, FallbackValue=12.5}" />
                <Button x:Name="ActiveBtn" IsEnabled="{Bind CurrentOrder.Customer.IsActive, FallbackValue=False}" />
            </StackPanel>
            """);

        fixture.AssertSuccess(5);
        Assert.DoesNotContain("__WXSG_Binding_", fixture.Result.PreparedXaml);
        Assert.DoesNotContain("MultiBinding", fixture.Result.GeneratedSource);
        Assert.Contains("case \"Count\":", fixture.Result.GeneratedSource);
        Assert.Contains("case \"CanSave\":", fixture.Result.GeneratedSource);
        Assert.Contains("12.5d", fixture.Result.GeneratedSource);
        Assert.Contains("false;", fixture.Result.GeneratedSource);

        RunOnSta(() =>
        {
            var (asm, view) = LoadLiveView(fixture);
            var vmType = asm.GetType("NativePrepareFixture.DirectVm", throwOnError: true)!;
            dynamic vm = Activator.CreateInstance(vmType)!;
            view.DataContext = vm;
            var window = new Window
            {
                Content = view,
                Width = 200,
                Height = 200,
                Left = -10000,
                Top = -10000,
                ShowInTaskbar = false,
                WindowStyle = WindowStyle.None,
                ShowActivated = false
            };
            try
            {
                window.Show();
                PumpDispatcher(20);

                var statusText = (TextBlock)view.FindName("StatusText")!;
                var saveBanner = (Border)view.FindName("SaveBanner")!;
                var busyBtn = (Button)view.FindName("BusyBtn")!;
                var scoreBar = (ProgressBar)view.FindName("ScoreBar")!;
                var activeBtn = (Button)view.FindName("ActiveBtn")!;

                Assert.Equal("3 active", statusText.Text);
                Assert.Equal(Visibility.Visible, saveBanner.Visibility);
                Assert.False(busyBtn.IsEnabled);
                Assert.Equal(95.0, scoreBar.Value);
                Assert.True(activeBtn.IsEnabled);

                vm.Count = 0;
                Assert.Equal("Empty", statusText.Text);

                vm.CanSave = false;
                Assert.Equal(Visibility.Collapsed, saveBanner.Visibility);
                Assert.True(busyBtn.IsEnabled);

                vm.CurrentOrder = null;
                Assert.Equal(12.5, scoreBar.Value);
                Assert.False(activeBtn.IsEnabled);
            }
            finally
            {
                window.Close();
                PumpDispatcher(20);
            }
        });
    }

    [Fact]
    public void Component_view_provides_member_completion_without_explicit_DataType()
    {
        const string componentSource = """
            using System;
            namespace TypedXaml.Wpf
            {
                [AttributeUsage(AttributeTargets.Class)]
                public sealed class ComponentAttribute : Attribute { }
            }
            namespace NativePrepareFixture
            {
                [TypedXaml.Wpf.Component]
                public partial class View : System.ComponentModel.INotifyPropertyChanged
                {
                    public string Heading { get; set; } = "Auto-Inferred";
                    public int Counter { get; set; }
                    public event System.ComponentModel.PropertyChangedEventHandler? PropertyChanged;
                }
            }
            """;

        var fixture = NativeTestSchema.Prepare("""
            <TextBlock Text="{Bind Heading}" />
            """, dataType: null, extraSource: componentSource,
            implicitProperties: true, implicitExtensions: true, directBindings: false);

        var caret = fixture.Input.Text.IndexOf("Heading", StringComparison.Ordinal);
        var completion = TypedXaml.Wpf.Core.Binding.WpfBindingMemberCompletion.Find(
            fixture.Input, fixture.Compilation, fixture.Options, false, caret,
            TestContext.Current.CancellationToken, implicitProperties: true, attributeName: false, implicitExtensions: true);

        Assert.NotNull(completion);
        Assert.Contains("Heading", completion.Members);
        Assert.Contains("Counter", completion.Members);
    }

    [Theory]
    [InlineData("UpdateSourceTrigger=PropertyChanged")]
    [InlineData("UpdateSourceTrigger=LostFocus")]
    [InlineData("Debounce=5000")]
    public void Rejected_direct_edits_preserve_the_source_and_allow_correction(string trigger)
    {
        var fixture = NativeTestSchema.Prepare($$"""
            <TextBox x:Name="Editor" Text="{Bind Code, Mode=TwoWay, {{trigger}}}" />
            """, dataType: "local:Draft", extraSource: """
            namespace NativePrepareFixture;
            public sealed class Draft
            {
                private string code = "original";
                public int Attempts { get; private set; }
                public string Code
                {
                    get => code;
                    set
                    {
                        Attempts++;
                        if (value == "*") throw new System.ArgumentException();
                        code = value;
                    }
                }
            }
            """, implicitProperties: true, implicitExtensions: true, directBindings: true);

        fixture.AssertSuccess(1);
        RunOnSta(() =>
        {
            var (asm, view) = LoadLiveView(fixture);
            dynamic draft = Activator.CreateInstance(asm.GetType("NativePrepareFixture.Draft", true)!)!;
            view.DataContext = draft;
            var editor = (TextBox)view.FindName("Editor");
            Assert.Null(editor.GetBindingExpression(TextBox.TextProperty));
            editor.Text = "*";
            editor.RaiseEvent(new RoutedEventArgs(UIElement.LostFocusEvent));
            Assert.Equal(1, (int)draft.Attempts);
            Assert.Equal("original", (string)draft.Code);
            editor.Text = "corrected";
            editor.RaiseEvent(new RoutedEventArgs(UIElement.LostFocusEvent));
            Assert.Equal(2, (int)draft.Attempts);
            Assert.Equal("corrected", (string)draft.Code);
        });
    }

    [Fact]
    public void TX0241_reports_authored_values_in_order_across_templates_and_preserves_generated_output()
    {
        const string body = """
            <StackPanel>
              <TextBlock Text = '{Bind Ti&#116;le}' />
              <TextBox Text="{Bind Title,
                            Mode=TwoWay}" />
              <ItemsControl>
                <ItemsControl.ItemTemplate>
                  <DataTemplate x:DataType="local:Customer"><TextBlock Text="{Bind Name}" /></DataTemplate>
                </ItemsControl.ItemTemplate>
              </ItemsControl>
              <TextBlock Text="{Bind Title, Mode=OneTime}" />
            </StackPanel>
            """;
        static NativeFixture Prepare(bool report) => NativeTestSchema.Prepare(body, dataType: "local:DirectVm",
            extraSource: ModelSource, implicitProperties: true, implicitExtensions: true,
            directBindings: true, directBindingsReport: report, directTwoWay: false);
        var fixture = Prepare(true);
        fixture.AssertSuccess(4);
        var disabled = Prepare(false);
        Assert.Empty(disabled.Result.BindingExplanations);
        Assert.DoesNotContain(disabled.Result.Diagnostics, item => item.Id == "TX0241");
        Assert.Equal(disabled.Result.PreparedXaml, fixture.Result.PreparedXaml);
        Assert.Equal(disabled.Result.GeneratedSource, fixture.Result.GeneratedSource);

        var explanations = fixture.Result.BindingExplanations;
        Assert.Equal(new[] { "direct-one-way", "two-way-disabled", "direct-one-way", "direct-one-time" },
            explanations.Select(item => item.ReasonCode));
        Assert.Equal(new[] { "Direct", "WPF", "Direct", "Direct" }, explanations.Select(item => item.Engine));
        Assert.Contains("TypedXamlDirectTwoWayBindings", explanations[1].Suggestion);
        Assert.Null(explanations[0].Suggestion);
        var text = fixture.Input.Text;
        var values = explanations.Select(item => text.Substring(item.Span.Start, item.Span.Length)).ToArray();
        Assert.Equal("{Bind Ti&#116;le}", values[0]);
        Assert.StartsWith("{Bind Title,", values[1]);
        Assert.EndsWith("Mode=TwoWay}", values[1]);
        Assert.Equal(explanations[1].Location.Start.Line + 1, explanations[1].Location.End.Line);
        Assert.Equal("{Bind Name}", values[2]);
        Assert.Equal("{Bind Title, Mode=OneTime}", values[3]);
        var diagnostics = fixture.Result.Diagnostics.Where(item => item.Id == "TX0241").Skip(1).ToArray();
        Assert.Equal(explanations.Select(item => item.Message), diagnostics.Select(item => item.Message));
        Assert.Equal(explanations.Select(item => item.Span), diagnostics.Select(item => fixture.Result.DiagnosticSpans[item]));
    }

    [Fact]
    public void Extended_TwoWay_controls_and_coverage_report_TX0241_work_end_to_end()
    {
        var fixture = NativeTestSchema.Prepare("""
            <StackPanel>
                <DatePicker x:Name="Picker" SelectedDate="{Bind DueDate}" />
                <ComboBox x:Name="Combo" ItemsSource="{Bind Customers}" SelectedIndex="{Bind SelectedIndex}" />
                <Expander x:Name="DetailsExpander" IsExpanded="{Bind IsExpanded}" />
                <Popup x:Name="DropPopup" IsOpen="{Bind IsDropdownOpen}" />
                <TextBox Text="{Bind Title, ValidatesOnDataErrors=True}" />
            </StackPanel>
            """, dataType: "local:DirectVm", extraSource: ModelSource,
            implicitProperties: true, implicitExtensions: true, directBindings: true, directBindingsReport: true);

        fixture.AssertSuccess(6);
        var reports = fixture.Result.Diagnostics.Where(d => d.Id == "TX0241").ToArray();
        Assert.Equal(7, reports.Length);
        Assert.All(reports, item => Assert.False(item.IsError));
        var report = reports[0];
        Assert.Contains("[direct-two-way]", reports[1].Message);
        Assert.Contains("IsOpen binding.", reports[5].Message);
        Assert.Contains("[validation]", reports[6].Message);
        Assert.Contains("ValidatesOnDataErrors", reports[6].Message);
        Assert.All(reports.Skip(1), item => Assert.True(item.Line > 1));
        Assert.Contains("4/6", report.Message);
        Assert.Contains("2 fell back", report.Message);

        RunOnSta(() =>
        {
            var (asm, view) = LoadLiveView(fixture);
            var vmType = asm.GetType("NativePrepareFixture.DirectVm", throwOnError: true)!;
            var customerType = asm.GetType("NativePrepareFixture.Customer", throwOnError: true)!;
            dynamic vm = Activator.CreateInstance(vmType)!;
            vm.Customers.Add((dynamic)Activator.CreateInstance(customerType)!);
            vm.Customers.Add((dynamic)Activator.CreateInstance(customerType)!);

            view.DataContext = vm;
            var window = new Window
            {
                Content = view,
                Width = 300,
                Height = 300,
                Left = -10000,
                Top = -10000,
                ShowInTaskbar = false,
                WindowStyle = WindowStyle.None,
                ShowActivated = false
            };
            try
            {
                window.Show();
                PumpDispatcher(20);

                var picker = (DatePicker)view.FindName("Picker")!;
                var combo = (ComboBox)view.FindName("Combo")!;
                var expander = (Expander)view.FindName("DetailsExpander")!;

                Assert.Equal(new DateTime(2026, 6, 1), picker.SelectedDate);
                Assert.True(expander.IsExpanded);

                picker.SelectedDate = new DateTime(2026, 12, 25);
                Assert.Equal(new DateTime(2026, 12, 25), (DateTime?)vm.DueDate);

                Assert.Null(combo.GetBindingExpression(ComboBox.SelectedIndexProperty));
                Assert.Null(combo.GetBindingExpression(ItemsControl.ItemsSourceProperty));
                combo.SetCurrentValue(ComboBox.SelectedIndexProperty, 1);
                Assert.Equal(1, (int)vm.SelectedIndex);
                var selected = combo.SelectedItem;
                vm.Customers.Insert(0, (dynamic)Activator.CreateInstance(customerType)!);
                PumpDispatcher(20);
                Assert.Same(selected, combo.SelectedItem);
                Assert.Equal(2, (int)vm.SelectedIndex);
                vm.Customers.Move(2, 0);
                PumpDispatcher(20);
                Assert.Same(selected, combo.SelectedItem);
                Assert.Equal(0, (int)vm.SelectedIndex);

                expander.IsExpanded = false;
                Assert.False((bool)vm.IsExpanded);
            }
            finally
            {
                window.Close();
                PumpDispatcher(20);
            }
        });
    }

    [Fact]
    public void TabControl_switch_detaches_and_reattaches_direct_binder_cleanly()
    {
        var fixture = PrepareDirect("""
            <TextBlock x:Name="TitleBlock" Text="{Bind Title}" />
            """);

        fixture.AssertSuccess(1);

        RunOnSta(() =>
        {
            var (asm, view) = LoadLiveView(fixture);
            var vmType = asm.GetType("NativePrepareFixture.DirectVm", throwOnError: true)!;
            dynamic vm = Activator.CreateInstance(vmType)!;
            view.DataContext = vm;

            var tabs = new TabControl();
            tabs.Items.Add(new TabItem { Header = "One", Content = view });
            tabs.Items.Add(new TabItem { Header = "Two", Content = new TextBlock { Text = "Other" } });

            var window = new Window
            {
                Content = tabs,
                Width = 200,
                Height = 200,
                Left = -10000,
                Top = -10000,
                ShowInTaskbar = false,
                WindowStyle = WindowStyle.None,
                ShowActivated = false
            };
            try
            {
                window.Show();
                PumpDispatcher(20);
                var titleBlock = (TextBlock)view.FindName("TitleBlock")!;
                Assert.Equal("Hello", titleBlock.Text);

                // Switch away -> PresentationSource detaches
                tabs.SelectedIndex = 1;
                PumpDispatcher(20);
                vm.Title = "ChangedWhileHidden";

                // Switch back -> PresentationSource re-attaches & syncs immediately
                tabs.SelectedIndex = 0;
                PumpDispatcher(20);
                Assert.Equal("ChangedWhileHidden", titleBlock.Text);

                vm.Title = "LiveAgain";
                Assert.Equal("LiveAgain", titleBlock.Text);
            }
            finally
            {
                window.Close();
                PumpDispatcher(20);
            }
        });
    }

    [Fact]
    public void Adversarial_nullable_TargetNullValue_init_only_xNull_and_multihop_downstream_unsubscribe()
    {
        var fixture = PrepareDirect("""
            <StackPanel>
                <TextBlock x:Name="RankBlock" Text="{Bind OptionalRank, TargetNullValue='N/A'}" />
                <TextBlock x:Name="ScoreBlock" Text="{Bind OptionalScore, StringFormat='N1', TargetNullValue='None'}" />
                <TextBlock x:Name="HopBlock" Text="{Bind CurrentOrder.Customer.Name, FallbackValue='Unknown'}" />
                <TextBox x:Name="InitBox" Text="{Bind InitOnlyCode, Mode=OneWay}" />
                <TextBlock x:Name="XNullBlock" Text="{Bind Title, TargetNullValue={x:Null}}" />
            </StackPanel>
            """);

        fixture.AssertSuccess(5);
        Assert.DoesNotContain("\"{x:Null}\"", fixture.Result.GeneratedSource);

        RunOnSta(() =>
        {
            var (asm, view) = LoadLiveView(fixture);
            var vmType = asm.GetType("NativePrepareFixture.DirectVm", throwOnError: true)!;
            dynamic vm = Activator.CreateInstance(vmType)!;
            view.DataContext = vm;

            var window = new Window
            {
                Content = view,
                Width = 200,
                Height = 200,
                Left = -10000,
                Top = -10000,
                ShowInTaskbar = false,
                WindowStyle = WindowStyle.None,
                ShowActivated = false
            };
            try
            {
                window.Show();
                PumpDispatcher(20);

                var rankBlock = (TextBlock)view.FindName("RankBlock")!;
                var scoreBlock = (TextBlock)view.FindName("ScoreBlock")!;
                var hopBlock = (TextBlock)view.FindName("HopBlock")!;

                // Nullable<T> + TargetNullValue & StringFormat + TargetNullValue
                Assert.Equal("N/A", rankBlock.Text);
                Assert.Equal("None", scoreBlock.Text);
                vm.OptionalRank = 7;
                vm.OptionalScore = 4.5;
                Assert.Equal("7", rankBlock.Text);
                Assert.Contains("4", scoreBlock.Text);
                vm.OptionalRank = null;
                vm.OptionalScore = null;
                Assert.Equal("N/A", rankBlock.Text);
                Assert.Equal("None", scoreBlock.Text);

                // Multi-hop null must unsubscribe downstream Customer so later mutations do NOT overwrite FallbackValue
                dynamic oldCustomer = vm.CurrentOrder.Customer;
                Assert.Equal("Ada", hopBlock.Text);
                vm.CurrentOrder = null;
                Assert.Equal("Unknown", hopBlock.Text);
                oldCustomer.Name = "StaleGhost";
                Assert.Equal("Unknown", hopBlock.Text);
            }
            finally
            {
                window.Close();
                PumpDispatcher(20);
            }
        });
    }

    [Fact]
    public void Adversarial_caret_preservation_NewItemPlaceholder_and_cross_thread_dispatch()
    {
        var fixture = PrepareDirect("""
            <StackPanel>
                <TextBlock x:Name="TitleBlock" Text="{Bind Title}" />
                <TextBox x:Name="EditBox" Text="{Bind Title, UpdateSourceTrigger=PropertyChanged}" />
                <ListBox x:Name="CustomerBox" SelectedItem="{Bind SelectedCustomer}" />
            </StackPanel>
            """);

        fixture.AssertSuccess(3);
        Assert.Contains("string.Equals(__target.Text, __nextText", fixture.Result.GeneratedSource);

        RunOnSta(() =>
        {
            var (asm, view) = LoadLiveView(fixture);
            var vmType = asm.GetType("NativePrepareFixture.DirectVm", throwOnError: true)!;
            dynamic vm = Activator.CreateInstance(vmType)!;
            view.DataContext = vm;

            var window = new Window
            {
                Content = view,
                Width = 200,
                Height = 200,
                Left = -10000,
                Top = -10000,
                ShowInTaskbar = false,
                WindowStyle = WindowStyle.None,
                ShowActivated = false
            };
            try
            {
                window.Show();
                PumpDispatcher(20);

                var titleBlock = (TextBlock)view.FindName("TitleBlock")!;
                var editBox = (TextBox)view.FindName("EditBox")!;
                var customerBox = (ListBox)view.FindName("CustomerBox")!;

                // 1. Caret position preserved on PropertyChanged("") when text is unchanged
                editBox.CaretIndex = 3;
                vm.RaiseAll();
                Assert.Equal(3, editBox.CaretIndex);

                // 2. Selecting CollectionView.NewItemPlaceholder does NOT throw InvalidCastException
                var placeholder = System.Windows.Data.CollectionView.NewItemPlaceholder;
                customerBox.Items.Add(placeholder);
                customerBox.SelectedItem = placeholder;
                Assert.Null((object?)vm.SelectedCustomer);

                // 3. Cross-thread PropertyChanged marshals safely onto the WPF Dispatcher
                var done = new ManualResetEventSlim();
                System.Threading.Tasks.Task.Run(() =>
                {
                    vm.Title = "FromBackgroundThread";
                    done.Set();
                });
                Assert.True(done.Wait(2000));
                PumpDispatcher(40);
                Assert.Equal("FromBackgroundThread", titleBlock.Text);
            }
            finally
            {
                window.Close();
                PumpDispatcher(20);
            }
        });
    }

    [Fact]
    public void Adversarial_keyword_property_and_FrameworkContentElement_Run_update_live()
    {
        var fixture = PrepareDirect("""
            <StackPanel>
                <TextBlock x:Name="KwBlock" Text="{Bind event}" />
                <TextBox x:Name="KwBox" Text="{Bind event, UpdateSourceTrigger=PropertyChanged}" />
                <TextBlock><Run x:Name="InlineRun" Text="{Bind Title, Mode=OneWay}" /></TextBlock>
            </StackPanel>
            """);

        fixture.AssertSuccess(3);
        Assert.DoesNotContain("__WXSG_Binding_", fixture.Result.PreparedXaml);
        Assert.Contains("__src.@event", fixture.Result.GeneratedSource);

        RunOnSta(() =>
        {
            var (asm, view) = LoadLiveView(fixture);
            var vmType = asm.GetType("NativePrepareFixture.DirectVm", throwOnError: true)!;
            dynamic vm = Activator.CreateInstance(vmType)!;
            view.DataContext = vm;

            var window = new Window
            {
                Content = view,
                Width = 200,
                Height = 200,
                Left = -10000,
                Top = -10000,
                ShowInTaskbar = false,
                WindowStyle = WindowStyle.None,
                ShowActivated = false
            };
            try
            {
                window.Show();
                PumpDispatcher(20);

                var kwBlock = (TextBlock)view.FindName("KwBlock")!;
                var kwBox = (TextBox)view.FindName("KwBox")!;
                var run = (System.Windows.Documents.Run)view.FindName("InlineRun")!;

                Assert.Equal("Launch", kwBlock.Text);
                Assert.Equal("Hello", run.Text);

                kwBox.Text = "Orbit";
                Assert.Equal("Orbit", kwBlock.Text);

                vm.Title = "UpdatedRun";
                Assert.Equal("UpdatedRun", run.Text);
            }
            finally
            {
                window.Close();
                PumpDispatcher(20);
            }
        });
    }

    [Fact]
    public void Adversarial_record_struct_DataTemplate_renders_live_without_CS1061()
    {
        var fixture = PrepareDirect("""
            <ItemsControl x:Name="MetricList" ItemsSource="{Bind Metrics}">
                <ItemsControl.ItemTemplate>
                    <DataTemplate DataType="{x:Type local:MetricPoint}">
                        <StackPanel>
                            <TextBlock x:Name="MetricLabel" Text="{Bind Label, Mode=OneTime}" />
                            <ProgressBar x:Name="MetricBar" Value="{Bind Value, Mode=OneTime}" />
                        </StackPanel>
                    </DataTemplate>
                </ItemsControl.ItemTemplate>
            </ItemsControl>
            """);

        fixture.AssertSuccess(3);
        Assert.DoesNotContain("__WXSG_Binding_", fixture.Result.PreparedXaml);

        RunOnSta(() =>
        {
            var (asm, view) = LoadLiveView(fixture);
            var vmType = asm.GetType("NativePrepareFixture.DirectVm", throwOnError: true)!;
            var metricType = asm.GetType("NativePrepareFixture.MetricPoint", throwOnError: true)!;
            dynamic vm = Activator.CreateInstance(vmType)!;
            vm.Metrics.Add((dynamic)Activator.CreateInstance(metricType, "CPU", 73.5)!);

            view.DataContext = vm;
            var window = new Window
            {
                Content = view,
                Width = 200,
                Height = 200,
                Left = -10000,
                Top = -10000,
                ShowInTaskbar = false,
                WindowStyle = WindowStyle.None,
                ShowActivated = false
            };
            try
            {
                window.Show();
                PumpDispatcher(20);

                var list = (ItemsControl)view.FindName("MetricList")!;
                var container = (ContentPresenter)list.ItemContainerGenerator.ContainerFromIndex(0);
                container.ApplyTemplate();
                var label = (TextBlock)list.ItemTemplate.FindName("MetricLabel", container)!;
                var bar = (ProgressBar)list.ItemTemplate.FindName("MetricBar", container)!;
                Assert.Equal("CPU", label.Text);
                Assert.Equal(73.5, bar.Value);
            }
            finally
            {
                window.Close();
                PumpDispatcher(20);
            }
        });
    }

    [Fact]
    public void Adversarial_nullable_non_string_TargetNullValue_and_explicit_Default_mode_and_trigger()
    {
        var fixture = PrepareDirect("""
            <StackPanel>
                <CheckBox x:Name="NullCheck" IsChecked="{Bind IsPinned, Mode=OneWay, TargetNullValue=False}" />
                <TextBlock x:Name="DefaultModeText" Text="{Bind Title, Mode=Default}" />
                <TextBox x:Name="DefaultTriggerBox" Text="{Bind Title, Mode=Default, UpdateSourceTrigger=Default}" />
            </StackPanel>
            """);

        fixture.AssertSuccess(3);
        Assert.DoesNotContain("__WXSG_Binding_", fixture.Result.PreparedXaml);

        RunOnSta(() =>
        {
            var (asm, view) = LoadLiveView(fixture);
            var vmType = asm.GetType("NativePrepareFixture.DirectVm", throwOnError: true)!;
            dynamic vm = Activator.CreateInstance(vmType)!;
            vm.IsPinned = null;
            view.DataContext = vm;

            var window = new Window
            {
                Content = view,
                Width = 200,
                Height = 200,
                Left = -10000,
                Top = -10000,
                ShowInTaskbar = false,
                WindowStyle = WindowStyle.None,
                ShowActivated = false
            };
            try
            {
                window.Show();
                PumpDispatcher(20);

                var check = (CheckBox)view.FindName("NullCheck")!;
                var text = (TextBlock)view.FindName("DefaultModeText")!;
                var editor = (TextBox)view.FindName("DefaultTriggerBox")!;
                Assert.Equal(false, check.IsChecked);
                Assert.Equal("Hello", text.Text);
                editor.Text = "Submitted";
                Assert.Equal("Hello", (string)vm.Title);
                editor.RaiseEvent(new RoutedEventArgs(UIElement.LostFocusEvent));
                Assert.Equal("Submitted", (string)vm.Title);
                Assert.Equal("Submitted", text.Text);

                vm.IsPinned = true;
                Assert.Equal(true, check.IsChecked);
                vm.IsPinned = null;
                Assert.Equal(false, check.IsChecked);
            }
            finally
            {
                window.Close();
                PumpDispatcher(20);
            }
        });
    }

    [Fact]
    public void Adversarial_NaN_fallback_and_Debounce_flushes_immediately_on_LostFocus()
    {
        var fixture = PrepareDirect("""
            <StackPanel>
                <Border x:Name="SizedBorder" Width="{Bind CurrentOrder.Customer.Score, FallbackValue=NaN}" />
                <TextBox x:Name="FlushBox" Text="{Bind Query, Debounce=5000}" />
            </StackPanel>
            """);

        fixture.AssertSuccess(2);
        Assert.DoesNotContain("__WXSG_Binding_", fixture.Result.PreparedXaml);
        Assert.Contains("double.NaN", fixture.Result.GeneratedSource);

        RunOnSta(() =>
        {
            var (asm, view) = LoadLiveView(fixture);
            var vmType = asm.GetType("NativePrepareFixture.DirectVm", throwOnError: true)!;
            dynamic vm = Activator.CreateInstance(vmType)!;
            vm.CurrentOrder = null;
            view.DataContext = vm;

            var window = new Window
            {
                Content = view,
                Width = 200,
                Height = 200,
                Left = -10000,
                Top = -10000,
                ShowInTaskbar = false,
                WindowStyle = WindowStyle.None,
                ShowActivated = false
            };
            try
            {
                window.Show();
                PumpDispatcher(20);

                var border = (Border)view.FindName("SizedBorder")!;
                var flushBox = (TextBox)view.FindName("FlushBox")!;

                // 1. FallbackValue=NaN sets Border.Width = double.NaN
                Assert.True(double.IsNaN(border.Width));

                // 2. Debounce=5000 doesn't write immediately, but LostFocus flushes synchronously!
                flushBox.Text = "urgent-save";
                Assert.Equal("", (string)vm.Query);
                flushBox.RaiseEvent(new RoutedEventArgs(UIElement.LostFocusEvent));
                Assert.Equal("urgent-save", (string)vm.Query);
            }
            finally
            {
                window.Close();
                PumpDispatcher(20);
            }
        });
    }

    [Fact]
    public void Adversarial_HierarchicalDataTemplate_direct_binder_emits_and_runs_in_TreeView()
    {
        var fixture = PrepareDirect("""
            <TreeView ItemsSource="{Bind Customers}">
                <TreeView.ItemTemplate>
                    <HierarchicalDataTemplate DataType="{x:Type local:Customer}">
                        <TextBlock Text="{Bind Name}" />
                    </HierarchicalDataTemplate>
                </TreeView.ItemTemplate>
            </TreeView>
            """);

        fixture.AssertSuccess(2);
        Assert.DoesNotContain("__WXSG_Binding_", fixture.Result.PreparedXaml);
        Assert.Contains("__TxDirectTemplate_", fixture.Result.PreparedXaml);
        RunOnSta(() =>
        {
            var (assembly, view) = LoadLiveView(fixture);
            var tree = Assert.IsType<TreeView>(view.Content);
            var label = Assert.IsType<TextBlock>(tree.ItemTemplate.LoadContent());
            AssertQueuedCustomerName(assembly, label, label);
        });
    }

    private static void AssertQueuedCustomerName(Assembly assembly, FrameworkElement row, TextBlock label)
    {
        dynamic customer = Activator.CreateInstance(assembly.GetType("NativePrepareFixture.Customer", true)!)!;
        using var host = new System.Windows.Interop.HwndSource(
            new System.Windows.Interop.HwndSourceParameters("Live customer") { WindowStyle = 0 }) { RootVisual = row };
        row.DataContext = customer;
        Assert.Null(label.GetBindingExpression(TextBlock.TextProperty));
        Assert.Equal("Ada", label.Text);
        System.Threading.Tasks.Task.Run(() => { customer.Name = "Morgan"; }).GetAwaiter().GetResult();
        Assert.Equal("Ada", label.Text);
        row.Dispatcher.Invoke(() => { }, DispatcherPriority.ApplicationIdle);
        Assert.Equal("Morgan", label.Text);
        // WPF suppresses DataContextChanged for the recycling sentinel. Removing
        // the presentation source must retire the queued notification independently.
        System.Threading.Tasks.Task.Run(() => { customer.Name = "Retired"; }).GetAwaiter().GetResult();
        row.DataContext = System.Windows.Data.BindingOperations.DisconnectedSource;
        host.RootVisual = null;
        Assert.Equal(0, (int)customer.SubscriberCount);
        row.Dispatcher.Invoke(() => { }, DispatcherPriority.ApplicationIdle);
        Assert.Equal("Morgan", label.Text);
    }

    [Fact]
    public void Adversarial_debounced_TextBox_cancels_pending_timer_on_programmatic_VM_update_and_implicit_Resource_DataTemplate_works()
    {
        var fixture = PrepareDirect("""
            <StackPanel>
                <StackPanel.Resources>
                    <DataTemplate DataType="{x:Type local:Customer}">
                        <TextBlock x:Name="ImplicitRow" Text="{Bind Name}" />
                    </DataTemplate>
                </StackPanel.Resources>
                <TextBox x:Name="QueryBox" Text="{Bind Query, Debounce=80}" />
                <ContentControl x:Name="CustomerHost" Content="{Bind SelectedCustomer}" />
            </StackPanel>
            """);

        fixture.AssertSuccess(3);
        Assert.DoesNotContain("__WXSG_Binding_", fixture.Result.PreparedXaml);
        Assert.Contains("__TxDirectTemplate_", fixture.Result.PreparedXaml);

        RunOnSta(() =>
        {
            var (asm, view) = LoadLiveView(fixture);
            var vmType = asm.GetType("NativePrepareFixture.DirectVm", throwOnError: true)!;
            var customerType = asm.GetType("NativePrepareFixture.Customer", throwOnError: true)!;
            dynamic vm = Activator.CreateInstance(vmType)!;
            dynamic c = Activator.CreateInstance(customerType)!;
            c.Name = "ImplicitAda";
            vm.SelectedCustomer = c;
            view.DataContext = vm;

            var window = new Window
            {
                Content = view,
                Width = 200,
                Height = 200,
                Left = -10000,
                Top = -10000,
                ShowInTaskbar = false,
                WindowStyle = WindowStyle.None,
                ShowActivated = false
            };
            try
            {
                window.Show();
                PumpDispatcher(20);

                var queryBox = (TextBox)view.FindName("QueryBox")!;
                // 1. User types "stale", then before 80ms debounce fires, VM resets Query = "reset-by-vm"
                queryBox.Text = "stale";
                vm.Query = "reset-by-vm";
                PumpDispatcher(130);
                // Pending timer was cancelled -> VM must NOT be overwritten with "stale"!
                Assert.Equal("reset-by-vm", (string)vm.Query);
                Assert.Equal("reset-by-vm", queryBox.Text);

                // 2. Implicit DataTemplate in Resources renders live and updates via __TxDirectTemplate_*
                var host = (ContentControl)view.FindName("CustomerHost")!;
                host.ApplyTemplate();
                var presenter = (ContentPresenter)System.Windows.Media.VisualTreeHelper.GetChild(host, 0);
                presenter.ApplyTemplate();
                var row = (TextBlock)System.Windows.Media.VisualTreeHelper.GetChild(presenter, 0);
                Assert.Equal("ImplicitAda", row.Text);
                c.Name = "ImplicitGrace";
                Assert.Equal("ImplicitGrace", row.Text);
            }
            finally
            {
                window.Close();
                PumpDispatcher(20);
            }
        });
    }

    [Fact]
    public void Adversarial_ComboBox_SelectedItem_before_ItemsSource_preserves_initial_selection()
    {
        var fixture = PrepareDirect("""
            <ComboBox x:Name="CustomerCombo" SelectedItem="{Bind SelectedCustomer}" ItemsSource="{Bind Customers}" />
            """);

        fixture.AssertSuccess(2);
        Assert.DoesNotContain("__WXSG_Binding_", fixture.Result.PreparedXaml);

        RunOnSta(() =>
        {
            var (asm, view) = LoadLiveView(fixture);
            var vmType = asm.GetType("NativePrepareFixture.DirectVm", throwOnError: true)!;
            var customerType = asm.GetType("NativePrepareFixture.Customer", throwOnError: true)!;
            dynamic vm = Activator.CreateInstance(vmType)!;
            dynamic c1 = Activator.CreateInstance(customerType)!;
            c1.Name = "Ada";
            dynamic c2 = Activator.CreateInstance(customerType)!;
            c2.Name = "Grace";
            vm.Customers.Add(c1);
            vm.Customers.Add(c2);
            vm.SelectedCustomer = c2;
            view.DataContext = vm;

            var window = new Window
            {
                Content = view,
                Width = 200,
                Height = 100,
                Left = -10000,
                Top = -10000,
                ShowInTaskbar = false,
                WindowStyle = WindowStyle.None,
                ShowActivated = false
            };
            try
            {
                window.Show();
                PumpDispatcher(20);

                var combo = (ComboBox)view.FindName("CustomerCombo")!;
                Assert.Same((object)c2, combo.SelectedItem);
                Assert.Same((object)c2, (object?)vm.SelectedCustomer);

                vm.ReplaceCustomers();
                PumpDispatcher(20);
                Assert.Null(combo.SelectedItem);
                Assert.Null((object?)vm.SelectedCustomer);
            }
            finally
            {
                window.Close();
                PumpDispatcher(20);
            }
        });
    }

    [Fact]
    public void Live_Wpf_OneWay_MultiHop_TwoWay_Debounce_and_DataTemplate_update_end_to_end()
    {
        var fixture = PrepareDirect("""
            <StackPanel>
                <TextBlock x:Name="TitleBlock" Text="{Bind Title}" />
                <TextBlock x:Name="HopBlock" Text="{Bind CurrentOrder.Customer.Name, FallbackValue='Unknown'}" />
                <ProgressBar x:Name="Bar" Value="{Bind Progress, Mode=OneWay}" />
                <TextBox x:Name="LiveBox" Text="{Bind Title, UpdateSourceTrigger=PropertyChanged}" />
                <TextBox x:Name="DebounceBox" Text="{Bind Query, Debounce=50}" />
                <CheckBox x:Name="PinCheck" IsChecked="{Bind IsPinned}" />
                <Slider x:Name="ProgressSlider" Value="{Bind Progress}" Minimum="0" Maximum="100" />
                <ItemsControl x:Name="CustomerList" ItemsSource="{Bind Customers}">
                    <ItemsControl.ItemTemplate>
                        <DataTemplate DataType="{x:Type local:Customer}">
                            <StackPanel>
                                <TextBlock x:Name="RowName" Text="{Bind Name}" />
                            </StackPanel>
                        </DataTemplate>
                    </ItemsControl.ItemTemplate>
                </ItemsControl>
            </StackPanel>
            """);

        fixture.AssertSuccess(9);
        Assert.DoesNotContain("__WXSG_Binding_", fixture.Result.PreparedXaml);

        RunOnSta(() =>
        {
            var (asm, view) = LoadLiveView(fixture);
            var vmType = asm.GetType("NativePrepareFixture.DirectVm", throwOnError: true)!;
            var customerType = asm.GetType("NativePrepareFixture.Customer", throwOnError: true)!;
            dynamic vm = Activator.CreateInstance(vmType)!;
            dynamic c1 = Activator.CreateInstance(customerType)!;
            c1.Name = "Grace";
            vm.Customers.Add(c1);

            view.DataContext = vm;
            var window = new Window
            {
                Content = view,
                Width = 300,
                Height = 300,
                Left = -10000,
                Top = -10000,
                ShowInTaskbar = false,
                WindowStyle = WindowStyle.None,
                ShowActivated = false
            };
            try
            {
                window.Show();
                PumpDispatcher(20);

                var titleBlock = (TextBlock)view.FindName("TitleBlock")!;
                var hopBlock = (TextBlock)view.FindName("HopBlock")!;
                var bar = (ProgressBar)view.FindName("Bar")!;
                var liveBox = (TextBox)view.FindName("LiveBox")!;
                var debounceBox = (TextBox)view.FindName("DebounceBox")!;
                var pinCheck = (CheckBox)view.FindName("PinCheck")!;
                var slider = (Slider)view.FindName("ProgressSlider")!;
                var list = (ItemsControl)view.FindName("CustomerList")!;

                // Initial OneWay & Multi-hop sync
                Assert.Equal("Hello", titleBlock.Text);
                Assert.Equal("Ada", hopBlock.Text);
                Assert.Equal(42.5, bar.Value);
                Assert.Equal(true, pinCheck.IsChecked);

                // Live OneWay + Multi-hop mutation + null fallback
                vm.Title = "Updated";
                Assert.Equal("Updated", titleBlock.Text);
                Assert.Equal("Updated", liveBox.Text);

                vm.CurrentOrder.Customer.Name = "Linus";
                Assert.Equal("Linus", hopBlock.Text);
                vm.CurrentOrder = null;
                Assert.Equal("Unknown", hopBlock.Text);

                // Live TwoWay: TextBox (PropertyChanged), CheckBox, Slider
                liveBox.Text = "FromUI";
                Assert.Equal("FromUI", (string)vm.Title);
                Assert.Equal("FromUI", titleBlock.Text);

                pinCheck.IsChecked = false;
                Assert.Equal(false, (bool?)vm.IsPinned);

                slider.Value = 88.0;
                Assert.Equal(88.0, (double)vm.Progress);
                Assert.Equal(88.0, bar.Value);

                // Live Debounce: shouldn't write immediately, should write after 50ms
                debounceBox.Text = "search-term";
                Assert.Equal("", (string)vm.Query);
                PumpDispatcher(120);
                Assert.Equal("search-term", (string)vm.Query);

                // Live DataTemplate direct binder
                var container = (ContentPresenter)list.ItemContainerGenerator.ContainerFromIndex(0);
                container.ApplyTemplate();
                var rowName = (TextBlock)list.ItemTemplate.FindName("RowName", container)!;
                Assert.Equal("Grace", rowName.Text);
                c1.Name = "Hopper";
                Assert.Equal("Hopper", rowName.Text);
            }
            finally
            {
                window.Close();
                PumpDispatcher(20);
            }
        });
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public void Direct_binder_releases_closed_and_never_mounted_views_while_vm_stays_alive(bool show)
    {
        var fixture = PrepareDirect("""
            <StackPanel>
                <TextBlock x:Name="TitleBlock" Text="{Bind Title}" />
                <TextBlock Text="{Bind CurrentOrder.Customer.Name, FallbackValue='None'}" />
                <TextBox Text="{Bind Query, Debounce=50}" />
                <ComboBox SelectedIndex="{Bind SelectedIndex}" ItemsSource="{Bind Customers}" />
                <TextBlock Text="{Bind Progress, StringFormat=N2}"/>
            </StackPanel>
            """);

        fixture.AssertSuccess(6);

        RunOnSta(() =>
        {
            var (asm, _) = EmitAssembly(fixture);
            var vmType = asm.GetType("NativePrepareFixture.DirectVm", throwOnError: true)!;
            dynamic vm = Activator.CreateInstance(vmType)!;

            var weakView = ExerciseView(asm, fixture.Result.PreparedXaml, (object)vm, show);

            for (var i = 0; i < 6 && weakView.IsAlive; i++)
            {
                GC.Collect();
                GC.WaitForPendingFinalizers();
                GC.Collect();
                PumpDispatcher(10);
            }

            Assert.False(weakView.IsAlive, "The live model retained its discarded view.");
            ScheduleWeakListenerCleanup();
            for (var i = 0; i < 50 && vm.SubscriberCount != 0; i++)
                PumpDispatcher(20);
            Assert.Equal(0, (int)vm.SubscriberCount);
            GC.KeepAlive(vm);
        });
    }

    [MethodImpl(MethodImplOptions.NoInlining)]
    private static WeakReference ExerciseView(Assembly asm, string preparedXaml, dynamic vm, bool show)
    {
        var view = ParseLiveView(asm, preparedXaml);
        view.DataContext = (object)vm;
        if (!show)
        {
            GC.Collect();
            vm.Title = "Before mount";
            Assert.Equal("Before mount", ((TextBlock)view.FindName("TitleBlock")).Text);
            return new WeakReference(view);
        }
        var window = new Window
        {
            Content = view,
            Width = 100,
            Height = 100,
            Left = -10000,
            Top = -10000,
            ShowInTaskbar = false,
            WindowStyle = WindowStyle.None,
            ShowActivated = false
        };
        window.Show();
        PumpDispatcher(20);
        var titleBlock = (TextBlock)view.FindName("TitleBlock")!;
        Assert.Equal("Hello", titleBlock.Text);
        vm.Title = "LiveBound";
        Assert.Equal("LiveBound", titleBlock.Text);
        window.Close();
        window.Content = null;
        PumpDispatcher(20);
        return new WeakReference(view);
    }

    [Fact]
    public void Queued_change_from_a_previous_subscription_cannot_erase_a_new_edit_on_the_same_customer()
    {
        var fixture = PrepareDirect("""
            <StackPanel>
                <TextBox x:Name="Editor" Text="{Bind CurrentOrder.Customer.Name, Mode=TwoWay, UpdateSourceTrigger=LostFocus}"/>
            </StackPanel>
            """);
        fixture.AssertSuccess(1);
        RunOnSta(() =>
        {
            var (asm, view) = LoadLiveView(fixture);
            dynamic vm = Activator.CreateInstance(asm.GetType("NativePrepareFixture.DirectVm", true)!)!;
            view.DataContext = vm;
            var editor = (TextBox)view.FindName("Editor");
            dynamic customer = vm.CurrentOrder.Customer;
            var worker = new Thread(() => customer.Name = "Updated on worker");
            worker.Start();
            worker.Join();
            vm.CurrentOrder.Customer = null;
            vm.CurrentOrder.Customer = customer;
            Assert.Equal("Updated on worker", editor.Text);
            editor.Text = "Edited";
            PumpDispatcher(20);
            Assert.Equal("Edited", editor.Text);
            editor.RaiseEvent(new RoutedEventArgs(UIElement.LostFocusEvent));
            Assert.Equal("Edited", (string)customer.Name);
        });
    }

    [Fact]
    public void Model_driven_change_allows_nested_edits_without_echoing_the_original_write()
    {
        var fixture = PrepareDirect("""
            <StackPanel>
                <CheckBox x:Name="Pin" IsChecked="{Bind IsPinned}" />
                <Slider x:Name="Level" Maximum="100" Value="{Bind Progress}" />
                <TextBox x:Name="Note" Text="{Bind Title, UpdateSourceTrigger=PropertyChanged}" />
            </StackPanel>
            """);
        fixture.AssertSuccess(3);
        RunOnSta(() =>
        {
            var (asm, view) = LoadLiveView(fixture);
            dynamic vm = Activator.CreateInstance(asm.GetType("NativePrepareFixture.DirectVm", true)!)!;
            view.DataContext = vm;
            var pin = (CheckBox)view.FindName("Pin");
            var level = (Slider)view.FindName("Level");
            var note = (TextBox)view.FindName("Note");
            var writes = new System.Collections.Generic.List<string?>();
            ((System.ComponentModel.INotifyPropertyChanged)vm).PropertyChanged += (_, e) => writes.Add(e.PropertyName);
            pin.Unchecked += (_, _) => level.SetCurrentValue(Slider.ValueProperty, 75d);
            level.ValueChanged += (_, _) => note.SetCurrentValue(TextBox.TextProperty, "Checked");

            vm.IsPinned = false;
            Assert.Equal(75d, (double)vm.Progress);
            Assert.Equal("Checked", (string)vm.Title);
            Assert.Single(writes, name => name == "IsPinned");
            Assert.Single(writes, name => name == "Progress");
            Assert.Single(writes, name => name == "Title");
        });
    }

    [Fact]
    public void Routed_events_from_nested_controls_must_not_write_to_the_outer_binding()
    {
        var fixture = PrepareDirect("""
            <StackPanel>
                <Expander x:Name="Parent" IsExpanded="{Bind IsExpanded, Mode=TwoWay}">
                    <Expander x:Name="Child"/>
                </Expander>
                <TabControl x:Name="Tabs" SelectedIndex="{Bind SelectedIndex, Mode=TwoWay}">
                    <TabItem Header="Loan">
                        <ComboBox x:Name="Rooms"><ComboBoxItem Content="A"/><ComboBoxItem Content="B"/></ComboBox>
                    </TabItem>
                    <TabItem Header="History"/>
                </TabControl>
            </StackPanel>
            """);
        fixture.AssertSuccess(2);
        RunOnSta(() =>
        {
            var (asm, view) = LoadLiveView(fixture);
            var vm = (System.ComponentModel.INotifyPropertyChanged)Activator.CreateInstance(asm.GetType("NativePrepareFixture.DirectVm", true)!)!;
            view.DataContext = vm;
            var window = new Window { Content = view, ShowActivated = false, ShowInTaskbar = false, Left = -10000 };
            try
            {
                window.Show();
                PumpDispatcher(20);
                var writes = new System.Collections.Generic.List<string?>();
                vm.PropertyChanged += (_, e) => writes.Add(e.PropertyName);
                ((Expander)view.FindName("Child")).IsExpanded = true;
                ((ComboBox)view.FindName("Rooms")).SelectedIndex = 1;
                PumpDispatcher(20);
                Assert.Empty(writes);
                ((Expander)view.FindName("Parent")).SetCurrentValue(Expander.IsExpandedProperty, false);
                ((TabControl)view.FindName("Tabs")).SetCurrentValue(TabControl.SelectedIndexProperty, 1);
                Assert.Equal(new[] { "IsExpanded", "SelectedIndex" }, writes);
            }
            finally { window.Close(); }
        });
    }

    [Fact]
    public void Mount_preserves_pending_focus_edits_and_one_time_values()
    {
        var fixture = PrepareDirect("""
            <StackPanel>
                <TextBox x:Name="Direct" Text="{Bind Query, Mode=TwoWay, UpdateSourceTrigger=LostFocus}" />
                <TextBox x:Name="Stock" Text="{Binding Query, Mode=TwoWay, UpdateSourceTrigger=LostFocus}" />
                <TextBlock x:Name="DirectTitle" Text="{Bind Title, Mode=OneTime}"/>
                <TextBlock x:Name="StockTitle" Text="{Binding Title, Mode=OneTime}"/>
            </StackPanel>
            """);
        fixture.AssertSuccess(2);
        RunOnSta(() =>
        {
            var (asm, view) = LoadLiveView(fixture);
            dynamic vm = Activator.CreateInstance(asm.GetType("NativePrepareFixture.DirectVm", true)!)!;
            view.DataContext = vm;
            PumpDispatcher(20);
            var editor = (TextBox)view.FindName("Direct");
            var stock = (TextBox)view.FindName("Stock");
            editor.SetCurrentValue(TextBox.TextProperty, "pending");
            stock.SetCurrentValue(TextBox.TextProperty, "pending");
            vm.Title = "later";
            var window = new Window { Content = view, ShowActivated = false, ShowInTaskbar = false, Left = -10000 };
            try
            {
                window.Show();
                PumpDispatcher(20);
                Assert.Equal((stock.Text, ((TextBlock)view.FindName("StockTitle")).Text),
                    (editor.Text, ((TextBlock)view.FindName("DirectTitle")).Text));
                editor.RaiseEvent(new RoutedEventArgs(UIElement.LostFocusEvent));
                Assert.Equal("pending", (string)vm.Query);
            }
            finally { window.Close(); }
        });
    }

    [Fact]
    public void Missing_intermediate_restores_Wpf_defaults_and_distinguishes_a_null_leaf()
    {
        var fixture = PrepareDirect("""
            <StackPanel>
                <Button x:Name="Stock" Width="{Binding CurrentOrder.Customer.Score}"
                        IsEnabled="{Binding CurrentOrder.Customer.IsActive}" />
                <Button x:Name="Direct" Width="{Bind CurrentOrder.Customer.Score}"
                        IsEnabled="{Bind CurrentOrder.Customer.IsActive}" />
                <TextBlock x:Name="Label" Text="{Bind CurrentOrder.Customer.Name, TargetNullValue=Anonymous}" />
                <TextBlock x:Name="StockLabel" Text="{Binding CurrentOrder.Customer.Name, TargetNullValue=Anonymous}" />
            </StackPanel>
            """);
        fixture.AssertSuccess(3);
        RunOnSta(() =>
        {
            var (asm, view) = LoadLiveView(fixture);
            dynamic vm = Activator.CreateInstance(asm.GetType("NativePrepareFixture.DirectVm", true)!)!;
            view.DataContext = vm;
            var stock = (Button)view.FindName("Stock");
            var direct = (Button)view.FindName("Direct");
            var label = (TextBlock)view.FindName("Label");
            var stockLabel = (TextBlock)view.FindName("StockLabel");
            var customer = vm.CurrentOrder.Customer;
            customer.IsActive = false;
            customer.Name = null;
            PumpDispatcher(20);
            Assert.Equal("Anonymous", label.Text);
            Assert.Equal(stockLabel.Text, label.Text);
            Assert.False(direct.IsEnabled);
            vm.CurrentOrder.Customer = null;
            PumpDispatcher(20);
            Assert.Equal((stock.Width, stock.IsEnabled, stockLabel.Text), (direct.Width, direct.IsEnabled, label.Text));
            customer.Name = "Reattached";
            vm.CurrentOrder.Customer = customer;
            PumpDispatcher(20);
            Assert.Equal((stock.Width, stock.IsEnabled, stockLabel.Text), (direct.Width, direct.IsEnabled, label.Text));
        });
    }

    [Fact]
    public void Lost_focus_only_commits_edits_to_the_current_draft()
    {
        var fixture = PrepareDirect("""
            <StackPanel>
                <TextBox x:Name="Stock" Text="{Binding Title, Mode=TwoWay, UpdateSourceTrigger=LostFocus}" />
                <TextBox x:Name="Direct" Text="{Bind Title, Mode=TwoWay, UpdateSourceTrigger=LostFocus}" />
            </StackPanel>
            """);
        fixture.AssertSuccess(1);
        RunOnSta(() =>
        {
            var (asm, view) = LoadLiveView(fixture);
            var type = asm.GetType("NativePrepareFixture.DirectVm", true)!;
            var stock = (TextBox)view.FindName("Stock");
            var direct = (TextBox)view.FindName("Direct");
            view.DataContext = Activator.CreateInstance(type);
            PumpDispatcher(20);
            direct.Text = "discard";
            stock.SetCurrentValue(TextBox.TextProperty, "discard");
            var replacement = (System.ComponentModel.INotifyPropertyChanged)Activator.CreateInstance(type)!;
            int writes = 0;
            replacement.PropertyChanged += (_, e) => { if (e.PropertyName == "Title") writes++; };
            view.DataContext = replacement;
            PumpDispatcher(20);
            stock.RaiseEvent(new RoutedEventArgs(UIElement.LostFocusEvent));
            Assert.Equal(0, writes);
            direct.RaiseEvent(new RoutedEventArgs(UIElement.LostFocusEvent));
            Assert.Equal(0, writes);
            direct.Text = "new draft";
            Assert.Equal(0, writes);
            direct.RaiseEvent(new RoutedEventArgs(UIElement.LostFocusEvent));
            direct.RaiseEvent(new RoutedEventArgs(UIElement.LostFocusEvent));
            PumpDispatcher(20);
            Assert.Equal(1, writes);
            Assert.Equal("new draft", stock.Text);
        });
    }

    private static (Assembly Assembly, UserControl View) LoadLiveView(NativeFixture fixture)
    {
        var (asm, _) = EmitAssembly(fixture);
        return (asm, ParseLiveView(asm, fixture.Result.PreparedXaml));
    }

    private static (Assembly Assembly, string Name) EmitAssembly(NativeFixture fixture)
    {
        var compilation = fixture.Compilation.AddSyntaxTrees(
            CSharpSyntaxTree.ParseText(fixture.Result.GeneratedSource, cancellationToken: TestContext.Current.CancellationToken));
        using var pe = new MemoryStream();
        var emit = compilation.Emit(pe, cancellationToken: TestContext.Current.CancellationToken);
        Assert.True(emit.Success, string.Join(Environment.NewLine, emit.Diagnostics));
        // WPF resolves TypeConverterAttribute by assembly-qualified name. Keep
        // each uniquely named fixture discoverable through the default context.
        pe.Position = 0;
        var asm = System.Runtime.Loader.AssemblyLoadContext.Default.LoadFromStream(pe);
        return (asm, asm.GetName().Name!);
    }

    private static UserControl ParseLiveView(Assembly asm, string preparedXaml)
    {
        var asmName = asm.GetName().Name!;
        var xaml = Regex.Replace(preparedXaml, "\\s+x:Class=\"[^\"]+\"", string.Empty);
        xaml = xaml.Replace("clr-namespace:NativePrepareFixture\"", $"clr-namespace:NativePrepareFixture;assembly={asmName}\"");
        using var sr = new StringReader(xaml);
        using var xr = System.Xml.XmlReader.Create(sr);
        var schema = XamlReader.GetWpfSchemaContext();
        using var xamlReader = new System.Xaml.XamlXmlReader(xr, schema, new System.Xaml.XamlXmlReaderSettings { LocalAssembly = asm });
        return (UserControl)XamlReader.Load(xamlReader);
    }

    internal static void ScheduleWeakListenerCleanup()
    {
        // WPF schedules a weak-event sweep when a listener registers. The first
        // sweep may have run while the view was still alive. Use another source
        // so the discarded view's model never needs to raise a notification.
        System.ComponentModel.PropertyChangedEventManager.AddHandler(
            new System.Collections.ObjectModel.ObservableCollection<int>(), (_, _) => { }, string.Empty);
    }

    private static void PumpDispatcher(int milliseconds)
    {
        var frame = new DispatcherFrame();
        var timer = new DispatcherTimer { Interval = TimeSpan.FromMilliseconds(milliseconds) };
        timer.Tick += (_, _) =>
        {
            timer.Stop();
            frame.Continue = false;
        };
        timer.Start();
        Dispatcher.PushFrame(frame);
    }

    private static void RunOnSta(Action action)
    {
        Exception? failure = null;
        var thread = new Thread(() =>
        {
            try
            {
                action();
            }
            catch (Exception ex)
            {
                failure = ex;
            }
            finally
            {
                var dispatcher = Dispatcher.CurrentDispatcher;
                if (!dispatcher.HasShutdownStarted)
                    dispatcher.InvokeShutdown();
            }
        });
        thread.SetApartmentState(ApartmentState.STA);
        thread.Start();
        thread.Join();
        if (failure is not null)
            System.Runtime.ExceptionServices.ExceptionDispatchInfo.Capture(failure).Throw();
    }

    [Theory]
    [InlineData("<CheckBox IsChecked=\"{Bind CanSave, UpdateSourceTrigger=Explicit}\" />")]
    [InlineData("<Slider Value=\"{Bind Progress, UpdateSourceTrigger=LostFocus}\" />")]
    [InlineData("<ContentControl Content=\"{Bind Count, StringFormat='N0'}\" />")]
    [InlineData("<ComboBox SelectedItem=\"{Bind SelectedCustomer}\" ItemsSource=\"{Binding Customers}\" />")]
    [InlineData("<ComboBox ItemsSource=\"{Bind Customers}\" SelectedIndex=\"{Binding SelectedIndex}\" />")]
    [InlineData("<ComboBox SelectedIndex=\"{Bind SelectedIndex, UpdateSourceTrigger=Explicit}\" ItemsSource=\"{Bind Customers}\" />")]
    [InlineData("<TextBlock Text=\"{Bind Title, TargetNullValue=\\{\\}pending}\" />")]
    [InlineData("<TextBlock Text=\"{Bind Count, StringFormat=\\{0:D3\\}}\" />")]
    [InlineData("<MenuItem IsChecked=\"{Bind CanSave}\" />")]
    [InlineData("<TextBlock><Run Text=\"{Bind Title}\" /></TextBlock>")]
    [InlineData("<ComboBox xmlns:tx=\"urn:typed-xaml\" tx:ComboBox.Searchable=\"True\" ItemsSource=\"{Bind Customers}\" />")]
    public void Wpf_owned_target_semantics_are_preserved(string xaml)
    {
        var fixture = PrepareDirect(xaml);
        Assert.True(fixture.Result.Success, string.Join(Environment.NewLine, fixture.Result.Diagnostics));
        Assert.Contains("__WXSG_Binding_", fixture.Result.PreparedXaml);
        Assert.DoesNotContain("__TxDirectBinder_", fixture.Result.PreparedXaml);
        EmitAssembly(fixture);
    }

    [Fact]
    public void Nested_context_has_its_own_binding_source_even_when_planned_first()
    {
        var fixture = PrepareDirect("""
            <StackPanel>
                <StackPanel DataContext="{Binding SelectedCustomer}" x:DataType="local:Customer">
                    <TextBlock Text="{Bind Name}"/>
                    <TextBlock Text="{= Name + Name}"/>
                </StackPanel>
                <TextBlock Text="{Bind Title}" />
            </StackPanel>
            """);
        fixture.AssertSuccess(3);
        Assert.Contains("__WXSG_Binding_", fixture.Result.PreparedXaml);
        Assert.Contains("__TxDirectBinder_", fixture.Result.PreparedXaml);
        EmitAssembly(fixture);
    }

    [Fact]
    public void Value_type_hops_compile_without_interface_casts_or_mutating_copies()
    {
        var fixture = PrepareDirect("""
            <StackPanel>
                <TextBlock Text="{Bind Metric.Label}"/>
                <TextBlock Text="{Bind OptionalRank.HasValue}"/>
                <TextBlock Text="{Bind OptionalRank.Value, FallbackValue=Empty}"/>
                <TextBlock Text="{Bind CurrentOrder.Customer.Name}"/>
            </StackPanel>
            """);
        fixture.AssertSuccess(4);
        EmitAssembly(fixture);
    }

    [Fact]
    public void A_write_refreshes_sibling_editors_and_detached_controls_cannot_write_back()
    {
        var fixture = PrepareDirect("""
            <StackPanel>
                <TextBox x:Name="First" Text="{Bind Title, UpdateSourceTrigger=PropertyChanged}"/>
                <TextBox x:Name="Second" Text="{Bind Title, UpdateSourceTrigger=PropertyChanged}"/>
                <TextBlock x:Name="Snapshot" Text="{Bind Title, Mode=OneTime}"/>
            </StackPanel>
            """);
        fixture.AssertSuccess(3);
        RunOnSta(() =>
        {
            var (asm, view) = LoadLiveView(fixture);
            dynamic vm = Activator.CreateInstance(asm.GetType("NativePrepareFixture.DirectVm", true)!)!;
            view.DataContext = vm;
            var window = new Window { Content = view, ShowInTaskbar = false, ShowActivated = false, Left = -10000 };
            try
            {
                window.Show();
                PumpDispatcher(20);
                var first = (TextBox)view.FindName("First");
                var second = (TextBox)view.FindName("Second");
                var snapshot = (TextBlock)view.FindName("Snapshot");
                first.Text = "changed";
                Assert.Equal("changed", second.Text);
                vm.RaiseAll();
                Assert.Equal("Hello", snapshot.Text);
                view.DataContext = null;
                Assert.Equal("", first.Text);
                Assert.Equal("", snapshot.Text);
                Assert.Equal("changed", (string)vm.Title);
                view.DataContext = vm;
                Assert.Equal("changed", second.Text);
                Assert.Equal("changed", snapshot.Text);
                window.Content = null;
                PumpDispatcher(20);
                first.Text = "after detach";
                Assert.Equal("changed", (string)vm.Title);
            }
            finally { window.Close(); }
        });
    }

    [Theory]
    [InlineData("Debounce=100, Delay=50")]
    [InlineData("UpdateSourceTrigger=Default, Debounce=10")]
    [InlineData("Debounce=10, UpdateSourceTrigger=Explicit")]
    public void Direct_bindings_keep_invalid_delay_diagnostics(string options)
    {
        var fixture = PrepareDirect($"<TextBox Text=\"{{Bind Title, {options}}}\" />");
        Assert.False(fixture.Result.Success);
        Assert.Contains(fixture.Result.Diagnostics, diagnostic => diagnostic.IsError && diagnostic.Message.Contains("Debounce"));
    }

    [Fact]
    public void Direct_expressions_match_serial_validation_for_multiple_distinct_queries()
    {
        var fixture = PrepareDirect("""
            <StackPanel>
                <TextBlock Text="{= Count + 1}" />
                <TextBlock Text="{= Count + 2}" />
                <TextBlock Text="{= Count + 3}" />
                <TextBlock Text="{= Count + 4}" />
                <TextBlock Text="{= Count + 5}" />
                <TextBlock Text="{= Count + 6}" />
            </StackPanel>
            """);
        fixture.AssertSuccess(6);
        var compiler = new TypedXaml.Wpf.Core.Native.WpfNativeBindingCompiler(
            useBatchedValidation: false, implicitProperties: true, implicitExtensions: true) { DirectBindings = true, DirectTwoWayBindings = true };
        var serial = compiler.Prepare(fixture.Input, fixture.Compilation, fixture.Options, TestContext.Current.CancellationToken);
        Assert.Equal(serial.GeneratedSource, fixture.Result.GeneratedSource);
        Assert.Equal(serial.PreparedXaml, fixture.Result.PreparedXaml);
    }

    [Fact]
    public void Value_type_template_can_use_the_default_mode()
    {
        var fixture = PrepareDirect("""
            <ItemsControl ItemsSource="{Bind Metrics}">
                <ItemsControl.ItemTemplate>
                    <DataTemplate DataType="{x:Type local:MetricPoint}">
                        <TextBlock Text="{Bind Label}" />
                    </DataTemplate>
                </ItemsControl.ItemTemplate>
            </ItemsControl>
            """);
        fixture.AssertSuccess(2);
        Assert.Contains("__TxDirectTemplate_", fixture.Result.PreparedXaml);
    }

    [Fact]
    public void WireEditor_handled_preview_text_input_does_not_latch_composing()
    {
        var fixture = PrepareDirect("""
            <TextBox x:Name="Input" Text="{Bind Title, UpdateSourceTrigger=PropertyChanged}" />
            """);
        fixture.AssertSuccess(1);
        RunOnSta(() =>
        {
            var (asm, view) = LoadLiveView(fixture);
            dynamic vm = Activator.CreateInstance(asm.GetType("NativePrepareFixture.DirectVm", true)!)!;
            view.DataContext = vm;
            var window = new Window { Content = view, ShowInTaskbar = false, ShowActivated = false, Left = -10000 };
            try
            {
                window.Show();
                PumpDispatcher(20);
                var input = (TextBox)view.FindName("Input");
                input.PreviewTextInput += (_, e) => e.Handled = true;

                var composition = new System.Windows.Input.TextComposition(System.Windows.Input.InputManager.Current, input, "a");
                input.RaiseEvent(new System.Windows.Input.TextCompositionEventArgs(System.Windows.Input.Keyboard.PrimaryDevice, composition)
                {
                    RoutedEvent = System.Windows.Input.TextCompositionManager.PreviewTextInputStartEvent
                });
                input.RaiseEvent(new System.Windows.Input.TextCompositionEventArgs(System.Windows.Input.Keyboard.PrimaryDevice, composition)
                {
                    RoutedEvent = System.Windows.Input.TextCompositionManager.PreviewTextInputEvent
                });

                input.Text = "after-handled-ime";
                Assert.Equal("after-handled-ime", (string)vm.Title);
            }
            finally { window.Close(); }
        });
    }

    [Fact]
    public void TargetNullValue_validates_coalesced_value_in_dp_catch_filter()
    {
        var extra = """
            namespace NativePrepareFixture;
            public sealed class NullableValueVm : System.ComponentModel.INotifyPropertyChanged
            {
                public event System.ComponentModel.PropertyChangedEventHandler? PropertyChanged;
                public bool? Flag { get; set; }
            }
            """;
        var fixture = NativeTestSchema.Prepare("""
            <CheckBox IsChecked="{Bind Flag, Mode=OneWay, TargetNullValue=True}" />
            """, dataType: "local:NullableValueVm", extraSource: extra,
            implicitProperties: true, implicitExtensions: true, directBindings: true);
        fixture.AssertSuccess(1);
        Assert.Contains("__assigned = (__value) ??", fixture.Result.GeneratedSource);
        Assert.Contains("IsValidValue(__assigned)", fixture.Result.GeneratedSource);
    }

    [Fact]
    public void Selector_SelectedItem_with_unconstrained_generic_type_avoids_CS0413()
    {
        var extra = """
            namespace NativePrepareFixture;
            public class GenericSelectionVm<T> : System.ComponentModel.INotifyPropertyChanged
            {
                public event System.ComponentModel.PropertyChangedEventHandler? PropertyChanged;
                public T? Selected { get; set; }
            }
            public sealed class StringSelectionVm : GenericSelectionVm<string> { }
            """;
        var fixture = NativeTestSchema.Prepare("""
            <ListBox SelectedItem="{Bind Selected}" />
            """, dataType: "local:StringSelectionVm", extraSource: extra,
            implicitProperties: true, implicitExtensions: true, directBindings: true);
        fixture.AssertSuccess(1);
    }

    private static NativeFixture PrepareDirect(string body) =>
        NativeTestSchema.Prepare(body, dataType: "local:DirectVm", extraSource: ModelSource,
            implicitProperties: true, implicitExtensions: true, directBindings: true);
}
