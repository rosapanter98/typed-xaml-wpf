using System.Windows;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using System.Windows.Data;
using System.Windows.Media;

namespace EquipmentCheckout.Verification;

internal static class BindingSmoke
{
    internal static async Task RunAsync()
    {
        var failures = new List<string>();
        RunPair("conversion, setter exceptions, and both WPF data-error interfaces", ValidationAndConversion, failures);
        RunPair("routed validation events clear on correction and draft replacement", ControlLifecycleSmoke.RoutedValidation, failures);
        RunPair("explicit writes and routed focus-loss updates", UpdateTiming, failures);
        RunPair("BindingGroup commit and IEditableObject rollback", BindingTransactions, failures);
        RunPair("nullable checkbox and combo box selection", Selectors, failures);
        RunPair("ComboBox selection stays synchronized with its filtered collection view", ControlLifecycleSmoke.SynchronizedCollectionView, failures);
        RunPair("ComboBox key selection before items arrive and across list replacement", ControlLifecycleSmoke.KeyedSelection, failures);
        RunPair("DatePicker valid and invalid text, date clear and model refresh", ControlLifecycleSmoke.NullableDate, failures);
        RunPair("shared BasedOn style across independent data contexts", ControlLifecycleSmoke.SharedStyle, failures);
        RunPair("OneTime snapshot versus live updates and root replacement", ControlLifecycleSmoke.OneTimeSnapshot, failures);
        RunPair("nullable expressions recover through guarded and optional paths", ControlLifecycleSmoke.NullableExpressions, failures);
        RunPair("OneWay and TwoWay updates on attached Grid properties", AttachedGridPosition, failures);
        RunPair("named element edits and relative source updates", ExplicitSources, failures);
        RunPair("indexed rows, keyed bins, fallback recovery, and indexed TwoWay edits", Indexers, failures);
        RunPair("routed transfer events and draft replacement", TransferSmoke.Exercise, failures);
        RunPair("120 leaf replacements, null recovery, and DataContext replacement", SourceReplacement, failures);
        RunPair("typed item templates while scrolling and recycling", RecycledTemplates, failures);

        RunPair("French decimal and null placeholder round-trips", LocaleAndNull, failures);
        RunPair("worker thread value and validation notifications during source replacement", WorkerNotifications, failures);
        RunPair("pending writes across DataContext replacement", PendingWritesAfterReplacement, failures);
        RunPair("escaped binding options and nested null", EscapedLiterals, failures);
        RunPair("escaped expression options, source changes and null recovery", EscapedExpressionOptions, failures);
        await RunDelayedUpdatesAsync();
        ReattachViews();

        var unsupported = new CompiledProbes { DataContext = new { Leaf = new ProbeLeaf { Number = 80 } } };
        using (var host = new HeadlessWindow(unsupported, 460, 300))
        {
            var number = AppSmoke.Named<TextBox>(unsupported, "Number");
            Require(number.Text == "unavailable", "A duck-typed root cannot satisfy a compiled type contract.");
        }
        Console.WriteLine("PASS  compiled binding rejects a wrong runtime root via its fallback");

        if (failures.Count != 0)
            throw new InvalidOperationException(string.Join(Environment.NewLine, failures));
    }

    private static void RunPair(string name, Action<UserControl, ProbeModel> exercise, List<string> failures)
    {
        var outcomes = new List<string>();
        foreach (bool compiled in new[] { false, true })
        {
            string variant = compiled ? "compiled" : "stock";
            try
            {
                var model = new ProbeModel();
                UserControl view = compiled ? new CompiledProbes() : new StockProbes();
                view.DataContext = model;
                using var host = new HeadlessWindow(view, 460, 320);
                exercise(view, model);
            }
            catch (Exception error)
            {
                outcomes.Add($"{variant}: {error.GetBaseException().Message}");
            }
        }

        if (outcomes.Count == 0)
            Console.WriteLine($"PASS  {name}");
        else
        {
            string result = $"{name}: {string.Join(" | ", outcomes)}";
            failures.Add(result);
            Console.WriteLine($"FAIL  {result}");
        }
    }

