using System.Collections.Generic;
using System.Linq;
using System.Text;
using XamlToCSharpGenerator.WPF.Emission;

namespace XamlToCSharpGenerator.WPF.Native;

internal static partial class WpfNativeControlBehaviorEmitter
{
    private static string EmitCollections(string owner, IReadOnlyList<WpfNativeCollectionPlan>? plans)
    {
        if (plans is not { Count: > 0 }) return string.Empty;
        var search = plans.Any(p => p.SearchMembers.Count != 0);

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
            if (plan.SearchMembers.Count != 0 || plan.Filter is not null)
            {
                string predicate = "item is " + plan.RowType + " row";
                if (plan.Filter is { } filter)
                    predicate += " && row." + CodeGenUtilities.EscapeIdentifier(filter);
                if (plan.SearchMembers.Count != 0)
                {
                    var comparisons = plan.SearchMembers.Select(member =>
                        "row." + CodeGenUtilities.EscapeIdentifier(member) +
                        "?.IndexOf(term, global::System.StringComparison.CurrentCultureIgnoreCase) >= 0");
                    configure.AppendLine($"                    query.BaseFilter = item => {predicate};");
                    configure.AppendLine($"                    query.CreateFilter = term => item => {predicate} && ({string.Join(" || ", comparisons)});");
                    configure.AppendLine("                    query.Update(GetSearch(list));");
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
                    foreach (var member in plan.SearchMembers)
                        configure.AppendLine($"                            {live}.LiveFilteringProperties.Add({CodeGenUtilities.EscapeStringLiteral(member)});");
                    if (plan.Filter is { } filterName)
                        configure.AppendLine($"                            {live}.LiveFilteringProperties.Add({CodeGenUtilities.EscapeStringLiteral(filterName)});");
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
            private static readonly global::System.Windows.DependencyProperty QueryStateProperty =
                global::System.Windows.DependencyProperty.RegisterAttached("QueryState", typeof(QueryState), typeof({{owner}}));

            private static void OnQueryChanged(global::System.Windows.DependencyObject target,
                global::System.Windows.DependencyPropertyChangedEventArgs args)
            {
                var list = (global::System.Windows.Controls.ItemsControl)target;
                var plan = GetQueryPlan(list);
                if (plan < 0) return;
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
                internal readonly global::System.Windows.Data.CollectionViewSource Source = new();
        {{(search ? QuerySearch : "")}}
            }
        {{(search ? QuerySearchChanged : "")}}
        """;
    }

    private const string QuerySearchChanged = """
            private static void OnSearchChanged(global::System.Windows.DependencyObject target,
                global::System.Windows.DependencyPropertyChangedEventArgs args) =>
                ((QueryState)target.GetValue(QueryStateProperty))?.Update((string)args.NewValue);
        """;

    private const string QuerySearch = """
                internal global::System.Predicate<object> BaseFilter;
                internal global::System.Func<string, global::System.Predicate<object>> CreateFilter;
                private string term;
                private bool pending;

                internal void Update(string text)
                {
                    var view = Source.View;
                    text = text?.Trim() ?? string.Empty;
                    if (CreateFilter == null || !view.CanFilter || term == text) return;
                    term = text;
                    if (!pending) Apply();
                }

                private void Apply()
                {
                    var view = Source.View;
                    // WPF forbids refresh until EditItem/AddNew completes. Listen only during the
                    // transaction. The active filter keeps its own term until the edit ends.
                    if (view is global::System.ComponentModel.IEditableCollectionView editing &&
                        (editing.IsEditingItem || editing.IsAddingNew))
                    {
                        if (view is global::System.ComponentModel.INotifyPropertyChanged changes)
                        {
                            pending = true;
                            global::System.ComponentModel.PropertyChangedEventManager.AddHandler(changes, EditChanged, string.Empty);
                        }
                        return;
                    }
                    pending = false;
                    view.Filter = term.Length == 0 ? BaseFilter : CreateFilter(term);
                }

                private void EditChanged(object sender, global::System.ComponentModel.PropertyChangedEventArgs args)
                {
                    if (!(sender is global::System.ComponentModel.IEditableCollectionView editing) ||
                        editing.IsEditingItem || editing.IsAddingNew) return;
                    global::System.ComponentModel.PropertyChangedEventManager.RemoveHandler(
                        (global::System.ComponentModel.INotifyPropertyChanged)sender, EditChanged, string.Empty);
                    Source.Dispatcher.BeginInvoke(global::System.Windows.Threading.DispatcherPriority.DataBind,
                        new global::System.Action(Apply));
                }
        """;
}
