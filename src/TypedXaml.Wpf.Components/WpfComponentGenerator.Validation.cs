using System.Text;
using Microsoft.CodeAnalysis;

namespace TypedXaml.Wpf.Components;

public sealed partial class WpfComponentGenerator
{
    private sealed class StateStorage(ISymbol source, ITypeSymbol type, string name)
    {
        public ISymbol Source { get; } = source;
        public ITypeSymbol Type { get; } = type;
        public string Name { get; } = name;
        public bool IsPartial => Source is IPropertySymbol;
    }

    private static bool ImplementsDataErrorInfo(INamedTypeSymbol owner) =>
        owner.AllInterfaces.Any(i => i.ToDisplayString() == "System.ComponentModel.INotifyDataErrorInfo");

    private static bool HasValidationRule(ISymbol symbol, INamedTypeSymbol? validationAttribute) =>
        validationAttribute is not null && symbol.GetAttributes().Any(a =>
            a.AttributeClass is { } type && Inherits(type, validationAttribute));

    // TypeDescriptor can add rules or change them in derived models. Only specialize
    // scalar members with a fixed property surface, using the effective attributes.
    private static bool CanSpecialize(StateStorage field) =>
        (!field.IsPartial || field.Source.ContainingType.IsSealed) &&
        field.Type.SpecialType is SpecialType.System_String or SpecialType.System_Boolean or
            SpecialType.System_Char or SpecialType.System_Byte or SpecialType.System_SByte or
            SpecialType.System_Int16 or SpecialType.System_UInt16 or SpecialType.System_Int32 or
            SpecialType.System_UInt32 or SpecialType.System_Int64 or SpecialType.System_UInt64 or
            SpecialType.System_Decimal or SpecialType.System_Single or SpecialType.System_Double;

    // One copy per compilation. Use the same metadata as DataAnnotations for
    // partial properties. Unknown rules always get the full framework path.
    private const string LocalValidationSource = Header + """
        namespace TypedXaml.Wpf
        {
            using global::System;
            using global::System.Collections.Generic;
            using global::System.ComponentModel;
            using global::System.ComponentModel.DataAnnotations;
            using global::System.Linq;

            internal static class __TxValidation
            {
                internal static ValidationAttribute[]? Local(Type owner, string name, ValidationAttribute[]? fieldRules)
                {
                    var attributes = TypeDescriptor.GetProperties(owner)[name]?.Attributes;
                    if (attributes is null || attributes.OfType<DisplayAttribute>().Any()) return null;
                    var rules = fieldRules ?? attributes.OfType<ValidationAttribute>().ToArray();
                    foreach (var rule in rules)
                    {
                        // Subclasses can read other state or mutate the context.
                        var type = rule.GetType();
                        if (type == typeof(RequiredAttribute) || type == typeof(EmailAddressAttribute) ||
                            type == typeof(StringLengthAttribute) || type == typeof(MinLengthAttribute) ||
                            type == typeof(MaxLengthAttribute) || type == typeof(RegularExpressionAttribute) ||
                            type == typeof(PhoneAttribute) || type == typeof(UrlAttribute) ||
                            type == typeof(CreditCardAttribute)) continue;
                        if (type == typeof(RangeAttribute) && ((RangeAttribute)rule).Minimum is int or double) continue;
                        return null;
                    }
                    return rules;
                }

                internal static void Check(object? value, ValidationContext context,
                    ValidationAttribute[] rules, List<ValidationResult> results)
                {
                    // A failed Required rule suppresses other messages in DataAnnotations.
                    foreach (var rule in rules)
                        if (rule is RequiredAttribute && rule.GetValidationResult(value, context) is { } required)
                        {
                            results.Add(required);
                            return;
                        }
                    foreach (var rule in rules)
                        if (rule is not RequiredAttribute && rule.GetValidationResult(value, context) is { } error)
                            results.Add(error);
                }
            }
        }
        """;

    private static void EmitValidationPlan(StringBuilder sb, string ownerType,
        List<(StateStorage Field, string PropertyName)> validated)
    {
        const string annotations = "global::System.ComponentModel.DataAnnotations.";
        // A model can construct a default instance in its own static initializer.
        // Keep the field metadata and the plan together, independent of that order.
        sb.AppendLine("    private static class __ValidationPlan");
        sb.AppendLine("    {");
        foreach (var (field, property) in validated)
        {
            sb.AppendLine($"        internal static readonly global::System.ComponentModel.DataErrorsChangedEventArgs Changed_{property} = new(nameof(@{property}));");
            if (!field.IsPartial)
                sb.AppendLine($$"""
                            internal static readonly {{annotations}}ValidationAttribute[] Field_{{property}} =
                                global::System.Linq.Enumerable.ToArray(global::System.Reflection.CustomAttributeExtensions.GetCustomAttributes<{{annotations}}ValidationAttribute>(
                                    typeof({{ownerType}}).GetField(nameof(@{{field.Name}}), global::System.Reflection.BindingFlags.Instance |
                                        global::System.Reflection.BindingFlags.DeclaredOnly | global::System.Reflection.BindingFlags.NonPublic | global::System.Reflection.BindingFlags.Public)!));
                    """);
            if (!CanSpecialize(field)) continue;
            var rules = field.IsPartial ? "null" : "Field_" + property;
            sb.AppendLine($"        internal static readonly {annotations}ValidationAttribute[]? Rules_{property} = global::TypedXaml.Wpf.__TxValidation.Local(typeof({ownerType}), nameof(@{property}), {rules});");
        }
        sb.AppendLine("    }");
        foreach (var (field, property) in validated)
            if (CanSpecialize(field))
                sb.AppendLine($"    private {annotations}ValidationContext? __context_{property};");
    }