    private static void ValidationAndConversion(UserControl view, ProbeModel model)
    {
        var box = AppSmoke.Named<TextBox>(view, "Number");
        var leaf = model.Leaf!;
        AppSmoke.SetText(box, "15");
        Require(leaf.Number == 15, "Valid text converts to an integer.");
        AppSmoke.SetText(box, "1e500");
        Require(leaf.Number == 15 && Validation.GetHasError(box), "Bad numeric text cannot mutate its source.");
        AppSmoke.SetText(box, "-8");
        Require(leaf.Number == 15 && Validation.GetHasError(box), "Negative value raises a validation error.");
        AppSmoke.SetText(box, "55");
        Require(leaf.Number == 55 && HasError(box, "Too high"), "IDataErrorInfo receives Number as the member name.");
        AppSmoke.SetText(box, "23");
        Require(!Validation.GetHasError(box), "A valid edit clears the validation errors.");
        leaf.SetExternalError("Rejected outside the editor");
        HeadlessWindow.Pump();
        Require(HasError(box, "Rejected outside the editor"), "INotifyDataErrorInfo receives Number as the member name.");
        leaf.SetExternalError(null);
        HeadlessWindow.Pump();
        Require(!Validation.GetHasError(box), "Clearing the notification removes the error.");
    }

    private static void UpdateTiming(UserControl view, ProbeModel model)
    {
        var deferred = AppSmoke.Named<TextBox>(view, "Deferred");
        AppSmoke.SetText(deferred, "after focus");
        Require(model.Name == "initial", "Default TextBox trigger waits.");
        deferred.RaiseEvent(new RoutedEventArgs(UIElement.LostFocusEvent, deferred));
        HeadlessWindow.Pump();
        Require(model.Name == "after focus", "LostFocus transfers the edit.");

        var pending = AppSmoke.Named<TextBox>(view, "Pending");
        AppSmoke.SetText(pending, "explicit");
        Require(model.Name == "after focus", "Explicit trigger waits.");
        pending.GetBindingExpression(TextBox.TextProperty)!.UpdateSource();
        Require(model.Name == "explicit", "UpdateSource transfers the pending edit.");
    }

    private static void BindingTransactions(UserControl view, ProbeModel model)
    {
        var group = AppSmoke.Named<StackPanel>(view, "Transaction").BindingGroup;
        var pending = AppSmoke.Named<TextBox>(view, "Pending");
        group.BeginEdit();
        AppSmoke.SetText(pending, "committed by group");
        Require(model.Name == "initial", "Pending group value is buffered.");
        Require(Equals(group.GetValue(model, nameof(ProbeModel.Name)), "committed by group"),
            "BindingGroup can find the proposed value by the authored property name.");
        Require(group.CommitEdit() && model.Name == "committed by group", "Group commit writes the property.");

        group.BeginEdit();
        AppSmoke.SetText(pending, "rolled back");
        Require(group.UpdateSources() && model.Name == "rolled back", "Group can stage a model update.");
        group.CancelEdit();
        HeadlessWindow.Pump();
        Require(model.Name == "committed by group" && pending.Text == "committed by group",
            "Cancel restores both the model and the editor.");
    }

    private static void Selectors(UserControl view, ProbeModel model)
    {
        var flag = AppSmoke.Named<CheckBox>(view, "Flag");
        flag.SetCurrentValue(ToggleButton.IsCheckedProperty, true);
        HeadlessWindow.Pump();
        Require(model.Flag == true, "A checked box transfers true.");
        flag.SetCurrentValue(ToggleButton.IsCheckedProperty, null);
        HeadlessWindow.Pump();
        Require(model.Flag is null, "The indeterminate state transfers null.");
        model.Flag = false;
        HeadlessWindow.Pump();
        Require(flag.IsChecked == false, "The model can clear the checkbox.");

        var choice = AppSmoke.Named<ComboBox>(view, "Choice");
        choice.SetCurrentValue(Selector.SelectedItemProperty, "B");
        HeadlessWindow.Pump();
        Require(model.Choice == "B", "Changing the selection writes back.");
        model.Choice = "C";
        HeadlessWindow.Pump();
        Require(Equals(choice.SelectedItem, "C"), "A source notification changes the selection.");
    }

