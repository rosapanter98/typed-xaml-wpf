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

/// <summary>Tracks the editable fields of a draft. Replace Edit or call AcceptChanges after persistence succeeds.</summary>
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
        SubmitCommand = new FormCommand(() => Edit != null && !IsValidating && SaveCommand?.CanExecute(null) == true, Submit);
        DiscardCommand = new FormCommand(() => IsDirty, () => TryDiscard());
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
        resetting = true;
        try
        {
            // Rejected text belongs to the previous draft.
            foreach (var editor in CustomEditors.ToArray()) editor.DiscardInput();
            content.DataContext = current;
            GenerateFields();
        }
        finally { resetting = false; }
        ResetValidation(previous, current);
        RefreshDirty();
    }

    partial void OnAutoGenerateChanged(bool value) => GenerateFields();

    private readonly HashSet<Field> generatedFields = [];

    private void GenerateFields()
    {
        if (generated != null)
        {
            if (generated.Rows is System.Collections.Specialized.INotifyCollectionChanged oldRows)
                oldRows.CollectionChanged -= OnGeneratedRowsChanged;
            Children.Remove(generated);
            foreach (var field in generatedFields) field.ClearValue(ScopeProperty);
            generatedFields.Clear();
            generated = null;
        }
        if (!AutoGenerate || Edit == null) return;
        // Set the layout before supplying the draft. Changing it later rebuilds every editor.
        generated = new PropertyGrid { ShowCategories = true, SelectedObject = Edit };
        if (generated.Rows is System.Collections.Specialized.INotifyCollectionChanged newRows)
            newRows.CollectionChanged += OnGeneratedRowsChanged;
        // PropertyGrid's rows are realized by its template later. Start tracking now.
        SyncGeneratedFields();
        Children.Insert(0, generated);
    }

    private void OnGeneratedRowsChanged(object? sender, System.Collections.Specialized.NotifyCollectionChangedEventArgs e)
    {
        SyncGeneratedFields();
        RefreshDirty();
    }

    private void SyncGeneratedFields()
    {
        if (generated is null) return;
        var current = new HashSet<Field>(generated.Fields);
        foreach (var stale in generatedFields.Where(f => !current.Contains(f)).ToArray())
        {
            stale.ClearValue(ScopeProperty);
            generatedFields.Remove(stale);
        }
        foreach (var field in current)
        {
            if (generatedFields.Add(field))
                field.SetValue(ScopeProperty, this);
        }
    }

    private static readonly DependencyProperty ScopeProperty = DependencyProperty.RegisterAttached(
        "Scope", typeof(Form), typeof(Form),
        new FrameworkPropertyMetadata(null, FrameworkPropertyMetadataOptions.Inherits, ScopeChanged));

    internal static Form? Owner(DependencyObject element) => (Form?)element.GetValue(ScopeProperty);

    private static void ScopeChanged(DependencyObject sender, DependencyPropertyChangedEventArgs args)
    {
        if (sender is Field field)
        {
            ((Form?)args.OldValue)?.Detach(field);
            ((Form?)args.NewValue)?.Track(field);
        }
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
        internal bool Changed => !Equals(property.GetValue(owner), baseline);
        internal void Accept() => baseline = property.GetValue(owner);
        internal void Restore()
        {
            if (Changed) property.SetValue(owner, baseline);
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

    internal void Edited()
    {
        if (resetting) return;
        InvalidateValidation();
        RefreshDirty();
    }

    private void RefreshDirty()
    {
        IsDirty = fields.Any(pair => pair.Value != null && (pair.Value.Changed ||
            pair.Key.EditBinding?.IsDirty == true ||
            pair.Key is { EditorTemplate: not null, Editor: { } custom } &&
                TemplateErrors(custom).Any(e => e.BindingInError is BindingExpressionBase { IsDirty: true }) ||
            pair.Key.Editor is IPendingInputEditor { HasPendingInput: true })) ||
            CustomEditors.Any(editor => editor.HasPendingInput);
        RefreshActions();
    }

    public void AcceptChanges()
    {
        VerifyAccess();
        foreach (var snapshot in fields.Values) snapshot?.Accept();
        Edited();
    }

    public void Cancel()
    {
        VerifyAccess();
        resetting = true;
        try
        {
            foreach (var snapshot in fields.Values.ToArray()) snapshot?.Restore();
            foreach (var field in Fields.ToArray())
            {
                field.EditBinding?.UpdateTarget();
                if (field is { EditorTemplate: not null, Editor: { } custom })
                    foreach (var error in TemplateErrors(custom).ToArray())
                        if (error.BindingInError is BindingExpressionBase binding) binding.UpdateTarget();
                if (field.Editor is IPendingInputEditor pending) pending.DiscardInput();
            }
            foreach (var editor in CustomEditors.ToArray()) editor.DiscardInput();
        }
        finally
        {
            resetting = false;
            Edited();
        }
    }

    public bool TryDiscard()
    {
        VerifyAccess();
        if (!IsDirty) return true;
        if (ConfirmDiscard && !ConfirmDiscardChanges()) return false;
        Cancel();
        return !IsDirty;
    }

    /// <summary>Returns true if validation passed and SaveCommand was invoked. Persistence is owned by the command.</summary>
    public async Task<bool> TrySaveAsync(CancellationToken cancellationToken = default)
    {
        VerifyAccess();
        cancellationToken.ThrowIfCancellationRequested();
        if (IsValidating || Edit is not { } draft || SaveCommand is not { } command) return false;
        foreach (var pending in Fields.Select(field => field.Editor).OfType<IPendingInputEditor>().Concat(CustomEditors).ToArray())
        {
            pending.CommitInput();
            if (!ReferenceEquals(draft, Edit)) return false;
        }
        if (!await ValidateAsync(cancellationToken))
        {
            if (ReferenceEquals(draft, Edit) && HasErrors) FocusFirstError();
            return false;
        }
        cancellationToken.ThrowIfCancellationRequested();
        if (!ReferenceEquals(draft, Edit) || SaveCommand != command || !command.CanExecute(null)) return false;
        command.Execute(null);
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
