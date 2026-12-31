using System;
using System.Collections.Generic;
using System.Linq;
using System.Text;
using Microsoft.CodeAnalysis;
using Microsoft.CodeAnalysis.CSharp;
using XamlToCSharpGenerator.Core.Models;
using TypedXaml.Wpf.Core.Binding;
using TypedXaml.Wpf.Core.Native;

namespace TypedXaml.Wpf.Core.Emission;

/// <summary>Emits zero-boxing direct C# binding classes for views and DataTemplates (OneWay, OneTime, TwoWay + Debounce).</summary>
internal static partial class WpfNativeDirectBindingEmitter
{
    // Only the WPF markup compiler needs a declaration-only binder. Keep the
    // complete implementation for standalone sources and normal C# builds.
    internal const string TemporarySymbol = "__TYPEDXAML_WPF_MARKUP_PASS2";

    internal static string RootClassName(string identity) => "__TxDirectBinder_" + identity;
    internal static string TemplateClassName(string identity, int index) => $"__TxDirectTemplate_{identity}_{index}";

    internal static string Emit(
        XamlDocumentModel document,
        string identity,
        WpfNativeDirectBindingPlanner planner, string? supportOwner, bool queueTargets, out WpfNativeBindingSupport shared)
    {
        shared = WpfNativeBindingSupport.None;
        if ((!planner.HasEntries && !queueTargets) || string.IsNullOrWhiteSpace(document.ClassName))
            return string.Empty;

        var sb = new StringBuilder(2048);
        sb.AppendLine();
        sb.AppendLine("#nullable enable");
        if (!string.IsNullOrWhiteSpace(document.ClassNamespace))
        {
            sb.Append("namespace ").AppendLine(string.Join(".", document.ClassNamespace.Split('.').Select(CodeGenUtilities.EscapeIdentifier)));
            sb.AppendLine("{");
        }
        var indent = string.IsNullOrWhiteSpace(document.ClassNamespace) ? "" : "    ";

        // Publish the union for this page, including templates. Cached pages must
        // still contribute their helper requirements to incremental compilations.
        var observation = supportOwner is null ? "__TxObservation_" + identity : "__TxObservation";
        var support = GetSupport(planner.RootEntries);
        // Direct cells and template triggers can use the queue without a view binder.
        if (queueTargets) support |= WpfNativeBindingSupport.DirectObservation;
        foreach (var group in planner.TemplateGroups)
            support |= GetSupport(group.Entries);
        if (supportOwner is not null)
            shared = support;
        else if ((support & WpfNativeBindingSupport.DirectObservation) != 0)
            EmitObservation(sb, observation);

        if (planner.RootEntries.Count > 0)
        {
            EmitBinderClass(sb, indent, observation, supportOwner, RootClassName(identity), "global::System.Windows.FrameworkElement",
                planner.RootEntries, isTemplate: false);
        }

        for (var i = 0; i < planner.TemplateGroups.Count; i++)
        {
            var group = planner.TemplateGroups[i];
            EmitBinderClass(sb, indent, observation, supportOwner, TemplateClassName(identity, i),
                "global::System.Windows.FrameworkElement", group.Entries, isTemplate: true);
        }

        if (!string.IsNullOrWhiteSpace(document.ClassNamespace))
            sb.AppendLine("}");
        sb.AppendLine("#nullable restore");

        return sb.ToString();
    }

    private static WpfNativeBindingSupport GetSupport(IReadOnlyList<WpfNativeDirectBindingPlanner.DirectEntry> entries)
    {
        var support = WpfNativeBindingSupport.None;
        foreach (var entry in entries)
        {
            if (entry.NamedSource is not null) continue;
            support |= WpfNativeBindingSupport.DirectSession;
            if (!entry.OneTime) support |= WpfNativeBindingSupport.DirectObservation;
            if (FollowsLanguage(entry)) support |= WpfNativeBindingSupport.DirectLanguage;
            if (entry.TwoWay != WpfNativeDirectBindingPlanner.TwoWayKind.None)
                support |= WpfNativeBindingSupport.DirectWrite;
            if (UsesEditorText(entry)) support |= WpfNativeBindingSupport.DirectEditorTransfer;
            if (entry.TwoWay == WpfNativeDirectBindingPlanner.TwoWayKind.TextBoxPropertyChanged)
                support |= WpfNativeBindingSupport.DirectEditor;
            if (entry.TwoWay == WpfNativeDirectBindingPlanner.TwoWayKind.SelectorSelectedIndex)
                support |= WpfNativeBindingSupport.DirectIndex;
            if (entry.TwoWay == WpfNativeDirectBindingPlanner.TwoWayKind.RangeBaseValue)
                support |= WpfNativeBindingSupport.DirectRange;
        }
        return support;
    }

    internal static void EmitSharedHelpers(StringBuilder sb, WpfNativeBindingSupport support)
    {
        if ((support & (WpfNativeBindingSupport.DirectSession | WpfNativeBindingSupport.DirectObservation)) == 0) return;
        sb.AppendLine("#if !" + TemporarySymbol);
        sb.AppendLine("#nullable enable");
        if ((support & WpfNativeBindingSupport.DirectSession) != 0)
            EmitSessionBase(sb, support, shared: true);
        else
        {
            // A cells- or triggers-only project has no subclasses to initialize a session.
            sb.AppendLine("    internal static class DirectSession {");
            EmitObservation(sb, "__TxObservation", (support & WpfNativeBindingSupport.Profiler) != 0);
            EmitBatchEntryPoint(sb, "__TxObservation");
            sb.AppendLine("    }");
        }
        sb.AppendLine("#nullable disable");
        sb.AppendLine("#endif");
    }

    private static void EmitBatchEntryPoint(StringBuilder sb, string observation)
    {
        sb.AppendLine("#if " + SharedDispatcherQueueSymbol);
        sb.Append("        internal static ").Append(observation)
            .AppendLine(".BatchScope BeginBatch(global::System.Windows.Threading.Dispatcher dispatcher) =>");
        sb.Append("            ").Append(observation).AppendLine(".BeginBatch(dispatcher);");
        sb.AppendLine("#endif");
    }

    // The application-facing surface is a source file from buildTransitive.
    // Only this implementation is coupled to the assembly-specific helper name.
    internal static void EmitBatchHook(StringBuilder sb, string supportOwner, WpfNativeBindingSupport support)
    {
        if ((support & WpfNativeBindingSupport.DirectObservation) == 0) return;
        sb.AppendLine($$"""
            #if TYPEDXAML_WPF_BINDING_BATCH_API && {{SharedDispatcherQueueSymbol}} && !{{TemporarySymbol}}
            namespace TypedXaml.Wpf
            {
                internal static partial class BindingBatch
                {
                    static partial void BeginCore(global::System.Windows.Threading.Dispatcher dispatcher, ref Scope scope)
                    {
                        scope = new Scope({{supportOwner}}.DirectSession.BeginBatch(dispatcher));
                    }

                    public readonly partial struct Scope
                    {
                        private readonly {{supportOwner}}.DirectSession.__TxObservation.BatchScope batch;

                        internal Scope({{supportOwner}}.DirectSession.__TxObservation.BatchScope batch) => this.batch = batch;
                        partial void EndCore() => batch.Dispose();
                    }
                }
            }
            #endif
            """);
    }

    // WPF compiles these handlers in both the temporary and final assemblies.
    // Keep the lifetime rules in one place, even for standalone (unshared) output.
    private static void EmitSessionBase(StringBuilder sb, WpfNativeBindingSupport support, bool shared, string observation = "__TxObservation")
    {
        sb.AppendLine("""
                internal abstract class DirectSession
                {
                    protected readonly global::System.Windows.FrameworkElement view;
                    protected bool attached = true;
                    protected bool resolved;
                    private bool awaitingNames;

                    protected DirectSession(global::System.Windows.FrameworkElement view) => this.view = view;
                    protected virtual bool UsesView => false;
                    protected abstract bool HasSource { get; }
                    protected abstract void BindSource(object? dataContext);
                    protected abstract void ResolveTargets();
                    protected abstract void UpdateAll(bool includeOneTime = true, bool reconnecting = false);
                    protected abstract void Unsubscribe();
                    protected virtual void Mount() { }

                    protected void Start()
                    {
                        view.DataContextChanged += OnDataContextChanged;
                        view.Loaded += OnLoaded;
                        global::System.Windows.PresentationSource.AddSourceChangedHandler(view, OnSourceChanged);
                        BindSource(UsesView ? view : view.DataContext);
                    }

                    // Attachment may precede name registration, including on pages never mounted.
                    protected void AwaitNames()
                    {
                        if (resolved || awaitingNames || view.IsInitialized) return;
                        awaitingNames = true;
                        view.Initialized += OnInitialized;
                    }

                    private void OnInitialized(object? sender, global::System.EventArgs e)
                    {
                        view.Initialized -= OnInitialized;
                        if (resolved) return;
                        ApplyInitialValues();
                    }

                    private void OnLoaded(object sender, global::System.Windows.RoutedEventArgs e)
                    {
                        bool needsInitialValues = !resolved;
                        ResolveTargets();
                        if (attached || global::System.Windows.PresentationSource.FromVisual(view) is not null) Mount();
                        if (needsInitialValues) ApplyInitialValues();
                    }

                    // Without a source, binding again applies the fallback values to the named targets.
                    private void ApplyInitialValues()
                    {
                        if (!HasSource)
                        {
                            BindSource(UsesView ? view : view.DataContext);
                            return;
                        }
                        ResolveTargets();
                        UpdateAll();
                    }

                    // Cancel and Escape close a modal dialog with a false result.
                    protected bool Dismissed => global::System.Windows.Window.GetWindow(view) is { DialogResult: false };

                    private void OnDataContextChanged(object sender, global::System.Windows.DependencyPropertyChangedEventArgs e)
                    {
                        if (!UsesView) BindSource(e.NewValue);
                    }

                    private void OnSourceChanged(object? sender, global::System.Windows.SourceChangedEventArgs e)
                    {
                        if (e.NewSource is null)
                        {
                            attached = false;
                            Unsubscribe();
                        }
                        else if (!attached)
                        {
                            attached = true;
                            BindSource(UsesView ? view : view.DataContext);
                        }
                    }
            """);
        if (shared && (support & WpfNativeBindingSupport.DirectObservation) != 0)
            EmitObservation(sb, "__TxObservation", (support & WpfNativeBindingSupport.Profiler) != 0);
        if ((support & WpfNativeBindingSupport.DirectObservation) != 0)
            EmitBatchEntryPoint(sb, observation);
        EmitSessionHelpers(sb, "", support);
        sb.AppendLine("    }");
    }

    private static void EmitSessionHelpers(StringBuilder sb, string indent, WpfNativeBindingSupport support)
    {
        if ((support & WpfNativeBindingSupport.DirectLanguage) != 0)
        {
            // Observe just Language through WPF. Binding directly to a DP follows
            // inheritance without rooting the target in a PropertyDescriptor.
            sb.AppendLine("""
                internal sealed class LanguageObserver : global::System.Windows.DependencyObject
                {
                    private static readonly global::System.Windows.PropertyPath TargetLanguagePath =
                        new global::System.Windows.PropertyPath(global::System.Windows.FrameworkElement.LanguageProperty);
                    private static readonly global::System.Windows.DependencyProperty LanguageProperty =
                        global::System.Windows.DependencyProperty.Register("Language", typeof(global::System.Windows.Markup.XmlLanguage),
                            typeof(LanguageObserver), new global::System.Windows.PropertyMetadata(null, OnLanguageChanged));
                    private readonly global::System.Action? refresh;
                    internal global::System.Globalization.CultureInfo? Culture { get; private set; }

                    private static void OnLanguageChanged(global::System.Windows.DependencyObject d, global::System.Windows.DependencyPropertyChangedEventArgs e)
                    {
                        var observer = (LanguageObserver)d;
                        observer.Culture = e.NewValue is global::System.Windows.Markup.XmlLanguage language ? language.GetSpecificCulture() : null;
                        observer.refresh?.Invoke();
                    }

                    internal LanguageObserver(global::System.Windows.DependencyObject target, global::System.Action update)
                    {
                        global::System.Windows.Data.BindingOperations.SetBinding(this, LanguageProperty,
                            new global::System.Windows.Data.Binding
                            {
                                Source = target,
                                Path = TargetLanguagePath,
                                Mode = global::System.Windows.Data.BindingMode.OneWay
                            });
                        Culture ??= (target.GetValue(global::System.Windows.FrameworkElement.LanguageProperty) as global::System.Windows.Markup.XmlLanguage)?.GetSpecificCulture();
                        refresh = update;
                    }
                }
                """);
        }
        if ((support & WpfNativeBindingSupport.DirectRange) != 0)
        {
            // RangeBase coerces Value inside its own Minimum and Maximum callbacks, before
            // WPF updates bindings to those properties. A difference marks that window.
            sb.AppendLine("""
                internal sealed class RangeObserver : global::System.Windows.DependencyObject
                {
                    private static readonly global::System.Windows.PropertyPath MinimumPath =
                        new global::System.Windows.PropertyPath(global::System.Windows.Controls.Primitives.RangeBase.MinimumProperty);
                    private static readonly global::System.Windows.PropertyPath MaximumPath =
                        new global::System.Windows.PropertyPath(global::System.Windows.Controls.Primitives.RangeBase.MaximumProperty);
                    private static readonly global::System.Windows.DependencyProperty MinimumProperty =
                        global::System.Windows.DependencyProperty.Register("Minimum", typeof(double), typeof(RangeObserver));
                    private static readonly global::System.Windows.DependencyProperty MaximumProperty =
                        global::System.Windows.DependencyProperty.Register("Maximum", typeof(double), typeof(RangeObserver));
                    private readonly global::System.Windows.Controls.Primitives.RangeBase target;

                    internal RangeObserver(global::System.Windows.Controls.Primitives.RangeBase target)
                    {
                        this.target = target;
                        Observe(MinimumProperty, MinimumPath);
                        Observe(MaximumProperty, MaximumPath);
                    }

                    internal bool IsChanging => !target.Minimum.Equals(GetValue(MinimumProperty)) ||
                        !target.Maximum.Equals(GetValue(MaximumProperty));

                    private void Observe(global::System.Windows.DependencyProperty property, global::System.Windows.PropertyPath path) =>
                        global::System.Windows.Data.BindingOperations.SetBinding(this, property, new global::System.Windows.Data.Binding
                        {
                            Source = target,
                            Path = path,
                            Mode = global::System.Windows.Data.BindingMode.OneWay
                        });
                }
                """);
        }
        // Match WPF, which traces a failing getter as error 17.
        sb.Append(indent).AppendLine("        internal static void ReportFailedRead(global::System.Exception error, string property) => global::System.Diagnostics.PresentationTraceSources.DataBindingSource.TraceEvent(global::System.Diagnostics.TraceEventType.Error, 17, \"Direct binding could not read \" + property + \" (\" + error.GetType().Name + \").\");");
        sb.Append(indent).AppendLine("        internal static bool CanRecover(global::System.Exception error) => error is not (global::System.OutOfMemoryException or global::System.StackOverflowException or global::System.AccessViolationException or global::System.OperationCanceledException);");
        sb.Append(indent).AppendLine("        internal static void RestoreDefault(global::System.Windows.DependencyObject target, global::System.Windows.DependencyProperty property) => target.SetValue(property, property.GetMetadata(target).DefaultValue);");
        if ((support & WpfNativeBindingSupport.DirectEditorTransfer) != 0)
        {
            // TextBox clears its undo history only for an expression-driven transfer.
            // Use the already-read string, never the model. Detach synchronously unless
            // an event handler has replaced the transfer. Toggling IsUndoEnabled can
            // write through a binding or throw inside a WPF text change block.
            sb.AppendLine("""
                    internal static void TransferEditorText(global::System.Windows.Controls.TextBox editor, string text, ref global::System.Windows.PropertyPath? path)
                    {
                        if (!editor.IsUndoEnabled || editor.UndoLimit == 0)
                        {
                            editor.Text = text;
                            return;
                        }

                        // The source is already text. Reuse the empty path within this session
                        // and avoid subscribing to Language for a conversion we never perform.
                        if (path is not { Path: "", PathParameters.Count: 0 })
                            path = new global::System.Windows.PropertyPath(string.Empty);
                        var property = global::System.Windows.Controls.TextBox.TextProperty;
                        var transfer = new global::System.Windows.Data.Binding
                        {
                            Source = text,
                            Path = path,
                            ConverterCulture = global::System.Globalization.CultureInfo.InvariantCulture,
                            Mode = global::System.Windows.Data.BindingMode.OneTime,
                            UpdateSourceTrigger = global::System.Windows.Data.UpdateSourceTrigger.Explicit,
                            ValidatesOnNotifyDataErrors = false
                        };
                        try { editor.SetBinding(property, transfer); }
                        finally
                        {
                            // Replace only our expression with the effective local value.
                            if (ReferenceEquals(global::System.Windows.Data.BindingOperations.GetBinding(editor, property), transfer))
                                editor.SetValue(property, editor.Text);
                        }
                    }
                """);
        }
        if ((support & WpfNativeBindingSupport.DirectEditor) != 0)
        {
            // TextChanged includes IME preedit. WPF can consume the final TextInput itself,
            // so listen even for handled events and read the final text after the class handler.
            sb.Append(indent).AppendLine("        internal static void WireEditor(global::System.Windows.Controls.TextBox editor, global::System.Action write, global::System.Action? pause = null, global::System.Action? resume = null)");
            sb.Append(indent).AppendLine("        {");
            sb.Append(indent).AppendLine("            bool composing = false;");
            // The six routed events can share one handler. Keep the composition
            // state local to this editor, including during handled IME events.
            sb.AppendLine("""
                        global::System.Windows.RoutedEventHandler changed = (sender, e) =>
                        {
                            if (!ReferenceEquals(sender, e.OriginalSource)) return;
                            var route = e.RoutedEvent;
                            if (route == global::System.Windows.Input.Keyboard.LostKeyboardFocusEvent)
                            {
                                composing = false;
                                resume?.Invoke();
                                return;
                            }
                            if (route == global::System.Windows.Input.TextCompositionManager.PreviewTextInputStartEvent)
                            {
                                composing = true;
                                pause?.Invoke();
                            }
                            else if (route == global::System.Windows.Input.TextCompositionManager.PreviewTextInputUpdateEvent)
                            {
                                if (!composing || !string.IsNullOrEmpty(((global::System.Windows.Input.TextCompositionEventArgs)e).TextComposition?.CompositionText)) return;
                                composing = false;
                                resume?.Invoke();
                            }
                            else if (route == global::System.Windows.Input.TextCompositionManager.PreviewTextInputEvent)
                            {
                                composing = false;
                                resume?.Invoke();
                            }
                            else if (route == global::System.Windows.Controls.Primitives.TextBoxBase.TextChangedEvent ? !composing : composing)
                            {
                                composing = false;
                                write();
                            }
                        };
                        editor.AddHandler(global::System.Windows.Input.TextCompositionManager.PreviewTextInputStartEvent, changed, true);
                        editor.AddHandler(global::System.Windows.Input.TextCompositionManager.PreviewTextInputUpdateEvent, changed, true);
                        editor.AddHandler(global::System.Windows.Input.TextCompositionManager.PreviewTextInputEvent, changed, true);
                        editor.AddHandler(global::System.Windows.Input.Keyboard.LostKeyboardFocusEvent, changed, true);
                        editor.AddHandler(global::System.Windows.Controls.Primitives.TextBoxBase.TextChangedEvent, changed, true);
                        editor.AddHandler(global::System.Windows.Input.TextCompositionManager.TextInputEvent, changed, true);
                """);
            sb.Append(indent).AppendLine("        }");
        }
        if ((support & WpfNativeBindingSupport.DirectIndex) != 0)
        {
            // Moving the same row changes its index without SelectionChanged. Observe
            // the selector's own item view so sorting and filtering are included.
            sb.Append(indent).AppendLine("        internal static void WireIndex(global::System.Windows.Controls.Primitives.Selector selector, global::System.Action write)");
            sb.Append(indent).AppendLine("        {");
            sb.Append(indent).AppendLine("            int last = selector.SelectedIndex;");
            sb.Append(indent).AppendLine("            void SyncIndex()");
            sb.Append(indent).AppendLine("            {");
            sb.Append(indent).AppendLine("                int current = selector.SelectedIndex;");
            sb.Append(indent).AppendLine("                if (current == last) return;");
            sb.Append(indent).AppendLine("                last = current;");
            sb.Append(indent).AppendLine("                write();");
            sb.Append(indent).AppendLine("            }");
            sb.Append(indent).AppendLine("            selector.AddHandler(global::System.Windows.Controls.Primitives.Selector.SelectionChangedEvent,");
            sb.Append(indent).AppendLine("                new global::System.Windows.RoutedEventHandler((sender, e) => { if (ReferenceEquals(sender, e.OriginalSource)) SyncIndex(); }), true);");
            sb.Append(indent).AppendLine("            ((global::System.Collections.Specialized.INotifyCollectionChanged)selector.Items).CollectionChanged += (_, _) => SyncIndex();");
            sb.Append(indent).AppendLine("        }");
        }
        if ((support & WpfNativeBindingSupport.DirectWrite) == 0) return;
        sb.Append(indent).AppendLine("        internal static void ReportRejectedWrite(global::System.Exception error, string property)");
        sb.Append(indent).AppendLine("        {");
        sb.Append(indent).AppendLine("            global::System.Diagnostics.PresentationTraceSources.DataBindingSource.TraceEvent(");
        sb.Append(indent).AppendLine("                global::System.Diagnostics.TraceEventType.Error, 0,");
        sb.Append(indent).AppendLine("                \"Direct binding setter for \" + property + \" rejected an edit (\" + error.GetType().Name + \").\");");
        sb.Append(indent).AppendLine("        }");
    }

