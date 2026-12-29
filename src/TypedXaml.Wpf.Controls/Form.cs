using System.Collections;
using System.ComponentModel;
using System.Reflection;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Data;
using System.Windows.Input;
using System.Windows.Markup;
using System.Windows.Media;

namespace TypedXaml.Wpf.Controls;

/// <summary>Tracks editable fields and validates the draft before a command or an awaited save.</summary>
[ContentProperty(nameof(Children))]
public sealed partial class Form : FrameworkElement
{
    [DependencyProperty(Changed = nameof(EditChanged))]
    public partial object? Edit { get; set; }

    [DependencyProperty(Changed = nameof(CommandChanged))]
    public partial ICommand? SaveCommand { get; set; }

    [DependencyProperty] public partial bool ConfirmDiscard { get; set; }
    [DependencyProperty] public partial bool AutoGenerate { get; set; }
    [DependencyProperty] public partial bool IsDirty { get; private set; }

    // Edit is scoped to the contents. The form's own commands still bind to the outer view model.
    private readonly StackPanel content = new() { DataContext = null };
    private PropertyGrid? generated;
    private bool resetting;

    public UIElementCollection Children => content.Children;

    public Form()
    {
        SubmitCommand = new FormCommand(() => Edit != null && !IsSaving && !IsValidating &&
            (SaveCommand?.CanExecute(null) ?? SaveHandler != null), Submit);
        DiscardCommand = new FormCommand(() => IsDirty && !IsSaving, () => TryDiscard());
        InitializeValidation();
        InitializeNavigation();
        content.SetValue(ScopeProperty, this);
        AddLogicalChild(content);
        AddVisualChild(content);
    }

    protected override int VisualChildrenCount => 1;
    protected override Visual GetVisualChild(int index) => index == 0 ? content : throw new ArgumentOutOfRangeException(nameof(index));
    protected override IEnumerator LogicalChildren => new[] { content }.GetEnumerator();
    protected override Size MeasureOverride(Size availableSize)
    {
        content.Measure(availableSize);
        return content.DesiredSize;
    }

    protected override Size ArrangeOverride(Size finalSize)
    {
        content.Arrange(new Rect(finalSize));
        return finalSize;
    }

    private void EditChanged(object? previous, object? current)
    {
        editRevision++;
        resetting = true;
        try
        {
            // Rejected text belongs to the previous draft, even when a nested owner is shared.
            foreach (var field in Fields.ToArray())
                if (field.Editor is IPendingInputEditor pending) pending.DiscardInput();
            foreach (var editor in CustomEditors.ToArray()) editor.DiscardInput();
            content.DataContext = current;
            GenerateFields();
        }
        finally { resetting = false; }
        ResetValidation(previous, current);
        RefreshDirty();
    }

    partial void OnAutoGenerateChanged(bool value) => GenerateFields();

    private void GenerateFields()
    {
        if (generated != null)
        {
            Children.Remove(generated);
            generated = null;
        }
        if (!AutoGenerate || Edit == null) return;
        // Set the layout before supplying the draft. Changing it later rebuilds every editor.
        generated = new PropertyGrid { ShowCategories = true, SelectedObject = Edit };
        Children.Insert(0, generated);
    }

    private static readonly DependencyProperty ScopeProperty = DependencyProperty.RegisterAttached(
        "Scope", typeof(Form), typeof(Form),
        new FrameworkPropertyMetadata(null, FrameworkPropertyMetadataOptions.Inherits, ScopeChanged));

    internal static Form? Owner(DependencyObject element) => (Form?)element.GetValue(ScopeProperty);

    internal static void SetOwner(Field field, Form? form)
    {
        if (form == null) field.ClearValue(ScopeProperty);
        else field.SetValue(ScopeProperty, form);
    }

