using System;
using System.Collections.Generic;

namespace TypedXaml.Wpf.Core.Emission;

// Shared by the Debug emitter and the CLI. Only fixed descriptions enter
// control reports, including those supplied by an optional Controls package.
internal static class WpfControlExplanationCauses
{
    internal static readonly IReadOnlyDictionary<string, string> Details = new Dictionary<string, string>(StringComparer.Ordinal)
    {
        ["ancestor-disabled"] = "A parent element is disabled.",
        ["disabled-value"] = "The control's IsEnabled value is false.",
        ["coerced"] = "WPF coerced the requested property.",
        ["animated"] = "An animation affects the requested property.",
        ["validation-error"] = "WPF reports a validation error on this element.",
        ["command-present"] = "A command is attached to this control.",
        ["command-unknown"] = "The application's command conditions are unavailable.",
        ["method-running"] = "The async method command is running.",
        ["method-unchecked"] = "The method command has no current guard result.",
        ["method-accepted"] = "The last method command check passed.",
        ["method-rejected"] = "The last method command check returned false for When.",
        ["method-failed"] = "The last method command check could not evaluate When.",
        ["form-submit"] = "The command submits the form.",
        ["form-discard"] = "The command discards the form draft.",
        ["form-no-edit"] = "The form has no draft to save.",
        ["form-saving"] = "The form is saving.",
        ["form-validating"] = "The form is validating.",
        ["form-switching"] = "The form is switching drafts.",
        ["form-no-save"] = "The form has no SaveCommand or SaveHandler.",
        ["form-save-command-rejected"] = "The last SubmitCommand check observed SaveCommand.CanExecute(null) returning false.",
        ["form-clean"] = "The form has no changes to discard.",
        ["form-errors"] = "The form reports validation errors. They do not by themselves disable SubmitCommand.",
        ["guarded-command"] = "The command requires permission to leave the form.",
        ["guard-busy"] = "The guarded command is running or checking its conditions.",
        ["guard-pending"] = "The guarded command is waiting for a binding update.",
        ["guard-no-form"] = "The guarded command has no form.",
        ["guard-unavailable"] = "The form cannot begin leaving its current draft.",
        ["guard-no-command"] = "The guarded command has no application command.",
        ["guard-recursive"] = "A guarded command cannot wrap another guarded command."
    };
}
