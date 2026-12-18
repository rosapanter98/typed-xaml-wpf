using Xunit;

namespace TypedXaml.Wpf.Native.Tests;

public sealed class DirectBindingTests
{
    private const string ModelSource = """
        using System.ComponentModel;
        using System.Windows;
        namespace NativePrepareFixture;
        public sealed class Customer : INotifyPropertyChanged
        {
            private string name = "Ada";
            public string Name { get => name; set { name = value; PropertyChanged?.Invoke(this, new(nameof(Name))); } }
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
            public string Title { get; set; } = "Hello";
            public double Progress { get; set; } = 42.5;
            public bool CanSave { get; set; } = true;
            public Visibility BannerVisibility { get; set; } = Visibility.Visible;
            public Order? CurrentOrder { get; set; } = new();
            public event PropertyChangedEventHandler? PropertyChanged;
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
        Assert.Contains("__target.Value = source.Progress;", fixture.Result.GeneratedSource);
        Assert.Contains("__target.IsEnabled = source.CanSave;", fixture.Result.GeneratedSource);
        Assert.Contains("__target.Visibility = source.BannerVisibility;", fixture.Result.GeneratedSource);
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

    private static NativeFixture PrepareDirect(string body) =>
        NativeTestSchema.Prepare(body, dataType: "local:DirectVm", extraSource: ModelSource,
            implicitProperties: true, implicitExtensions: true, directBindings: true);
}