    private static void EmitValidation(StringBuilder sb, string ownerType,
        List<(StateStorage Field, string PropertyName)> validated,
        Dictionary<string, ITypeSymbol> roots,
        Dictionary<string, List<string>> dependents,
        Dictionary<string, List<CommandInfo>> dependentCommands)
    {
        const string annotations = "global::System.ComponentModel.DataAnnotations.";
        EmitValidationPlan(sb, ownerType, validated);

        sb.AppendLine("""
                private global::System.Collections.Generic.Dictionary<string, string[]>? __stateErrors;
                private global::System.Collections.Generic.List<global::System.ComponentModel.DataAnnotations.ValidationResult>? __validationBuffer;
                public event global::System.EventHandler<global::System.ComponentModel.DataErrorsChangedEventArgs>? ErrorsChanged;

                public bool HasErrors
                {
                    get
                    {
                        __EnsureValidation();
                        return __stateErrors!.Count != 0;
                    }
                }

                public global::System.Collections.IEnumerable GetErrors(string? propertyName)
                {
                    __EnsureValidation();
                    return propertyName is not null && __stateErrors!.TryGetValue(propertyName, out var messages)
                        ? messages : global::System.Array.Empty<string>();
                }

                private void __EnsureValidation()
                {
                    if (__stateErrors is null) __ValidateState(null, false);
                }

                public void ValidateAllProperties() => __ValidateState(null, true);

                private void __ValidateState(string? changed, bool notify)
                {
                    bool created = __stateErrors is null;
                    var errors = __stateErrors ??= new global::System.Collections.Generic.Dictionary<string, string[]>();
                    bool hadErrors = errors.Count != 0;
                    // A custom validator can reenter. Only reuse a buffer between passes.
                    var results = __validationBuffer ?? new global::System.Collections.Generic.List<global::System.ComponentModel.DataAnnotations.ValidationResult>();
                    __validationBuffer = null;
                    bool Store(string name)
                    {
                        if (results.Count == 0) return errors.Remove(name);
                        if (errors.TryGetValue(name, out var current) && current.Length == results.Count)
                        {
                            int i = 0;
                            while (i < current.Length && current[i] == (results[i].ErrorMessage ?? "Invalid value.")) i++;
                            if (i == current.Length)
                            {
                                results.Clear();
                                return false;
                            }
                        }
                        var messages = new string[results.Count];
                        for (int i = 0; i < messages.Length; i++)
                            messages[i] = results[i].ErrorMessage ?? "Invalid value.";
                        results.Clear();
                        errors[name] = messages;
                        return true;
                    }
                    try
                    {
            """);
        foreach (var (field, property) in validated)
        {
            var name = "nameof(@" + property + ")";
            var context = "new " + annotations + "ValidationContext(this) { MemberName = " + name + " }";
            var validate = field.IsPartial
                ? $"TryValidateProperty(this.@{field.Name}, {context}, results)"
                : $"TryValidateValue(this.@{field.Name}, {context}, results, __ValidationPlan.Field_{property})";
            if (!CanSpecialize(field))
            {
                sb.AppendLine($"            {annotations}Validator.{validate};");
                sb.AppendLine($"            bool changed_{property} = Store({name});");
                continue;
            }
            sb.AppendLine($$"""
                            bool changed_{{property}} = false;
                            if (__ValidationPlan.Rules_{{property}} is not { } rules_{{property}})
                            {
                                {{annotations}}Validator.{{validate}};
                                changed_{{property}} = Store({{name}});
                            }
                            else if (changed is null || changed == {{name}})
                            {
                                global::TypedXaml.Wpf.__TxValidation.Check(this.@{{field.Name}}, __context_{{property}} ??= {{context}}, rules_{{property}}, results);
                                changed_{{property}} = Store({{name}});
                            }
                """);
        }
        // Publish only after all cross-field rules have run. Local flags avoid
        // allocating a list of changed properties for each keystroke.
        sb.AppendLine("            __validationBuffer = results;");
        sb.AppendLine("            if (!notify) return;");
        foreach (var (_, property) in validated)
            sb.AppendLine($"            if (changed_{property}) ErrorsChanged?.Invoke(this, __ValidationPlan.Changed_{property});");
        sb.AppendLine("""
                        if (hadErrors == (errors.Count != 0)) return;
                        OnPropertyChanged(nameof(HasErrors));
            """);

        // The setter itself already raises notifications for its own dependents.
        foreach (var dep in dependents["HasErrors"])
            NotifyOnce(dependents.Where(pair => pair.Value.Contains(dep)).Select(pair => pair.Key),
                $"OnPropertyChanged(nameof(@{dep}));");
        foreach (var cmd in dependentCommands["HasErrors"])
            NotifyOnce(dependentCommands.Where(pair => pair.Value.Contains(cmd)).Select(pair => pair.Key),
                $"__cmd_{cmd.PropertyName}?.RaiseCanExecuteChanged();");
        sb.AppendLine("        }");
        sb.AppendLine("        catch { if (created) __stateErrors = null; throw; }");
        sb.AppendLine("    }");

        void NotifyOnce(IEnumerable<string> members, string call)
        {
            var exclusions = string.Join(" && ", members.Where(name => name != "HasErrors" && roots.ContainsKey(name)).Select(name => $"changed != nameof(@{name})"));
            sb.Append("        ");
            if (exclusions.Length != 0) sb.Append("if (").Append(exclusions).Append(") ");
            sb.AppendLine(call);
        }
    }
}
