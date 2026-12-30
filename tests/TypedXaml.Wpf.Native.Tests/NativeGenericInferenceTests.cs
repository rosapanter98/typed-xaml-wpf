using System;
using Xunit;

namespace TypedXaml.Wpf.Native.Tests;

public sealed class NativeGenericInferenceTests
{
    [Theory]
    [InlineData("Auto", "ItemsSource", "Clients")]
    [InlineData("Auto", "ItemsSource", "Store.Clients")]
    [InlineData("Auto", "ItemsSource", "ClientArray")]
    [InlineData("Auto", "Options", "Clients")]
    [InlineData("local:Client", "ItemsSource", "Clients")]
    [InlineData("local:Notify", "ItemsSource", "Clients")]
    [InlineData("local:Client", "Options", "Clients")]
    public void Generic_child_uses_the_collection_element_in_an_inline_template(string type, string property, string path)
    {
        var fixture = Prepare($$"""
            <local:Picker wx:TypeArguments="{{type}}" {{property}}="{wx:Bind {{path}}}">
              <local:Picker.ItemTemplate>
                <DataTemplate><TextBlock Text="{wx:Bind ClientName}" /></DataTemplate>
              </local:Picker.ItemTemplate>
            </local:Picker>
            """);
        fixture.AssertSuccess(2);
        Assert.Contains("global::NativePrepareFixture.Client", fixture.Result.GeneratedSource, StringComparison.Ordinal);
        Assert.DoesNotContain("TypeArguments", fixture.Result.PreparedXaml, StringComparison.Ordinal);
    }

    [Fact]
    public void The_canonical_base_property_preserves_the_template_scope()
    {
        var fixture = Prepare("""
            <local:Picker wx:TypeArguments="Auto" ItemsSource="{wx:Bind Clients}">
              <ComboBox.ItemTemplate>
                <DataTemplate><TextBlock Text="{wx:Bind ClientName}" /></DataTemplate>
              </ComboBox.ItemTemplate>
            </local:Picker>
            """);
        fixture.AssertSuccess(2);
    }

    [Fact]
    public void A_property_element_template_type_must_match_the_collection()
    {
        var fixture = Prepare("""
            <local:Picker wx:TypeArguments="Auto" ItemsSource="{wx:Bind Clients}">
              <local:Picker.ItemTemplate>
                <DataTemplate>
                  <DataTemplate.DataType><x:Type TypeName="local:Vendor" /></DataTemplate.DataType>
                  <TextBlock Text="{wx:Bind VendorName}" />
                </DataTemplate>
              </local:Picker.ItemTemplate>
            </local:Picker>
            """);
        fixture.AssertFailure("TX0249");
    }

    [Fact]
    public void Element_conversion_operators_do_not_change_the_row_that_WPF_presents()
    {
        var fixture = Prepare("""
            <local:Picker wx:TypeArguments="Auto" ItemsSource="{wx:Bind Clients}">
              <local:Picker.ItemTemplate>
                <DataTemplate x:DataType="local:Projection"><TextBlock Text="{wx:Bind Title}" /></DataTemplate>
              </local:Picker.ItemTemplate>
            </local:Picker>
            """);
        fixture.AssertFailure("TX0249");
    }

    [Theory]
    [InlineData("Auto")]
    [InlineData("local:Client")]
    public void Template_members_are_checked_on_the_row_even_if_the_outer_model_has_the_member(string type)
    {
        var fixture = Prepare($$"""
            <local:Picker wx:TypeArguments="{{type}}" ItemsSource="{wx:Bind Clients}">
              <local:Picker.ItemTemplate>
                <DataTemplate><TextBlock Text="{wx:Bind OuterName}" /></DataTemplate>
              </local:Picker.ItemTemplate>
            </local:Picker>
            """);
        fixture.AssertFailure("TX0215");
        Assert.Contains(fixture.Result.Diagnostics, d => d.Message.Contains("OuterName", StringComparison.Ordinal));
    }

