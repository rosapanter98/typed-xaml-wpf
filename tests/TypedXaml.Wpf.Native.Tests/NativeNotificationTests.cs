using System;
using System.Collections.Immutable;
using System.Linq;
using Microsoft.CodeAnalysis;
using TypedXaml.Wpf.Core.Binding;
using TypedXaml.Wpf.Core.Native;
using Xunit;

namespace TypedXaml.Wpf.Native.Tests;

public sealed class NativeNotificationTests
{
    private static readonly Lazy<MetadataReference> Toolkit = new(() =>
        NativeTestSchema.ControlReference("CommunityToolkit.Mvvm", Contracts));

    [Theory]
    [InlineData("IsBusy ? DoubleQuantity : Quantity")]
    [InlineData("IsBusy ? Quantity : DoubleQuantity")]
    [InlineData("DoubleQuantity > 0 ? Quantity : 0")]
    [InlineData("IsBusy ? (UnitPrice > 0 ? DoubleQuantity : Quantity) : 0")]
    [InlineData("IsBusy &amp;&amp; Quantity > 0 ? 0 : DoubleQuantity")]
    [InlineData("IsBusy || DoubleQuantity > 0 || Quantity > 0")]
    public void A_computed_value_keeps_the_route_it_needs_from_an_inactive_arm(string expression)
    {
        var body = $"<TextBlock Text='{{= {expression}}}' />";
        var baseline = Prepare(body, direct: true);
        var optedIn = Prepare(body, direct: true, defines: [WpfNativeBindingCompiler.ActiveBranchesSymbol]);
        var repaired = Prepare(body, direct: true, quantity: "[NotifyPropertyChangedFor(nameof(DoubleQuantity))]",
            defines: [WpfNativeBindingCompiler.ActiveBranchesSymbol]);
        baseline.AssertSuccess(1);
        optedIn.AssertSuccess(1);
        repaired.AssertSuccess(1);
        Assert.DoesNotContain(baseline.Result.Diagnostics, d => d.Id == "TX0247");
        var warning = Assert.Single(optedIn.Result.Diagnostics, d => d.Id == "TX0247");
        Assert.Contains("keeps all inputs active", warning.Message, StringComparison.Ordinal);
        Assert.Equal(baseline.Result.GeneratedSource, optedIn.Result.GeneratedSource);
        Assert.DoesNotContain(repaired.Result.Diagnostics, d => d.Id == "TX0247");
        Assert.NotEqual(optedIn.Result.GeneratedSource, repaired.Result.GeneratedSource);
        var notifications = ImmutableArray.CreateBuilder<WpfNotificationCorrection>();
        var token = TestContext.Current.CancellationToken;
        var references = WpfBindingReferenceService.FindPropertyReferences(optedIn.Input, optedIn.Compilation,
            optedIn.Options, token, directOnly: false, notifications: notifications);
        var reference = Assert.Single(references, r => r.Property.Name == "DoubleQuantity");
        Assert.NotNull(Assert.Single(notifications).Create(optedIn.Compilation, reference, token));
    }

    [Theory]
    [InlineData("IsBusy ? DoubleQuantity + Quantity : 0")]
    [InlineData("Quantity > 0 ? DoubleQuantity : 0")]
    [InlineData("IsBusy ? (Quantity > 0 ? DoubleQuantity : 0) : 0")]
    [InlineData("IsBusy ? (UnitPrice > 0 ? DoubleQuantity + Quantity : 0) : 0")]
    [InlineData("IsBusy || Quantity > 0 || DoubleQuantity > 0")]
    [InlineData("IsBusy &amp;&amp; Quantity > 0 ? DoubleQuantity : 0")]
    public void A_sibling_observed_on_the_same_arm_can_still_refresh_the_computed_value(string expression)
    {
        var fixture = Prepare($"<TextBlock Text='{{= {expression}}}' />", direct: true,
            defines: [WpfNativeBindingCompiler.ActiveBranchesSymbol]);
        fixture.AssertSuccess(1);
        Assert.DoesNotContain(fixture.Result.Diagnostics, d => d.Id == "TX0247");
    }