    private static bool RequiresSynchronousUpdate(WpfNativeDirectBindingPlanner.DirectEntry entry,
        HashSet<string> twoWaySelectors) =>
        entry.TwoWay != WpfNativeDirectBindingPlanner.TwoWayKind.None ||
        entry.TargetPropertyName == "ItemsSource" && twoWaySelectors.Contains(entry.ElementName);

    // A generated binding site shares one queue across its views. Both callbacks
    // are static, so the queue has no reference to any of those views or models.
    private static void EmitBindingQueue(StringBuilder sb, string indent, string observation, string field,
        string handler, IReadOnlyList<string> names, IReadOnlyList<int>? synchronousRoutes = null, int batchEntries = 0)
    {
        sb.Append(indent).Append("private static readonly ").Append(observation).Append(".BindingQueue ").Append(field).Append(" = new(");
        if (names.Count == 1)
            sb.Append(SymbolDisplay.FormatLiteral(names[0], true));
        else
        {
            sb.Append(names.Count).AppendLine(", static name =>");
            sb.Append(indent).AppendLine("{");
            sb.Append(indent).AppendLine("    switch (name)");
            sb.Append(indent).AppendLine("    {");
            for (int i = 0; i < names.Count; i++)
                sb.Append(indent).Append("        case ").Append(SymbolDisplay.FormatLiteral(names[i], true))
                    .Append(": return ").Append(i).AppendLine(";");
            sb.Append(indent).AppendLine("    }");
            // Most notifications use nameof. Keep that switch fast, then match
            // WPF's case-insensitive signals without allocating a normalized name.
            sb.Append(indent).AppendLine("    switch (name.Length)");
            sb.Append(indent).AppendLine("    {");
            foreach (var group in names.Select((name, index) => (name, index)).GroupBy(route => route.name.Length))
            {
                sb.Append(indent).Append("        case ").Append(group.Key).AppendLine(":");
                foreach (var route in group)
                    sb.Append(indent).Append("            if (string.Equals(name, ").Append(SymbolDisplay.FormatLiteral(route.name, true))
                        .Append(", global::System.StringComparison.OrdinalIgnoreCase)) return ").Append(route.index).AppendLine(";");
                sb.Append(indent).AppendLine("            break;");
            }
            sb.Append(indent).AppendLine("    }");
            sb.Append(indent).AppendLine("    return -1;");
            sb.Append(indent).Append('}');
        }
        sb.Append(", ").Append(handler).Append(')');
        // A setter may raise PropertyChanged and then reject the edit. Delaying the
        // notification would bypass the write guard and overwrite the rejected input.
        if (synchronousRoutes is { Count: > 0 } || batchEntries > 1)
        {
            sb.AppendLine();
            sb.AppendLine("#if " + SharedDispatcherQueueSymbol);
            if (synchronousRoutes is { Count: > 0 })
            {
                sb.Append(indent).Append("    { ApplyImmediately = static route => ");
                if (synchronousRoutes.Count == names.Count) sb.Append("true");
                else
                {
                    sb.Append("route < 0");
                    foreach (var index in synchronousRoutes) sb.Append(" || route == ").Append(index);
                }
            }
            else
            {
                sb.Append(indent).Append("    { BatchEntries = ").Append(batchEntries);
            }
            sb.AppendLine(" }");
            sb.AppendLine("#endif");
            sb.Append(indent);
        }
        sb.AppendLine(";");
    }

    private const string BatchWorkerTextSymbol = "TYPEDXAML_WPF_BATCH_WORKER_TEXT";
    internal const string SharedDispatcherQueueSymbol = "TYPEDXAML_WPF_SHARED_DISPATCHER_QUEUE";

    private static bool CanBatchWorkerText(WpfNativeDirectBindingPlanner.DirectEntry entry) =>
        entry.OneTime || (!entry.IsExpression && !entry.ReadLength && entry.Steps.Length == 1 &&
            entry.TwoWay == WpfNativeDirectBindingPlanner.TwoWayKind.None &&
            entry.TargetPropertyName == "Text" &&
            entry.TargetOwnerType.ToDisplayString() == "System.Windows.Controls.TextBlock");

    internal const string DispatchProfiler = "global::TypedXaml.Wpf.Diagnostics.BindingProfiler.Dispatch";

