using System.IO;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Documents;
using System.Windows.Input;

namespace EquipmentCheckout.Verification;

public partial class CompiledReceiptProbe : Window
{
    public CompiledReceiptProbe() => InitializeComponent();
}

internal static class CheckoutReceiptSmoke
{
    internal static void Run(string output)
    {
        const string key = "TypedXaml.WindowPlacementDirectory";
        var original = AppContext.GetData(key);
        var folder = Path.Combine(output, "receipts", Guid.NewGuid().ToString("N"));
        AppContext.SetData(key, folder);
        try
        {
            var draft = new LoanSearchDraft { Equipment = "Camera  ·  SN 28-3401" };
            var first = new CompiledReceiptProbe { DataContext = draft, Width = 425, Height = 196 };
            first.Show();
            try
            {
                HeadlessWindow.Pump();
                var serial = first.Serial;
                var stock = new TextBlock { Text = draft.Equipment };
                Require(serial.Focusable && !stock.Focusable && serial.Text == stock.Text, "Only the opted-in text is focusable.");
                Require(!ApplicationCommands.Copy.CanExecute(null, serial), "No initial selection.");
                ApplicationCommands.SelectAll.Execute(null, serial);
                HeadlessWindow.Pump();
                var layer = AdornerLayer.GetAdornerLayer(serial);
                Require(ApplicationCommands.Copy.CanExecute(null, serial) && layer?.GetAdorners(serial)?.Length == 1,
                    "Ctrl+A selects text for copying without editing the model.");
                draft.Equipment = "Laser  ·  SN 12-4055";
                HeadlessWindow.Pump();
                Require(!ApplicationCommands.Copy.CanExecute(null, serial), "Do not copy stale text after a model update.");
                ApplicationCommands.SelectAll.Execute(null, serial);
                Require(serial.Text == draft.Equipment && serial.GetBindingExpression(TextBlock.TextProperty) != null &&
                    ApplicationCommands.Copy.CanExecute(null, serial), "Selection preserves live text bindings.");
            }
            finally { first.Close(); }

            var path = Directory.GetFiles(folder, "*.placement").Single();
            var restored = new CompiledReceiptProbe();
            restored.Show();
            try
            {
                Require(Math.Abs(restored.ActualWidth - 425) < 2 && Math.Abs(restored.ActualHeight - 196) < 2,
                    "Closing and reopening restores the receipt size.");
                static void Cancel(object? sender, System.ComponentModel.CancelEventArgs e) => e.Cancel = true;
                var saved = File.ReadAllText(path);
                restored.Closing += Cancel;
                restored.Width = 500;
                restored.Close();
                restored.Closing -= Cancel;
                Require(File.ReadAllText(path) == saved, "A cancelled close must not replace the previous placement.");
            }
            finally { restored.Close(); }

            File.WriteAllLines(path, ["-500000,-500000,390,180", "Normal"]);
            var moved = new CompiledReceiptProbe();
            moved.Show();
            try
            {
                Require(moved.Left >= SystemParameters.VirtualScreenLeft - 2 && moved.Top >= SystemParameters.VirtualScreenTop - 2,
                    "Missing displays must not strand the receipt off-screen.");
            }
            finally { moved.Close(); }

            File.WriteAllText(path, "invalid");
            var fallback = new CompiledReceiptProbe();
            fallback.Show();
            try { Require(fallback.Width == 390 && fallback.Height == 180, "Invalid placement keeps XAML defaults."); }
            finally { fallback.Close(); }
            Console.WriteLine("PASS  selectable receipt preserves bindings and restores usable window placement");
        }
        finally { AppContext.SetData(key, original); }
    }

    private static void Require(bool condition, string message)
    {
        if (!condition) throw new InvalidOperationException(message);
    }
}
