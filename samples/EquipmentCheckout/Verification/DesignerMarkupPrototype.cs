using System.Windows.Data;
using System.Windows.Markup;

#if CHECKOUT_TYPED_XAML_0_1
[assembly: XmlnsDefinition(EquipmentCheckout.CheckoutXamlNamespaces.TypedUri, "EquipmentCheckout.Verification.DesignPrototype")]
#endif

namespace EquipmentCheckout.Verification.DesignPrototype;

public sealed class BindExtension : Binding
{
    public BindExtension() => Mode = BindingMode.OneWay;
    public BindExtension(string path) : base(path) => Mode = BindingMode.OneWay;
}