    private static void EmitObservation(StringBuilder sb, string name, bool profiling = false)
    {
        // All profiling code is emitted conditionally. In particular, release
        // callbacks retain their original state, identity and allocation costs.
        var arrival = profiling ? ", arrival" : "";
        var stamp = profiling ? ", long arrival" : "";
        var arrive = profiling ? $"var arrival = {DispatchProfiler}.Arrive();" : "";
        var merged = profiling ? $"{{ {DispatchProfiler}.Merge(arrival); return; }}" : "return;";
        var workerPost = !profiling ? "" : $$"""
                private void PostWorker(global::System.Windows.Threading.DispatcherOperationCallback callback, object state,
                    long arrival, global::System.Action? cancel = null)
                {
                    {{DispatchProfiler}}.Schedule(dispatcher, deliver =>
                    {
                        {{DispatchProfiler}}.Finish(arrival, deliver && target is not null);
                        if (deliver) callback(state);
                        else cancel?.Invoke();
                    }, preserveOnThrow: arrival);
                }
            """;
        var textPost = profiling ? "PostWorker(TextRefresh.Deliver, current, arrival, current.Retire);" : """
            global::System.Windows.Threading.DispatcherOperation operation;
                        try
                        {
                            operation = dispatcher.BeginInvoke(global::System.Windows.Threading.DispatcherPriority.Normal, TextRefresh.Deliver, current);
                        }
                        catch
                        {
                            current.Retire();
                            throw;
                        }
                        operation.Aborted += current.Aborted;
                        if (operation.Status == global::System.Windows.Threading.DispatcherOperationStatus.Aborted)
                            current.Retire();
            """;
        // A view can be constructed, bound and discarded without ever receiving Unloaded.
        // Keep disconnected subscriptions weak. Connected views can detach via SourceChanged even before Loaded.
        // Each delivery retains its own registration, even when A -> B -> A reuses the same source.
        sb.AppendLine($$"""
            internal sealed class {{name}} : global::System.Windows.IWeakEventListener
            {
                private volatile global::System.ComponentModel.INotifyPropertyChanged? source;
                internal global::System.ComponentModel.INotifyPropertyChanged? Source => source;
                private readonly global::System.Windows.Threading.Dispatcher dispatcher;
                private volatile object? target;
                private readonly BindingQueue queue;
                private global::System.ComponentModel.PropertyChangedEventHandler? changed;

            {{workerPost}}
            #if !{{SharedDispatcherQueueSymbol}}
                private volatile global::System.Windows.Threading.DispatcherOperationCallback? deliver;
            #else
                private readonly SharedQueue sharedQueue;
                private long pendingMask;
                private long uiPendingMask;

                internal readonly struct BatchScope : global::System.IDisposable
                {
                    private readonly SharedQueue? queue;
                    private readonly long epoch;
                    private readonly int depth;

                    internal BatchScope(SharedQueue queue, long epoch, int depth)
                    {
                        this.queue = queue;
                        this.epoch = epoch;
                        this.depth = depth;
                    }

                    public void Dispose()
                    {
                        if (queue != null) queue.EndBatch(epoch, depth);
                    }
                }

                internal static BatchScope BeginBatch(global::System.Windows.Threading.Dispatcher dispatcher) =>
                    SharedQueue.BeginBatch(dispatcher);

                // Grid cells and compiled templates keep their own lifecycle tokens.
                // Cancellation must retire their reservation without reading a recycled row.
                internal interface IUiBatchTarget
                {
                    void CompleteBatch(int token, bool deliver);
                }

                // Retain only the weak cell or trigger adapter. Each reservation carries a token so
                // unloading and recycling cannot consume a newer row's pending update.
                internal abstract class QueueTarget
                {
                    private readonly SharedQueue queue;
                    protected QueueTarget(global::System.Windows.Threading.Dispatcher dispatcher) => queue = SharedQueue.For(dispatcher);
                    internal void Post(global::System.Windows.Threading.Dispatcher dispatcher, int token{{stamp}}) =>
                        queue.PostTarget(dispatcher, this, token{{arrival}});
                    internal abstract void Complete(int token, bool deliver{{stamp}});
                }

                private readonly struct WorkItem
                {
                    internal readonly object Owner;
                    internal readonly int Route;
                    internal readonly global::System.ComponentModel.PropertyChangedEventArgs? Raw;
                    internal readonly global::System.Threading.ExecutionContext? Context;
                    {{(profiling ? "internal readonly long Arrival;" : "")}}

                    internal WorkItem(object owner, int route, global::System.ComponentModel.PropertyChangedEventArgs? raw{{stamp}})
                    {
                        Owner = owner;
                        Route = route;
                        Raw = raw;
                        {{(profiling ? "Arrival = arrival;" : "")}}
                        Context = global::System.Threading.ExecutionContext.Capture();
                    }

                    internal void Deliver()
                    {
                        if (Owner is {{name}} observation)
                        {
                            {{(profiling ? DispatchProfiler + ".Finish(Arrival, observation.target is not null);" : "")}}
                            if (Raw is not null) observation.DeliverRaw(Raw);
                            else observation.Deliver(Route);
                        }
                        else ((QueueTarget)Owner).Complete(Route, true{{(profiling ? ", Arrival" : "")}});
                    }
                }

                // Experimental opt-in: coalesce Dispatcher.BeginInvoke calls AND per-observation
                // route bursts across all observations sharing a Dispatcher.
                internal sealed class SharedQueue
                {
                    private static readonly global::System.Runtime.CompilerServices.ConditionalWeakTable<global::System.Windows.Threading.Dispatcher, SharedQueue> Queues = new();

                    private readonly struct UiItem
                    {
                        internal readonly object Owner;
                        internal readonly int Route;
                        internal readonly global::System.ComponentModel.PropertyChangedEventArgs? Raw;

                        internal UiItem(object owner, int route, global::System.ComponentModel.PropertyChangedEventArgs? raw)
                        {
                            Owner = owner;
                            Route = route;
                            Raw = raw;
                        }
                    }

                    private sealed class DrainRun
                    {
                        internal readonly SharedQueue Owner;
                        internal readonly global::System.EventHandler Aborted;
                        internal int Claimed;
                        private WorkItem current;
                        private global::System.Threading.SynchronizationContext? uiContext;
                        private global::System.Globalization.CultureInfo? culture;
                        private global::System.Globalization.CultureInfo? uiCulture;

                        internal DrainRun(SharedQueue owner, int retriesRemaining)
                        {
                            Owner = owner;
                            Aborted = (_, _) => owner.OnAborted(this, retriesRemaining);
                        }

                        internal static readonly global::System.Windows.Threading.DispatcherOperationCallback Callback = static state =>
                        {
                            var run = (DrainRun)state;
                            run.Owner.Drain(run);
                            return null!;
                        };

                        private void CaptureCultures()
                        {
                            culture = global::System.Globalization.CultureInfo.CurrentCulture;
                            uiCulture = global::System.Globalization.CultureInfo.CurrentUICulture;
                        }

                        private void ApplyCultures()
                        {
                            if (!ReferenceEquals(global::System.Globalization.CultureInfo.CurrentCulture, culture))
                                global::System.Globalization.CultureInfo.CurrentCulture = culture!;
                            if (!ReferenceEquals(global::System.Globalization.CultureInfo.CurrentUICulture, uiCulture))
                                global::System.Globalization.CultureInfo.CurrentUICulture = uiCulture!;
                        }

                        // Like WPF, start with the UI cultures and propagate changes
                        // made by the callback back to the dispatcher, even on failure.
                        private static readonly global::System.Threading.ContextCallback Apply = static state =>
                        {
                            var run = (DrainRun)state!;
                            if (!ReferenceEquals(global::System.Threading.SynchronizationContext.Current, run.uiContext))
                                global::System.Threading.SynchronizationContext.SetSynchronizationContext(run.uiContext);
                            run.ApplyCultures();
                            try { run.current.Deliver(); }
                            finally { run.CaptureCultures(); }
                        };

                        internal void Invoke(WorkItem item)
                        {
                            // A producer suppressing context flow gets the dispatcher's context.
                            var context = item.Context ?? global::System.Threading.ExecutionContext.Capture();
                            if (context is null) { item.Deliver(); return; }
                            current = item;
                            uiContext = global::System.Threading.SynchronizationContext.Current;
                            CaptureCultures();
                            try { global::System.Threading.ExecutionContext.Run(context, Apply, this); }
                            finally
                            {
                                current = default;
                                uiContext = null;
                                ApplyCultures();
                                culture = uiCulture = null;
                            }
                        }
                    }

                    private readonly global::System.WeakReference<global::System.Windows.Threading.Dispatcher> ownerDispatcher;
                    private readonly global::System.Collections.Concurrent.ConcurrentQueue<WorkItem> items = new();
                    private DrainRun? activeRun;
                    private int drainDepth;
                    private int batchDepth;
                    private long batchEpoch;
                    private long[]? scopes;
                    private global::System.Collections.Generic.HashSet<({{name}}, int)>? wideRoutes;
                    [global::System.ThreadStatic] private static SharedQueue? activeBatch;
                    private bool flushing;
                    private UiItem[]? batchItems;
                    private int batchHead;
                    private int batchTail;

                    private SharedQueue(global::System.Windows.Threading.Dispatcher dispatcher) =>
                        ownerDispatcher = new(dispatcher);

                    internal static SharedQueue For(global::System.Windows.Threading.Dispatcher dispatcher) =>
                        Queues.GetValue(dispatcher, static d => new SharedQueue(d));

                    internal bool IsBatching => batchDepth > 0;

                    // Only accessed on the owning UI thread. No dispatcher table lookup on
                    // the normal synchronous cell path when the app hasn't opened a scope.
                    internal static bool IsBatchActive => activeBatch != null;

                    internal static void EnqueueUiTarget(IUiBatchTarget target, int token) =>
                        activeBatch!.AppendBatchItem(new UiItem(target, token, null));

                    internal static BatchScope BeginBatch(global::System.Windows.Threading.Dispatcher dispatcher)
                    {
                        if (dispatcher == null) throw new global::System.ArgumentNullException(nameof(dispatcher));
                        dispatcher.VerifyAccess();
                        if (dispatcher.HasShutdownStarted) return default(BatchScope);
                        return For(dispatcher).EnterBatch();
                    }

                    private BatchScope EnterBatch()
                    {
                        // A copy of a previously disposed inner struct must not dispose
                        // its successor at the same depth, even in the same outer scope.
                        if (scopes == null) scopes = new long[4];
                        else if (batchDepth == scopes.Length) global::System.Array.Resize(ref scopes, scopes.Length * 2);
                        unchecked { if (++batchEpoch == 0) ++batchEpoch; }
                        scopes[batchDepth++] = batchEpoch;
                        activeBatch = this;
                        return new BatchScope(this, batchEpoch, batchDepth);
                    }

                    internal void EndBatch(long epoch, int depth)
                    {
                        if (ownerDispatcher.TryGetTarget(out var d)) d.VerifyAccess();
                        if (scopes == null || batchDepth < depth || scopes[depth - 1] != epoch) return;
                        scopes[depth - 1] = 0;
                        while (batchDepth > 0 && scopes[batchDepth - 1] == 0) --batchDepth;
                        if (batchDepth != 0) return;
                        activeBatch = null;
                        // A scope opened by a getter adds work to the current drain.
                        // Recursing here makes stack usage proportional to the number of views.
                        if (!flushing) FlushBatch();
                    }

                    internal void EnqueueBatch({{name}} owner, int route, global::System.ComponentModel.PropertyChangedEventArgs? raw)
                    {
                        if (owner.dispatcher.HasShutdownStarted) return;
                        long bit = RouteBit(route);
                        if (bit != 0)
                        {
                            long pending = owner.uiPendingMask;
                            if (pending < 0 || (pending & bit) != 0) return;
                            owner.uiPendingMask = pending | bit;
                        }
                        else if (route >= 63)
                        {
                            // Keep the ordinary observation compact. Only very wide models
                            // need a second set, shared by the dispatcher and reused after flush.
                            if (owner.uiPendingMask < 0) return;
                            wideRoutes ??= new global::System.Collections.Generic.HashSet<({{name}}, int)>();
                            if (!wideRoutes.Add((owner, route))) return;
                        }
                        AppendBatchItem(new UiItem(owner, route, raw));
                    }

                    private void AppendBatchItem(UiItem item)
                    {
                        var buffer = batchItems;
                        if (buffer == null)
                        {
                            buffer = new UiItem[16];
                            batchItems = buffer;
                        }
                        else if (batchTail == buffer.Length)
                        {
                            int count = batchTail - batchHead;
                            if (batchHead > 0 && count <= buffer.Length / 2)
                            {
                                global::System.Array.Copy(buffer, batchHead, buffer, 0, count);
                                global::System.Array.Clear(buffer, count, batchTail - count);
                            }
                            else
                            {
                                var grown = new UiItem[buffer.Length * 2];
                                global::System.Array.Copy(buffer, batchHead, grown, 0, count);
                                buffer = grown;
                                batchItems = buffer;
                            }
                            batchHead = 0;
                            batchTail = count;
                        }
                        buffer[batchTail++] = item;
                    }

                    private void FlushBatch()
                    {
                        if (batchHead >= batchTail) return;
                        flushing = true;
                        try
                        {
                            global::System.Runtime.ExceptionServices.ExceptionDispatchInfo? failure = null;
                            if (!ownerDispatcher.TryGetTarget(out var d) || d.HasShutdownStarted)
                            {
                                ClearBatch();
                                return;
                            }
                            while (batchDepth == 0 && batchHead < batchTail)
                            {
                                if (d.HasShutdownStarted)
                                {
                                    ClearBatch();
                                    break;
                                }
                                var buffer = batchItems;
                                if (buffer == null) break;
                                var item = buffer[batchHead];
                                buffer[batchHead++] = default(UiItem);
                                try { CompleteUiItem(item, true); }
                                catch (global::System.Exception ex) when (ex is not global::System.OutOfMemoryException)
                                {
                                    // One user callback must not drop unrelated pending updates.
                                    failure ??= global::System.Runtime.ExceptionServices.ExceptionDispatchInfo.Capture(ex);
                                }
                            }
                            failure?.Throw();
                        }
                        finally
                        {
                            flushing = false;
                            if (batchHead == batchTail)
                            {
                                batchHead = 0;
                                batchTail = 0;
                            }
                            else if (batchDepth == 0)
                            {
                                ClearBatch();
                            }
                        }
                    }

                    private void ClearBatch()
                    {
                        var buffer = batchItems;
                        if (buffer != null)
                        {
                            while (batchHead < batchTail)
                            {
                                CompleteUiItem(buffer[batchHead], false);
                                buffer[batchHead++] = default(UiItem);
                            }
                        }
                        batchHead = 0;
                        batchTail = 0;
                    }

                    private void CompleteUiItem(UiItem item, bool deliver)
                    {
                        if (item.Owner is not {{name}} observation)
                        {
                            ((IUiBatchTarget)item.Owner).CompleteBatch(item.Route, deliver);
                            return;
                        }
                        if (item.Raw == null)
                        {
                            long pending = observation.uiPendingMask;
                            if (item.Route >= 63) wideRoutes!.Remove((observation, item.Route));
                            else observation.uiPendingMask = pending & ~RouteBit(item.Route);
                            if (pending < 0 && item.Route != BindingQueue.All) return;
                        }
                        if (!deliver || observation.target == null) return;
                        if (item.Raw != null) observation.DeliverRaw(item.Raw);
                        else if (item.Route == BindingQueue.All && observation.queue.BatchEntries > 1)
                        {
                            // A wildcard supersedes explicit notifications. Transfer each
                            // binding once, even when another getter aborts its transfer.
                            global::System.Runtime.ExceptionServices.ExceptionDispatchInfo? failure = null;
                            for (int i = 0; i < observation.queue.BatchEntries && observation.target != null; i++)
                            {
                                try { observation.Deliver(BindingQueue.BatchFirst - i); }
                                catch (global::System.Exception ex) when (ex is not global::System.OutOfMemoryException)
                                {
                                    failure ??= global::System.Runtime.ExceptionServices.ExceptionDispatchInfo.Capture(ex);
                                }
                            }
                            failure?.Throw();
                        }
                        else observation.Deliver(item.Route);
                    }

                    private static long RouteBit(int route) =>
                        route == BindingQueue.All ? long.MinValue : route >= 0 && route < 63 ? 1L << route : 0;

                    private static long UpdateMask(ref long location, long bit, bool add)
                    {
                        while (true)
                        {
                            long observed = global::System.Threading.Volatile.Read(ref location);
                            long next = add ? (observed < 0 ? observed : observed | bit) : observed & ~bit;
                            // Always execute an atomic RMW so prior plain VM writes are visible to Drain.
                            if (global::System.Threading.Interlocked.CompareExchange(ref location, next, observed) == observed)
                                return observed;
                        }
                    }

                    internal void Post({{name}} owner, int route, global::System.ComponentModel.PropertyChangedEventArgs? raw)
                    {
                        {{arrive}}
                        if (owner.dispatcher.HasShutdownStarted) { {{(profiling ? DispatchProfiler + ".Finish(arrival, false); " : "")}}Clear(); return; }
                        // A property keeps its first queued context and reads the current
                        // value. A wildcard covers all ordinary pending property reads.
                        long bit = RouteBit(route);
                        if (bit != 0)
                        {
                            long pending = UpdateMask(ref owner.pendingMask, bit, add: true);
                            if (pending < 0 || (pending & bit) != 0)
                            {
                                {{(profiling ? DispatchProfiler + ".Merge(arrival);" : "")}}
                                if (global::System.Threading.Volatile.Read(ref activeRun) is null)
                                    Schedule(owner.dispatcher, retriesRemaining: 2);
                                return;
                            }
                        }
                        items.Enqueue(new WorkItem(owner, route, raw{{arrival}}));
                        Schedule(owner.dispatcher, retriesRemaining: 2);
                    }

                    internal void PostTarget(global::System.Windows.Threading.Dispatcher dispatcher, QueueTarget target, int token{{stamp}})
                    {
                        if (dispatcher.HasShutdownStarted) { target.Complete(token, false{{arrival}}); Clear(); return; }
                        items.Enqueue(new WorkItem(target, token, null{{arrival}}));
                        Schedule(dispatcher, retriesRemaining: 2);
                    }

                    private void Clear()
                    {
                        while (items.TryDequeue(out var dropped))
                        {
                            if (dropped.Owner is not {{name}} observation)
                            {
                                ((QueueTarget)dropped.Owner).Complete(dropped.Route, false{{(profiling ? ", dropped.Arrival" : "")}});
                                continue;
                            }
                            {{(profiling ? DispatchProfiler + ".Finish(dropped.Arrival, false);" : "")}}
                            long bit = RouteBit(dropped.Route);
                            if (bit != 0) UpdateMask(ref observation.pendingMask, bit, add: false);
                        }
                    }

                    private void Schedule(global::System.Windows.Threading.Dispatcher dispatcher, int retriesRemaining)
                    {
                        // Full fence prevents StoreLoad reordering between ConcurrentQueue.Enqueue and activeRun read.
                        global::System.Threading.Thread.MemoryBarrier();
                        if (global::System.Threading.Volatile.Read(ref activeRun) is not null) return;
                        var next = new DrainRun(this, retriesRemaining);
                        if (global::System.Threading.Interlocked.CompareExchange(ref activeRun, next, null) is not null) return;
                        if (dispatcher.HasShutdownStarted)
                        {
                            global::System.Threading.Interlocked.CompareExchange(ref activeRun, null, next);
                            Clear();
                            return;
                        }
                        global::System.Windows.Threading.DispatcherOperation operation;
                        try
                        {
                            // No producer owns the shared drain, including retries and continuations.
                            {{(profiling ? DispatchProfiler + ".Post();" : "")}}
                            if (global::System.Threading.ExecutionContext.IsFlowSuppressed())
                                operation = dispatcher.BeginInvoke(global::System.Windows.Threading.DispatcherPriority.Normal, DrainRun.Callback, next);
                            else
                                using (global::System.Threading.ExecutionContext.SuppressFlow())
                                    operation = dispatcher.BeginInvoke(global::System.Windows.Threading.DispatcherPriority.Normal, DrainRun.Callback, next);
                        }
                        catch
                        {
                            // An OperationPosted hook can enqueue other targets, then throw before
                            // the abort handler is attached. Retire this failed wakeup.
                            OnAborted(next, retriesRemaining: 0, postFailed: true);
                            throw;
                        }
                        operation.Aborted += next.Aborted;
                        if (operation.Status == global::System.Windows.Threading.DispatcherOperationStatus.Aborted)
                            OnAborted(next, retriesRemaining);
                    }

                    private void OnAborted(DrainRun run, int retriesRemaining, bool postFailed = false)
                    {
                        // BeginInvoke can throw after the callback has already started running.
                        // Only the winner can drain or cancel this reservation.
                        // Keep the gate until terminal cancellation has discarded its entries.
                        if (global::System.Threading.Interlocked.Exchange(ref run.Claimed, 1) != 0 ||
                            global::System.Threading.Volatile.Read(ref activeRun) != run) return;
                        bool stopped = !ownerDispatcher.TryGetTarget(out var d) || d.HasShutdownStarted;
                        // A nested post can fail while a previous drain still owns accepted
                        // work. Let that drain finish rather than canceling its remaining items.
                        bool handoff = postFailed && global::System.Threading.Volatile.Read(ref drainDepth) != 0;
                        if (stopped || (retriesRemaining == 0 && !handoff)) Clear();
                        global::System.Threading.Interlocked.CompareExchange(ref activeRun, null, run);
                        // Recheck after releasing the gate in case the last drain has exited
                        // or new items arrived during cancellation.
                        if (stopped || items.IsEmpty || (handoff && global::System.Threading.Volatile.Read(ref drainDepth) != 0)) return;
                        try { Schedule(d!, retriesRemaining == 0 ? 2 : retriesRemaining - 1); }
                        catch { }
                    }

                    private void Drain(DrainRun run)
                    {
                        if (global::System.Threading.Interlocked.Exchange(ref run.Claimed, 1) != 0) return;
                        // Release the gate before invoking user code so nested DispatcherFrames
                        // (e.g. ShowDialog) never freeze or deadlock subsequent worker updates.
                        global::System.Threading.Interlocked.Increment(ref drainDepth);
                        global::System.Threading.Interlocked.CompareExchange(ref activeRun, null, run);
                        try
                        {
                            int processed = 0;
                            while (processed < 256 && items.TryDequeue(out var item))
                            {
                                processed++;
                                if (item.Owner is not {{name}} observation)
                                {
                                    run.Invoke(item);
                                    continue;
                                }
                                long bit = RouteBit(item.Route);
                                if (bit != 0)
                                {
                                    long pending = UpdateMask(ref observation.pendingMask, bit, add: false);
                                    if (pending < 0 && item.Route != BindingQueue.All) {{(profiling ? "{ " + DispatchProfiler + ".Merge(item.Arrival); continue; }" : "continue;")}}
                                }
                                if (observation.target is not null) run.Invoke(item);
                                {{(profiling ? "else " + DispatchProfiler + ".Finish(item.Arrival, false);" : "")}}
                            }
                        }
                        finally
                        {
                            global::System.Threading.Interlocked.Decrement(ref drainDepth);
                            if (!items.IsEmpty)
                            {
                                if (!ownerDispatcher.TryGetTarget(out var d) || d.HasShutdownStarted) Clear();
                                else
                                {
                                    try { Schedule(d, retriesRemaining: 1); }
                                    catch { }
                                }
                            }
                        }
                    }
                }
            #endif

            #if {{BatchWorkerTextSymbol}} && !{{SharedDispatcherQueueSymbol}}
                internal bool BatchWorkerText { get; set; }
                private TextRefresh? refresh;

                // Every eligible notification has the same immutable name. A UI change,
                // wildcard or custom event starts a new run, independent of earlier posts.
                // State: 0 = idle, 1 = queued, 2 = retired (never resurrected).
                private sealed class TextRefresh
                {
                    private readonly {{name}} owner;
                    internal int State;
                    internal readonly global::System.EventHandler Aborted;

                    internal TextRefresh({{name}} owner)
                    {
                        this.owner = owner;
                        Aborted = (_, _) => Retire();
                    }

                    internal void Retire()
                    {
                        global::System.Threading.Interlocked.Exchange(ref State, 2);
                        global::System.Threading.Interlocked.CompareExchange(ref owner.refresh, null, this);
                    }

                    internal static readonly global::System.Windows.Threading.DispatcherOperationCallback Deliver = static state =>
                    {
                        var text = (TextRefresh)state;
                        // A worker racing the getter must be able to schedule the next read.
                        // Only return to idle if this run has not been retired.
                        global::System.Threading.Interlocked.CompareExchange(ref text.State, 0, 1);
                        return text.owner.Deliver(0);
                    };
                }

                private void QueueText()
                {
                    {{arrive}}
                    while (true)
                    {
                        var current = global::System.Threading.Volatile.Read(ref refresh);
                        if (current is null)
                        {
                            var next = new TextRefresh(this);
                            current = global::System.Threading.Interlocked.CompareExchange(ref refresh, next, null) ?? next;
                        }
                        var previous = global::System.Threading.Interlocked.CompareExchange(ref current.State, 1, 0);
                        if (previous == 1) {{merged}}
                        if (previous == 2)
                        {
                            global::System.Threading.Interlocked.CompareExchange(ref refresh, null, current);
                            continue;
                        }
                        // A dispatcher hook can abort the operation before BeginInvoke returns.
                        // Retire only this run, even if both checks observe the cancellation.
                        {{textPost}}
                        return;
                    }
                }
            #endif

                // Every registration has a single recipient. Keep WPF's weak listener
                // cleanup, but skip its per-notification listener list and lookup.
                private sealed class Pending
                {
                    private readonly global::System.WeakReference<global::System.Windows.IWeakEventListener> recipient;
                    internal readonly global::System.ComponentModel.INotifyPropertyChanged Source;
                    internal readonly global::System.ComponentModel.PropertyChangedEventHandler Handler;
                    internal Pending({{name}} target)
                    {
                        Source = target.Source!;
                        recipient = new(target);
                        Handler = Forward;
                    }

                    private void Forward(object? sender, global::System.ComponentModel.PropertyChangedEventArgs e)
                    {
                        if (recipient.TryGetTarget(out var target)) target.ReceiveWeakEvent(typeof(PendingManager), sender!, e);
                    }
                }

                private sealed class PendingManager : global::System.Windows.WeakEventManager
                {
                    internal static PendingManager Current
                    {
                        get
                        {
                            if (GetCurrentManager(typeof(PendingManager)) is PendingManager existing) return existing;
                            var manager = new PendingManager();
                            SetCurrentManager(typeof(PendingManager), manager);
                            return manager;
                        }
                    }

                    internal void Add(Pending link, {{name}} target) => ProtectedAddListener(link, target);
                    internal void Remove(Pending link, {{name}} target) => ProtectedRemoveListener(link, target);
                    protected override void StartListening(object source)
                    {
                        var link = (Pending)source;
                        link.Source.PropertyChanged += link.Handler;
                    }
                    protected override void StopListening(object source)
                    {
                        var link = (Pending)source;
                        link.Source.PropertyChanged -= link.Handler;
                    }
                }

                // WPF owns ordering, priority, cancellation and execution context. The queue
                // shares the route for each property across all instances of this binding site.
                // A dispatcher slot carries its own registration, never an index into a second FIFO.
                internal sealed class BindingQueue
                {
                    internal const int All = -2;
                    internal delegate void Delivery(object target, {{name}} sender, int route,
                        global::System.ComponentModel.PropertyChangedEventArgs? args);
                    internal readonly Delivery Apply;
            #if {{SharedDispatcherQueueSymbol}}
                    internal global::System.Func<int, bool>? ApplyImmediately { get; set; }
                    // Non-negative routes index property names. Negative batch routes
                    // index transfers so a multi-input expression is refreshed only once.
                    internal const int BatchFirst = -3;
                    internal int BatchEntries { get; set; }
            #endif
                    private readonly string? single;
                    private readonly global::System.Func<string, int>? indexOf;
                    private readonly global::System.Windows.Threading.DispatcherOperationCallback?[]? callbacks;
                    private static readonly global::System.Windows.Threading.DispatcherOperationCallback First = static state => (({{name}})state).Deliver(0);
                    private static readonly global::System.Windows.Threading.DispatcherOperationCallback Refresh = static state => (({{name}})state).Deliver(All);

                    internal BindingQueue(string name, Delivery apply)
                    {
                        single = name;
                        Apply = apply;
                    }

                    internal BindingQueue(int count, global::System.Func<string, int> indexOf, Delivery apply)
                    {
                        this.indexOf = indexOf;
                        if (count > 1) callbacks = new global::System.Windows.Threading.DispatcherOperationCallback?[count - 1];
                        Apply = apply;
                    }

                    internal int Match(string? name)
                    {
                        if (string.IsNullOrEmpty(name)) return All;
                        if (single != null) return string.Equals(name, single, global::System.StringComparison.OrdinalIgnoreCase) ? 0 : -1;
                        return indexOf!(name);
                    }

                    internal void Enqueue({{name}} owner, int route)
                    {
                        var callback = route == 0 ? First : route == All ? Refresh : ForRoute(route);
                        {{(profiling ? "owner.PostWorker(callback, owner, " + DispatchProfiler + ".Arrive());" : "owner.dispatcher.BeginInvoke(global::System.Windows.Threading.DispatcherPriority.Normal, callback, owner);")}}
                    }

                    private global::System.Windows.Threading.DispatcherOperationCallback ForRoute(int route)
                    {
                        ref var slot = ref callbacks![route - 1];
                        var callback = global::System.Threading.Volatile.Read(ref slot);
                        if (callback != null) return callback;
                        callback = Create(route);
                        return global::System.Threading.Interlocked.CompareExchange(ref slot, callback, null) ?? callback;
                    }

                    private static global::System.Windows.Threading.DispatcherOperationCallback Create(int route) =>
                        state => (({{name}})state).Deliver(route);
                }

                internal {{name}}(global::System.Windows.FrameworkElement view,
                    global::System.ComponentModel.INotifyPropertyChanged source,
                    object target, BindingQueue queue)
                {
                    this.source = source;
                    dispatcher = view.Dispatcher;
                    this.target = target;
                    this.queue = queue;
            #if {{SharedDispatcherQueueSymbol}}
                    sharedQueue = SharedQueue.For(dispatcher);
            #endif
                }

                bool global::System.Windows.IWeakEventListener.ReceiveWeakEvent(global::System.Type managerType, object sender, global::System.EventArgs e)
                {
                    if (managerType != typeof(PendingManager) || e is not global::System.ComponentModel.PropertyChangedEventArgs args) return false;
                    Changed(sender, args);
                    return true;
                }

                internal void Connect(global::System.Windows.FrameworkElement view)
                {
                    if (view.IsLoaded || global::System.Windows.PresentationSource.FromVisual(view) is not null)
                        Connect(Changed);
                    else
                    {
                        Connect(new Pending(this).Handler);
                        // The add accessor can pump Loaded before returning.
                        if (view.IsLoaded) Mount();
                    }
                }

                // Store only the active handler. It targets either this observation
                // or a weak proxy, never both. Publish it after user add accessors.
                private void Connect(global::System.ComponentModel.PropertyChangedEventHandler handler)
                {
                    // An add accessor can replace the model before it returns.
                    if (Source is not { } source) return;
                    bool added = false;
                    try
                    {
                        if (handler.Target is Pending link) PendingManager.Current.Add(link, this);
                        else source.PropertyChanged += handler;
                        added = true;
                    }
                    finally
                    {
                        if (added)
                        {
                            if (Source is null) Remove(source, handler);
                            else changed = handler;
                        }
                    }
                }

                internal void Mount()
                {
                    if (changed?.Target is not Pending link) return;
                    changed = null;
                    PendingManager.Current.Remove(link, this);
                    if (target is not null) Connect(Changed);
                }

                // A remove accessor may install a different binding before it returns.
                internal static void Disconnect(ref {{name}}? slot)
                {
                    var old = slot;
                    slot = null;
                    old?.Detach();
                }

                internal void Detach()
                {
                    target = null;
                    // A delayed dispatcher operation retains the registration. Release
                    // the old model now, even if that operation remains inactive.
                    if (source is not { } current) return;
                    source = null;
                    if (changed is not { } handler) return;
                    changed = null;
                    Remove(current, handler);
                }

                private void Remove(global::System.ComponentModel.INotifyPropertyChanged source,
                    global::System.ComponentModel.PropertyChangedEventHandler handler)
                {
                    if (handler.Target is Pending link) PendingManager.Current.Remove(link, this);
                    else source.PropertyChanged -= handler;
                }

                private void Changed(object? sender, global::System.ComponentModel.PropertyChangedEventArgs e)
                {
                    if (!ReferenceEquals(sender, Source)) return;
                    // Handlers use the registration identity to reject retired deliveries.
                    if (dispatcher.CheckAccess())
                    {
            #if {{SharedDispatcherQueueSymbol}}
                        if (sharedQueue.IsBatching)
                        {
                            EnqueueUi(e);
                            return;
                        }
            #elif {{BatchWorkerTextSymbol}}
                        if (BatchWorkerText) global::System.Threading.Interlocked.Exchange(ref refresh, null);
            #endif
                        DeliverRaw(e);
                        return;
                    }

                    // A producer may have captured this handler before Detach.
                    if (target is null) return;
                    if (e.GetType() != typeof(global::System.ComponentModel.PropertyChangedEventArgs))
                    {
                        // A virtual PropertyName can execute user code. Read it on the UI thread.
            #if {{BatchWorkerTextSymbol}} && !{{SharedDispatcherQueueSymbol}}
                        if (BatchWorkerText) global::System.Threading.Interlocked.Exchange(ref refresh, null);
            #endif
            #if {{SharedDispatcherQueueSymbol}}
                        sharedQueue.Post(this, -1, e);
            #else
                        {{(profiling ? "PostWorker(deliver ??= DeliverRaw, e, " + DispatchProfiler + ".Arrive());" : "dispatcher.BeginInvoke(global::System.Windows.Threading.DispatcherPriority.Normal, deliver ??= DeliverRaw, e);")}}
            #endif
                        return;
                    }

                    int route = queue.Match(e.PropertyName);
                    if (route == -1) return;
            #if {{SharedDispatcherQueueSymbol}}
                    sharedQueue.Post(this, route, null);
            #else
            #if {{BatchWorkerTextSymbol}}
                    if (BatchWorkerText)
                    {
                        if (route == 0) { QueueText(); return; }
                        global::System.Threading.Interlocked.Exchange(ref refresh, null);
                    }
            #endif
                    queue.Enqueue(this, route);
            #endif
                }

                // Resolve the recipient only at delivery, so even A -> B -> A retires old work.
            #if {{SharedDispatcherQueueSymbol}}
                private void EnqueueUi(global::System.ComponentModel.PropertyChangedEventArgs e)
                {
                    if (target == null) return;
                    if (e.GetType() != typeof(global::System.ComponentModel.PropertyChangedEventArgs))
                    {
                        if (queue.ApplyImmediately != null) { DeliverRaw(e); return; }
                        sharedQueue.EnqueueBatch(this, -1, e);
                        return;
                    }
                    int route = queue.Match(e.PropertyName);
                    if (route == -1) return;
                    if (queue.ApplyImmediately?.Invoke(route) == true) { Deliver(route); return; }
                    sharedQueue.EnqueueBatch(this, route, null);
                }
            #endif

                private object Deliver(int route)
                {
                    if (target is { } current) queue.Apply(current, this, route, null);
                    return null!;
                }

                private object DeliverRaw(object state)
                {
                    if (target is { } current) queue.Apply(current, this, -1, (global::System.ComponentModel.PropertyChangedEventArgs)state);
                    return null!;
                }
            }
            """);
    }

