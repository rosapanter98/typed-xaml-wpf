using System.Collections.ObjectModel;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Data;

namespace EquipmentCheckout.Verification;

public partial class StockDraftTabs : TabControl
{
    public StockDraftTabs() => InitializeComponent();
}

public partial class CompiledDraftTabs : TabControl
{
    public CompiledDraftTabs() => InitializeComponent();
}

internal static class DraftTabsSmoke
{
    private static readonly TimeSpan DelayWindow = TimeSpan.FromMilliseconds(700);

    private sealed record Observation(string Stage, int First, int Second, int Replacement,
        string Text, bool Loaded, bool HasError, bool SameEditor);

    internal static async Task RunAsync()
    {
        var stock = await ExerciseAsync(new StockDraftTabs(), "stock");
        var compiled = await ExerciseAsync(new CompiledDraftTabs(), "compiled");
        if (!stock.SequenceEqual(compiled))
            throw new InvalidOperationException("Delayed tab edits differ between stock WPF and WXSG." +
                Environment.NewLine + string.Join(Environment.NewLine, stock) +
                Environment.NewLine + string.Join(Environment.NewLine, compiled));

        Console.WriteLine("PASS  draft tabs match across template reuse, unload, delayed edits, and validation");
    }

    private static async Task<List<Observation>> ExerciseAsync(TabControl tabs, string variant)
    {
        var first = new ProbeLeaf { Query = "Torque wrench", Number = 4 };
        var second = new ProbeLeaf { Query = "Inspection light", Number = 8 };
        var replacement = new ProbeLeaf { Query = "Replacement light", Number = 12 };
        var drafts = new ObservableCollection<ProbeLeaf> { first, second };
        tabs.ItemsSource = drafts;
        using var host = new HeadlessWindow(tabs, 440, 220);
        var observations = new List<Observation>();

        Select(0);
        var firstEditor = FindEditor(tabs);
        CheckReceiver(firstEditor, first, "4");
        firstEditor.SetCurrentValue(TextBox.TextProperty, "31");
        Require(first.Number == 4 && firstEditor.GetBindingExpression(TextBox.TextProperty)?.IsDirty == true,
            "Typing leaves a pending edit on the first draft.");

        Select(1);
        var secondEditor = FindEditor(tabs);
        CheckReceiver(secondEditor, second, "8");
        Require(ReferenceEquals(firstEditor, secondEditor), "Switching tabs reuses the shared content template editor.");
        Observe("switch to second draft", secondEditor, firstEditor);
        await WaitForDelayAsync();
        Observe("after first delay", secondEditor, firstEditor);
        Require(first.Number == 4 && second.Number == 8 && secondEditor.Text == "8",
            "Switching drafts cancels the pending edit on the reused editor.");

        second.SetExternalError("The previous quantity was rejected");
        HeadlessWindow.Pump();
        Require(Validation.GetHasError(secondEditor), "The selected editor shows the second draft's validation error.");
        secondEditor.SetCurrentValue(TextBox.TextProperty, "42");
        Require(second.Number == 8 && secondEditor.GetBindingExpression(TextBox.TextProperty)?.IsDirty == true,
            "A second pending edit is captured before removing the editor.");

        Select(-1);
        Require(!secondEditor.IsLoaded, "Clearing selection unloads the current editor.");
        Observe("clear selection", secondEditor, secondEditor);
        drafts[1] = replacement;
        Select(1);
        var replacementEditor = FindEditor(tabs);
        CheckReceiver(replacementEditor, replacement, "12");
        Require(!ReferenceEquals(secondEditor, replacementEditor), "Selecting a draft after unload creates a new editor.");
        Require(!Validation.GetHasError(replacementEditor), "The previous draft's validation does not follow the new receiver.");
        Observe("select replacement draft", replacementEditor, secondEditor);
        await WaitForDelayAsync();
        Observe("after second delay", replacementEditor, secondEditor);
        Require(second.Number == 8 && replacement.Number == 12 && replacementEditor.Text == "12",
            "The unloaded editor's pending write reaches neither draft.");

        replacementEditor.SetCurrentValue(TextBox.TextProperty, "-1");
        await WaitForDelayAsync();
        Require(replacement.Number == 12 && Validation.GetHasError(replacementEditor),
            "The active draft rejects an invalid delayed quantity.");
        Observe("invalid delayed edit", replacementEditor, secondEditor);

        replacementEditor.SetCurrentValue(TextBox.TextProperty, "15");
        await WaitForDelayAsync();
        Require(replacement.Number == 15 && !Validation.GetHasError(replacementEditor),
            "The replacement accepts a corrected delayed edit and clears validation.");
        Observe("valid delayed edit", replacementEditor, secondEditor);
        Console.WriteLine($"{variant}: shared editor={ReferenceEquals(firstEditor, secondEditor)}, " +
            $"recreated after unload={!ReferenceEquals(secondEditor, replacementEditor)}, " +
            $"source quantities={first.Number}/{second.Number}/{replacement.Number}");
        return observations;

        void Select(int index)
        {
            tabs.SelectedIndex = index;
            tabs.UpdateLayout();
            HeadlessWindow.Pump();
        }

        void Observe(string stage, TextBox editor, TextBox previous)
        {
            observations.Add(new Observation(stage, first.Number, second.Number, replacement.Number,
                editor.Text, editor.IsLoaded, Validation.GetHasError(editor), ReferenceEquals(editor, previous)));
        }
    }

    private static TextBox FindEditor(TabControl tabs)
    {
        var presenter = (ContentPresenter)tabs.Template.FindName("PART_SelectedContentHost", tabs);
        return (TextBox)tabs.ContentTemplate.FindName("Quantity", presenter);
    }

    private static void CheckReceiver(TextBox editor, ProbeLeaf draft, string text)
    {
        Require(editor.IsLoaded && ReferenceEquals(editor.DataContext, draft) && editor.Text == text &&
            editor.GetBindingExpression(TextBox.TextProperty) is { Status: BindingStatus.Active, ParentBinding.Delay: 400 },
            $"The selected tab reads {draft.Query} through its active delayed binding.");
    }

    private static async Task WaitForDelayAsync()
    {
        await Task.Delay(DelayWindow);
        HeadlessWindow.Pump();
    }

    private static void Require(bool accepted, string message)
    {
        if (!accepted)
            throw new InvalidOperationException(message);
    }
}