    [Theory]
    [InlineData("ItemsSource='{wx:Bind Names}'")]
    [InlineData("ItemsSource='{wx:Bind Ambiguous}'")]
    [InlineData("ItemsSource='{wx:Bind Unknown}'")]
    [InlineData("ItemsSource='{wx:Bind Redirected}'")]
    [InlineData("ItemsSource='{Binding Clients}'")]
    [InlineData("ItemsSource='{wx:Bind Clients, Converter={StaticResource Warp}}'")]
    [InlineData("ItemsSource='{wx:Bind Clients}' Options='{wx:Bind Vendors}'")]
    [InlineData("ItemsSource='{wx:Bind Clients}' DataContext='{Binding Store}'")]
    [InlineData("Tag='{wx:Bind Clients}'")]
    [InlineData("Unrelated='{wx:Bind Vendors}'")]
    public void Auto_needs_unambiguous_typed_collection_evidence(string attributes) =>
        Prepare($"<local:Picker wx:TypeArguments='Auto' {attributes} />").AssertFailure("TX0249");

    [Theory]
    [InlineData("Options", "local:Picker.ItemsSource")]
    [InlineData("Options", "ComboBox.ItemsSource")]
    [InlineData("ItemsSource", "local:Picker.Options")]
    public void A_second_collection_as_a_property_element_also_makes_Auto_ambiguous(string source, string property)
    {
        var fixture = Prepare($$"""
            <local:Picker wx:TypeArguments="Auto" {{source}}="{wx:Bind Clients}">
              <{{property}}><Binding Path="Vendors" /></{{property}}>
            </local:Picker>
            """);
        fixture.AssertFailure("TX0249");
    }

    [Theory]
    [InlineData("ItemsSource", "DataContext", "Store")]
    [InlineData("Options", "ItemsSource", "Vendors")]
    public void Auto_rejects_context_and_collection_redirection_in_a_control_style(string source, string member, string path)
    {
        var fixture = Prepare($$"""
            <UserControl.Resources>
              <Style x:Key="PickerStyle" TargetType="ComboBox">
                <Setter Property="{{member}}" Value="{Binding {{path}}}" />
              </Style>
            </UserControl.Resources>
            <local:Picker wx:TypeArguments="Auto" {{source}}="{wx:Bind Clients}" Style="{StaticResource PickerStyle}" />
            """);
        fixture.AssertFailure("TX0249");
    }

    [Theory]
    [InlineData("ItemsSource")]
    [InlineData("Options")]
    public void A_misspelled_collection_name_keeps_the_binding_diagnostic_and_suggestion(string property)
    {
        var fixture = Prepare($$"""
            <local:Picker wx:TypeArguments="Auto"
                          {{property}}="{wx:Bind Clienst}" />
            """);
        fixture.AssertFailure("TX0215");
        var diagnostic = Assert.Single(fixture.Result.Diagnostics);
        Assert.Equal(3, diagnostic.Line);
        Assert.Contains("Clienst", diagnostic.Message, StringComparison.Ordinal);
        Assert.Contains("Clients", diagnostic.Message, StringComparison.Ordinal);
    }

    [Fact]
    public void An_explicit_local_scope_can_prove_the_collection_after_a_context_boundary()
    {
        var fixture = Prepare("""
            <local:Picker wx:TypeArguments="Auto" x:DataType="local:Store" DataContext="{Binding Store}"
                          ItemsSource="{wx:Bind Clients}" />
            """);
        fixture.AssertSuccess(1);
    }

    [Theory]
    [InlineData("ItemsSource")]
    [InlineData("Options")]
    public void Explicit_arguments_reject_an_incompatible_collection(string property)
    {
        var fixture = Prepare($$"""<local:Picker wx:TypeArguments="local:Client" {{property}}="{wx:Bind Vendors}" />""");
        fixture.AssertFailure("TX0249");
        Assert.Contains(fixture.Result.Diagnostics, d => d.Message.Contains("Vendor") && d.Message.Contains("Client"));
    }

    [Theory]
    [InlineData("Auto", "DataType='{x:Type local:Vendor}'")]
    [InlineData("Auto", "x:DataType='local:Vendor'")]
    [InlineData("local:Client", "wx:Scope.DataType='local:Vendor'")]
    public void A_template_cannot_claim_an_unrelated_row_type(string type, string declaration)
    {
        var fixture = Prepare($$"""
            <local:Picker wx:TypeArguments="{{type}}" ItemsSource="{wx:Bind Clients}">
              <local:Picker.ItemTemplate>
                <DataTemplate {{declaration}}><TextBlock Text="{wx:Bind VendorName}" /></DataTemplate>
              </local:Picker.ItemTemplate>
            </local:Picker>
            """);
        fixture.AssertFailure("TX0249");
        var diagnostic = Assert.Single(fixture.Result.Diagnostics, d => d.Id == "TX0249");
        Assert.Contains("Vendor", diagnostic.Message, StringComparison.Ordinal);
        Assert.Contains("Client", diagnostic.Message, StringComparison.Ordinal);
    }

