using System;
using System.Linq;
using Microsoft.CodeAnalysis.CSharp;

namespace TypedXaml.Wpf.Core.Emission;

internal static class WpfControlExplanationEmitter
{
    internal static string Emit()
    {
        var details = string.Join(Environment.NewLine, WpfControlExplanationCauses.Details.Select(pair =>
            "                        " + SymbolDisplay.FormatLiteral(pair.Key, true) + " => " +
            SymbolDisplay.FormatLiteral(pair.Value, true) + ","));
        return $$"""
                private static void AppendControlExplanation(global::System.Text.Json.Utf8JsonWriter writer,
                    global::System.Windows.FrameworkElement target, global::System.Windows.DependencyProperty property, bool connected)
                {
                    var source = global::System.Windows.DependencyPropertyHelper.GetValueSource(target, property);
                    var nameSource = global::System.Windows.DependencyPropertyHelper.GetValueSource(target,
                        global::System.Windows.FrameworkElement.NameProperty);
                    var hasError = global::System.Windows.Controls.Validation.GetHasError(target);
                    var enabled = target.IsEnabled;
                    var controlType = target.GetType();
                    if (controlType.Namespace == "TypedXaml.Wpf.Generated" &&
                        controlType.Name.StartsWith("__WXSG_Generic_", global::System.StringComparison.Ordinal) &&
                        controlType.BaseType is { IsGenericType: true } authoredType)
                        controlType = authoredType;
                    var controlName = controlType.Name;
                    var arity = controlName.IndexOf('`');
                    writer.WriteString("control", Identifier(arity < 0 ? controlName : controlName.Substring(0, arity), "FrameworkElement"));
                    writer.WriteString("name", nameSource.IsExpression ? "" : Identifier(target.Name, ""));
                    writer.WriteString("property", Identifier(property.Name, "Property"));
                    writer.WriteString("valueSource", source.BaseValueSource.ToString());
                    writer.WriteBoolean("expression", source.IsExpression);
                    writer.WriteBoolean("coerced", source.IsCoerced);
                    writer.WriteBoolean("animated", source.IsAnimated);
                    writer.WriteBoolean("enabled", enabled);
                    writer.WriteBoolean("visible", target.IsVisible);
                    writer.WriteBoolean("hasError", hasError);
                    writer.WriteStartArray("causes");
                    if (source.IsCoerced) Cause("coerced");
                    if (source.IsAnimated) Cause("animated");
                    if (hasError) Cause("validation-error");
                    if (!enabled)
                    {
                        var enabledSource = global::System.Windows.DependencyPropertyHelper.GetValueSource(target,
                            global::System.Windows.UIElement.IsEnabledProperty);
                        if (!enabledSource.IsCoerced) Cause("disabled-value");
                        if (DisabledParent(target)) Cause("ancestor-disabled");
                    }
                    // Read framework dependency properties only. An application's
                    // ICommandSource getters and CanExecute can run arbitrary code.
                    var command = target is global::System.Windows.Controls.Primitives.ButtonBase
                        ? target.GetValue(global::System.Windows.Controls.Primitives.ButtonBase.CommandProperty)
                        : target is global::System.Windows.Controls.MenuItem
                            ? target.GetValue(global::System.Windows.Controls.MenuItem.CommandProperty) : null;
                    if (command is global::System.Windows.Input.ICommand)
                    {
                        Cause("command-present");
                        // A recycled control may still hold the previous row's command.
                        if (connected && CommandObservations(command) is { Length: > 0 } observations)
                            foreach (var code in observations) Cause(code);
                        else Cause("command-unknown");
                    }
                    writer.WriteEndArray();

                    void Cause(string code)
                    {
                        var detail = code switch
                        {
            {{details}}
                            _ => null
                        };
                        if (detail is null) return;
                        writer.WriteStartObject();
                        writer.WriteString("code", code);
                        writer.WriteString("detail", detail);
                        writer.WriteEndObject();
                    }

                    static string Identifier(string? value, string fallback)
                    {
                        if (value is not { Length: > 0 and <= 128 }) return fallback;
                        for (int i = 0; i < value.Length; i++)
                        {
                            var c = value[i];
                            if (c == '_' || char.IsLetter(c)) continue;
                            if (i == 0 || !char.IsDigit(c) && char.GetUnicodeCategory(c) is not
                                (global::System.Globalization.UnicodeCategory.NonSpacingMark or
                                 global::System.Globalization.UnicodeCategory.SpacingCombiningMark)) return fallback;
                        }
                        return value;
                    }

                    static bool DisabledParent(global::System.Windows.FrameworkElement control)
                    {
                        if (control.Parent is global::System.Windows.UIElement parent && !parent.IsEnabled) return true;
                        var current = global::System.Windows.Media.VisualTreeHelper.GetParent(control);
                        while (current is global::System.Windows.Media.Visual)
                        {
                            if (current is global::System.Windows.UIElement ancestor) return !ancestor.IsEnabled;
                            current = global::System.Windows.Media.VisualTreeHelper.GetParent(current);
                        }
                        return false;
                    }

                    static string[]? CommandObservations(object command)
                    {
                        if (Instances.Methods.TryGetValue(command, out var method))
                            return new[] { method.Running ? "method-running" : method.Result ?? "method-unchecked" };
                        // An optional, versioned Controls hook. No dependency on
                        // Controls and no reflection over arbitrary command objects.
                        var type = command.GetType();
                        if (type.FullName is not ("TypedXaml.Wpf.Controls.Form+FormCommand" or "TypedXaml.Wpf.Controls.GuardedCommand") ||
                            type.Assembly.GetName().Name != "TypedXaml.Wpf.Controls") return null;
                        const global::System.Reflection.BindingFlags flags = global::System.Reflection.BindingFlags.Instance |
                            global::System.Reflection.BindingFlags.NonPublic | global::System.Reflection.BindingFlags.DeclaredOnly;
                        var inspect = type.GetMethod("GetControlObservationsV1", flags, null, global::System.Type.EmptyTypes, null);
                        if (inspect?.ReturnType != typeof(string[])) return null;
                        try { return inspect.Invoke(command, null) as string[]; }
                        catch (global::System.Reflection.TargetInvocationException) { return null; }
                        catch (global::System.MemberAccessException) { return null; }
                    }
                }
            """;
    }
}
