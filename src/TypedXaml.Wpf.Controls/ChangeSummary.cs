using System.Windows;
using System.Windows.Automation;
using System.Windows.Automation.Peers;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using System.Windows.Input;
using System.Windows.Threading;

namespace TypedXaml.Wpf.Controls;

public sealed partial class Form
{
    internal event Action? ChangesUpdated;
    internal void NotifyChanges() => ChangesUpdated?.Invoke();

    private IEnumerable<Field> SummaryFields()
    {
        // A custom template can contain pending input that has no source
        // binding. Plain CLR setters can also run without notifying us.
        if (untracked.Count != 0 || dirty.Count * 2 >= fields.Count) return Fields;
        if (dirty.Count == 1 && dirty.First().Aliases is { Count: 1 } alias) return alias;
        var candidates = new List<Field>(dirty.Count);
        foreach (var snapshot in dirty) candidates.AddRange(snapshot.Aliases);
        candidates.Sort((left, right) => left.FormOrder.CompareTo(right.FormOrder));
        return candidates;
    }

    // Keep one link per property in form order. When two fields share a changed
    // property, the link must lead to the one with text still awaiting correction.
    internal IEnumerable<(FrameworkElement Editor, string Label)> ChangedEditors()
    {
        if (!IsDirty) return [];
        Dictionary<Field, FrameworkElement>? templates = null;
        List<(FrameworkElement, string)>? standalone = null;
        foreach (var input in CustomEditors)
        {
            if (input is not FrameworkElement editor || !input.HasPendingInput) continue;
            var field = Enclosing(editor);
            if (field != null && fields.GetValueOrDefault(field) != null)
            {
                (templates ??= []).TryAdd(field, editor);
                continue;
            }
            var label = field?.MessageCaption ?? AutomationProperties.GetName(editor);
            (standalone ??= []).Add((editor, string.IsNullOrWhiteSpace(label)
                ? ControlText.Get(editor, "PendingInput", "Pending input") : label));
        }

        var changes = new List<(FrameworkElement, string)>();
        var seen = new Dictionary<Snapshot, (int Index, bool Pending)>();
        foreach (var field in SummaryFields())
        {
            if (field.Editor is not { } editor || fields[field] is not { } snapshot) continue;
            var repeated = seen.TryGetValue(snapshot, out var previous);
            if (previous.Pending) continue;
            var pending = templates?.GetValueOrDefault(field) ?? PendingEditor(field);
            if (pending == null && (repeated || !snapshot.ObservedChange)) continue;
            var entry = (pending ?? editor, field.MessageCaption);
            seen[snapshot] = (repeated ? previous.Index : changes.Count, pending != null);
            if (repeated) changes[previous.Index] = entry;
            else changes.Add(entry);
        }
        if (standalone != null) changes.AddRange(standalone);
        return changes;
    }

    internal bool FocusChange(FrameworkElement editor)
    {
        if (!ChangedEditors().Any(change => change.Editor == editor)) return false;
        if (FocusEditor(editor)) return true;
        // A repeated property has one summary entry. Its first editor may
        // be disabled or deliberately hidden while another remains editable.
        var field = Fields.FirstOrDefault(candidate => candidate.Editor == editor) ?? Enclosing(editor);
        if (field == null || fields.GetValueOrDefault(field) is not { } snapshot) return false;
        var alternatives = Fields.Where(candidate => candidate != field && fields[candidate] == snapshot);
        return alternatives.Any(candidate => FocusEditor(PendingEditor(candidate))) ||
            alternatives.Any(candidate => FocusEditor(candidate.Editor));
    }

    internal void RevertChange(FrameworkElement editor)
    {
        if (Busy || !IsEnabled || !ChangedEditors().Any(change => change.Editor == editor)) return;
        var field = Fields.FirstOrDefault(candidate => candidate.Editor == editor) ?? Enclosing(editor);
        if (field == null || fields.GetValueOrDefault(field) is not { } snapshot)
        {
            // A standalone editor has pending input but no tracked model value.
            if (editor is IPendingInputEditor input) input.DiscardInput();
            return;
        }

        var draft = Edit;
        resetting = true;
        bool restored = false;
        try
        {
            snapshot.Restore();
            restored = !snapshot.Changed;
            if (restored)
            {
                // All aliases share one snapshot. Also reset rejected text inside template editors.
                foreach (var alias in Fields.Where(f => fields[f] == snapshot).ToArray())
                    if (fields.GetValueOrDefault(alias) == snapshot) ResetEditor(alias);
                foreach (var input in CustomEditors.ToArray())
                    if (Enclosing((DependencyObject)input) is { } parent && fields.GetValueOrDefault(parent) == snapshot)
                        input.DiscardInput();
            }
        }
        catch (Exception error) when (error is not OutOfMemoryException)
        {
            restored = false;
        }
        finally
        {
            resetting = false;
            Edited();
        }
        if (!restored && ReferenceEquals(draft, Edit) && fields.GetValueOrDefault(field) == snapshot)
        {
            validatorErrors = [new FormError(ControlText.Get(field, "RestoreFailed", "Could not restore {0}.", field.MessageCaption), field.Bind)];
            RefreshErrors();
        }
    }
}