    [Fact]
    public void Unknown_container_styles_do_not_prove_a_generic_template_scope()
    {
        var fixture = Prepare("""
            <local:Picker wx:TypeArguments="Auto" ItemsSource="{wx:Bind Clients}" ItemContainerStyle="{StaticResource External}">
              <local:Picker.ItemTemplate>
                <DataTemplate><TextBlock Text="{wx:Bind ClientName}" /></DataTemplate>
              </local:Picker.ItemTemplate>
            </local:Picker>
            """);
        fixture.AssertFailure("TX0215");
    }

    [Theory]
    [InlineData("MinWidth", "156", "Client", null)]
    [InlineData("MinWidth", "156", "Vendor", "TX0249")]
    [InlineData("ItemContainerStyle", "{StaticResource External}", "Client", "TX0215")]
    public void A_local_control_style_can_preserve_or_redirect_the_item_contract(
        string property, string value, string item, string? expected)
    {
        var annotation = item == "Client" ? "" : "x:DataType='local:Vendor'";
        var fixture = Prepare($$"""
            <UserControl.Resources>
              <Style x:Key="PickerStyle" TargetType="ComboBox">
                <Setter Property="{{property}}" Value="{{value}}" />
              </Style>
            </UserControl.Resources>
            <local:Picker wx:TypeArguments="Auto" ItemsSource="{wx:Bind Clients}" Style="{StaticResource PickerStyle}">
              <local:Picker.ItemTemplate>
                <DataTemplate {{annotation}}><TextBlock Text="{wx:Bind {{item}}Name}" /></DataTemplate>
              </local:Picker.ItemTemplate>
            </local:Picker>
            """);
        if (expected is null) fixture.AssertSuccess(2);
        else fixture.AssertFailure(expected);
    }

    private static NativeFixture Prepare(string body) =>
        NativeTestSchema.Prepare(body, "local:Catalog", extraSource: """
            using System.Collections;
            using System.Collections.Generic;
            using System.Collections.ObjectModel;
            using System.ComponentModel;
            using System.Windows;
            using System.Windows.Controls;
            namespace NativePrepareFixture;
            public class Picker<T> : ComboBox
            {
                public static readonly DependencyProperty OptionsProperty =
                    DependencyProperty.Register(nameof(Options), typeof(IEnumerable<T>), typeof(Picker<T>));
                public IEnumerable<T> Options
                {
                    get => (IEnumerable<T>)GetValue(OptionsProperty);
                    set => SetValue(OptionsProperty, value);
                }
                public IEnumerable<Vendor> Unrelated { get; set; } = null!;
            }
            public abstract class Notify : INotifyPropertyChanged
            {
                public event PropertyChangedEventHandler? PropertyChanged;
            }
            public sealed class Client : Notify { public string ClientName => ""; }
            public sealed class Vendor : Notify { public string VendorName => ""; }
            public sealed class Projection : Notify
            {
                public string Title => "";
                public static implicit operator Projection(Client value) => new();
            }
            public sealed class Store : Notify { public List<Client> Clients { get; } = new(); }
            public sealed class Catalog : Notify
            {
                public string OuterName => "";
                public Store Store { get; } = new();
                public ObservableCollection<Client> Clients { get; } = new();
                public List<Vendor> Vendors { get; } = new();
                public Client[] ClientArray => [];
                public string Names => "";
                public IEnumerable<object> Unknown => [];
                public Both Ambiguous => null!;
                public ViewFactory Redirected => null!;
            }
            public sealed class Both : IEnumerable<Client>, IEnumerable<Vendor>
            {
                IEnumerator<Client> IEnumerable<Client>.GetEnumerator() => null!;
                IEnumerator<Vendor> IEnumerable<Vendor>.GetEnumerator() => null!;
                IEnumerator IEnumerable.GetEnumerator() => null!;
            }
            public sealed class ViewFactory : List<Client>, ICollectionViewFactory
            {
                public ICollectionView CreateView() => null!;
            }
            """);
}
