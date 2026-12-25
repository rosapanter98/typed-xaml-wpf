using System.Collections;
using System.ComponentModel;
using System.ComponentModel.DataAnnotations;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;
using System.Windows.Threading;
using TypedXaml.Wpf.Controls;

namespace ControlsSmoke;

internal static class FormValidationChecks
{
    internal static async Task Run()
    {
        var loan = new Loan();
        var field = new Field { Bind = nameof(Loan.Borrower) };
        var summary = new ValidationSummary();
        var form = new Form { Edit = loan, Children = { field, summary } };
        var owner = new Window { Width = 400, Height = 260, Content = form, ShowInTaskbar = false };
        try
        {
            owner.Show();
            owner.Activate();
            await Settle();
            var input = (TextBox)field.Editor!;
            input.Text = "";
            await Settle();
            Check(!await form.ValidateAsync() && loan.Borrower == "Ada" && form.Errors.Count == 1 &&
                form.Errors[0].MemberName == nameof(Loan.Borrower), "A rejected edit must prevent save");
            Check(summary.Items.Count == 1, "Summary includes the data annotation error");
            var action = FindButton(summary);
            Check(action != null && action.Focus(), "Field errors must be keyboard accessible");
            action!.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
            Check(input.IsKeyboardFocused, "Summary action returns focus to the field");

            input.Text = "Grace";
            await Settle();
            Check(!form.HasErrors && summary.Items.Count == 0, "Valid input clears errors");
            var binding = input.GetBindingExpression(TextBox.TextProperty)!;
            Validation.MarkInvalid(binding, new ValidationError(new ExceptionValidationRule(), binding));
            Check(!await form.ValidateAsync() && form.Errors.Single() is { MemberName: nameof(Loan.Borrower), Message.Length: > 0 },
                "Editor errors without a message still block submission and identify the field");
            Validation.ClearInvalid(binding);

            await Task.Run(() => loan.SetError(null, "Record was closed"));
            await Settle();
            Check(form.Errors.Single() == new FormError("Record was closed") && !await form.ValidateAsync(),
                "Errors from a background thread apply to the entire model");
            loan.SetError(null, null);
            loan.SetError(nameof(Loan.Borrower), "Borrower is unavailable");
            await Settle();
            Check(form.Errors.Count == 1 && form.FocusFirstError(), "INotifyDataErrorInfo routes to its field");
            loan.SetError(nameof(Loan.Borrower), null);
            await Settle();

            var slow = new TaskCompletionSource<IEnumerable<FormError>>();
            CancellationToken oldToken = default;
            form.Validator = (_, token) => { oldToken = token; return slow.Task; };
            var pending = form.ValidateAsync();
            Check(form.IsValidating, "Pending validator is visible");
            input.Text = "Casey";
            await Settle();
            Check(oldToken.IsCancellationRequested && !form.IsValidating && !await pending.WaitAsync(TimeSpan.FromSeconds(2)),
                "A superseded check must not commit");
            slow.SetResult([new FormError("Stale result")]);
            await Settle();
            Check(!form.HasErrors, "Late results ignored");

            form.Validator = async (item, token) =>
            {
                await Task.Yield();
                return [new FormError("Borrower is blocked", nameof(Loan.Borrower))];
            };
            Check(!await form.ValidateAsync() && form.HasErrors && !form.IsValidating &&
                form.Errors.Single().Message == "Borrower is blocked", "Async validation errors block the save");
            form.Cancel();
            await Settle();
            Check(!form.HasErrors && summary.Items.Count == 0, "Cancel clears validation from the abandoned edit");

            form.Validator = (_, _) => throw new InvalidOperationException("Directory unavailable");
            Check(!await form.ValidateAsync() && !form.IsValidating &&
                form.Errors.Single().Message == "Directory unavailable", "Failed lookup is reported and can be retried");
            form.Validator = (_, _) => Task.FromResult<IEnumerable<FormError>>([]);
            Check(await form.ValidateAsync() && !form.HasErrors, "Retry succeeds");
            form.Validator = (_, _) => Task.FromResult<IEnumerable<FormError>>(null!);
            Check(await form.ValidateAsync() && !form.HasErrors, "Null validator result is treated as no errors");

            using var cancellation = new CancellationTokenSource();
            form.Validator = async (_, token) =>
            {
                await Task.Delay(Timeout.Infinite, token);
                return [];
            };
            var canceled = form.ValidateAsync(cancellation.Token);
            cancellation.Cancel();
            try { await canceled.WaitAsync(TimeSpan.FromSeconds(2)); }
            catch (OperationCanceledException) when (canceled.IsCanceled) { }
            Check(canceled.IsCanceled && !form.IsValidating && !form.HasErrors, "Caller cancellation releases the form");

            var late = new TaskCompletionSource<IEnumerable<FormError>>();
            form.Validator = (_, _) => late.Task;
            var retired = form.ValidateAsync();
            form.Edit = new Loan();
            loan.SetError(null, "Retired model");
            late.SetResult([new FormError("Old record")]);
            await Settle();
            Check(!await retired && !form.IsValidating && !form.HasErrors, "Old model and validator are detached");

            form.Validator = null;
            field.EditorTemplate = (DataTemplate)System.Windows.Markup.XamlReader.Parse("""
                <DataTemplate xmlns="http://schemas.microsoft.com/winfx/2006/xaml/presentation">
                    <Border><TextBox Text="{Binding Borrower, NotifyOnValidationError=True, UpdateSourceTrigger=PropertyChanged}"/></Border>
                </DataTemplate>
                """);
            await Settle();
            var custom = FindInput(field.Editor!);
            var expression = custom.GetBindingExpression(TextBox.TextProperty)!;
            Validation.MarkInvalid(expression, new ValidationError(new ExceptionValidationRule(), expression, "Unavailable", null));
            await Settle();
            Check(summary.Items.Count == 1 && form.Errors.Single() == new FormError("Unavailable", "Borrower") &&
                !await form.ValidateAsync(), "Nested template errors must reach the summary and block save");
            Validation.ClearInvalid(expression);
            await Settle();
            Check(!form.HasErrors && await form.ValidateAsync(), "Corrected template input must allow saving");
            Validation.MarkInvalid(expression, new ValidationError(new ExceptionValidationRule(), expression));
            field.EditorTemplate = null;
            await Settle();
            Check(!form.HasErrors, "Replacing a template must retire its errors");

            field.Bind = nameof(Loan.Quantity);
            field.EditorTemplate = (DataTemplate)System.Windows.Markup.XamlReader.Parse("""
                <DataTemplate xmlns="http://schemas.microsoft.com/winfx/2006/xaml/presentation">
                    <Grid><TextBox Text="{Binding Quantity, NotifyOnValidationError=True, UpdateSourceTrigger=PropertyChanged}"/></Grid>
                </DataTemplate>
                """);
            await Settle();
            var quantity = FindInput(field.Editor!);
            var pendingEdit = new TaskCompletionSource<IEnumerable<FormError>>();
            CancellationToken token = default;
            form.Validator = (_, current) => { token = current; return pendingEdit.Task; };
            var checking = form.ValidateAsync();
            quantity.Text = "invalid";
            await Settle();
            Check(token.IsCancellationRequested && !form.IsValidating, "Rejecting nested input must cancel the previous validation");
            pendingEdit.SetResult([new FormError("Stale quantity")]);
            Check(!await checking && !form.Errors.Any(error => error.Message == "Stale quantity"),
                "A retired check cannot add errors for the previous value");
            form.Validator = null;
            await Settle();
            Check(form.IsDirty && form.HasErrors && !await form.ValidateAsync(), "Rejected numeric input must protect the draft");
            form.Cancel();
            await Settle();
            Check(!form.IsDirty && !form.HasErrors && quantity.Text == "3", "Discard must reset nested binding errors");

            static TextBox FindInput(DependencyObject node)
            {
                while (node is not TextBox) node = VisualTreeHelper.GetChild(node, 0);
                return (TextBox)node;
            }
        }
        finally { owner.Close(); }
    }

