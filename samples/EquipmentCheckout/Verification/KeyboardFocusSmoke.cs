using System.Runtime.InteropServices;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Interop;
using CommunityToolkit.Mvvm.ComponentModel;

namespace EquipmentCheckout.Verification;

public sealed class FocusProbeDraft(string note, int quantity) : ObservableObject
{
    private string currentNote = note;
    private int currentQuantity = quantity;

    public string Note { get => currentNote; set => SetProperty(ref currentNote, value); }
    public int Quantity { get => currentQuantity; set => SetProperty(ref currentQuantity, value); }
}

public sealed class FocusProbeModel : ObservableObject
{
    private FocusProbeDraft draft = new("Original note", 4);

    public FocusProbeDraft Draft { get => draft; set => SetProperty(ref draft, value); }
}

public partial class StockFocusProbes : UserControl
{
    public StockFocusProbes() => InitializeComponent();
}

public partial class CompiledFocusProbes : UserControl
{
    public CompiledFocusProbes() => InitializeComponent();
}

internal static class KeyboardFocusSmoke
{
    private const uint KeyDown = 0x0100;
    private const uint KeyUp = 0x0101;
    private const uint Character = 0x0102;
    private const int TabKey = 0x09;

    internal static int Run()
    {
        var app = Program.CreateApplication();
        app.Dispatcher.InvokeAsync(() =>
        {
            var failures = new List<string>();
            foreach (bool stock in new[] { true, false })
            {
                string variant = stock ? "stock" : "compiled";
                try
                {
                    Exercise(stock);
                    Console.WriteLine($"{variant}: window-targeted Unicode text and Tab, keyboard traversal, focus veto, logical focus scope, validation, and draft replacement passed.");
                }
                catch (Exception error)
                {
                    failures.Add($"{variant}: {error}");
                }
            }

#if CHECKOUT_FORMS_23 && CHECKOUT_VERIFY_FORMS_22
            try { ExerciseAdaptiveEditor(); }
            catch (Exception error) { failures.Add($"adaptive: {error}"); }
#endif
#if CHECKOUT_COLLECTIONS_24
            try { ExerciseLoanBrowser(); }
            catch (Exception error) { failures.Add($"collections: {error}"); }
#endif
            foreach (string failure in failures)
                Console.Error.WriteLine(failure);
            app.Shutdown(failures.Count == 0 ? 0 : 1);
        });
        return app.Run();
    }

#if CHECKOUT_COLLECTIONS_24
    private static void ExerciseLoanBrowser()
    {
        var view = new Views.LoanBrowser([
            new Data.Checkout(1, "Camera", "Alex", 1, false),
            new Data.Checkout(2, "Tripod", "Jamie", 1, true)
        ]);
        var window = new Window { Content = view, Width = 980, Height = 450, ShowInTaskbar = false };
        window.Show();
        try
        {
            HeadlessWindow.Pump();
            GiveFocus(view.Query);
            ReplaceText(view.Query, "missing");
            Require(view.Query.IsKeyboardFocused && view.Loans.Items.Count == 0,
                "The empty result should leave the search field focused.");
            ReplaceText(view.Query, "cam");
            Require(view.Query.IsKeyboardFocused && view.Loans.Items.Count == 1 && view.Returns.Items.Count == 1,
                "Refining the search should preserve focus and leave the grouped view intact.");
            var handle = new WindowInteropHelper(window).Handle;
            int keyData = 1 | ((int)MapVirtualKey(TabKey, 0) << 16);
            PostWindowInput(handle, KeyDown, TabKey, keyData);
            PostWindowInput(handle, KeyUp, TabKey, keyData | unchecked((int)0xc0000000));
            HeadlessWindow.Pump();
            Require(view.Loans.IsKeyboardFocusWithin, "Tab should move from search into the filtered grid.");
            Console.WriteLine("collections: search, empty results and Tab into the grid passed.");
        }
        finally { window.Close(); }
    }
#endif

