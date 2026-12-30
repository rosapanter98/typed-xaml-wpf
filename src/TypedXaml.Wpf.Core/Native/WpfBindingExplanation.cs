using System.Collections.Immutable;
using Microsoft.CodeAnalysis.Text;
using TypedXaml.Wpf.Core.Binding;
using TypedXaml.Wpf.Core.Emission;
using XamlToCSharpGenerator.Core.Models;
using static TypedXaml.Wpf.Core.Native.WpfNativeDirectBindingPlanner;

namespace TypedXaml.Wpf.Core.Native;

/// <summary>One TX0241 decision. The span covers the authored attribute value, excluding its quotes.</summary>
internal sealed record WpfBindingExplanation(TextSpan Span, LinePositionSpan Location, string Engine,
    string ReasonCode, string Message, string? Suggestion)
{
    internal static ImmutableArray<WpfBindingExplanation> Describe(WpfNativeDirectBindingPlanner planner,
        IEnumerable<ResolvedPropertyAssignment> bindings, string text, WpfNativeControlFlow? flow,
        WpfNativeDirectDataTriggers? directDataTriggers = null, WpfNativeMarkupRewriter? nativeMarkup = null)
    {
        var source = SourceText.From(text);
        var result = ImmutableArray.CreateBuilder<WpfBindingExplanation>();
        foreach (var entry in planner.RootEntries.Concat(planner.TemplateGroups.SelectMany(group => group.Entries)))
        {
            var (line, column) = WpfBindingMigrationEdits.Position(entry.Attribute);
            Add(line, column, entry.TargetPropertyName, "Direct", DirectReason(entry));
        }
        HashSet<(int Line, int Column)>? claimedTriggerBindings = null;
        if (directDataTriggers is { HasEntries: true })
        {
            claimedTriggerBindings = new HashSet<(int Line, int Column)>();
            foreach (var (bindingAttribute, property, targetProperties) in directDataTriggers.DirectTriggers)
            {
                var pos = WpfBindingMigrationEdits.Position(bindingAttribute);
                claimedTriggerBindings.Add(pos);
                var targets = string.Join(", ", targetProperties);
                var description = $"Generated C# checks {property.Name}. A WPF property trigger applies {targets}.";
                if (WpfRefreshDetails.ForProperty(property) is { } refresh)
                    description += " " + refresh;
                Add(pos.Line, pos.Column, "DataTrigger", "Direct", new("direct-data-trigger", description));
            }
        }
        foreach (var binding in bindings)
        {
            if (claimedTriggerBindings is not null && claimedTriggerBindings.Contains((binding.Line, binding.Column)))
                continue;
            if (nativeMarkup is not null && nativeMarkup.TryGetDirectColumn(binding.Line, binding.Column, out var colProperty, out var colFormat))
            {
                var formatNote = colFormat is not null ? $" (format '{colFormat}')" : "";
                Add(binding.Line, binding.Column, "DataGrid column", "Direct", new("direct-column",
                    $"Generated C# reads {colProperty}{formatNote} directly into cells without BindingExpression."));
            }
            else if (binding.PropertyName == "Tag" && flow?.AwaitTaskLocation(binding.Line, binding.Column) is { } task)
                Add(task.Line, task.Column, "Task", "WPF", new("await-status", "WPF tracks the task status to select the active template."));
            else
                Add(binding.Line, binding.Column, binding.PropertyName, "WPF", planner.FallbackReason(binding.Line, binding.Column));
        }

        return result.OrderBy(item => item.Span.Start).ToImmutableArray();

        void Add(int line, int column, string property, string engine, Reason reason)
        {
            if (line < 1 || line > source.Lines.Count) return;
            var offset = source.Lines[line - 1].Start + Math.Max(0, column - 1);
            // Synthesized targets may have only the originating element location.
            var span = WpfBindingMigrationEdits.TryGetValueSpan(text, offset, out var start, out var end)
                ? TextSpan.FromBounds(start, end) : new TextSpan(offset, 0);
            var message = $"[{reason.Code}] {engine} {property} binding. {reason.Description}";
            if (reason.Suggestion is not null) message += " " + reason.Suggestion;
            result.Add(new(span, source.Lines.GetLinePositionSpan(span), engine, reason.Code, message, reason.Suggestion));
        }
    }

    private static Reason DirectReason(DirectEntry entry)
    {
        if (entry.NamedSource is { } name)
            return new("direct-element-name", $"Text changes on {name} refresh the target in the same namescope.");
        var language = WpfNativeDirectBindingEmitter.FollowsLanguage(entry)
            ? " Changes to the target's Language refresh the formatted value." : "";
        if (entry.IsExpression)
        {
            var inputs = entry.ExpressionObservedProperties;
            var expression = inputs.IsDefaultOrEmpty
                ? "Generated C# evaluates the expression without property subscriptions."
                : entry.Branches is not null
                ? $"Generated C# observes {string.Join(", ", inputs)}. Changes used only in inactive branches can skip evaluation. Shared inputs stay live while any use is active."
                : $"Generated C# reevaluates the expression on changes to {string.Join(", ", inputs)}.";
            if (entry.PreservesInputs)
                expression += " All inputs stay live because a calculated property may rely on another input's notification.";
            if (entry.IsConditionalGuard)
                expression += " WPF applies the conditional template.";
            return new("direct-expression", expression + language);
        }
        var path = string.Join(".", entry.Steps.Select(step => step.PropertyName));
        var visibility = entry.BoolToVisibility ? " True maps to Visible and false to Collapsed." : "";
        if (entry.OneTime)
            return new("direct-one-time", $"Generated C# reads {path} without watching property changes." + visibility);

        var (code, description) = entry.TwoWay != TwoWayKind.None
            ? ("direct-two-way", entry.DebounceMilliseconds > 0
                ? $"Generated C# reads {path} and writes edits back on {string.Join(" or ", ChangeEvents(entry.TwoWay))} ({entry.DebounceMilliseconds}ms debounce)."
                : $"Generated C# reads {path} and writes edits back on {string.Join(" or ", ChangeEvents(entry.TwoWay))}.")
            : ("direct-one-way", $"Generated C# reads {path} and assigns the target directly." + visibility + language);
        if (WpfRefreshDetails.ForProperty(entry.Steps[entry.Steps.Length - 1].Property) is { } refresh)
            description += " " + refresh;
        return new(code, description);
    }
}
