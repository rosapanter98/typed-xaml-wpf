using System;
using System.Diagnostics;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Data;
using System.Windows.Markup;
using System.Windows.Threading;
using Xunit;

namespace TypedXaml.Wpf.Native.Tests;

public sealed partial class DirectBindingTests
{
    [Fact]
    public void TX0241_explains_formatting_visibility_and_expression_fallbacks_at_their_authored_values()
    {
        var fixture = NativeTestSchema.Prepare("""
            <StackPanel>
                <TextBlock Text="{Bind Progress, StringFormat='{0:N2}'}" />
                <TextBlock Text="{Bind Progress, StringFormat='Used {0:N1}/{0:N2}'}" />
                <TextBlock Text="{Bind OptionalScore, StringFormat='Used {0:N2}'}" />
                <Border Visibility="{Bind CanSave}" />
                <Border Visibility="{Bind IsPinned}" />
                <Border Visibility="{wx:Visible 'IsPinned ?? false'}" />
                <TextBlock Text="{= OptionalRank.Value + 1}" />
                <TextBlock Text="{wx:Expression Title, FallbackValue='unavailable'}" />
                <TextBlock Text="{= CurrentOrder?.Customer?.Name}" />
                <TextBlock Text='{= string.Format("Items {0}", Count)}' />
            </StackPanel>
            """, dataType: "local:DirectVm", extraSource: ModelSource, implicitProperties: true,
            implicitExtensions: true, directBindings: true, directBindingsReport: true);
        fixture.AssertSuccess(10);

        var decisions = fixture.Result.BindingExplanations;
        Assert.Equal(10, decisions.Length);
        Assert.Equal("composite-format", decisions[0].ReasonCode);
        Assert.Contains("StringFormat=N2", decisions[0].Suggestion);
        Assert.Equal("source-format", decisions[1].ReasonCode);
        Assert.Contains("single", decisions[1].Message);
        Assert.Equal("direct-one-way", decisions[2].ReasonCode);
        Assert.Contains("Language", decisions[2].Message);
        Assert.Contains("Collapsed", decisions[3].Message);
        Assert.Equal("source-conversion", decisions[4].ReasonCode);
        Assert.Contains("IsPinned ?? false", decisions[4].Suggestion);
        Assert.Equal("direct-expression", decisions[5].ReasonCode);
        Assert.Contains("Nullable<T>.Value", decisions[6].Message);
        Assert.Contains("FallbackValue", decisions[7].Message);
        Assert.Contains("nested", decisions[8].Message);
        Assert.Contains("string.Format", decisions[9].Message);
        for (int i = 6; i < decisions.Length; i++)
            Assert.Equal("multi-binding", decisions[i].ReasonCode);
    }

    [Fact]
    public void Explicit_nullable_visibility_policy_applies_to_null_false_and_true()
    {
        var fixture = PrepareDirect("""
            <StackPanel>
                <Border x:Name="CollapsedForNull" Visibility="{wx:Visible 'IsPinned ?? false'}" />
                <Border x:Name="VisibleForNull" Visibility="{wx:Visible 'IsPinned ?? true', Hidden=True}" />
            </StackPanel>
            """);
        fixture.AssertSuccess(2);
        RunOnSta(() =>
        {
            var (asm, view) = LoadLiveView(fixture);
            dynamic vm = Activator.CreateInstance(asm.GetType("NativePrepareFixture.DirectVm", true)!)!;
            view.DataContext = vm;
            var collapsed = (Border)view.FindName("CollapsedForNull");
            var visible = (Border)view.FindName("VisibleForNull");
            Assert.False(BindingOperations.IsDataBound(collapsed, UIElement.VisibilityProperty));
            Assert.False(BindingOperations.IsDataBound(visible, UIElement.VisibilityProperty));
            vm.IsPinned = null;
            Assert.Equal((Visibility.Collapsed, Visibility.Visible), (collapsed.Visibility, visible.Visibility));
            vm.IsPinned = false;
            Assert.Equal((Visibility.Collapsed, Visibility.Hidden), (collapsed.Visibility, visible.Visibility));
            vm.IsPinned = true;
            Assert.Equal((Visibility.Visible, Visibility.Visible), (collapsed.Visibility, visible.Visibility));
        });
    }