    private static void SourceReplacement(UserControl view, ProbeModel model)
    {
        var box = AppSmoke.Named<TextBox>(view, "Number");
        var previous = model.Leaf!;
        for (int i = 0; i < 120; i++)
        {
            int oldValue = previous.Number;
            var next = new ProbeLeaf { Number = i + 1 };
            model.Leaf = next;
            HeadlessWindow.Pump();
            Require(box.Text == (i + 1).ToString(), "Replacement must immediately read its own value.");
            AppSmoke.SetText(box, (i + 2).ToString());
            Require(next.Number == i + 2 && previous.Number == oldValue, "A retired leaf must receive no writes.");
            previous = next;
        }
        model.Leaf = null;
        HeadlessWindow.Pump();
        Require(box.Text == "unavailable", "Missing receiver uses the fallback.");
        int previousValue = previous.Number;
        AppSmoke.SetText(box, "37");
        Require(previous.Number == previousValue, "Editing through a null path cannot reach the old model.");
        var replacement = new ProbeModel();
        view.DataContext = replacement;
        HeadlessWindow.Pump();
        AppSmoke.SetText(box, "19");
        Require(replacement.Leaf!.Number == 19, "Replacement DataContext receives writes.");
    }

    private static void RecycledTemplates(UserControl view, ProbeModel model)
    {
        var list = AppSmoke.Named<ListBox>(view, "RecycledRows");
        foreach (int index in new[] { 0, 80, 2, 92, 1, 67, 0 })
        {
            var row = model.Rows[index];
            list.ScrollIntoView(row);
            list.UpdateLayout();
            HeadlessWindow.Pump();
            var item = list.ItemContainerGenerator.ContainerFromItem(row) as ListBoxItem;
            Require(item is not null, $"Row {index} is realized after scrolling.");
            var editor = FindChild<TextBox>(item!) ?? throw new InvalidOperationException("Row editor was not created.");
            Require(editor.Text == row.Number.ToString(), "A realized editor reads its own row.");
            int oldFirst = model.Rows[0].Number;
            AppSmoke.SetText(editor, "42");
            Require(row.Number == 42, "The realized editor writes its current row.");
            if (index != 0)
                Require(model.Rows[0].Number == oldFirst, "No write leaks to the first row.");
        }
    }

    private static void LocaleAndNull(UserControl view, ProbeModel model)
    {
        var cost = AppSmoke.Named<TextBox>(view, "Cost");
        Require(cost.Text == "12,50", "StringFormat uses the target Language for the initial decimal.");
        AppSmoke.SetText(cost, "99,25");
        Require(model.Leaf!.Price == 99.25m, "Localized decimal text writes the numeric value.");
        AppSmoke.SetText(cost, "not a price");
        Require(model.Leaf.Price == 99.25m && Validation.GetHasError(cost),
            "A malformed decimal cannot mutate the previous value.");
        AppSmoke.SetText(cost, "22,75");
        Require(model.Leaf.Price == 22.75m && !Validation.GetHasError(cost),
            "Localized numeric input recovers from conversion failure.");
        model.Leaf.Price = 0.126m;
        HeadlessWindow.Pump();
        Require(cost.Text == "0,13", "Source updates apply the same localized format.");

        var fieldLocale = AppSmoke.Named<TextBox>(view, "FieldLocale");
        var fieldBinding = fieldLocale.GetBindingExpression(TextBox.TextProperty);
        Require(string.Equals(fieldLocale.Language.IetfLanguageTag, "fr-FR", StringComparison.OrdinalIgnoreCase) &&
            fieldBinding is { ParentBinding.ConverterCulture.Name: "en-US" } &&
            fieldBinding.ParentBinding.Path.PathParameters.Count == (view is CompiledProbes ? 2 : 0),
            "The field's binding must retain the explicit conversion culture on the expected path.");
        Require(fieldLocale.Text == "0.13", "The explicit culture must override French formatting for this field.");
        AppSmoke.SetText(fieldLocale, "16.25");
        HeadlessWindow.Pump();
        Require(model.Leaf.Price == 16.25m && fieldLocale.Text == "16.25" && cost.Text == "16,25",
            "The same numeric source must accept the US override and update the French editor independently.");

        var inherited = AppSmoke.Named<TextBlock>(view, "InheritedCulture");
        Require(inherited.Text == "16,25" &&
            inherited.GetBindingExpression(TextBlock.TextProperty) is { ParentBinding.ConverterCulture: null },
            "An explicit null culture must use the target language.");
        var invariant = AppSmoke.Named<TextBlock>(view, "InvariantCulture");
        Require(invariant.Text == "16.25" &&
            invariant.GetBindingExpression(TextBlock.TextProperty) is { ParentBinding.ConverterCulture.Name: "" },
            "An empty culture string must select invariant conversion.");

        var note = AppSmoke.Named<TextBox>(view, "Note");
        Require(note.Text == "(none)", "Null displays its placeholder.");
        AppSmoke.SetText(note, "repacked");
        Require(model.Note == "repacked", "Typing over the placeholder writes a normal value.");
        AppSmoke.SetText(note, "(none)");
        Require(model.Note is null, "Entering TargetNullValue maps back to null.");
    }

