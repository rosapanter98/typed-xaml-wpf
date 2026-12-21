using System;
using System.Collections.Generic;
using System.Linq;
using System.Text;
using Microsoft.CodeAnalysis;
using Microsoft.CodeAnalysis.CSharp;
using XamlToCSharpGenerator.Core.Models;
using TypedXaml.Wpf.Core.Native;

namespace TypedXaml.Wpf.Core.Emission;

/// <summary>Emits zero-boxing direct C# binding classes for views and DataTemplates (OneWay, OneTime, TwoWay + Debounce).</summary>
internal static class WpfNativeDirectBindingEmitter
{
    internal static string RootClassName(string identity) => "__TxDirectBinder_" + identity;
    internal static string TemplateClassName(string identity, int index) => $"__TxDirectTemplate_{identity}_{index}";

    internal static string Emit(
        XamlDocumentModel document,
        string identity,
        WpfNativeDirectBindingPlanner planner)
    {
        if (!planner.HasEntries || string.IsNullOrWhiteSpace(document.ClassName))
            return string.Empty;

        var sb = new StringBuilder(2048);
        sb.AppendLine();
        sb.AppendLine("#nullable enable");
        if (!string.IsNullOrWhiteSpace(document.ClassNamespace))
        {
            sb.Append("namespace ").AppendLine(document.ClassNamespace);
            sb.AppendLine("{");
        }
        var indent = string.IsNullOrWhiteSpace(document.ClassNamespace) ? "" : "    ";

        // Share the subscription type across the view and all its inline templates.
        var observation = "__TxObservation_" + identity;
        if (planner.RootEntries.Any(e => !e.OneTime) || planner.TemplateGroups.Any(g => g.Entries.Any(e => !e.OneTime)))
            EmitObservation(sb, observation);

        if (planner.RootEntries.Count > 0)
        {
            EmitBinderClass(sb, indent, observation, RootClassName(identity), "global::System.Windows.FrameworkElement",
                planner.RootEntries, isTemplate: false);
        }

        for (var i = 0; i < planner.TemplateGroups.Count; i++)
        {
            var group = planner.TemplateGroups[i];
            EmitBinderClass(sb, indent, observation, TemplateClassName(identity, i),
                "global::System.Windows.FrameworkElement", group.Entries, isTemplate: true);
        }

        if (!string.IsNullOrWhiteSpace(document.ClassNamespace))
            sb.AppendLine("}");
        sb.AppendLine("#nullable restore");

        return sb.ToString();
    }

    private static void EmitObservation(StringBuilder sb, string name)
    {
        // A view can be constructed, bound and discarded without ever receiving Unloaded.
        // Keep pre-load subscriptions weak, then use direct events while mounted.
        // Each subscription owns its queued callbacks, even when A -> B -> A reuses the same source.
        sb.AppendLine($$"""
            internal sealed class {{name}}
            {
                internal readonly global::System.ComponentModel.INotifyPropertyChanged Source;
                private readonly global::System.Windows.Threading.Dispatcher dispatcher;
                private global::System.ComponentModel.PropertyChangedEventHandler? notify;
                private bool mounted;

                internal {{name}}(global::System.Windows.FrameworkElement view,
                    global::System.ComponentModel.INotifyPropertyChanged source,
                    global::System.ComponentModel.PropertyChangedEventHandler notify)
                {
                    Source = source;
                    dispatcher = view.Dispatcher;
                    this.notify = notify;
                    mounted = view.IsLoaded;
                    if (mounted) Source.PropertyChanged += Changed;
                    else global::System.ComponentModel.PropertyChangedEventManager.AddHandler(Source, Changed, string.Empty);
                }

                internal void Mount()
                {
                    if (mounted) return;
                    global::System.ComponentModel.PropertyChangedEventManager.RemoveHandler(Source, Changed, string.Empty);
                    mounted = true;
                    Source.PropertyChanged += Changed;
                }

                internal void Detach()
                {
                    notify = null;
                    if (mounted) Source.PropertyChanged -= Changed;
                    else global::System.ComponentModel.PropertyChangedEventManager.RemoveHandler(Source, Changed, string.Empty);
                }

                private void Changed(object? sender, global::System.ComponentModel.PropertyChangedEventArgs e)
                {
                    if (!ReferenceEquals(sender, Source)) return;
                    if (dispatcher.CheckAccess()) notify?.Invoke(sender, e);
                    else dispatcher.BeginInvoke(new global::System.ComponentModel.PropertyChangedEventHandler(Changed), sender, e);
                }
            }
            """);
    }

