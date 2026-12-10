using System.IO;
using System.Windows;
using System.Windows.Automation.Peers;
using System.Windows.Automation.Provider;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using CommunityToolkit.Mvvm.Input;
using EquipmentCheckout.Data;
using EquipmentCheckout.Views;

namespace EquipmentCheckout.Verification;

internal static class AppSmoke
{
    internal const int Width = 1180;
    internal const int Height = 725;
    private static int checks;

    internal static async Task RunAsync(CheckoutRepository repository, string output)
    {
        Directory.CreateDirectory(output);
        Console.WriteLine($"Database: {await repository.DatabaseVersionAsync()}");
        var baseline = await repository.ListAsync();
        Require(baseline.Count > 0, "Seed data is available.");

        byte[] stock = await ExerciseAsync(repository, baseline, useStock: true, output);
        byte[] compiled = await ExerciseAsync(repository, baseline, useStock: false, output);
        int differentPixels = CountDifferentPixels(stock, compiled);
        Console.WriteLine($"Valid checkout screen: {differentPixels:N0} differing pixels out of {Width * Height:N0}.");
        Require(differentPixels == 0, "Both dashboards render the same seeded checkout.");
        Console.WriteLine($"Checkout workflow: {checks} assertions passed.");
    }

    private static async Task<byte[]> ExerciseAsync(CheckoutRepository repository, List<Checkout> baseline,
        bool useStock, string output)
    {
        string variant = useStock ? "stock" : "compiled";
        var model = new CheckoutViewModel(repository);
        await model.LoadAsync();
        var dashboard = new Dashboard(useStock) { DataContext = model };
        using var host = new HeadlessWindow(dashboard, Width, Height);
        var form = dashboard.Editor;
        var equipment = Named<TextBox>(form, "EquipmentField");
        var borrower = Named<TextBox>(form, "BorrowerField");
        var quantity = Named<TextBox>(form, "QuantityField");
        var returned = Named<CheckBox>(form, "ReturnedField");
        var save = Named<Button>(form, "SaveButton");
        var remove = Named<Button>(form, "RemoveButton");
        Require(remove.Visibility == Visibility.Visible, $"{variant}: Remove is visible for a saved checkout");
        Require(dashboard.IsLoaded && equipment.IsLoaded, $"{variant}: the real controls loaded in the hidden host");
        Require(equipment.Text == baseline[0].Equipment && quantity.Text == baseline[0].Quantity.ToString(),
            $"{variant}: first checkout appears in the editor");
        var bitmap = Capture(dashboard, Path.Combine(output, variant + ".png"));

        var retiredDraft = model.Draft;
        SetText(equipment, "Unaccepted change");
        Require(retiredDraft.Equipment == "Unaccepted change", $"{variant}: typing updates the draft immediately");
        Require((await repository.ListAsync()).SequenceEqual(baseline), $"{variant}: typing creates no database write");
        model.CancelCommand.Execute(null);
        HeadlessWindow.Pump();
        Require(equipment.Text == baseline[0].Equipment && !ReferenceEquals(retiredDraft, model.Draft),
            $"{variant}: Cancel restores the saved values");
        model.Selection = baseline[1];
        HeadlessWindow.Pump();
        SetText(equipment, "Replacement");
        Require(model.Draft.Equipment == "Replacement" && retiredDraft.Equipment == "Unaccepted change",
            $"{variant}: edits reach the new draft only");
        model.CancelCommand.Execute(null);
        HeadlessWindow.Pump();

        SetText(quantity, "oops");
        Require(Validation.GetHasError(quantity), $"{variant}: Cancel starts from an invalid target value");
        model.CancelCommand.Execute(null);
        HeadlessWindow.Pump();
        Require(quantity.Text == baseline[1].Quantity.ToString() && !Validation.GetHasError(quantity),
            $"{variant}: Cancel clears the invalid target value even when the valid source value is unchanged");

        int count = baseline.Count;
        model.NewCheckoutCommand.Execute(null);
        HeadlessWindow.Pump();
        Require(equipment.Text.Length == 0 && quantity.Text == "1" && !save.IsEnabled && remove.Visibility == Visibility.Collapsed,
            $"{variant}: blank drafts cannot be saved or removed");
        SetText(equipment, "Smoke test torque wrench");
        SetText(borrower, "Smoke test borrower");
        SetText(quantity, "oops");
        Require(model.Draft.Quantity == 1 && Validation.GetHasError(quantity) && !save.IsEnabled,
            $"{variant}: bad numeric text cannot save the previous valid value");
        SetText(quantity, "150");
        Require(model.Draft.Quantity == 1 && Validation.GetHasError(quantity) && !save.IsEnabled,
            $"{variant}: out-of-range setter exception prevents save");
        SetText(quantity, "5");
        Require(model.Draft.Quantity == 5 && !Validation.GetHasError(quantity) && save.IsEnabled,
            $"{variant}: valid correction clears the error");

        int? insertedId = null;
        try
        {
            await InvokeAsync(save);
            var inserted = model.Checkouts.SingleOrDefault(row => row.Equipment == "Smoke test torque wrench");
            insertedId = inserted?.Id;
            Require(inserted is { Quantity: 5, Returned: false } && model.Status == "Checkout saved",
                $"{variant}: Save creates a row through EF Core");
            Require((await repository.ListAsync()).Count == count + 1, $"{variant}: a fresh DB context sees the insert");

            returned.SetCurrentValue(ToggleButton.IsCheckedProperty, true);
            HeadlessWindow.Pump();
            Require(model.Draft.Returned, $"{variant}: WPF checkbox updates the draft");
            Require((await repository.ListAsync()).Single(row => row.Id == insertedId).Returned == false,
                $"{variant}: the return remains a draft until saved");
            await InvokeAsync(save);
            Require((await repository.ListAsync()).Single(row => row.Id == insertedId).Returned,
                $"{variant}: the return persists and can be reloaded");

            Require(remove.Visibility == Visibility.Visible, $"{variant}: Remove reappears after saving");
            await InvokeAsync(remove);
            Require((await repository.ListAsync()).SequenceEqual(baseline), $"{variant}: removal restores the original dataset");
        }
        finally
        {
            if (insertedId is { } id)
                await repository.RemoveAsync(id);
        }
        Console.WriteLine($"{variant}: insert, update, reload, cancel and remove passed.");
        return bitmap;
    }

