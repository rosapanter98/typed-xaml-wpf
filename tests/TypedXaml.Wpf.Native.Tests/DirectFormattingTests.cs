using System;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Markup;
using System.Windows.Threading;
using Xunit;

namespace TypedXaml.Wpf.Native.Tests;

public sealed partial class DirectBindingTests
{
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
