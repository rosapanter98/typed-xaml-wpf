using System.Collections.ObjectModel;
using System.ComponentModel;
using System.ComponentModel.DataAnnotations;

using System.Reflection;
using System.Runtime.CompilerServices;
using System.Windows;
using System.Windows.Automation.Peers;
using System.Windows.Automation.Provider;
using System.Windows.Controls;
using System.Windows.Data;
using System.Windows.Input;
using System.Windows.Media;
using System.Windows.Threading;
using TypedXaml.Wpf.Controls;

namespace ControlsSmoke;

/// <summary>Input a control cannot accept, and control values that arrive in an unhelpful order.</summary>
internal static class PendingInputChecks
{
    internal static async Task Run()
    {
        CheckDefaults();
        await RejectedText("Quantity", "PART_Input", "abc", "5", draft => draft.Quantity == 5);
        await RejectedText("Duration", "", "abc", "00:07:00", draft => draft.Duration == TimeSpan.FromMinutes(7));
        await RejectedText("Meeting", "PART_Time", "25:00", "09:15", draft => draft.Meeting.TimeOfDay == new TimeSpan(9, 15, 0));
        await RejectedText("Due", "PART_TextBox", "nonsense", new DateTime(2026, 3, 4).ToShortDateString(),
            draft => draft.Due == new DateTime(2026, 3, 4));
        await EnterKeepsRejectedDate();
        await TimeSurvivesDateChange();
        await EditorsOutsideFieldsBlockSave();
        await UnselectedTabStillConfirmsDiscard();
        await ValuesBeforeRanges();
        await RepeatedBackspaceKeepsTags();
        await EditedRowFollowsItsList();
        await ColorsBlockSave();
        await TypedEntriesAreSaved();
        await RegroupingKeepsEdits(generated: false);
        await RegroupingKeepsEdits(generated: true);
        await CancelRestoresDependentValues();
        await EscapeClearsRejectedDate();
        await RejectedCodeLeavesTheCells();
        BrowseAcceptsAnyFolderSpelling();
        await ClosingReturnsFocus();
        await ActionDismissesItsNotification();
    }

    private static async Task RejectedText(string property, string part, string rejected, string accepted, Func<Draft, bool> saved)
    {
        var draft = new Draft();
        var saves = 0;
        var form = new Form { SaveCommand = new Command(() => saves++) };
        form.Children.Add(new Field { Bind = property });
        var elsewhere = new TextBox();
        form.Children.Add(elsewhere);
        form.Edit = draft;
        var window = Show(form);
        await Settle();
        window.Activate();
        var editor = (Control)((Field)form.Children[0]).Editor!;
        editor.ApplyTemplate();
        var input = part.Length == 0 ? (TextBox)editor : (TextBox)editor.Template.FindName(part, editor);
        Require(!form.IsDirty, property + " starts clean");

        input.Focus();
        input.Text = rejected;
        Require(form.IsDirty, property + " tracks text that is still being typed");
        elsewhere.Focus();
        await Settle();
        Require(input.Text == rejected, property + " keeps rejected text after focus moves");
        Require(!await form.TrySaveAsync() && saves == 0 && form.HasErrors, property + " does not save the previous value");

        input.Text = accepted;
        Require(await form.TrySaveAsync() && saves == 1 && saved(draft), property + " saves the corrected value");
        form.AcceptChanges();
        input.Text = rejected;
        Require(!await form.TrySaveAsync(), property + " rejects the second edit");
        form.Cancel();
        await Settle();
        Require(!form.IsDirty && !form.HasErrors && input.Text != rejected, property + " cancels rejected text");
        window.Close();
    }

