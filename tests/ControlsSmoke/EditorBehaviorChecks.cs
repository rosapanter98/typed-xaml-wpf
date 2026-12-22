using System.Collections.ObjectModel;
using System.ComponentModel;
using System.Runtime.CompilerServices;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Data;
using System.Windows.Input;
using System.Windows.Threading;
using TypedXaml.Wpf.Controls;

namespace ControlsSmoke;

public partial class FocusErrorView : UserControl
{
    public FocusErrorView() => InitializeComponent();
}

internal static class EditorBehaviorChecks
{
    internal static async Task Run()
    {
        await KeysWithoutAnEditReachTheDialog();
        await StoredNumberOutsideLimits();
        await StoredTextOutsideMask();
        await FirstErrorOpensItsTab();
        await FirstErrorButtonOpensItsTab();
        await FramesAreNotTabStops();
    }

    private static async Task KeysWithoutAnEditReachTheDialog()
    {
        var number = new NumberBox { Value = 4 };
        var duration = new TimeSpanBox { Value = TimeSpan.FromMinutes(5) };
        var date = new DateTimePicker { Value = new DateTime(2026, 1, 2, 8, 0, 0) };
        var color = new ColorPicker();
        var list = new CollectionEditor { ItemsSource = new ObservableCollection<string> { "a", "b" } };
        var window = Show(new StackPanel { Children = { number, duration, date, color, list } });
        await Settle();
        foreach (var (input, first, second) in new[]
        {
            (Part(number, "PART_Input"), "5", "6"), (duration, "00:06:00", "00:07:00"), (Part(date, "PART_Time"), "09:00", "10:00"),
            (Part(color, "PART_Hex"), "#102030", "#405060"), (Part(list, "PART_Text"), "c", "d")
        })
            foreach (var (key, edit) in new[] { (Key.Enter, first), (Key.Escape, second) })
            {
                Require(!Press(input, key), $"{key} without an edit is left to the dialog ({input.Text})");
                input.Text = edit;
                Require(Press(input, key), $"{key} with an edit is used by the editor ({edit})");
                Require(!Press(input, key), $"A second {key} is left to the dialog ({edit})");
            }
        window.Close();
    }

    private static async Task StoredNumberOutsideLimits()
    {
        var record = new Record { Amount = 150 };
        var box = new NumberBox { Maximum = 100 };
        box.SetBinding(NumberBox.ValueProperty, new Binding(nameof(Record.Amount)) { Source = record, Mode = BindingMode.TwoWay });
        var elsewhere = new TextBox();
        var window = Show(new StackPanel { Children = { box, elsewhere } });
        await Settle();
        window.Activate();
        var input = Part(box, "PART_Input");
        Require(input.Text == "100" && record.Amount == 150 && box.IsOutOfRange, "A stored number above the maximum is marked");
        input.Focus();
        elsewhere.Focus();
        await Settle();
        Require(record.Amount == 150 && box.IsOutOfRange, "Leaving the editor without an edit keeps the stored number and the mark");
        input.Text = "10";
        input.Text = "100";
        Press(input, Key.Enter);
        Require(record.Amount == 100 && !box.IsOutOfRange, "Entering the displayed limit saves it");
        record.Amount = 170;
        Require(box.IsOutOfRange, "A new stored number is checked");
        box.Maximum = 200;
        Require(!box.IsOutOfRange && box.Value == 170, "Raising the limit clears the mark");
        Require(!new NumberBox { Maximum = 100, Value = 150 }.IsOutOfRange, "An unbound number has no stored value to warn about");
        window.Close();
    }

