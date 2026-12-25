#if CHECKOUT_VERIFY_GRID34
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using static EquipmentCheckout.Verification.AppSmoke;

namespace EquipmentCheckout.Verification;

public partial class GridEditor34Probe : DataGrid
{
    public GridEditor34Probe() => InitializeComponent();

    // Opening a real popup activates UI Automation. Keep this in the dedicated
    // private popup process so automation peers cannot pin unrelated GC probes.
    internal static void VerifyCalendarPopup()
    {
        var row = new GridEditor34Row();
        var grid = new GridEditor34Probe { ItemsSource = new[] { row } };
        using var host = new HeadlessWindow(grid, 1340, 220);
        grid.CurrentCell = new DataGridCellInfo(row, grid.Columns[3]);
        HeadlessWindow.Pump();
        Require(grid.BeginEdit(), "Cannot edit the due date.");
        HeadlessWindow.Pump();
        var due = (TextBox)grid.Columns[3].GetCellContent(row);
        var calendar = (DatePicker)due.Template.FindName("CalendarPicker", due);
        // Raise a routed event on this hidden editor only. Never send OS input.
        due.RaiseEvent(new KeyEventArgs(Keyboard.PrimaryDevice, PresentationSource.FromVisual(due), Environment.TickCount, Key.F4)
            { RoutedEvent = Keyboard.PreviewKeyDownEvent });
        HeadlessWindow.Pump();
        Require(calendar.IsDropDownOpen, "F4 did not open the calendar.");
        var popup = (System.Windows.Controls.Primitives.Popup)calendar.Template.FindName("PART_Popup", calendar);
        Require(popup.IsOpen && popup.Child is Calendar, "The editor did not show a WPF calendar.");
        ((Calendar)popup.Child).SetCurrentValue(Calendar.SelectedDateProperty, new DateTime(2028, 2, 29));
        calendar.IsDropDownOpen = false;
        HeadlessWindow.Pump();
        Require(grid.CommitEdit(DataGridEditingUnit.Row, true) && row.Due == new DateOnly(2028, 2, 29),
            "The calendar did not commit its selected date.");
        Console.WriteLine("PASS  F4 opened the calendar and the selected date reached the row.");
    }

