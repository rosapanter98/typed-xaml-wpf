using System.Collections.ObjectModel;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using System.Windows.Data;

namespace EquipmentCheckout.Verification;

internal static class ControlLifecycleSmoke
{
    internal static void RoutedValidation(UserControl view, ProbeModel model)
    {
        var editor = AppSmoke.Named<TextBox>(view, "Number");
        var notices = new List<ValidationErrorEventArgs>();
        Validation.AddErrorHandler(view, (_, change) => notices.Add(change));

        var retired = model.Leaf!;
        AppSmoke.SetText(editor, "-1");
        Require(retired.Number == 4 && Validation.GetHasError(editor),
            "A rejected edit leaves the draft quantity intact.");
        var setterError = Expect(ValidationErrorEventAction.Added);
        Require(ReferenceEquals(setterError.BindingInError, editor.GetBindingExpression(TextBox.TextProperty)),
            "The notification identifies the live editor binding.");
        AppSmoke.SetText(editor, "6");
        Require(retired.Number == 6 && !Validation.GetHasError(editor),
            "Correcting the quantity clears the setter error.");
        Require(ReferenceEquals(Expect(ValidationErrorEventAction.Removed), setterError),
            "The correction removes the same error routed during the failed edit.");

        retired.SetExternalError("Retired checkout requires review");
        HeadlessWindow.Pump();
        var retiredError = Expect(ValidationErrorEventAction.Added);
        Require(Equals(retiredError.ErrorContent, "Retired checkout requires review"),
            "The routed event carries the draft's external error.");

        var replacement = new ProbeLeaf { Number = 15 };
        model.Leaf = replacement;
        HeadlessWindow.Pump();
        Require(editor.Text == "15" && !Validation.GetHasError(editor),
            "Replacing the draft clears its previous error and loads the new quantity.");
        Require(ReferenceEquals(Expect(ValidationErrorEventAction.Removed), retiredError),
            "The view hears removal of the retired draft's error.");

        retired.SetExternalError("Later notification from the retired draft");
        HeadlessWindow.Pump();
        Require(notices.Count == 0, "A retired draft can no longer raise editor validation events.");
        replacement.SetExternalError("Replacement checkout requires review");
        HeadlessWindow.Pump();
        var replacementError = Expect(ValidationErrorEventAction.Added);
        Require(Equals(replacementError.ErrorContent, "Replacement checkout requires review"),
            "The current draft can still raise its own notification.");
        replacement.SetExternalError(null);
        HeadlessWindow.Pump();
        Require(ReferenceEquals(Expect(ValidationErrorEventAction.Removed), replacementError) &&
            !Validation.GetHasError(editor), "Clearing the current draft's error unclutters the editor.");

        ValidationError Expect(ValidationErrorEventAction action)
        {
            Require(notices.Count == 1 && ReferenceEquals(notices[0].OriginalSource, editor) &&
                notices[0].Action == action, $"Expected one {action} event from the quantity editor.");
            var error = notices[0].Error;
            notices.Clear();
            return error;
        }
    }


