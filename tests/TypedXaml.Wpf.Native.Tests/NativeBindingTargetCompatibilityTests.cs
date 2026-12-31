using System;
using System.Linq;
using Xunit;

namespace TypedXaml.Wpf.Native.Tests;

public sealed class NativeBindingTargetCompatibilityTests
{
    [Theory]
    [InlineData("Selected", "Supplier")]
    [InlineData("Selected", "Suppliers[0]")]
    [InlineData("Options", "KnownSuppliers")]
    [InlineData("Options", "SupplierArray")]
    public void Inherited_generic_registration_rejects_the_wrong_model_at_the_authored_binding(string property, string path)
    {
        var value = "{Bind " + path + "}";
        var fixture = Prepare("<local:CustomerPicker " + property + "=\"" + value + "\"/>");
        fixture.AssertFailure("TX0248");
        var error = Assert.Single(fixture.Result.Diagnostics, diagnostic => diagnostic.IsError);
        Assert.Equal(2, error.Line);
        Assert.Equal(fixture.Input.FilePath, error.FilePath);
        Assert.Contains(path, error.Message, StringComparison.Ordinal);
        Assert.Contains("Supplier", error.Message, StringComparison.Ordinal);
        Assert.Contains("Customer", error.Message, StringComparison.Ordinal);
        Assert.Contains("." + property, error.Message, StringComparison.Ordinal);
        var span = fixture.Result.DiagnosticSpans[error];
        Assert.Equal(value, fixture.Input.Text.Substring(span.Start, span.Length));
    }

    [Fact]
    public void Root_inference_and_named_paths_preserve_the_registered_target_check()
    {
        var fixture = NativeTestSchema.Prepare("""
            <StackPanel>
              <local:CustomerPicker Selected="{Bind Supplier}" />
              <local:CustomerPicker Selected="{Bind #Host.Supplier}" />
            </StackPanel>
            """, dataType: null, declarations: """x:Name="Host" wx:Scope.DataType="Auto" """,
            implicitExtensions: true, extraSource: Source + "\n" + """
            public partial class View
            {
                public View(Loan loan) => DataContext = loan;
                public Supplier Supplier => new();
            }
            """);
        fixture.AssertFailure("TX0248");
        Assert.Collection(fixture.Result.Diagnostics.Where(d => d.IsError).OrderBy(d => d.Line),
            d => Assert.Contains("'Supplier'", d.Message, StringComparison.Ordinal),
            d => Assert.Contains("'#Host.Supplier'", d.Message, StringComparison.Ordinal));
    }

    [Fact]
    public void Explicit_one_way_and_two_way_use_the_registered_value_type_even_with_an_object_wrapper()
    {
        var fixture = Prepare("""
            <StackPanel>
              <local:Editor Value="{wx:Bind Supplier, Mode=OneWay}" />
              <local:Editor Value="{wx:Bind Supplier, Mode=TwoWay}" />
            </StackPanel>
            """);
        fixture.AssertFailure("TX0248");
        Assert.Equal(new[] { 3, 4 }, fixture.Result.Diagnostics.Where(item => item.Id == "TX0248").Select(item => item.Line));
    }

    [Fact]
    public void Correct_closed_types_and_collection_variance_are_accepted_in_the_same_view()
    {
        Prepare("""
            <StackPanel>
              <local:CustomerPicker Selected="{Bind Customer}" Options="{Bind Customers}" />
              <local:SupplierPicker Selected="{Bind Supplier}" Options="{Bind Suppliers}" />
              <local:CustomerPicker Selected="{Bind Preferred}" Options="{Bind PreferredCustomers}" />
            </StackPanel>
            """).AssertSuccess(6);
    }

    [Theory]
    [InlineData("Supplier, Converter={StaticResource SupplierToCustomer}")]
    [InlineData("Supplier, StringFormat='{}{0}'")]
    [InlineData("Supplier, TargetNullValue={x:Null}")]
    [InlineData("Supplier, FallbackValue={x:Null}")]
    [InlineData("Supplier, Mode=OneWayToSource")]
    [InlineData("Unknown")]
    [InlineData("Dynamic")]
    [InlineData("Contact")]
    [InlineData("Convertible")]
    [InlineData("ConvertedMember")]
    [InlineData("Described")]
    [InlineData("UserConverted")]
    public void Runtime_or_converted_values_are_left_to_WPF(string path)
    {
        Prepare("<local:CustomerPicker Selected=\"{Bind " + path + "}\"/>").AssertSuccess(1);
    }

    [Fact]
    public void A_converter_on_the_target_or_an_object_registration_is_not_an_incompatible_contract()
    {
        Prepare("""
            <StackPanel>
              <local:ConvertedPicker Selected="{Bind Supplier}" />
              <local:Editor Any="{Bind Supplier}" />
              <local:Editor Unproven="{Bind Supplier}" />
            </StackPanel>
            """).AssertSuccess(3);
    }

    [Theory]
    [InlineData("Shared")]
    [InlineData("SharedList")]
    public void A_declared_interface_or_base_class_can_hide_a_second_compatible_item_type(string path)
    {
        Prepare("<local:CustomerPicker Options='{Bind " + path + "}'/>").AssertSuccess(1);
    }

    [Fact]
    public void Ordinary_binding_keeps_runtime_conversion()
    {
        Prepare("<local:CustomerPicker Selected='{Binding Supplier}'/>").AssertSuccess(0);
    }