    private static void EmitBinderClass(
        StringBuilder sb,
        string indent,
        string observation,
        string className,
        string hostTypeName,
        IReadOnlyList<WpfNativeDirectBindingPlanner.DirectEntry> entries,
        bool isTemplate)
    {
        var sourceType = entries[0].SourceType;
        var sourceTypeName = sourceType.ToDisplayString(SymbolDisplayFormat.FullyQualifiedFormat);
        var isSelfComponent = !isTemplate && sourceType.GetAttributes().Any(a => a.AttributeClass?.ToDisplayString() == "TypedXaml.Wpf.ComponentAttribute");
        var hasAnyOneWay = entries.Any(e => !e.OneTime);
        var hasAnyTwoWay = entries.Any(e => e.TwoWay != WpfNativeDirectBindingPlanner.TwoWayKind.None);

        var elementFields = new Dictionary<string, (string FieldName, string TypeName)>(StringComparer.Ordinal);
        foreach (var entry in entries)
        {
            if (!elementFields.ContainsKey(entry.ElementName))
                elementFields[entry.ElementName] = ("_el_" + elementFields.Count,
                    entry.TargetOwnerType.ToDisplayString(SymbolDisplayFormat.FullyQualifiedFormat));
        }

        sb.Append(indent).Append("internal static class ").AppendLine(className);
        sb.Append(indent).AppendLine("{");
        sb.Append(indent).AppendLine("    public static readonly global::System.Windows.DependencyProperty AttachProperty =");
        sb.Append(indent).Append("        global::System.Windows.DependencyProperty.RegisterAttached(\"Attach\", typeof(bool), typeof(")
            .Append(className).AppendLine("), new global::System.Windows.PropertyMetadata(false, OnAttachChanged));");
        sb.AppendLine();
        sb.Append(indent).AppendLine("    public static bool GetAttach(global::System.Windows.DependencyObject obj) => (bool)obj.GetValue(AttachProperty);");
        sb.Append(indent).AppendLine("    public static void SetAttach(global::System.Windows.DependencyObject obj, bool value) => obj.SetValue(AttachProperty, value);");
        sb.AppendLine();
        sb.Append(indent).AppendLine("    private static readonly global::System.Windows.DependencyProperty SessionProperty =");
        sb.Append(indent).Append("        global::System.Windows.DependencyProperty.RegisterAttached(\"Session\", typeof(Session), typeof(")
            .Append(className).AppendLine("));");
        sb.AppendLine();
        sb.Append(indent).AppendLine("    private static void OnAttachChanged(global::System.Windows.DependencyObject d, global::System.Windows.DependencyPropertyChangedEventArgs e)");
        sb.Append(indent).AppendLine("    {");
        sb.Append(indent).Append("        if (d is not ").Append(hostTypeName).AppendLine(" view) return;");
        sb.Append(indent).AppendLine("        if ((bool)e.NewValue && view.GetValue(SessionProperty) is null)");
        sb.Append(indent).AppendLine("            view.SetValue(SessionProperty, new Session(view));");
        sb.Append(indent).AppendLine("    }");
        sb.AppendLine();

        sb.Append(indent).AppendLine("    private sealed class Session");
        sb.Append(indent).AppendLine("    {");
        sb.Append(indent).Append("        private readonly ").Append(hostTypeName).AppendLine(" view;");
        foreach (var kv in elementFields)
            sb.Append(indent).Append("        private ").Append(kv.Value.TypeName).Append("? ").Append(kv.Value.FieldName).AppendLine(";");
        sb.Append(indent).Append("        private ").Append(sourceTypeName).AppendLine("? source;");
        if (hasAnyOneWay)
            sb.Append(indent).Append("        private ").Append(observation).AppendLine("? inpc;");
        if (hasAnyTwoWay)
        {
            sb.Append(indent).AppendLine("        private bool _writing;");
            sb.Append(indent).AppendLine("        private bool _twoWayWired;");
        }
        sb.Append(indent).AppendLine("        private bool attached;");
        sb.Append(indent).AppendLine("        private bool resolved;");

        for (var i = 0; i < entries.Count; i++)
        {
            if (entries[i].TwoWay != WpfNativeDirectBindingPlanner.TwoWayKind.None && entries[i].DebounceMilliseconds > 0)
                sb.Append(indent).Append("        private global::System.Windows.Threading.DispatcherTimer? _debounce_").Append(i).AppendLine(";");
            if (entries[i].TwoWay == WpfNativeDirectBindingPlanner.TwoWayKind.TextBoxLostFocus)
                sb.Append(indent).Append("        private bool _edited_").Append(i).AppendLine(";");
        }

        var hopFields = new List<(int EntryIndex, int HopIndex, string FieldName, WpfNativeDirectBindingPlanner.DirectEntry Entry)>();
        for (var i = 0; i < entries.Count; i++)
        {
            var entry = entries[i];
            if (entry.OneTime || entry.Steps.Length <= 1) continue;
            for (var h = 0; h < entry.Steps.Length - 1; h++)
            {
                if (entry.Steps[h].IsValueType) continue;
                var field = $"_hop_{i}_{h}";
                hopFields.Add((i, h, field, entry));
                sb.Append(indent).Append("        private ").Append(observation).Append("? ").Append(field).AppendLine(";");
            }
        }

        sb.AppendLine();
        sb.Append(indent).Append("        internal Session(").Append(hostTypeName).AppendLine(" view)");
        sb.Append(indent).AppendLine("        {");
        sb.Append(indent).AppendLine("            this.view = view;");
        sb.Append(indent).AppendLine("            this.attached = true;");
        sb.Append(indent).AppendLine("            view.DataContextChanged += OnDataContextChanged;");
        sb.Append(indent).AppendLine("            view.Loaded += OnLoaded;");
        sb.Append(indent).AppendLine("            global::System.Windows.PresentationSource.AddSourceChangedHandler(view, OnSourceChanged);");
        if (isSelfComponent)
            sb.Append(indent).Append("            BindSource(view is ").Append(sourceTypeName).AppendLine(" ? view : view.DataContext);");
        else
            sb.Append(indent).AppendLine("            BindSource(view.DataContext);");
        sb.Append(indent).AppendLine("        }");
        sb.AppendLine();

        sb.Append(indent).AppendLine("        private void ResolveTargets()");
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
        sb.Append(indent).Append("            resolved = ");
        sb.Append(string.Join(" && ", elementFields.Values.Select(v => v.FieldName + " is not null")));
        sb.AppendLine(";");
        if (hasAnyTwoWay)
            sb.Append(indent).AppendLine("            if (resolved && !_twoWayWired) WireTwoWay();");
        sb.Append(indent).AppendLine("        }");
        sb.AppendLine();

        sb.Append(indent).AppendLine("        private void OnLoaded(object sender, global::System.Windows.RoutedEventArgs e)");
        sb.Append(indent).AppendLine("        {");
        sb.Append(indent).AppendLine("            ResolveTargets();");
        if (hasAnyOneWay)
            sb.Append(indent).AppendLine("            inpc?.Mount();");
        foreach (var hop in hopFields)
            sb.Append(indent).Append("            ").Append(hop.FieldName).AppendLine("?.Mount();");
        sb.Append(indent).AppendLine("            if (source is not null) UpdateAll();");
        sb.Append(indent).AppendLine("        }");
        sb.AppendLine();

        if (isSelfComponent)
            sb.Append(indent).Append("        private void OnDataContextChanged(object sender, global::System.Windows.DependencyPropertyChangedEventArgs e) { if (view is not ").Append(sourceTypeName).AppendLine(") BindSource(e.NewValue); }");
        else
            sb.Append(indent).AppendLine("        private void OnDataContextChanged(object sender, global::System.Windows.DependencyPropertyChangedEventArgs e) => BindSource(e.NewValue);");
        sb.AppendLine();
        sb.Append(indent).AppendLine("        private void OnSourceChanged(object? sender, global::System.Windows.SourceChangedEventArgs e)");
        sb.Append(indent).AppendLine("        {");
        sb.Append(indent).AppendLine("            if (e.NewSource is null)");
        sb.Append(indent).AppendLine("            {");
        sb.Append(indent).AppendLine("                attached = false;");
        sb.Append(indent).AppendLine("                Unsubscribe();");
        sb.Append(indent).AppendLine("            }");
        sb.Append(indent).AppendLine("            else if (!attached)");
        sb.Append(indent).AppendLine("            {");
        sb.Append(indent).AppendLine("                attached = true;");
        if (isSelfComponent)
            sb.Append(indent).Append("                BindSource(view is ").Append(sourceTypeName).AppendLine(" ? view : view.DataContext);");
        else
            sb.Append(indent).AppendLine("                BindSource(view.DataContext);");
        sb.Append(indent).AppendLine("            }");
        sb.Append(indent).AppendLine("        }");
        sb.AppendLine();

        sb.Append(indent).AppendLine("        private void BindSource(object? dataContext)");
        sb.Append(indent).AppendLine("        {");
        sb.Append(indent).AppendLine("            Unsubscribe();");
        sb.Append(indent).AppendLine("            if (!attached || global::System.Object.ReferenceEquals(dataContext, global::System.Windows.Data.BindingOperations.DisconnectedSource)) return;");
        sb.Append(indent).Append("            if (dataContext is not ").Append(sourceTypeName).AppendLine(" typed)");
        sb.Append(indent).AppendLine("            {");
        sb.Append(indent).AppendLine("                ResolveTargets();");
        // A missing source must release the old row's values, including commands.
        // Clearing the local value restores WPF styles and property metadata.
        foreach (var entry in entries)
        {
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
            sb.Append(indent).AppendLine("                inpc = new(view, notifier, OnSourcePropertyChanged);");
            sb.Append(indent).AppendLine("            }");
        }
        sb.Append(indent).AppendLine("            ResolveTargets();");
        sb.Append(indent).AppendLine("            UpdateAll();");
        sb.Append(indent).AppendLine("        }");
        sb.AppendLine();

        sb.Append(indent).AppendLine("        private void Unsubscribe()");
        sb.Append(indent).AppendLine("        {");
        sb.Append(indent).AppendLine("            source = null;");
        if (hasAnyOneWay)
        {
            sb.Append(indent).AppendLine("            inpc?.Detach();");
            sb.Append(indent).AppendLine("            inpc = null;");
        }
        foreach (var hop in hopFields)
        {
            sb.Append(indent).Append("            ").Append(hop.FieldName).Append("?.Detach(); ").Append(hop.FieldName).AppendLine(" = null;");
        }
        for (var i = 0; i < entries.Count; i++)
        {
            if (entries[i].TwoWay != WpfNativeDirectBindingPlanner.TwoWayKind.None && entries[i].DebounceMilliseconds > 0)
                sb.Append(indent).Append("            _debounce_").Append(i).AppendLine("?.Stop();");
        }
        sb.Append(indent).AppendLine("        }");
        sb.AppendLine();

        if (hasAnyTwoWay)
        {
            EmitTwoWayWiring(sb, indent, entries, elementFields);
        }

        sb.Append(indent).AppendLine("        private void UpdateAll(bool includeOneTime = true)");
        sb.Append(indent).AppendLine("        {");
        sb.Append(indent).AppendLine("            if (source is null) return;");
        // Apply ItemsSource before SelectedItem/SelectedIndex/SelectedValue so Selector selection is never clobbered
        for (var i = 0; i < entries.Count; i++)
            if (entries[i].TargetPropertyName == "ItemsSource")
                sb.Append(indent).Append(entries[i].OneTime ? "            if (includeOneTime) Update_" : "            Update_").Append(i).AppendLine("();");
        for (var i = 0; i < entries.Count; i++)
            if (entries[i].TargetPropertyName != "ItemsSource")
                sb.Append(indent).Append(entries[i].OneTime ? "            if (includeOneTime) Update_" : "            Update_").Append(i).AppendLine("();");
        sb.Append(indent).AppendLine("        }");
        sb.AppendLine();

        if (hasAnyOneWay)
        {
            sb.Append(indent).AppendLine("        private void OnSourcePropertyChanged(object? sender, global::System.ComponentModel.PropertyChangedEventArgs e)");
            sb.Append(indent).AppendLine("        {");
            sb.Append(indent).AppendLine("            if (source is null) return;");
            sb.Append(indent).AppendLine("            switch (e.PropertyName)");
            sb.Append(indent).AppendLine("            {");
            foreach (var group in entries
                .Select((entry, index) => (entry, index))
                .Where(x => !x.entry.OneTime)
                .SelectMany(x => x.entry.IsExpression
                    ? x.entry.ExpressionObservedProperties.Select(prop => (Prop: prop, Index: x.index))
                    : new[] { (Prop: x.entry.Steps[0].PropertyName, Index: x.index) })
                .GroupBy(x => x.Prop, StringComparer.Ordinal))
            {
                sb.Append(indent).Append("                case ").Append(SymbolDisplay.FormatLiteral(group.Key, true)).AppendLine(":");
                foreach (var item in group)
                    sb.Append(indent).Append("                    Update_").Append(item.Index).AppendLine("();");
                sb.Append(indent).AppendLine("                    break;");
            }
            sb.Append(indent).AppendLine("                case null:");
            sb.Append(indent).AppendLine("                case \"\":");
            sb.Append(indent).AppendLine("                    UpdateAll(includeOneTime: false);");
            sb.Append(indent).AppendLine("                    break;");
            sb.Append(indent).AppendLine("            }");
            sb.Append(indent).AppendLine("        }");
            sb.AppendLine();
        }

        foreach (var hop in hopFields)
        {
            var nextProp = hop.Entry.Steps[hop.HopIndex + 1].PropertyName;
            sb.Append(indent).Append("        private void OnHop_").Append(hop.EntryIndex).Append('_').Append(hop.HopIndex)
                .AppendLine("(object? sender, global::System.ComponentModel.PropertyChangedEventArgs e)");
            sb.Append(indent).AppendLine("        {");
            sb.Append(indent).AppendLine("            if (source is null) return;");
            sb.Append(indent).Append("            if (string.IsNullOrEmpty(e.PropertyName) || e.PropertyName == ")
                .Append(SymbolDisplay.FormatLiteral(nextProp, true)).AppendLine(")");
            sb.Append(indent).AppendLine("            {");
            sb.Append(indent).Append("                Update_").Append(hop.EntryIndex).AppendLine("();");
            sb.Append(indent).AppendLine("            }");
            sb.Append(indent).AppendLine("        }");
            sb.AppendLine();
        }

        for (var i = 0; i < entries.Count; i++)
        {
            var entry = entries[i];
            var targetField = elementFields[entry.ElementName].FieldName;
            sb.Append(indent).Append("        private void Update_").Append(i).AppendLine("()");
            sb.Append(indent).AppendLine("        {");
            sb.Append(indent).AppendLine("            if (source is not { } __src) return;");
            sb.Append(indent).Append("            var __target = ").Append(targetField).AppendLine(";");
            sb.Append(indent).AppendLine("            if (__target is null) return;");

            var guardWriting = entry.TwoWay != WpfNativeDirectBindingPlanner.TwoWayKind.None ||
                (hasAnyTwoWay && entry.TargetPropertyName == "ItemsSource");
            if (guardWriting)
            {
                if (entry.TwoWay == WpfNativeDirectBindingPlanner.TwoWayKind.TextBoxLostFocus)
                    sb.Append(indent).Append("            _edited_").Append(i).AppendLine(" = false;");
                if (entry.TwoWay != WpfNativeDirectBindingPlanner.TwoWayKind.None && entry.DebounceMilliseconds > 0)
                    sb.Append(indent).Append("            _debounce_").Append(i).AppendLine("?.Stop();");
                sb.Append(indent).AppendLine("            var wasWriting = _writing;");
                sb.Append(indent).AppendLine("            _writing = true;");
                sb.Append(indent).AppendLine("            try");
                sb.Append(indent).AppendLine("            {");
                EmitUpdateBody(sb, indent + "                ", i, entry);
                sb.Append(indent).AppendLine("            }");
                sb.Append(indent).AppendLine("            finally { _writing = wasWriting; }");
            }
            else
            {
                EmitUpdateBody(sb, indent + "            ", i, entry);
            }
            sb.Append(indent).AppendLine("        }");
        }

        sb.Append(indent).AppendLine("    }");
        sb.Append(indent).AppendLine("}");
    }