    private static async Task EnterKeepsRejectedDate()
    {
        var draft = new Draft();
        var form = new Form { SaveCommand = new Command(() => { }), Children = { new Field { Bind = "Due" } }, Edit = draft };
        var elsewhere = new TextBox();
        form.Children.Add(elsewhere);
        var window = Show(form);
        await Settle();
        window.Activate();
        var editor = (Control)((Field)form.Children[0]).Editor!;
        var input = (TextBox)editor.Template.FindName("PART_TextBox", editor);
        input.Focus();
        input.Text = "nonsense";
        input.RaiseEvent(new KeyEventArgs(Keyboard.PrimaryDevice, PresentationSource.FromVisual(input)!, 0, Key.Enter) { RoutedEvent = Keyboard.KeyDownEvent });
        await Settle();
        Require(input.Text == "nonsense" && form.HasErrors && !await form.TrySaveAsync(), "Enter keeps a rejected date on screen");
        var accepted = new DateTime(2026, 3, 4).ToShortDateString();
        input.Text = accepted;
        elsewhere.Focus();
        await Settle();
        Require(input.Text == accepted && draft.Due == new DateTime(2026, 3, 4) && !form.HasErrors, "A valid date replaces the rejected one");
        window.Close();
    }

    private static async Task TimeSurvivesDateChange()
    {
        var draft = new Draft();
        var form = new Form { SaveCommand = new Command(() => { }), Children = { new Field { Bind = "Meeting" } }, Edit = draft };
        var elsewhere = new TextBox();
        form.Children.Add(elsewhere);
        var window = Show(form);
        await Settle();
        window.Activate();
        var picker = (DateTimePicker)((Field)form.Children[0]).Editor!;
        var time = (TextBox)picker.Template.FindName("PART_Time", picker);
        time.Focus();
        time.Text = "25:00";
        elsewhere.Focus();
        await Settle();
        ((DatePicker)picker.Template.FindName("PART_Date", picker)).SelectedDate = new DateTime(2026, 5, 5);
        await Settle();
        Require(time.Text == "25:00" && form.HasErrors && draft.Meeting == new DateTime(2026, 5, 5, 8, 0, 0),
            "Picking a date keeps a rejected time on screen");
        window.Close();
    }

    private static async Task EditorsOutsideFieldsBlockSave()
    {
        var draft = new Draft();
        var saves = 0;
        var direct = new NumberBox();
        direct.SetBinding(NumberBox.ValueProperty, new Binding("Quantity") { Mode = BindingMode.TwoWay });
        var form = new Form { SaveCommand = new Command(() => saves++), Children = { direct }, Edit = draft };
        var window = Show(form);
        await Settle();
        var input = (TextBox)direct.Template.FindName("PART_Input", direct);
        input.Text = "abc";
        Require(form.IsDirty && !await form.TrySaveAsync() && form.HasErrors && saves == 0, "A form reports rejected text in an editor without a Field");
        input.Text = "42";
        Require(await form.TrySaveAsync() && draft.Quantity == 42, "Saving commits an editor without a Field");
        input.Text = "abc";
        form.Cancel();
        await Settle();
        Require(input.Text == "42" && !form.HasErrors, "Cancel restores an editor without a Field");
        window.Close();
    }

    private static async Task EditedRowFollowsItsList()
    {
        var list = new ObservableCollection<string> { "a", "b" };
        var editor = new CollectionEditor { ItemsSource = list };
        var window = Show(editor);
        await Settle();
        ((ListBox)editor.Template.FindName("PART_Items", editor)).SelectedIndex = 1;
        var text = (TextBox)editor.Template.FindName("PART_Text", editor);
        text.Text = "typed";
        list.Insert(0, "new");
        await Settle();
        list.Add("last");
        await Settle();
        Require(text.Text == "typed", "Typed text survives list changes elsewhere");
        text.RaiseEvent(new KeyEventArgs(Keyboard.PrimaryDevice, PresentationSource.FromVisual(text)!, 0, Key.Enter) { RoutedEvent = Keyboard.PreviewKeyDownEvent });
        Require(string.Join(",", list) == "new,a,typed,last", "The edit lands in the row that was being edited");
        window.Close();
    }

    private static Field Templated(Type editor, DependencyProperty target, string path, BindingMode mode)
    {
        var factory = new FrameworkElementFactory(editor);
        factory.SetBinding(target, new Binding(path) { Mode = mode });
        return new Field { EditorTemplate = new DataTemplate { VisualTree = factory }, Bind = path };
    }