    private static void WorkerNotifications(UserControl view, ProbeModel model)
    {
        var number = AppSmoke.Named<TextBox>(view, "Number");
        for (int i = 0; i < 24; i++)
        {
            var retired = model.Leaf!;
            var current = new ProbeLeaf();
            model.Leaf = current;
            int expected = i + 10;
            Task.Run(() =>
            {
                retired.Number = 49;
                retired.SetExternalError("retired");
                current.Number = expected;
                current.SetExternalError("current");
            }).GetAwaiter().GetResult();
            HeadlessWindow.Pump();
            Require(number.Text == expected.ToString() && HasError(number, "current") && !HasError(number, "retired"),
                $"Only the active source can transfer worker-thread value and error notifications at swap {i}.");
            Task.Run(() => current.SetExternalError(null)).GetAwaiter().GetResult();
            HeadlessWindow.Pump();
            Require(!Validation.GetHasError(number), $"The active source clears the worker-thread error at swap {i}.");
        }
    }

    private static void PendingWritesAfterReplacement(UserControl view, ProbeModel original)
    {
        var deferred = AppSmoke.Named<TextBox>(view, "Deferred");
        var pending = AppSmoke.Named<TextBox>(view, "Pending");
        AppSmoke.SetText(deferred, "stale lost-focus edit");
        AppSmoke.SetText(pending, "stale explicit edit");
        Require(original.Name == "initial", "Both pending edits are still buffered.");

        var current = new ProbeModel { Name = "replacement" };
        view.DataContext = current;
        HeadlessWindow.Pump();
        Require(deferred.Text == "replacement" && pending.Text == "replacement",
            "A context change refreshes both pending fields.");
        deferred.RaiseEvent(new RoutedEventArgs(UIElement.LostFocusEvent, deferred));
        pending.GetBindingExpression(TextBox.TextProperty)!.UpdateSource();
        HeadlessWindow.Pump();
        Require(original.Name == "initial" && current.Name == "replacement",
            "Neither stale edit can affect the retired or active source.");
        AppSmoke.SetText(pending, "current edit");
        pending.GetBindingExpression(TextBox.TextProperty)!.UpdateSource();
        Require(current.Name == "current edit", "Explicit updates continue on the replacement source.");
    }

    private static void EscapedLiterals(UserControl view, ProbeModel model)
    {
        var escaped = AppSmoke.Named<TextBox>(view, "EscapedNull");
        Require(escaped.Text == "{x:Null}", "An escaped x:Null displays as literal text.");
        Require(AppSmoke.Named<TextBox>(view, "LiteralPrefix").Text == "{}pending",
            "Escaped braces cannot start an empty-brace escape prefix.");
        Require(AppSmoke.Named<TextBox>(view, "StandardPrefix").Text == "{x:Null}",
            "The ordinary empty-brace escape keeps the following literal.");
        foreach (string name in new[] { "QuotedNull", "NestedNull" })
        {
            var box = AppSmoke.Named<TextBox>(view, name);
            Require(box.GetBindingExpression(TextBox.TextProperty)!.ParentBinding.TargetNullValue is null &&
                box.Text.Length == 0, "An unescaped x:Null still creates a null value.");
        }

        AppSmoke.SetText(escaped, "Repacked");
        Require(model.Note == "Repacked", "A normal edit reaches the source.");
        AppSmoke.SetText(escaped, "{x:Null}");
        Require(model.Note is null, "Entering the literal placeholder maps back to null.");

        Require(AppSmoke.Named<TextBox>(view, "EscapedFormat").Text == "004",
            "Escaped format braces are decoded and applied.");
        model.Leaf = null;
        HeadlessWindow.Pump();
        Require(AppSmoke.Named<TextBox>(view, "EscapedFallback").Text == "{waiting}",
            "An unavailable source uses the escaped fallback text.");
        Require(AppSmoke.Named<TextBox>(view, "MarkerFallback").Text == "{tx:Bind Display text}",
            "An escaped marker inside stock Binding remains literal text.");
    }

