using System.Collections.ObjectModel;
using System.ComponentModel;
using System.Windows;
using System.Windows.Automation;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using System.Windows.Data;
using System.Windows.Input;
using System.Windows.Media;
using System.Windows.Threading;

namespace TypedXaml.Wpf.Controls;

/// <summary>MemberName is the Field.Bind path. Omit it for an error affecting the entire form.</summary>
public sealed record FormError(string Message, string? MemberName = null)
{
    /// <summary>Optional short label for the summary link. The field and screen readers retain the full message.</summary>
    public string LinkText
    {
        get => string.IsNullOrWhiteSpace(linkText) ? Message : linkText;
        init => linkText = value;
    }
    private readonly string? linkText;
}

public sealed partial class Form
{
    [DependencyProperty] public partial bool HasErrors { get; private set; }
    [DependencyProperty] public partial bool IsValidating { get; private set; }
    [DependencyProperty]
    public partial Func<object, CancellationToken, Task<IEnumerable<FormError>>>? Validator { get; set; }

    public ReadOnlyObservableCollection<FormError> Errors { get; private set; } = null!;

    private readonly ObservableCollection<FormError> errors = [];
    // MemberName alone cannot distinguish two editors for the same property.
    private readonly List<(Field? Field, FrameworkElement? Editor)> errorTargets = [];
    private FormError[] validatorErrors = [];
    private readonly List<Field> rejected = [];
    private CancellationTokenSource? validation;
    private bool refreshQueued;

    private void InitializeValidation()
    {
        Errors = new(errors);
        Validation.AddErrorHandler(this, (_, _) => QueueErrorRefresh());
        Loaded += (_, _) => RefreshErrors();
        Unloaded += (_, _) => CancelValidation();
    }

    private void ResetValidation(object? previous, object? current)
    {
        if (previous is INotifyDataErrorInfo oldModel)
            ErrorsChangedEventManager.RemoveHandler(oldModel, ErrorsChanged);
        if (current is INotifyDataErrorInfo model)
            ErrorsChangedEventManager.AddHandler(model, ErrorsChanged);
        InvalidateValidation();
    }

    partial void OnIsValidatingChanged(bool value) => RefreshActions();

    partial void OnValidatorChanged(Func<object, CancellationToken, Task<IEnumerable<FormError>>>? value)
        => InvalidateValidation();

    private void ErrorsChanged(object? sender, DataErrorsChangedEventArgs args)
    {
        if (Dispatcher.CheckAccess()) QueueErrorRefresh();
        else Dispatcher.InvokeAsync(QueueErrorRefresh, DispatcherPriority.DataBind);
    }

    internal void QueueErrorRefresh()
    {
        // Errors can be removed and added in one transfer. Read the settled editor bindings.
        if (refreshQueued) return;
        refreshQueued = true;
        Dispatcher.InvokeAsync(() =>
        {
            refreshQueued = false;
            RefreshErrors();
            if (invalid.Count != 0 || untracked.Count != 0) RefreshDirty();
        }, DispatcherPriority.DataBind);
    }

    internal void RecheckInput(Field field)
    {
        // A binding can withdraw rejected input on a target refresh without
        // ever committing a value or raising SourceUpdated.
        if (fields.GetValueOrDefault(field) is not { } snapshot || !dirty.Contains(snapshot)) return;
        invalid.Add(snapshot);
        QueueErrorRefresh();
    }

    private void CancelValidation()
    {
        var pending = validation;
        validation = null;
        CancelRequest(pending);
        IsValidating = false;
    }

    private void InvalidateValidation(bool checkErrors = true)
    {
        CancelValidation();
        ClearFieldErrors();
        validatorErrors = [];
        // WPF reports additions and removals via Validation.Error. A normal
        // source update on a clean field needs no second pass over the form.
        if (checkErrors || HasErrors || Edit is INotifyDataErrorInfo or IDataErrorInfo) QueueErrorRefresh();
    }

    private void ClearFieldErrors()
    {
        foreach (var field in rejected) field.SetServerError(null);
        rejected.Clear();
    }

    private void ReportFieldErrors(IReadOnlyList<FormError> failures)
    {
        ClearFieldErrors();
        validatorErrors = failures.ToArray();
        foreach (var field in Fields)
        {
            if (field.Editor == null || string.IsNullOrEmpty(field.Bind)) continue;
            if (Array.Find(validatorErrors, error => error.MemberName == field.Bind) is not { } failure) continue;
            rejected.Add(field);
            field.SetServerError(failure.Message);
        }
        RefreshErrors();
    }