    [Theory]
    [InlineData("IFormattable")]
    [InlineData("IConvertible")]
    [InlineData("IComparable")]
    public void Boxed_decimal_interpolation_and_text_follow_language_through_null_transitions(string contract)
    {
        var fixture = NativeTestSchema.Prepare("""
            <StackPanel Language="en-US">
                <TextBlock x:Name="Plain" Text="{= Value}" />
                <TextBlock x:Name="Label" Text='{= $"Value {Value}"}' />
            </StackPanel>
            """, dataType: "local:ValueVm", extraSource: $$"""
            #nullable enable
            using System;
            using System.ComponentModel;
            namespace NativePrepareFixture;
            public sealed class ValueVm : INotifyPropertyChanged
            {
                private {{contract}}? value = 1.5m;
                public {{contract}}? Value
                {
                    get => value;
                    set { this.value = value; PropertyChanged?.Invoke(this, new(nameof(Value))); }
                }
                public event PropertyChangedEventHandler? PropertyChanged;
            }
            """, implicitProperties: true, implicitExtensions: true, directBindings: true);
        fixture.AssertSuccess(2);
        RunOnSta(() =>
        {
            var (asm, view) = LoadLiveView(fixture);
            dynamic vm = Activator.CreateInstance(asm.GetType("NativePrepareFixture.ValueVm", true)!)!;
            view.DataContext = vm;
            var plain = (TextBlock)view.FindName("Plain");
            var label = (TextBlock)view.FindName("Label");
            Assert.False(BindingOperations.IsDataBound(plain, TextBlock.TextProperty));
            Assert.False(BindingOperations.IsDataBound(label, TextBlock.TextProperty));
            Assert.Equal(("1.5", "Value 1.5"), (plain.Text, label.Text));
            ((FrameworkElement)view.Content).Language = XmlLanguage.GetLanguage("de-DE");
            Dispatcher.CurrentDispatcher.Invoke(() => { }, DispatcherPriority.ApplicationIdle);
            Assert.Equal(("1,5", "Value 1,5"), (plain.Text, label.Text));
            vm.Value = null;
            Assert.Equal(("", "Value "), (plain.Text, label.Text));
            vm.Value = 3.5m;
            Assert.Equal(("3,5", "Value 3,5"), (plain.Text, label.Text));
        });
    }

    [Fact]
    public void A_failed_interpolation_reports_TX0401_without_the_value_and_recovers()
    {
        var fixture = NativeTestSchema.Prepare("""
            <TextBlock x:Name="Total" Text='{= $"Amount: {Price:F2}"}' Language="en-US" />
            """, dataType: "local:QuoteVm", extraSource: """
            using System.ComponentModel;
            namespace NativePrepareFixture;
            public sealed class QuoteVm : INotifyPropertyChanged
            {
                private bool invalid;
                public decimal Price => invalid ? throw new System.FormatException("private quote") : 1.5m;
                public event PropertyChangedEventHandler? PropertyChanged;
                public void Reject(bool value)
                {
                    invalid = value;
                    PropertyChanged?.Invoke(this, new(nameof(Price)));
                }
            }
            """, implicitProperties: true, implicitExtensions: true, directBindings: true);
        fixture.AssertSuccess(1);
        fixture = fixture with { Result = fixture.Result with { GeneratedSource = "#define TRACE\n" + fixture.Result.GeneratedSource } };
        RunOnSta(() =>
        {
            var (asm, view) = LoadLiveView(fixture);
            dynamic vm = Activator.CreateInstance(asm.GetType("NativePrepareFixture.QuoteVm", true)!)!;
            view.DataContext = vm;
            var total = (TextBlock)view.FindName("Total");
            Assert.False(BindingOperations.IsDataBound(total, TextBlock.TextProperty));
            Assert.Equal("Amount: 1.50", total.Text);

            using var trace = new TraceLines();
            var source = PresentationTraceSources.DataBindingSource;
            var level = source.Switch.Level;
            source.Listeners.Add(trace);
            source.Switch.Level = SourceLevels.Warning;
            try
            {
                vm.Reject(true);
                Assert.Empty(total.Text);
                vm.Reject(false);
                Assert.Equal("Amount: 1.50", total.Text);
            }
            finally { source.Listeners.Remove(trace); source.Switch.Level = level; }
            Assert.Contains(trace.Lines, line => line.Contains("TX0401") && line.Contains("FormatException"));
            Assert.DoesNotContain(trace.Lines, line => line.Contains("private quote"));
        });
    }

