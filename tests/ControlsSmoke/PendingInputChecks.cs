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
        await UnselectedTabStillConfirmsDiscard();
        await ValuesBeforeRanges();
        await RepeatedBackspaceKeepsTags();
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