    /// <summary>Check editor and model errors, then run the optional validator. Superseded checks return false.</summary>
    public async Task<bool> ValidateAsync(CancellationToken cancellationToken = default)
    {
        VerifyAccess();
        cancellationToken.ThrowIfCancellationRequested();
        CancelValidation();
        ClearFieldErrors();
        validatorErrors = [];
        RefreshErrors();
        if (Edit is not { } model || HasErrors) return false;
        if (Validator is not { } validate) return true;

        using var request = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
        validation = request;
        IsValidating = true;
        try
        {
            // WaitAsync also releases the caller when a provider ignores its cancellation token.
            var result = await validate(model, request.Token).WaitAsync(request.Token);
            var snapshot = result?.ToArray() ?? [];
            request.Token.ThrowIfCancellationRequested();
            if (validation != request) return false;
            validatorErrors = snapshot;
            RefreshErrors();
            return validation == request && !HasErrors;
        }
        catch (OperationCanceledException) when (request.IsCancellationRequested)
        {
            cancellationToken.ThrowIfCancellationRequested();
            return false;
        }
        catch (Exception error)
        {
            cancellationToken.ThrowIfCancellationRequested();
            if (validation == request)
            {
                validatorErrors = [new FormError(error.GetBaseException().Message)];
                RefreshErrors();
            }
            return false;
        }
        finally
        {
            if (validation == request)
            {
                validation = null;
                IsValidating = false;
            }
        }
    }

    // Template children own their WPF bindings. Read live errors so a replaced
    // template cannot keep a rejected value or an obsolete binding alive.
    private static IEnumerable<ValidationError> TemplateErrors(DependencyObject parent)
    {
        for (int i = 0; i < VisualTreeHelper.GetChildrenCount(parent); i++)
        {
            var child = VisualTreeHelper.GetChild(parent, i);
            if (child is Field or Form) continue;
            if (Validation.GetHasError(child))
                foreach (var error in Validation.GetErrors(child)) yield return error;
            foreach (var error in TemplateErrors(child)) yield return error;
        }
    }

    private void RefreshErrors()
    {
        var current = new List<FormError>();
        errorTargets.Clear();
        void Add(FormError error, Field? field, FrameworkElement? editor)
        {
            current.Add(error);
            errorTargets.Add((field, editor));
        }

        if (Edit != null)
        {
            foreach (var field in Fields)
            {
                if (field.Editor is { } editor)
                {
                    if (editor is IPendingInputEditor { InvalidInput: true } invalid)
                        Add(new(ControlText.Get(field, "FieldNeeds", "{0} needs {1}.", field.MessageCaption, invalid.InvalidMessage), field.Bind), field, editor);
                    if (field.EditorTemplate == null && !Validation.GetHasError(editor)) continue;
                    IEnumerable<ValidationError> bindingErrors = Validation.GetErrors(editor);
                    if (field.EditorTemplate != null) bindingErrors = bindingErrors.Concat(TemplateErrors(editor));
                    foreach (var error in bindingErrors)
                    {
                        var message = error.ErrorContent?.ToString();
                        var target = (error.BindingInError as BindingExpressionBase)?.Target as FrameworkElement;
                        Add(new(string.IsNullOrWhiteSpace(message) ?
                            ControlText.Get(field, "CheckField", "Check {0}.", field.MessageCaption) : message, field.Bind),
                            field, target ?? editor);
                    }
                }
                else if (field.ErrorMessage != null) Add(new(field.ErrorMessage, field.Bind), field, null);
            }
            foreach (var editor in CustomEditors)
            {
                if (!editor.InvalidInput) continue;
                var field = Enclosing((DependencyObject)editor);
                var name = AutomationProperties.GetName((DependencyObject)editor);
                if (string.IsNullOrWhiteSpace(name)) name = field?.MessageCaption ?? ControlText.Get(this, "ThisField", "This field");
                Add(new(ControlText.Get((FrameworkElement)editor, "FieldNeeds", "{0} needs {1}.", name, editor.InvalidMessage),
                    field?.Bind), field, (FrameworkElement)editor);
            }

            // WPF already reports field errors through the editor. Some models also
            // return every property error when asked for errors on the entire object.
            if (Edit is INotifyDataErrorInfo { HasErrors: true } model)
            {
                if (model.GetErrors(null) is { } all)
                    foreach (var item in all)
                        if (item?.ToString() is { Length: > 0 } message && !current.Any(e => e.Message == message))
                            current.Add(new(message));
                if (current.Count == 0) current.Add(new(ControlText.Get(this, "CorrectRecord", "Correct the errors on this record.")));
            }
            current.AddRange(validatorErrors);
        }

        if (errors.SequenceEqual(current)) return;
        errors.Clear();
        foreach (var error in current) errors.Add(error);
        HasErrors = errors.Count > 0;
        RefreshActions();
    }