    [Fact]
    public void Unformatted_temporal_values_match_stock_WPF_converters_including_midnight_and_minima()
    {
        var fixture = NativeTestSchema.Prepare("""
            <StackPanel Language="en-US">
                <TextBlock x:Name="Stamp" Text="{Bind Stamp, TargetNullValue=None}" />
                <TextBlock x:Name="StockStamp" Text="{Binding Stamp, TargetNullValue=None}" />
                <TextBlock x:Name="Local" Text="{Bind Local}" />
                <TextBlock x:Name="StockLocal" Text="{Binding Local}" />
                <TextBlock x:Name="Day" Text="{Bind Day}" />
                <TextBlock x:Name="StockDay" Text="{Binding Day}" />
                <TextBlock x:Name="Clock" Text="{Bind Clock}" />
                <TextBlock x:Name="StockClock" Text="{Binding Clock}" />
                <TextBlock x:Name="Formatted" Text="{Bind Stamp, StringFormat='At {0:HH:mm:ss zzz}', TargetNullValue=None}" />
                <TextBlock x:Name="StockFormatted" Text="{Binding Stamp, StringFormat='At {0:HH:mm:ss zzz}', TargetNullValue=None}" />
            </StackPanel>
            """, dataType: "local:DatesVm", extraSource: """
            using System;
            using System.ComponentModel;
            namespace NativePrepareFixture;
            public sealed class DatesVm : INotifyPropertyChanged
            {
                public DateTimeOffset? Stamp { get; private set; } = new DateTimeOffset(2028, 2, 29, 0, 0, 0, TimeSpan.FromHours(2));
                public DateTime Local => Stamp.GetValueOrDefault().DateTime;
                public DateOnly Day { get; private set; } = DateOnly.MinValue;
                public TimeOnly Clock { get; private set; } = TimeOnly.MinValue;
                public event PropertyChangedEventHandler? PropertyChanged;
                public void Change(DateTimeOffset? stamp)
                {
                    Stamp = stamp;
                    Day = DateOnly.FromDateTime(stamp.GetValueOrDefault().DateTime);
                    Clock = TimeOnly.FromDateTime(stamp.GetValueOrDefault().DateTime);
                    PropertyChanged?.Invoke(this, new(""));
                }
            }
            """, implicitProperties: true, implicitExtensions: true, directBindings: true);
        fixture.AssertSuccess(5);

        RunOnSta(() =>
        {
            var (asm, view) = LoadLiveView(fixture);
            dynamic vm = Activator.CreateInstance(asm.GetType("NativePrepareFixture.DatesVm", true)!)!;
            view.DataContext = vm;
            TextBlock Find(string name) => (TextBlock)view.FindName(name);
            void Compare()
            {
                Dispatcher.CurrentDispatcher.Invoke(() => { }, DispatcherPriority.ApplicationIdle);
                foreach (var name in new[] { "Stamp", "Local", "Clock", "Day", "Formatted" })
                    Assert.Equal(Find("Stock" + name).Text, Find(name).Text);
            }

            Compare();
            Assert.False(BindingOperations.IsDataBound(Find("Formatted"), TextBlock.TextProperty));
            Assert.Equal("At 00:00:00 +02:00", Find("Formatted").Text);
            vm.Change(new DateTimeOffset(2028, 2, 29, 14, 15, 16, TimeSpan.FromHours(-3.5)));
            Compare();
            ((FrameworkElement)view.Content).Language = XmlLanguage.GetLanguage("de-DE");
            Compare();
            vm.Change(DateTimeOffset.MinValue);
            Compare();
            vm.Change(null);
            Compare();
            Assert.Equal("None", Find("Formatted").Text);
        });
    }

