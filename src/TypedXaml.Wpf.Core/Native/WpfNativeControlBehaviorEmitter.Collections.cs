using System.Collections.Generic;
using System.Linq;
using System.Text;
using TypedXaml.Wpf.Core.Emission;

namespace TypedXaml.Wpf.Core.Native;

internal static partial class WpfNativeControlBehaviorEmitter
{
    private const string RecoverableFilterFailure =
        "catch (global::System.Exception error) when (!(error is global::System.OutOfMemoryException || " +
        "error is global::System.StackOverflowException || error is global::System.AccessViolationException || " +
        "error is global::System.OperationCanceledException)) { return false; }";

    // Several grids can share one generated owner. A trimmed text search and an
    // exact lookup key at the same ordinal need different change callbacks.
    internal static string ColumnFilterName(int index, WpfNativeColumnFilterKind kind) =>
        (kind == WpfNativeColumnFilterKind.StringContains ? "ColumnFilter" : "ColumnFilterExact") + index;

    private static string ColumnFilterName(int index, WpfNativeColumnFilter filter) =>
        filter.HeaderSlot < 0 ? ColumnFilterName(index, filter.Kind) : "HeaderFilter" + filter.HeaderSlot;

    private static string EmitCollections(string owner, IReadOnlyList<WpfNativeCollectionPlan>? plans)
    {
        if (plans is not { Count: > 0 }) return string.Empty;
        var search = plans.Any(p => p.SearchMembers.Count != 0);
        var lookupPlans = plans.Where(p => p.SearchMembers.Any(m => m.LookupId >= 0)).ToArray();
        var lookupSearch = lookupPlans.Length != 0;
        var slots = plans.SelectMany(p => p.ColumnFilters.Select((filter, index) =>
            (Name: ColumnFilterName(index, filter), Text: filter.Kind == WpfNativeColumnFilterKind.StringContains)))
            .Distinct().ToArray();
        var dynamicFilter = search || slots.Length > 0;
        var needSearchCallback = search || slots.Any(slot => slot.Text);
        var needFilterCallback = slots.Any(slot => !slot.Text);
        var factories = new StringBuilder();
        static bool HeadersOnly(WpfNativeCollectionPlan plan) =>
            plan.Filter is null && plan.SearchMembers.Count == 0 && plan.ColumnFilters.Count != 0 &&
            plan.ColumnFilters.All(f => f.HeaderSlot >= 0);

        static string Contains(string read, string term) =>
            read + "?.IndexOf(" + term + ", global::System.StringComparison.CurrentCultureIgnoreCase) >= 0";

        string Property(string name, string type, string initial, string callback) => $$"""
            public static readonly global::System.Windows.DependencyProperty {{name}}Property =
                global::System.Windows.DependencyProperty.RegisterAttached("{{name}}", typeof({{type}}), typeof({{owner}}),
                    new global::System.Windows.PropertyMetadata({{initial}}, {{callback}}));
            public static {{type}} Get{{name}}(global::System.Windows.Controls.ItemsControl list) =>
                ({{type}})list.GetValue({{name}}Property);
            public static void Set{{name}}(global::System.Windows.Controls.ItemsControl list, {{type}} value) =>
                list.SetValue({{name}}Property, value);

        """;

        var configure = new StringBuilder();
        foreach (var plan in plans)
        {
            configure.AppendLine($"                case {plan.Id}:");
            foreach (var (key, descending) in plan.SortBy)
            {
                var direction = descending ? "Descending" : "Ascending";
                configure.AppendLine($"                    if (view.CanSort) view.SortDescriptions.Add(new global::System.ComponentModel.SortDescription({CodeGenUtilities.EscapeStringLiteral(key)}, global::System.ComponentModel.ListSortDirection.{direction}));");
            }
            foreach (var group in plan.GroupBy)
                configure.AppendLine($"                    if (view.CanGroup) view.GroupDescriptions.Add(new global::System.Windows.Data.PropertyGroupDescription({CodeGenUtilities.EscapeStringLiteral(group)}));");
            if (plan.SearchMembers.Count != 0 || plan.Filter is not null || plan.ColumnFilters.Count != 0)
            {
                string predicate = "item is " + plan.RowType + " row";
                if (plan.Filter is { } filter)
                    predicate += " && row." + CodeGenUtilities.EscapeIdentifier(filter);
                if (plan.SearchMembers.Count != 0 || plan.ColumnFilters.Count != 0)
                {
                    // A view may outlive its grid. Capture only text, typed filters and matching
                    // key snapshots. Never retain a grid, lookup column or editor in its predicate.
                    var arguments = new List<string>();
                    var parameters = new List<string>();
                    var conditions = new List<string>();
                    if (plan.SearchMembers.Count != 0)
                    {
                        arguments.Add("GetSearch(list)?.Trim()");
                        parameters.Add("string term");
                        var matches = new List<string>();
                        foreach (var member in plan.SearchMembers)
                        {
                            if (member.LookupId < 0)
                            {
                                matches.Add(Contains(member.Read, "term"));
                                continue;
                            }
                            var keys = "keys" + member.LookupId;
                            arguments.Add($"{member.LookupType}.MatchingKeys<{member.KeyType}>(list, {member.LookupId}, GetSearch(list)?.Trim())");
                            parameters.Add($"global::System.Collections.Generic.HashSet<{member.KeyType}> {keys}");
                            matches.Add($"({keys} != null && {keys}.Contains({member.Read}))");
                        }
                        conditions.Add("(string.IsNullOrEmpty(term) || " + string.Join(" || ", matches) + ")");
                    }
                    for (var i = 0; i < plan.ColumnFilters.Count; i++)
                    {
                        var col = plan.ColumnFilters[i];
                        var term = "term" + i;
                        var read = "Get" + ColumnFilterName(i, col) + "(list)";
                        switch (col.Kind)
                        {
                            case WpfNativeColumnFilterKind.StringContains:
                                arguments.Add(read + "?.Trim()");
                                parameters.Add("string " + term);
                                conditions.Add("(string.IsNullOrEmpty(" + term + ") || " + Contains(col.Read, term) + ")");
                                break;
                            case WpfNativeColumnFilterKind.StringExact:
                                arguments.Add(read + " as string");
                                parameters.Add("string " + term);
                                conditions.Add("(string.IsNullOrWhiteSpace(" + term + ") || string.Equals(" + col.Read + ", " + term + ", global::System.StringComparison.Ordinal))");
                                break;
                            case WpfNativeColumnFilterKind.ValueExact:
                                var valueVar = "__f" + i;
                                arguments.Add(read + " is " + col.ValueType + " " + valueVar +
                                    " ? (" + col.ValueType + "?)" + valueVar + " : (" + col.ValueType + "?)null");
                                parameters.Add(col.ValueType + "? " + term);
                                var match = col.RowIsNullable
                                    ? "global::System.Nullable.Equals<" + col.ValueType + ">(" + col.Read + ", " + term + ")"
                                    : "global::System.Collections.Generic.EqualityComparer<" + col.ValueType + ">.Default.Equals(" + col.Read + ", " + term + ".Value)";
                                conditions.Add("(!" + term + ".HasValue || " + match + ")");
                                break;
                        }
                    }
                    // Header controls alone should not make WPF copy an entire list
                    // before the first filter, or after clearing it.
                    // Existing search and bound filters retain their typed-row predicate.
                    bool headersOnly = HeadersOnly(plan);
                    if (headersOnly)
                    {
                        parameters.Add("global::System.Collections.IEnumerable source");
                        arguments.Add("GetQuerySource(list)");
                    }
                    factories.AppendLine($"    private static global::System.Predicate<object> Filter{plan.Id}({string.Join(", ", parameters)})");
                    factories.AppendLine("    {");
                    if (headersOnly)
                    {
                        var inactive = plan.ColumnFilters.Select((f, i) => f.Kind == WpfNativeColumnFilterKind.StringContains
                            ? $"string.IsNullOrEmpty(term{i})" : $"!term{i}.HasValue");
                        factories.AppendLine($"        if ({string.Join(" && ", inactive)} && CanShowUnfiltered(source)) return null;");
                    }
                    var matchRow = predicate + " && " + string.Join(" && ", conditions);
                    if (plan.DeferFilterRefresh || plan.ColumnFilters.Any(f => f.HeaderSlot >= 0))
                    {
                        // A bad row must not turn typing into an unhandled dispatcher
                        // exception. Keep WPF view operations outside this recovery.
                        factories.AppendLine("        return item =>");
                        factories.AppendLine("        {");
                        factories.AppendLine($"            try {{ return {matchRow}; }}");
                        factories.AppendLine("            " + RecoverableFilterFailure);
                        factories.AppendLine("        };");
                    }
                    else factories.AppendLine($"        return item => {matchRow};");
                    factories.AppendLine("    }");
                    configure.AppendLine($"                    query.ReadFilter = () => Filter{plan.Id}({string.Join(", ", arguments)});");
                    if (plan.DeferFilterRefresh)
                        configure.AppendLine("                    query.DeferFilterRefresh = true;");
                    configure.AppendLine("                    query.Update();");
                }
                else configure.AppendLine($"                    if (view.CanFilter) view.Filter = item => {predicate};");
            }
            if (plan.LiveSorting || plan.LiveGrouping || plan.LiveFiltering)
            {
                var live = "live" + plan.Id;
                configure.AppendLine($"                    if (view is global::System.ComponentModel.ICollectionViewLiveShaping {live})");
                configure.AppendLine("                    {");
                // WPF tracks the active sort and group descriptions automatically. Only
                // the predicate is opaque, so supply every property it reads explicitly.
                if (plan.LiveSorting)
                    configure.AppendLine($"                        if (view.CanSort && {live}.CanChangeLiveSorting) {live}.IsLiveSorting = true;");
                if (plan.LiveGrouping)
                    configure.AppendLine($"                        if (view.CanGroup && {live}.CanChangeLiveGrouping) {live}.IsLiveGrouping = true;");
                if (plan.LiveFiltering)
                {
                    configure.AppendLine($"                        if (view.CanFilter && {live}.CanChangeLiveFiltering)");
                    configure.AppendLine("                        {");
                    var liveMembers = plan.SearchMembers.Select(m => m.Member).Concat(plan.ColumnFilters.Select(f => f.Member));
                    if (plan.Filter is { } filterName) liveMembers = liveMembers.Append(filterName);
                    foreach (var member in liveMembers.Distinct())
                        configure.AppendLine($"                            {live}.LiveFilteringProperties.Add({CodeGenUtilities.EscapeStringLiteral(member)});");
                    configure.AppendLine($"                            {live}.IsLiveFiltering = true;");
                    configure.AppendLine("                        }");
                }
                configure.AppendLine("                    }");
            }
            configure.AppendLine("                    break;");
        }

        return $$"""
        {{Property("QueryPlan", "int", "-1", "OnQueryChanged")}}
        {{Property("QuerySource", "global::System.Collections.IEnumerable", "null", "OnQueryChanged")}}
        {{(search ? Property("Search", "string", "null", "OnSearchChanged") : "")}}
        {{string.Concat(slots.Select(slot => Property(slot.Name, slot.Text ? "string" : "object", "null", slot.Text ? "OnSearchChanged" : "OnFilterChanged")))}}
        {{EmitFilterHeaders(owner, plans)}}
        {{factories}}
            private static readonly global::System.Windows.DependencyProperty QueryStateProperty =
                global::System.Windows.DependencyProperty.RegisterAttached("QueryState", typeof(QueryState), typeof({{owner}}));

            private static void OnQueryChanged(global::System.Windows.DependencyObject target,
                global::System.Windows.DependencyPropertyChangedEventArgs args)
            {
                var list = (global::System.Windows.Controls.ItemsControl)target;
                var hadPrevious = list.GetValue(QueryStateProperty) is QueryState previous;
                if (hadPrevious) ((QueryState)list.GetValue(QueryStateProperty)).Detach();
                var plan = GetQueryPlan(list);
                if (plan < 0)
                {
                    list.ClearValue(QueryStateProperty);
                    if (hadPrevious)
                        list.SetCurrentValue(global::System.Windows.Controls.ItemsControl.ItemsSourceProperty, GetQuerySource(list));
                    return;
                }
                var source = GetQuerySource(list);
                // IEnumerable can hide a shared view or a source that delegates sorting
                // to the caller's list. Leave these sources under WPF's control.
                if (source == null || source is global::System.ComponentModel.ICollectionView ||
                    source is global::System.ComponentModel.ICollectionViewFactory ||
                    source is global::System.ComponentModel.IBindingList ||
                    source is global::System.ComponentModel.IListSource)
                {
                    list.ClearValue(QueryStateProperty);
                    list.SetCurrentValue(global::System.Windows.Controls.ItemsControl.ItemsSourceProperty, source);
                    return;
                }

                var query = new QueryState();
                query.Source.Source = source;
                var view = query.Source.View;
                if (view == null)
                {
                    query.Detach();
                    list.ClearValue(QueryStateProperty);
                    list.SetCurrentValue(global::System.Windows.Controls.ItemsControl.ItemsSourceProperty, source);
                    return;
                }
                using (view.DeferRefresh())
                {
                    switch (plan)
                    {
        {{configure}}
                    }
                }
                list.SetValue(QueryStateProperty, query);
        {{(lookupSearch ? "        if (" + string.Join(" || ", lookupPlans.Select(p => "plan == " + p.Id)) + ") query.WatchLookups((global::System.Windows.Controls.DataGrid)list);" : "")}}
                list.SetCurrentValue(global::System.Windows.Controls.ItemsControl.ItemsSourceProperty, view);
            }

        {{(lookupSearch ? QueryLookupChanged : "")}}
            private sealed class QueryState
            {
                internal readonly global::System.Windows.Data.CollectionViewSource Source =
                    new global::System.Windows.Data.CollectionViewSource();
                internal void Detach()
                {
                    Source.Source = null;
        {{(lookupSearch ? "            WatchLookups(null);" : "")}}
        {{(dynamicFilter ? "            DetachFilter();" : "")}}
                }
        {{(lookupSearch ? QueryLookups : "")}}
        {{(dynamicFilter ? QuerySearch : "")}}
            }
        {{(needSearchCallback ? QuerySearchChanged : "")}}
        {{(needFilterCallback ? QueryFilterChanged : "")}}
        """;
    }

