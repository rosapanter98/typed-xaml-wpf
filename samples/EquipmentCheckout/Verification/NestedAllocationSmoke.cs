using System.ComponentModel;
using System.Globalization;
using System.Windows.Controls;
using System.Windows.Data;
using CommunityToolkit.Mvvm.ComponentModel;

namespace EquipmentCheckout.Verification;

public sealed partial class NestedAllocationDraft : ObservableObject
{
    [ObservableProperty]
    public partial AllocationLine RequestLine { get; set; } = new(requested: true, quantity: 2);

    [ObservableProperty]
    public partial AllocationLine SupplyLine { get; set; } = new(requested: false, quantity: 6);
}

public sealed partial class AllocationLine(bool requested, int quantity) : ObservableObject, IEditableObject
{
    private int? originalQuantity;
    private int quantity = quantity;

    public bool IsRequest { get; } = requested;

    public int Quantity
    {
        get => quantity;
        set => SetProperty(ref quantity, value);
    }

    public void BeginEdit() => originalQuantity ??= Quantity;
    public void EndEdit() => originalQuantity = null;

    public void CancelEdit()
    {
        if (originalQuantity is { } original)
            Quantity = original;
        originalQuantity = null;
    }
}

public sealed class NestedAllocationRule : ValidationRule
{
    internal const string Excess = "Requested equipment exceeds stock.";

    public override ValidationResult Validate(object value, CultureInfo cultureInfo)
    {
        var group = (BindingGroup)value;
        var lines = group.Items.OfType<AllocationLine>().ToArray();
        var request = lines.SingleOrDefault(line => line.IsRequest);
        var supply = lines.SingleOrDefault(line => !line.IsRequest);
        if (request is null || supply is null ||
            !group.TryGetValue(request, nameof(AllocationLine.Quantity), out var proposedRequest) ||
            !group.TryGetValue(supply, nameof(AllocationLine.Quantity), out var proposedSupply) ||
            proposedRequest is not int requested || proposedSupply is not int available)
            return new ValidationResult(false, "Both nested quantities must be present.");

        return requested >= 0 && requested <= available
            ? ValidationResult.ValidResult
            : new ValidationResult(false, Excess);
    }
}

internal static class NestedAllocationSmoke
{
    internal static void Run()
    {
        foreach (var share in new[] { false, true })
        {
            var stock = Exercise(new StockAllocationProbe(), compiled: false, share);
            var compiled = Exercise(new CompiledAllocationProbe(), compiled: true, share);
            Require(stock == compiled, "Stock and compiled nested BindingGroups diverged after replacing a draft item.");
        }
    }