    // Whole numbers use the culture for a minus sign only. They read it once per update, without an observer.
    internal static bool FollowsLanguage(WpfNativeDirectBindingPlanner.DirectEntry entry)
    {
        if (entry.FormatNumber) return true;
        if (entry.OneTime || !IsFrameworkElementOrContent(entry.TargetOwnerType)) return false;
        if (entry.ExpressionFollowsLanguage) return true;
        if (entry.TargetPropertyType.SpecialType != SpecialType.System_String) return false;
        var type = entry.IsExpression ? entry.ExpressionResultType : entry.Steps[entry.Steps.Length - 1].PropertyType;
        if (type is INamedTypeSymbol { OriginalDefinition.SpecialType: SpecialType.System_Nullable_T } nullable) type = nullable.TypeArguments[0];
        return entry.StringFormat is not null && type?.SpecialType != SpecialType.System_String ||
            WpfExpressionBinding.IsLanguageSensitiveType(type);
    }

    private static bool IsFrameworkElementOrContent(INamedTypeSymbol type)
    {
        for (var current = type; current is not null; current = current.BaseType)
            if (current.ToDisplayString() is "System.Windows.FrameworkElement" or "System.Windows.FrameworkContentElement") return true;
        return false;
    }

    // A notifying row is already retained by its last hop subscription.
    private static bool NeedsWriteOwner(WpfNativeDirectBindingPlanner.DirectEntry entry) =>
        entry.TwoWay != WpfNativeDirectBindingPlanner.TwoWayKind.None && entry.Steps.Length > 1 &&
        !entry.Steps[entry.Steps.Length - 1].Notifies;

    // WPF reads back the accepted text once, after the setter succeeds. A setter can
    // notify before rejecting the edit. Don't let that notification overwrite the input.
    private static bool DeferTextRefresh(WpfNativeDirectBindingPlanner.DirectEntry entry) =>
        entry.TwoWay == WpfNativeDirectBindingPlanner.TwoWayKind.TextBoxPropertyChanged &&
        entry.DebounceMilliseconds == 0 && entry.Steps.Length == 1 && entry.Steps[0].Notifies;

    private static bool IsTwoWayText(WpfNativeDirectBindingPlanner.DirectEntry entry) =>
        entry.TwoWay is WpfNativeDirectBindingPlanner.TwoWayKind.TextBoxPropertyChanged or WpfNativeDirectBindingPlanner.TwoWayKind.TextBoxLostFocus;

    // Derived editors can hide Text or coerce it. Keep their resolved CLR setter.
    private static bool UsesEditorText(WpfNativeDirectBindingPlanner.DirectEntry entry) =>
        IsTwoWayText(entry) && entry.TargetOwnerType.ToDisplayString() == "System.Windows.Controls.TextBox";

    private static bool CanResumeEdit(WpfNativeDirectBindingPlanner.DirectEntry entry) =>
        entry.TwoWay == WpfNativeDirectBindingPlanner.TwoWayKind.TextBoxLostFocus && entry.Steps.Length == 1;

