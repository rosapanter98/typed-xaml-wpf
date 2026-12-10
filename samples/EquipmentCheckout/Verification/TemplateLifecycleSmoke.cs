using System.Collections.ObjectModel;
using System.ComponentModel;
using System.Globalization;
using System.Windows;
using System.Windows.Data;
using System.Windows.Controls;
using System.Windows.Media;
using CommunityToolkit.Mvvm.ComponentModel;

namespace EquipmentCheckout.Verification;

public interface IDraftState : INotifyPropertyChanged
{
    string @event { get; set; }
}

public interface ISubmittedDraft : IDraftState { }

public sealed class ExplicitDraft(string initial) : ObservableObject, ISubmittedDraft
{
    private string saved = initial;

    public string @event => "public display value";

    string IDraftState.@event
    {
        get => saved;
        set => SetProperty(ref saved, value, nameof(IDraftState.@event));
    }
}

public sealed class TemplateProbeModel : ObservableObject
{
    private ProbeLeaf left = new() { Query = "left" };
    private ISubmittedDraft selection = new ExplicitDraft("first draft");

    public ProbeLeaf Left { get => left; set => SetProperty(ref left, value); }
    public ProbeLeaf Right { get; } = new() { Query = "right" };
    public ObservableCollection<ProbeLeaf> Rows { get; } = new();
    public ISubmittedDraft Selection { get => selection; set => SetProperty(ref selection, value); }
}

public partial class StockTemplateProbes : UserControl
{
    public StockTemplateProbes() => InitializeComponent();
}

public partial class CompiledTemplateProbes : UserControl
{
    public CompiledTemplateProbes() => InitializeComponent();
}

public sealed class TemplateCaptureConverter : IMultiValueConverter
{
    public object Convert(object[] values, Type targetType, object parameter, CultureInfo culture)
        => values[0];

    public object[] ConvertBack(object value, Type[] targetTypes, object parameter, CultureInfo culture)
        => value is string text && int.TryParse(text, NumberStyles.Integer, culture, out var quantity)
            ? [Binding.DoNothing, quantity] : [Binding.DoNothing, Binding.DoNothing];
}

public sealed class CheckoutCardSelector : DataTemplateSelector
{
    public int ReviewThreshold { get; set; } = 50;

    public override DataTemplate? SelectTemplate(object item, DependencyObject container)
    {
        if (item is not ProbeLeaf draft || container is not FrameworkElement presenter)
            return null;

        var key = draft.Number >= ReviewThreshold ? "ReviewCheckoutCard" : "StandardCheckoutCard";
        return presenter.TryFindResource(key) as DataTemplate;
    }
}

internal static class TemplateLifecycleSmoke
{
    internal static async Task RunAsync(bool stockOnly = false)
    {
        foreach (bool stock in stockOnly ? new[] { true } : new[] { true, false })
        {
            var model = new TemplateProbeModel();
            UserControl view = stock ? new StockTemplateProbes() : new CompiledTemplateProbes();
            view.DataContext = model;
            using var host = new HeadlessWindow(view, 500, 250);
            var first = AppSmoke.Named<Button>(view, "First");
            var second = AppSmoke.Named<Button>(view, "Second");
            var presenter = AppSmoke.Named<ContentPresenter>(view, "Presenter");
            var cardHost = AppSmoke.Named<ContentPresenter>(view, "ResourcePresenter");
            Require(CardText(cardHost).Text == "left", "A typed template in a merged resource dictionary reads its own item.");

            var template = first.Template!;
            second.Template = template;
            first.ApplyTemplate();
            second.ApplyTemplate();
            var leftEditor = (TextBox)template.FindName("TemplateEditor", first);
            var rightEditor = (TextBox)template.FindName("TemplateEditor", second);
            var dataEditor = DataEditor(presenter);
            Require(leftEditor != rightEditor && leftEditor.Text == "left" && rightEditor.Text == "right" &&
                dataEditor.Text == "left", "One ControlTemplate creates independent editors, and the DataTemplate reads the left draft.");

            AppSmoke.SetText(leftEditor, "left edited");
            Require(model.Left.Query == "left edited" && model.Right.Query == "right" && dataEditor.Text == "left edited",
                "Editing one template instance updates its draft and the other view of that draft.");

            var original = model.Left;
            model.Left = new ProbeLeaf { Query = "new left" };
            HeadlessWindow.Pump();
            dataEditor = DataEditor(presenter);
            Require(leftEditor.Text == "new left" && dataEditor.Text == "new left" && rightEditor.Text == "right",
                "Replacing one receiver updates its two template editors.");
            AppSmoke.SetText(dataEditor, "new left edited");
            Require(model.Left.Query == "new left edited" && original.Query == "left edited" &&
                model.Right.Query == "right" && leftEditor.Text == "new left edited",
                "The DataTemplate writes only to its new receiver.");

            first.Template = null;
            first.ApplyTemplate();
            first.Template = template;
            first.ApplyTemplate();
            HeadlessWindow.Pump();
            var rebuilt = (TextBox)template.FindName("TemplateEditor", first);
            Require(rebuilt != leftEditor && rebuilt.Text == "new left edited",
                "Reapplying the template creates a fresh editor with the current source.");
            AppSmoke.SetText(rebuilt, "rebuilt edit");
            Require(CardText(cardHost).Text == "rebuilt edit", "The external resource template follows the current item after replacement.");
            Require(model.Left.Query == "rebuilt edit" && dataEditor.Text == "rebuilt edit" && rightEditor.Text == "right",
                "The rebuilt template editor writes to its own current draft.");
            CheckInterfaceWrite(view, model);
            CheckSelectedCards(view, model, compiled: !stock);
            CheckNestedCards(view, compiled: !stock);
            CheckClasslessValidation(view, compiled: !stock);
            await CheckClasslessWritebackAsync(view, compiled: !stock);
            await CheckClasslessAggregateWritebackAsync(view, "CheckoutAggregateEditor", compiled: !stock);
            await CheckClasslessAggregateWritebackAsync(view, "CheckoutAggregateControl", compiled: !stock);
            Console.WriteLine($"{(stock ? "stock" : "compiled")}: classless MultiBinding and PriorityBinding wrote only to the active draft and child.");
            Console.WriteLine($"{(stock ? "stock" : "compiled")}: classless data and control templates passed delayed, default, and source-only writeback across draft replacement.");
            Console.WriteLine($"{(stock ? "stock" : "compiled")}: classless checkout template routed both data-error interfaces from its current draft across visual reuse.");
        }
        Console.WriteLine("PASS  shared and merged templates isolate writes, and explicit-interface bindings follow receiver replacement");
    }