/// <summary>Lists unsaved field labels and navigates to their editors. No draft values are displayed.</summary>
[TemplatedControl]
public sealed partial class ChangeSummary : HeaderedItemsControl
{
    /// <summary>Defaults to the enclosing Form. Set this explicitly to place the summary outside the form.</summary>
    [DependencyProperty] public partial Form? Target { get; set; }
    /// <summary>Show a separate action for restoring each property to its accepted value.</summary>
    [DependencyProperty] public partial bool AllowRevert { get; set; }

    public static RoutedUICommand RevertCommand { get; } = new("Revert", nameof(RevertCommand), typeof(ChangeSummary));

    private sealed class Entry(FrameworkElement editor, string label)
    {
        internal FrameworkElement Editor => editor;
        public string Label => label;
        public override string ToString() => Label;
    }

    private Form? attached;
    private bool queued;

    public ChangeSummary()
    {
        Loaded += (_, _) => Attach(Target);
        Unloaded += (_, _) => Attach(null);
        AddHandler(ButtonBase.ClickEvent, new RoutedEventHandler(Navigate));
        CommandBindings.Add(new CommandBinding(RevertCommand, Revert, (sender, args) =>
            args.CanExecute = AllowRevert && attached is { Busy: false, IsEnabled: true } &&
                              args.Parameter is Entry entry && Items.Contains(entry)));
    }

    protected override AutomationPeer OnCreateAutomationPeer() => new Peer(this);

    private sealed class Peer(ChangeSummary owner) : FrameworkElementAutomationPeer(owner)
    {
        protected override string GetClassNameCore() => nameof(ChangeSummary);
        protected override AutomationControlType GetAutomationControlTypeCore() => AutomationControlType.Group;

        protected override string GetNameCore()
        {
            // HeaderedItemsControl's default name contains only its header.
            var summary = (ChangeSummary)Owner;
            if (!string.IsNullOrEmpty(AutomationProperties.GetName(summary)) ||
                AutomationProperties.GetLabeledBy(summary) != null) return base.GetNameCore();
            return string.Join(", ", summary.Items.OfType<Entry>().Select(item => item.Label)
                .Prepend(summary.Header as string ?? ControlText.Get(summary, "UnsavedChanges", "Unsaved changes")));
        }
    }

    partial void OnTargetChanged(Form? value)
    {
        if (IsLoaded) Attach(value);
    }

    private void Attach(Form? form)
    {
        if (attached == form) return;
        if (attached != null) attached.ChangesUpdated -= QueueRefresh;
        attached = form;
        Items.Clear();
        if (form == null) return;
        form.ChangesUpdated += QueueRefresh;
        QueueRefresh();
    }

    private void QueueRefresh()
    {
        // One edit can change the model, pending input and validation bindings together.
        if (queued) return;
        queued = true;
        Dispatcher.InvokeAsync(Refresh, DispatcherPriority.DataBind);
    }

    private void Refresh()
    {
        queued = false;
        if (attached == null) return;
        int index = 0;
        bool changed = false;
        foreach (var (editor, label) in attached.ChangedEditors())
        {
            if (index >= Items.Count || Items[index] is not Entry current ||
                current.Editor != editor || current.Label != label)
            {
                var entry = new Entry(editor, label);
                if (index < Items.Count) Items[index] = entry;
                else Items.Add(entry);
                changed = true;
            }
            index++;
        }
        while (Items.Count > index)
        {
            Items.RemoveAt(index);
            changed = true;
        }
        if (changed && AutomationPeer.ListenerExists(AutomationEvents.LiveRegionChanged))
            UIElementAutomationPeer.CreatePeerForElement(this)?.RaiseAutomationEvent(AutomationEvents.LiveRegionChanged);
    }

    private void Navigate(object sender, RoutedEventArgs args)
    {
        if (args.OriginalSource is ButtonBase button && button.Command == RevertCommand) return;
        if (args.OriginalSource is FrameworkElement { DataContext: Entry entry } &&
            attached?.FocusChange(entry.Editor) == true)
            args.Handled = true;
    }

    private void Revert(object sender, ExecutedRoutedEventArgs args)
    {
        if (!AllowRevert || args.Parameter is not Entry entry || !Items.Contains(entry)) return;
        attached?.RevertChange(entry.Editor);
        args.Handled = true;
    }
}