    private static void Exercise(bool stock)
    {
        var model = new FocusProbeModel();
        UserControl view = stock ? new StockFocusProbes() : new CompiledFocusProbes();
        view.DataContext = model;
        var note = AppSmoke.Named<TextBox>(view, "Note");
        var quantity = AppSmoke.Named<TextBox>(view, "Quantity");
        var next = AppSmoke.Named<Button>(view, "Next");
        var tools = AppSmoke.Named<StackPanel>(view, "Tools");
        var scopedButton = AppSmoke.Named<Button>(view, "ScopedButton");
        var window = new Window { Content = view, Width = 420, Height = 260, ShowInTaskbar = false };
        window.Show();

        try
        {
            HeadlessWindow.Pump();
            var handle = new WindowInteropHelper(window).Handle;
            GiveFocus(note);
            Require(handle != IntPtr.Zero && GetFocus() == handle, "The private window owns Win32 keyboard focus.");

            ReplaceText(note, "Ready to collect");
            Require(model.Draft.Note == "Original note", "The default trigger waits while the editor is focused.");

            KeyboardFocusChangedEventHandler veto = (_, args) => args.Handled = true;
            note.PreviewLostKeyboardFocus += veto;
            try
            {
                Keyboard.Focus(quantity);
                Require(note.IsKeyboardFocused && model.Draft.Note == "Original note",
                    "A vetoed focus transition cannot commit the note.");
            }
            finally
            {
                note.PreviewLostKeyboardFocus -= veto;
            }

            Traverse(note, FocusNavigationDirection.Next, quantity);
            Require(model.Draft.Note == "Ready to collect", "Forward traversal commits the edited note.");

            ReplaceText(quantity, "four");
            Require(!Validation.GetHasError(quantity) && model.Draft.Quantity == 4,
                "Uncommitted text has no conversion error yet.");
            Traverse(quantity, FocusNavigationDirection.Next, next);
            Require(Validation.GetHasError(quantity) && model.Draft.Quantity == 4,
                "Invalid text surfaces a conversion error when focus leaves.");
            Traverse(next, FocusNavigationDirection.Previous, quantity);
            ReplaceText(quantity, "11");
            Traverse(quantity, FocusNavigationDirection.Next, next);
            Require(!Validation.GetHasError(quantity) && model.Draft.Quantity == 11,
                "Reverse traversal returns to the editor and its corrected value commits.");

            GiveFocus(note);
            ReplaceText(note, "Edit in window scope");
            GiveFocus(scopedButton);
            Require(!note.IsKeyboardFocused && ReferenceEquals(FocusManager.GetFocusedElement(window), note) &&
                ReferenceEquals(FocusManager.GetFocusedElement(tools), scopedButton) && model.Draft.Note == "Ready to collect",
                "A separate focus scope keeps the editor's logical focus and its uncommitted value.");
            GiveFocus(note);
            Require(note.Text == "Edit in window scope", "Returning to the original scope restores the pending editor.");
            Traverse(note, FocusNavigationDirection.Next, quantity);
            Require(model.Draft.Note == "Edit in window scope", "Leaving logical focus in the original scope commits the edit.");

            ReplaceText(quantity, "99");
            var retired = model.Draft;
            model.Draft = new FocusProbeDraft("Replacement note", 7);
            HeadlessWindow.Pump();
            Require(quantity.IsKeyboardFocused && quantity.Text == "7", "Replacing the draft refreshes the focused editor.");
            Traverse(quantity, FocusNavigationDirection.Next, next);
            Require(retired.Quantity == 11 && model.Draft.Quantity == 7,
                "Focus loss after replacement must not transfer the retired draft's uncommitted input.");
            Traverse(next, FocusNavigationDirection.Previous, quantity);
            ReplaceText(quantity, "13");
            Traverse(quantity, FocusNavigationDirection.Next, next);
            Require(retired.Quantity == 11 && model.Draft.Quantity == 13, "Only the replacement draft receives the new edit.");

            Traverse(next, FocusNavigationDirection.Previous, quantity);
            ReplaceText(quantity, "invalid");
            Traverse(quantity, FocusNavigationDirection.Next, next);
            Require(Validation.GetHasError(quantity), "The replacement can acquire a conversion error.");
            var rejected = model.Draft;
            model.Draft = new FocusProbeDraft("New record", 21);
            HeadlessWindow.Pump();
            Require(!Validation.GetHasError(quantity) && quantity.Text == "21" && rejected.Quantity == 13,
                "Switching records clears the previous record's validation error and keeps its last valid value.");

            GiveFocus(note);
            note.SelectAll();
            const string message = "Lån – 機材";
            foreach (char character in message)
                PostWindowInput(handle, Character, character, 1);
            HeadlessWindow.Pump();
            Require(note.Text == message && model.Draft.Note == "New record",
                "Unicode window input reaches the editor and stays pending until focus leaves.");

            int scanCode = (int)MapVirtualKey(TabKey, 0);
            int keyData = 1 | (scanCode << 16);
            PostWindowInput(handle, KeyDown, TabKey, keyData);
            PostWindowInput(handle, KeyUp, TabKey, keyData | unchecked((int)0xc0000000));
            HeadlessWindow.Pump();
            Require(quantity.IsKeyboardFocused && model.Draft.Note == message,
                "The window's Tab key messages navigate to quantity and commit the Unicode note.");
        }
        finally
        {
            window.Close();
        }
    }

#if CHECKOUT_FORMS_23 && CHECKOUT_VERIFY_FORMS_22
#if CHECKOUT_VERIFY_NAVIGATION32
    private static void ExerciseNestedErrors(CheckoutProductivityProbe view)
    {
        var field = new TextBox { Name = "Serial" };
        var details = new Expander { Header = "Details", Content = field };
        var visible = new TextBox { Name = "Notes" };
        var tab = new TabItem { Header = "Equipment", Content = new StackPanel { Children = { details, visible } } };
        var tabs = new TabControl { Items = { new TabItem { Header = "General" }, tab } };
        view.Editor.Children.Clear();
        view.Editor.Children.Add(tabs);
        HeadlessWindow.Pump();

        var binding = field.SetBinding(TextBox.TextProperty,
            new System.Windows.Data.Binding("Tag") { Source = field, Mode = System.Windows.Data.BindingMode.OneWay });
        Validation.MarkInvalid(binding, new ValidationError(new ExceptionValidationRule(), binding, "Missing", null));
        HeadlessWindow.Pump();
        Require(!tab.IsSelected && !details.IsExpanded && view.Errors.Items.Count == 1,
            "Summarize the hidden error without opening its tab or expander.");

        foreach (var action in new[] { view.First, (Button)view.Errors.Items[0] })
        {
            GiveFocus(action);
            action.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
            HeadlessWindow.Pump();
            Require(tab.IsSelected && details.IsExpanded && field.IsKeyboardFocused,
                "Reveal the nested editor and focus it from either action.");
            details.IsExpanded = false;
            tabs.SelectedIndex = 0;
            HeadlessWindow.Pump();
        }

        KeyboardFocusChangedEventHandler veto = (_, args) => args.Handled = true;
        field.PreviewGotKeyboardFocus += veto;
        GiveFocus(view.First);
        view.First.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
        HeadlessWindow.Pump();
        field.PreviewGotKeyboardFocus -= veto;
        Require(tabs.SelectedIndex == 0 && !details.IsExpanded,
            "A vetoed focus request must restore the original tab and collapsed state.");

        var other = visible.SetBinding(TextBox.TextProperty,
            new System.Windows.Data.Binding("Tag") { Source = visible, Mode = System.Windows.Data.BindingMode.OneWay });
        tabs.SelectedItem = tab;
        HeadlessWindow.Pump();
        Validation.MarkInvalid(other, new ValidationError(new ExceptionValidationRule(), other, "Missing", null));
        HeadlessWindow.Pump();
        GiveFocus(view.First);
        view.First.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
        HeadlessWindow.Pump();
        Require(!details.IsExpanded && visible.IsKeyboardFocused,
            "A visible invalid field takes priority over an earlier collapsed editor.");
        Validation.ClearInvalid(other);
        tabs.SelectedIndex = 0;
        HeadlessWindow.Pump();
        Validation.ClearInvalid(binding);
        HeadlessWindow.Pump();
        Require(view.Errors.Items.Count == 0, "A hidden correction should remove the summary link.");
        Console.WriteLine("adaptive: nested navigation, focus veto, visible priority and correction passed.");
    }
#endif