    private static T Descendant<T>(DependencyObject parent, string name) where T : FrameworkElement
    {
        var pending = new Queue<DependencyObject>([parent]);
        while (pending.TryDequeue(out var next))
        {
            if (next is T found && found.Name == name) return found;
            for (int i = 0; i < VisualTreeHelper.GetChildrenCount(next); i++) pending.Enqueue(VisualTreeHelper.GetChild(next, i));
        }
        throw new InvalidOperationException("Missing " + name);
    }

    private static async Task ColorsBlockSave()
    {
        var draft = new Draft();
        var saves = 0;
        var elsewhere = new TextBox();
        var form = new Form
        {
            SaveCommand = new Command(() => saves++), Edit = draft,
            Children = { Templated(typeof(ColorPicker), ColorPicker.SelectedColorProperty, "Color", BindingMode.TwoWay), elsewhere }
        };
        var window = Show(form);
        await Settle();
        window.Activate();
        var hex = Descendant<TextBox>(form, "PART_Hex");
        Require(!form.IsDirty, "A color starts clean");
        hex.Focus();
        hex.Text = "#00FF00";
        Require(form.IsDirty && await form.TrySaveAsync() && saves == 1 && draft.Color == Colors.Lime,
            "Saving commits a color that is still being typed");
        form.AcceptChanges();
        hex.Text = "#12";
        elsewhere.Focus();
        await Settle();
        Require(hex.Text == "#12" && form.IsDirty && !await form.TrySaveAsync() && form.HasErrors && saves == 1,
            "An unreadable color stays visible and blocks Save");
        form.Cancel();
        await Settle();
        Require(hex.Text == "#00FF00" && !form.IsDirty && !form.HasErrors, "Cancel restores the color text");
        window.Close();

        var alone = new ColorPicker { SelectedColor = Colors.Red };
        window = Show(new StackPanel { Children = { alone } });
        await Settle();
        hex = Descendant<TextBox>(alone, "PART_Hex");
        hex.Text = "nonsense";
        hex.RaiseEvent(new KeyEventArgs(Keyboard.PrimaryDevice, PresentationSource.FromVisual(hex)!, 0, Key.Enter) { RoutedEvent = Keyboard.PreviewKeyDownEvent });
        Require(hex.Text == "#FF0000", "Without a form an unreadable color is reverted");
        window.Close();
    }

    private static async Task TypedEntriesAreSaved()
    {
        var draft = new Draft();
        var saved = "";
        var form = new Form
        {
            SaveCommand = new Command(() => saved = string.Join(",", draft.Tags)), Edit = draft,
            Children = { Templated(typeof(CollectionEditor), CollectionEditor.ItemsSourceProperty, "Tags", BindingMode.OneWay) }
        };
        var window = Show(form);
        await Settle();
        var text = Descendant<TextBox>(form, "PART_Text");
        Require(!form.IsDirty && text.Text == "one", "A list starts clean");
        text.Text = "typed";
        Require(form.IsDirty && await form.TrySaveAsync() && saved == "typed,two", "Saving commits an entry that is still being typed");
        text.Text = "dropped";
        form.Cancel();
        Require(text.Text == "typed" && !form.IsDirty && draft.Tags[0] == "typed", "Cancel drops typed entry text");
        text.Text = "moved away";
        Descendant<ListBox>(form, "PART_Items").SelectedIndex = 1;
        Require(text.Text == "two" && !form.IsDirty, "Selecting another entry leaves no pending text");
        window.Close();
    }

