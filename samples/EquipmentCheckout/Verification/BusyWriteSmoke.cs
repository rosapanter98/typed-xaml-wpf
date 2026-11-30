using System.IO;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using EquipmentCheckout.Data;
using EquipmentCheckout.Views;
using MySql.Data.MySqlClient;

namespace EquipmentCheckout.Verification;

internal static class BusyWriteSmoke
{
    internal static async Task RunAsync(CheckoutRepository repository, string connectionString, string output)
    {
        await using var connection = new MySqlConnection(connectionString);
        await connection.OpenAsync();
        var failures = new List<string>();

        foreach (bool stock in new[] { true, false })
        {
            string variant = stock ? "stock" : "compiled";
            int id = await repository.SaveAsync(new Checkout(0, "Tripod clamp", "Riley Chen", 1, false));
            try
            {
                var model = new CheckoutViewModel(repository);
                await model.LoadAsync(id);
                var dashboard = new Dashboard(stock) { DataContext = model };
                using var host = new HeadlessWindow(dashboard, AppSmoke.Width, AppSmoke.Height);
                var list = AppSmoke.Named<ListBox>(dashboard, "CheckoutList");
                var equipment = AppSmoke.Named<TextBox>(dashboard.Editor, "EquipmentField");
                var borrower = AppSmoke.Named<TextBox>(dashboard.Editor, "BorrowerField");
                var quantity = AppSmoke.Named<TextBox>(dashboard.Editor, "QuantityField");
                var returned = AppSmoke.Named<CheckBox>(dashboard.Editor, "ReturnedField");
                var save = AppSmoke.Named<Button>(dashboard.Editor, "SaveButton");
                var remove = AppSmoke.Named<Button>(dashboard.Editor, "RemoveButton");
                var other = model.Checkouts.First(row => row.Id != id);

                AppSmoke.SetText(equipment, "Tripod clamp, revised");
                bool acceptedSelection = false;
                bool acceptedEdit = false;

                await RunWhileLockedAsync(connection, id, () => AppSmoke.InvokeAsync(save), () =>
                {
                    Require(model.IsBusy && !save.IsEnabled && !remove.IsEnabled, "Save and Remove commands are blocked during a save.");
                    AppSmoke.Capture(dashboard, Path.Combine(output, variant + "-saving.png"));
                    Require(model.Status == "Saving checkout…", "The status announces the pending save.");

                    if (list.IsEnabled)
                    {
                        list.SetCurrentValue(Selector.SelectedItemProperty, other);
                        HeadlessWindow.Pump();
                        acceptedSelection = model.Selection?.Id == other.Id;
                    }
                    if (equipment.IsEnabled)
                    {
                        AppSmoke.SetText(equipment, "Late draft edit");
                        acceptedEdit = model.Draft.Equipment == "Late draft edit";
                    }

                    if (list.IsEnabled || equipment.IsEnabled || borrower.IsEnabled || quantity.IsEnabled || returned.IsEnabled)
                        failures.Add($"{variant}: the form or list accepted input during Save.");
                });

                Require(!model.IsBusy && list.IsEnabled && equipment.IsEnabled, "Save unlocks the form and list.");
                var persisted = await repository.ListAsync();
                Require(model.Selection?.Id == id && model.Draft.Equipment == "Tripod clamp, revised",
                    "Save reloads the row and draft it wrote.");
                Require(persisted.Single(row => row.Id == id).Equipment == "Tripod clamp, revised" &&
                    persisted.Single(row => row.Id == other.Id) == other,
                    "Save persists the original snapshot to the intended row only.");
                Console.WriteLine($"{variant}: while Save waited, selection changed={acceptedSelection}, late edit accepted={acceptedEdit}, late edit visible after save={model.Draft.Equipment == "Late draft edit"}.");

                await RunWhileLockedAsync(connection, id, () => AppSmoke.InvokeAsync(remove), () =>
                {
                    Require(model.IsBusy && !save.IsEnabled && !remove.IsEnabled, "Save and Remove commands are blocked during removal.");
                    Require(model.Status == "Removing checkout…", "The status announces the pending removal.");
                    if (list.IsEnabled || equipment.IsEnabled || borrower.IsEnabled || quantity.IsEnabled || returned.IsEnabled)
                        failures.Add($"{variant}: the form or list accepted input during Remove.");
                });
                Require(!model.IsBusy && list.IsEnabled && equipment.IsEnabled && model.Selection?.Id != id,
                    "Remove selects a remaining row and unlocks the form and list.");
                Require((await repository.ListAsync()).All(row => row.Id != id), "The intended row was removed.");

                int staleId = await repository.SaveAsync(new Checkout(0, "Spare clamp", "Riley Chen", 1, false));
                try
                {
                    await model.LoadAsync(staleId);
                    HeadlessWindow.Pump();
                    AppSmoke.SetText(equipment, "Revised draft after deletion");
                    await repository.RemoveAsync(staleId);
                    await AppSmoke.InvokeAsync(save);
                    HeadlessWindow.Pump();
                    Require(model.Status.StartsWith("Save failed.", StringComparison.Ordinal) &&
                        model.Selection?.Id == staleId && equipment.Text == "Revised draft after deletion" &&
                        list.IsEnabled && equipment.IsEnabled && save.IsEnabled,
                        "A save error preserves the draft, reports the failure and re-enables the editor.");
                }
                finally
                {
                    await repository.RemoveAsync(staleId);
                }
            }
            finally
            {
                await repository.RemoveAsync(id);
            }
        }

        if (failures.Count != 0)
            throw new InvalidOperationException(string.Join(Environment.NewLine, failures));
        Console.WriteLine("PASS  both editors block input during real MySQL saves and removes.");
    }

    private static async Task RunWhileLockedAsync(MySqlConnection connection, int id, Func<Task> begin, Action inspect)
    {
        await using var transaction = await connection.BeginTransactionAsync();
        await using var command = connection.CreateCommand();
        command.Transaction = transaction;
        command.CommandText = "SELECT Id FROM equipment_checkouts WHERE Id = @id FOR UPDATE";
        command.Parameters.AddWithValue("@id", id);
        Require(await command.ExecuteScalarAsync() is not null, "The fixture row is locked.");

        var write = begin();
        try
        {
            HeadlessWindow.Pump();
            Require(!write.IsCompleted, "The database write is still pending before the lock is released.");
            inspect();
        }
        finally
        {
            await transaction.RollbackAsync();
            await write.WaitAsync(TimeSpan.FromSeconds(15));
            HeadlessWindow.Pump();
        }
    }

    private static void Require(bool condition, string message)
    {
        if (!condition)
            throw new InvalidOperationException(message);
    }
}