    private static void ExerciseAdaptiveEditor()
    {
        var model = new CheckoutFormModel();
        var view = new CheckoutProductivityProbe { DataContext = model };
        var window = new Window { Content = view, Width = 610, Height = 420, ShowInTaskbar = false };
        window.Show();
        try
        {
            HeadlessWindow.Pump();
            GiveFocus(view.Amount);
            ReplaceText(view.Amount, "0");
            Require(view.Amount.IsKeyboardFocused && view.Errors.Items.Count == 1,
                "Live validation must leave focus in the invalid field.");
            window.Width = 340;
            HeadlessWindow.Pump();
            Require(view.Amount.IsKeyboardFocused && view.Amount.Text == "0",
                "Changing columns should retain keyboard focus and the invalid draft.");
            var item = (Button)view.Errors.Items[0];
            Traverse(view.Amount, FocusNavigationDirection.Next, item);
            item.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
            HeadlessWindow.Pump();
            Require(view.Amount.IsKeyboardFocused, "The summary entry should return focus to its input.");
            GiveFocus(view.First);
            view.First.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
            HeadlessWindow.Pump();
            Require(view.Amount.IsKeyboardFocused, "First error should focus the invalid field.");
            ReplaceText(view.Amount, "2");
            Require(view.Errors.Items.Count == 0 && model.Quantity == 2, "Correcting the input clears the summary.");
            Traverse(view.Amount, FocusNavigationDirection.Next, view.First);
#if CHECKOUT_VERIFY_NAVIGATION32
            ExerciseNestedErrors(view);
#endif
            Console.WriteLine("adaptive: keyboard focus survives reflow, both error links and correction.");
        }
        finally
        {
            window.Close();
        }
    }
#endif