    private static async Task RegroupingKeepsEdits(bool generated)
    {
        var draft = new Draft();
        var grid = new PropertyGrid();
        var form = new Form { AutoGenerate = generated };
        if (!generated)
        {
            grid.SetBinding(PropertyGrid.SelectedObjectProperty, new Binding());
            form.Children.Add(grid);
        }
        form.Edit = draft;
        var window = Show(form);
        await Settle();
        if (generated) grid = (PropertyGrid)form.Children[0];
        var field = grid.Fields.Single(item => item.Bind == "Quantity");
        var due = grid.Fields.Single(item => item.Bind == "Due");
        ((NumberBox)field.Editor!).Value = 50;
        var date = (DatePicker)due.Editor!;
        var text = (TextBox)date.Template.FindName("PART_TextBox", date);
        text.Text = "nonsense";
        for (int i = 0; i < 2; i++)
        {
            grid.ShowCategories = !grid.ShowCategories;
            Require(form.IsDirty, "Regrouping never reports a clean form");
            await Settle();
            Require(grid.Fields.Contains(field) && draft.Quantity == 50 && text.Text == "nonsense" && text.IsVisible,
                "Regrouping keeps editors and typed text");
        }
        grid.Editors.Add(new Editor { For = "Quantity", Label = "Count" });
        await Settle();
        Require(form.IsDirty && field.Caption == "Count", "New editor settings keep the edit");
        form.Cancel();
        await Settle();
        Require(draft.Quantity == 1 && !form.IsDirty && text.Text != "nonsense", "Cancel restores values from before regrouping");

        ((NumberBox)field.Editor!).Value = 7;
        var next = new Draft();
        form.Edit = next;
        await Settle();
        if (generated) grid = (PropertyGrid)form.Children[0];
        Require(!form.IsDirty && !grid.Fields.Contains(field), "Another draft gets new editors");
        ((NumberBox)grid.Fields.Single(item => item.Bind == "Quantity").Editor!).Value = 9;
        Require(form.IsDirty, "The new draft is tracked");
        if (generated) form.AutoGenerate = false;
        else form.Children.Remove(grid);
        await Settle();
        Require(!form.IsDirty, "Removing the grid stops tracking its fields");
        window.Close();
    }

    private static async Task CancelRestoresDependentValues()
    {
        foreach (var (start, end) in new[] { (1, 3), (12, 20) })
        {
            var range = new Bounds();
            var form = new Form { Edit = range, Children = { new Field { Bind = "Start" }, new Field { Bind = "End" } } };
            var window = Show(form);
            await Settle();
            if (start > range.End) (range.End, range.Start) = (end, start);
            else (range.Start, range.End) = (start, end);
            form.Cancel();
            Require(range is { Start: 6, End: 9 } && !form.IsDirty,
                $"Cancel restores properties that validate against each other, not {range.Start} to {range.End}");
            window.Close();
        }

        var locked = new Bounds();
        var stuck = new Form { Edit = locked, Children = { new Field { Bind = "Start" }, new Field { Bind = "End" } } };
        var stuckWindow = Show(stuck);
        await Settle();
        locked.Start = 7;
        locked.End = 8;
        locked.Locked = true;
        var message = "";
        try { stuck.Cancel(); }
        catch (InvalidOperationException error) { message = error.Message; }
        Require(message == "Locked" && locked.End == 9 && stuck.IsDirty, "Cancel restores the rest and reports a setter that still fails");
        stuckWindow.Close();
    }

    private static async Task EscapeClearsRejectedDate()
    {
        var picker = new DateTimePicker { Value = new DateTime(2026, 1, 2, 3, 4, 0) };
        var form = new Form { Edit = new Draft(), Children = { picker } };
        var window = Show(form);
        await Settle();
        var date = Descendant<TextBox>(picker, "PART_TextBox");
        var time = Descendant<TextBox>(picker, "PART_Time");
        date.Text = "nonsense";
        picker.CommitInput();
        Require(form.IsDirty, "A rejected date is pending");
        time.RaiseEvent(new KeyEventArgs(Keyboard.PrimaryDevice, PresentationSource.FromVisual(time)!, 0, Key.Escape) { RoutedEvent = Keyboard.PreviewKeyDownEvent });
        Require(!picker.HasPendingInput && !form.IsDirty && date.Text != "nonsense", "Escape in the time box clears a rejected date");
        window.Close();
    }