    private static (ReplacementState Source, EditorReplacementState Editor) Exercise(UserControl view, bool compiled, bool share)
    {
        var draft = new NestedAllocationDraft();
        view.DataContext = draft;
        using var window = new HeadlessWindow(view, 320, 220);
        var owner = AppSmoke.Named<StackPanel>(view, "NestedAllocation");
        var requested = AppSmoke.Named<TextBox>(view, "NestedRequested");
        var available = AppSmoke.Named<TextBox>(view, "NestedAvailable");
        var group = owner.BindingGroup;
        group.SharesProposedValues = share;
        var variant = compiled ? "WXSG" : "stock WPF";
        var initialRequest = draft.RequestLine;
        CheckSources(initialRequest);

        group.BeginEdit();
        SetQuantities(8, 5);
        Require(!group.CommitEdit() && draft.RequestLine.Quantity == 2 && draft.SupplyLine.Quantity == 6 &&
            Validation.GetErrors(owner).Any(error => Equals(error.ErrorContent, NestedAllocationRule.Excess)),
            variant + " must block both writes when a nested proposal exceeds stock.");

        SetQuantities(4, 5);
        Require(group.ValidateWithoutUpdate() && draft.RequestLine.Quantity == 2 && draft.SupplyLine.Quantity == 6,
            variant + " must validate both leaf owners without writing their proposed values.");
        Require(group.CommitEdit() && draft.RequestLine.Quantity == 4 && draft.SupplyLine.Quantity == 5,
            variant + " must commit to the correct leaf owners.");

        group.BeginEdit();
        SetQuantities(3, 10);
        Require(group.UpdateSources() && draft.RequestLine.Quantity == 3 && draft.SupplyLine.Quantity == 10,
            variant + " must stage edits on both leaves.");
        group.CancelEdit();
        HeadlessWindow.Pump();
        Require(draft.RequestLine.Quantity == 4 && draft.SupplyLine.Quantity == 5 &&
            requested.Text == "4" && available.Text == "5",
            variant + " must roll back and refresh both editors.");

        group.BeginEdit();
        SetQuantities(5, 7);
        Require(group.ValidateWithoutUpdate(), variant + " must buffer a valid pending edit.");
        var replacement = new AllocationLine(requested: true, quantity: 1);
        draft.RequestLine = replacement;
        CheckSources(replacement);
        var replacementText = requested.Text;
        var committed = group.CommitEdit();
        HeadlessWindow.Pump();
        var afterReplacement = new ReplacementState(committed, replacementText,
            initialRequest.Quantity, replacement.Quantity, draft.SupplyLine.Quantity);
        Console.WriteLine($"{variant}, shared proposals={share}: {afterReplacement}");
        Require(afterReplacement is { Committed: true, EditorText: "1", OriginalRequest: 4, Replacement: 1, Available: 7 },
            variant + " must discard the old request's proposal and commit only the still-attached stock proposal.");

        group.BeginEdit();
        SetQuantities(6, 8);
        Require(group.CommitEdit() && initialRequest.Quantity == 4 &&
            replacement.Quantity == 6 && draft.SupplyLine.Quantity == 8,
            variant + " must commit subsequent edits to the replacement source.");
        group.BeginEdit();
        SetQuantities(7, 10);
        Require(group.ValidateWithoutUpdate() && requested.Text == "7" && available.Text == "10" &&
            replacement.Quantity == 6 && draft.SupplyLine.Quantity == 8,
            variant + " must buffer both proposals without updating their sources before replacing the editor.");
        var previousEditor = requested;
        var childIndex = owner.Children.IndexOf(previousEditor);
        BindingOperations.ClearBinding(previousEditor, TextBox.TextProperty);
        owner.Children.RemoveAt(childIndex);

        requested = new TextBox();
        BindingOperations.SetBinding(requested, TextBox.TextProperty, new Binding("RequestLine.Quantity")
        {
            Mode = BindingMode.TwoWay,
            UpdateSourceTrigger = UpdateSourceTrigger.Explicit,
            BindingGroupName = "nested allocation"
        });
        owner.Children.Insert(childIndex, requested);
        HeadlessWindow.Pump();
        var attached = requested.GetBindingExpression(TextBox.TextProperty);
        Require(attached is not null && group.BindingExpressions.Contains(attached) &&
            ReferenceEquals(attached.ResolvedSource, replacement) && attached.ResolvedSourcePropertyName == nameof(AllocationLine.Quantity) &&
            attached.ParentBinding.Path.PathParameters.Count == 0,
            variant + " must attach the new stock editor to the same nested leaf and group.");
        var attachedText = requested.Text;
        var expectedRequest = share ? 7 : 6;
        Require(attachedText == expectedRequest.ToString(CultureInfo.InvariantCulture) &&
            replacement.Quantity == 6 && draft.SupplyLine.Quantity == 8,
            variant + " must restore only the proposed editor text before writing either source.");
        var attachedCommit = group.CommitEdit();
        HeadlessWindow.Pump();
        var afterEditor = new EditorReplacementState(attachedCommit, attachedText, replacement.Quantity,
            draft.SupplyLine.Quantity, previousEditor.GetBindingExpression(TextBox.TextProperty) is null);
        Console.WriteLine($"{variant}, shared proposals={share}, editor replaced: {afterEditor}");
        Require(attachedCommit && attachedText == expectedRequest.ToString(CultureInfo.InvariantCulture) &&
            replacement.Quantity == expectedRequest && draft.SupplyLine.Quantity == 10 &&
            initialRequest.Quantity == 4 && afterEditor.OldEditorDetached,
            variant + " must preserve the proposal across editor replacement only when sharing is enabled.");
        return (afterReplacement, afterEditor);

        void CheckSources(AllocationLine expectedRequest)
        {
            HeadlessWindow.Pump();
            var requestBinding = requested.GetBindingExpression(TextBox.TextProperty);
            var supplyBinding = available.GetBindingExpression(TextBox.TextProperty);
            Require(requestBinding is not null && supplyBinding is not null &&
                ReferenceEquals(requestBinding.ResolvedSource, expectedRequest) &&
                ReferenceEquals(supplyBinding.ResolvedSource, draft.SupplyLine) &&
                requestBinding.ResolvedSourcePropertyName == nameof(AllocationLine.Quantity) &&
                supplyBinding.ResolvedSourcePropertyName == nameof(AllocationLine.Quantity) &&
                requestBinding.ParentBinding.Path.PathParameters.Count == (compiled ? 2 : 0) &&
                supplyBinding.ParentBinding.Path.PathParameters.Count == (compiled ? 2 : 0),
                variant + " must use two distinct leaf sources with the same property name.");
        }

        void SetQuantities(int request, int supply)
        {
            AppSmoke.SetText(requested, request.ToString(CultureInfo.InvariantCulture));
            AppSmoke.SetText(available, supply.ToString(CultureInfo.InvariantCulture));
            HeadlessWindow.Pump();
        }
    }

    private readonly record struct ReplacementState(bool Committed, string EditorText,
        int OriginalRequest, int Replacement, int Available);

    private readonly record struct EditorReplacementState(bool Committed, string EditorText,
        int Requested, int Available, bool OldEditorDetached);

    private static void Require(bool condition, string message)
    {
        if (!condition) throw new InvalidOperationException(message);
    }
}