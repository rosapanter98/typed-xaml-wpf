using System.IO;
using System.Windows;
using System.Windows.Automation.Peers;
using System.Windows.Automation.Provider;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using System.Windows.Data;
using System.Windows.Documents;
using System.Windows.Input;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using CommunityToolkit.Mvvm.Input;
using EquipmentCheckout.Data;
using EquipmentCheckout.Views;

namespace EquipmentCheckout.Verification;

#if CHECKOUT_VERIFY_VALIDATION
public partial class CompiledValidationProbe : UserControl
{
    public CompiledValidationProbe() => InitializeComponent();
}
#endif

#if CHECKOUT_VERIFY_IMPLICIT_PROPERTIES
public partial class ImplicitPropertiesProbe : UserControl
{
    public ImplicitPropertiesProbe() => InitializeComponent();
}
#endif

internal static class AppSmoke
{
    internal const int Width = 1180;
    internal const int Height = 725;
#if CHECKOUT_DIRECT_TWOWAY
    internal const bool DirectEditors = true;
#else
    internal const bool DirectEditors = false;
#endif
    private static int checks;

    internal static async Task RunAsync(CheckoutRepository repository, string output)
    {
#if CHECKOUT_FORMS_23
        CheckoutProbeDesktop.ResetPrivateKeyState();
#endif
        Directory.CreateDirectory(output);
        Console.WriteLine($"Database: {await repository.DatabaseVersionAsync()}");
        var baseline = await repository.ListAsync();
        Require(baseline.Count > 0, "Seed data is available.");

        byte[] stock = await ExerciseAsync(repository, baseline, useStock: true, output);
        byte[] compiled = await ExerciseAsync(repository, baseline, useStock: false, output);
        int differentPixels = CountDifferentPixels(stock, compiled);
        Console.WriteLine($"Valid checkout screen: {differentPixels:N0} differing pixels out of {Width * Height:N0}.");
        Require(differentPixels == 0, "Both dashboards render the same seeded checkout.");
#if CHECKOUT_VERIFY_VALIDATION
        var model = new CheckoutViewModel(repository) { Selection = baseline[0] };
        var probe = new CompiledValidationProbe { DataContext = model };
        using var host = new HeadlessWindow(probe, Width, Height);
        CheckLookup(probe, model, output);
        CheckSummary(probe, model);
        var reference = Named<Grid>(probe, "ReferenceGrid");
        CheckEditorLayout(Named<Grid>(probe, "EditorGrid"), reference);
#if CHECKOUT_VERIFY_IMPLICIT_PROPERTIES
        CheckImplicitProperties(reference);
        CheckCompactTheme("Stock");
        CheckCompactTheme("Compiled");
        CheckCompactTheme("Implicit");
#endif
        CheckQuantityValidation(probe, model, "HasError(EditorGrid)");
        CheckEditorTriggers(probe, model);
        Console.WriteLine("PASS  Grid spacing matches stock WPF and live editing respects local trigger overrides.");
        Console.WriteLine("PASS  The field controls its hint and HasError(EditorGrid) respects SaveCommand.CanExecute.");
#endif
#if CHECKOUT_VERIFY_CONTROLS_17
        CheckoutLoanFeedbackSmoke.Run(output);
#endif
#if CHECKOUT_VERIFY_COMPACT_18
        CheckoutInventorySmoke.Run(output);
#endif
#if CHECKOUT_VERIFY_EDITING_19
        await CheckoutLoanEditorSmoke.RunAsync(output);
#endif
#if CHECKOUT_VERIFY_COMPACT_20
        CompactSelectionProbe.Verify();
#endif
#if CHECKOUT_VERIFY_SYNTAX_210
        Syntax210Probe.Verify();
#endif
#if CHECKOUT_VERIFY_COMPONENTS
        LoanFilterProbe.Verify(baseline[0]);
#endif
#if CHECKOUT_VERIFY_GRID34
        GridEditor34Probe.Run();
        GridLookup34.Verify();
        GridLayout34Probe.Run(output);
        GridQuery34.Verify();
#endif
#if CHECKOUT_VERIFY_GRID35
        Grid35Probe.Verify();
#endif
#if CHECKOUT_VERIFY_GRID37
        Grid37Probe.Verify(output);
#endif
#if CHECKOUT_VERIFY_GRID39
        await Grid39Probe.VerifyAsync(output);
#endif
#if CHECKOUT_VERIFY_REACTIVE
        await ReactiveReturnProbe.VerifyAsync();
#endif
#if CHECKOUT_VERIFY_FORMS_22
        CheckoutFormProbe.Verify(output);
#if CHECKOUT_FORMS_23
        CheckoutProductivityProbe.Verify(output);
#endif
#endif
#if CHECKOUT_COLLECTIONS_24
        LoanBrowserSmoke.Verify(baseline, output);
#endif
#if CHECKOUT_CONTROLS_25
        await LoanWorkspaceSmoke.VerifyAsync(output);
#endif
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
        Require(model.IsDirty && retiredDraft.Equipment == "Unaccepted change", $"{variant}: typing updates the draft immediately");
        Require((await repository.ListAsync()).SequenceEqual(baseline), $"{variant}: typing creates no database write");
#if CHECKOUT_VERIFY_VALIDATION
        if (!useStock)
        {
#if CHECKOUT_FORMS_23
            // A synthetic Escape still uses the host's current modifier keys.
            // Wait for a plain gesture before raising the one command event.
            for (int i = 0; i < 100 && Keyboard.Modifiers != ModifierKeys.None; i++)
                await Task.Delay(20);
#endif
            CheckEditorCommands(form, model);
        }
        else
#endif
            model.CancelCommand.Execute(null);
        HeadlessWindow.Pump();
        Require(!model.IsDirty && equipment.Text == baseline[0].Equipment && !ReferenceEquals(retiredDraft, model.Draft),
            $"{variant}: Cancel restores the saved values");
        model.Selection = baseline[1];
        HeadlessWindow.Pump();
        SetText(equipment, "Replacement");
        Require(model.Draft.Equipment == "Replacement" && retiredDraft.Equipment == "Unaccepted change",
            $"{variant}: edits reach the new draft only");
        model.CancelCommand.Execute(null);
        HeadlessWindow.Pump();

        int count = baseline.Count;
        CheckQuantityValidation(form, model, variant);
        Require(remove.Visibility == Visibility.Collapsed, $"{variant}: new drafts cannot be removed");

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
            var saved = model.Selection!;
            var competing = saved with { Quantity = saved.Quantity + 1 };
            await repository.SaveAsync(competing, saved);
            SetText(equipment, "Local draft");
            await InvokeAsync(remove);
            Require((await repository.ListAsync()).SingleOrDefault(row => row.Id == saved.Id) == competing &&
                model.Selection == saved && model.Draft.Equipment == "Local draft" && model.IsDirty,
                $"{variant}: a stale Remove must keep the newer checkout and the open draft");

            await model.LoadAsync(saved.Id);
            HeadlessWindow.Pump();
            await InvokeAsync(remove);
            Require((await repository.ListAsync()).SequenceEqual(baseline), $"{variant}: removal restores the original dataset");
        }
        finally
        {
            if (insertedId is { } id && (await repository.ListAsync()).SingleOrDefault(row => row.Id == id) is { } leftover)
                await repository.RemoveAsync(leftover);
        }
        Console.WriteLine($"{variant}: insert, update, reload, cancel and remove passed.");
        return bitmap;
    }