    private static void ScopeChanged(DependencyObject sender, DependencyPropertyChangedEventArgs args)
    {
        if (sender is Field field)
        {
            ((Form?)args.OldValue)?.Detach(field);
            ((Form?)args.NewValue)?.Track(field);
        }
        if (sender is PropertyGrid grid) grid.ScopeFields((Form?)args.NewValue);
        if (sender is IPendingInputEditor editor)
        {
            ((Form?)args.OldValue)?.Release(editor);
            ((Form?)args.NewValue)?.Adopt(editor);
        }
        if (sender is FormActions actions)
            actions.Attach((Form?)args.NewValue);
    }

    // The dictionary reuses freed slots, so it cannot hold the order for errors and focus.
    internal IEnumerable<Field> Fields => order;
    private readonly List<Field> order = [];
    private readonly List<IPendingInputEditor> editors = [];

    // Regrouped fields keep their tracking, but errors and focus must follow the new layout.
    internal void Arrange(IEnumerable<Field> arranged)
    {
        var next = arranged.Where(order.Contains).ToList();
        if (next.Count == 0) return;
        int first = next.Min(order.IndexOf);
        order.RemoveAll(next.Contains);
        order.InsertRange(Math.Min(first, order.Count), next);
        NotifyChanges();
    }

    // Editors inside a template or directly in the form. A Field reports the editor that it created.
    private IEnumerable<IPendingInputEditor> CustomEditors =>
        editors.Where(editor => !order.Any(field => ReferenceEquals(field.Editor, editor)));

    private void Adopt(IPendingInputEditor editor)
    {
        editors.Add(editor);
        editor.PendingChanged += CustomEdited;
        if (editor.HasPendingInput) Edited();
    }

    private void Release(IPendingInputEditor editor)
    {
        if (!editors.Remove(editor)) return;
        editor.PendingChanged -= CustomEdited;
        if (editor.HasPendingInput) Edited();
    }

    private void CustomEdited(object? sender, EventArgs args)
    {
        if (CustomEditors.Contains(sender)) Edited();
    }

    private readonly Dictionary<Field, Snapshot?> fields = [];

    // Capture only displayed editable leaves. Restoring a draft must leave unrelated properties alone.
    private sealed class Snapshot(object owner, PropertyInfo property)
    {
        internal object Owner => owner;
        internal PropertyInfo Property => property;
        private object? baseline = property.GetValue(owner);
        internal object? Value => property.GetValue(owner);
        internal bool Changed => !Equals(Value, baseline);
        internal void Accept() => baseline = Value;
        internal void Restore()
        {
            if (!Changed) return;
            // WPF listens to property descriptors on ordinary CLR models. Let other bound
            // editors (including template children) see the restored value in that case.
            if (owner is not INotifyPropertyChanged &&
                TypeDescriptor.GetProperties(owner)[property.Name] is { IsReadOnly: false } descriptor &&
                descriptor.PropertyType == property.PropertyType)
                descriptor.SetValue(owner, baseline);
            else
                property.SetValue(owner, baseline, BindingFlags.DoNotWrapExceptions, null, null, null);
        }
    }

    internal void Track(Field field)
    {
        Snapshot? snapshot = null;
        if (field.EditOwner is { } owner && field.EditProperty is { } property)
        {
            // Rebuilt editors and additional fields for a property share the original baseline.
            snapshot = fields.Values.FirstOrDefault(s => s != null && ReferenceEquals(s.Owner, owner) && s.Property == property)
                ?? new Snapshot(owner, property);
        }
        Detach(field, rebuilding: true);
        if (snapshot?.Owner is INotifyPropertyChanged notifying &&
            !fields.Values.Any(s => ReferenceEquals(s?.Owner, notifying)))
            PropertyChangedEventManager.AddHandler(notifying, ModelChanged, "");
        fields[field] = snapshot;
        if (!order.Contains(field)) order.Add(field);
        Edited();
    }