    internal static Task InvokeAsync(Button button)
    {
        var command = (IAsyncRelayCommand)button.Command;
        var invoke = (IInvokeProvider)new ButtonAutomationPeer(button).GetPattern(PatternInterface.Invoke);
        bool clicked = false;
        RoutedEventHandler onClick = (_, _) => clicked = true;
        button.Click += onClick;
        try
        {
            invoke.Invoke();
            HeadlessWindow.Pump();
            if (!clicked || command.ExecutionTask is not { } execution)
                throw new InvalidOperationException("The button did not invoke its bound command.");
            return execution;
        }
        finally
        {
            button.Click -= onClick;
        }
    }

    internal static byte[] Capture(FrameworkElement root, string path)
    {
        var image = new RenderTargetBitmap(Width, Height, 96, 96, PixelFormats.Pbgra32);
        image.Render(root);
        var encoder = new PngBitmapEncoder();
        encoder.Frames.Add(BitmapFrame.Create(image));
        using var stream = File.Create(path);
        encoder.Save(stream);
        var pixels = new byte[Width * Height * 4];
        image.CopyPixels(pixels, Width * 4, 0);
        return pixels;
    }

    private static int CountDifferentPixels(byte[] first, byte[] second)
    {
        int different = 0;
        for (int offset = 0; offset < first.Length; offset += 4)
        {
            if (!first.AsSpan(offset, 4).SequenceEqual(second.AsSpan(offset, 4)))
                different++;
        }
        return different;
    }

    internal static T Named<T>(FrameworkElement owner, string name) where T : FrameworkElement
        => owner.FindName(name) as T ?? throw new InvalidOperationException($"Control {name} was missing.");

    internal static void SetText(TextBox box, string value)
    {
        box.SetCurrentValue(TextBox.TextProperty, value);
        HeadlessWindow.Pump();
    }

    private static void Require(bool accepted, string context)
    {
        if (!accepted)
            throw new InvalidOperationException(context);
        checks++;
    }
}