    private static void ReplaceText(TextBox editor, string value)
    {
        editor.SelectAll();
        editor.SelectedText = value;
        HeadlessWindow.Pump();
    }

    private static void GiveFocus(UIElement element)
    {
        Keyboard.Focus(element);
        HeadlessWindow.Pump();
        Require(element.IsKeyboardFocused && ReferenceEquals(Keyboard.FocusedElement, element),
            $"WPF did not focus {((FrameworkElement)element).Name}.");
    }

    private static void Traverse(UIElement start, FocusNavigationDirection direction, FrameworkElement expected)
    {
        bool moved = start.MoveFocus(new TraversalRequest(direction));
        HeadlessWindow.Pump();
        Require(moved && expected.IsKeyboardFocused && ReferenceEquals(Keyboard.FocusedElement, expected),
            $"{direction} traversal did not focus {expected.Name}.");
    }

    private static void Require(bool condition, string message)
    {
        if (!condition)
            throw new InvalidOperationException(message);
    }

    private static void PostWindowInput(IntPtr handle, uint message, int value, int data)
    {
        Require(PostMessage(handle, message, value, data), "Posting input to the private window failed.");
    }

    [DllImport("user32.dll", CharSet = CharSet.Unicode)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool PostMessage(IntPtr handle, uint message, nint value, nint data);

    [DllImport("user32.dll", CharSet = CharSet.Unicode)]
    private static extern uint MapVirtualKey(uint code, uint mapType);

    [DllImport("user32.dll")]
    private static extern IntPtr GetFocus();
}