    private static void CheckNestedCards(UserControl view, bool compiled)
    {
        var model = new TemplateProbeModel();
        var first = new ProbeLeaf { Query = "Loaned tripod" };
        var second = new ProbeLeaf { Query = "Spare battery" };
        model.Rows.Add(first);
        var template = (DataTemplate)view.FindResource("NestedCheckoutCards");
        var presenter = new ContentPresenter { Content = model, ContentTemplate = template };
        using var host = new HeadlessWindow(presenter, 400, 345);
        var list = (ItemsControl)template.FindName("DraftRows", presenter);
        var grid = (DataGrid)template.FindName("DraftGrid", presenter);
        var column = (DataGridTextColumn)grid.Columns[0];
        var firstEditor = FindEditor(first);
        Require(firstEditor.Text == first.Query &&
                firstEditor.GetBindingExpression(TextBox.TextProperty)?.ParentBinding.Path.PathParameters.Count ==
                    (compiled ? 1 : 0),
            "The nested dictionary template must read a draft with the expected stock or typed accessor.");

        model.Rows.Add(second);
        list.UpdateLayout();
        HeadlessWindow.Pump();
        var secondEditor = FindEditor(second);
        AppSmoke.SetText(secondEditor, "Battery returned");
        Require(first.Query == "Loaned tripod" && firstEditor.Text == first.Query &&
                second.Query == "Battery returned",
            "Editing an inferred row must write to that draft only.");
        first.Query = "Tripod returned";
        HeadlessWindow.Pump();
        Require(firstEditor.Text == first.Query && secondEditor.Text == second.Query,
            "An inferred row must refresh when its draft changes.");
        var display = column.GetCellContent(second) as TextBlock;
        Require(display?.Text == second.Query &&
                (display.GetBindingExpression(TextBlock.TextProperty)!.ParentBinding.Path.PathParameters.Count > 0) == compiled,
            "The inferred column must show the correct row using the expected binding path.");

        grid.ScrollIntoView(second, column);
        grid.CurrentCell = new DataGridCellInfo(second, column);
        grid.UpdateLayout();
        Require(grid.BeginEdit(), "The classless template grid must enter edit mode.");
        HeadlessWindow.Pump();
        var gridEditor = (TextBox)column.GetCellContent(second);
        AppSmoke.SetText(gridEditor, "Battery inspected");
        Require(grid.CommitEdit(DataGridEditingUnit.Cell, true), "The edited inferred cell must commit.");
        HeadlessWindow.Pump();
        Require(second.Query == "Battery inspected" && secondEditor.Text == second.Query && first.Query == "Tripod returned",
            "The inferred editable column must update only its own draft and the paired list.");
        var inlineColumn = (DataGridTemplateColumn)grid.Columns[1];
        var displayHost = (ContentPresenter)inlineColumn.GetCellContent(second);
        displayHost.ApplyTemplate();
        var inlineDisplay = (TextBlock)inlineColumn.CellTemplate.FindName("TemplateDraftDisplay", displayHost);
        Require(inlineDisplay.Text == "Battery inspected" &&
                (inlineDisplay.GetBindingExpression(TextBlock.TextProperty)!.ParentBinding.Path.PathParameters.Count > 0) == compiled,
            "The inline cell template must read the inferred row using the expected binding path.");

        grid.CurrentCell = new DataGridCellInfo(second, inlineColumn);
        grid.UpdateLayout();
        Require(grid.BeginEdit(), "The inline editing template must enter edit mode.");
        HeadlessWindow.Pump();
        var editHost = (ContentPresenter)inlineColumn.GetCellContent(second);
        editHost.ApplyTemplate();
        var inlineEditor = (TextBox)inlineColumn.CellEditingTemplate.FindName("TemplateDraftEditor", editHost);
        Require((inlineEditor.GetBindingExpression(TextBox.TextProperty)!.ParentBinding.Path.PathParameters.Count > 0) == compiled,
            "The inline editing template must use the expected binding path.");
        AppSmoke.SetText(inlineEditor, "Battery scheduled");
        Require(grid.CommitEdit(DataGridEditingUnit.Cell, true), "The inline template edit must commit.");
        HeadlessWindow.Pump();
        var updatedHost = (ContentPresenter)inlineColumn.GetCellContent(second);
        updatedHost.ApplyTemplate();
        var updatedDisplay = (TextBlock)inlineColumn.CellTemplate.FindName("TemplateDraftDisplay", updatedHost);
        Require(second.Query == "Battery scheduled" && secondEditor.Text == second.Query &&
                updatedDisplay.Text == second.Query && first.Query == "Tripod returned",
            "The inline editing template must update only its inferred draft.");
        Console.WriteLine($"{(compiled ? "compiled" : "stock")}: nested list, grid column, and inline cell templates preserve item reads and writes.");

        var gridView = (ListView)template.FindName("DraftGridView", presenter);
        gridView.ScrollIntoView(second);
        gridView.UpdateLayout();
        HeadlessWindow.Pump();
        var row = (ListViewItem)gridView.ItemContainerGenerator.ContainerFromItem(second)
            ?? throw new InvalidOperationException("The classless GridView did not realize its second row.");
        var rowPresenter = BindingSmoke.FindChild<GridViewRowPresenter>(row)
            ?? throw new InvalidOperationException("The GridView row did not realize its presenter.");
        var memberCell = (TextBlock)VisualTreeHelper.GetChild(rowPresenter, 0);
        var templateHost = (ContentPresenter)VisualTreeHelper.GetChild(rowPresenter, 1);
        templateHost.ApplyTemplate();
        var gridViewColumns = ((GridView)gridView.View).Columns;
        var templateCell = (TextBlock)gridViewColumns[1].CellTemplate.FindName("GridViewDraft", templateHost);
        var pathParameters = compiled ? 1 : 0;
        Require(memberCell.Text == second.Query && templateCell.Text == second.Query &&
                memberCell.GetBindingExpression(TextBlock.TextProperty)?.ParentBinding.Path.PathParameters.Count == pathParameters &&
                templateCell.GetBindingExpression(TextBlock.TextProperty)?.ParentBinding.Path.PathParameters.Count == pathParameters,
            "The classless GridView cells must display the inferred draft using the expected binding paths.");
        second.Query = "Battery ready";
        HeadlessWindow.Pump();
        Require(memberCell.Text == second.Query && templateCell.Text == second.Query && first.Query == "Tripod returned",
            "Both classless GridView cells must refresh only the changed row.");
        Console.WriteLine($"{(compiled ? "compiled" : "stock")}: classless GridView columns and cell templates follow the inferred row.");

        TextBox FindEditor(ProbeLeaf row)
        {
            var item = (ContentPresenter)list.ItemContainerGenerator.ContainerFromItem(row)!;
            item.ApplyTemplate();
            return (TextBox)list.ItemTemplate.FindName("DraftEditor", item);
        }
    }

