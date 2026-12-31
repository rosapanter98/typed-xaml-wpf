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
        SubmitCommand = new FormCommand(this, submit: true);
        DiscardCommand = new FormCommand(this, submit: false);
        RetryRefreshCommand = new RefreshCommand(this);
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
        ClearPendingRefresh();
        ((FormCommand)SubmitCommand).InvalidateObservation();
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
        InvalidateSnapshots();
        RefreshDirty();
    }

    partial void OnAutoGenerateChanged(bool value) => GenerateFields();
    partial void OnConfirmDiscardChanged(bool value) => RefreshActions();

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
    private readonly HashSet<IPendingInputEditor> fieldEditors = new(ReferenceEqualityComparer.Instance);

    // Regrouped fields keep their tracking, but errors and focus must follow the new layout.
    internal void Arrange(IEnumerable<Field> arranged)
    {
        var next = arranged.Where(order.Contains).ToList();
        if (next.Count == 0) return;
        int first = next.Min(order.IndexOf);
        order.RemoveAll(next.Contains);
        order.InsertRange(Math.Min(first, order.Count), next);
        IndexFields(first);
        NotifyChanges();
    }

    private void IndexFields(int start)
    {
        for (int i = start; i < order.Count; i++) order[i].FormOrder = i;
    }

    // Editors inside a template or directly in the form. A Field reports the editor that it created.
    private IEnumerable<IPendingInputEditor> CustomEditors =>
        editors.Where(editor => !fieldEditors.Contains(editor));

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
        if (sender is IPendingInputEditor editor && !fieldEditors.Contains(editor) && editors.Contains(editor)) Edited();
    }

    private readonly Dictionary<Field, Snapshot?> fields = [];
    // The same property can appear under several aliases. Compare it once and
    // only examine its own editors for pending input when it changes.
    private readonly Dictionary<object, Dictionary<string, Snapshot>> owners = new(ReferenceEqualityComparer.Instance);
    private readonly HashSet<Snapshot> invalid = [];
    private readonly HashSet<Snapshot> dirty = [];
    // Unannounced writes and template bindings cannot rely on a model notification.
    private readonly HashSet<Snapshot> untracked = [];

    // Capture only displayed editable leaves. Restoring a draft must leave unrelated properties alone.
    private sealed class Snapshot(object owner, PropertyInfo property)
    {
        internal object Owner => owner;
        internal PropertyInfo Property => property;
        internal List<Field> Aliases { get; } = [];
        private object? baseline = property.GetValue(owner);
        internal object? Value => property.GetValue(owner);
        internal bool Changed => !Equals(Value, baseline);
        // Only notifying leaves can reuse a comparison between edits. Plain CLR
        // drafts and restoration always need the actual current value.
        private bool? observed;
        private int version;
        internal bool ObservedChange
        {
            get
            {
                if (owner is not INotifyPropertyChanged) return Changed;
                if (observed is { } cached) return cached;
                var start = version;
                var changed = Changed;
                // A getter can itself notify. Preserve the result of the nested refresh.
                if (start == version) observed = changed;
                return changed;
            }
        }
        internal void Invalidate()
        {
            version++;
            observed = null;
        }
        internal void Accept(object? value)
        {
            baseline = value;
            Invalidate();
        }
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

    internal void RetireEditor(IPendingInputEditor editor) => fieldEditors.Remove(editor);

    internal void Track(Field field)
    {
        Snapshot? snapshot = null;
        if (field.EditOwner is { } owner && field.EditProperty is { } property)
        {
            // Rebuilt editors and additional fields for a property share the original baseline.
            snapshot = owners.GetValueOrDefault(owner)?.GetValueOrDefault(property.Name)
                ?? new Snapshot(owner, property);
        }
        if (fields.TryGetValue(field, out var previous))
        {
            if (previous != snapshot) Untrack(field, previous);
        }
        else
        {
            field.FormOrder = order.Count;
            order.Add(field);
        }
        if (snapshot != null)
        {
            if (!owners.TryGetValue(snapshot.Owner, out var properties))
            {
                owners.Add(snapshot.Owner, properties = new(StringComparer.Ordinal));
                if (snapshot.Owner is INotifyPropertyChanged notifying)
                    PropertyChangedEventManager.AddHandler(notifying, ModelChanged, "");
            }
            properties[snapshot.Property.Name] = snapshot;
            if (previous != snapshot) snapshot.Aliases.Add(field);
            TrackUnannouncedChanges(snapshot);
        }
        fields[field] = snapshot;
        if (field.Editor is IPendingInputEditor input) fieldEditors.Add(input);
        Edited(field);
    }

    private void TrackUnannouncedChanges(Snapshot snapshot)
    {
        if (snapshot.Owner is not INotifyPropertyChanged || snapshot.Aliases.Exists(f => f.EditorTemplate != null))
            untracked.Add(snapshot);
        else untracked.Remove(snapshot);
    }

    private void Untrack(Field field, Snapshot? snapshot)
    {
        if (snapshot == null) return;
        snapshot.Aliases.Remove(field);
        if (snapshot.Aliases.Count != 0)
        {
            TrackUnannouncedChanges(snapshot);
            Invalidate(snapshot);
            return;
        }
        untracked.Remove(snapshot);
        dirty.Remove(snapshot);
        invalid.Remove(snapshot);
        var properties = owners[snapshot.Owner];
        properties.Remove(snapshot.Property.Name);
        if (properties.Count != 0) return;
        owners.Remove(snapshot.Owner);
        if (snapshot.Owner is INotifyPropertyChanged notifying)
            PropertyChangedEventManager.RemoveHandler(notifying, ModelChanged, "");
    }

    private void Detach(Field field)
    {
        if (!fields.Remove(field, out var snapshot)) return;
        if (field.Editor is IPendingInputEditor input) fieldEditors.Remove(input);
        field.SetServerError(null);
        var index = order.IndexOf(field);
        order.RemoveAt(index);
        IndexFields(index);
        Untrack(field, snapshot);
        RefreshEdit();
    }

    private void ModelChanged(object? sender, PropertyChangedEventArgs args)
    {
        if (!Dispatcher.CheckAccess())
        {
            Dispatcher.InvokeAsync(() => ModelChanged(sender, args));
            return;
        }
        if (sender == null || !owners.TryGetValue(sender, out var properties)) return;
        if (string.IsNullOrEmpty(args.PropertyName))
            foreach (var entry in properties.Values) Invalidate(entry);
        else if (properties.TryGetValue(args.PropertyName, out var snapshot)) Invalidate(snapshot);
        else return;
        RefreshEdit(checkErrors: false);
    }

    // An edit can supersede a discard prompt while its dialog pumps the dispatcher.
    private int editRevision;

    private void InvalidateSnapshots()
    {
        foreach (var snapshot in fields.Values)
            if (snapshot != null) Invalidate(snapshot);
    }

    private void Invalidate(Snapshot snapshot)
    {
        snapshot.Invalidate();
        invalid.Add(snapshot);
    }

    // Plain CLR leaves have no revision signal. Check them explicitly across
    // application callbacks that can authorize a discard, write or navigation.
    private (Snapshot Snapshot, object? Value)[] CapturePlainValues() =>
        untracked.Count == 0 ? [] : untracked.Where(s => s.Owner is not INotifyPropertyChanged)
            .Select(s => (s, s.Value)).ToArray();

    private bool Unchanged((Snapshot Snapshot, object? Value)[] values)
    {
        foreach (var pair in values)
            if (!Equals(pair.Snapshot.Value, pair.Value))
            {
                Edited();
                return false;
            }
        return true;
    }

    internal void Edited(Field? field = null)
    {
        // A source update can also come from an editor whose setter did not notify.
        if (field == null) InvalidateSnapshots();
        else if (fields.GetValueOrDefault(field) is { } snapshot) Invalidate(snapshot);
        RefreshEdit(checkErrors: field is not { Editor: not null, EditorTemplate: null, ErrorMessage: null });
    }

    private void RefreshEdit(bool checkErrors = true)
    {
        if (resetting) return;
        editRevision++;
        InvalidateValidation(checkErrors);
        RefreshDirty();
    }

    // A valid value awaiting an explicit or delayed write has no ValidationError.
    // The template owns that write. A nested Field or Form owns its own edits.
    internal static void TemplateTextChanged(object sender, TextChangedEventArgs args)
    {
        if (args.OriginalSource is not TextBox text || Owner(text) is not { } form ||
            BindingOperations.GetBindingExpressionBase(text, TextBox.TextProperty) is not { } binding ||
            Enclosing(text) is not { } field || field.Editor != sender) return;
        // PropertyChanged bindings can finish the transfer before TextChanged
        // bubbles, without either SourceUpdated or a model notification.
        if (binding.IsDirty || binding.ParentBindingBase is Binding
            {
                Mode: not (BindingMode.OneWay or BindingMode.OneTime),
                UpdateSourceTrigger: UpdateSourceTrigger.PropertyChanged
            } && form.fields.GetValueOrDefault(field) is { } snapshot &&
            (form.dirty.Contains(snapshot) || snapshot.Changed))
            form.Edited(field);
    }

    private static IEnumerable<BindingExpressionBase> TemplateUpdates(Field field)
    {
        if (field is not { EditorTemplate: not null, Editor: { } editor }) yield break;
        foreach (var binding in BindingOperations.GetSourceUpdatingBindings(editor))
            if (binding.Target is FrameworkElement target && Enclosing(target) == field)
                yield return binding;

        // WPF registers a group instead of its individual bindings. A group
        // inherited from outside this template can also cover sibling fields.
        var inherited = editor.BindingGroup;
        foreach (var group in BindingOperations.GetSourceUpdatingBindingGroups(editor))
            if (group != inherited)
                foreach (var binding in Updates(group)) yield return binding;
        if (inherited != null)
            foreach (var binding in Updates(inherited)) yield return binding;

        IEnumerable<BindingExpressionBase> Updates(BindingGroup group)
        {
            foreach (var binding in group.BindingExpressions)
                if ((binding.IsDirty || binding.HasError) && binding.Target is FrameworkElement target && Enclosing(target) == field)
                    yield return binding;
        }
    }

    private static FrameworkElement? PendingEditor(Field field)
    {
        if (field.EditBinding?.IsDirty == true || field.Editor is IPendingInputEditor { HasPendingInput: true })
            return field.Editor;
        if (field.EditorTemplate != null)
            foreach (var binding in TemplateUpdates(field))
                if (binding.IsDirty) return binding.Target as FrameworkElement;
        return null;
    }

    private FrameworkElement? PendingTemplateEditor()
    {
        foreach (var field in order)
            if (field.EditorTemplate != null && fields[field] != null && PendingEditor(field) is { } editor)
                return editor;
        return null;
    }

    private void CheckPendingTemplates()
    {
        if (!IsDirty && PendingTemplateEditor() != null) RefreshDirty();
    }

    private void RefreshDirty()
    {
        var revision = editRevision;
        var changed = HasChanges();
        if (revision != editRevision) return;
        IsDirty = changed;
        NotifyChanges();
        RefreshActions();
    }

    private bool HasChanges()
    {
        var revision = editRevision;
        foreach (var snapshot in untracked) Invalidate(snapshot);
        foreach (var snapshot in invalid)
        {
            var changed = snapshot.ObservedChange || snapshot.Aliases.Exists(field => PendingEditor(field) != null);
            if (revision != editRevision) return IsDirty;
            if (changed) dirty.Add(snapshot);
            else dirty.Remove(snapshot);
        }
        invalid.Clear();
        if (dirty.Count != 0) return true;
        foreach (var editor in editors)
            if (editor.HasPendingInput && !fieldEditors.Contains(editor)) return true;
        return false;
    }

    public void AcceptChanges()
    {
        VerifyAccess();
        foreach (var snapshot in fields.Values.OfType<Snapshot>().Distinct()) snapshot.Accept(snapshot.Value);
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
        if (field.EditorTemplate != null)
            foreach (var binding in TemplateUpdates(field).ToArray()) binding.UpdateTarget();
        if (field.Editor is IPendingInputEditor pending) pending.DiscardInput();
    }

    public bool TryDiscard() => TryDiscard(null);

    private bool TryDiscard(Func<bool>? stillCurrent)
    {
        VerifyAccess();
        if (Busy || switching) return false;
        CheckPendingTemplates();
        if (!IsDirty) return true;
        if (ConfirmDiscard && !ConfirmDiscardChanges()) return false;
        if (stillCurrent != null && !stillCurrent()) return false;
        Cancel();
        return !IsDirty;
    }

    /// <summary>With SaveHandler, await persistence and refresh. False with IsRefreshPending means
    /// the write committed but navigation must stop. With SaveCommand alone, true means the command was dispatched.</summary>
    public Task<bool> TrySaveAsync(CancellationToken cancellationToken = default)
        => TrySaveAsync(cancellationToken, null);

    private async Task<bool> TrySaveAsync(CancellationToken cancellationToken, Func<bool>? stillCurrent)
    {
        VerifyAccess();
        cancellationToken.ThrowIfCancellationRequested();
        var command = SaveCommand;
        var handler = SaveHandler;
        var context = DataContext;
        if (Busy || IsValidating || IsRefreshPending && !IsDirty || (switching && stillCurrent == null) || Edit is not { } draft ||
            command == null && handler == null) return false;
        FlushFocusedBinding();
        if (!ReferenceEquals(draft, Edit)) return false;
        foreach (var pending in Fields.Select(field => field.Editor).OfType<IPendingInputEditor>().Concat(CustomEditors).ToArray())
        {
            pending.CommitInput();
            if (!ReferenceEquals(draft, Edit)) return false;
        }
        if (PendingTemplateEditor() is { } editor)
        {
            RefreshDirty();
            FocusEditor(editor);
            return false;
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

        var revision = editRevision;
        // Validate and persist the same values. A notifying model's change
        // can still be queued while validation or a write is awaiting a task.
        (Snapshot Snapshot, object? Value)[] submitted = [];
        if (handler != null)
        {
            try
            {
                submitted = owners.Values.SelectMany(properties => properties.Values)
                    .Select(snapshot => (snapshot, snapshot.Value)).ToArray();
            }
            catch (Exception error) when (error is not OutOfMemoryException)
            {
                if (revision == editRevision && ReferenceEquals(draft, Edit) && ReferenceEquals(context, DataContext))
                    ReportSaveError(error.GetBaseException().Message);
                return false;
            }
        }
        bool SameDraft()
        {
            if (!ReferenceEquals(draft, Edit) || !ReferenceEquals(context, DataContext)) return false;
            return Unchanged(submitted) && PendingTemplateEditor() == null && revision == editRevision;
        }

        if (!await ValidateAsync(cancellationToken))
        {
            if (SameDraft() && HasErrors) FocusFirstError();
            return false;
        }
        cancellationToken.ThrowIfCancellationRequested();
        if (!ReferenceEquals(draft, Edit) || SaveCommand != command || SaveHandler != handler ||
            command?.CanExecute(null) == false || stillCurrent?.Invoke() == false) return false;
        // CanExecute itself is application code. Never persist data different
        // from what was just validated, even if that callback returned true.
        if (!SameDraft() || revision != editRevision || SaveCommand != command || SaveHandler != handler ||
            IsRefreshPending && !IsDirty) return false;
        if (handler != null) return await PersistAsync(draft, handler, SameDraft, submitted, cancellationToken);
        command!.Execute(null);
        return true;
    }

    private void CommandChanged(ICommand? previous, ICommand? current)
    {
        ((FormCommand)SubmitCommand).InvalidateObservation();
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
        ((RefreshCommand)RetryRefreshCommand).Refresh();
    }

    private sealed class FormCommand(Form form, bool submit) : ICommand
    {
        private enum Observation : byte { Unknown, Checking, Invalidated, Rejected }
        private Observation observation;

        public event EventHandler? CanExecuteChanged;
        public bool CanExecute(object? parameter)
        {
            if (!submit) return !form.switching && form.IsDirty && !form.Busy;
            // Only this command always passes null. A reentrant query or
            // refresh invalidates the whole observation, including nested calls.
            var nested = observation is Observation.Checking or Observation.Invalidated;
            observation = nested ? Observation.Invalidated : Observation.Checking;
            var rejected = false;
            try
            {
                if (form.switching || form.Edit == null || form.Busy || form.IsValidating ||
                    form.IsRefreshPending && !form.IsDirty) return false;
                if (form.SaveCommand is not { } command) return form.SaveHandler != null;
                rejected = !command.CanExecute(null);
                return !rejected;
            }
            finally
            {
                if (!nested)
                    observation = rejected && observation == Observation.Checking ? Observation.Rejected : Observation.Unknown;
            }
        }

        public void Execute(object? parameter)
        {
            if (!CanExecute(parameter)) return;
            if (submit) form.Submit();
            else form.TryDiscard();
        }
        internal void InvalidateObservation() => observation = observation is Observation.Checking or Observation.Invalidated
            ? Observation.Invalidated : Observation.Unknown;

        internal void Refresh()
        {
            InvalidateObservation();
            CanExecuteChanged?.Invoke(this, EventArgs.Empty);
        }

        // Called only by the optional Debug profiler. Observe the live form
        // without evaluating an application's SaveCommand or retaining its input.
        internal string[] GetControlObservationsV1()
        {
            if (!form.CheckAccess()) return [];
            var codes = new List<string> { submit ? "form-submit" : "form-discard" };
            if (form.switching) codes.Add("form-switching");
            if (form.IsSaving) codes.Add("form-saving");
            if (submit)
            {
                if (form.Edit is null) codes.Add("form-no-edit");
                if (form.IsValidating) codes.Add("form-validating");
                if (form.HasErrors) codes.Add("form-errors");
                if (form.SaveCommand is not null)
                    codes.Add(observation == Observation.Rejected ? "form-save-command-rejected" : "command-unknown");
                else if (form.SaveHandler is null) codes.Add("form-no-save");
            }
            else if (!form.IsDirty) codes.Add("form-clean");
            return codes.ToArray();
        }
    }
}