    private static void EmitBinderClass(
        StringBuilder sb,
        string indent,
        string observation,
        string? supportOwner,
        string className,
        string hostTypeName,
        IReadOnlyList<WpfNativeDirectBindingPlanner.DirectEntry> entries,
        bool isTemplate)
    {
        var named = entries.Where(e => e.NamedSource is not null).ToArray();
        if (named.Length > 0)
            entries = entries.Where(e => e.NamedSource is null).ToArray();

        sb.Append(indent).Append("internal static class ").AppendLine(className);
        sb.Append(indent).AppendLine("{");
        sb.Append(indent).AppendLine("    public static readonly global::System.Windows.DependencyProperty AttachProperty =");
        sb.Append(indent).Append("        global::System.Windows.DependencyProperty.RegisterAttached(\"Attach\", typeof(bool), typeof(")
            .Append(className).AppendLine("), new global::System.Windows.PropertyMetadata(false, OnAttachChanged));");
        sb.AppendLine();
        sb.Append(indent).AppendLine("    public static bool GetAttach(global::System.Windows.DependencyObject obj) => (bool)obj.GetValue(AttachProperty);");
        sb.Append(indent).AppendLine("    public static void SetAttach(global::System.Windows.DependencyObject obj, bool value) => obj.SetValue(AttachProperty, value);");
        sb.AppendLine();
        if (entries.Any(e => e.IsConditionalGuard))
        {
            sb.Append(indent).AppendLine("    public static readonly global::System.Windows.DependencyProperty WhenProperty =");
            sb.Append(indent).Append("        global::System.Windows.DependencyProperty.RegisterAttached(\"When\", typeof(bool), typeof(")
                .Append(className).AppendLine("), new global::System.Windows.PropertyMetadata(false));");
            sb.Append(indent).AppendLine("    public static bool GetWhen(global::System.Windows.DependencyObject obj) => (bool)obj.GetValue(WhenProperty);");
            sb.Append(indent).AppendLine("    public static void SetWhen(global::System.Windows.DependencyObject obj, bool value) => obj.SetValue(WhenProperty, value);");
        }
        // Pass 2 resolves the attached property, including its owner, field and
        // accessors. It never mounts a view or executes the change callback.
        if (supportOwner is not null)
        {
            sb.AppendLine("#if " + TemporarySymbol);
            sb.Append(indent).AppendLine("    private static void OnAttachChanged(global::System.Windows.DependencyObject d, global::System.Windows.DependencyPropertyChangedEventArgs e) { }");
            sb.AppendLine("#else");
        }
        if (named.Length > 0)
            EmitNamedText(sb, indent, named);
        sb.Append(indent).AppendLine("    private static void OnAttachChanged(global::System.Windows.DependencyObject d, global::System.Windows.DependencyPropertyChangedEventArgs e)");
        sb.Append(indent).AppendLine("    {");
        sb.Append(indent).Append("        if (d is not ").Append(hostTypeName).AppendLine(" view) return;");
        if (named.Length > 0)
            sb.Append(indent).AppendLine("        ToggleNamedText(view, (bool)e.NewValue);");
        if (entries.Count > 0)
        {
            sb.Append(indent).AppendLine("        if ((bool)e.NewValue && view.GetValue(SessionProperty) is null)");
            sb.Append(indent).AppendLine("            view.SetValue(SessionProperty, new Session(view));");
        }
        sb.Append(indent).AppendLine("    }");
        sb.AppendLine();
        if (entries.Count == 0)
        {
            if (supportOwner is not null) sb.AppendLine("#endif");
            sb.Append(indent).AppendLine("}");
            return;
        }

        var sourceType = entries[0].SourceType;
        var sourceTypeName = sourceType.ToDisplayString(SymbolDisplayFormat.FullyQualifiedFormat);
        var isSelfComponent = !isTemplate && sourceType.GetAttributes().Any(a => a.AttributeClass?.ToDisplayString() == "TypedXaml.Wpf.ComponentAttribute");
        var hasAnyOneWay = entries.Any(e => !e.OneTime);
        var observed = entries
            .Select((entry, index) => (entry, index))
            .Where(x => !x.entry.OneTime)
            .SelectMany(x => x.entry.IsExpression
                ? x.entry.ExpressionObservedProperties.Distinct(StringComparer.OrdinalIgnoreCase).Select(prop => (Prop: prop, Index: x.index))
                : new[] { (Prop: x.entry.Steps[0].PropertyName, Index: x.index) })
            .GroupBy(x => x.Prop, StringComparer.OrdinalIgnoreCase).ToArray();
        var hasAnyTwoWay = entries.Any(e => e.TwoWay != WpfNativeDirectBindingPlanner.TwoWayKind.None);
        var batchEntries = hasAnyTwoWay ? 0 : entries.Count(e => !e.OneTime);
        // Replacing a selector's items can write back null or -1. Update the list
        // synchronously so this write cannot erase a later choice in the same batch.
        var twoWaySelectors = new HashSet<string>(entries
            .Where(e => e.TwoWay is WpfNativeDirectBindingPlanner.TwoWayKind.SelectorSelectedIndex
                or WpfNativeDirectBindingPlanner.TwoWayKind.SelectorSelectedItem
                or WpfNativeDirectBindingPlanner.TwoWayKind.SelectorSelectedValue)
            .Select(e => e.ElementName), StringComparer.Ordinal);

        var elementFields = new Dictionary<string, (string FieldName, string TypeName)>(StringComparer.Ordinal);
        foreach (var entry in entries)
        {
            if (!elementFields.ContainsKey(entry.ElementName))
                elementFields[entry.ElementName] = ("_el_" + elementFields.Count,
                    entry.TargetOwnerType.ToDisplayString(SymbolDisplayFormat.FullyQualifiedFormat));
        }

        sb.Append(indent).AppendLine("    private static readonly global::System.Windows.DependencyProperty SessionProperty =");
        sb.Append(indent).Append("        global::System.Windows.DependencyProperty.RegisterAttached(\"Session\", typeof(Session), typeof(")
            .Append(className).AppendLine("));");
        sb.AppendLine();

        if (supportOwner is null)
            EmitSessionBase(sb, GetSupport(entries), shared: false, observation: observation);
        sb.Append(indent).Append("    private sealed class Session : ");
        if (supportOwner is not null) sb.Append(supportOwner).Append('.');
        sb.AppendLine("DirectSession");
        sb.Append(indent).AppendLine("    {");
        foreach (var kv in elementFields)
            sb.Append(indent).Append("        private ").Append(kv.Value.TypeName).Append("? ").Append(kv.Value.FieldName).AppendLine(";");
        sb.Append(indent).Append("        private ").Append(sourceTypeName).AppendLine("? source;");
        if (entries.Any(UsesEditorText))
            sb.Append(indent).AppendLine("        private global::System.Windows.PropertyPath? editorTextPath;");
        if (hasAnyTwoWay)
            sb.Append(indent).AppendLine("        private bool emptyContext;");
        var hasSnapshot = entries.Any(e => e.OneTime || CanResumeEdit(e));
        if (hasSnapshot)
            sb.Append(indent).AppendLine("        private global::System.WeakReference<object>? snapshotSource;");
        if (hasAnyOneWay)
        {
            sb.Append(indent).Append("        private ").Append(observation).AppendLine("? inpc;");
            EmitBindingQueue(sb, indent + "        ", observation, "sourceQueue", "OnSourcePropertyChanged",
                observed.Select(group => group.Key).ToArray(),
                hasAnyTwoWay
                    ? observed.Select((group, index) => (group, index))
                        .Where(pair => pair.group.Any(item => RequiresSynchronousUpdate(entries[item.Index], twoWaySelectors)))
                        .Select(pair => pair.index).ToArray()
                    : null, batchEntries);
            sb.Append(indent).AppendLine("        private int bindVersion;");
        }
        if (hasAnyTwoWay)
        {
            // A target change may synchronously edit a different control. Suppress
            // only feedback from this target, including its paired selector properties.
            foreach (var name in entries.Where(e => e.TwoWay != WpfNativeDirectBindingPlanner.TwoWayKind.None)
                .Select(e => e.ElementName).Distinct(StringComparer.Ordinal))
                sb.Append(indent).Append("        private bool _writing").Append(elementFields[name].FieldName).AppendLine(";");
            sb.Append(indent).AppendLine("        private bool _twoWayWired;");
        }
        sb.Append(indent).AppendLine("        protected override bool HasSource => source is not null;");
        if (isSelfComponent)
            sb.Append(indent).Append("        protected override bool UsesView => view is ").Append(sourceTypeName).AppendLine(";");

        for (var i = 0; i < entries.Count; i++)
        {
            if (NeedsWriteOwner(entries[i]))
                sb.Append(indent).Append("        private object? _writeOwner_").Append(i).AppendLine(";");
            if (FollowsLanguage(entries[i]))
                sb.Append(indent).Append("        private LanguageObserver? _language_").Append(i).AppendLine(";");
            if (entries[i].TwoWay != WpfNativeDirectBindingPlanner.TwoWayKind.None && entries[i].DebounceMilliseconds > 0)
            {
                sb.Append(indent).Append("        private global::System.Windows.Threading.DispatcherTimer? _debounce_").Append(i).AppendLine(";");
                sb.Append(indent).Append("        private bool _paused_").Append(i).AppendLine(";");
            }
            if (entries[i].TwoWay == WpfNativeDirectBindingPlanner.TwoWayKind.TextBoxLostFocus)
                sb.Append(indent).Append("        private bool _edited_").Append(i).AppendLine(";");
            if (DeferTextRefresh(entries[i]))
                sb.Append(indent).Append("        private int? _commitVersion_").Append(i).AppendLine(";");
            if (CanResumeEdit(entries[i]))
                sb.Append(indent).Append("        private string? _lastText_").Append(i).AppendLine(";");
        }

        var hopFields = new List<Hop>();
        for (var i = 0; i < entries.Count; i++)
        {
            var entry = entries[i];
            if (entry.OneTime) continue;
            sb.Append(indent).Append("        private int _readVersion_").Append(i).AppendLine(";");
            if (entry.Decision is { Nested: true })
                sb.Append(indent).Append("        private ulong _active_").Append(i).AppendLine(" = ulong.MaxValue;");
            else if (entry.Decision is not null)
                sb.Append(indent).Append("        private bool? _active_").Append(i).AppendLine(";");
            for (var h = 0; h < entry.Steps.Length - 1; h++)
            {
                if (entry.Steps[h].IsValueType) continue;
                var field = $"_hop_{i}_{h}";
                hopFields.Add(new Hop(i, h, field, entry));
                sb.Append(indent).Append("        private ").Append(observation).Append("? ").Append(field).AppendLine(";");
            }
        }

        sb.AppendLine();
        if (entries.Any(e => e.Decision is { Nested: true }))
        {
            sb.Append(indent).AppendLine("        private static bool __txVisit(bool value, ref ulong routes, ulong whenTrue, ulong whenFalse)");
            sb.Append(indent).AppendLine("        {");
            sb.Append(indent).AppendLine("            routes |= value ? whenTrue : whenFalse;");
            sb.Append(indent).AppendLine("            return value;");
            sb.Append(indent).AppendLine("        }");
        }
        sb.Append(indent).Append("        internal Session(").Append(hostTypeName).AppendLine(" view) : base(view) => Start();");
        sb.AppendLine();
        if (entries.Any(IsLayoutScalar))
        {
            sb.Append(indent).AppendLine("        private static bool IsPlainLocalValue(global::System.Windows.DependencyObject target, global::System.Windows.DependencyProperty property) =>");
            sb.Append(indent).AppendLine("            global::System.Windows.DependencyPropertyHelper.GetValueSource(target, property) is");
            sb.Append(indent).AppendLine("                { BaseValueSource: global::System.Windows.BaseValueSource.Local, IsExpression: false, IsAnimated: false, IsCoerced: false, IsCurrent: false } &&");
            sb.Append(indent).AppendLine("            property.GetMetadata(target).CoerceValueCallback is null;");
            sb.AppendLine();
        }
        sb.Append(indent).AppendLine("        protected override void ResolveTargets()");
        sb.Append(indent).AppendLine("        {");
        sb.Append(indent).AppendLine("            if (resolved) return;");
        foreach (var kv in elementFields)
        {
            if (isTemplate)
            {
                sb.Append(indent).Append("            ").Append(kv.Value.FieldName)
                    .Append(" = (view.Name == ").Append(SymbolDisplay.FormatLiteral(kv.Key, true))
                    .Append(" ? view : view.FindName(").Append(SymbolDisplay.FormatLiteral(kv.Key, true))
                    .Append(")) as ").Append(kv.Value.TypeName).AppendLine(";");
            }
            else
            {
                sb.Append(indent).Append("            ").Append(kv.Value.FieldName)
                    .Append(" = view.FindName(").Append(SymbolDisplay.FormatLiteral(kv.Key, true))
                    .Append(") as ").Append(kv.Value.TypeName).AppendLine(";");
            }
        }
        for (var i = 0; i < entries.Count; i++)
        {
            if (!FollowsLanguage(entries[i])) continue;
            var field = elementFields[entries[i].ElementName].FieldName;
            sb.Append(indent).Append("            if (").Append(field).Append(" is not null) _language_").Append(i)
                .Append(" ??= new(").Append(field).Append(", Update_").Append(i).AppendLine(");");
        }
        sb.Append(indent).Append("            resolved = ");
        sb.Append(string.Join(" && ", elementFields.Values.Select(v => v.FieldName + " is not null")));
        sb.AppendLine(";");
        if (hasAnyTwoWay)
            sb.Append(indent).AppendLine("            if (resolved && !_twoWayWired) WireTwoWay();");
        sb.Append(indent).AppendLine("        }");
        sb.AppendLine();

        if (hasAnyOneWay)
        {
            sb.Append(indent).AppendLine("        protected override void Mount()");
            sb.Append(indent).AppendLine("        {");
            sb.Append(indent).AppendLine("            inpc?.Mount();");
            foreach (var hop in hopFields)
                sb.Append(indent).Append("            ").Append(hop.FieldName).AppendLine("?.Mount();");
            sb.Append(indent).AppendLine("        }");
            sb.AppendLine();
        }

        sb.Append(indent).AppendLine("        protected override void BindSource(object? dataContext)");
        sb.Append(indent).AppendLine("        {");
        var hasDebounce = entries.Any(e => e.TwoWay != WpfNativeDirectBindingPlanner.TwoWayKind.None && e.DebounceMilliseconds > 0);
        if (hasAnyOneWay)
        {
            // Saving an edit or removing a listener can synchronously bind a newer context.
            sb.Append(indent).AppendLine("            int version = unchecked(++bindVersion);");
            sb.Append(indent).AppendLine("            Unsubscribe();");
            sb.Append(indent).AppendLine("            if (version != bindVersion) return;");
        }
        else sb.Append(indent).AppendLine("            Unsubscribe();");
        if (hasSnapshot)
            sb.Append(indent).AppendLine("            if (!attached) snapshotSource?.SetTarget(null!);");
        // OneTime values survive a same-model remount. Retire their original
        // observations only when the captured source actually changes.
        if (entries.Any(entry => entry.OneTime && entry.ProfileSite is not null))
        {
            sb.Append(indent).AppendLine("            if (!ReferenceEquals(dataContext, global::System.Windows.Data.BindingOperations.DisconnectedSource) &&");
            sb.Append(indent).AppendLine("                (dataContext is null || snapshotSource is null || !snapshotSource.TryGetTarget(out var __txLast) || !ReferenceEquals(__txLast, dataContext)))");
            sb.Append(indent).AppendLine("            {");
            foreach (var entry in entries)
                if (entry.OneTime && entry.ProfileSite is { } snapshot)
                    sb.Append(indent).Append("                ").Append(snapshot).Append(".Forget(")
                        .Append(elementFields[entry.ElementName].FieldName).AppendLine(");");
            sb.Append(indent).AppendLine("            }");
        }
        if (hasAnyTwoWay)
            sb.Append(indent).AppendLine("            if (dataContext is not null) emptyContext = false;");
        sb.Append(indent).AppendLine("            if (!attached || global::System.Object.ReferenceEquals(dataContext, global::System.Windows.Data.BindingOperations.DisconnectedSource)) return;");
        sb.Append(indent).Append("            if (dataContext is not ").Append(sourceTypeName).AppendLine(" typed)");
        sb.Append(indent).AppendLine("            {");
        sb.Append(indent).AppendLine("                ResolveTargets();");
        sb.Append(indent).AppendLine("                AwaitNames();");
        if (hasSnapshot)
            sb.Append(indent).AppendLine("                snapshotSource?.SetTarget(null!);");
        if (hasAnyTwoWay)
        {
            // Mounting a view again without a model must keep what the user entered, as WPF does.
            sb.Append(indent).AppendLine("                if (emptyContext) return;");
            sb.Append(indent).AppendLine("                emptyContext = resolved && dataContext is null;");
        }
        // Restoring a default can itself attach another model. Leave its edits intact.
        for (var i = 0; i < entries.Count; i++)
        {
            if (hasAnyOneWay && i > 0) sb.Append(indent).AppendLine("                if (version != bindVersion) return;");
            var entry = entries[i];
            sb.Append(indent).AppendLine("                {");
            sb.Append(indent).Append("                    if (").Append(elementFields[entry.ElementName].FieldName).AppendLine(" is { } __target)");
            sb.Append(indent).AppendLine("                    {");
            EmitMissingSource(sb, indent + "                        ", entry);
            sb.Append(indent).AppendLine("                    }");
            sb.Append(indent).AppendLine("                }");
        }
        sb.Append(indent).AppendLine("                return;");
        sb.Append(indent).AppendLine("            }");
        sb.Append(indent).AppendLine("            source = typed;");
        if (hasAnyOneWay)
        {
            sb.Append(indent).AppendLine("            if (dataContext is global::System.ComponentModel.INotifyPropertyChanged notifier)");
            sb.Append(indent).AppendLine("            {");
            sb.Append(indent).AppendLine("                var registration = inpc = new(view, notifier, this, sourceQueue);");
            if (observed.Length == 1 && entries.All(CanBatchWorkerText))
            {
                sb.AppendLine("#if " + BatchWorkerTextSymbol + " && !" + SharedDispatcherQueueSymbol);
                sb.Append(indent).AppendLine("                registration.BatchWorkerText = true;");
                sb.AppendLine("#endif");
            }
            sb.Append(indent).AppendLine("                registration.Connect(view);");
            sb.Append(indent).AppendLine("                if (!ReferenceEquals(inpc, registration)) return;");
            sb.Append(indent).AppendLine("            }");
        }
        sb.Append(indent).AppendLine("            ResolveTargets();");
        sb.Append(indent).AppendLine("            AwaitNames();");
        if (hasSnapshot)
        {
            // Reparenting without a DataContext change must retain the OneTime values.
            sb.Append(indent).AppendLine("            bool refresh = snapshotSource is null || !snapshotSource.TryGetTarget(out var last) || !ReferenceEquals(last, typed);");
            sb.Append(indent).AppendLine("            if (refresh) { if (snapshotSource is null) snapshotSource = new(typed); else snapshotSource.SetTarget(typed); }");
            sb.Append(indent).AppendLine("            UpdateAll(includeOneTime: refresh, reconnecting: !refresh);");
        }
        else
            sb.Append(indent).AppendLine("            UpdateAll();");
        sb.Append(indent).AppendLine("        }");
        sb.AppendLine();

        var sharedHops = EmitSharedHops(sb, indent + "        ", observation, hopFields, entries, twoWaySelectors);
        sb.Append(indent).AppendLine("        protected override void Unsubscribe()");
        sb.Append(indent).AppendLine("        {");
        var hasWriteOwner = entries.Any(NeedsWriteOwner);
        if (hasDebounce || hopFields.Count != 0 || hasWriteOwner)
            sb.Append(indent).AppendLine("            int version = bindVersion;");
        // A pending edit belongs to the model that is about to leave.
        for (var i = 0; i < entries.Count; i++)
            if (entries[i].TwoWay != WpfNativeDirectBindingPlanner.TwoWayKind.None && entries[i].DebounceMilliseconds > 0)
                sb.Append(indent).Append("            if (_debounce_").Append(i).Append(" is { IsEnabled: true } || _paused_").Append(i)
                    .Append(") { _debounce_").Append(i).Append("?.Stop(); _paused_").Append(i).Append(" = false; if (!Dismissed) CommitWrite_").Append(i).AppendLine("(); if (version != bindVersion) return; }");
        sb.Append(indent).AppendLine("            source = null;");
        foreach (var entry in entries)
            if (!entry.OneTime && entry.ProfileSite is { } site)
                sb.Append(indent).Append("            ").Append(site).Append(".Forget(")
                    .Append(elementFields[entry.ElementName].FieldName).AppendLine(");");
        for (var i = 0; i < entries.Count; i++)
            if (entries[i].Decision is { } branch)
                sb.Append(indent).Append("            _active_").Append(i).AppendLine(branch.Nested ? " = ulong.MaxValue;" : " = null;");
        if (hasAnyOneWay)
            sb.Append(indent).Append("            ").Append(observation).AppendLine(".Disconnect(ref inpc);");
        foreach (var hop in hopFields)
        {
            sb.Append(indent).AppendLine("            if (version != bindVersion) return;");
            if (sharedHops != null && sharedHops.TryGetValue(hop.FieldName, out var setter))
                sb.Append(indent).Append("            ").Append(setter).Append("(ref ").Append(hop.FieldName).AppendLine(", null);");
            else
                sb.Append(indent).Append("            ").Append(observation).Append(".Disconnect(ref ").Append(hop.FieldName).AppendLine(");");
        }
        if (hasWriteOwner)
            sb.Append(indent).AppendLine("            if (version != bindVersion) return;");
        for (var i = 0; i < entries.Count; i++)
        {
            if (NeedsWriteOwner(entries[i]))
                sb.Append(indent).Append("            _writeOwner_").Append(i).AppendLine(" = null;");
        }
        sb.Append(indent).AppendLine("        }");
        sb.AppendLine();

        if (hasAnyTwoWay)
        {
            EmitTwoWayWiring(sb, indent, entries, elementFields);
        }

        sb.Append(indent).AppendLine("        protected override void UpdateAll(bool includeOneTime = true, bool reconnecting = false)");
        sb.Append(indent).AppendLine("        {");
        sb.Append(indent).AppendLine("            if (source is null) return;");
        // Rebinding applies both values. Replacing only ItemsSource must instead
        // let the selector write back the resulting selection (often null or -1).
        // A target's change callback can bind a different model and start a new edit.
        // Never let the rest of an older refresh overwrite that edit.
        var checkVersion = hasAnyOneWay && entries.Count > 1;
        if (checkVersion) sb.Append(indent).AppendLine("            int version = bindVersion;");
        bool firstRefresh = true;
        for (var i = 0; i < entries.Count; i++)
            if (entries[i].TargetPropertyName == "ItemsSource")
                EmitRefresh(i, twoWaySelectors.Contains(entries[i].ElementName) ? "(rebinding: true);" : "();");
        for (var i = 0; i < entries.Count; i++)
            if (entries[i].TargetPropertyName != "ItemsSource")
                EmitRefresh(i, CanResumeEdit(entries[i]) ? "(reconnecting);" : "();");

        void EmitRefresh(int index, string arguments)
        {
            if (checkVersion && !firstRefresh) sb.Append(indent).AppendLine("            if (version != bindVersion) return;");
            firstRefresh = false;
            sb.Append(indent).Append(entries[index].OneTime ? "            if (includeOneTime) Update_" : "            Update_")
                .Append(index).AppendLine(arguments);
        }
        sb.Append(indent).AppendLine("        }");
        sb.AppendLine();

        if (hasAnyOneWay)
        {
            sb.Append(indent).AppendLine("        private static void OnSourcePropertyChanged(object target, object sender, int route, global::System.ComponentModel.PropertyChangedEventArgs? args)");
            sb.Append(indent).AppendLine("        {");
            // PropertyName is virtual and can replace the source while it is being read.
            sb.Append(indent).AppendLine("            var session = (Session)target;");
            sb.Append(indent).AppendLine("            if (args != null) route = sourceQueue.Match(args.PropertyName);");
            sb.Append(indent).AppendLine("            if (!ReferenceEquals(sender, session.inpc)) return;");
            sb.Append(indent).AppendLine("            switch (route)");
            sb.Append(indent).AppendLine("            {");
            if (batchEntries > 1)
            {
                sb.AppendLine("#if " + SharedDispatcherQueueSymbol);
                var ordinal = 0;
                foreach (var i in Enumerable.Range(0, entries.Count).Where(i => !entries[i].OneTime)
                             .OrderBy(i => entries[i].TargetPropertyName == "ItemsSource" ? 0 : 1))
                {
                    sb.Append(indent).Append("                case ").Append(observation)
                        .Append(".BindingQueue.BatchFirst - ").Append(ordinal++).Append(": ");
                    EmitNotification(sb, entries[i], i);
                    sb.Append(indent).AppendLine("                    break;");
                }
                sb.AppendLine("#endif");
            }
            for (var slot = 0; slot < observed.Length; slot++)
            {
                var group = observed[slot];
                sb.Append(indent).Append("                case ").Append(slot).AppendLine(":");
                var first = true;
                foreach (var item in group)
                {
                    if (!first) sb.Append(indent).AppendLine("                    if (!ReferenceEquals(sender, session.inpc)) return;");
                    EmitNotification(sb.Append(indent).Append("                    "), entries[item.Index], item.Index, group.Key);
                    first = false;
                }
                sb.Append(indent).AppendLine("                    break;");
            }
            sb.Append(indent).Append("                case ").Append(observation).AppendLine(".BindingQueue.All:");
            foreach (var entry in entries)
                if (!entry.OneTime && entry.ProfileSite is { } site)
                    sb.Append(indent).Append("                    ").Append(site).AppendLine(".Notify();");
            sb.Append(indent).AppendLine("                    session.UpdateAll(includeOneTime: false);");
            sb.Append(indent).AppendLine("                    break;");
            sb.Append(indent).AppendLine("            }");
            sb.Append(indent).AppendLine("        }");
            sb.AppendLine();
        }

        foreach (var hop in hopFields)
        {
            if (sharedHops?.ContainsKey(hop.FieldName) == true) continue;
            var nextProp = hop.NextProperty;
            var queue = "_queue" + hop.FieldName;
            var handler = $"OnHop_{hop.EntryIndex}_{hop.HopIndex}";
            EmitBindingQueue(sb, indent + "        ", observation, queue, handler, new[] { nextProp },
                RequiresSynchronousUpdate(hop.Entry, twoWaySelectors) ? new[] { 0 } : null);
            sb.Append(indent).Append("        private static void ").Append(handler)
                .AppendLine("(object target, object sender, int route, global::System.ComponentModel.PropertyChangedEventArgs? args)");
            sb.Append(indent).AppendLine("        {");
            sb.Append(indent).AppendLine("            var session = (Session)target;");
            sb.Append(indent).Append("            if (args != null) route = ").Append(queue).AppendLine(".Match(args.PropertyName);");
            sb.Append(indent).Append("            if (route != -1 && ReferenceEquals(sender, session.").Append(hop.FieldName).AppendLine("))");
            EmitNotification(sb.Append(indent).Append("                "), entries[hop.EntryIndex], hop.EntryIndex);
            sb.Append(indent).AppendLine("        }");
            sb.AppendLine();
        }

        for (var i = 0; i < entries.Count; i++)
        {
            var entry = entries[i];
            var targetField = elementFields[entry.ElementName].FieldName;
            var selectionSource = entry.TargetPropertyName == "ItemsSource" && twoWaySelectors.Contains(entry.ElementName);
            sb.Append(indent).Append("        private void Update_").Append(i).AppendLine(selectionSource ? "(bool rebinding = false)" :
                CanResumeEdit(entry) ? "(bool reconnecting = false)" : "()");
            sb.Append(indent).AppendLine("        {");
            sb.Append(indent).AppendLine("            if (source is not { } __src) return;");
            if (DeferTextRefresh(entry))
                sb.Append(indent).Append("            if (_commitVersion_").Append(i).AppendLine(" == bindVersion) return;");
            sb.Append(indent).Append("            var __target = ").Append(targetField).AppendLine(";");
            sb.Append(indent).AppendLine("            if (__target is null) return;");

            if (entry.TwoWay != WpfNativeDirectBindingPlanner.TwoWayKind.None || selectionSource)
            {
                if (CanResumeEdit(entry))
                    sb.Append(indent).Append("            bool pending = reconnecting && _edited_").Append(i).AppendLine(";");
                if (entry.TwoWay == WpfNativeDirectBindingPlanner.TwoWayKind.TextBoxLostFocus)
                    sb.Append(indent).Append("            _edited_").Append(i).AppendLine(" = false;");
                if (entry.TwoWay != WpfNativeDirectBindingPlanner.TwoWayKind.None && entry.DebounceMilliseconds > 0)
                    sb.Append(indent).Append("            _debounce_").Append(i).Append("?.Stop(); _paused_").Append(i).AppendLine(" = false;");
                sb.Append(indent).Append("            var wasWriting = _writing").Append(targetField).AppendLine(";");
                sb.Append(indent).Append("            _writing").Append(targetField)
                    .AppendLine(selectionSource ? " = wasWriting || rebinding;" : " = true;");
                sb.Append(indent).AppendLine("            try");
                sb.Append(indent).AppendLine("            {");
                EmitTransfer(sb, indent + "                ", i, entry, sharedHops, observation);
                sb.Append(indent).AppendLine("            }");
                sb.Append(indent).Append("            finally { _writing").Append(targetField).AppendLine(" = wasWriting; }");
            }
            else
            {
                EmitTransfer(sb, indent + "            ", i, entry, sharedHops, observation);
            }
            sb.Append(indent).AppendLine("        }");
        }

        sb.Append(indent).AppendLine("    }");
        if (supportOwner is not null) sb.AppendLine("#endif");
        sb.Append(indent).AppendLine("}");
    }