    private static void CheckSelectedCards(UserControl view, TemplateProbeModel model, bool compiled)
    {
        var main = AppSmoke.Named<ContentPresenter>(view, "SelectedCard");
        var alternate = AppSmoke.Named<ContentPresenter>(view, "AlternateSelectedCard");
        var standardTemplate = (DataTemplate)view.FindResource("StandardCheckoutCard");
        var reviewTemplate = (DataTemplate)view.FindResource("ReviewCheckoutCard");
        var localReview = (DataTemplate)alternate.FindResource("ReviewCheckoutCard");
        Require(!ReferenceEquals(reviewTemplate, localReview) &&
                ReferenceEquals(main.ContentTemplateSelector, alternate.ContentTemplateSelector),
            "The shared selector must see the alternate presenter's local resource override.");

        var retired = new ProbeLeaf { Query = "Original draft", Number = 12 };
        model.Left = retired;
        Refresh();
        var originalEditor = Editor(main, standardTemplate, retired);
        var alternateEditor = Editor(alternate, standardTemplate, retired);
        Require(!ReferenceEquals(originalEditor, alternateEditor) &&
                originalEditor.Text == "Original draft" && alternateEditor.Text == "Original draft",
            "A shared merged template must create independent editors.");
        AppSmoke.SetText(originalEditor, "Uncommitted text");
        Require(retired.Query == "Original draft" && alternateEditor.Text == "Original draft",
            "An explicit edit stays local to the editor until writeback.");

        var replacement = new ProbeLeaf { Query = "Other standard draft", Number = 15 };
        model.Left = replacement;
        Refresh();
        var nextEditor = Editor(main, standardTemplate, replacement);
        Require(nextEditor.Text == replacement.Query && retired.Query == "Original draft",
            "Replacing the content within the same selection discards the old pending edit.");
        AppSmoke.SetText(nextEditor, "Updated standard draft");
        Require(replacement.Query == "Other standard draft", "The replacement editor retains explicit writeback.");
        nextEditor.GetBindingExpression(TextBox.TextProperty)!.UpdateSource();
        HeadlessWindow.Pump();
        Require(replacement.Query == "Updated standard draft" &&
                Editor(alternate, standardTemplate, replacement).Text == replacement.Query,
            "A write updates both views of the current source only.");

        AppSmoke.SetText(Editor(alternate, standardTemplate, replacement), "Abandoned before review");
        var review = new ProbeLeaf { Query = "Review draft", Number = 60 };
        model.Left = review;
        Refresh();
        var reviewed = Editor(main, reviewTemplate, review);
        var reviewedLocally = Editor(alternate, localReview, review);
        Require(!ReferenceEquals(reviewed, nextEditor) && reviewed.Text == "Review draft" &&
                reviewedLocally.Text == "Review draft" && replacement.Query == "Updated standard draft",
            "The selector must rebuild each presenter with the correct reviewed template and discard pending text.");
        AppSmoke.SetText(reviewedLocally, "Reviewed in alternate presenter");
        reviewedLocally.GetBindingExpression(TextBox.TextProperty)!.UpdateSource();
        HeadlessWindow.Pump();
        Require(review.Query == "Reviewed in alternate presenter" && reviewed.Text == review.Query &&
                replacement.Query == "Updated standard draft" && retired.Query == "Original draft",
            "The local override writes to the current item and both retired items remain independent.");

        AppSmoke.SetText(reviewed, "Abandoned during mode switch");
        var selector = main.ContentTemplateSelector;
        var standardOnly = new CheckoutCardSelector { ReviewThreshold = int.MaxValue };
        view.Resources["CheckoutCardSelector"] = standardOnly;
        Refresh();
        Require(ReferenceEquals(model.Left, review) && ReferenceEquals(main.ContentTemplateSelector, standardOnly) &&
                ReferenceEquals(alternate.ContentTemplateSelector, standardOnly) &&
                Editor(main, standardTemplate, review).Text == "Reviewed in alternate presenter" &&
                Editor(alternate, standardTemplate, review).Text == "Reviewed in alternate presenter",
            "Changing the selector resource for the same item must replace its template and discard unsaved text.");
        var merged = view.Resources.MergedDictionaries;
        var reloaded = new ResourceDictionary { Source = merged[0].Source };
        merged[0] = reloaded;
        var reloadedStandard = (DataTemplate)reloaded["StandardCheckoutCard"];
        var reloadedReview = (DataTemplate)reloaded["ReviewCheckoutCard"];
        Require(!ReferenceEquals(reviewTemplate, reloadedReview) &&
                ReferenceEquals(alternate.FindResource("ReviewCheckoutCard"), localReview),
            "Reloading the merged dictionary replaces the shared template and preserves the local override.");
        view.Resources["CheckoutCardSelector"] = selector;
        Refresh();
        Require(Editor(main, reloadedReview, review).Text == "Reviewed in alternate presenter" &&
                Editor(alternate, localReview, review).Text == "Reviewed in alternate presenter",
            "Reselecting after the reload uses the new merged template and the existing local override.");
        model.Left = retired;
        Refresh();
        review.Query = "Retired review notification";
        HeadlessWindow.Pump();
        Require(Editor(main, reloadedStandard, retired).Text == "Original draft" &&
                Editor(alternate, reloadedStandard, retired).Text == "Original draft",
            "Returning to the reloaded standard card reads the selected item and ignores the retired review.");
        Console.WriteLine($"{(compiled ? "compiled" : "stock")}: template selector used merged and local resources, discarded pending edits, and isolated writeback across content changes, selector changes and dictionary reload.");

        void Refresh()
        {
            view.UpdateLayout();
            HeadlessWindow.Pump();
            view.UpdateLayout();
        }

        TextBox Editor(ContentPresenter presenter, DataTemplate template, ProbeLeaf expected)
        {
            presenter.ApplyTemplate();
            var editor = (TextBox)template.FindName("SelectedDraftEditor", presenter);
            var expression = editor.GetBindingExpression(TextBox.TextProperty);
            Require(expression is not null && ReferenceEquals(expression.DataItem, expected) &&
                    expression.ParentBinding.UpdateSourceTrigger == UpdateSourceTrigger.Explicit &&
                    expression.ParentBinding.Path.PathParameters.Count == (compiled ? 1 : 0),
                "The selected template editor must use its current item and the expected binding shape.");
            return editor;
        }
    }