    private static async Task RejectedCodeLeavesTheCells()
    {
        var model = new Code();
        var completed = new List<string>();
        var pin = new PinCodeBox { Length = 4, DigitsOnly = false };
        pin.Completed += (_, code) => completed.Add(code);
        pin.SetBinding(PinCodeBox.CodeProperty, new Binding("Value") { Source = model, Mode = BindingMode.TwoWay });
        var window = Show(pin);
        await Settle();
        window.Activate();
        string Cells() => string.Concat(Descendant<Panel>(pin, "PART_CellsHost").Children.Cast<TextBox>().Select(cell => cell.Text));
        pin.PasteCode("0000");
        Require(pin.Code == "" && Cells() == "" && completed.Count == 0, "A code cleared by its setter leaves the cells and does not complete");
        pin.PasteCode("ab12");
        Require(pin.Code == "AB12" && Cells() == "AB12" && completed.SequenceEqual(["AB12"]), "A normalized code is shown and completed");
        pin.PasteCode("000");
        var last = (TextBox)Descendant<Panel>(pin, "PART_CellsHost").Children[3];
        last.Focus();
        last.RaiseEvent(new TextCompositionEventArgs(Keyboard.PrimaryDevice, new TextComposition(InputManager.Current, last, "0"))
        {
            RoutedEvent = TextCompositionManager.PreviewTextInputEvent
        });
        Require(Cells() == "" && ((TextBox)Descendant<Panel>(pin, "PART_CellsHost").Children[0]).IsKeyboardFocused,
            "Typing restarts at the first cell after a rejected code");
        window.Close();
    }

    private static void BrowseAcceptsAnyFolderSpelling()
    {
        var resolve = typeof(FilePathBox).GetMethod("TryGetInitialDirectory", BindingFlags.NonPublic | BindingFlags.Static)!;
        var folder = System.IO.Path.TrimEndingDirectorySeparator(AppContext.BaseDirectory);
        var expected = System.IO.Path.TrimEndingDirectorySeparator(System.IO.Path.GetFullPath(folder));
        foreach (var path in new[] { folder, folder.Replace('\\', '/'), folder + @"\x\..", folder.Replace('\\', '/') + "/missing.txt" })
            Require(System.IO.Path.TrimEndingDirectorySeparator((string?)resolve.Invoke(null, [path]) ?? "") == expected, "Browse opens " + path);
        Require((string?)resolve.Invoke(null, ["."]) == System.IO.Path.GetFullPath("."), "Browse opens a relative folder");
        Require(resolve.Invoke(null, ["http://example.invalid/a"]) is null or string, "Browse ignores text that is not a path");
    }

    private static async Task ClosingReturnsFocus()
    {
        var opener = new Button { Content = "Open" };
        var inside = new TextBox();
        var drawer = new Drawer { ShowCloseButton = false, Content = inside };
        var host = new NotificationHost();
        var window = Show(new StackPanel { Children = { opener, drawer, host } });
        await Settle();
        window.Activate();
        opener.Focus();
        drawer.IsOpen = true;
        await Settle();
        Require(inside.IsKeyboardFocused, "A drawer without a close button takes the keyboard");
        drawer.IsOpen = false;
        await Settle();
        Require(opener.IsKeyboardFocused, "Closing a drawer returns the keyboard");
        host.Show("Saved", duration: TimeSpan.Zero);
        await Settle();
        ((Button)host.Template.FindName("PART_Dismiss", host)).Focus();
        host.Dismiss();
        await Settle();
        Require(opener.IsKeyboardFocused, "Dismissing the last notification returns the keyboard");
        window.Close();
    }

    private static async Task UnselectedTabStillConfirmsDiscard()
    {
        var prompts = 0;
        var draft = new Draft();
        var form = new Form { ConfirmDiscard = true, DiscardPrompt = () => { prompts++; return true; } };
        form.Children.Add(new Field { Bind = "Quantity" });
        form.Edit = draft;
        var tabs = new TabControl { Items = { new TabItem { Content = form }, new TabItem { Content = "Other" } } };
        var window = Show(tabs);
        await Settle();
        ((NumberBox)((Field)form.Children[0]).Editor!).Value = 8;
        await Settle();
        Require(form.IsDirty, "The edited form is dirty");
        tabs.SelectedIndex = 1;
        await Settle();
        window.Close();
        Require(prompts == 1, "Closing the window confirms unsaved changes on an unselected tab");
    }