#if CHECKOUT_VERIFY_VALIDATION
    private static void CheckSummary(CompiledValidationProbe form, CheckoutViewModel model)
    {
        var container = Named<StackPanel>(form, "Summary");
        var title = Named<TextBlock>(form, "DraftSummary");
        var copy = Named<TextBox>(form, "CopyName");
        var note = Named<TextBox>(form, "LocalNote");
        var grid = Named<DataGrid>(form, "Loans");
        var selected = model.Selection!;
        Require(copy.IsReadOnly && copy.IsEnabled && !note.IsReadOnly && copy.Text == selected.Equipment,
            "Read-only text remains enabled and respects a field override");
        var extra = new TextBox();
        container.Children.Add(extra);
        HeadlessWindow.Pump();
        Require(extra.IsReadOnly && title.FontWeight == FontWeights.Bold &&
                title.Text == $"{selected.Equipment} (quantity {selected.Quantity:D2})",
            "A newly added field inherits the form setting and the current selection is emphasized");
        model.Draft.Quantity = 7;
        HeadlessWindow.Pump();
        Require(title.Text == $"{selected.Equipment} (quantity 07)", "Formatted labels should react to a nested edit");
        model.Selection = null;
        HeadlessWindow.Pump();
        Require(!copy.IsReadOnly && !extra.IsReadOnly && title.FontWeight == FontWeights.Normal &&
                title.Text == " (quantity 01)", "Clearing selection restores editing, style and formatted draft values");
        model.Selection = selected;
        model.Checkouts.Add(selected);
        HeadlessWindow.Pump();
        grid.UpdateLayout();
        Require(!grid.AutoGenerateColumns && grid.Columns.Count == 4 &&
                grid.Columns.Select(c => c.SortMemberPath).SequenceEqual(new[] { "Equipment", "Borrower", "Quantity", "Returned" }) &&
                grid.Columns.All(c => c.IsReadOnly), "Only the requested properties appear, in order, with sorting");
        Require(grid.Columns[0].GetCellContent(selected) is TextBlock name && name.Text == selected.Equipment &&
                grid.Columns[1].GetCellContent(selected) is TextBlock borrower && borrower.Text == selected.Borrower &&
                grid.Columns[2].GetCellContent(selected) is TextBlock count && count.Text == selected.Quantity.ToString() &&
                grid.Columns[3].GetCellContent(selected) is CheckBox status && status.IsChecked == selected.Returned,
            "Generated text and checkbox cells show the actual SQLite record");
        model.Checkouts.Clear();
        container.Children.Remove(extra);
        Console.WriteLine("PASS  Form editing, interpolation, typed styling and selected DataGrid columns.");
    }

    internal static IEnumerable<Label> LogicalLabels(DependencyObject root)
    {
        foreach (var child in LogicalTreeHelper.GetChildren(root).OfType<DependencyObject>())
            if (child is Label label) yield return label;
            else foreach (var nested in LogicalLabels(child)) yield return nested;
    }

    private static void CheckEditorCommands(UserControl form, CheckoutViewModel model)
    {
        var fields = LogicalLabels(Named<StackPanel>(form, "EditorForm")).ToArray();
        var names = new[] { "EquipmentField", "BorrowerField", "QuantityField" };
        Require(fields.Length == names.Length && fields.Select(l => l.Target).SequenceEqual(names.Select(form.FindName)),
            "Every label should resolve the correct following text field");
#if CHECKOUT_FORMS_23
        var save = Named<Button>(form, "SaveButton");
        Require(Equals(save.ToolTip, "Ctrl+S"), "Show the active Save shortcut.");
        // Start at the edited field so the probe also exercises the TextBox's input handling.
        var editor = Named<TextBox>(form, "EquipmentField");
        var input = new KeyEventArgs(Keyboard.PrimaryDevice, PresentationSource.FromVisual(editor),
            Environment.TickCount, Key.Escape) { RoutedEvent = Keyboard.KeyDownEvent };
        var modifiers = Keyboard.Modifiers;
        if (modifiers != ModifierKeys.None)
            throw new InvalidOperationException($"Cannot probe plain Escape while {modifiers} is held.");
        editor.RaiseEvent(input);
        Require(input.Handled && !model.IsDirty,
            $"Escape should use Cancel before the editor loses focus. Handled={input.Handled}, " +
            $"dirty={model.IsDirty}, canEdit={model.CanEdit}, modifiers={Keyboard.Modifiers}.");
#else
        var cancel = form.InputBindings.OfType<System.Windows.Input.KeyBinding>().Single(k => k.Key == System.Windows.Input.Key.Escape);
        Require(ReferenceEquals(cancel.Command, model.CancelCommand) && cancel.Command.CanExecute(null),
            "The editor's Escape key should use the same available command as Cancel");
        cancel.Command.Execute(null);
#endif
        Console.WriteLine("PASS  Labels target the right fields and Escape uses the actual Cancel command.");
    }

    private static void CheckLookup(CompiledValidationProbe view, CheckoutViewModel model, string output)
    {
        var preview = Named<AdornerDecorator>(view, "LookupPreview");
        var panel = Named<Border>(view, "LookupPanel");
        var query = Named<TextBox>(view, "Query");
        var list = Named<ListBox>(view, "Matches");
        var layer = preview.AdornerLayer;
        var hint = layer.GetAdorners(query)?.Single() ?? throw new InvalidOperationException("Missing search hint");
        var empty = layer.GetAdorners(list)?.Single() ?? throw new InvalidOperationException("Missing empty view");
        HeadlessWindow.Pump();
        preview.UpdateLayout();
        Require(!hint.IsHitTestVisible && hint.IsVisible && query.Text == "" &&
                !empty.IsHitTestVisible && empty.IsVisible && !list.HasItems,
            "The hint and empty template should be visible without changing the underlying controls");
        Require(VisualTreeHelper.GetChild(empty, 0) is ContentPresenter presenter && presenter.Content == model,
            "The empty template should receive the list's data context");
        // Capture the same control tree without and with its separate adorner layer.
        var before = Capture(panel, Path.Combine(output, "lookup-before.png"), 448, 212);
        var after = Capture(preview, Path.Combine(output, "lookup-after.png"), 448, 212);
        Require(CountDifferentPixels(before, after) > 0, "The overlays should paint actual content");

        panel.Visibility = Visibility.Hidden;
        HeadlessWindow.Pump();
        Require(!hint.IsVisible && !empty.IsVisible, "Hidden ancestors should also hide both overlays");
        panel.Visibility = Visibility.Visible;
        SetText(query, "tripod");
        Require(!hint.IsVisible && empty.IsVisible, "Typing should hide only the placeholder");
        CheckSelectAll(query);
        model.Checkouts.Add(model.Selection!);
        HeadlessWindow.Pump();
        Require(list.HasItems && !empty.IsVisible, "The first item should replace the empty template");
        model.Checkouts.Clear();
        SetText(query, "");
        Require(hint.IsVisible && empty.IsVisible, "Clearing the query and items should restore both overlays");
        Console.WriteLine("PASS  Placeholder, keyboard selection and empty collection template.");
    }

    private static void CheckSelectAll(TextBox query)
    {
        // Exercise the WPF event without moving keyboard focus away from the user.
        query.RaiseEvent(new System.Windows.Input.KeyboardFocusChangedEventArgs(
            System.Windows.Input.Keyboard.PrimaryDevice, Environment.TickCount, null, query)
            { RoutedEvent = System.Windows.Input.Keyboard.GotKeyboardFocusEvent });
        HeadlessWindow.Pump();
        Require(query.Text.Length > 0 && query.SelectedText == query.Text, "Keyboard focus should select the existing query");
    }