    private static async Task CheckClasslessAggregateWritebackAsync(UserControl view, string key, bool compiled)
    {
        var template = (FrameworkTemplate)view.FindResource(key);
        var retired = new EditableGridRow { Quantity = 6, Equipment = "Retired tool" };
        var current = new EditableGridRow { Quantity = 7, Equipment = "Current tool" };
        var other = new EditableGridRow { Quantity = 8, Equipment = "Other tool" };
        var unrelated = new EditableGridRow { Quantity = 99, Equipment = "Templated control context" };
        FrameworkElement CreateHost(EditableGridRow draft) => template is ControlTemplate controlTemplate
            ? new ContentControl { Template = controlTemplate, Tag = draft, DataContext = unrelated }
            : new ContentPresenter { Content = draft, ContentTemplate = (DataTemplate)template };
        var presenter = CreateHost(retired);
        var otherPresenter = CreateHost(other);
        var panel = new StackPanel();
        panel.Children.Add(presenter);
        panel.Children.Add(otherPresenter);
        using var host = new HeadlessWindow(panel, 280, 140);
        var editor = (TextBox)template.FindName("SummaryEditor", presenter);
        var summary = BindingOperations.GetMultiBindingExpression(editor, TextBox.TextProperty)!;
        var quantity = (BindingExpression)summary.BindingExpressions[0];
        Require(editor.Text == "6: Retired tool" && ReferenceEquals(quantity.DataItem, retired) &&
                quantity.ParentBinding.Mode == BindingMode.Default && summary.ParentMultiBinding.Delay == 250 &&
                quantity.ParentBinding.Path.PathParameters.Count == (compiled ? 1 : 0),
            "The template summary must use its first draft and preserve native child mode and delay.");
        editor.SetCurrentValue(TextBox.TextProperty, "26: pending");
        Require(summary.IsDirty && retired.Quantity == 6, "The old summary edit is queued.");

        if (presenter is ContentPresenter contentPresenter)
            contentPresenter.Content = current;
        else
            presenter.Tag = current;
        HeadlessWindow.Pump();
        Require(ReferenceEquals(template.FindName("SummaryEditor", presenter), editor) &&
                ReferenceEquals(BindingOperations.GetMultiBindingExpression(editor, TextBox.TextProperty), summary) &&
                ReferenceEquals(quantity.DataItem, current) && editor.Text == "7: Current tool",
            "The same summary editor and binding must switch to the new draft.");
        await Task.Delay(400);
        HeadlessWindow.Pump();
        Require(retired.Quantity == 6 && current.Quantity == 7, "The pending edit must leave both drafts unchanged.");

        editor.SetCurrentValue(TextBox.TextProperty, "invalid");
        await Task.Delay(400);
        HeadlessWindow.Pump();
        Require(Validation.GetErrors(editor).Any(error => error.RuleInError is GridSummaryValidation) &&
                current.Quantity == 7, "The native summary rule must reject invalid text.");
        editor.SetCurrentValue(TextBox.TextProperty, "12: ignored");
        await Task.Delay(400);
        HeadlessWindow.Pump();
        Require(current.Quantity == 12 && retired.Quantity == 6 && current.Equipment == "Current tool" &&
                !Validation.GetHasError(editor), "Corrected summary text must write only Quantity on the current draft.");

        var priorityEditor = (TextBox)template.FindName("PriorityEditor", presenter);
        var priority = BindingOperations.GetPriorityBindingExpression(priorityEditor, TextBox.TextProperty)!;
        var preferred = (BindingExpression)priority.BindingExpressions[0];
        var fallback = (BindingExpression)priority.BindingExpressions[1];
        Require(ReferenceEquals(priority.ActiveBindingExpression, fallback) && priorityEditor.Text == "12" &&
                fallback.ParentBinding.Mode == BindingMode.TwoWay &&
                fallback.ParentBinding.Path.PathParameters.Count == (compiled ? 1 : 0),
            "The priority editor must use its current draft fallback.");
        var warehouse = new EditableGridRow { Quantity = 20 };
        current.WarehouseStock = warehouse;
        HeadlessWindow.Pump();
        Require(ReferenceEquals(priority.ActiveBindingExpression, preferred) && priorityEditor.Text == "20" &&
                preferred.ParentBinding.Mode == BindingMode.Default &&
                preferred.ParentBinding.Path.PathParameters.Count == (compiled ? 2 : 0),
            "The priority editor must promote its preferred typed quantity.");
        priorityEditor.SetCurrentValue(TextBox.TextProperty, "21");
        priority.UpdateSource();
        Require(warehouse.Quantity == 21 && current.Quantity == 12, "The promoted binding writes only the warehouse.");

        current.WarehouseStock = null;
        HeadlessWindow.Pump();
        Require(ReferenceEquals(priority.ActiveBindingExpression, fallback) && priorityEditor.Text == "12",
            "The priority editor must restore the fallback after detaching the warehouse.");
        priorityEditor.SetCurrentValue(TextBox.TextProperty, "13");
        priority.UpdateSource();
        Require(current.Quantity == 13 && warehouse.Quantity == 21 && retired.Quantity == 6,
            "The fallback write must leave the detached and retired drafts unchanged.");
        var otherEditor = (TextBox)template.FindName("SummaryEditor", otherPresenter);
        Require(!ReferenceEquals(editor, otherEditor) && otherEditor.Text == "8: Other tool" &&
                other.Quantity == 8 && unrelated.Quantity == 99,
            "The second template instance and the templated controls' ambient DataContext must retain their own values.");
        if (template is ControlTemplate)
        {
            var capture = (TextBox)template.FindName("MultiCapture", presenter);
            var multiCapture = BindingOperations.GetMultiBindingExpression(capture, TextBox.TextProperty)!;
            var captureChild = (BindingExpression)multiCapture.BindingExpressions[1];
            Require(capture.Text == "Current tool" && ReferenceEquals(captureChild.DataItem, current) &&
                    captureChild.ParentBinding.Mode == BindingMode.OneWayToSource &&
                    captureChild.ParentBinding.Path.PathParameters.Count == (compiled ? 1 : 0),
                "The multi-value editor must display the equipment label and use the expected source-only capture.");
            capture.SetCurrentValue(TextBox.TextProperty, "14");
            Require(current.Quantity == 13, "Captured quantity waits for explicit save.");
            multiCapture.UpdateSource();
            Require(current.Quantity == 14 && retired.Quantity == 6 && other.Quantity == 8 &&
                    current.Equipment == "Current tool", "Capture writes only the current draft's quantity.");

            var capturePriority = (TextBox)template.FindName("PriorityCapture", presenter);
            var priorityCapture = BindingOperations.GetPriorityBindingExpression(capturePriority, TextBox.TextProperty)!;
            var sourceOnly = (BindingExpression)priorityCapture.BindingExpressions[0];
            var captureWarehouse = new EditableGridRow { Quantity = 22 };
            var captureDraft = new EditableGridRow { Quantity = 15, Equipment = "Capture tool", WarehouseStock = captureWarehouse };
            presenter.Tag = captureDraft;
            HeadlessWindow.Pump();
            Require(ReferenceEquals(priorityCapture.ActiveBindingExpression, sourceOnly) &&
                    ReferenceEquals(sourceOnly.DataItem, captureDraft) &&
                    sourceOnly.ParentBinding.Mode == BindingMode.OneWayToSource &&
                    sourceOnly.ParentBinding.Path.PathParameters.Count == (compiled ? 2 : 0),
                "The source-only child must bind to the replacement draft's available warehouse.");
            var beforeCapture = captureWarehouse.Quantity;
            capturePriority.SetCurrentValue(TextBox.TextProperty, "24");
            Require(captureWarehouse.Quantity == beforeCapture, "Warehouse capture waits for explicit save.");
            priorityCapture.UpdateSource();
            Require(captureWarehouse.Quantity == 24 && captureDraft.Quantity == 15 && warehouse.Quantity == 21 &&
                    current.Quantity == 14 && unrelated.Quantity == 99 && other.Quantity == 8,
                "Priority capture writes only to the active warehouse quantity.");
            captureWarehouse.Quantity = 25;
            HeadlessWindow.Pump();
            Require(capturePriority.Text == "24", "Warehouse changes cannot repopulate the source-only editor.");
            Console.WriteLine($"{(compiled ? "compiled" : "stock")}: both source-only collection children captured into the selected draft.");
        }
        Console.WriteLine($"{(compiled ? "compiled" : "stock")} {key}: both bindings isolated edits across two template instances.");
    }