    [Theory]
    [InlineData("Opaque")]
    [InlineData("PartialTotal")]
    [InlineData("ThroughPartial")]
    public void Opaque_Toolkit_getters_keep_all_routes_without_proposing_unproven_repairs(string property)
    {
        var body = $"<TextBlock Text='{{= IsBusy ? {property} : Quantity}}' />";
        var baseline = Prepare(body, direct: true);
        var optedIn = Prepare(body, direct: true, defines: [WpfNativeBindingCompiler.ActiveBranchesSymbol]);
        var declared = Prepare(body, direct: true, quantity: $"[NotifyPropertyChangedFor(nameof({property}))]",
            defines: [WpfNativeBindingCompiler.ActiveBranchesSymbol]);
        baseline.AssertSuccess(1);
        optedIn.AssertSuccess(1);
        declared.AssertSuccess(1);
        Assert.DoesNotContain(optedIn.Result.Diagnostics, d => d.Id == "TX0247");
        Assert.Equal(baseline.Result.GeneratedSource, optedIn.Result.GeneratedSource);
        Assert.NotEqual(baseline.Result.GeneratedSource, declared.Result.GeneratedSource);
    }

    [Fact]
    public void Independent_Toolkit_getters_can_still_skip_notifications_from_the_other_arm()
    {
        const string body = "<TextBlock Text='{= IsBusy ? DoubleQuantity : DoublePrice}' />";
        var optedIn = Prepare(body, direct: true, quantity: "[NotifyPropertyChangedFor(nameof(DoubleQuantity))]",
            price: "[NotifyPropertyChangedFor(nameof(DoublePrice))]", defines: [WpfNativeBindingCompiler.ActiveBranchesSymbol]);
        optedIn.AssertSuccess(1);
        Assert.DoesNotContain(optedIn.Result.Diagnostics, d => d.Id == "TX0247");
        Assert.NotEqual(Prepare(body, direct: true).Result.GeneratedSource, optedIn.Result.GeneratedSource);
    }

    [Fact]
    public void Expression_hot_reload_retains_the_original_notification_routes()
    {
        const string body = "<TextBlock Text='{= IsBusy ? DoubleQuantity : Quantity}' />";
        var fixture = Prepare(body, direct: true,
            defines: [WpfNativeBindingCompiler.ActiveBranchesSymbol, "DEBUG", "TYPED_XAML_EXPRESSION_HOT_RELOAD"]);
        fixture.AssertSuccess(1);
        Assert.DoesNotContain(fixture.Result.Diagnostics, d => d.Id == "TX0247");
        Assert.Equal(Prepare(body, direct: true).Result.GeneratedSource, fixture.Result.GeneratedSource);
    }

    [Theory]
    [InlineData("DoubleQuantity", 1)]
    [InlineData("DoublePrice", 1)]
    [InlineData("FixedFee", 1)]
    [InlineData("Subtotal", 2)]
    public void Simple_arithmetic_reports_each_missing_input(string property, int count)
    {
        var fixture = Prepare($"<TextBlock Text='{{wx:Bind {property}}}' />");
        fixture.AssertSuccess(1);
        Assert.Equal(count, fixture.Result.Diagnostics.Count(d => d.Id == "TX0247"));
    }

    [Fact]
    public void Editor_offers_separate_repairs_on_the_authored_partial_property_and_field()
    {
        var fixture = Prepare("<TextBlock Text='{wx:Bind Total}' />");
        var notifications = ImmutableArray.CreateBuilder<WpfNotificationCorrection>();
        var token = TestContext.Current.CancellationToken;
        var reference = Assert.Single(WpfBindingReferenceService.FindPropertyReferences(fixture.Input,
            fixture.Compilation, fixture.Options, token, directOnly: false, notifications: notifications));
        Assert.Equal(2, notifications.Count);
        Assert.All(notifications, notification =>
        {
            var edit = notification.Create(fixture.Compilation, reference, token);
            Assert.NotNull(edit);
            Assert.Contains("NotifyPropertyChangedFor(nameof(Total))", edit.Insertion, StringComparison.Ordinal);
            Assert.StartsWith("[ObservableProperty]", edit.Before.Substring(edit.Start), StringComparison.Ordinal);
        });
        Assert.Contains(notifications, n => n.Source is IPropertySymbol { Name: "UnitPrice" });
        Assert.Contains(notifications, n => n.Source is IFieldSymbol { Name: "_quantity" });
    }