    /// <summary>Focus the first enabled editor with an error, in form order.</summary>
    public bool FocusFirstError() => FocusError(null);

    internal bool FocusError(FormError? requested)
    {
        foreach (var field in Fields)
            for (int i = 0; i < errors.Count; i++)
            {
                var error = errors[i];
                if (field.Bind != error.MemberName || requested != null && !ReferenceEquals(error, requested)) continue;
                // Validator errors have only a member name. Prefer the actual control for editor errors.
                var target = i < errorTargets.Count ? errorTargets[i] : default;
                if ((target.Field == null || target.Field == field) && FocusEditor(target.Editor ?? field.Editor)) return true;
            }
        return requested?.MemberName == null &&
            CustomEditors.Any(editor => editor.InvalidInput && FocusEditor((FrameworkElement)editor));
    }

    private static DependencyObject? GetVisualParent(DependencyObject element) =>
        element is Visual or System.Windows.Media.Media3D.Visual3D ? VisualTreeHelper.GetParent(element) : null;

    private static Field? Enclosing(DependencyObject element)
    {
        for (var current = element; current is not (null or Form); current = GetVisualParent(current) ?? LogicalTreeHelper.GetParent(current))
            if (current is Field field) return field;
        return null;
    }

    // Only the selected tab has visible content. Selecting the others brings the editor on screen.
    private static bool ShowTab(FrameworkElement editor, out List<(TabControl Owner, object? Selected, TabItem Tab)>? switched)
    {
        switched = null;
        var tabs = new List<(TabControl Owner, object? Selected, TabItem Tab)>();
        for (DependencyObject? current = editor; current != null; current = LogicalTreeHelper.GetParent(current) ?? GetVisualParent(current))
            if (current is TabItem { IsSelected: false } tab)
            {
                if (tab is not { IsEnabled: true, Visibility: Visibility.Visible } ||
                    ItemsControl.ItemsControlFromItemContainer(tab) is not TabControl owner) return false;
                tabs.Add((owner, owner.SelectedItem, tab));
            }
        if (tabs.Count == 0) return false;
        for (int i = tabs.Count - 1; i >= 0; i--)
        {
            tabs[i].Tab.SetCurrentValue(TabItem.IsSelectedProperty, true);
            tabs[i].Owner.UpdateLayout();
        }
        if (editor.IsVisible)
        {
            switched = tabs;
            return true;
        }
        // Something else hides the editor. Keep the user on the tab they were using.
        foreach (var (owner, selected, _) in tabs) owner.SetCurrentValue(Selector.SelectedItemProperty, selected);
        return false;
    }

    private static bool FocusEditor(FrameworkElement? target)
    {
        List<(TabControl Owner, object? Selected, TabItem Tab)>? switched = null;
        if (target is not { IsEnabled: true } editor || !editor.IsVisible && !ShowTab(editor, out switched)) return false;
        editor.BringIntoView();
        if (editor.IsKeyboardFocusWithin || FocusWithin(editor)) return true;
        if (switched != null)
            foreach (var (owner, selected, _) in switched) owner.SetCurrentValue(Selector.SelectedItemProperty, selected);
        return false;

        static bool FocusWithin(DependencyObject parent)
        {
            if (parent is UIElement { IsVisible: true, IsEnabled: true, Focusable: true } element &&
                KeyboardNavigation.GetIsTabStop(element) && element.Focus()) return true;
            for (int i = 0; i < VisualTreeHelper.GetChildrenCount(parent); i++)
                if (FocusWithin(VisualTreeHelper.GetChild(parent, i))) return true;
            return false;
        }
    }
}
