using System.ComponentModel;
using System.ComponentModel.DataAnnotations;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Data;
using System.Windows.Input;
using System.Windows.Threading;
using TypedXaml.Wpf.Controls;

namespace ControlsSmoke;

internal static class FormChecks
{
    internal static async Task Run()
    {
        var loan = new Loan();
        var borrower = new Field { Bind = nameof(Loan.Borrower) };
        var count = new Field { Bind = nameof(Loan.Quantity) };
        var section = new Section { Header = "Loan", Children = { borrower, count } };
        var actions = new FormActions();
        var save = new Save();
        var outer = new object();
        var form = new Form
        {
            DataContext = outer, Edit = loan, SaveCommand = save,
            Children = { new StackPanel { Children = { section } }, actions }
        };
        var window = new Window { Width = 420, Height = 310, Content = form, ShowInTaskbar = false };
        try
        {
            window.Show();
            await Settle();
            Check(form.DataContext == outer && borrower.DataContext == loan && !form.IsDirty,
                "Only the children receive the draft context");
            Check(((Button)actions.Children[0]).Command == form.SubmitCommand &&
                ((Button)actions.Children[1]).Command == form.DiscardCommand, "Form actions share commands");
            var text = (TextBox)borrower.Editor!;
            text.Text = "Grace";
            Check(loan.Borrower == "Grace" && form.IsDirty, "Automatic dirty tracking");
            text.Text = "Ada";
            await Settle();
            Check(!form.IsDirty, "Typing the original value restores clean state");

            text.Text = "";
            await Settle();
            Check(form.IsDirty && loan.Borrower == "Ada" && !await form.TrySaveAsync() && save.Count == 0,
                "Rejected input marks the form dirty and blocks submission");
            form.Cancel();
            await Settle();
            Check(!form.IsDirty && text.Text == "Ada" && !Validation.GetHasError(text), "Cancel also resets rejected input");

            var number = (NumberBox)count.Editor!;
            var input = (TextBox)number.Template.FindName("PART_Input", number);
            input.Focus();
            input.Text = "bad";
            text.Focus();
            await Settle();
            Check(form.IsDirty && form.HasErrors && input.Text == "bad" && !await form.TrySaveAsync() &&
                save.Count == 0 && loan.Quantity == 1, "Blurring an invalid number must not silently submit the old value");
            input.Text = "7";
            Check(loan.Quantity == 1 && form.IsDirty, "An uncommitted number is an edit");
            Check(await form.TrySaveAsync() && save.Count == 1 && loan.Quantity == 7 && form.IsDirty,
                "Submit commits pending input without implying persistence succeeded");
            form.AcceptChanges();
            Check(!form.IsDirty, "Successful saves can accept the current draft");
            input.Text = "9";
            loan.Borrower = "Ali";
            loan.Unrelated = 42;
            Check(form.TryDiscard() && loan.Borrower == "Ada" && loan.Quantity == 7 && input.Text == "7" &&
                loan.Unrelated == 42 && !form.IsDirty, "Discard restores only declared fields and their pending input");

            var replacement = new Loan { Borrower = "Sofia" };
            Binding.AddSourceUpdatedHandler(number, (_, _) => form.Edit = replacement);
            input.Text = "8";
            Check(!await form.TrySaveAsync() && save.Count == 1 && loan.Quantity == 8 && form.Edit == replacement,
                "Switching records during a pending input commit must not submit the replacement");
            await Settle();
            loan.Borrower = "Retired";
            Check(!form.IsDirty && borrower.Editor is TextBox { Text: "Sofia" }, "A new record retires the old draft");
            replacement.Borrower = "Jules";
            Check(form.IsDirty, "INotifyPropertyChanged updates the active draft");
            form.DiscardCommand.Execute(null);
            Check(replacement.Borrower == "Sofia" && !form.IsDirty, "Cancel restores the new baseline");

            replacement.Borrower = "Jules";
            form.AutoGenerate = true;
            await Settle();
            Check(form.TryDiscard() && replacement.Borrower == "Sofia" && !form.IsDirty,
                "A second field added mid-edit shares the original discard baseline");
            form.AutoGenerate = false;
            form.Children.Clear();
            form.AutoGenerate = true;
            await Settle();
            var grid = form.Children.OfType<PropertyGrid>().Single();
            Check(grid.Rows[0] is TextBlock && grid.Fields.Count() == 2,
                "Automatic fields include a category and respect Browsable");
            ((TextBox)grid.Fields.Single(f => f.Bind == "Borrower").Editor!).Text = "Lee";
            Check(form.IsDirty && replacement.Borrower == "Lee", "Generated fields participate in editing");
            form.Cancel();
            Check(!form.IsDirty && replacement.Borrower == "Sofia", "Generated fields participate in cancellation");
        }
        finally { window.Close(); }
    }

    private static async Task Settle() => await Dispatcher.Yield(DispatcherPriority.ApplicationIdle);

    private static void Check(bool condition, string message)
    {
        if (!condition) throw new InvalidOperationException("Form: " + message);
    }

    private sealed class Loan : INotifyPropertyChanged
    {
        private string borrower = "Ada";
        [Required]
        public string Borrower
        {
            get => borrower;
            set { borrower = value; PropertyChanged?.Invoke(this, new(nameof(Borrower))); }
        }
        public int Quantity { get; set; } = 1;
        [Browsable(false)] public int Unrelated { get; set; }
        public event PropertyChangedEventHandler? PropertyChanged;
    }

    private sealed class Save : ICommand
    {
        public int Count { get; private set; }
        public event EventHandler? CanExecuteChanged { add { } remove { } }
        public bool CanExecute(object? parameter) => true;
        public void Execute(object? parameter) => Count++;
    }
}