    private static void EmitTwoWayWiring(
        StringBuilder sb,
        string indent,
        IReadOnlyList<WpfNativeDirectBindingPlanner.DirectEntry> entries,
        Dictionary<string, (string FieldName, string TypeName)> elementFields)
    {
        sb.Append(indent).AppendLine("        private void WireTwoWay()");
        sb.Append(indent).AppendLine("        {");
        sb.Append(indent).AppendLine("            _twoWayWired = true;");
        for (var i = 0; i < entries.Count; i++)
        {
            var entry = entries[i];
            if (entry.TwoWay == WpfNativeDirectBindingPlanner.TwoWayKind.None) continue;
            var field = elementFields[entry.ElementName].FieldName;
            // Property changes still count when handled. LostFocus is a commit
            // trigger, so respect handled focus events just as WPF does.
            void OnRouted(string routedEvent, string body, bool handledEventsToo = true)
            {
                sb.Append(indent).Append("            ").Append(field).Append("?.AddHandler(global::System.Windows.").Append(routedEvent)
                    .Append(", new global::System.Windows.RoutedEventHandler((sender, e) => { if (ReferenceEquals(sender, e.OriginalSource)) { ")
                    .Append(body).AppendLine(handledEventsToo ? " } }), true);" : " } }), false);");
            }

            var write = $"OnWrite_{i}();";
            switch (entry.TwoWay)
            {
                case WpfNativeDirectBindingPlanner.TwoWayKind.TextBoxPropertyChanged:
                    if (entry.DebounceMilliseconds > 0)
                    {
                        sb.Append(indent).Append("            if (").Append(field).Append(" is not null) WireEditor(").Append(field).Append(", () => { _paused_").Append(i).Append(" = false; OnWrite_").Append(i).Append("(); }")
                            .Append(", () => { if (_debounce_").Append(i).Append(" is { IsEnabled: true } __pending) { __pending.Stop(); _paused_").Append(i).Append(" = true; } }, () => { if (_paused_").Append(i).Append(") { _paused_").Append(i).Append(" = false; OnWrite_").Append(i).AppendLine("(); } });");
                        OnRouted("UIElement.LostFocusEvent", $"if (_debounce_{i} is {{ IsEnabled: true }} || _paused_{i}) {{ _debounce_{i}?.Stop(); _paused_{i} = false; if (!Dismissed) CommitWrite_{i}(); }}", handledEventsToo: false);
                    }
                    else
                    {
                        sb.Append(indent).Append("            if (").Append(field).Append(" is not null) WireEditor(").Append(field).Append(", OnWrite_").Append(i).AppendLine(");");
                    }
                    break;
                case WpfNativeDirectBindingPlanner.TwoWayKind.TextBoxLostFocus:
                    OnRouted("Controls.Primitives.TextBoxBase.TextChangedEvent", $"if (!_writing{field}) _edited_{i} = source is not null;");
                    OnRouted("UIElement.LostFocusEvent", $"if (!_edited_{i} || source is null) return; _edited_{i} = false; {write}", handledEventsToo: false);
                    break;
                case WpfNativeDirectBindingPlanner.TwoWayKind.ToggleButtonChecked:
                    OnRouted("Controls.Primitives.ToggleButton.CheckedEvent", write);
                    OnRouted("Controls.Primitives.ToggleButton.UncheckedEvent", write);
                    OnRouted("Controls.Primitives.ToggleButton.IndeterminateEvent", write);
                    break;
                case WpfNativeDirectBindingPlanner.TwoWayKind.RangeBaseValue:
                    // Lowering Maximum coerces Value for display. WPF does not send that to the source.
                    sb.Append(indent).Append("            var __range_").Append(i).Append(" = ").Append(field).Append(" is null ? null : new RangeObserver(")
                        .Append(field).AppendLine(");");
                    OnRouted("Controls.Primitives.RangeBase.ValueChangedEvent", $"if (__range_{i}?.IsChanging != true) {write}");
                    break;
                case WpfNativeDirectBindingPlanner.TwoWayKind.SelectorSelectedIndex:
                    sb.Append(indent).Append("            if (").Append(field).Append(" is not null) WireIndex(").Append(field).Append(", OnWrite_").Append(i).AppendLine(");");
                    break;
                case WpfNativeDirectBindingPlanner.TwoWayKind.SelectorSelectedItem:
                case WpfNativeDirectBindingPlanner.TwoWayKind.SelectorSelectedValue:
                    OnRouted("Controls.Primitives.Selector.SelectionChangedEvent", write);
                    break;
                case WpfNativeDirectBindingPlanner.TwoWayKind.DatePickerSelectedDate:
                    OnRouted("Controls.DatePicker.SelectedDateChangedEvent", write);
                    break;
                case WpfNativeDirectBindingPlanner.TwoWayKind.ExpanderExpanded:
                    OnRouted("Controls.Expander.ExpandedEvent", write);
                    OnRouted("Controls.Expander.CollapsedEvent", write);
                    break;
            }
        }
        sb.Append(indent).AppendLine("        }");
        sb.AppendLine();

        for (var i = 0; i < entries.Count; i++)
        {
            var entry = entries[i];
            if (entry.TwoWay == WpfNativeDirectBindingPlanner.TwoWayKind.None) continue;
            var field = elementFields[entry.ElementName].FieldName;
            if (entry.DebounceMilliseconds > 0)
            {
                sb.Append(indent).Append("        private void OnWrite_").Append(i).AppendLine("()");
                sb.Append(indent).AppendLine("        {");
                sb.Append(indent).Append("            if (_writing").Append(field).AppendLine(" || source is null) return;");
                sb.Append(indent).Append("            if (_debounce_").Append(i).AppendLine(" is not { } __timer)");
                sb.Append(indent).AppendLine("            {");
                sb.Append(indent).Append("                __timer = new global::System.Windows.Threading.DispatcherTimer { Interval = global::System.TimeSpan.FromMilliseconds(")
                    .Append(entry.DebounceMilliseconds).AppendLine(") };");
                sb.Append(indent).Append("                __timer.Tick += (_, _) => { __timer.Stop(); CommitWrite_").Append(i).AppendLine("(); };");
                sb.Append(indent).Append("                _debounce_").Append(i).AppendLine(" = __timer;");
                sb.Append(indent).AppendLine("            }");
                sb.Append(indent).AppendLine("            __timer.Stop();");
                sb.Append(indent).AppendLine("            __timer.Start();");
                sb.Append(indent).AppendLine("        }");
                sb.Append(indent).Append("        private void CommitWrite_").Append(i).AppendLine("()");
            }
            else
            {
                sb.Append(indent).Append("        private void OnWrite_").Append(i).AppendLine("()");
            }
            sb.Append(indent).AppendLine("        {");
            sb.Append(indent).Append("            if (_writing").Append(field).Append(" || source is not { } __src || ").Append(field).AppendLine(" is null) return;");
            // Scope the guard to this editor and model. A reentrant DataContext change
            // increments bindVersion and must immediately populate the new editor.
            if (DeferTextRefresh(entry))
            {
                sb.Append(indent).Append("            var previousCommit = _commitVersion_").Append(i).AppendLine(";");
                sb.Append(indent).AppendLine("            if (previousCommit == bindVersion) return;");
                sb.Append(indent).Append("            _commitVersion_").Append(i).AppendLine(" = bindVersion;");
            }
            sb.Append(indent).AppendLine("            try");
            sb.Append(indent).AppendLine("            {");
            var bodyIndent = indent + "    ";
            var ownerExpr = "__src";
            for (var h = 0; h < entry.Steps.Length - 1; h++)
            {
                var step = entry.Steps[h];
                var v = $"__w{h}";
                sb.Append(bodyIndent).Append("            var ").Append(v).Append(" = ").Append(ownerExpr).Append('.').Append(Id(step.PropertyName)).AppendLine(";");
                if (!step.IsValueType)
                    sb.Append(bodyIndent).Append("            if (").Append(v).AppendLine(" is null) return;");
                ownerExpr = v;
            }
            // A worker can replace the row before its notification reaches the
            // dispatcher. Only commit to the owner that supplied the editor value.
            if (entry.Steps.Length > 1)
            {
                var expected = NeedsWriteOwner(entry) ? $"_writeOwner_{i}" : $"_hop_{i}_{entry.Steps.Length - 2}?.Source";
                sb.Append(bodyIndent).Append("            if (!ReferenceEquals(").Append(ownerExpr)
                    .Append(", ").Append(expected).AppendLine(")) return;");
            }
            var leaf = entry.Steps[entry.Steps.Length - 1];
            string value;
            if (entry.TwoWay is WpfNativeDirectBindingPlanner.TwoWayKind.SelectorSelectedItem or WpfNativeDirectBindingPlanner.TwoWayKind.SelectorSelectedValue)
            {
                var propAccess = entry.TwoWay == WpfNativeDirectBindingPlanner.TwoWayKind.SelectorSelectedItem ? ".SelectedItem" : ".SelectedValue";
                // Non-null Nullable<T> values are boxed as T. Match T and unbox to T? so clearing writes null.
                var leafTypeName = leaf.PropertyType.ToDisplayString(SymbolDisplayFormat.FullyQualifiedFormat);
                var boxedType = leaf.PropertyType is INamedTypeSymbol { OriginalDefinition.SpecialType: SpecialType.System_Nullable_T } nullable
                    ? nullable.TypeArguments[0].ToDisplayString(SymbolDisplayFormat.FullyQualifiedFormat)
                    : leafTypeName;
                sb.Append(bodyIndent).Append("            var __sel = ").Append(field).Append(propAccess).AppendLine(";");
                if (leaf.PropertyType.TypeKind == TypeKind.Dynamic || leaf.PropertyType.SpecialType == SpecialType.System_Object)
                    value = "__sel!";
                else
                {
                    sb.Append(bodyIndent).Append("            if (__sel is not null && __sel is not ").Append(boxedType).AppendLine(") return;");
                    value = "(__sel as " + leafTypeName + ")!";
                }
            }
            else
            {
                if (entry.TwoWay == WpfNativeDirectBindingPlanner.TwoWayKind.ToggleButtonChecked &&
                    leaf.PropertyType.SpecialType == SpecialType.System_Boolean)
                    sb.Append(bodyIndent).Append("            if (").Append(field).AppendLine(".IsChecked is not bool __checked) return;");
                value = entry.TwoWay switch
                {
                    WpfNativeDirectBindingPlanner.TwoWayKind.TextBoxPropertyChanged or WpfNativeDirectBindingPlanner.TwoWayKind.TextBoxLostFocus => field + ".Text",
                    WpfNativeDirectBindingPlanner.TwoWayKind.ToggleButtonChecked => leaf.PropertyType.SpecialType == SpecialType.System_Boolean ? "__checked" : $"{field}.IsChecked",
                    WpfNativeDirectBindingPlanner.TwoWayKind.RangeBaseValue => field + ".Value",
                    WpfNativeDirectBindingPlanner.TwoWayKind.SelectorSelectedIndex => field + ".SelectedIndex",
                    WpfNativeDirectBindingPlanner.TwoWayKind.DatePickerSelectedDate => field + ".SelectedDate",
                    WpfNativeDirectBindingPlanner.TwoWayKind.ExpanderExpanded => field + ".IsExpanded",
                    _ => "default!"
                };
            }
            // Keep a rejected edit local, including writes that run on a debounce timer.
            sb.Append(bodyIndent).Append("            ").Append(ownerExpr).Append('.').Append(Id(leaf.PropertyName)).Append(" = ").Append(value).AppendLine(";");
            sb.Append(indent).AppendLine("            }");
            sb.Append(indent).Append("            ").AppendLine(TransferFailure);
            sb.Append(indent).Append("            { ReportRejectedWrite(error, \"").Append(leaf.PropertyName).AppendLine("\"); return; }");
            if (DeferTextRefresh(entry))
                sb.Append(indent).Append("            finally { _commitVersion_").Append(i).AppendLine(" = previousCommit; }");
            // Show the value that the source accepted, as WPF does.
            sb.Append(indent).Append("            if (ReferenceEquals(source, __src)) Update_").Append(i).AppendLine("();");
            sb.Append(indent).AppendLine("        }");
            sb.AppendLine();
        }
    }