    internal static void SynchronizedCollectionView(UserControl view, ProbeModel model)
    {
        var picker = AppSmoke.Named<ComboBox>(view, "Choice");
        var stock = new ObservableCollection<string> { "Tripod", "Meter", "Radio" };
        var inventory = new ListCollectionView(stock);
        picker.SetCurrentValue(ItemsControl.ItemsSourceProperty, inventory);
        picker.IsSynchronizedWithCurrentItem = true;

        inventory.MoveCurrentTo("Meter");
        CheckSelection(inventory, "Meter");

        using (inventory.DeferRefresh())
        {
            inventory.Filter = item => !Equals(item, "Meter");
            inventory.CustomSort = StringComparer.Ordinal;
        }
        HeadlessWindow.Pump();
        Require(picker.Items.Cast<string>().SequenceEqual(["Radio", "Tripod"]),
            "A deferred filter and sort expose the expected inventory choices.");
        CheckSelection(inventory, "Radio");

        model.Choice = "Tripod";
        CheckSelection(inventory, "Tripod");
        stock.Remove("Tripod");
        CheckSelection(inventory, "Radio");

        inventory.Filter = _ => false;
        CheckSelection(inventory, null);
        inventory.Filter = null;
        inventory.MoveCurrentTo("Meter");
        CheckSelection(inventory, "Meter");

        var newInventory = new ListCollectionView(new ObservableCollection<string> { "Camera", "Lens" });
        picker.SetCurrentValue(ItemsControl.ItemsSourceProperty, newInventory);
        newInventory.MoveCurrentTo("Lens");
        CheckSelection(newInventory, "Lens");
        inventory.MoveCurrentTo("Radio");
        CheckSelection(newInventory, "Lens");

        void CheckSelection(ListCollectionView current, string? expected)
        {
            HeadlessWindow.Pump();
            Require(Equals(current.CurrentItem, expected) && Equals(picker.SelectedItem, expected) &&
                model.Choice == expected,
                $"Expected current, selected, and draft values to match '{expected}'. " +
                $"Observed '{current.CurrentItem}', '{picker.SelectedItem}', '{model.Choice}'.");
        }
    }

    internal static void KeyedSelection(UserControl view, ProbeModel model)
    {
        var picker = AppSmoke.Named<ComboBox>(view, "KeyedChoice");
        Require(picker.SelectedItem is null && model.KeyedSelection == 22,
            "A remembered key survives until the choices arrive.");

        var first = new ProbeOption(11, "Available");
        var second = new ProbeOption(22, "Available");
        model.KeyedOptions = [first, second];
        HeadlessWindow.Pump();
        Require(ReferenceEquals(picker.SelectedItem, second), "Selection uses the stable ID even with duplicate captions.");

        picker.SetCurrentValue(Selector.SelectedIndexProperty, 0);
        HeadlessWindow.Pump();
        Require(model.KeyedSelection == 11, "Selecting a row updates the key.");
        picker.SetCurrentValue(Selector.SelectedIndexProperty, -1);
        HeadlessWindow.Pump();
        Require(model.KeyedSelection is null, "Clearing the selection writes a nullable key.");

        model.KeyedOptions = [];
        model.KeyedSelection = 33;
        HeadlessWindow.Pump();
        var reloaded = new ProbeOption(33, "Available");
        model.KeyedOptions = [new ProbeOption(11, "Available"), reloaded];
        HeadlessWindow.Pump();
        Require(ReferenceEquals(picker.SelectedItem, reloaded) && model.KeyedSelection == 33,
            "A replacement list resolves the pending key to its own item.");
    }

    internal static void NullableDate(UserControl view, ProbeModel model)
    {
        var picker = AppSmoke.Named<DatePicker>(view, "ReturnDue");
        int errors = 0;
        picker.DateValidationError += (_, error) =>
        {
            errors++;
            error.ThrowException = false;
        };
        Require(picker.SelectedDate == model.DueDate, "The date picker reads the model date.");

        picker.SetCurrentValue(DatePicker.TextProperty, "11/27/2026");
        HeadlessWindow.Pump();
        Require(model.DueDate == new DateTime(2026, 11, 27) && errors == 0, "A valid typed date updates the model.");

        picker.SetCurrentValue(DatePicker.TextProperty, "invalid date");
        HeadlessWindow.Pump();
        Require(errors == 1 && model.DueDate == new DateTime(2026, 11, 27),
            "Invalid text raises native validation and preserves the previous date.");
        picker.SetCurrentValue(DatePicker.SelectedDateProperty, null);
        HeadlessWindow.Pump();
        Require(model.DueDate is null, "Clearing the selected date writes null.");

        model.DueDate = new DateTime(2026, 12, 1);
        HeadlessWindow.Pump();
        Require(picker.SelectedDate == model.DueDate, "The date picker recovers on a model notification.");
    }

