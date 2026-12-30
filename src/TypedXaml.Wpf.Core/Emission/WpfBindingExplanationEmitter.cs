namespace TypedXaml.Wpf.Core.Emission;

// Appended to the profiler only for opted-in Debug builds. Per-target entries
// live on their target's dispatcher. No captured object, value or event handler
// may keep a window, template, expression or model alive.
internal static class WpfBindingExplanationEmitter
{
    internal static string Emit() => $$"""

        #nullable enable
        namespace TypedXaml.Wpf.Diagnostics
        {
            using TriggerTarget = global::System.Func<global::System.Windows.FrameworkElement?, global::System.Windows.FrameworkElement, global::System.Windows.DependencyProperty, bool>;

            internal static partial class BindingProfiler
            {
                private static class Instances
                {
                    internal static readonly global::System.Runtime.CompilerServices.ConditionalWeakTable<
                        global::System.Windows.DependencyObject, global::System.Collections.Generic.Dictionary<Site, Observation>> Targets = new();
                    internal static readonly global::System.Runtime.CompilerServices.ConditionalWeakTable<
                        global::System.Windows.Data.BindingBase, Site> Adapters = new();
                    internal static readonly global::System.Runtime.CompilerServices.ConditionalWeakTable<
                        object, MethodState> Methods = new();
                }

                // The generated command records the outcome as it runs. A debugger read
                // must never call the user's predicate or keep its parameter alive.
                internal sealed class MethodState
                {
                    private long revision;
                    internal string? Result;
                    internal bool Running { get; set; }

                    internal void Reset()
                    {
                        Result = null;
                        unchecked { revision++; }
                    }

                    internal bool Check<T, TParent>(global::System.Func<T, TParent, bool>? guard, T model, TParent parent)
                    {
                        var started = revision;
                        try
                        {
                            bool allowed = guard == null || guard(model, parent);
                            if (started == revision) Result = allowed ? "method-accepted" : "method-rejected";
                            return allowed;
                        }
                        catch
                        {
                            // Let the command's existing exception filter decide whether to
                            // reject the guard or propagate a fault to the caller.
                            if (started == revision) Result = "method-failed";
                            throw;
                        }
                    }
                }

                internal static MethodState ObserveMethod(object command) =>
                    Instances.Methods.GetValue(command, static _ => new MethodState());

                internal sealed class Observation
                {
                    internal readonly global::System.Windows.DependencyProperty? Property;
                    internal readonly TriggerTarget? Matches;
                    internal readonly bool FromTemplate;
                    internal readonly global::System.WeakReference<global::System.Windows.FrameworkElement>? Origin;
                    internal long Ticket;
                    internal string? State;
                    internal bool? Branch;

                    internal Observation(global::System.Windows.DependencyProperty? property, TriggerTarget? matches, bool fromTemplate,
                        global::System.Windows.FrameworkElement? origin)
                    {
                        Property = property;
                        Matches = matches;
                        FromTemplate = fromTemplate;
                        if (origin != null) Origin = new(origin);
                    }

                    internal bool Applies(global::System.Windows.FrameworkElement target, global::System.Windows.DependencyProperty dp)
                    {
                        if (Property == dp) return true;
                        global::System.Windows.FrameworkElement? origin = null;
                        if (Origin != null && !Origin.TryGetTarget(out origin)) return false;
                        return Matches?.Invoke(origin, target, dp) == true;
                    }

                    internal void Complete(long ticket, bool failed, bool? branch)
                    {
                        // A source getter or target setter can synchronously start
                        // another update. The latest read owns this observation.
                        if (ticket != Ticket) return;
                        State = failed ? "failed" : "success";
                        Branch = branch;
                    }
                }

                internal sealed partial class Site
                {
                    internal Sample Begin(global::System.Windows.DependencyObject element, global::System.Windows.DependencyProperty? property,
                        TriggerTarget? matches = null, bool template = false)
                    {
                        if (this == Store.Overflow) return Begin();
                        var origin = template ? element as global::System.Windows.FrameworkElement : null;
                        var fromTemplate = false;
                        if (template && element is global::System.Windows.FrameworkElement
                            { TemplatedParent: global::System.Windows.FrameworkElement presenter })
                        {
                            element = presenter;
                            fromTemplate = true;
                        }
                        var sites = Instances.Targets.GetOrCreateValue(element);
                        if (!sites.TryGetValue(this, out var current))
                            sites.Add(this, current = new Observation(property, matches, fromTemplate, origin));
                        current.State = null;
                        return new Sample(this) { Observation = current, Ticket = unchecked(++current.Ticket) };
                    }

                    internal void Forget(global::System.Windows.DependencyObject? element)
                    {
                        if (element != null && Instances.Targets.TryGetValue(element, out var sites)) sites.Remove(this);
                    }

                    internal void Attach(global::System.Windows.Data.BindingBase binding)
                    {
                        if (this == Store.Overflow) return;
                        lock (Instances.Adapters)
                        {
                            Instances.Adapters.Remove(binding);
                            Instances.Adapters.Add(binding, this);
                        }
                    }
                }

                // Template setters use namescope registrations. A mutable Name
                // on a sibling cannot prove where a setter actually applies.
                internal static bool IsTemplateTarget(global::System.Windows.FrameworkElement? origin,
                    global::System.Windows.FrameworkElement target, string name)
                {
                    if (origin?.TemplatedParent is not global::System.Windows.Controls.ContentPresenter
                        { ContentTemplate: { } template } presenter || !ReferenceEquals(target.TemplatedParent, presenter))
                        return false;
                    try { return ReferenceEquals(template.FindName(name, presenter), target); }
                    catch (global::System.InvalidOperationException) { return false; }
                }

                internal static void SaveExplanation(global::System.Windows.FrameworkElement target,
                    global::System.Windows.DependencyProperty property, string path) =>
                    global::System.IO.File.WriteAllText(path, Explain(target, property));

                // Single-line text for Watch/Immediate. Use exactly the same sanitized
                // observations as the capture file, including the active template instance.
                internal static string Describe(global::System.Windows.FrameworkElement target,
                    global::System.Windows.DependencyProperty property)
                {
                    using var report = global::System.Text.Json.JsonDocument.Parse(Explain(target, property));
                    var root = report.RootElement;
                    var name = root.GetProperty("name").GetString();
                    var text = new global::System.Text.StringBuilder(
                        string.IsNullOrEmpty(name) ? root.GetProperty("control").GetString() : name);
                    text.Append('.').Append(root.GetProperty("property").GetString());
                    if (property == global::System.Windows.UIElement.IsEnabledProperty)
                        text.Append(root.GetProperty("enabled").GetBoolean() ? " = true" : " = false");
                    else if (property == global::System.Windows.UIElement.IsVisibleProperty)
                        text.Append(root.GetProperty("visible").GetBoolean() ? " = true" : " = false");
                    text.Append(" (").Append(root.GetProperty("valueSource").GetString()).Append(')');
                    foreach (var cause in root.GetProperty("causes").EnumerateArray())
                        text.Append("  ").Append(cause.GetProperty("detail").GetString());
                    foreach (var entry in root.GetProperty("bindings").EnumerateArray())
                    {
                        text.Append("  ").Append(entry.GetProperty("target").GetString())
                            .Append(" [").Append(entry.GetProperty("engine").GetString()).Append("] ")
                            .Append(entry.GetProperty("state").GetString());
                        if (entry.GetProperty("branch").GetString() is { } branch)
                            text.Append(" (branch ").Append(branch).Append(')');
                        text.Append(" at ").Append(global::System.IO.Path.GetFileName(entry.GetProperty("file").GetString()))
                            .Append('(').Append(entry.GetProperty("line").GetInt32())
                            .Append(',').Append(entry.GetProperty("column").GetInt32()).Append(')');
                    }
                    return text.ToString();
                }

                internal static string Explain(global::System.Windows.FrameworkElement target,
                    global::System.Windows.DependencyProperty property)
                {
                    if (target is null) throw new global::System.ArgumentNullException(nameof(target));
                    if (property is null) throw new global::System.ArgumentNullException(nameof(property));
                    target.VerifyAccess();
                    using var stream = new global::System.IO.MemoryStream();
                    using var writer = new global::System.Text.Json.Utf8JsonWriter(stream);
                    writer.WriteStartObject();
                    writer.WriteNumber("schemaVersion", 1);
                    writer.WriteString("kind", "control");
                    var connected = !global::System.Object.ReferenceEquals(target.DataContext,
                        global::System.Windows.Data.BindingOperations.DisconnectedSource);
                    AppendControlExplanation(writer, target, property, connected);
                    writer.WriteStartArray("bindings");
                    var reported = new global::System.Collections.Generic.HashSet<Site>();
                    if (connected) AppendBindings(property);
                    if (connected && property == global::System.Windows.UIElement.IsEnabledProperty)
                    {
                        if (target is global::System.Windows.Controls.Primitives.ButtonBase)
                        {
                            AppendBindings(global::System.Windows.Controls.Primitives.ButtonBase.CommandProperty);
                            AppendBindings(global::System.Windows.Controls.Primitives.ButtonBase.CommandParameterProperty);
                        }
                        else if (target is global::System.Windows.Controls.MenuItem)
                        {
                            AppendBindings(global::System.Windows.Controls.MenuItem.CommandProperty);
                            AppendBindings(global::System.Windows.Controls.MenuItem.CommandParameterProperty);
                        }
                    }
                    writer.WriteEndArray();
                    writer.WriteEndObject();
                    writer.Flush();
                    return global::System.Text.Encoding.UTF8.GetString(stream.GetBuffer(), 0, (int)stream.Length);

                    void AppendBindings(global::System.Windows.DependencyProperty dp)
                    {
                        // WPF may share a binding between template instances. Only
                        // trust the expression actually installed on this target.
                        var expression = global::System.Windows.Data.BindingOperations.GetBindingExpressionBase(target, dp);
                        if (expression != null)
                        {
                            AppendAdapter(expression);
                            AppendObserved(target, dp, false, triggersOnly: true);
                            if (target.TemplatedParent is global::System.Windows.FrameworkElement presenterWithBinding)
                                AppendObserved(presenterWithBinding, dp, true, triggersOnly: true);
                            return;
                        }
                        AppendObserved(target, dp, false, triggersOnly: false);
                        if (target.TemplatedParent is global::System.Windows.FrameworkElement presenter)
                            AppendObserved(presenter, dp, true, triggersOnly: false);
                    }

                    void AppendAdapter(global::System.Windows.Data.BindingExpressionBase expression)
                    {
                        if (Instances.Adapters.TryGetValue(expression.ParentBindingBase, out var site))
                        {
                            var failed = expression.Status is global::System.Windows.Data.BindingStatus.PathError or
                                global::System.Windows.Data.BindingStatus.UpdateSourceError or
                                global::System.Windows.Data.BindingStatus.UpdateTargetError;
                            WriteSite(site, failed ? "failed" : "attached", null);
                        }
                        // A stock composite can own generated children. The active
                        // priority child is WPF's decision; do not replay fallback.
                        else if (expression is global::System.Windows.Data.PriorityBindingExpression { ActiveBindingExpression: { } active })
                            AppendAdapter(active);
                        else if (expression is global::System.Windows.Data.MultiBindingExpression multi)
                            foreach (var child in multi.BindingExpressions) AppendAdapter(child);
                    }

                    void AppendObserved(global::System.Windows.FrameworkElement owner, global::System.Windows.DependencyProperty dp, bool template, bool triggersOnly)
                    {
                        if (!Instances.Targets.TryGetValue(owner, out var sites)) return;
                        foreach (var entry in sites)
                            if (entry.Value.State is { } state && entry.Value.FromTemplate == template &&
                                (!triggersOnly || entry.Value.Matches != null) &&
                                entry.Value.Applies(target, dp))
                                WriteSite(entry.Key, state, entry.Value.Branch);
                    }

                    void WriteSite(Site site, string state, bool? branch)
                    {
                        if (!reported.Add(site)) return;
                        writer.WriteStartObject();
                        writer.WriteString("file", site.file);
                        writer.WriteNumber("line", site.line);
                        writer.WriteNumber("column", site.column);
                        writer.WriteString("documentHash", site.documentHash);
                        writer.WriteString("siteId", site.siteId);
                        writer.WriteString("member", site.member);
                        writer.WriteString("target", site.target);
                        writer.WriteString("engine", site.engine);
                        writer.WriteString("state", state);
                        writer.WriteString("branch", branch is bool decision ? (decision ? "true" : "false") : null);
                        writer.WriteEndObject();
                    }
                }

        {{WpfControlExplanationEmitter.Emit()}}
            }
        }
        #nullable restore
        """;
}