    [Fact]
    public void Plain_row_temporal_text_matches_stock_WPF_on_replacement_and_language_changes()
    {
        var fixture = NativeTestSchema.Prepare("""
            <StackPanel Language="en-US">
                <TextBlock x:Name="Stamp" Text="{Bind Stamp, TargetNullValue=None}" />
                <TextBlock x:Name="StockStamp" Text="{Binding Stamp, TargetNullValue=None}" />
                <TextBlock x:Name="Local" Text="{Bind Local}" />
                <TextBlock x:Name="StockLocal" Text="{Binding Local}" />
                <TextBlock x:Name="Day" Text="{Bind Day}" />
                <TextBlock x:Name="StockDay" Text="{Binding Day}" />
                <TextBlock x:Name="Clock" Text="{Bind Clock}" />
                <TextBlock x:Name="StockClock" Text="{Binding Clock}" />
            </StackPanel>
            """, dataType: "local:PlainDates", extraSource: """
            using System;
            namespace NativePrepareFixture;
            public sealed class PlainDates
            {
                public DateTimeOffset? Stamp { get; set; }
                public DateTime Local => Stamp.GetValueOrDefault().DateTime;
                public DateOnly Day => DateOnly.FromDateTime(Local);
                public TimeOnly Clock => TimeOnly.FromDateTime(Local);
            }
            """, implicitProperties: true, implicitExtensions: true, directBindings: true);
        fixture.AssertSuccess(4);
        RunOnSta(() =>
        {
            var (asm, view) = LoadLiveView(fixture);
            var rowType = asm.GetType("NativePrepareFixture.PlainDates", true)!;
            TextBlock Find(string name) => (TextBlock)view.FindName(name);
            void Replace(DateTimeOffset? stamp)
            {
                dynamic row = Activator.CreateInstance(rowType)!;
                row.Stamp = stamp;
                view.DataContext = row;
            }
            string Values(string prefix) =>
                $"Stamp=[{Find(prefix + "Stamp").Text}] Local=[{Find(prefix + "Local").Text}] " +
                $"Day=[{Find(prefix + "Day").Text}] Clock=[{Find(prefix + "Clock").Text}]";
            void Compare()
            {
                Dispatcher.CurrentDispatcher.Invoke(() => { }, DispatcherPriority.ApplicationIdle);
                Assert.Equal(Values("Stock"), Values(""));
            }

            Replace(DateTimeOffset.MinValue);
            Compare();
            Replace(new DateTimeOffset(2028, 2, 29, 0, 0, 0, TimeSpan.FromHours(2)));
            Compare();
            ((FrameworkElement)view.Content).Language = XmlLanguage.GetLanguage("de-DE");
            Compare();
            Replace(new DateTimeOffset(2028, 2, 29, 14, 15, 16, TimeSpan.FromHours(-3.5)));
            Compare();
            Replace(null);
            Compare();
            Assert.Equal("None", Find("Stamp").Text);
        });
    }