    private static void EscapedExpressionOptions(UserControl view, ProbeModel model)
    {
        var formatted = AppSmoke.Named<TextBlock>(view, "ExpressionEscapedFormat");
        var fallback = AppSmoke.Named<TextBlock>(view, "ExpressionEscapedFallback");
        var prefix = AppSmoke.Named<TextBlock>(view, "ExpressionEscapedPrefix");
        var unformatted = AppSmoke.Named<TextBlock>(view, "ExpressionNestedNull");
        Require(formatted.Text == "004" && unformatted.Text == "4",
            "Escaped format braces produce the expected format, and actual x:Null leaves it unset.");

        model.Leaf!.Number = 27;
        HeadlessWindow.Pump();
        Require(formatted.Text == "027" && fallback.Text == "27" && unformatted.Text == "27",
            "Expression options survive source notifications.");

        model.Leaf = null;
        HeadlessWindow.Pump();
        Require(fallback.Text == "{ready}" && prefix.Text == "{}waiting",
            "An unavailable source displays the escaped fallback text verbatim.");

        model.Leaf = new ProbeLeaf { Number = 9 };
        HeadlessWindow.Pump();
        Require(formatted.Text == "009" && fallback.Text == "9",
            "A replacement source leaves the fallback state and restores formatting.");
    }

    private static async Task RunDelayedUpdatesAsync()
    {
        foreach (bool stock in new[] { true, false })
        {
            var model = new ProbeModel();
            UserControl view = stock ? new StockProbes() : new CompiledProbes();
            view.DataContext = model;
            using var host = new HeadlessWindow(view, 460, 320);
            var editor = AppSmoke.Named<TextBox>(view, "Delayed");
            var leaf = model.Leaf!;
            var writes = new List<string>();
            var updated = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
            leaf.PropertyChanged += (_, change) =>
            {
                if (change.PropertyName == nameof(ProbeLeaf.Query))
                {
                    writes.Add(leaf.Query);
                    updated.TrySetResult();
                }
            };

            var binding = editor.GetBindingExpression(TextBox.TextProperty);
            Require(binding?.ParentBinding.Delay == 100, "The actual WPF Binding carries the authored delay.");
            editor.SetCurrentValue(TextBox.TextProperty, "g");
            editor.SetCurrentValue(TextBox.TextProperty, "ge");
            editor.SetCurrentValue(TextBox.TextProperty, "gear");
            Require(leaf.Query == "initial" && writes.Count == 0, "The edit is buffered.");
            await updated.Task.WaitAsync(TimeSpan.FromSeconds(3));
            Require(writes.SequenceEqual(["gear"]), "WPF writes only the last edit.");

            editor.SetCurrentValue(TextBox.TextProperty, "retired edit");
            var replacement = new ProbeLeaf { Query = "replacement" };
            model.Leaf = replacement;
            await Task.Delay(300);
            HeadlessWindow.Pump();
            Require(leaf.Query == "gear" && replacement.Query == "replacement" && editor.Text == "replacement",
                "A buffered edit cannot leak across receiver replacement.");
        }
        Console.WriteLine("PASS  native delayed writes coalesce and survive receiver replacement");
    }