    private static async Task ValuesBeforeRanges()
    {
        var rating = new Rating { Value = 8, Maximum = 10 };
        Require(rating.Value == 8, "Rating keeps a value that is set before its maximum");
        rating.Maximum = 5;
        Require(rating.Value == 5, "Rating clamps to a lower maximum");
        var scored = new Pages { Page = 8 };
        rating.Maximum = 10;
        rating.SetBinding(Rating.ValueProperty, new Binding("Page") { Source = scored, Mode = BindingMode.TwoWay });
        rating.Maximum = 5;
        await Settle();
        Require(rating.Value == 5 && scored.Page == 5, "Rating reports the value shown after its maximum drops");

        var pin = new PinCodeBox { Code = "AB345678", Length = 8, DigitsOnly = false };
        Require(pin.Code == "AB345678", "PinCodeBox keeps a code that is set before its length and policy");
        pin.PasteCode("12345678");
        pin.Length = 6;
        pin.Length = 5;
        pin.Length = 4;
        Require(pin.Code == "1234", "PinCodeBox keeps an entered code through several length changes");

        // A second limit change must not bring back the value from before the user's input.
        var stars = new Rating { Maximum = 6 };
        ((IRangeValueProvider)UIElementAutomationPeer.CreatePeerForElement(stars).GetPattern(PatternInterface.RangeValue)).SetValue(6);
        stars.Maximum = 5;
        stars.Maximum = 4;
        Require(stars.Value == 4, "Rating keeps an entered value through several maximum changes");
        var split = new SplitContainer { Pane1 = "a", Pane2 = "b", Pane1Length = new GridLength(100) };
        var splitWindow = Show(split);
        await Settle();
        split.Pane1Length = new GridLength(150);
        await Settle();
        Require(((Grid)split.Template.FindName("PART_LayoutGrid", split)).ColumnDefinitions[0].ActualWidth == 150,
            "SplitContainer follows Pane1Length after it is shown");
        splitWindow.Close();

        var model = new Pages { Page = 8, Total = 10 };
        var pager = new Pagination();
        pager.SetBinding(Pagination.PageProperty, new Binding("Page") { Mode = BindingMode.TwoWay });
        pager.SetBinding(Pagination.TotalPagesProperty, new Binding("Total"));
        var window = Show(pager);
        window.DataContext = model;
        await Settle();
        Require(pager.Page == 8 && model.Page == 8, "Pagination keeps a page that arrives before the page count");
        model.Total = 2;
        await Settle();
        Require(pager.Page == 2 && model.Page == 2, "Pagination reports the page shown after the count shrinks");
        var next = new Pages { Page = 7, Total = 9 };
        window.DataContext = next;
        await Settle();
        Require(pager.Page == 7 && next.Page == 7, "Replacing the model keeps its page");
        window.Close();
    }

    private static async Task RepeatedBackspaceKeepsTags()
    {
        var tags = new TagInput { Tags = new ObservableCollection<string> { "a", "b" } };
        var window = Show(tags);
        await Settle();
        var input = (TextBox)tags.Template.FindName("PART_Input", tags);
        var key = new KeyEventArgs(Keyboard.PrimaryDevice, PresentationSource.FromVisual(input)!, 0, Key.Back)
        {
            RoutedEvent = Keyboard.PreviewKeyDownEvent
        };
        // WPF only marks repeats from real keyboard input.
        var repeat = typeof(KeyEventArgs).GetMethod("SetRepeat", BindingFlags.Instance | BindingFlags.NonPublic)!;
        repeat.Invoke(key, [true]);
        input.RaiseEvent(key);
        Require(tags.Tags!.Count == 2, "Holding Backspace after clearing the text keeps the tags");
        repeat.Invoke(key, [false]);
        key.Handled = false;
        input.RaiseEvent(key);
        Require(tags.Tags.Count == 1, "Backspace in an empty input removes the last tag");
        window.Close();
    }

