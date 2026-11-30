using System.Windows;
using System.Windows.Controls;
using System.Windows.Data;

namespace EquipmentCheckout.Verification;

internal static class TransferSmoke
{
    internal static void Exercise(UserControl view, ProbeModel model)
    {
        var editor = AppSmoke.Named<TextBox>(view, "TransferEditor");
        var preview = AppSmoke.Named<TextBlock>(view, "TransferPreview");
        var outgoing = new List<(DependencyObject Target, DependencyProperty Property)>();
        var incoming = new List<(DependencyObject Target, DependencyProperty Property)>();

        Binding.AddSourceUpdatedHandler(view, (_, change) => outgoing.Add((change.TargetObject, change.Property)));
        Binding.AddTargetUpdatedHandler(view, (_, change) => incoming.Add((change.TargetObject, change.Property)));

        model.Leaf!.Query = "updated by the model";
        HeadlessWindow.Pump();
        Require(editor.Text == "updated by the model" && preview.Text == editor.Text,
            "Both target controls receive the model value.");
        Require(incoming.Count == 2 && incoming.Contains((editor, TextBox.TextProperty)) &&
            incoming.Contains((preview, TextBlock.TextProperty)) && outgoing.Count == 0,
            "Two native TargetUpdated events bubble to the view with their correct DP.");

        incoming.Clear();
        AppSmoke.SetText(editor, "updated by the editor");
        Require(model.Leaf.Query == "updated by the editor" && preview.Text == model.Leaf.Query,
            "Editing the TwoWay control updates the model and the preview.");
        Require(outgoing.SequenceEqual([(editor, TextBox.TextProperty)]) &&
            incoming.Contains((preview, TextBlock.TextProperty)),
            "The actual WPF events identify the edited and refreshed targets.");

        preview.SetCurrentValue(TextBlock.TextProperty, "local preview");
        HeadlessWindow.Pump();
        Require(model.Leaf.Query == "updated by the editor" && outgoing.Count == 1,
            "Editing a OneWay target cannot produce a SourceUpdated event.");

        var submitted = model.Leaf;
        var replacement = new ProbeLeaf { Query = "new draft" };
        Binding.AddSourceUpdatedHandler(view, (_, change) =>
        {
            if (ReferenceEquals(change.TargetObject, editor))
                model.Leaf = replacement;
        });
        AppSmoke.SetText(editor, "submitted draft");
        Require(submitted.Query == "submitted draft" && replacement.Query == "new draft" &&
            editor.Text == "new draft" && preview.Text == "new draft" && outgoing.Count == 2,
            "A source event may replace the draft without leaking the write or raising a duplicate event.");
    }

    private static void Require(bool accepted, string message)
    {
        if (!accepted)
            throw new InvalidOperationException(message);
    }
}