    private static void Indexers(UserControl view, ProbeModel model)
    {
        var row = AppSmoke.Named<TextBox>(view, "IndexedRow");
        var late = AppSmoke.Named<TextBlock>(view, "MissingRow");
        var bin = AppSmoke.Named<TextBlock>(view, "IndexedBin");
        var first = AppSmoke.Named<TextBox>(view, "FirstBinCode");
        var second = AppSmoke.Named<TextBlock>(view, "SecondBinCode");

        Require(row.Text == "initial" && late.Text == "not loaded" && bin.Text == "Overflow bin" &&
            first.Text == "A1" && second.Text == "B2", "Integer and string indexers select the expected items.");
        var previousRow = model.Rows[0];
        model.Rows[0] = new ProbeLeaf { Query = "Replacement row" };
        model.Rows.Add(new ProbeLeaf { Query = "Now loaded" });
        model.Bins = new() { ["overflow"] = new() { Query = "Relocated bin" } };
        HeadlessWindow.Pump();
        Require(row.Text == "Replacement row" && late.Text == "Now loaded" && bin.Text == "Relocated bin",
            "Indexed paths follow item and collection replacement and recover when an index appears.");

        AppSmoke.SetText(row, "Edited row");
        AppSmoke.SetText(first, "C3");
        Require(model.Rows[0].Query == "Edited row" && previousRow.Query == "initial" &&
            model.BinCodes[0] == "C3" && model.BinCodes[1] == "B2" && second.Text == "B2",
            "TwoWay writes reach the current indexed row or collection entry only.");

        model.Rows[0].Query = "Updated row";
        model.BinCodes[1] = "D4";
        HeadlessWindow.Pump();
        Require(row.Text == "Updated row" && first.Text == "C3" && second.Text == "D4",
            "Item notifications and separate indices stay isolated.");

        var group = AppSmoke.Named<StackPanel>(view, "IndexedTransaction").BindingGroup;
        var pendingFirst = AppSmoke.Named<TextBox>(view, "PendingFirstCode");
        var pendingSecond = AppSmoke.Named<TextBox>(view, "PendingSecondCode");
        group.BeginEdit();
        AppSmoke.SetText(pendingFirst, "East");
        AppSmoke.SetText(pendingSecond, "West");
        Require(model.PendingBinCodes[0] == "E1" && model.PendingBinCodes[1] == "F2" &&
            Equals(group.GetValue(model.PendingBinCodes, "[0]"), "East") &&
            Equals(group.GetValue(model.PendingBinCodes, "[1]"), "West"),
            "The binding group keeps proposed edits separate by index.");
        Require(group.CommitEdit() && model.PendingBinCodes[0] == "East" && model.PendingBinCodes[1] == "West",
            "The binding group commits both attached indexed editors.");

        var rootIndex = AppSmoke.Named<TextBox>(view, "RootBinCode");
        Require(rootIndex.Text == "C3", "An index can start at the current data context.");
        var unrelated = new List<string> { "Unrelated" };
        rootIndex.DataContext = unrelated;
        HeadlessWindow.Pump();
        var compiled = view is CompiledProbes;
        Require(rootIndex.Text == (compiled ? "wrong type" : "Unrelated"),
            "Typed root indexing enforces the declared data context type.");
        AppSmoke.SetText(rootIndex, "Edited");
        Require(unrelated[0] == (compiled ? "Unrelated" : "Edited"),
            "Typed writes cannot mutate an unrelated collection.");
    }

    private static void ExplicitSources(UserControl view, ProbeModel _)
    {
        var source = AppSmoke.Named<TextBox>(view, "ExplicitSource");
        var mirror = AppSmoke.Named<TextBox>(view, "ExplicitMirror");
        var length = AppSmoke.Named<TextBlock>(view, "ExplicitLength");
        var margin = AppSmoke.Named<TextBlock>(view, "MarginPreview");
        var ancestor = AppSmoke.Named<TextBlock>(view, "AncestorPreview");
        var outer = AppSmoke.Named<StackPanel>(view, "OuterSource");
        var self = AppSmoke.Named<TextBlock>(view, "SelfPreview");

        var expectsWpfLength = true;
#if CHECKOUT_DIRECT
        expectsWpfLength = view is not CompiledProbes;
#endif
        Require(BindingOperations.IsDataBound(length, TextBlock.TextProperty) == expectsWpfLength,
            "Only direct mode reads the named text length without a WPF binding.");
        Require(BindingOperations.IsDataBound(mirror, TextBox.TextProperty),
            "The two-way named editor retains WPF update timing.");
        Require(mirror.Text == "From source", "The binding resolves the named TextBox.");
        Require(length.Text == source.Text.Length.ToString(), "The read path reaches the named element's nested property.");
        AppSmoke.SetText(source, "Edited source");
        Require(length.Text == source.Text.Length.ToString(), "The nested read updates when the named element's text changes.");
        Require(mirror.Text == "Edited source", "The named source's dependency-property change reaches the target.");
        AppSmoke.SetText(mirror, "Edited mirror");
        Require(source.Text == "Edited mirror", "TwoWay binding writes back to the named element.");
        Require(length.Text == source.Text.Length.ToString(), "The length follows edits made through the two-way mirror.");

        Require(ancestor.Text == "outer", "FindAncestor honors AncestorLevel and selects the second panel.");
        Require(self.Text == "self", "RelativeSource Self reads the target's own property.");
        var once = AppSmoke.Named<TextBox>(view, "OneTimeSelf");
        Require(!once.IsEnabled, "OneTime sees the local value set before the binding in XAML.");
        once.IsHitTestVisible = true;
        HeadlessWindow.Pump();
        Require(!once.IsEnabled, "OneTime keeps its initial value after the source changes.");
        Require(margin.Text == "4", "RelativeSource Self reads a nested value property.");
        margin.Margin = new Thickness(7, 0, 0, 0);
        outer.Tag = "Updated ancestor";
        self.Tag = "Updated self";
        HeadlessWindow.Pump();
        Require(ancestor.Text == "Updated ancestor" && self.Text == "Updated self" && margin.Text == "7",
            "Relative bindings observe changes on their resolved source.");
    }

