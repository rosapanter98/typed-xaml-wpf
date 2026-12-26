using System;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Interop;

namespace NativeFrameworkSmoke
{
    public partial class NumberEditor : UserControl
    {
        public NumberEditor() => InitializeComponent();
    }

    public sealed class Ledger
    {
        public Entry[] Rows { get; } = new[] { new Entry() };
    }

    public sealed class Entry
    {
        public double? Rate { get; set; } = 1.2345678901234567;
        public float Weight { get; set; } = 1.2345678f;
        public decimal Amount { get; set; } = 1234.56789m;
    }

    internal static partial class Program
    {
        static partial void CheckFormattedNumbers()
        {
            var ledger = new Ledger();
            var row = ledger.Rows[0];
            var view = new NumberEditor { DataContext = ledger };
            var grid = view.Numbers;
            using (var host = new HwndSource(new HwndSourceParameters("Numbers") { WindowStyle = 0, Width = 600, Height = 160 }))
            {
                host.RootVisual = view;
                view.Measure(new Size(600, 160));
                view.Arrange(new Rect(0, 0, 600, 160));
                Pump();
                // Framework's default conversion can omit significant digits.
                var culture = grid.Language.GetSpecificCulture();
                if (!Equals(grid.Columns[0].OnCopyingCellClipboardContent(row), "1,23"))
                    throw new InvalidOperationException("The clipboard must use the display format.");
                Edit(0, row.Rate.Value.ToString("R", culture), "7,765432109876543");
                if (row.Rate != 7.765432109876543)
                    throw new InvalidOperationException("The edited double lost digits.");
                Edit(0, row.Rate.Value.ToString("R", culture), "0,1");
                Edit(0, "0,1", "");
                Edit(1, row.Weight.ToString("R", culture), "0,1");
                Edit(1, "0,1", "2,75");
                Edit(2, "1234,56789", "17,12345");
                if (row.Rate != null || row.Weight != 2.75f || row.Amount != 17.12345m)
                    throw new InvalidOperationException("Numeric edits must use the editor culture and accept nullable blanks.");

                // Some 64-bit Framework builds parse the R representation one ULP higher.
                const long bits = 0x3FE5D54BF743FD1BL;
                row.Rate = BitConverter.Int64BitsToDouble(bits);
                Edit(0, null, null);
                if (!row.Rate.HasValue || BitConverter.DoubleToInt64Bits(row.Rate.Value) != bits)
                    throw new InvalidOperationException("Recommitting the editor text changed the underlying bits.");
            }
            Console.WriteLine("Formatted net481 numeric edits passed.");

            void Edit(int index, string expected, string replacement)
            {
                var column = grid.Columns[index];
                grid.CurrentCell = new DataGridCellInfo(row, column);
                Pump();
                if (!grid.BeginEdit()) throw new InvalidOperationException("Could not begin numeric edit.");
                Pump();
                var box = (TextBox)column.GetCellContent(row);
                if (expected != null && box.Text != expected)
                    throw new InvalidOperationException("Expected " + expected + " in the editor, got " + box.Text);
                // Force source conversion even when recommitting exactly the same digits.
                box.SetCurrentValue(TextBox.TextProperty, replacement ?? box.Text + " ");
                if (!grid.CommitEdit(DataGridEditingUnit.Row, true))
                    throw new InvalidOperationException("Could not commit numeric edit.");
                Pump();
            }
        }
    }
}
