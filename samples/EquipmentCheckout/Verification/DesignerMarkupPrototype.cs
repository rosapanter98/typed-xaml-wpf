using System.Windows.Data;
using System.Windows.Markup;

[assembly: XmlnsDefinition("urn:wxsg", "EquipmentCheckout.Verification.DesignPrototype")]

namespace EquipmentCheckout.Verification.DesignPrototype;

public sealed class BindExtension : Binding
{
    public BindExtension() => Mode = BindingMode.OneWay;
    public BindExtension(string path) : base(path) => Mode = BindingMode.OneWay;
}