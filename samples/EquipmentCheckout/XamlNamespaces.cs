using System.Windows.Markup;

[assembly: XmlnsPrefix(EquipmentCheckout.CheckoutXamlNamespaces.TypedUri, "tx")]
[assembly: XmlnsPrefix(EquipmentCheckout.CheckoutXamlNamespaces.TypedUri, "wx")]

namespace EquipmentCheckout;

internal static class CheckoutXamlNamespaces
{
#if CHECKOUT_TYPED_XAML_0_1
    internal const string TypedUri = "urn:wxsg";
#else
    internal const string TypedUri = "urn:typed-xaml";
#endif
}