    private static void AttachedGridPosition(UserControl view, ProbeModel model)
    {
        var position = AppSmoke.Named<TextBlock>(view, "AttachedPosition");
        var alias = AppSmoke.Named<TextBlock>(view, "AliasedPosition");
        Require(Grid.GetColumn(position) == 4 && Grid.GetRow(position) == 4 && Grid.GetColumn(alias) == 4,
            "Both attached properties read the initial source.");

        position.SetCurrentValue(Grid.ColumnProperty, 8);
        HeadlessWindow.Pump();
        Require(model.Leaf!.Number == 8 && Grid.GetRow(position) == 8,
            "The attached TwoWay target writes the source and the OneWay target follows.");

        model.Leaf.Number = 3;
        HeadlessWindow.Pump();
        Require(Grid.GetColumn(position) == 3 && Grid.GetRow(position) == 3,
            "Both attached bindings follow source notifications.");
        position.SetCurrentValue(Grid.RowProperty, 9);
        HeadlessWindow.Pump();
        Require(model.Leaf.Number == 3, "Editing the OneWay attached target never writes the source.");

        alias.SetCurrentValue(Grid.ColumnProperty, 6);
        HeadlessWindow.Pump();
        Require(model.Leaf.Number == 6 && Grid.GetColumn(position) == 6 && Grid.GetRow(position) == 6,
            "A derived owner alias writes through the same attached dependency property.");
    }

    private static void ReattachViews()
    {
        foreach (bool compiled in new[] { false, true })
        {
            var original = new ProbeModel();
            UserControl view = compiled ? new CompiledProbes() : new StockProbes();
            view.DataContext = original;
            var box = AppSmoke.Named<TextBox>(view, "Number");

            using (var firstHost = new HeadlessWindow(view, 460, 320))
            {
                Require(box.IsLoaded, "The editor loads before detaching.");
                AppSmoke.SetText(box, "21");
                Require(original.Leaf!.Number == 21, "The first host receives writes.");
            }

            Require(!box.IsLoaded, "Disposing the first host unloads the editor.");
            var replacement = new ProbeModel();
            view.DataContext = replacement;
            using var secondHost = new HeadlessWindow(view, 460, 320);
            Require(box.IsLoaded && box.Text == replacement.Leaf!.Number.ToString(),
                "The reattached editor reads the replacement model.");
            original.Leaf!.SetExternalError("Error from the detached model");
            HeadlessWindow.Pump();
            Require(!Validation.GetHasError(box), "The retired model cannot report errors into the new view.");
            AppSmoke.SetText(box, "39");
            Require(replacement.Leaf!.Number == 39 && original.Leaf.Number == 21,
                "The reattached editor writes only to the replacement model.");
        }
        Console.WriteLine("PASS  unload, reattach and old-model error isolation");
    }

    internal static T? FindChild<T>(DependencyObject node) where T : DependencyObject
    {
        for (int i = 0; i < VisualTreeHelper.GetChildrenCount(node); i++)
        {
            var child = VisualTreeHelper.GetChild(node, i);
            if (child is T typed)
                return typed;
            if (FindChild<T>(child) is { } descendant)
                return descendant;
        }
        return null;
    }

    private static bool HasError(DependencyObject target, string message)
        => Validation.GetErrors(target).Any(error => Equals(error.ErrorContent, message));

    private static void Require(bool accepted, string context)
    {
        if (!accepted)
            throw new InvalidOperationException(context);
    }
}