    private const string QueryLookupChanged = """
            internal static void LookupChanged(global::System.Windows.Controls.DataGrid grid)
            {
                if (grid.GetValue(QueryStateProperty) is QueryState query) query.RefreshLookups();
            }
        """;

    private const string QueryLookups = """
                private global::System.Windows.Controls.DataGrid lookupGrid;

                internal void WatchLookups(global::System.Windows.Controls.DataGrid grid)
                {
                    if (lookupGrid != null) lookupGrid.Columns.CollectionChanged -= ColumnsChanged;
                    lookupGrid = grid;
                    if (grid != null) grid.Columns.CollectionChanged += ColumnsChanged;
                }

                private void ColumnsChanged(object sender, global::System.Collections.Specialized.NotifyCollectionChangedEventArgs args)
                {
                    // The grid can be populated before its columns are added, or after a column
                    // was removed and re-attached. Do not rely on a visible cell to connect it.
                    if (args.Action != global::System.Collections.Specialized.NotifyCollectionChangedAction.Move)
                        RefreshLookups();
                }

                internal void RefreshLookups()
                {
                    if (pending || detached || lookupGrid == null || string.IsNullOrWhiteSpace(GetSearch(lookupGrid))) return;
                    pending = true;
                    QueueRefresh();
                }
        """;