    internal static void Run()
    {
        var rows = Enumerable.Range(0, 256).Select(_ => new GridEditor34Row()).ToArray();
        var grid = new GridEditor34Probe { ItemsSource = rows };
        using var host = new HeadlessWindow(grid, 1340, 220);
        var first = rows[0];
        Require(((DataGridRow)grid.ItemContainerGenerator.ContainerFromItem(first)).Tag is "app-owned",
            "Grid validation must respect the application's RowStyle setter.");
        var old = first.Address!;
        first.MoveTo(null);
        grid.CurrentCell = new DataGridCellInfo(first, grid.Columns[0]);
        HeadlessWindow.Pump();
        Require(!grid.BeginEdit(), "A missing address cannot accept a city edit.");
        first.MoveTo("Oslo");
        HeadlessWindow.Pump();
        SetText(Begin<TextBox>(first, 0), "Pending city");
        first.MoveTo(null);
        HeadlessWindow.Pump();
        Require(!grid.CommitEdit(DataGridEditingUnit.Row, true), "A missing receiver cannot accept a pending edit.");
        Cancel();
        first.MoveTo("Bergen");
        HeadlessWindow.Pump();
        var city = Begin<TextBox>(first, 0);
        Require(city.Text == "Bergen", "The nested editor did not follow the replacement address.");
        SetText(city, "Haugesund");
        Commit();
        Require(first.Address?.City == "Haugesund" && old.City == "Oslo", "A nested edit wrote the wrong object.");

        Require(grid.Columns[1].GetCellContent(first) is TextBlock { Text: "Issued" },
            "An enum display cell should not construct a selector.");
        first.Status = GridLoanStatus.Reserved;
        HeadlessWindow.Pump();
        Require(grid.Columns[1].GetCellContent(first) is TextBlock { Text: "Reserved" },
            "An external enum update must refresh the label.");
        first.Status = GridLoanStatus.Issued;
        var status = Begin<ComboBox>(first, 1);
        Require(status.Items.Count == 3 && Equals(status.SelectedItem, GridLoanStatus.Issued), "Wrong enum choices or selection.");
        status.SetCurrentValue(ComboBox.SelectedItemProperty, GridLoanStatus.Returned);
        Cancel();
        Require(first.Status == GridLoanStatus.Issued, "Cancelling an enum edit changed the row.");
        Begin<ComboBox>(first, 1).SetCurrentValue(ComboBox.SelectedItemProperty, GridLoanStatus.Returned);
        Commit();
        Require(first.Status == GridLoanStatus.Returned, "The enum edit did not commit.");
        var previous = Begin<ComboBox>(first, 2);
        Require(previous.Items.Count == 4 && previous.SelectedItem == null, "Nullable choices must include a blank.");
        previous.SetCurrentValue(ComboBox.SelectedItemProperty, GridLoanStatus.Reserved);
        Commit();
        Require(first.Previous == GridLoanStatus.Reserved, "A blank enum could not be set.");
        Begin<ComboBox>(first, 2).SetCurrentValue(ComboBox.SelectedIndexProperty, 0);
        Commit();
        Require(first.Previous == null, "The blank choice did not clear the nullable enum.");

        var due = Begin<TextBox>(first, 3);
        var calendar = Picker(due);
        calendar.SetCurrentValue(DatePicker.SelectedDateProperty, new DateTime(2028, 2, 29));
        Commit();
        Require(first.Due == new DateOnly(2028, 2, 29), "The calendar did not write the selected date.");
        SetText(Begin<TextBox>(first, 3), "");
        Commit();
        Require(first.Due == null, "A nullable date could not be cleared.");

        var original = first.Issued;
        Require(((TextBlock)grid.Columns[4].GetCellContent(first)).Text == "2024-02-29", "Date display format was ignored.");
        var issued = Begin<TextBox>(first, 4);
        Require(issued.Text == "2024-02-29 13:14:15.1234567", "The date format masked the clock during editing.");
        Picker(issued).SetCurrentValue(DatePicker.SelectedDateProperty, new DateTime(2026, 3, 4));
        Commit();
        Require(first.Issued == new DateTime(2026, 3, 4) + original.TimeOfDay && first.Issued.Kind == DateTimeKind.Utc,
            "The calendar lost time, precision or DateTime.Kind.");
        var typed = Begin<TextBox>(first, 4);
        SetText(typed, "");
        Require(!grid.CommitEdit(DataGridEditingUnit.Row, true) && Validation.GetHasError(typed),
            "A required date cannot be blank.");
        SetText(typed, "2026-03-05");
        Commit();
        Require(first.Issued == new DateTime(2026, 3, 5) + original.TimeOfDay && first.Issued.Kind == DateTimeKind.Utc,
            "Typing only the date must preserve the existing clock.");
        var received = first.Received!.Value;
        Picker(Begin<TextBox>(first, 5)).SetCurrentValue(DatePicker.SelectedDateProperty, new DateTime(2026, 1, 1));
        Commit();
        Require(first.Received!.Value.EqualsExact(received.AddDays(7)), "The calendar lost the original UTC offset.");

        var alarm = Begin<TextBox>(first, 6);
        SetText(alarm, "25:61");
        Require(!grid.CommitEdit(DataGridEditingUnit.Row, true) && Validation.GetHasError(alarm) && first.Alarm == null,
            "An invalid time must block commit and keep its editor open.");
        HeadlessWindow.Pump();
        Require(alarm.ToolTip is not null &&
            !string.IsNullOrWhiteSpace(System.Windows.Automation.AutomationProperties.GetHelpText(alarm)),
            "A generated time editor must expose its validation error.");
        SetText(alarm, "12:30:01.0000005");
        Commit();
        Require(first.Alarm == new TimeOnly(12, 30, 1).Add(TimeSpan.FromTicks(5)), "The corrected time did not commit.");
        SetText(Begin<TextBox>(first, 7), "1.12:00:00");
        Cancel();
        Require(first.Duration == TimeSpan.FromHours(30), "Cancelling changed the duration.");

        var last = rows[^1];
        grid.ScrollIntoView(last);
        grid.UpdateLayout();
        HeadlessWindow.Pump();
        Require(grid.ItemContainerGenerator.ContainerFromItem(first) is null, "The first row should have left the viewport.");
        SetText(Begin<TextBox>(last, 0), "Stavanger");
        Commit();
        SetText(Begin<TextBox>(last, 7), "1.12:00:00");
        Commit();
        Require(last.Address?.City == "Stavanger" && last.Duration == TimeSpan.FromHours(36) &&
            first.Address?.City == "Haugesund" && first.Duration == TimeSpan.FromHours(30), "A recycled editor wrote to the previous row.");
        Console.WriteLine("Grid enum, calendar, time, nested editing, validation, cancellation and recycling passed.");

        T Begin<T>(GridEditor34Row row, int index) where T : FrameworkElement
        {
            grid.CurrentCell = new DataGridCellInfo(row, grid.Columns[index]);
            HeadlessWindow.Pump();
            Require(grid.BeginEdit(), $"Cannot edit {grid.CurrentColumn.Header}.");
            HeadlessWindow.Pump();
            return (T)grid.Columns[index].GetCellContent(row);
        }

        static DatePicker Picker(TextBox box) => (DatePicker)box.Template.FindName("CalendarPicker", box);

        void Commit()
        {
            Require(grid.CommitEdit(DataGridEditingUnit.Row, true), $"Cannot commit {grid.CurrentColumn.Header}.");
            HeadlessWindow.Pump();
        }

        void Cancel()
        {
            Require(grid.CancelEdit(DataGridEditingUnit.Row), $"Cannot cancel {grid.CurrentColumn.Header}.");
            HeadlessWindow.Pump();
        }
    }
}
#endif
