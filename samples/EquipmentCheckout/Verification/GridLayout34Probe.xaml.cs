#if CHECKOUT_VERIFY_GRID34
using System.IO;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Data;
using static EquipmentCheckout.Verification.AppSmoke;

namespace EquipmentCheckout.Verification;

public partial class GridLayout34Probe : DataGrid
{
    public GridLayout34Probe()
    {
        InitializeComponent();
        ItemsSource = new[] { new CheckoutDraft { Equipment = "Camera", Borrower = "Ada" } };
    }

    internal static void Run(string output)
    {
        const string key = "TypedXaml.GridLayoutDirectory";
        var original = AppContext.GetData(key);
        var folder = Path.Combine(output, "grid-layout", Guid.NewGuid().ToString("N"));
        AppContext.SetData(key, folder);
        try
        {
            var first = new GridLayout34Probe();
            using (new HeadlessWindow(first, 720, 160))
            {
                for (int width = 151; width <= 198; width++) first.Columns[0].Width = width;
                first.Columns[1].Width = new DataGridLength(2, DataGridLengthUnitType.Star);
                first.Columns[2].Width = DataGridLength.Auto;
                first.Columns[2].DisplayIndex = 0;
                first.Columns[3].Visibility = Visibility.Collapsed;
                HeadlessWindow.Pump();
                Require(!Directory.Exists(folder) || !Directory.EnumerateFiles(folder).Any(),
                    "Resizing a live grid should not write layout files.");
            }

            var path = Directory.GetFiles(folder, "*.gridlayout").Single();
            var second = new GridLayout34Probe();
            second.Columns[0].Header = "Renamed";
            using (new HeadlessWindow(second, 720, 160))
            {
                Require(second.Columns[0].Width.IsAbsolute && second.Columns[0].Width.Value == 198 &&
                    second.Columns[1].Width.IsStar && second.Columns[1].Width.Value == 2 && second.Columns[2].Width.IsAuto,
                    "Reopening restores pixel, star and automatic widths by bound member.");
                Require(second.ColumnFromDisplayIndex(0) == second.Columns[2] && second.Columns[3].Visibility == Visibility.Collapsed,
                    "Reopening restores column order and visibility.");
            }

            var changed = new GridLayout34Probe();
            changed.Columns.RemoveAt(1);
            var added = new DataGridTextColumn { SortMemberPath = "Added", Width = 77 };
            changed.Columns.Insert(1, added);
            using (new HeadlessWindow(changed, 720, 160))
            {
                Require(added.Width.Value == 77 && added.DisplayIndex == 1 && changed.Columns[2].Width.IsAuto &&
                    changed.Columns[2].DisplayIndex == 0 && changed.Columns[3].Visibility == Visibility.Collapsed,
                    "Changed column sets retain their own defaults for new members.");
            }

            var bound = new GridLayout34Probe();
            BindingOperations.SetBinding(bound, ColumnWidthProperty, new Binding { Source = new DataGridLength(124) });
            bound.Columns[2] = new DataGridTextColumn { Binding = new Binding(nameof(CheckoutDraft.Quantity)) };
            BindingOperations.SetBinding(bound.Columns[0], DataGridColumn.WidthProperty, new Binding { Source = new DataGridLength(115) });
            BindingOperations.SetBinding(bound.Columns[0], DataGridColumn.DisplayIndexProperty, new Binding { Source = 0 });
            BindingOperations.SetBinding(bound.Columns[3], DataGridColumn.VisibilityProperty, new Binding { Source = Visibility.Visible });
            using (new HeadlessWindow(bound, 720, 160))
            {
                Require(bound.Columns[0].Width.Value == 115 && bound.Columns[0].DisplayIndex == 0 &&
                    bound.Columns[2].Width.Value == 124 && bound.Columns[3].Visibility == Visibility.Visible &&
                    BindingOperations.IsDataBound(bound.Columns[0], DataGridColumn.WidthProperty) &&
                    BindingOperations.IsDataBound(bound.Columns[0], DataGridColumn.DisplayIndexProperty) &&
                    BindingOperations.IsDataBound(bound.Columns[3], DataGridColumn.VisibilityProperty),
                    "Restoring a grid must preserve layout bindings and their values.");
            }

            File.AppendAllText(path, "broken entry");
            var fallback = new GridLayout34Probe();
            using (new HeadlessWindow(fallback, 720, 160))
                Require(fallback.Columns[1].Width.Value == 150 && fallback.Columns[2].Width.Value == 80,
                    "A damaged layout must not apply even its valid prefix.");
            var automatic = new GridLayout34Probe { ItemsSource = null };
            automatic.Columns.Clear();
            automatic.AutoGenerateColumns = true;
            using (new HeadlessWindow(automatic, 720, 160))
            {
                DataGridColumn EquipmentColumn() => automatic.Columns.Single(c => c.SortMemberPath == nameof(CheckoutDraft.Equipment));
                automatic.ItemsSource = new[] { new CheckoutDraft() };
                HeadlessWindow.Pump();
                var equipment = EquipmentColumn();
                Require(equipment.Width.Value == 150, "Delayed automatic columns restore their saved widths.");
                equipment.Width = 215;
                equipment.DisplayIndex = 2;
                equipment.Visibility = Visibility.Hidden;
                automatic.ItemsSource = new[] { new CheckoutDraft() };
                HeadlessWindow.Pump();
                var refreshed = EquipmentColumn();
                Require(refreshed.Width.Value == 215 && refreshed.DisplayIndex == 2 && refreshed.Visibility == Visibility.Hidden,
                    "Refreshing the source should retain unsaved changes to generated columns.");
            }
            Console.WriteLine("PASS  DataGrid restores layout by member and preserves bindings and new columns");
        }
        finally { AppContext.SetData(key, original); }
    }
}
#endif