    private static async Task Settle() => await Dispatcher.Yield(DispatcherPriority.ApplicationIdle);

    private static Button? FindButton(DependencyObject parent)
    {
        if (parent is Button button) return button;
        for (int i = 0; i < VisualTreeHelper.GetChildrenCount(parent); i++)
            if (FindButton(VisualTreeHelper.GetChild(parent, i)) is { } child) return child;
        return null;
    }

    private static void Check(bool condition, string message)
    {
        if (!condition) throw new InvalidOperationException("Form validation: " + message);
    }

    private sealed class Loan : INotifyDataErrorInfo, INotifyPropertyChanged
    {
        public int Quantity { get; set; } = 3;
        private string borrower = "Ada";
        private string? message, member;
        [Required]
        public string Borrower
        {
            get => borrower;
            set { borrower = value; PropertyChanged?.Invoke(this, new(nameof(Borrower))); }
        }

        public bool HasErrors => message != null;
        public event EventHandler<DataErrorsChangedEventArgs>? ErrorsChanged;
        public event PropertyChangedEventHandler? PropertyChanged;

        public IEnumerable GetErrors(string? propertyName) =>
            member == propertyName && message != null ? new[] { message } : Array.Empty<string>();

        public void SetError(string? propertyName, string? value)
        {
            member = propertyName;
            message = value;
            ErrorsChanged?.Invoke(this, new(propertyName));
        }
    }
}
