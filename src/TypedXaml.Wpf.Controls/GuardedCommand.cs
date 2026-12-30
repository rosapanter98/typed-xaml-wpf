using System.Windows;
using System.Windows.Data;
using System.Windows.Input;
using System.Windows.Threading;

namespace TypedXaml.Wpf.Controls;

/// <summary>Run an application command only after its form approves leaving the draft.</summary>
public sealed partial class GuardedCommand : Freezable, ICommand
{
    [DependencyProperty(Changed = nameof(FormChanged))] public partial Form? Form { get; set; }
    [DependencyProperty(Changed = nameof(CommandChanged))] public partial ICommand? Command { get; set; }

    private int revision;
    private bool running;
    private bool checking;
    private object? context;
    private BindingExpression? pending;

    // As a Freezable this command inherits its host's binding context while
    // the form contents continue to edit their separate draft.
    protected override Freezable CreateInstanceCore() => new GuardedCommand();
    protected override bool FreezeCore(bool isChecking) => false;

    public event EventHandler? CanExecuteChanged;

    private void FormChanged(Form? previous, Form? current)
    {
        context = current?.DataContext;
        pending = null;
        Watch(previous?.SubmitCommand, current?.SubmitCommand);
    }

    private void CommandChanged(ICommand? previous, ICommand? current)
    {
        pending = null;
        Watch(previous, current);
    }

    private void Watch(ICommand? previous, ICommand? current)
    {
        revision++;
        if (previous != null && previous is not GuardedCommand)
            CanExecuteChangedEventManager.RemoveHandler(previous, Requery);
        if (current != null && current is not GuardedCommand)
            CanExecuteChangedEventManager.AddHandler(current, Requery);
        Requery(this, EventArgs.Empty);
    }

    private void Requery(object? sender, EventArgs args)
    {
        var previous = context;
        context = Form?.DataContext;
        if (pending != null &&
            (BindingOperations.GetBindingExpression(this, CommandProperty) != pending ||
             ReferenceEquals(pending.DataItem, context)))
            pending = null;
        if (previous != null && context != null && !ReferenceEquals(previous, context) &&
            BindingOperations.GetBindingExpression(this, CommandProperty) is
                { ParentBinding: { Source: null, RelativeSource: null, ElementName: null, Mode: not BindingMode.OneTime } } binding &&
            ReferenceEquals(binding.DataItem, previous) && Equals(previous, context))
        {
            // WPF can retain the previous implicit source when owners compare
            // equal. Let inheritance settle first, then reattach the original
            // binding only if it still points at the superseded workspace.
            pending = binding;
            revision++;
            Dispatcher.InvokeAsync(() =>
            {
                if (pending != binding) return;
                pending = null;
                if (BindingOperations.GetBindingExpression(this, CommandProperty) == binding &&
                    ReferenceEquals(binding.DataItem, previous) && !ReferenceEquals(previous, context))
                    BindingOperations.SetBinding(this, CommandProperty, binding.ParentBinding);
                Requery(this, EventArgs.Empty);
            }, DispatcherPriority.DataBind);
        }
        if (checking) { requery = true; return; }
        CanExecuteChanged?.Invoke(this, EventArgs.Empty);
    }

    private bool requery;

    public bool CanExecute(object? parameter)
    {
        if (running || checking || pending != null || Form is not { CanBeginLeave: true } form ||
            Command is not { } command || command is GuardedCommand) return false;
        var version = revision;
        checking = true;
        try { return command.CanExecute(parameter) && revision == version && form.CanBeginLeave; }
        finally
        {
            checking = false;
            if (requery)
            {
                requery = false;
                CanExecuteChanged?.Invoke(this, EventArgs.Empty);
            }
        }
    }

    // The optional Debug profiler reads these parameter-independent gates
    // without asking the application command to check a parameter again.
    internal string[] GetControlObservationsV1()
    {
        if (!CheckAccess()) return [];
        var codes = new List<string> { "guarded-command" };
        if (running || checking) codes.Add("guard-busy");
        if (pending != null) codes.Add("guard-pending");
        if (Form is not { } form) codes.Add("guard-no-form");
        else if (!form.CanBeginLeave)
        {
            codes.Add("guard-unavailable");
            if (form.IsSaving) codes.Add("form-saving");
            if (form.IsValidating) codes.Add("form-validating");
        }
        codes.Add(Command switch
        {
            null => "guard-no-command",
            GuardedCommand => "guard-recursive",
            _ => "command-unknown"
        });
        return codes.ToArray();
    }

    public async void Execute(object? parameter)
    {
        if (running || checking || pending != null || Form is not { CanBeginLeave: true } form ||
            Command is not { } command || command is GuardedCommand) return;
        var version = revision;
        var binding = BindingOperations.GetBindingExpression(this, CommandProperty);
        var owner = binding?.DataItem;
        bool Current() => revision == version && ReferenceEquals(Form, form) && ReferenceEquals(Command, command) &&
            ReferenceEquals(binding, BindingOperations.GetBindingExpression(this, CommandProperty)) &&
            ReferenceEquals(owner, binding?.DataItem);
        bool Eligible() => Current() && command.CanExecute(parameter) && Current();

        running = true;
        try { await form.TryLeaveAsync(default, Eligible, () => command.Execute(parameter)); }
        finally
        {
            running = false;
            Requery(this, EventArgs.Empty);
        }
    }
}