    // Equal effective values alone are insufficient. A write can establish local
    // precedence, replace a binding, update an animation base, or run coercion.
    // Limit this to WPF scalar setters, never text, editable or object targets.
    private static bool IsLayoutScalar(WpfNativeDirectBindingPlanner.DirectEntry entry) =>
        !entry.OneTime && entry.TwoWay == WpfNativeDirectBindingPlanner.TwoWayKind.None &&
        entry.TargetOwnerType.ContainingAssembly.Name is "PresentationFramework" or "PresentationCore" &&
        entry.TargetPropertyName is "Visibility" or "Width" or "Height" &&
        TypeMemberFinder.FindProperty(entry.TargetOwnerType, entry.TargetPropertyName)?.ContainingType.ToDisplayString()
            is "System.Windows.UIElement" or "System.Windows.FrameworkElement";

    private static void EmitLayoutGuard(StringBuilder sb, string indent, WpfNativeDirectBindingPlanner.DirectEntry entry,
        string dp, string value)
    {
        if (!IsLayoutScalar(entry)) return;
        if (entry.TargetPropertyName == "Visibility")
        {
            // WPF caches Visibility, so changed values avoid a property-store lookup.
            sb.Append(indent).Append("if (__target.Visibility == ").Append(value)
                .Append(" && IsPlainLocalValue(__target, ").Append(dp).AppendLine(")) return;");
            return;
        }

        // Preserve signed zero and NaN payloads, including when Width/Height is Auto.
        sb.Append(indent).Append("if (global::System.BitConverter.DoubleToInt64Bits(__target.").Append(entry.TargetPropertyName)
            .Append(") == global::System.BitConverter.DoubleToInt64Bits(").Append(value)
            .Append(") && IsPlainLocalValue(__target, ").Append(dp).AppendLine(")) return;");
    }

    // WPF converts a binding result with the target's Language, not the thread culture.
    private const string TargetCulture = "((__target.GetValue(global::System.Windows.FrameworkElement.LanguageProperty) as global::System.Windows.Markup.XmlLanguage)?.GetSpecificCulture() ?? global::System.Globalization.CultureInfo.InvariantCulture)";
    private const string TransferFailure = "catch (global::System.Exception error) when (CanRecover(error))";

    private static void EmitNotification(StringBuilder sb, WpfNativeDirectBindingPlanner.DirectEntry entry, int index,
        string? rootProperty = null)
    {
        // Match on delivery, never on the producer thread. A queued decision
        // may be obsolete by the time the dispatcher services this route.
        if (entry.Decision is { } branches && rootProperty is not null)
        {
            var mask = branches.Mask(rootProperty);
            string? test = null;
            if (mask != 0)
                test = $"(session._active_{index} & {mask}UL) != 0";
            else if (branches.TrueOnly.Contains(rootProperty, StringComparer.OrdinalIgnoreCase))
                test = $"session._active_{index} is not false";
            else if (branches.FalseOnly.Contains(rootProperty, StringComparer.OrdinalIgnoreCase))
                test = $"session._active_{index} is not true";

            if (test is not null && entry.ProfileSite is { } profile)
                sb.Append("if (").Append(profile).Append(".ObserveBranch(")
                    .Append(entry.Branches is null ? "false" : "true").Append(", !(").Append(test).Append("))) ");
            else if (test is not null && entry.Branches is not null)
                sb.Append("if (").Append(test).Append(") ");
        }
        if (entry.ProfileSite is { } site) sb.Append("{ ").Append(site).Append(".Notify(); ");
        sb.Append("session.Update_").Append(index).Append("();");
        if (entry.ProfileSite is not null) sb.Append(" }");
        sb.AppendLine();
    }

    private static void EmitTransfer(StringBuilder sb, string indent, int entryIndex,
        WpfNativeDirectBindingPlanner.DirectEntry entry, Dictionary<string, string>? sharedHops, string observation)
    {
        if (entry.ProfileSite is not { } site)
        {
            EmitUpdateBody(sb, indent, entryIndex, entry, sharedHops, observation);
            return;
        }
        sb.Append(indent).Append("var __txSample = ").Append(site).Append(".Begin(");
        if (DependencyProperty(entry) is { } property)
            sb.Append("__target, ").Append(property);
        sb.AppendLine(");");
        sb.Append(indent).AppendLine("try {");
        EmitUpdateBody(sb, indent + "    ", entryIndex, entry, sharedHops, observation);
        sb.Append(indent).AppendLine("} catch { __txSample.Failed = true; throw; }");
        sb.Append(indent).AppendLine("finally { __txSample.End(); }");
    }

    private static void EmitFallbackTransfer(StringBuilder sb, string indent,
        WpfNativeDirectBindingPlanner.DirectEntry entry, bool failed = true)
    {
        if (failed && entry.ProfileSite is not null) sb.Append(indent).AppendLine("__txSample.Failed = true;");
        EmitMissingSource(sb, indent, entry);
        if (entry.ProfileSite is not null) sb.Append(indent).AppendLine("__txSample.Wrote = true;");
    }

    private static void EmitUpdateBody(StringBuilder sb, string indent, int entryIndex,
        WpfNativeDirectBindingPlanner.DirectEntry entry, Dictionary<string, string>? sharedHops, string observation)
    {
        // A getter can replace the model or raise the same property again.
        // Only a newer read of this binding should invalidate its result.
        if (!entry.OneTime)
            sb.Append(indent).Append("int __version = unchecked(++_readVersion_").Append(entryIndex).AppendLine(");");
        var cultureExpr = FollowsLanguage(entry) ? $"(_language_{entryIndex}?.Culture ?? {TargetCulture})" : TargetCulture;
        if (entry.IsExpression)
        {
            sb.Append(indent).AppendLine("var __context = __src;");
            if (entry.Decision is not null)
            {
                // Reentrancy and failed reads must accept either arm until
                // the current read has produced a complete result.
                sb.Append(indent).Append("_active_").Append(entryIndex).AppendLine(entry.Decision.Nested ? " = ulong.MaxValue;" : " = null;");
                if (entry.Decision.Nested) sb.Append(indent).AppendLine("ulong __txRoutes = 0;");
            }
            var predicate = entry.Decision?.Predicate ?? entry.ProfilePredicate;
            if (predicate is not null) sb.Append(indent).AppendLine("bool __txActive;");
            if (entry.ExpressionUsesCulture)
                sb.Append(indent).Append("var __culture = ").Append(cultureExpr).AppendLine(";");
            var expr = "(" + entry.ExpressionCode + ")";
            var exprTargetType = entry.TargetPropertyType.SpecialType == SpecialType.System_String
                ? "string"
                : !entry.TargetPropertyType.IsValueType && entry.TargetPropertyType.NullableAnnotation == NullableAnnotation.None
                    ? entry.TargetPropertyType.ToDisplayString(NullableType) + "?"
                    : entry.TargetPropertyType.ToDisplayString(NullableType);
            sb.Append(indent).Append(exprTargetType).AppendLine(" __exprValue;");
            sb.Append(indent).AppendLine("try");
            sb.Append(indent).AppendLine("{");
            if (predicate is not null)
            {
                sb.Append(indent).Append("    __txActive = (").Append(predicate).AppendLine(");");
                if (entry.ProfileSite is not null) sb.Append(indent).AppendLine("    __txSample.Branch = __txActive;");
            }
            if (entry.TargetPropertyType.SpecialType == SpecialType.System_String)
            {
                var rt = entry.ExpressionResultType;
                var nullableRt = rt is INamedTypeSymbol { OriginalDefinition.SpecialType: SpecialType.System_Nullable_T } nrt ? nrt.TypeArguments[0] : null;
                if (rt?.SpecialType == SpecialType.System_String)
                    sb.Append(indent).Append("    __exprValue = ").Append(expr).AppendLine(" ?? \"\";");
                else if (rt?.SpecialType == SpecialType.System_Boolean || rt?.TypeKind == TypeKind.Enum)
                    sb.Append(indent).Append("    __exprValue = ").Append(expr).AppendLine(".ToString();");
                else if (IsDirectFormattable(rt))
                    sb.Append(indent).Append("    __exprValue = ").Append(expr).Append(".ToString(").Append(cultureExpr).AppendLine(");");
                else if (nullableRt?.SpecialType == SpecialType.System_Boolean || nullableRt?.TypeKind == TypeKind.Enum)
                    sb.Append(indent).Append("    __exprValue = ").Append(expr).AppendLine(" is { } __nv ? __nv.ToString() : \"\";");
                else if (IsDirectFormattable(nullableRt))
                    sb.Append(indent).Append("    __exprValue = ").Append(expr).Append(" is { } __nv ? __nv.ToString(").Append(cultureExpr).AppendLine(") : \"\";");
                else
                    sb.Append(indent).Append("    __exprValue = global::System.Convert.ToString((object?)").Append(expr).Append(", ")
                        .Append(cultureExpr).AppendLine(") ?? \"\";");
            }
            else
            {
                sb.Append(indent).Append("    __exprValue = ").Append(expr).AppendLine(";");
            }
            sb.Append(indent).AppendLine("}");
            // As in the WPF converter, avoid a hard reference to SwitchExpressionException
            // on .NET Framework and never include user data from a getter in the trace.
            sb.Append(indent).AppendLine("catch (global::System.Exception error) when (error is global::System.NullReferenceException or global::System.IndexOutOfRangeException or global::System.ArgumentOutOfRangeException or global::System.Collections.Generic.KeyNotFoundException or global::System.InvalidCastException or global::System.DivideByZeroException or global::System.OverflowException or global::System.FormatException ||");
            sb.Append(indent).AppendLine("    error.GetType().FullName == \"System.Runtime.CompilerServices.SwitchExpressionException\")");
            sb.Append(indent).AppendLine("{");
            if (entry.ProfileSite is not null) sb.Append(indent).AppendLine("    __txSample.Failed = true;");
            sb.Append(indent).AppendLine("    global::System.Diagnostics.PresentationTraceSources.DataBindingSource.TraceEvent(global::System.Diagnostics.TraceEventType.Warning, 401, \"TX0401 Direct expression failed with \" + error.GetType().Name + \".\");");
            CheckCurrentRead("    ");
            EmitFallbackTransfer(sb, indent + "    ", entry, failed: false);
            sb.Append(indent).AppendLine("    return;");
            sb.Append(indent).AppendLine("}");
            CheckCurrentRead("");
            if (entry.Decision is not null)
                sb.Append(indent).Append("_active_").Append(entryIndex).AppendLine(entry.Decision.Nested ? " = __txRoutes;" : " = __txActive;");
            if (entry.IsConditionalGuard)
            {
                // WPF activates its ordinary Style Trigger only on a transition.
                sb.Append(indent).AppendLine("if (GetWhen(__target) == __exprValue) return;");
                sb.Append(indent).AppendLine("SetWhen(__target, __exprValue);");
                if (entry.ProfileSite is not null) sb.Append(indent).AppendLine("__txSample.Wrote = true;");
                return;
            }
            if (entry.TargetPropertyType.SpecialType != SpecialType.System_String && DependencyProperty(entry) is { } exprDp)
            {
                EmitLayoutGuard(sb, indent, entry, exprDp, "__exprValue");
                sb.Append(indent).AppendLine("try");
                sb.Append(indent).AppendLine("{");
                sb.Append(indent).Append("    __target.").Append(Id(entry.TargetPropertyName)).AppendLine(entry.TargetPropertyType.IsValueType ? " = __exprValue;" : " = __exprValue!;");
                if (entry.ProfileSite is not null) sb.Append(indent).AppendLine("    __txSample.Wrote = true;");
                sb.Append(indent).AppendLine("}");
                sb.Append(indent).Append("catch (global::System.ArgumentException) when (!").Append(exprDp)
                    .AppendLine(".IsValidValue(__exprValue))");
                sb.Append(indent).AppendLine("{");
                if (entry.Decision is not null)
                {
                    CheckCurrentRead("    ");
                    sb.Append(indent).Append("    _active_").Append(entryIndex).AppendLine(entry.Decision.Nested ? " = ulong.MaxValue;" : " = null;");
                }
                EmitFallbackTransfer(sb, indent + "    ", entry);
                sb.Append(indent).AppendLine("}");
            }
            else
            {
                sb.Append(indent).Append("__target.").Append(Id(entry.TargetPropertyName)).AppendLine(" = __exprValue;");
                if (entry.ProfileSite is not null) sb.Append(indent).AppendLine("__txSample.Wrote = true;");
            }
            return;
        }
        if (NeedsWriteOwner(entry))
            sb.Append(indent).Append("_writeOwner_").Append(entryIndex).AppendLine(" = null;");
        var curExpr = "__src";
        for (var h = 0; h < entry.Steps.Length - 1; h++)
        {
            var step = entry.Steps[h];
            var hopVar = $"__v{h}";
            Read(h, curExpr, hopVar);
            if (!entry.OneTime && !step.IsValueType)
            {
                var field = $"_hop_{entryIndex}_{h}";
                sb.Append(indent).Append("var __n").Append(h).Append(" = (object?)").Append(hopVar).AppendLine(" as global::System.ComponentModel.INotifyPropertyChanged;");
                if (sharedHops != null && sharedHops.TryGetValue(field, out var setter))
                    sb.Append(indent).Append(setter).Append("(ref ").Append(field).Append(", __n").Append(h).AppendLine(");");
                else
                {
                    sb.Append(indent).Append("if (!ReferenceEquals(").Append(field).Append("?.Source, __n").Append(h).AppendLine("))");
                    sb.Append(indent).AppendLine("{");
                    sb.Append(indent).Append("    ").Append(observation).Append(".Disconnect(ref ").Append(field).AppendLine(");");
                    CheckCurrentRead("    ");
                    sb.Append(indent).Append("    ").Append(field).Append(" = __n").Append(h).Append(" is null ? null : new(view, __n").Append(h)
                        .Append(", this, _queue").Append(field).AppendLine(");");
                    sb.Append(indent).Append("    ").Append(field).AppendLine("?.Connect(view);");
                    sb.Append(indent).AppendLine("}");
                }
                CheckCurrentRead("");
            }
            if (!step.IsValueType || (step.PropertyType is INamedTypeSymbol { OriginalDefinition.SpecialType: SpecialType.System_Nullable_T } &&
                                      entry.Steps[h + 1].PropertyName == "Value"))
            {
                sb.Append(indent).Append("if (").Append(hopVar).AppendLine(" is null)");
                sb.Append(indent).AppendLine("{");
                Missing(h + 1);
                sb.Append(indent).AppendLine("}");
            }
            curExpr = hopVar;
        }
        if (NeedsWriteOwner(entry))
            sb.Append(indent).Append("_writeOwner_").Append(entryIndex).Append(" = ").Append(curExpr).AppendLine(";");
        Read(entry.Steps.Length - 1, curExpr, "__value");
        if (entry.TwoWay is WpfNativeDirectBindingPlanner.TwoWayKind.SelectorSelectedItem or WpfNativeDirectBindingPlanner.TwoWayKind.SelectorSelectedValue &&
            entry.Steps[entry.Steps.Length - 1].PropertyType is INamedTypeSymbol { OriginalDefinition.SpecialType: SpecialType.System_Nullable_T })
        {
            // A selection writes back and refreshes the editor. Reassigning an equal boxed key
            // would rerun WPF's SelectedValuePath lookup. Always transfer pending and null values.
            sb.Append(indent).Append("if (__value.HasValue && __target.SelectedIndex >= 0 && __value.Equals(__target.")
                .Append(entry.TargetPropertyName).AppendLine(")) return;");
        }
        if (CanResumeEdit(entry))
        {
            // Preserve pending input only for an unchanged value on the same model.
            sb.Append(indent).Append("if (pending && _lastText_").Append(entryIndex).Append(" == __value) { _edited_")
                .Append(entryIndex).AppendLine(" = true; return; }");
            sb.Append(indent).Append("_lastText_").Append(entryIndex).AppendLine(" = __value;");
        }
        // Only recover from a DP validation failure. An exception raised by an
        // event handler on a valid value must still reach the application.
        if (entry.TargetPropertyType.SpecialType != SpecialType.System_String && DependencyProperty(entry) is { } dp)
        {
            var leafType = entry.Steps[entry.Steps.Length - 1].PropertyType;
            var leafCanBeNull = !leafType.IsValueType ||
                leafType is INamedTypeSymbol { OriginalDefinition.SpecialType: SpecialType.System_Nullable_T };
            var valueExpr = "__value";
            if (entry.BoolToVisibility)
            {
                sb.Append(indent).AppendLine("var __vis = __value ? global::System.Windows.Visibility.Visible : global::System.Windows.Visibility.Collapsed;");
                valueExpr = "__vis";
            }
            else if (leafCanBeNull && entry.TargetNullValue is { } tnv &&
                WpfNativeDirectBindingPlanner.TryFormatTypedLiteral(tnv, entry.TargetPropertyType, out var tnvLiteral))
            {
                var targetTypeName = entry.TargetPropertyType.ToDisplayString(SymbolDisplayFormat.FullyQualifiedFormat);
                sb.Append(indent).Append(targetTypeName).Append(entry.TargetPropertyType.IsValueType ? "" : "?").Append(" __assigned = (__value) ?? ").Append(tnvLiteral).AppendLine(";");
                valueExpr = "__assigned";
            }
            EmitLayoutGuard(sb, indent, entry, dp, valueExpr);
            sb.Append(indent).AppendLine("try");
            sb.Append(indent).AppendLine("{");
            sb.Append(indent).Append("    __target.").Append(Id(entry.TargetPropertyName)).Append(" = ").Append(valueExpr).AppendLine(entry.TargetPropertyType.IsValueType ? ";" : "!;");
            if (entry.ProfileSite is not null) sb.Append(indent).AppendLine("    __txSample.Wrote = true;");
            sb.Append(indent).AppendLine("}");
            sb.Append(indent).Append("catch (global::System.ArgumentException) when (!").Append(dp)
                .Append(".IsValidValue(").Append(valueExpr).AppendLine("))");
            sb.Append(indent).AppendLine("{");
            EmitFallbackTransfer(sb, indent + "    ", entry);
            sb.Append(indent).AppendLine("}");
        }
        else
            EmitAssignment(sb, indent, entry, "__value", cultureExpr);

        void Read(int index, string owner, string local)
        {
            var step = entry.Steps[index];
            sb.Append(indent).Append(step.PropertyType.ToDisplayString(NullableType))
                .Append(' ').Append(local).AppendLine(";");
            sb.Append(indent).Append("try { ").Append(local).Append(" = ").Append(owner).Append('.')
                .Append(Id(step.PropertyName)).AppendLine("; }");
            sb.Append(indent).AppendLine(TransferFailure);
            sb.Append(indent).AppendLine("{");
            sb.Append(indent).Append("    ReportFailedRead(error, \"").Append(step.PropertyName).AppendLine("\");");
            if (entry.ProfileSite is not null) sb.Append(indent).AppendLine("    __txSample.Failed = true;");
            CheckCurrentRead("    ");
            Missing(index);
            sb.Append(indent).AppendLine("}");
            CheckCurrentRead("");
        }

        void CheckCurrentRead(string padding)
        {
            if (!entry.OneTime)
                sb.Append(indent).Append(padding).Append("if (source is null || __version != _readVersion_").Append(entryIndex).AppendLine(") return;");
        }

        void Missing(int firstStaleHop)
        {
            for (var d = firstStaleHop; !entry.OneTime && d < entry.Steps.Length - 1; d++)
            {
                if (entry.Steps[d].IsValueType) continue;
                var field = $"_hop_{entryIndex}_{d}";
                if (sharedHops != null && sharedHops.TryGetValue(field, out var setter))
                    sb.Append(indent).Append("    ").Append(setter).Append("(ref ").Append(field).AppendLine(", null);");
                else
                    sb.Append(indent).Append("    ").Append(observation).Append(".Disconnect(ref ").Append(field).AppendLine(");");
                CheckCurrentRead("    ");
            }
            EmitFallbackTransfer(sb, indent + "    ", entry, failed: false);
            sb.Append(indent).AppendLine("    return;");
        }
    }