    [Fact]
    public void Direct_binding_plans_enums_nullables_temporals_and_composite_formats_without_boxing()
    {
        var fixture = NativeTestSchema.Prepare("""
            <StackPanel Language="en-US">
                <TextBlock x:Name="StatusText" Text="{Bind Status, Mode=OneWay}" />
                <TextBlock x:Name="OptStatusText" Text="{Bind OptionalStatus, Mode=OneWay, TargetNullValue='None'}" />
                <TextBlock x:Name="DueText" Text="{Bind Due, Mode=OneWay, StringFormat=yyyy-MM-dd}" />
                <TextBlock x:Name="PriceText" Text="{Bind Price, Mode=OneWay, StringFormat='Total: {0:N2} kr'}" />
                <TextBlock x:Name="OptCountText" Text="{Bind OptionalCount, Mode=OneWay, StringFormat='Count: {0}'}" />
                <TextBlock x:Name="CustomEnumText" Text="{Bind CustomStatus, Mode=OneWay}" />
            </StackPanel>
            """, dataType: "local:FormatVm", extraSource: """
            using System;
            using System.ComponentModel;
            using System.Globalization;
            namespace NativePrepareFixture;
            public enum TicketStatus { Open, Closed }
            public sealed class CustomStatusConverter : TypeConverter
            {
                public override object ConvertTo(ITypeDescriptorContext? context, CultureInfo? culture, object? value, Type destinationType)
                    => destinationType == typeof(string) ? "CUSTOM:" + value : base.ConvertTo(context, culture, value, destinationType)!;
            }
            [TypeConverter(typeof(CustomStatusConverter))]
            public enum CustomTicketStatus { Active }
            public sealed class FormatVm : INotifyPropertyChanged
            {
                private TicketStatus status = TicketStatus.Open;
                private TicketStatus? optionalStatus;
                private DateOnly due = new DateOnly(2028, 2, 29);
                private decimal price = 1234.5m;
                private int? optionalCount;
                public event PropertyChangedEventHandler? PropertyChanged;
                public TicketStatus Status { get => status; set { status = value; PropertyChanged?.Invoke(this, new(nameof(Status))); } }
                public TicketStatus? OptionalStatus { get => optionalStatus; set { optionalStatus = value; PropertyChanged?.Invoke(this, new(nameof(OptionalStatus))); } }
                public DateOnly Due { get => due; set { due = value; PropertyChanged?.Invoke(this, new(nameof(Due))); } }
                public decimal Price { get => price; set { price = value; PropertyChanged?.Invoke(this, new(nameof(Price))); } }
                public int? OptionalCount { get => optionalCount; set { optionalCount = value; PropertyChanged?.Invoke(this, new(nameof(OptionalCount))); } }
                public CustomTicketStatus CustomStatus => CustomTicketStatus.Active;
            }
            """, implicitProperties: true, implicitExtensions: true, directBindings: true);

        fixture.AssertSuccess(6);
        // Custom [TypeConverter] enum stays on WPF; the other 5 run on the zero-boxing direct binder
        Assert.Contains("__TxDirectBinder_", fixture.Result.PreparedXaml);
        Assert.Contains("\"Total: \" + __value.ToString(\"N2\",", fixture.Result.GeneratedSource);
        Assert.Contains("__value.ToString(\"yyyy-MM-dd\",", fixture.Result.GeneratedSource);
        Assert.DoesNotContain("string.Format(", fixture.Result.GeneratedSource);

        RunOnSta(() =>
        {
            var (asm, view) = LoadLiveView(fixture);
            dynamic vm = Activator.CreateInstance(asm.GetType("NativePrepareFixture.FormatVm", true)!)!;
            view.DataContext = vm;
            var dispatcher = Dispatcher.CurrentDispatcher;
            using var host = new System.Windows.Interop.HwndSource(
                new System.Windows.Interop.HwndSourceParameters("FormatHost") { WindowStyle = 0, Width = 100, Height = 100 });
            host.RootVisual = view;
            dispatcher.Invoke(() => { }, DispatcherPriority.Loaded);

            Assert.Equal("Open", ((TextBlock)view.FindName("StatusText")).Text);
            Assert.Equal("None", ((TextBlock)view.FindName("OptStatusText")).Text);
            Assert.Equal("2028-02-29", ((TextBlock)view.FindName("DueText")).Text);
            Assert.Equal("Total: 1,234.50 kr", ((TextBlock)view.FindName("PriceText")).Text);
            Assert.Equal("Count: ", ((TextBlock)view.FindName("OptCountText")).Text);
            Assert.Equal("CUSTOM:Active", ((TextBlock)view.FindName("CustomEnumText")).Text);

            var enumType = asm.GetType("NativePrepareFixture.TicketStatus", true)!;
            vm.Status = (dynamic)Enum.Parse(enumType, "Closed");
            vm.OptionalStatus = (dynamic)Enum.Parse(enumType, "Open");
            vm.OptionalCount = 42;
            Assert.Equal("Closed", ((TextBlock)view.FindName("StatusText")).Text);
            Assert.Equal("Open", ((TextBlock)view.FindName("OptStatusText")).Text);
            Assert.Equal("Count: 42", ((TextBlock)view.FindName("OptCountText")).Text);

            // Runtime Language change on the StackPanel updates composite formatted price via LanguageObserver
            ((FrameworkElement)view.Content).Language = XmlLanguage.GetLanguage("de-DE");
            Assert.Equal("Total: 1.234,50 kr", ((TextBlock)view.FindName("PriceText")).Text);
        });
    }
}