    private static async Task StoredTextOutsideMask()
    {
        var record = new Record { Code = "ABC" };
        var mask = new MaskedTextBox { Mask = "000-000" };
        mask.SetBinding(TextBox.TextProperty, new Binding(nameof(Record.Code))
            { Source = record, Mode = BindingMode.TwoWay, UpdateSourceTrigger = UpdateSourceTrigger.PropertyChanged });
        var window = Show(mask);
        await Settle();
        Require(mask.Text == "ABC" && !mask.IsComplete && record.Code == "ABC", "Stored text that does not fit stays visible");
        mask.Select(2, 1);
        mask.SelectedText = "";
        Require(mask.Text == "AB" && record.Code == "AB", "Text that does not fit can be deleted one key at a time");
        mask.SelectAll();
        mask.SelectedText = "123456";
        Require(mask.Text == "123-456" && mask.IsComplete, "A fitting value uses the mask again");
        mask.SelectAll();
        mask.SelectedText = "x";
        Require(mask.Text == "123-456" && record.Code == "123-456", "Typing a character that does not fit is still rejected");
        record.Code = "OLD-9";
        Require(mask.Text == "OLD-9" && record.Code == "OLD-9", "The next record does not show the previous record's text");
        window.Close();
    }

    private static async Task FirstErrorOpensItsTab()
    {
        var hidden = new Field { Bind = nameof(Record.Amount) };
        var view = new FocusErrorView();
        var page = view.Draft;
        page.SaveCommand = new Command();
        page.Edit = new Record();
        page.Children.Add(hidden);
        var tabs = view.Tabs;
        var window = Show(view);
        window.Activate();
        tabs.SelectedIndex = 1;
        await Settle();
        Part((NumberBox)hidden.Editor!, "PART_Input").Text = "abc";
        tabs.SelectedIndex = 0;
        await Settle();
        Require(!await page.TrySaveAsync() && page.HasErrors, "The number on the other tab is rejected");
        tabs.SelectedIndex = 0;
        await Settle();
        Require(page.FocusFirstError() && tabs.SelectedIndex == 1 && hidden.Editor!.IsKeyboardFocusWithin,
            "Focusing the first error selects its tab");
        tabs.SelectedIndex = 0;
        await Settle();
        view.ReviewDraft.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
        await Settle();
        Require(tabs.SelectedIndex == 1 && hidden.Editor!.IsKeyboardFocusWithin,
            "A button targeting a Controls Form uses the form's own editor errors");
        tabs.SelectedIndex = 0;
        hidden.Visibility = Visibility.Collapsed;
        await Settle();
        Require(!page.FocusFirstError() && tabs.SelectedIndex == 0, "An editor that stays hidden does not change the tab");
        hidden.Visibility = Visibility.Visible;
        view.Details.IsEnabled = false;
        await Settle();
        Require(!page.FocusFirstError() && tabs.SelectedIndex == 0, "A disabled tab is not selected");
        window.Close();
    }