    private static async Task CheckClasslessWritebackAsync(UserControl view, bool compiled)
    {
        var template = (DataTemplate)view.FindResource("EditableCheckoutCard");
        var previous = new ProbeLeaf { Number = 6, Query = "original draft" };
        var current = new ProbeLeaf { Number = 7, Query = "current draft" };
        var presenter = new ContentPresenter { Content = previous, ContentTemplate = template };
        using var host = new HeadlessWindow(presenter, 280, 100);
        var editor = (TextBox)template.FindName("QuantityEditor", presenter);
        var expression = editor.GetBindingExpression(TextBox.TextProperty)!;
        Require(expression.ParentBinding.Mode == BindingMode.TwoWay && expression.ParentBinding.Delay == 250 &&
                expression.ParentBinding.Path.PathParameters.Count == (compiled ? 1 : 0) &&
                ReferenceEquals(expression.DataItem, previous) && editor.Text == "6",
            "The classless editor must attach a native delayed TwoWay binding to the first draft.");
        editor.SetCurrentValue(TextBox.TextProperty, "26");
        Require(expression.IsDirty && previous.Number == 6, "The first draft's edit must be queued.");

        presenter.Content = current;
        HeadlessWindow.Pump();
        Require(ReferenceEquals(template.FindName("QuantityEditor", presenter), editor) &&
                ReferenceEquals(editor.GetBindingExpression(TextBox.TextProperty), expression) &&
                ReferenceEquals(expression.DataItem, current) && editor.Text == "7",
            "The same editor and binding expression must follow the replacement draft.");
        await Task.Delay(400);
        HeadlessWindow.Pump();
        Require(previous.Number == 6 && current.Number == 7 && editor.Text == "7",
            "The canceled edit must leave both drafts unchanged.");

        editor.SetCurrentValue(TextBox.TextProperty, "-1");
        await Task.Delay(400);
        HeadlessWindow.Pump();
        Require(current.Number == 7 && Validation.GetErrors(editor)
                .Any(error => error.RuleInError is ExceptionValidationRule),
            "The replacement editor must surface a rejected setter through native validation.");
        editor.SetCurrentValue(TextBox.TextProperty, "12");
        await Task.Delay(400);
        HeadlessWindow.Pump();
        Require(current.Number == 12 && previous.Number == 6 && !Validation.GetHasError(editor),
            "A corrected edit must update the current draft and clear the error.");

        var caption = (TextBox)template.FindName("CaptionEditor", presenter);
        var captionExpression = caption.GetBindingExpression(TextBox.TextProperty)!;
        Require(captionExpression.ParentBinding.Mode == BindingMode.Default && caption.Text == "current draft",
            "The caption editor must preserve the authored Default mode.");
        caption.SetCurrentValue(TextBox.TextProperty, "updated draft");
        Require(current.Query == "current draft", "The caption edit stays pending until explicitly saved.");
        captionExpression.UpdateSource();
        Require(current.Query == "updated draft" && previous.Query == "original draft",
            "The default two-way metadata writes only to the current draft.");

        var capture = (TextBox)template.FindName("PriceCapture", presenter);
        var captureExpression = capture.GetBindingExpression(TextBox.TextProperty)!;
        var previousPrice = previous.Price;
        Require(captureExpression.ParentBinding.Mode == BindingMode.OneWayToSource &&
                ReferenceEquals(captureExpression.DataItem, current),
            "The capture editor must follow the current draft.");
        capture.SetCurrentValue(TextBox.TextProperty, "18");
        captureExpression.UpdateSource();
        Require(current.Price == 18 && previous.Price == previousPrice,
            "The source-only editor writes to the current draft.");
        current.Price = 22;
        HeadlessWindow.Pump();
        Require(capture.Text == "18", "Source changes do not replace source-only input.");

        var controlTemplate = (ControlTemplate)view.FindResource("EditableCheckoutControl");
        var control = new ContentControl { Template = controlTemplate, DataContext = previous };
        using var controlHost = new HeadlessWindow(control, 280, 40);
        var controlEditor = (TextBox)controlTemplate.FindName("ControlQuantityEditor", control);
        control.DataContext = current;
        HeadlessWindow.Pump();
        Require(ReferenceEquals(controlTemplate.FindName("ControlQuantityEditor", control), controlEditor) &&
                controlEditor.Text == "12", "The classless ControlTemplate reuses its editor on the new draft.");
        AppSmoke.SetText(controlEditor, "19");
        Require(current.Number == 19 && previous.Number == 6,
            "The classless ControlTemplate writes only to the current draft.");
    }