    private const string QuerySearchChanged = """
            private static void OnSearchChanged(global::System.Windows.DependencyObject target,
                global::System.Windows.DependencyPropertyChangedEventArgs args)
            {
                if (!(target.GetValue(QueryStateProperty) is QueryState query)) return;
                // Reassigning Filter refreshes every row, including virtualized rows.
                // Treat null, empty, and differences in outer whitespace as the same term.
                var oldTerm = (args.OldValue as string)?.Trim() ?? string.Empty;
                var newTerm = (args.NewValue as string)?.Trim() ?? string.Empty;
                if (oldTerm != newTerm) query.FilterChanged();
            }
        """;

    private const string QueryFilterChanged = """
            private static void OnFilterChanged(global::System.Windows.DependencyObject target,
                global::System.Windows.DependencyPropertyChangedEventArgs args)
            {
                if (!(target.GetValue(QueryStateProperty) is QueryState query)) return;
                if (args.OldValue is string || args.NewValue is string)
                {
                    var oldText = args.OldValue as string;
                    var newText = args.NewValue as string;
                    if (string.IsNullOrWhiteSpace(oldText) && string.IsNullOrWhiteSpace(newText)) return;
                }
                if (!object.Equals(args.OldValue, args.NewValue)) query.FilterChanged();
            }
        """;