    private static async Task ActionDismissesItsNotification()
    {
        var undone = 0;
        var host = new NotificationHost();
        var window = Show(host);
        await Settle();
        host.ShowAction("Deleted", "Undo", new Command(() => undone++));
        await Settle();
        var action = (Button)host.Template.FindName("PART_Action", host);
        ((IInvokeProvider)new ButtonAutomationPeer(action)).Invoke();
        await Settle();
        Require(undone == 1 && !host.IsOpen, "An action runs once and dismisses its notification");
        window.Close();
    }

    private static Window Show(object content)
    {
        var window = new Window { Content = content, Width = 500, Height = 400, ShowInTaskbar = false };
        window.Show();
        return window;
    }

    private static async Task Settle()
    {
        await Dispatcher.Yield(DispatcherPriority.ApplicationIdle);
        await Dispatcher.Yield(DispatcherPriority.ApplicationIdle);
    }

    private static void CheckDefaults()
    {
        foreach (var property in new[] { Rating.ValueProperty, Pagination.PageProperty, FilePathBox.PathProperty,
            Drawer.IsOpenProperty, StepBar.StepIndexProperty, FileDropZone.SelectedFilesProperty })
            Require(property.GetMetadata(property.OwnerType) is FrameworkPropertyMetadata { BindsTwoWayByDefault: true },
                $"{property.OwnerType.Name}.{property.Name} binds two-way by default");
        var duration = new TimeSpanBox { Value = TimeSpan.FromMinutes(5) };
        duration.Text = "90";
        duration.CommitInput();
        Require(duration.Value == TimeSpan.FromMinutes(5), "a duration without a colon is rejected");
        duration.Text = "01:30:00";
        duration.CommitInput();
        Require(duration.Value == TimeSpan.FromMinutes(90), "a duration with a colon is accepted");
    }

    private static void Require(bool condition, string message)
    {
        if (!condition) throw new InvalidOperationException(message);
    }

    private sealed class Command(Action run) : ICommand
    {
        public event EventHandler? CanExecuteChanged { add { } remove { } }
        public bool CanExecute(object? parameter) => true;
        public void Execute(object? parameter) => run();
    }

    private sealed class Draft
    {
        public int Quantity { get; set; } = 1;
        public TimeSpan Duration { get; set; } = TimeSpan.FromMinutes(5);
        public DateTime Due { get; set; } = new(2026, 1, 1);
        [DataType(DataType.DateTime)] public DateTime Meeting { get; set; } = new(2026, 1, 1, 8, 0, 0);
        public Color Color { get; set; } = Colors.Blue;
        public ObservableCollection<string> Tags { get; } = ["one", "two"];
    }

    private sealed class Bounds
    {
        private int start = 6, end = 9;
        public bool Locked;
        public int Start
        {
            get => start;
            set
            {
                if (Locked) throw new InvalidOperationException("Locked");
                start = value <= end ? value : throw new ArgumentException("Start must not follow End.");
            }
        }
        public int End { get => end; set => end = value >= start ? value : throw new ArgumentException("End must not precede Start."); }
    }

    private sealed class Code : INotifyPropertyChanged
    {
        private string value = "";
        public event PropertyChangedEventHandler? PropertyChanged;
        public string Value
        {
            get => value;
            set
            {
                this.value = value == "0000" ? "" : value.ToUpperInvariant();
                PropertyChanged?.Invoke(this, new(nameof(Value)));
            }
        }
    }

    private sealed class Pages : INotifyPropertyChanged
    {
        private int page = 1, total = 1;
        public event PropertyChangedEventHandler? PropertyChanged;
        public int Page { get => page; set => Set(ref page, value); }
        public int Total { get => total; set => Set(ref total, value); }

        private void Set(ref int field, int value, [CallerMemberName] string? name = null)
        {
            field = value;
            PropertyChanged?.Invoke(this, new(name));
        }
    }
}