    private static void CheckClasslessValidation(UserControl view, bool compiled)
    {
        var template = (DataTemplate)view.FindResource("ValidatedCheckoutCard");
        var retired = new ProbeLeaf { Number = 6 };
        var current = new ProbeLeaf { Number = 7 };
        var other = new ProbeLeaf { Number = 8 };
        var first = new ContentPresenter { Content = retired, ContentTemplate = template };
        var second = new ContentPresenter { Content = other, ContentTemplate = template };
        var panel = new StackPanel();
        panel.Children.Add(first);
        panel.Children.Add(second);
        using var host = new HeadlessWindow(panel, 280, 90);
        var display = (TextBlock)template.FindName("Quantity", first);
        var otherDisplay = (TextBlock)template.FindName("Quantity", second);
        var snapshot = (TextBlock)template.FindName("QuantitySnapshot", first);
        var summary = (TextBlock)template.FindName("SummaryQuantity", first);
        var summaryExpression = BindingOperations.GetMultiBindingExpression(summary, TextBlock.TextProperty)!;
        var summaryChild = (BindingExpression)summaryExpression.BindingExpressions[0];
        var expression = display.GetBindingExpression(TextBlock.TextProperty)!;
        Require(display != otherDisplay && display.Text == "6" && otherDisplay.Text == "8" &&
                ReferenceEquals(expression.DataItem, retired) &&
                expression.ParentBinding.Path.PathParameters.Count == (compiled ? 1 : 0) &&
                expression.ParentBinding.Mode == BindingMode.OneWay && expression.ParentBinding.NotifyOnValidationError &&
                expression.ParentBinding.ValidatesOnDataErrors,
            "The classless template must create two displays with the expected native read binding.");

        var events = new List<(ValidationErrorEventAction Action, object Message)>();
        EventHandler<ValidationErrorEventArgs> track = (_, args) =>
        {
            if (ReferenceEquals(args.OriginalSource, display) && ReferenceEquals(args.Error.BindingInError, expression))
                events.Add((args.Action, args.Error.ErrorContent));
        };
        Validation.AddErrorHandler(panel, track);
        try
        {
            retired.SetExternalError("Old quantity unavailable");
            HeadlessWindow.Pump();
            Require(Validation.GetHasError(display) && !Validation.GetHasError(otherDisplay) &&
                    events.SequenceEqual(new[] { (ValidationErrorEventAction.Added, (object)"Old quantity unavailable") }),
                "The original draft must report its own error through the template host.");

            first.Content = current;
            HeadlessWindow.Pump();
            Require(ReferenceEquals(template.FindName("Quantity", first), display) &&
                    ReferenceEquals(display.GetBindingExpression(TextBlock.TextProperty), expression) &&
                    ReferenceEquals(expression.DataItem, current) && display.Text == "7" &&
                    !Validation.GetHasError(display) && events.Last() ==
                        (ValidationErrorEventAction.Removed, "Old quantity unavailable"),
                "The same visual and expression must switch sources and route removal of the old error.");

            events.Clear();
            retired.SetExternalError("Late retired error");
            HeadlessWindow.Pump();
            Require(!Validation.GetHasError(display) && events.Count == 0,
                "A detached draft cannot route a new error through the reused visual.");
            current.SetExternalError("Current quantity needs review");
            HeadlessWindow.Pump();
            Require(Validation.GetHasError(display) && !Validation.GetHasError(otherDisplay),
                "The replacement draft still reports its own error.");
            current.SetExternalError(null);
            HeadlessWindow.Pump();
            Require(!Validation.GetHasError(display) && events.SequenceEqual(new[]
                {
                    (ValidationErrorEventAction.Added, (object)"Current quantity needs review"),
                    (ValidationErrorEventAction.Removed, (object)"Current quantity needs review")
                }),
                "The host must receive both events from the current draft only.");

            events.Clear();
            Require(ReferenceEquals(template.FindName("SummaryQuantity", first), summary) &&
                    ReferenceEquals(summaryChild.DataItem, current) && summaryChild.ParentBinding.ValidatesOnDataErrors &&
                    summaryChild.ParentBinding.Path.PathParameters.Count == (compiled ? 1 : 0),
                "The reused summary must keep its data-error option on the current draft's child binding.");
            current.Number = 62;
            HeadlessWindow.Pump();
            Require(display.Text == "62" && Validation.GetErrors(display).Any(error =>
                    error.RuleInError is DataErrorValidationRule && Equals(error.ErrorContent, "Too high")) &&
                    !Validation.GetHasError(otherDisplay),
                "The read-only display must validate IDataErrorInfo on a value transferred from its source.");
            Require(summary.Text == "62 for initial" && Validation.GetErrors(summary).Any(error =>
                    ReferenceEquals(error.BindingInError, summaryChild) && error.RuleInError is DataErrorValidationRule &&
                    Equals(error.ErrorContent, "Too high")),
                "The OneWay MultiBinding child must validate IDataErrorInfo during its source-to-target transfer.");
            Require(snapshot.Text == "7" && !Validation.GetHasError(snapshot),
                "A OneTime binding keeps the last source snapshot between transfers.");
            current.Number = 7;
            HeadlessWindow.Pump();
            Require(display.Text == "7" && !Validation.GetHasError(display) &&
                    summary.Text == "7 for initial" && !Validation.GetHasError(summary) && events.SequenceEqual(new[]
                {
                    (ValidationErrorEventAction.Added, (object)"Too high"),
                    (ValidationErrorEventAction.Removed, (object)"Too high")
                }),
                "Correcting the source must route removal of the IDataErrorInfo error.");

            first.Content = new ProbeLeaf { Number = 62 };
            HeadlessWindow.Pump();
            Require(ReferenceEquals(template.FindName("QuantitySnapshot", first), snapshot) && snapshot.Text == "62" &&
                    Validation.GetErrors(snapshot).Any(error => error.RuleInError is DataErrorValidationRule &&
                        Equals(error.ErrorContent, "Too high")),
                "A OneTime binding validates the initial transfer from a replacement source.");

        }
        finally
        {
            Validation.RemoveErrorHandler(panel, track);
        }
    }