    private void Detach(Field field, bool rebuilding = false)
    {
        if (!fields.Remove(field, out var snapshot)) return;
        if (!rebuilding) order.Remove(field);
        if (snapshot?.Owner is INotifyPropertyChanged notifying &&
            !fields.Values.Any(s => ReferenceEquals(s?.Owner, notifying)))
            PropertyChangedEventManager.RemoveHandler(notifying, ModelChanged, "");
        if (!rebuilding) Edited();
    }

    private void ModelChanged(object? sender, PropertyChangedEventArgs args)
    {
        if (!Dispatcher.CheckAccess())
        {
            Dispatcher.InvokeAsync(() => ModelChanged(sender, args));
            return;
        }
        if (fields.Values.Any(s => s != null && ReferenceEquals(s.Owner, sender) &&
            (string.IsNullOrEmpty(args.PropertyName) || s.Property.Name == args.PropertyName)))
            Edited();
    }

    // An edit can supersede a discard prompt while its dialog pumps the dispatcher.
    private int editRevision;

    internal void Edited()
    {
        if (resetting) return;
        editRevision++;
        InvalidateValidation();
        RefreshDirty();
    }

    private static FrameworkElement? PendingEditor(Field field)
    {
        if (field.EditBinding?.IsDirty == true || field.Editor is IPendingInputEditor { HasPendingInput: true })
            return field.Editor;
        if (field is { EditorTemplate: not null, Editor: { } custom })
            foreach (var error in TemplateErrors(custom))
                if (error.BindingInError is BindingExpressionBase { IsDirty: true } binding)
                    return binding.Target as FrameworkElement ?? custom;
        return null;
    }

    private void RefreshDirty()
    {
        IsDirty = fields.Any(pair => pair.Value != null && (pair.Value.Changed || PendingEditor(pair.Key) != null)) ||
            CustomEditors.Any(editor => editor.HasPendingInput);
        NotifyChanges();
        RefreshActions();
    }

    public void AcceptChanges()
    {
        VerifyAccess();
        foreach (var snapshot in fields.Values) snapshot?.Accept();
        Edited();
    }

    // A setter can reject or adjust a value until another property is restored, such as Start and End.
    private Exception? RestoreFields()
    {
        var remaining = fields.Values.OfType<Snapshot>().Distinct().ToArray();
        while (true)
        {
            Exception? failure = null;
            foreach (var snapshot in remaining)
            {
                try { snapshot.Restore(); }
                catch (Exception error) when (error is not OutOfMemoryException) { failure ??= error; }
            }
            var next = remaining.Where(snapshot => snapshot.Changed).ToArray();
            if (next.Length == 0) return null;
            if (next.Length >= remaining.Length) return failure;
            remaining = next;
        }
    }

    /// <summary>Restores the draft. If a setter still rejects its original value, restores the rest and then throws its error.</summary>
    public void Cancel()
    {
        VerifyAccess();
        Exception? failure;
        resetting = true;
        try
        {
            failure = RestoreFields();
            foreach (var field in Fields.ToArray()) ResetEditor(field);
            foreach (var editor in CustomEditors.ToArray()) editor.DiscardInput();
        }
        finally
        {
            resetting = false;
            Edited();
        }
        if (failure != null) System.Runtime.ExceptionServices.ExceptionDispatchInfo.Capture(failure).Throw();
    }

    private static void ResetEditor(Field field)
    {
        field.EditBinding?.UpdateTarget();
        if (field is { EditorTemplate: not null, Editor: { } custom })
            foreach (var error in TemplateErrors(custom).ToArray())
                if (error.BindingInError is BindingExpressionBase binding) binding.UpdateTarget();
        if (field.Editor is IPendingInputEditor pending) pending.DiscardInput();
    }

    public bool TryDiscard() => TryDiscard(null);

    private bool TryDiscard(Func<bool>? stillCurrent)
    {
        VerifyAccess();
        if (IsSaving) return false;
        if (!IsDirty) return true;
        if (ConfirmDiscard && !ConfirmDiscardChanges()) return false;
        if (stillCurrent != null && !stillCurrent()) return false;
        Cancel();
        return !IsDirty;
    }