    [Fact]
    public void Third_party_metadata_wrappers_are_not_proof_of_the_registered_type()
    {
        var controls = NativeTestSchema.ControlReference("PickerLibrary", """
            using System.Windows;
            namespace External;
            public class Picker<T> : FrameworkElement
            {
                public static readonly DependencyProperty SelectedProperty =
                    DependencyProperty.Register(nameof(Selected), typeof(object), typeof(Picker<T>));
                public T Selected { get => (T)GetValue(SelectedProperty); set => SetValue(SelectedProperty, value); }
            }
            """);
        NativeTestSchema.Prepare("<local:CustomerPicker Selected='{wx:Bind Child}'/>", extraSource: """
            namespace NativePrepareFixture;
            public sealed class Customer { }
            public sealed class CustomerPicker : External.Picker<Customer> { }
            """, reference: controls).AssertSuccess(1);
    }

    [Fact]
    public void Stock_WPF_and_custom_numeric_conversions_remain_available()
    {
        Prepare("""
            <StackPanel>
              <Slider Value="{Bind Count, Mode=OneWay}" />
              <Border Background="{Bind Name}" Visibility="{Bind Flag}" />
              <TextBlock Text="{Bind Supplier}" />
              <local:Editor Number="{Bind Count}" />
            </StackPanel>
            """).AssertSuccess(5);
    }

    private static NativeFixture Prepare(string body) =>
        NativeTestSchema.Prepare(body, "local:Loan", extraSource: Source, implicitExtensions: true);

    private const string Source = """
        using System.Collections.Generic;
        using System.ComponentModel;
        using System.Windows;
        namespace NativePrepareFixture;

        public sealed class Supplier { }
        public sealed class SupplierList : List<Supplier> { }
        public interface IContact { }
        public class Customer : IContact { }
        public sealed class PreferredCustomer : Customer { }
        [TypeConverter(typeof(TypeConverter))]
        public class ConvertedBase { }
        public sealed class Converted : ConvertedBase { }
        public sealed class CustomProvider : TypeDescriptionProvider { }
        [TypeDescriptionProvider(typeof(CustomProvider))]
        public sealed class Described { }
        public sealed class Both : List<Supplier>, IEnumerable<Customer>
        {
            IEnumerator<Customer> IEnumerable<Customer>.GetEnumerator() => new List<Customer>().GetEnumerator();
        }
        public sealed class UserConverted
        {
            public static implicit operator Customer(UserConverted value) => new();
        }
        public sealed class Loan : Model
        {
            public Supplier Supplier { get; set; } = new();
            public Customer Customer => new();
            public PreferredCustomer Preferred => new();
            public List<Supplier> Suppliers => new();
            public SupplierList KnownSuppliers => new();
            public IEnumerable<Supplier> Shared => new Both();
            public List<Supplier> SharedList => new Both();
            public Supplier[] SupplierArray => new Supplier[1];
            public List<Customer> Customers => new();
            public List<PreferredCustomer> PreferredCustomers => new();
            public object Unknown => Customer;
            public dynamic Dynamic => Customer;
            public IContact Contact => Customer;
            public Converted Convertible => new();
            public Described Described => new();
            [TypeConverter(typeof(TypeConverter))]
            public Supplier ConvertedMember => Supplier;
            public UserConverted UserConverted => new();
        }
        public class Picker<T> : System.Windows.Controls.ComboBox where T : class
        {
            public static readonly DependencyProperty SelectedProperty =
                DependencyProperty.Register(nameof(Selected), typeof(T), typeof(Picker<T>));
            public T Selected { get => (T)GetValue(SelectedProperty); set => SetValue(SelectedProperty, value); }
            public static readonly DependencyProperty OptionsProperty =
                DependencyProperty.Register(nameof(Options), typeof(IEnumerable<T>), typeof(Picker<T>));
            public IEnumerable<T> Options { get => (IEnumerable<T>)GetValue(OptionsProperty); set => SetValue(OptionsProperty, value); }
        }
        public sealed class CustomerPicker : Picker<Customer> { }
        public sealed class SupplierPicker : Picker<Supplier> { }
        public sealed class ConvertedPicker : Picker<Converted> { }
        public sealed class Editor : FrameworkElement
        {
            public static readonly DependencyProperty ValueProperty =
                DependencyProperty.Register(nameof(Value), typeof(Customer), typeof(Editor));
            public object Value { get => GetValue(ValueProperty); set => SetValue(ValueProperty, value); }
            public static readonly DependencyProperty AnyProperty =
                DependencyProperty.Register(nameof(Any), typeof(object), typeof(Editor));
            public Customer Any { get => (Customer)GetValue(AnyProperty); set => SetValue(AnyProperty, value); }
            public static readonly DependencyProperty UnprovenProperty = CreateProperty();
            private static DependencyProperty CreateProperty() =>
                DependencyProperty.Register(nameof(Unproven), typeof(object), typeof(Editor));
            public Customer Unproven { get => (Customer)GetValue(UnprovenProperty); set => SetValue(UnprovenProperty, value); }
            public static readonly DependencyProperty NumberProperty =
                DependencyProperty.Register(nameof(Number), typeof(double?), typeof(Editor));
            public double? Number { get => (double?)GetValue(NumberProperty); set => SetValue(NumberProperty, value); }
        }
        """;
}