    internal static void SharedStyle(UserControl view, ProbeModel model)
    {
        var first = AppSmoke.Named<TextBlock>(view, "StyledOriginal");
        var second = AppSmoke.Named<TextBlock>(view, "StyledReplacement");
        Require(ReferenceEquals(first.Style, second.Style), "Both controls share one derived style instance.");
        Require(ReferenceEquals(first.Style, view.Resources["StrongStatusText"]) &&
                ReferenceEquals(first.Style?.BasedOn, view.Resources["StatusText"]) && first.FontWeight == FontWeights.SemiBold,
            "The resource lookup must preserve the derived style, its base style and its setter.");
        Require(first.Text == "initial" && second.Text == "initial", "The base style reads the inherited context.");

        second.DataContext = new ProbeModel { Leaf = new ProbeLeaf { Query = "other checkout" } };
        model.Leaf!.Query = "this checkout";
        HeadlessWindow.Pump();
        Require(first.Text == "this checkout" && second.Text == "other checkout",
            "The shared setter maintains independent per-target subscriptions.");

        second.SetValue(TextBlock.TextProperty, "local override");
        second.DataContext = new ProbeModel { Leaf = null };
        HeadlessWindow.Pump();
        Require(second.Text == "local override" && first.Text == "this checkout", "The local value wins over the style setter.");
        second.ClearValue(TextBlock.TextProperty);
        HeadlessWindow.Pump();
        Require(second.Text == "unavailable", "Clearing the override restores the style fallback for its own context.");
    }

    internal static void OneTimeSnapshot(UserControl view, ProbeModel model)
    {
        var snapshot = AppSmoke.Named<TextBlock>(view, "SnapshotQuery");
        var live = AppSmoke.Named<TextBlock>(view, "LiveQuery");
        Require(snapshot.Text == "initial" && live.Text == "initial", "Both bindings capture the initial value.");

        model.Leaf!.Query = "live update";
        HeadlessWindow.Pump();
        Require(snapshot.Text == "initial" && live.Text == "live update", "Only OneWay observes changes inside the current root.");
        model.Leaf = null;
        HeadlessWindow.Pump();
        Require(snapshot.Text == "initial" && live.Text == "unavailable", "The live binding falls back during path removal.");

        view.DataContext = new ProbeModel { Leaf = new ProbeLeaf { Query = "replacement" } };
        HeadlessWindow.Pump();
        Require(snapshot.Text == "replacement" && live.Text == "replacement", "Replacing DataContext refreshes both bindings.");
    }

    internal static void NullableExpressions(UserControl view, ProbeModel model)
    {
        var optional = AppSmoke.Named<TextBlock>(view, "OptionalDay");
        var guarded = AppSmoke.Named<TextBlock>(view, "GuardedDay");
        var length = AppSmoke.Named<TextBlock>(view, "OptionalLength");
        Require(optional.Text == "25" && guarded.Text == "25" && length.Text == "7",
            $"Nullable date paths and string length read the source values. Actual {optional.Text}/{guarded.Text}/{length.Text}.");

        model.DueDate = null;
        model.Leaf = null;
        HeadlessWindow.Pump();
        Require(optional.Text == "0" && guarded.Text == "0" && length.Text == "0",
            $"Missing receivers select the optional or guarded fallback. Actual {optional.Text}/{guarded.Text}/{length.Text}.");

        model.DueDate = new DateTime(2026, 12, 8);
        model.Leaf = new ProbeLeaf { Query = "returned" };
        HeadlessWindow.Pump();
        Require(optional.Text == "8" && guarded.Text == "8" && length.Text == "8",
            $"Replacement values recover all three expression paths. Actual {optional.Text}/{guarded.Text}/{length.Text}.");
    }

    private static void Require(bool accepted, string message)
    {
        if (!accepted)
            throw new InvalidOperationException(message);
    }
}