    private static readonly SymbolDisplayFormat NullableType = SymbolDisplayFormat.FullyQualifiedFormat
        .WithMiscellaneousOptions(SymbolDisplayFormat.FullyQualifiedFormat.MiscellaneousOptions |
            SymbolDisplayMiscellaneousOptions.IncludeNullableReferenceTypeModifier);

    private static string Id(string name) =>
        SyntaxFacts.GetKeywordKind(name) == SyntaxKind.None ? name : "@" + name;

    private static bool IsTemporalFormattable(ITypeSymbol? type) =>
        type is INamedTypeSymbol { ContainingNamespace: { Name: "System", ContainingNamespace.IsGlobalNamespace: true }, Name: "DateTimeOffset" or "DateOnly" or "TimeOnly" };

    private static bool IsDirectFormattable(ITypeSymbol? type) =>
        type?.SpecialType is >= SpecialType.System_SByte and <= SpecialType.System_Double or SpecialType.System_DateTime ||
        IsTemporalFormattable(type);

    internal static bool TryParseSingleCompositeFormat(string format, out string prefix, out string? spec, out string suffix)
    {
        prefix = string.Empty;
        spec = null;
        suffix = string.Empty;
        if (format.IndexOf('{') < 0 && format.IndexOf('}') < 0)
        {
            spec = format;
            return true;
        }
        var pre = new StringBuilder();
        var suf = new StringBuilder();
        var target = pre;
        var found = false;
        for (var i = 0; i < format.Length; i++)
        {
            var ch = format[i];
            if (ch == '{')
            {
                if (i + 1 < format.Length && format[i + 1] == '{')
                {
                    target.Append('{');
                    i++;
                    continue;
                }
                if (found) return false;
                if (i + 2 >= format.Length || format[i + 1] != '0') return false;
                var next = format[i + 2];
                if (next == '}')
                {
                    found = true;
                    spec = null;
                    i += 2;
                    target = suf;
                    continue;
                }
                if (next != ':') return false;
                var close = format.IndexOf('}', i + 3);
                if (close < 0) return false;
                var inner = format.Substring(i + 3, close - (i + 3));
                if (inner.IndexOf('{') >= 0) return false;
                found = true;
                spec = inner.Length == 0 ? null : inner;
                i = close;
                target = suf;
                continue;
            }
            if (ch == '}')
            {
                if (i + 1 < format.Length && format[i + 1] == '}')
                {
                    target.Append('}');
                    i++;
                    continue;
                }
                return false;
            }
            target.Append(ch);
        }
        if (!found) return false;
        prefix = pre.ToString();
        suffix = suf.ToString();
        return true;
    }

    private static string WrapComposite(string prefix, string core, string suffix)
    {
        var result = core;
        if (prefix.Length > 0) result = SymbolDisplay.FormatLiteral(prefix, true) + " + " + result;
        if (suffix.Length > 0) result = result + " + " + SymbolDisplay.FormatLiteral(suffix, true);
        return result;
    }

    private static void EmitAssignment(StringBuilder sb, string indent, WpfNativeDirectBindingPlanner.DirectEntry entry, string valueExpr, string cultureExpr)
    {
        var leafType = entry.Steps[entry.Steps.Length - 1].PropertyType;
        var nullableUnderlying = leafType is INamedTypeSymbol { OriginalDefinition.SpecialType: SpecialType.System_Nullable_T } nullableType
            ? nullableType.TypeArguments[0]
            : null;
        var isNullableValueType = nullableUnderlying is not null;
        var canBeNull = !leafType.IsValueType || isNullableValueType;
        var targetIsString = entry.TargetPropertyType.SpecialType == SpecialType.System_String;
        if (targetIsString)
        {
            var nullVal = entry.TargetNullValue is not null ? SymbolDisplay.FormatLiteral(entry.TargetNullValue, true) :
                KeepsNullText(entry) ? "null!" : "\"\"";
            if (entry.FormatNumber || entry.StringFormat is not null)
            {
                sb.Append(indent).AppendLine("string __formatted;");
                sb.Append(indent).AppendLine("try");
                sb.Append(indent).AppendLine("{");
                sb.Append(indent).Append("    __formatted = ");
                if (entry.FormatNumber)
                {
                    sb.Append(valueExpr).Append(".ToString(")
                        .Append(entry.StringFormat is null ? "null" : SymbolDisplay.FormatLiteral(entry.StringFormat, true))
                        .Append(", ").Append(cultureExpr).AppendLine(");");
                }
                else
                {
                    var format = entry.StringFormat!;
                    var effectiveType = nullableUnderlying ?? leafType;
                    if (TryParseSingleCompositeFormat(format, out var prefix, out var directSpec, out var suffix) &&
                        (IsDirectFormattable(effectiveType) ||
                         (directSpec is null && (effectiveType.SpecialType is SpecialType.System_String or SpecialType.System_Boolean || effectiveType.TypeKind == TypeKind.Enum))))
                    {
                        var emptyComposite = entry.TargetNullValue is not null ? nullVal : SymbolDisplay.FormatLiteral(prefix + suffix, true);
                        string FormatCore(string expr)
                        {
                            if (effectiveType.SpecialType == SpecialType.System_String) return expr;
                            if (effectiveType.SpecialType == SpecialType.System_Boolean || effectiveType.TypeKind == TypeKind.Enum)
                                return expr + ".ToString()";
                            return directSpec is null
                                ? $"{expr}.ToString({cultureExpr})"
                                : $"{expr}.ToString({SymbolDisplay.FormatLiteral(directSpec, true)}, {cultureExpr})";
                        }

                        if (isNullableValueType || effectiveType.SpecialType == SpecialType.System_String)
                        {
                            sb.Append(valueExpr).Append(" is { } __nv ? ")
                                .Append(WrapComposite(prefix, FormatCore("__nv"), suffix))
                                .Append(" : ").Append(emptyComposite).AppendLine(";");
                        }
                        else
                        {
                            sb.Append(WrapComposite(prefix, FormatCore(valueExpr), suffix)).AppendLine(";");
                        }
                    }
                    else
                    {
                        var fmt = format.IndexOf('{') >= 0 ? format : "{0:" + format + "}";
                        if (canBeNull && entry.TargetNullValue is not null)
                            sb.Append(valueExpr).Append(" is null ? ").Append(nullVal).Append(" : ");
                        sb.Append("string.Format(").Append(cultureExpr).Append(", ")
                            .Append(SymbolDisplay.FormatLiteral(fmt, true)).Append(", (object?)").Append(valueExpr).AppendLine(");");
                    }
                }
                sb.Append(indent).AppendLine("}");
                sb.Append(indent).AppendLine("catch (global::System.FormatException)");
                sb.Append(indent).AppendLine("{");
                EmitFallbackTransfer(sb, indent + "    ", entry);
                sb.Append(indent).AppendLine("    return;");
                sb.Append(indent).AppendLine("}");
                sb.Append(indent).Append("__target.").Append(Id(entry.TargetPropertyName)).AppendLine(" = __formatted;");
            }
            else if (leafType.SpecialType == SpecialType.System_String)
            {
                if (IsTwoWayText(entry))
                {
                    sb.Append(indent).Append("var __nextText = ").Append(valueExpr).Append(" ?? ").Append(nullVal).AppendLine(";");
                    sb.Append(indent).Append("if (!string.Equals(__target.Text, __nextText, global::System.StringComparison.Ordinal)) ");
                    if (entry.ProfileSite is not null) sb.Append("{ ");
                    sb.Append(UsesEditorText(entry) ? "TransferEditorText(__target, __nextText, ref editorTextPath);" : "__target.Text = __nextText;");
                    if (entry.ProfileSite is not null) sb.Append(" __txSample.Wrote = true; }");
                    sb.AppendLine();
                    return;
                }
                else
                {
                    sb.Append(indent).Append("__target.").Append(Id(entry.TargetPropertyName))
                        .Append(" = ").Append(valueExpr).Append(" ?? ").Append(nullVal).AppendLine(";");
                }
            }
            else if (leafType.SpecialType == SpecialType.System_Boolean || leafType.TypeKind == TypeKind.Enum)
            {
                sb.Append(indent).Append("__target.").Append(Id(entry.TargetPropertyName))
                    .Append(" = ").Append(valueExpr).AppendLine(".ToString();");
            }
            else if (IsTemporalFormattable(nullableUnderlying ?? leafType))
            {
                // Plain rows cannot use the notifying WPF path. Use the same
                // converter for their unformatted DateOnly, TimeOnly or DateTimeOffset.
                sb.Append(indent).Append("__target.").Append(Id(entry.TargetPropertyName)).Append(" = ");
                if (isNullableValueType) sb.Append(valueExpr).Append(" is { } __nv ? ");
                sb.Append("global::System.ComponentModel.TypeDescriptor.GetConverter(typeof(")
                    .Append((nullableUnderlying ?? leafType).ToDisplayString(SymbolDisplayFormat.FullyQualifiedFormat))
                    .Append(")).ConvertToString(null, ").Append(cultureExpr).Append(", ")
                    .Append(isNullableValueType ? "__nv" : valueExpr).Append(") ?? \"\"");
                if (isNullableValueType) sb.Append(" : ").Append(nullVal);
                sb.AppendLine(";");
            }
            else if (IsDirectFormattable(leafType))
            {
                sb.Append(indent).Append("__target.").Append(Id(entry.TargetPropertyName))
                    .Append(" = ").Append(valueExpr).Append(".ToString(").Append(cultureExpr).AppendLine(");");
            }
            else if (nullableUnderlying?.SpecialType == SpecialType.System_Boolean || nullableUnderlying?.TypeKind == TypeKind.Enum)
            {
                sb.Append(indent).Append("__target.").Append(Id(entry.TargetPropertyName))
                    .Append(" = ").Append(valueExpr).Append(" is { } __nv ? __nv.ToString() : ").Append(nullVal).AppendLine(";");
            }
            else if (IsDirectFormattable(nullableUnderlying))
            {
                sb.Append(indent).Append("__target.").Append(Id(entry.TargetPropertyName))
                    .Append(" = ").Append(valueExpr).Append(" is { } __nv ? __nv.ToString(").Append(cultureExpr).Append(") : ").Append(nullVal).AppendLine(";");
            }
            else
            {
                sb.Append(indent).Append("__target.").Append(Id(entry.TargetPropertyName)).Append(" = (object?)").Append(valueExpr)
                    .Append(" is { } __boxed ? global::System.Convert.ToString(__boxed, ").Append(cultureExpr).Append(") ?? \"\" : ")
                    .Append(nullVal).AppendLine(";");
            }
        }
        else if (canBeNull && entry.TargetNullValue is { } tnv &&
            WpfNativeDirectBindingPlanner.TryFormatTypedLiteral(tnv, entry.TargetPropertyType, out var tnvLiteral))
        {
            sb.Append(indent).Append("__target.").Append(Id(entry.TargetPropertyName))
                .Append(" = (").Append(valueExpr).Append(") ?? ").Append(tnvLiteral).AppendLine(";");
        }
        else
        {
            sb.Append(indent).Append("__target.").Append(Id(entry.TargetPropertyName))
                .Append(" = ").Append(valueExpr).AppendLine(";");
        }
        if (entry.ProfileSite is not null) sb.Append(indent).AppendLine("__txSample.Wrote = true;");
    }

    // WPF's own text properties turn null into an empty string or reject it. A custom property receives null.
    private static bool KeepsNullText(WpfNativeDirectBindingPlanner.DirectEntry entry) =>
        TypeMemberFinder.FindProperty(entry.TargetOwnerType, entry.TargetPropertyName)?.ContainingAssembly?.Name
            is not (null or "PresentationFramework" or "PresentationCore");

    private static string? DependencyProperty(WpfNativeDirectBindingPlanner.DirectEntry entry)
    {
        if (entry.IsConditionalGuard) return "WhenProperty";
        var name = entry.TargetPropertyName + "Property";
        for (var owner = entry.TargetOwnerType; owner is not null; owner = owner.BaseType)
            if (owner.GetMembers(name).OfType<IFieldSymbol>().Any(f => f.IsStatic &&
                f.DeclaredAccessibility == Accessibility.Public && f.Type.ToDisplayString() == "System.Windows.DependencyProperty"))
                return owner.ToDisplayString(SymbolDisplayFormat.FullyQualifiedFormat) + "." + name;
        return null;
    }

    private static void EmitMissingSource(StringBuilder sb, string indent, WpfNativeDirectBindingPlanner.DirectEntry entry)
    {
        if (UsesEditorText(entry))
        {
            // Two-way fallbacks stay with WPF. A missing source still owns a local empty string.
            sb.Append(indent).AppendLine("if (__target.Text.Length == 0) __target.Text = string.Empty;");
            sb.Append(indent).AppendLine("else TransferEditorText(__target, string.Empty, ref editorTextPath);");
            return;
        }
        if (entry.FallbackValue is null && DependencyProperty(entry) is { } dp)
        {
            // A failed path still occupies the binding's local value slot.
            sb.Append(indent).Append("RestoreDefault(__target, ").Append(dp).AppendLine(");");
            return;
        }
        // TargetNullValue applies only when the path resolves and its leaf is null.
        if (entry.TargetPropertyType.SpecialType == SpecialType.System_String)
        {
            var fallback = entry.FallbackValue ?? string.Empty;
            sb.Append(indent).Append("__target.").Append(Id(entry.TargetPropertyName))
                .Append(" = ").Append(SymbolDisplay.FormatLiteral(fallback, true)).AppendLine(";");
        }
        else if (entry.FallbackValue is { } raw &&
            WpfNativeDirectBindingPlanner.TryFormatTypedLiteral(raw, entry.TargetPropertyType, out var literal))
        {
            sb.Append(indent).Append("__target.").Append(Id(entry.TargetPropertyName))
                .Append(" = ").Append(literal).AppendLine(";");
        }
        else
        {
            sb.Append(indent).Append("__target.").Append(Id(entry.TargetPropertyName))
                .Append(" = default!;").AppendLine();
        }
    }
}