    /// <summary>With SaveHandler, await persistence. With SaveCommand alone, true means the command was dispatched.</summary>
    public Task<bool> TrySaveAsync(CancellationToken cancellationToken = default)
        => TrySaveAsync(cancellationToken, null);

    private async Task<bool> TrySaveAsync(CancellationToken cancellationToken, Func<bool>? stillCurrent)
    {
        VerifyAccess();
        cancellationToken.ThrowIfCancellationRequested();
        var command = SaveCommand;
        var handler = SaveHandler;
        var context = DataContext;
        if (IsSaving || IsValidating || (switching && stillCurrent == null) || Edit is not { } draft ||
            command == null && handler == null) return false;
        FlushFocusedBinding();
        if (!ReferenceEquals(draft, Edit)) return false;
        foreach (var pending in Fields.Select(field => field.Editor).OfType<IPendingInputEditor>().Concat(CustomEditors).ToArray())
        {
            pending.CommitInput();
            if (!ReferenceEquals(draft, Edit)) return false;
        }
        // A standalone editor may already have lost focus to Save. Its rejected text
        // has no Field to report the failed conversion and the draft still holds the old value.
        foreach (var error in TemplateErrors(content))
            if (error.BindingInError is BindingExpressionBase { IsDirty: true, Target: FrameworkElement target } &&
                Owner(target) == this)
            {
                FocusEditor(target);
                return false;
            }

        // Plain CLR drafts can change without notifying us while validation or a write awaits.
        var values = handler == null ? null : fields.Values.OfType<Snapshot>()
            .Where(snapshot => snapshot.Owner is not INotifyPropertyChanged).Distinct()
            .Select(snapshot => (snapshot, snapshot.Value)).ToArray();
        bool SameDraft()
        {
            if (!ReferenceEquals(draft, Edit) || !ReferenceEquals(context, DataContext)) return false;
            if (values == null || values.All(pair => Equals(pair.snapshot.Value, pair.Value))) return true;
            // This is the only notification for an edit made directly to a plain CLR property.
            // Protect it from the next row change even if the draft was clean when saving began.
            Edited();
            return false;
        }

        if (!await ValidateAsync(cancellationToken))
        {
            if (SameDraft() && HasErrors) FocusFirstError();
            return false;
        }
        cancellationToken.ThrowIfCancellationRequested();
        if (!ReferenceEquals(draft, Edit) || SaveCommand != command || SaveHandler != handler ||
            command?.CanExecute(null) == false || stillCurrent?.Invoke() == false) return false;
        if (handler != null) return SameDraft() && await PersistAsync(draft, handler, SameDraft, cancellationToken);
        command!.Execute(null);
        return true;
    }

    private void CommandChanged(ICommand? previous, ICommand? current)
    {
        if (previous != null) CanExecuteChangedEventManager.RemoveHandler(previous, CanExecuteChanged);
        if (current != null) CanExecuteChangedEventManager.AddHandler(current, CanExecuteChanged);
        RefreshActions();
    }

    private void CanExecuteChanged(object? sender, EventArgs args) => RefreshActions();
    public ICommand SubmitCommand { get; }
    public ICommand DiscardCommand { get; }

    private async void Submit() => await TrySaveAsync();

    private void RefreshActions()
    {
        ((FormCommand)SubmitCommand).Refresh();
        ((FormCommand)DiscardCommand).Refresh();
    }

    private sealed class FormCommand(Func<bool> enabled, Action execute) : ICommand
    {
        public event EventHandler? CanExecuteChanged;
        public bool CanExecute(object? parameter) => enabled();
        public void Execute(object? parameter) { if (enabled()) execute(); }
        internal void Refresh() => CanExecuteChanged?.Invoke(this, EventArgs.Empty);
    }
}