    private const string QuerySearch = """
                internal global::System.Func<global::System.Predicate<object>> ReadFilter;
                internal bool DeferFilterRefresh { get; set; }
                private bool pending;
                private bool detached;
                private global::System.ComponentModel.INotifyPropertyChanged subscribedView;
                private global::System.Windows.Threading.DispatcherOperation pendingOperation;

                private void DetachFilter()
                {
                    detached = true;
                    pending = false;
                    pendingOperation = null;
                    ReadFilter = null;
                    if (subscribedView != null)
                    {
                        global::System.ComponentModel.PropertyChangedEventManager.RemoveHandler(subscribedView, EditChanged, string.Empty);
                        subscribedView = null;
                    }
                }

                internal void FilterChanged()
                {
                    if (!DeferFilterRefresh) { Update(); return; }
                    if (detached || pending) return;
                    pending = true;
                    QueueRefresh();
                }

                internal void Update()
                {
                    if (detached) return;
                    var view = Source.View;
                    if (pending || ReadFilter == null || view == null || !view.CanFilter) return;
                    // WPF forbids refresh during EditItem/AddNew. Read the latest terms once
                    // the transaction ends, even after multiple changes to separate filters.
                    if (view is global::System.ComponentModel.IEditableCollectionView editing &&
                        (editing.IsEditingItem || editing.IsAddingNew))
                    {
                        if (subscribedView == null && view is global::System.ComponentModel.INotifyPropertyChanged changes)
                        {
                            pending = true;
                            subscribedView = changes;
                            global::System.ComponentModel.PropertyChangedEventManager.AddHandler(changes, EditChanged, string.Empty);
                        }
                        return;
                    }
                    var next = ReadFilter();
                    if (next != null || view.Filter != null) view.Filter = next;
                }

                private void EditChanged(object sender, global::System.ComponentModel.PropertyChangedEventArgs args)
                {
                    if (detached) return;
                    if (!(sender is global::System.ComponentModel.IEditableCollectionView editing) ||
                        editing.IsEditingItem || editing.IsAddingNew) return;
                    subscribedView = null;
                    global::System.ComponentModel.PropertyChangedEventManager.RemoveHandler(
                        (global::System.ComponentModel.INotifyPropertyChanged)sender, EditChanged, string.Empty);
                    QueueRefresh();
                }

                private void QueueRefresh()
                {
                    global::System.Windows.Threading.DispatcherOperation op;
                    try
                    {
                        op = Source.Dispatcher.BeginInvoke(global::System.Windows.Threading.DispatcherPriority.DataBind,
                            new global::System.Action(Resume));
                        pendingOperation = op;
                    }
                    catch
                    {
                        pendingOperation = null;
                        pending = false;
                        throw;
                    }
                    op.Aborted += (_, __) =>
                    {
                        if (global::System.Object.ReferenceEquals(pendingOperation, op))
                        {
                            pendingOperation = null;
                            pending = false;
                        }
                    };
                    if (op.Status == global::System.Windows.Threading.DispatcherOperationStatus.Aborted &&
                        global::System.Object.ReferenceEquals(pendingOperation, op))
                    {
                        pendingOperation = null;
                        pending = false;
                    }
                }

                private void Resume()
                {
                    pendingOperation = null;
                    pending = false;
                    Update();
                }
        """;
}