#if CHECKOUT_VERIFY_IMPLICIT_PROPERTIES
    private static void CheckImplicitProperties(Grid reference)
    {
        var form = new ImplicitPropertiesProbe();
        using var host = new HeadlessWindow(form, Width, Height);
        var editor = Named<Grid>(form, "EditorGrid");
        CheckEditorLayout(editor, reference);
        var field = Named<TextBox>(form, "EquipmentField");
        var label = Named<Label>(form, "EquipmentLabel");
        Require(label.Target == field && VisualTreeHelper.GetOffset(editor).Y == label.ActualHeight + 8,
            "The label should target the equipment field with an eight-unit gap before the grid");
        var hint = AdornerLayer.GetAdornerLayer(field)?.GetAdorners(field)?.Single()
            ?? throw new InvalidOperationException("Missing implicit placeholder");
        Require(hint.IsVisible && field.Text == "", "A placeholder should leave the equipment field empty");
        SetText(field, "tripod");
        Require(!hint.IsVisible, "Entering equipment should hide the placeholder");
        CheckSelectAll(field);
        Console.WriteLine("PASS  Prefix-free layout, label, placeholder and keyboard selection.");
    }

    private sealed class CheckoutSaveButton : Button
    {
        // Set ButtonBase's actual state without capturing the mouse.
        internal void Press(bool pressed) => IsPressed = pressed;
    }

    private static void CheckCompactTheme(string variant)
    {
        var theme = new ResourceDictionary
        {
            Source = new Uri($"pack://application:,,,/Verification/{variant}CompactTheme.xaml")
        };
        var save = new CheckoutSaveButton { Style = (Style)theme["PrimaryButton"], Content = "_Save" };
        var first = new ListBoxItem { Content = "Tripod" };
        var second = new ListBoxItem { Content = "Camera" };
        var panel = new StackPanel { Resources = theme, Children = { save, first, second } };
        using var host = new HeadlessWindow(panel, Width, Height);
        var caption = (ContentPresenter)save.Template.FindName("SaveCaption", save);
        Require(save.Padding == new Thickness(14, 8, 14, 8) &&
                VisualTreeHelper.GetChild(caption, 0) is AccessText { AccessKey: 'S' or 's' },
            $"{variant}: BasedOn preserves the button padding and Save access key");
        Require(ColorOf(save.Background) == Colors.SteelBlue, $"{variant}: primary button resolves the local accent");
        save.Press(true);
        Require(save.Opacity == 0.75, $"{variant}: pressed style activates");
        save.Press(false);
        Require(save.Opacity == 1, $"{variant}: releasing restores opacity");
        save.Opacity = 0.8;
        save.IsEnabled = false;
        Require(save.Opacity == 0.8, $"{variant}: local opacity beats the disabled trigger");
        save.ClearValue(UIElement.OpacityProperty);
        Require(save.Opacity == 0.5, $"{variant}: clearing the local value reveals the disabled trigger");
        save.IsEnabled = true;
        Require(save.Opacity == 1, $"{variant}: enabling restores opacity");

        // Check the WPF trigger wiring without moving the user's pointer or keyboard focus.
        bool HasTrigger(DependencyProperty state, DependencyProperty target) =>
            first.Template.Triggers.OfType<Trigger>().Any(t => t.Property == state && t.Value is true &&
                t.Setters.OfType<Setter>().Any(s => s.TargetName == "RowChrome" && s.Property == target));
        Require(HasTrigger(UIElement.IsMouseOverProperty, Border.BackgroundProperty) &&
                HasTrigger(UIElement.IsKeyboardFocusedProperty, Border.BorderThicknessProperty),
            $"{variant}: hover and keyboard focus target the correct row chrome properties");
        var firstChrome = (Border)first.Template.FindName("RowChrome", first);
        var secondChrome = (Border)second.Template.FindName("RowChrome", second);
        static Color ColorOf(Brush brush) => ((SolidColorBrush)brush).Color;
        void CheckRow(Color background, Color border, string step)
        {
            HeadlessWindow.Pump();
            Require(ColorOf(firstChrome.Background) == background && ColorOf(firstChrome.BorderBrush) == border,
                $"{variant}: {step} should set row background to {background} and border to {border}");
            Require(ColorOf(secondChrome.Background) == Colors.White && ColorOf(secondChrome.BorderBrush) == Colors.Gray,
                $"{variant}: {step} leaves the other template instance alone");
        }

        CheckRow(Colors.White, Colors.Gray, "initial state");
        first.IsSelected = true;
        CheckRow(Colors.LightBlue, Colors.SteelBlue, "selection");
        theme["Accent"] = Brushes.DarkBlue;
        HeadlessWindow.Pump();
        Require(ColorOf(save.Background) == Colors.DarkBlue && ColorOf(firstChrome.BorderBrush) == Colors.SteelBlue,
            $"{variant}: replacing the accent updates only DynamicResource");
        first.IsEnabled = false;
        CheckRow(Colors.Silver, Colors.SteelBlue, "later disabled trigger");
        first.IsEnabled = true;
        CheckRow(Colors.LightBlue, Colors.SteelBlue, "re-enable while selected");
        first.IsSelected = false;
        CheckRow(Colors.White, Colors.Gray, "deselection");
        Console.WriteLine($"PASS  {variant} theme: button states, access key, resources and row template triggers.");
    }
