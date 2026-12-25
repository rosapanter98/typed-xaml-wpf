using System.Collections.Generic;
using System.Linq;
using System.Text;
using TypedXaml.Wpf.Core.Emission;

namespace TypedXaml.Wpf.Core.Native;

internal static partial class WpfNativeControlBehaviorEmitter
{
    private static string EmitCollections(string owner, IReadOnlyList<WpfNativeCollectionPlan>? plans)
    {
        if (plans is not { Count: > 0 }) return string.Empty;
        var search = plans.Any(p => p.SearchMembers.Count != 0);
        var filterCount = plans.Max(p => p.ColumnFilters.Count);
        var dynamicFilter = search || filterCount > 0;
        var slotIsObject = new bool[filterCount];
        for (var i = 0; i < filterCount; i++)
            slotIsObject[i] = plans.Any(p => i < p.ColumnFilters.Count &&
                p.ColumnFilters[i].Kind != WpfNativeColumnFilterKind.StringContains);
        var needSearchCallback = search || slotIsObject.Any(isObject => !isObject);
        var needFilterCallback = slotIsObject.Any(isObject => isObject);
        var factories = new StringBuilder();

        static string Contains(string member, string term) =>
            "row." + CodeGenUtilities.EscapeIdentifier(member) +
            "?.IndexOf(" + term + ", global::System.StringComparison.CurrentCultureIgnoreCase) >= 0";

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
                    // A view may outlive its grid. Its predicate closes over immutable text,
                    // never the grid or a live editor. Read the text once per refresh.
                    var arguments = new List<string>();
                    var parameters = new List<string>();
                    var conditions = new List<string>();
                    if (plan.SearchMembers.Count != 0)
                    {
                        arguments.Add("GetSearch(list)?.Trim()");
                        parameters.Add("string term");
                        conditions.Add("(string.IsNullOrEmpty(term) || " +
                            string.Join(" || ", plan.SearchMembers.Select(member => Contains(member, "term"))) + ")");
                    }
                    for (var i = 0; i < plan.ColumnFilters.Count; i++)
                    {
                        var col = plan.ColumnFilters[i];
                        var term = "term" + i;
                        var member = CodeGenUtilities.EscapeIdentifier(col.Member);
                        switch (col.Kind)
                        {
                            case WpfNativeColumnFilterKind.StringContains:
                                arguments.Add(slotIsObject[i]
                                    ? "(GetColumnFilter" + i + "(list) as string)?.Trim()"
                                    : "GetColumnFilter" + i + "(list)?.Trim()");
                                parameters.Add("string " + term);
                                conditions.Add("(string.IsNullOrEmpty(" + term + ") || " + Contains(col.Member, term) + ")");
                                break;
                            case WpfNativeColumnFilterKind.StringExact:
                                arguments.Add("GetColumnFilter" + i + "(list) as string");
                                parameters.Add("string " + term);
                                conditions.Add("(string.IsNullOrWhiteSpace(" + term + ") || string.Equals(row." + member + ", " + term + ", global::System.StringComparison.Ordinal))");
                                break;
                            case WpfNativeColumnFilterKind.ValueExact:
                                var valueVar = "__f" + i;
                                arguments.Add("GetColumnFilter" + i + "(list) is " + col.ValueType + " " + valueVar +
                                    " ? (" + col.ValueType + "?)" + valueVar + " : (" + col.ValueType + "?)null");
                                parameters.Add(col.ValueType + "? " + term);
                                var match = col.RowIsNullable
                                    ? "global::System.Nullable.Equals<" + col.ValueType + ">(row." + member + ", " + term + ")"
                                    : "global::System.Collections.Generic.EqualityComparer<" + col.ValueType + ">.Default.Equals(row." + member + ", " + term + ".Value)";
                                conditions.Add("(!" + term + ".HasValue || " + match + ")");
                                break;
                        }
                    }
                    factories.AppendLine($"    private static global::System.Predicate<object> Filter{plan.Id}({string.Join(", ", parameters)}) =>");
                    factories.AppendLine($"        item => {predicate} && {string.Join(" && ", conditions)};");
                    configure.AppendLine($"                    query.ReadFilter = () => Filter{plan.Id}({string.Join(", ", arguments)});");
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
                    var liveMembers = plan.SearchMembers.Concat(plan.ColumnFilters.Select(f => f.Member));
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
        {{string.Concat(Enumerable.Range(0, filterCount).Select(i => Property("ColumnFilter" + i, slotIsObject[i] ? "object" : "string", "null", slotIsObject[i] ? "OnFilterChanged" : "OnSearchChanged")))}}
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
                list.SetCurrentValue(global::System.Windows.Controls.ItemsControl.ItemsSourceProperty, view);
            }

            private sealed class QueryState
            {
                internal readonly global::System.Windows.Data.CollectionViewSource Source =
                    new global::System.Windows.Data.CollectionViewSource();
                internal void Detach()
                {
                    Source.Source = null;
        {{(dynamicFilter ? "            DetachFilter();" : "")}}
                }
        {{(dynamicFilter ? QuerySearch : "")}}
            }
        {{(needSearchCallback ? QuerySearchChanged : "")}}
        {{(needFilterCallback ? QueryFilterChanged : "")}}
        """;
    }

    private const string QuerySearchChanged = """
            private static void OnSearchChanged(global::System.Windows.DependencyObject target,
                global::System.Windows.DependencyPropertyChangedEventArgs args)
            {
                if (!(target.GetValue(QueryStateProperty) is QueryState query)) return;
                // Reassigning Filter refreshes every row, including virtualized rows.
                // Treat null, empty, and differences in outer whitespace as the same term.
                var oldTerm = (args.OldValue as string)?.Trim() ?? string.Empty;
                var newTerm = (args.NewValue as string)?.Trim() ?? string.Empty;
                if (oldTerm != newTerm) query.Update();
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
                if (!object.Equals(args.OldValue, args.NewValue)) query.Update();
            }
        """;

    private const string QuerySearch = """
                internal global::System.Func<global::System.Predicate<object>> ReadFilter;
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
                    view.Filter = ReadFilter();
                }

                private void EditChanged(object sender, global::System.ComponentModel.PropertyChangedEventArgs args)
                {
                    if (detached) return;
                    if (!(sender is global::System.ComponentModel.IEditableCollectionView editing) ||
                        editing.IsEditingItem || editing.IsAddingNew) return;
                    subscribedView = null;
                    global::System.ComponentModel.PropertyChangedEventManager.RemoveHandler(
                        (global::System.ComponentModel.INotifyPropertyChanged)sender, EditChanged, string.Empty);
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
