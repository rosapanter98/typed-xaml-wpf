using System;
using System.Globalization;
using System.Resources;
using System.Windows.Controls;
using System.Windows.Data;
using System.Windows.Markup;

namespace NativeFrameworkSmoke
{
    public partial class LocalizedLabel : UserControl
    {
        public LocalizedLabel() => InitializeComponent();
    }

    public static class Messages
    {
        public static ResourceManager ResourceManager { get; } = new Catalog();
        public static string Total => ResourceManager.GetString(nameof(Total));

        private sealed class Catalog : ResourceManager
        {
            public override string GetString(string name, CultureInfo culture) =>
                name == nameof(Total) ? "{{{0:F1}}} / {{{0,6:N1}}} / {{{{OK}}}} / {0:0.00}}}}}" : null;
        }
    }

    internal static partial class Program
    {
        static partial void CheckFormattedMessages()
        {
            var view = new LocalizedLabel { DataContext = new Model { Amount = 5.1m } };
            Pump();
            const string english = "{5.1} / {   5.1} / {{OK}} / 5.10}}";
            if (view.Label.Text != "{5,1} / {   5,1} / {{OK}} / 5,10}}")
                throw new InvalidOperationException("Escaped braces changed the localized value: " + view.Label.Text);
            view.Language = XmlLanguage.GetLanguage("en-US");
            if (view.Label.Text != english)
                throw new InvalidOperationException("The formatted label did not switch language: " + view.Label.Text);
            var binding = BindingOperations.GetMultiBinding(view.Label, TextBlock.TextProperty);
            var invariant = binding.Converter.Convert(new object[] { null, 5.1m }, typeof(string),
                binding.ConverterParameter, CultureInfo.InvariantCulture);
            if (!Equals(invariant, english))
                throw new InvalidOperationException("Incorrect invariant formatting: " + invariant);
            Console.WriteLine("Formatted net481 localized messages passed.");
        }
    }
}