#endif

    private static void CheckEditorLayout(Grid editor, Grid reference)
    {
        static Rect Bounds(Grid grid, string name)
        {
            var field = Named<TextBox>(grid, name);
            return new Rect(field.TransformToAncestor(grid).Transform(new Point()), field.RenderSize);
        }

        Require(Bounds(editor, "EquipmentField") == Bounds(reference, "DeferredEquipment"),
            "Grid spacing should leave the outer edges unchanged");
        Require(Bounds(editor, "BorrowerField") == Bounds(reference, "StockBorrower"),
            "Column spacing should preserve the field's own margins");
        Require(Bounds(editor, "QuantityField") == Bounds(reference, "StockQuantity"),
            "The second row should span both columns and their gap below the row spacer");
    }

    private static void CheckEditorTriggers(CompiledValidationProbe form, CheckoutViewModel model)
    {
        var live = Named<TextBox>(form, "EquipmentField");
        var deferred = Named<TextBox>(form, "DeferredEquipment");
        var stock = Named<TextBox>(form, "StockBorrower");
        static UpdateSourceTrigger? Trigger(TextBox field) =>
            field.GetBindingExpression(TextBox.TextProperty)?.ParentBinding.UpdateSourceTrigger;

#if CHECKOUT_DIRECT_TWOWAY
        Require(Trigger(live) is null && Trigger(deferred) is null &&
#else
        Require(Trigger(live) == UpdateSourceTrigger.PropertyChanged && Trigger(deferred) == UpdateSourceTrigger.LostFocus &&
#endif
                Trigger(stock) == UpdateSourceTrigger.Default,
            "The view's live-editing default should apply only to typed bindings with an omitted trigger");
        SetText(live, "Tripod");
        Require(model.Draft.Equipment == "Tripod" && deferred.Text == "Tripod" && stock.Text == model.Draft.Borrower,
            "A live edit should reach the draft and refresh the other editor immediately");
        string borrower = model.Draft.Borrower;
        SetText(deferred, "Pending tripod");
        SetText(stock, "Pending borrower");
        Require(model.Draft.Equipment == "Tripod" && model.Draft.Borrower == borrower,
            "The LostFocus override and stock TextBox should both keep edits pending");
    }
#endif

    private static void CheckQuantityValidation(UserControl form, CheckoutViewModel model, string variant)
    {
        var equipment = Named<TextBox>(form, "EquipmentField");
        var borrower = Named<TextBox>(form, "BorrowerField");
        var quantity = Named<TextBox>(form, "QuantityField");
        var hint = form.FindName("QuantityHint") as TextBlock ??
            ((StackPanel)quantity.Parent).Children.OfType<TextBlock>().Single();
        var save = Named<Button>(form, "SaveButton");

        void CheckState(string step, int expectedQuantity, bool hasError, bool canSave)
        {
            Require(model.Draft.Quantity == expectedQuantity && Validation.GetHasError(quantity) == hasError,
                $"{variant}: {step} should leave quantity {expectedQuantity}, HasError={hasError}");
            Require(hint.Visibility == (hasError ? Visibility.Visible : Visibility.Collapsed),
                $"{variant}: {step} should show the hint only for invalid input");
            Require(save.Command?.CanExecute(null) == canSave && save.IsEnabled == (canSave && !hasError),
                $"{variant}: {step} should respect both command CanExecute and field validity");
        }

        int original = model.Draft.Quantity;
        SetText(quantity, "oops");
        CheckState("before Cancel", original, hasError: true, canSave: true);
        model.CancelCommand.Execute(null);
        HeadlessWindow.Pump();
        Require(quantity.Text == original.ToString(), $"{variant}: Cancel restores the original quantity text");
        CheckState("after Cancel", original, hasError: false, canSave: true);

        model.NewCheckoutCommand.Execute(null);
        HeadlessWindow.Pump();
        Require(equipment.Text.Length == 0 && borrower.Text.Length == 0 && quantity.Text == "1",
            $"{variant}: new draft fields reset");
        CheckState("blank draft", 1, hasError: false, canSave: false);
        SetText(equipment, "Smoke test torque wrench");
        CheckState("missing borrower", 1, hasError: false, canSave: false);
        SetText(borrower, "Smoke test borrower");
        SetText(quantity, "oops");
        CheckState("conversion failure", 1, hasError: true, canSave: true);
        SetText(quantity, "2");
        CheckState("conversion corrected", 2, hasError: false, canSave: true);
        SetText(quantity, "150");
        CheckState("out-of-range quantity", 2, hasError: true, canSave: true);
        SetText(quantity, "5");
        CheckState("valid correction", 5, hasError: false, canSave: true);
        SetText(borrower, "");
        CheckState("borrower cleared after correction", 5, hasError: false, canSave: false);
        SetText(borrower, "Smoke test borrower");
        CheckState("borrower restored", 5, hasError: false, canSave: true);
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

    internal static byte[] Capture(FrameworkElement root, string path, int width = Width, int height = Height)
    {
        var image = new RenderTargetBitmap(width, height, 96, 96, PixelFormats.Pbgra32);
        image.Render(root);
        var encoder = new PngBitmapEncoder();
        encoder.Frames.Add(BitmapFrame.Create(image));
        using var stream = File.Create(path);
        encoder.Save(stream);
        var pixels = new byte[width * height * 4];
        image.CopyPixels(pixels, width * 4, 0);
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

    internal static void Require(bool accepted, string context)
    {
        if (!accepted)
            throw new InvalidOperationException(context);
        checks++;
    }
}