    private static void EmitTwoWayWiring(
        StringBuilder sb,
        string indent,
        IReadOnlyList<WpfNativeDirectBindingPlanner.DirectEntry> entries,
        Dictionary<string, (string FieldName, string TypeName)> elementFields)
    {
        if (entries.Any(entry => entry.TwoWay == WpfNativeDirectBindingPlanner.TwoWayKind.TextBoxPropertyChanged))
        {
            // TextChanged includes IME preedit. WPF can consume the final TextInput itself,
            // so listen even for handled events and read the final text after the class handler.
            sb.Append(indent).AppendLine("        private static void WireEditor(global::System.Windows.Controls.TextBox editor, global::System.Action write, global::System.Action? pause = null)");
            sb.Append(indent).AppendLine("        {");
            sb.Append(indent).AppendLine("            bool composing = false;");
            sb.Append(indent).AppendLine("            editor.AddHandler(global::System.Windows.Input.TextCompositionManager.PreviewTextInputStartEvent,");
            sb.Append(indent).AppendLine("                new global::System.Windows.Input.TextCompositionEventHandler((_, _) => { composing = true; pause?.Invoke(); }), true);");
            sb.Append(indent).AppendLine("            editor.TextChanged += (_, _) => { if (!composing) write(); };");
            sb.Append(indent).AppendLine("            editor.AddHandler(global::System.Windows.Input.TextCompositionManager.TextInputEvent,");
            sb.Append(indent).AppendLine("                new global::System.Windows.Input.TextCompositionEventHandler((_, _) => { if (composing) { composing = false; write(); } }), true);");
            sb.Append(indent).AppendLine("        }");
        }
        sb.Append(indent).AppendLine("        private void WireTwoWay()");
        sb.Append(indent).AppendLine("        {");
        sb.Append(indent).AppendLine("            _twoWayWired = true;");
        for (var i = 0; i < entries.Count; i++)
        {
            var entry = entries[i];
            if (entry.TwoWay == WpfNativeDirectBindingPlanner.TwoWayKind.None) continue;
            var field = elementFields[entry.ElementName].FieldName;
            switch (entry.TwoWay)
            {
                case WpfNativeDirectBindingPlanner.TwoWayKind.TextBoxPropertyChanged:
                    if (entry.DebounceMilliseconds > 0)
                    {
                        sb.Append(indent).Append("            if (").Append(field).Append(" is not null) { WireEditor(").Append(field).Append(", OnWrite_").Append(i).Append(", () => _debounce_").Append(i).Append("?.Stop()); ")
                            .Append(field).Append(".LostFocus += (_, _) => { if (_debounce_").Append(i).Append("?.IsEnabled == true) { _debounce_").Append(i).Append(".Stop(); CommitWrite_").Append(i).AppendLine("(); } }; }");
                    }
                    else
                    {
                        sb.Append(indent).Append("            if (").Append(field).Append(" is not null) WireEditor(").Append(field).Append(", OnWrite_").Append(i).AppendLine(");");
                    }
                    break;
                case WpfNativeDirectBindingPlanner.TwoWayKind.TextBoxLostFocus:
                    // A focus change alone must not write to a fresh or recycled draft.
                    sb.Append(indent).Append("            if (").Append(field).AppendLine(" is not null)");
                    sb.Append(indent).AppendLine("            {");
                    sb.Append(indent).Append("                ").Append(field).Append(".TextChanged += (_, _) => { if (!_writing && source is not null) _edited_").Append(i).AppendLine(" = true; };");
                    sb.Append(indent).Append("                ").Append(field).AppendLine(".LostFocus += (_, _) =>");
                    sb.Append(indent).AppendLine("                {");
                    sb.Append(indent).Append("                    if (!_edited_").Append(i).AppendLine(") return;");
                    sb.Append(indent).Append("                    _edited_").Append(i).AppendLine(" = false;");
                    sb.Append(indent).Append("                    OnWrite_").Append(i).AppendLine("();");
                    sb.Append(indent).AppendLine("                };");
                    sb.Append(indent).AppendLine("            }");
                    break;
                case WpfNativeDirectBindingPlanner.TwoWayKind.ToggleButtonChecked:
                    sb.Append(indent).Append("            if (").Append(field).Append(" is not null) { ").Append(field).Append(".Checked += (_, _) => OnWrite_").Append(i).Append("(); ")
                        .Append(field).Append(".Unchecked += (_, _) => OnWrite_").Append(i).Append("(); ")
                        .Append(field).Append(".Indeterminate += (_, _) => OnWrite_").Append(i).AppendLine("(); }");
                    break;
                case WpfNativeDirectBindingPlanner.TwoWayKind.RangeBaseValue:
                    sb.Append(indent).Append("            if (").Append(field).Append(" is not null) ").Append(field).Append(".ValueChanged += (_, _) => OnWrite_").Append(i).AppendLine("();");
                    break;
                case WpfNativeDirectBindingPlanner.TwoWayKind.SelectorSelectedItem:
                case WpfNativeDirectBindingPlanner.TwoWayKind.SelectorSelectedIndex:
                case WpfNativeDirectBindingPlanner.TwoWayKind.SelectorSelectedValue:
                    sb.Append(indent).Append("            if (").Append(field).Append(" is not null) ").Append(field).Append(".SelectionChanged += (_, _) => OnWrite_").Append(i).AppendLine("();");
                    break;
                case WpfNativeDirectBindingPlanner.TwoWayKind.DatePickerSelectedDate:
                    sb.Append(indent).Append("            if (").Append(field).Append(" is not null) ").Append(field).Append(".SelectedDateChanged += (_, _) => OnWrite_").Append(i).AppendLine("();");
                    break;
                case WpfNativeDirectBindingPlanner.TwoWayKind.ExpanderExpanded:
                    sb.Append(indent).Append("            if (").Append(field).Append(" is not null) { ").Append(field).Append(".Expanded += (_, _) => OnWrite_").Append(i).Append("(); ")
                        .Append(field).Append(".Collapsed += (_, _) => OnWrite_").Append(i).AppendLine("(); }");
                    break;
                case WpfNativeDirectBindingPlanner.TwoWayKind.PopupOpen:
                    sb.Append(indent).Append("            if (").Append(field).Append(" is not null) { ").Append(field).Append(".Opened += (_, _) => OnWrite_").Append(i).Append("(); ")
                        .Append(field).Append(".Closed += (_, _) => OnWrite_").Append(i).AppendLine("(); }");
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
                sb.Append(indent).AppendLine("            if (_writing || source is null) return;");
                sb.Append(indent).Append("            if (_debounce_").Append(i).AppendLine(" is null)");
                sb.Append(indent).AppendLine("            {");
                sb.Append(indent).Append("                _debounce_").Append(i)
                    .Append(" = new global::System.Windows.Threading.DispatcherTimer { Interval = global::System.TimeSpan.FromMilliseconds(")
                    .Append(entry.DebounceMilliseconds).AppendLine(") };");
                sb.Append(indent).Append("                _debounce_").Append(i).Append(".Tick += (_, _) => { _debounce_").Append(i).Append(".Stop(); CommitWrite_").Append(i).AppendLine("(); };");
                sb.Append(indent).AppendLine("            }");
                sb.Append(indent).Append("            _debounce_").Append(i).AppendLine(".Stop();");
                sb.Append(indent).Append("            _debounce_").Append(i).AppendLine(".Start();");
                sb.Append(indent).AppendLine("        }");
                sb.Append(indent).Append("        private void CommitWrite_").Append(i).AppendLine("()");
            }
            else
            {
                sb.Append(indent).Append("        private void OnWrite_").Append(i).AppendLine("()");
            }
            sb.Append(indent).AppendLine("        {");
            sb.Append(indent).Append("            if (_writing || source is not { } __src || ").Append(field).AppendLine(" is null) return;");
            // Source setters may synchronously notify other editors. Only guard
            // target assignments above, so these notifications reach sibling controls.
            var ownerExpr = "__src";
            for (var h = 0; h < entry.Steps.Length - 1; h++)
            {
                var step = entry.Steps[h];
                var v = $"__w{h}";
                sb.Append(indent).Append("            var ").Append(v).Append(" = ").Append(ownerExpr).Append('.').Append(Id(step.PropertyName)).AppendLine(";");
                if (!step.IsValueType)
                    sb.Append(indent).Append("            if (").Append(v).AppendLine(" is null) return;");
                ownerExpr = v;
            }
            var leaf = entry.Steps[entry.Steps.Length - 1];
            if (entry.TwoWay is WpfNativeDirectBindingPlanner.TwoWayKind.SelectorSelectedItem or WpfNativeDirectBindingPlanner.TwoWayKind.SelectorSelectedValue)
            {
                var propAccess = entry.TwoWay == WpfNativeDirectBindingPlanner.TwoWayKind.SelectorSelectedItem ? ".SelectedItem" : ".SelectedValue";
                var leafTypeName = leaf.PropertyType.ToDisplayString(SymbolDisplayFormat.FullyQualifiedFormat).TrimEnd('?');
                sb.Append(indent).Append("            var __sel = ").Append(field).Append(propAccess).AppendLine(";");
                sb.Append(indent).Append("            if (__sel is null || __sel is ").Append(leafTypeName).Append(") ")
                    .Append(ownerExpr).Append('.').Append(Id(leaf.PropertyName)).Append(" = (__sel as ").Append(leafTypeName).AppendLine(")!;");
            }
            else
            {
                var readExpr = entry.TwoWay switch
                {
                    WpfNativeDirectBindingPlanner.TwoWayKind.TextBoxPropertyChanged or WpfNativeDirectBindingPlanner.TwoWayKind.TextBoxLostFocus => field + ".Text",
                    WpfNativeDirectBindingPlanner.TwoWayKind.ToggleButtonChecked => leaf.PropertyType.SpecialType == SpecialType.System_Boolean ? $"({field}.IsChecked == true)" : $"{field}.IsChecked",
                    WpfNativeDirectBindingPlanner.TwoWayKind.RangeBaseValue => field + ".Value",
                    WpfNativeDirectBindingPlanner.TwoWayKind.SelectorSelectedIndex => field + ".SelectedIndex",
                    WpfNativeDirectBindingPlanner.TwoWayKind.DatePickerSelectedDate => field + ".SelectedDate",
                    WpfNativeDirectBindingPlanner.TwoWayKind.ExpanderExpanded => field + ".IsExpanded",
                    WpfNativeDirectBindingPlanner.TwoWayKind.PopupOpen => field + ".IsOpen",
                    _ => "default!"
                };
                sb.Append(indent).Append("            ").Append(ownerExpr).Append('.').Append(Id(leaf.PropertyName)).Append(" = ").Append(readExpr).AppendLine(";");
            }
            sb.Append(indent).AppendLine("        }");
            sb.AppendLine();
        }
    }