    private static async Task FirstErrorButtonOpensItsTab()
    {
        var view = new FocusErrorView();
        var window = Show(view);
        try
        {
            window.Activate();
            view.Tabs.SelectedIndex = 1;
            await Settle();
            var binding = view.Amount.GetBindingExpression(TextBox.TextProperty)!;
            Validation.MarkInvalid(binding, new ValidationError(new ExceptionValidationRule(), binding));
            view.Tabs.SelectedIndex = 0;
            await Review();
            Require(view.Tabs.SelectedIndex == 1 && view.Amount.IsKeyboardFocused,
                "The generated button must select the inactive tab and focus the invalid input");

            view.Tabs.SelectedIndex = 0;
            view.Container.Visibility = Visibility.Collapsed;
            await Review();
            Require(view.Tabs.SelectedIndex == 0 && view.Review.IsKeyboardFocused,
                "A collapsed parent must not cause a tab change");
            view.Container.Visibility = Visibility.Visible;
            view.Details.IsEnabled = false;
            await Review();
            Require(view.Tabs.SelectedIndex == 0, "The button skips disabled tabs");
            view.Details.IsEnabled = true;
            Validation.ClearInvalid(binding);
            await Review();
            Require(view.Tabs.SelectedIndex == 0 && view.Review.IsKeyboardFocused,
                "A corrected input must not move selection or focus");

            // Both tab bodies are detached. Selecting the outer one must preserve
            // the application's two-way selection binding.
            view.Container.Child = null;
            var inner = new TabControl
            {
                Items = { new TabItem { Header = "Other" }, new TabItem { Header = "Amount", Content = view.Amount } },
                SelectedIndex = 0
            };
            view.Container.Child = inner;
            view.Tag = 0;
            view.Tabs.SetBinding(TabControl.SelectedIndexProperty, new Binding(nameof(FrameworkElement.Tag))
            {
                Source = view, Mode = BindingMode.TwoWay
            });
            Validation.MarkInvalid(binding, new ValidationError(new ExceptionValidationRule(), binding));
            await Review();
            Require(view.Tag is 1 && inner.SelectedIndex == 1 && view.Amount.IsKeyboardFocused,
                "Open nested tabs from the outside in and update the bound selection");
            view.Tag = 0;
            await Settle();
            Require(view.Tabs.SelectedIndex == 0, "The selection binding survives error navigation");
        }
        finally { window.Close(); }

        async Task Review()
        {
            await Settle();
            view.Review.Focus();
            view.Review.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
            await Settle();
        }
    }

    private static async Task FramesAreNotTabStops()
    {
        var before = new TextBox();
        var tags = new TagInput { Tags = new ObservableCollection<string> { "a" } };
        var path = new FilePathBox();
        var window = Show(new StackPanel { Children = { before, tags, path } });
        await Settle();
        window.Activate();
        before.Focus();
        var stops = new List<string>();
        for (int i = 0; i < 4; i++)
        {
            ((UIElement)Keyboard.FocusedElement).MoveFocus(new TraversalRequest(FocusNavigationDirection.Next));
            var element = (FrameworkElement)Keyboard.FocusedElement;
            stops.Add(element.Name.Length > 0 ? element.Name : element.GetType().Name);
        }
        Require(stops.SequenceEqual(["Button", "PART_Input", "PART_PathBox", "PART_BrowseButton"]) ||
                stops.SequenceEqual(["Button", "PART_Input", "PART_BrowseButton", "PART_PathBox"]),
            "Tab visits only the buttons and inputs: " + string.Join(", ", stops));
        window.Close();
    }

    private static TextBox Part(Control owner, string name)
    {
        owner.ApplyTemplate();
        return (TextBox)owner.Template.FindName(name, owner);
    }

    private static bool Press(UIElement target, Key key)
    {
        var args = new KeyEventArgs(Keyboard.PrimaryDevice, PresentationSource.FromVisual(target)!, 0, key) { RoutedEvent = Keyboard.PreviewKeyDownEvent };
        target.RaiseEvent(args);
        return args.Handled;
    }

    private static Window Show(object content)
    {
        var window = new Window { Content = content, Width = 420, Height = 360, ShowInTaskbar = false };
        window.Show();
        return window;
    }

    private static async Task Settle() => await Dispatcher.Yield(DispatcherPriority.ApplicationIdle);

    private static void Require(bool condition, string message)
    {
        if (!condition) throw new InvalidOperationException(message);
    }

    private sealed class Command : ICommand
    {
        public event EventHandler? CanExecuteChanged { add { } remove { } }
        public bool CanExecute(object? parameter) => true;
        public void Execute(object? parameter) { }
    }

    private sealed class Record : INotifyPropertyChanged
    {
        private decimal amount = 1;
        private string code = "";
        public event PropertyChangedEventHandler? PropertyChanged;
        public decimal Amount { get => amount; set => Set(ref amount, value); }
        public string Code { get => code; set => Set(ref code, value); }

        private void Set<T>(ref T field, T value, [CallerMemberName] string? name = null)
        {
            field = value;
            PropertyChanged?.Invoke(this, new(name));
        }
    }
}