    private static void CheckInterfaceWrite(UserControl view, TemplateProbeModel model)
    {
        var editor = AppSmoke.Named<TextBox>(view, "InterfaceEditor");
        Require(editor.Text == "first draft", "The interface binding selects the explicit property.");
        var original = model.Selection;
        AppSmoke.SetText(editor, "submitted");
        Require(original.@event == "submitted" && ((ExplicitDraft)original).@event == "public display value",
            "The interface setter receives the edit even when a public member has the same name.");

        model.Selection = new ExplicitDraft("replacement draft");
        HeadlessWindow.Pump();
        Require(editor.Text == "replacement draft", "The interface binding reads the replacement model.");
        AppSmoke.SetText(editor, "replacement edit");
        Require(model.Selection.@event == "replacement edit" && original.@event == "submitted",
            "Writes follow the active interface instance.");
    }

    private static TextBlock CardText(ContentPresenter presenter)
    {
        presenter.ApplyTemplate();
        return (TextBlock)presenter.ContentTemplate.FindName("CardText", presenter);
    }

    private static TextBox DataEditor(ContentPresenter presenter)
    {
        presenter.ApplyTemplate();
        return (TextBox)presenter.ContentTemplate.FindName("DataEditor", presenter);
    }

    private static void Require(bool accepted, string message)
    {
        if (!accepted)
            throw new InvalidOperationException(message);
    }
}