    private static void EmitUpdateBody(StringBuilder sb, string indent, int entryIndex, WpfNativeDirectBindingPlanner.DirectEntry entry)
    {
        if (entry.IsExpression)
        {
            sb.Append(indent).AppendLine("var __context = __src;");
            var expr = "(" + entry.ExpressionCode + ")";
            if (entry.TargetPropertyType.SpecialType == SpecialType.System_String)
            {
                var rt = entry.ExpressionResultType;
                if (rt?.SpecialType == SpecialType.System_String)
                    sb.Append(indent).Append("__target.").Append(Id(entry.TargetPropertyName)).Append(" = ").Append(expr).AppendLine(" ?? \"\";");
                else if (rt is { IsValueType: true })
                    sb.Append(indent).Append("__target.").Append(Id(entry.TargetPropertyName)).Append(" = ").Append(expr).AppendLine(".ToString();");
                else if (rt is null)
                    sb.Append(indent).Append("__target.").Append(Id(entry.TargetPropertyName)).Append(" = ((object?)").Append(expr).AppendLine(")?.ToString() ?? \"\";");
                else
                    sb.Append(indent).Append("__target.").Append(Id(entry.TargetPropertyName)).Append(" = ").Append(expr).AppendLine("?.ToString() ?? \"\";");
            }
            else
            {
                sb.Append(indent).Append("__target.").Append(Id(entry.TargetPropertyName)).Append(" = ").Append(expr).AppendLine(";");
            }
            return;
        }
        if (entry.Steps.Length == 1)
        {
            EmitAssignment(sb, indent, entry, "__src." + Id(entry.Steps[0].PropertyName));
            return;
        }
        var curExpr = "__src";
        for (var h = 0; h < entry.Steps.Length - 1; h++)
        {
            var step = entry.Steps[h];
            var hopVar = $"__v{h}";
            sb.Append(indent).Append("var ").Append(hopVar).Append(" = ").Append(curExpr).Append('.').Append(Id(step.PropertyName)).AppendLine(";");
            if (!entry.OneTime && !step.IsValueType)
            {
                var field = $"_hop_{entryIndex}_{h}";
                var handler = $"OnHop_{entryIndex}_{h}";
                sb.Append(indent).Append("var __n").Append(h).Append(" = (object?)").Append(hopVar).AppendLine(" as global::System.ComponentModel.INotifyPropertyChanged;");
                sb.Append(indent).Append("if (!ReferenceEquals(").Append(field).Append("?.Source, __n").Append(h).AppendLine("))");
                sb.Append(indent).AppendLine("{");
                sb.Append(indent).Append("    ").Append(field).AppendLine("?.Detach();");
                sb.Append(indent).Append("    ").Append(field).Append(" = __n").Append(h).Append(" is null ? null : new(view, __n").Append(h).Append(", ").Append(handler).AppendLine(");");
                sb.Append(indent).AppendLine("}");
            }
            if (!step.IsValueType || (step.PropertyType is INamedTypeSymbol { OriginalDefinition.SpecialType: SpecialType.System_Nullable_T } &&
                                      entry.Steps[h + 1].PropertyName == "Value"))
            {
                sb.Append(indent).Append("if (").Append(hopVar).AppendLine(" is null)");
                sb.Append(indent).AppendLine("{");
                if (!entry.OneTime)
                {
                    for (var d = h + 1; d < entry.Steps.Length - 1; d++)
                    {
                        if (entry.Steps[d].IsValueType) continue;
                        var downField = $"_hop_{entryIndex}_{d}";
                        sb.Append(indent).Append("    ").Append(downField).Append("?.Detach(); ").Append(downField).AppendLine(" = null;");
                    }
                }
                EmitMissingSource(sb, indent + "    ", entry);
                sb.Append(indent).AppendLine("    return;");
                sb.Append(indent).AppendLine("}");
            }
            curExpr = hopVar;
        }
        EmitAssignment(sb, indent, entry, curExpr + "." + Id(entry.Steps[entry.Steps.Length - 1].PropertyName));
    }