    [Fact]
    public void Suggested_nameof_escapes_a_CSharp_keyword()
    {
        var fixture = Prepare("<TextBlock Text='{wx:Bind event}' />", direct: true);
        fixture.AssertSuccess(1);
        var warning = Assert.Single(fixture.Result.Diagnostics, d => d.Id == "TX0247");
        Assert.Contains("nameof(@event)", warning.Message, StringComparison.Ordinal);
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public void Only_an_independent_binding_to_the_computed_value_needs_the_announcement(bool direct)
    {
        var fixture = Prepare("""
            <StackPanel>
              <TextBlock Text="{Binding Charge}" />
              <TextBlock Text="{wx:Bind Charge}" />
              <TextBlock Text="{= UnitPrice * Rate}" />
              <TextBlock Text="{= Charge + 1}" />
              <TextBlock Text="{= Charge + UnitPrice}" />
              <TextBlock Text="{wx:Bind Charge, Mode=OneTime}" />
            </StackPanel>
            """, direct: direct);
        fixture.AssertSuccess(5);
        var diagnostics = fixture.Result.Diagnostics.Where(d => d.Id == "TX0247").ToArray();
        Assert.Equal(new[] { 4, 6 }, diagnostics.Select(d => d.Line));
        Assert.All(diagnostics, d => Assert.Contains("UnitPrice", d.Message, StringComparison.Ordinal));
    }

    [Theory]
    [InlineData("Left", 0)]
    [InlineData("Right", 1)]
    public void Expressions_only_share_notifications_on_the_same_receiver(string other, int expected)
    {
        var fixture = Prepare($"<TextBlock Text='{{= Left.DoubleQuantity + {other}.Quantity}}' />", direct: true);
        fixture.AssertSuccess(1);
        Assert.Equal(expected, fixture.Result.Diagnostics.Count(d => d.Id == "TX0247"));
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public void Computed_chain_reports_only_missing_field_and_partial_property_edges(bool direct)
    {
        var fixture = Prepare("<TextBlock Text='{wx:Bind Total}' />", direct: direct);
        fixture.AssertSuccess(1);
        var diagnostics = fixture.Result.Diagnostics.Where(d => d.Id == "TX0247").ToArray();
        Assert.Equal(2, diagnostics.Length);
        Assert.All(diagnostics, warning =>
        {
            Assert.False(warning.IsError);
            Assert.Equal(NativeTestSchema.FilePath, warning.FilePath);
            Assert.Equal(2, warning.Line);
            Assert.Equal(12, warning.Column);
            Assert.Contains("NotifyPropertyChangedFor(nameof(Total))", warning.Message, StringComparison.Ordinal);
        });
        Assert.Contains(diagnostics, d => d.Message.Contains("'Quantity'") && d.Message.Contains("'_quantity'"));
        Assert.Contains(diagnostics, d => d.Message.Contains("'UnitPrice'"));

        var fixedFixture = Prepare("<TextBlock Text='{wx:Bind Total}' />",
            quantity: "[NotifyPropertyChangedFor(nameof(Subtotal), nameof(Total))]",
            price: "[NotifyPropertyChangedFor(nameof(Total))]", direct: direct);
        fixedFixture.AssertSuccess(1);
        Assert.DoesNotContain(fixedFixture.Result.Diagnostics, d => d.Id == "TX0247");
        Assert.Equal(fixture.Result.BindingCount, fixedFixture.Result.BindingCount);
    }

    [Theory]
    [InlineData("<Button Click=\"{wx:Call Search(), When='HasEquipment &amp;&amp; !IsBusy'}\" />")]
    [InlineData("<Button Command=\"{wx:Call Search(), When='HasEquipment &amp;&amp; !IsBusy'}\" />")]
    [InlineData("<Button IsEnabled='{= HasEquipment &amp;&amp; !IsBusy}' />")]
    [InlineData("<Button IsEnabled='{wx:Bind HasEquipment}' />")]
    public void Missing_guard_notification_points_back_to_the_original_attribute(string body)
    {
        var fixture = Prepare(body);
        Assert.True(fixture.Result.Success, string.Join(Environment.NewLine, fixture.Result.Diagnostics));
        var warning = Assert.Single(fixture.Result.Diagnostics, d => d.Id == "TX0247");
        Assert.Contains("'Equipment'", warning.Message, StringComparison.Ordinal);
        Assert.Contains("'HasEquipment'", warning.Message, StringComparison.Ordinal);
        var editor = new WpfNativeBindingCompiler(false).PrepareForEditor(fixture.Input, fixture.Compilation, fixture.Options,
            namespaceOnly: false, TestContext.Current.CancellationToken);
        var span = editor.DiagnosticSpans![warning];
        Assert.Contains("HasEquipment", fixture.Input.Text.Substring(span.Start, span.Length), StringComparison.Ordinal);
        var notifications = ImmutableArray.CreateBuilder<WpfNotificationCorrection>();
        var token = TestContext.Current.CancellationToken;
        var references = WpfBindingReferenceService.FindPropertyReferences(fixture.Input, fixture.Compilation,
            fixture.Options, token, directOnly: false, notifications: notifications);
        var reference = Assert.Single(references, r => r.Property.Name == "HasEquipment");
        Assert.Equal("HasEquipment", fixture.Input.Text.Substring(reference.Span.Start, reference.Span.Length));
        Assert.NotNull(Assert.Single(notifications).Create(fixture.Compilation, reference, token));
        var repaired = Prepare(body, equipment: "[NotifyPropertyChangedFor(nameof(HasEquipment))]");
        Assert.True(repaired.Result.Success);
        Assert.DoesNotContain(repaired.Result.Diagnostics, d => d.Id == "TX0247");
    }

    [Theory]
    [InlineData("<TextBlock Text='{wx:Bind Total, Mode=OneTime}' />")]
    [InlineData("<TextBlock Text='{= Total + UnitPrice + Quantity}' />")]
    [InlineData("<TextBlock Text='{wx:Bind Opaque}' />")]
    [InlineData("<TextBlock Text='{wx:Bind Manual}' />")]
    [InlineData("<TextBlock Text='{wx:Bind Cycle}' />")]
    [InlineData("<TextBlock Text='{Binding Total}' />")]
    public void Unsupported_and_independently_refreshed_consumers_are_quiet(string body)
    {
        var fixture = Prepare(body);
        Assert.True(fixture.Result.Success, string.Join(Environment.NewLine, fixture.Result.Diagnostics));
        Assert.DoesNotContain(fixture.Result.Diagnostics, d => d.Id == "TX0247");
    }

    [Theory]
    [InlineData("partial void OnEquipmentChanged(string value) { OnPropertyChanged(nameof(HasEquipment)); }")]
    [InlineData("protected override void OnPropertyChanged(string name) => base.OnPropertyChanged(name);")]
    [InlineData("public Invoice() { PropertyChanged += (sender, e) => { }; }")]
    public void Custom_notification_paths_prevent_a_speculative_fix(string hook)
    {
        var fixture = Prepare("<Button IsEnabled='{wx:Bind HasEquipment}' />", hook: hook);
        fixture.AssertSuccess(1);
        Assert.DoesNotContain(fixture.Result.Diagnostics, d => d.Id == "TX0247");
    }

    [Fact]
    public void Inherited_model_is_checked_and_unrelated_attribute_contracts_are_ignored()
    {
        const string body = "<Button IsEnabled='{wx:Bind HasEquipment}' />";
        var inherited = Prepare(body, dataType: "local:SpecialInvoice");
        inherited.AssertSuccess(1);
        Assert.Single(inherited.Result.Diagnostics, d => d.Id == "TX0247");
        var unrelated = Prepare(body, reference: NativeTestSchema.ControlReference("Other.Mvvm", Contracts));
        unrelated.AssertSuccess(1);
        Assert.DoesNotContain(unrelated.Result.Diagnostics, d => d.Id == "TX0247");
    }

    internal static NativeFixture Prepare(string body, string quantity = "", string price = "", string equipment = "",
        string hook = "", string dataType = "local:Invoice", bool direct = false, MetadataReference? reference = null,
        string[]? defines = null) =>
        NativeTestSchema.Prepare(body, dataType, reference: reference ?? Toolkit.Value, directBindings: direct, defines: defines, extraSource: $$"""
            using CommunityToolkit.Mvvm.ComponentModel;
            using System.CodeDom.Compiler;
            namespace NativePrepareFixture;
            public sealed class SpecialInvoice : Invoice { }
            public partial class Invoice : ObservableObject
            {
                [ObservableProperty] {{quantity}} private int _quantity;
                [ObservableProperty] {{price}} public partial decimal UnitPrice { get; set; }
                [ObservableProperty] {{equipment}} private string equipment = "";
                public int Rate => 10;
                public int FixedRate { get; } = 10;
                public int FixedFee => FixedRate * Quantity;
                public int @event => Quantity * 2;
                public decimal Charge => UnitPrice * Rate;
                public Invoice Left { get; set; } = null!;
                public Invoice Right { get; set; } = null!;
                public int DoubleQuantity => Quantity * 2;
                public decimal DoublePrice => UnitPrice * 2;
                public decimal Subtotal => Quantity * UnitPrice;
                public decimal Total { get { return Subtotal + 5m; } }
                public bool HasEquipment => !string.IsNullOrWhiteSpace(Equipment);
                public bool IsBusy { get; set; }
                public void Search() { }
                public decimal Opaque => Quantity * ReadValue();
                public partial int PartialTotal { get; }
                public int ThroughPartial => PartialTotal + 1;
                private decimal ReadValue() => UnitPrice;
                public decimal Manual => ManualQuantity * 2;
                public decimal ManualQuantity { get; set; }
                public decimal Cycle => Cycle;
                {{hook}}
            }
            public partial class Invoice
            {
                public partial int PartialTotal => Quantity * 10;
                private decimal price;
                [GeneratedCode("CommunityToolkit.Mvvm.SourceGenerators.ObservablePropertyGenerator", "8.4")]
                public int Quantity { get => this._quantity; set => _quantity = value; }
                [GeneratedCode("CommunityToolkit.Mvvm.SourceGenerators.ObservablePropertyGenerator", "8.4")]
                public partial decimal UnitPrice { get => price; set => price = value; }
                [GeneratedCode("CommunityToolkit.Mvvm.SourceGenerators.ObservablePropertyGenerator", "8.4")]
                public string Equipment { get => equipment; set => equipment = value; }
                partial void OnEquipmentChanged(string value);
            }
            """);

    private const string Contracts = """
        using System;
        using System.ComponentModel;
        namespace CommunityToolkit.Mvvm.ComponentModel
        {
            public abstract class ObservableObject : INotifyPropertyChanged
            {
                public event PropertyChangedEventHandler PropertyChanged;
                protected virtual void OnPropertyChanged(string name) => PropertyChanged?.Invoke(this, new PropertyChangedEventArgs(name));
            }
            public sealed class ObservablePropertyAttribute : Attribute { }
            [AttributeUsage(AttributeTargets.Field | AttributeTargets.Property, AllowMultiple = true)]
            public sealed class NotifyPropertyChangedForAttribute : Attribute
            {
                public NotifyPropertyChangedForAttribute(string name, params string[] additional) { }
            }
        }
        """;
}