    private static string Id(string name) =>
        SyntaxFacts.GetKeywordKind(name) == SyntaxKind.None ? name : "@" + name;

    private static void EmitAssignment(StringBuilder sb, string indent, WpfNativeDirectBindingPlanner.DirectEntry entry, string valueExpr)
    {
        var leafType = entry.Steps[entry.Steps.Length - 1].PropertyType;
        var isNullableValueType = leafType is INamedTypeSymbol { OriginalDefinition.SpecialType: SpecialType.System_Nullable_T };
        var canBeNull = !leafType.IsValueType || isNullableValueType;
        var targetIsString = entry.TargetPropertyType.SpecialType == SpecialType.System_String;
        if (targetIsString)
        {
            var nullVal = entry.TargetNullValue is not null ? SymbolDisplay.FormatLiteral(entry.TargetNullValue, true) : "\"\"";
            if (entry.StringFormat is not null)
            {
                var fmt = entry.StringFormat.Contains("{0", StringComparison.Ordinal) ? entry.StringFormat : "{0:" + entry.StringFormat + "}";
                if (canBeNull && entry.TargetNullValue is not null)
                {
                    sb.Append(indent).Append("__target.").Append(entry.TargetPropertyName)
                        .Append(" = (").Append(valueExpr).Append(") is { } __fmtVal ? string.Format(global::System.Globalization.CultureInfo.CurrentCulture, ")
                        .Append(SymbolDisplay.FormatLiteral(fmt, true)).Append(", __fmtVal) : ").Append(nullVal).AppendLine(";");
                }
                else
                {
                    sb.Append(indent).Append("__target.").Append(entry.TargetPropertyName)
                        .Append(" = string.Format(global::System.Globalization.CultureInfo.CurrentCulture, ")
                        .Append(SymbolDisplay.FormatLiteral(fmt, true)).Append(", ").Append(valueExpr).AppendLine(");");
                }
            }
            else if (leafType.SpecialType == SpecialType.System_String)
            {
                if (entry.TwoWay is WpfNativeDirectBindingPlanner.TwoWayKind.TextBoxPropertyChanged or WpfNativeDirectBindingPlanner.TwoWayKind.TextBoxLostFocus)
                {
                    sb.Append(indent).Append("var __nextText = ").Append(valueExpr).Append(" ?? ").Append(nullVal).AppendLine(";");
                    sb.Append(indent).Append("if (!string.Equals(__target.").Append(entry.TargetPropertyName)
                        .Append(", __nextText, global::System.StringComparison.Ordinal)) __target.")
                        .Append(entry.TargetPropertyName).AppendLine(" = __nextText;");
                }
                else
                {
                    sb.Append(indent).Append("__target.").Append(entry.TargetPropertyName)
                        .Append(" = ").Append(valueExpr).Append(" ?? ").Append(nullVal).AppendLine(";");
                }
            }
            else if (!canBeNull)
            {
                sb.Append(indent).Append("__target.").Append(entry.TargetPropertyName)
                    .Append(" = ").Append(valueExpr).AppendLine(".ToString();");
            }
            else
            {
                sb.Append(indent).Append("__target.").Append(entry.TargetPropertyName)
                    .Append(" = (").Append(valueExpr).Append(")?.ToString() ?? ").Append(nullVal).AppendLine(";");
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
    }

    private static void EmitMissingSource(StringBuilder sb, string indent, WpfNativeDirectBindingPlanner.DirectEntry entry)
    {
        if (entry.FallbackValue is null)
        {
            for (var owner = entry.TargetOwnerType; owner is not null; owner = owner.BaseType)
            {
                var name = entry.TargetPropertyName + "Property";
                if (owner.GetMembers(name).OfType<IFieldSymbol>().Any(f => f.IsStatic &&
                    f.DeclaredAccessibility == Accessibility.Public && f.Type.ToDisplayString() == "System.Windows.DependencyProperty"))
                {
                    sb.Append(indent).Append("__target.ClearValue(").Append(owner.ToDisplayString(SymbolDisplayFormat.FullyQualifiedFormat))
                        .Append('.').Append(name).AppendLine(");");
                    return;
                }
            }
        }
        // TargetNullValue applies only when the path resolves and its leaf is null.
        if (entry.TargetPropertyType.SpecialType == SpecialType.System_String)
        {
            var fallback = entry.FallbackValue ?? string.Empty;
            sb.Append(indent).Append("__target.").Append(entry.TargetPropertyName)
                .Append(" = ").Append(SymbolDisplay.FormatLiteral(fallback, true)).AppendLine(";");
        }
        else if (entry.FallbackValue is { } raw &&
            WpfNativeDirectBindingPlanner.TryFormatTypedLiteral(raw, entry.TargetPropertyType, out var literal))
        {
            sb.Append(indent).Append("__target.").Append(entry.TargetPropertyName)
                .Append(" = ").Append(literal).AppendLine(";");
        }
        else
        {
            sb.Append(indent).Append("__target.").Append(entry.TargetPropertyName)
                .Append(" = default!;").AppendLine();
        }
    }
}
