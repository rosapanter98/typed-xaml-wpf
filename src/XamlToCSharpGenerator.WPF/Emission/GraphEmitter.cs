using System;
using System.Collections.Generic;
using System.Collections.Immutable;
using System.Globalization;
using System.Reflection;
using System.Text;
using XamlToCSharpGenerator.Core.Models;
using XamlToCSharpGenerator.Core.Parsing;
using XamlToCSharpGenerator.WPF.Models;
using XamlToCSharpGenerator.WPF.Binding;

namespace XamlToCSharpGenerator.WPF.Emission;

internal sealed class GraphEmitter
{
    private const string WpfFrameworkId = "WPF";
    private readonly Dictionary<string, string> _namedFieldTypes;
    private readonly HashSet<string> _registeredNames = new(StringComparer.Ordinal);
    private readonly List<string> _deferredEventSubscriptions = new();
    private int _localCounter;
    private readonly List<string> _resourceAncestors = new();
    private readonly List<(string Receiver, string Property, string PropertyType, string Field)> _contentPropertyMetadata = new();
    private readonly List<(string Lookup, string Method, string TargetType, string ValueType, string Field)> _staticSetterMetadata = new();

    public GraphEmitter(ResolvedViewModel viewModel, StringBuilder builder, string memberIndent)
    {
        ViewModel = viewModel;
        Builder = builder;
        MemberIndent = memberIndent;
        _namedFieldTypes = new Dictionary<string, string>(StringComparer.Ordinal);
        foreach (var namedElement in viewModel.NamedElements)
        {
            if (!_namedFieldTypes.ContainsKey(namedElement.Name))
            {
                _namedFieldTypes[namedElement.Name] = namedElement.TypeName;
            }
        }
    }

    public ResolvedViewModel ViewModel { get; }

    public StringBuilder Builder { get; }

    public bool HasExpressionBindings { get; private set; }

    public bool HasTypedPropertyBindings { get; private set; }

    private void RegisterPreservedBinding(ResolvedPropertyAssignment assignment)
    {
        HasTypedPropertyBindings = true;
        if (assignment.FrameworkPayload is not { FrameworkId: "WPF", BindingKind: WpfCompiledBinding.BindingKind })
            HasExpressionBindings = true;
    }

    public string MemberIndent { get; }

    public void EmitNodeInitialization(
        ResolvedObjectNode node,
        string instanceVariable,
        string? ambientStyleTargetTypeExpression,
        bool suppressNamedFieldRegistration = false)
    {
        var nextAmbientStyleTargetTypeExpression = ambientStyleTargetTypeExpression;
        var nodeTypeNoGlobal = node.TypeName.Replace("global::", string.Empty).Trim();
        var nodeSimpleName = nodeTypeNoGlobal.Contains('.') ? nodeTypeNoGlobal.Substring(nodeTypeNoGlobal.LastIndexOf('.') + 1) : nodeTypeNoGlobal;
        if (string.Equals(nodeSimpleName, "Style", StringComparison.Ordinal) ||
            string.Equals(nodeTypeNoGlobal, "System.Windows.Style", StringComparison.Ordinal))
        {
            nextAmbientStyleTargetTypeExpression = instanceVariable + ".TargetType";
        }

        var nextSuppressNamedFieldRegistration = suppressNamedFieldRegistration || CreatesNestedNameScope(node);

        _resourceAncestors.Add(instanceVariable);
        try
        {
            EmitNamedFieldAssignment(node, instanceVariable, suppressNamedFieldRegistration);
            EmitPropertyAssignments(node, instanceVariable, nextAmbientStyleTargetTypeExpression);
            EmitPropertyElementAssignments(node, nextAmbientStyleTargetTypeExpression, instanceVariable, nextSuppressNamedFieldRegistration);
            EmitEventSubscriptions(node, instanceVariable);
            EmitChildNodes(node, instanceVariable, nextAmbientStyleTargetTypeExpression, nextSuppressNamedFieldRegistration);
        }
        finally { _resourceAncestors.RemoveAt(_resourceAncestors.Count - 1); }
    }

    private void EmitNamedFieldAssignment(ResolvedObjectNode node, string instanceVariable, bool suppressNamedFieldRegistration)
    {
        if (suppressNamedFieldRegistration ||
            string.IsNullOrWhiteSpace(node.Name))
        {
            return;
        }

        if (_namedFieldTypes.TryGetValue(node.Name, out var fieldType))
        {
            Builder.AppendLine(MemberIndent + "    this." + CodeGenUtilities.EscapeIdentifier(node.Name) + " = (" + CodeGenUtilities.QualifyType(fieldType) + ")" + instanceVariable + ";");
        }

        if (_registeredNames.Add(node.Name))
        {
            Builder.AppendLine(MemberIndent + "    this.RegisterName(" + CodeGenUtilities.EscapeStringLiteral(node.Name) + ", " + instanceVariable + ");");
        }
    }

    private void EmitPropertyAssignments(
        ResolvedObjectNode node,
        string instanceVariable,
        string? ambientStyleTargetTypeExpression,
        ImmutableArray<ResolvedPropertyAssignment> assignments = default, string? clrMemberReceiver = null)
    {
        foreach (var assignment in assignments.IsDefault ? node.PropertyAssignments : assignments)
        {
            var memberReceiver = PropertyAssignmentReceiver(assignment, instanceVariable, clrMemberReceiver);
            var valueTypeName = PropertyAssignmentValueType(assignment);
            var boundInstanceProperty = BoundInstanceDependencyProperty(assignment);
            var fieldAssignmentProperty = assignment.FrameworkPayload is { UsePropertyFieldForAssignment: true } fieldPayload
                ? BuildBoundDependencyPropertyExpression(fieldPayload) : null;
            // StartupUri is handled by an OnStartup override (see ResolveStartupWindowType /
            // EmitOnStartup).  Setting it here would cause Application.DoStartup() to try to
            // load a BAML resource that doesn't exist in Phase 3.
            if (string.Equals(assignment.PropertyName, "StartupUri", StringComparison.Ordinal))
                continue;

            if (assignment.ValueKind == ResolvedValueKind.ProvidedValue)
            {
                if (boundInstanceProperty is not null)
                {
                    Builder.AppendLine(MemberIndent + "    ((global::System.Windows.DependencyObject)" + instanceVariable +
                        ").SetValue(" + boundInstanceProperty + ", " + assignment.ValueExpression + ");");
                    continue;
                }
                var targetType = CodeGenUtilities.QualifyType(valueTypeName ?? "object");
                var providedValue = "(" + targetType + ")(object)(" + assignment.ValueExpression + ")";
                if (fieldAssignmentProperty is not null)
                {
                    Builder.AppendLine(MemberIndent + "    ((global::System.Windows.DependencyObject)" + instanceVariable +
                        ").SetValue(" + fieldAssignmentProperty + ", " + providedValue + ");");
                    continue;
                }
                var providedOwner = assignment.GetFrameworkPropertyOwnerTypeName(WpfFrameworkId);
                if (!string.IsNullOrWhiteSpace(providedOwner))
                    Builder.AppendLine(MemberIndent + "    " + CodeGenUtilities.QualifyType(providedOwner) +
                        ".Set" + assignment.PropertyName + "(" + instanceVariable + ", " + providedValue + ");");
                else
                    Builder.AppendLine(MemberIndent + "    " + memberReceiver + "." + assignment.PropertyName +
                        " = " + providedValue + ";");
                continue;
            }

            // {Binding ...} â€” emit a SetBinding call instead of a direct property assignment.
            if (assignment.ValueKind == ResolvedValueKind.Binding)
            {
                EmitSetBinding(node.TypeName, assignment, instanceVariable, memberReceiver);
                continue;
            }

            // {TemplateBinding ...} â€” emit a SetBinding call with RelativeSource.TemplatedParent.
            if (assignment.ValueKind == ResolvedValueKind.TemplateBinding)
            {
                EmitSetTemplateBinding(node.TypeName, assignment, instanceVariable);
                continue;
            }

            // {DynamicResource key} â€” emit SetResourceReference for the root object (always a
            // FrameworkElement/FrameworkContentElement), or a static TryFindResource lookup for
            // non-root objects like GradientStop that may not have SetResourceReference.
            if (assignment.ValueKind != ResolvedValueKind.LiteralText &&
                CodeGenUtilities.TryUnquote(assignment.ValueExpression, out var dynResLiteral) &&
                dynResLiteral.StartsWith("{DynamicResource ", StringComparison.Ordinal) &&
                dynResLiteral.EndsWith("}", StringComparison.Ordinal))
            {
                const string dynResOpen = "{DynamicResource ";
                var dynResKey = dynResLiteral.Substring(dynResOpen.Length, dynResLiteral.Length - dynResOpen.Length - 1).Trim();
                var dynResKeyExpression = CodeGenUtilities.BuildResourceKeyExpression(dynResKey);
                if (boundInstanceProperty is not null)
                {
                    EmitBoundDynamicResource(instanceVariable, boundInstanceProperty, dynResKeyExpression);
                    continue;
                }

                var dynResFrameworkOwner = assignment.GetFrameworkPropertyOwnerTypeName(WpfFrameworkId);
                var dynResDpOwner = !string.IsNullOrWhiteSpace(dynResFrameworkOwner)
                    ? CodeGenUtilities.QualifyType(dynResFrameworkOwner) + "."
                    : string.Empty;
                var dynResDpExpr = dynResDpOwner + assignment.PropertyName + "Property";
                var dynResPropNameLiteral = "\"" + assignment.PropertyName.Replace("\\", "\\\\").Replace("\"", "\\\"") + "\"";
                var dynResOwnerTypeLiteral = string.IsNullOrWhiteSpace(dynResFrameworkOwner)
                    ? "null"
                    : "\"" + dynResFrameworkOwner.Replace("global::", string.Empty).Replace("\\", "\\\\").Replace("\"", "\\\"") + "\"";

                if (string.Equals(instanceVariable, "this", StringComparison.Ordinal))
                {
                    // Root object is always a FrameworkElement/FrameworkContentElement â€” use SetResourceReference.
                    Builder.AppendLine(
                        MemberIndent + "    " +
                        "this.SetResourceReference(" + dynResDpExpr + ", " + dynResKeyExpression + ");");
                }
                else if (!string.IsNullOrWhiteSpace(dynResFrameworkOwner))
                {
                    // Attached property on non-root: keep it dynamic when possible, fallback to static value.
                    var dynResTypeName = CodeGenUtilities.QualifyType(valueTypeName ?? "object");
                    Builder.AppendLine(
                        MemberIndent + "    " +
                        "if (!__WXSG_TrySetDynamicResourceReference(" + instanceVariable + ", " + dynResPropNameLiteral + ", " + dynResOwnerTypeLiteral + ", " + dynResKeyExpression + ")) " +
                        "{ var __dynResVal = __WXSG_FindResourceInScope(" + instanceVariable + ", " + dynResKeyExpression + "); " +
                        "if (__dynResVal is " + dynResTypeName + " __dynResCast) " +
                        CodeGenUtilities.QualifyType(dynResFrameworkOwner) + ".Set" + assignment.PropertyName + "(" + instanceVariable + ", __dynResCast); }");
                }
                else if (!string.IsNullOrWhiteSpace(valueTypeName))
                {
                    // Non-root object (e.g. control descendants): keep dynamic when possible, otherwise snapshot.
                    var dynResTypeName = CodeGenUtilities.QualifyType(valueTypeName);
                    Builder.AppendLine(
                        MemberIndent + "    " +
                        "if (!__WXSG_TrySetDynamicResourceReference(" + instanceVariable + ", " + dynResPropNameLiteral + ", null, " + dynResKeyExpression + ")) " +
                        "{ var __dynResVal = __WXSG_FindResourceInScope(" + instanceVariable + ", " + dynResKeyExpression + "); " +
                        "if (__dynResVal is " + dynResTypeName + " __dynResCast) " +
                        memberReceiver + "." + assignment.PropertyName + " = __dynResCast; }");
                }
                continue;
            }

            // EventSetter.Event: resolve the routed event by name from the style's target type hierarchy
            var isEventSetter = node.TypeName.Replace("global::", string.Empty).Equals("System.Windows.EventSetter", StringComparison.Ordinal)
                || node.TypeName.Equals("EventSetter", StringComparison.Ordinal);
            if (isEventSetter &&
                string.Equals(assignment.PropertyName, "Event", StringComparison.Ordinal) &&
                CodeGenUtilities.TryUnquote(assignment.ValueExpression, out var eventNameLiteral))
            {
                var targetTypeExpr = ambientStyleTargetTypeExpression ?? "typeof(global::System.Windows.FrameworkElement)";
                var eventName = eventNameLiteral.Trim();

                // If the target type expression is a compile-time typeof(T) expression, prefer
                // emitting a direct static field access (e.g. T.LoadedEvent) to avoid runtime
                // assembly scanning via __WXSG_ResolveRoutedEvent.
                if (targetTypeExpr.StartsWith("typeof(", StringComparison.Ordinal))
                {
                    var innerType = targetTypeExpr.Substring("typeof(".Length, targetTypeExpr.Length - "typeof(".Length - 1);
                    Builder.AppendLine(
                        MemberIndent + "    " +
                        memberReceiver + ".Event = " + innerType + "." + eventName + "Event;");
                }
                else
                {
                    Builder.AppendLine(
                        MemberIndent + "    " +
                        memberReceiver + ".Event = __WXSG_ResolveRoutedEvent(" + targetTypeExpr + ", " +
                        CodeGenUtilities.EscapeStringLiteral(eventName) + ");");
                }
                continue;
            }

            // EventSetter.Handler: create a delegate bound to this instance using the event's HandlerType
            if (isEventSetter &&
                string.Equals(assignment.PropertyName, "Handler", StringComparison.Ordinal) &&
                CodeGenUtilities.TryUnquote(assignment.ValueExpression, out var handlerNameLiteral))
            {
                var handlerName = handlerNameLiteral.Trim();
                var handlerFlags = "global::System.Reflection.BindingFlags.Instance | global::System.Reflection.BindingFlags.Public | global::System.Reflection.BindingFlags.NonPublic | global::System.Reflection.BindingFlags.DeclaredOnly";
                var miVar = "__mi_" + _localCounter++.ToString(CultureInfo.InvariantCulture);

                // Resolve the method on the current type but restrict to declared-only members to
                // avoid accidentally binding inherited methods with the same name.  Only create
                // the delegate if the method is found.
                Builder.AppendLine(MemberIndent + "    var " + miVar + " = this.GetType().GetMethod(" + CodeGenUtilities.EscapeStringLiteral(handlerName) + ", " + handlerFlags + ");");
                Builder.AppendLine(MemberIndent + "    if (" + miVar + " is not null)");
                Builder.AppendLine(MemberIndent + "    {");
                Builder.AppendLine(MemberIndent + "        " + memberReceiver + ".Handler = global::System.Delegate.CreateDelegate(" + memberReceiver + ".Event.HandlerType, this, " + miVar + ");");
                Builder.AppendLine(MemberIndent + "    }");
                continue;
            }

            if (fieldAssignmentProperty is null && string.Equals(assignment.PropertyName, "Property", StringComparison.Ordinal) &&
                (string.Equals(valueTypeName?.Replace("global::", string.Empty), "System.Windows.DependencyProperty", StringComparison.Ordinal) ||
                 string.Equals(valueTypeName, "DependencyProperty", StringComparison.Ordinal)))
            {
                // Try to resolve owner type at generator time for tokens like "OwnerType.Property" and
                // emit direct static field access: typeof(OwnerType).PropertyProperty
                if (CodeGenUtilities.TryUnquote(assignment.ValueExpression, out var __ownerPropLiteral))
                {
                    var __lastDot = __ownerPropLiteral.LastIndexOf('.');
                    if (__lastDot > 0 && __lastDot < __ownerPropLiteral.Length - 1)
                    {
                        var __ownerToken = __ownerPropLiteral.Substring(0, __lastDot);
                        var __propName = __ownerPropLiteral.Substring(__lastDot + 1);
                        var __ownerSimple = __ownerToken;
                        var __colonIdx = __ownerSimple.IndexOf(':');
                        if (__colonIdx >= 0 && __colonIdx < __ownerSimple.Length - 1)
                            __ownerSimple = __ownerSimple.Substring(__colonIdx + 1);
                        var __ownerType = CodeGenUtilities.ResolveRuntimeType(__ownerSimple);
                        if (__ownerType is not null)
                        {
                            Builder.AppendLine(MemberIndent + "    " + memberReceiver + "." + assignment.PropertyName + " = typeof(" + CodeGenUtilities.QualifyType(__ownerType.FullName) + ")." + __propName + "Property;");
                            continue;
                        }
                    }
                }

                var targetTypeExpression = ambientStyleTargetTypeExpression ?? "typeof(global::System.Windows.FrameworkElement)";
                Builder.AppendLine(
                    MemberIndent + "    " +
                    memberReceiver + "." + assignment.PropertyName + " = " +
                    "__WXSG_ResolveSetterDependencyProperty(" + assignment.ValueExpression + ", " + targetTypeExpression + ");");
                continue;
            }

            if (ambientStyleTargetTypeExpression is not null &&
                string.Equals(node.TypeName.Replace("global::", string.Empty), "System.Windows.Setter", StringComparison.Ordinal) &&
                string.Equals(assignment.PropertyName, "Property", StringComparison.Ordinal) &&
                (string.Equals(valueTypeName?.Replace("global::", string.Empty), "System.Windows.DependencyProperty", StringComparison.Ordinal) ||
                 string.Equals(valueTypeName, "DependencyProperty", StringComparison.Ordinal)))
            {
                // Try to resolve owner type at generator time for tokens like "OwnerType.Property"
                if (CodeGenUtilities.TryUnquote(assignment.ValueExpression, out var __ownerPropLit2))
                {
                    var __lastDot2 = __ownerPropLit2.LastIndexOf('.');
                    if (__lastDot2 > 0 && __lastDot2 < __ownerPropLit2.Length - 1)
                    {
                        var __ownerToken2 = __ownerPropLit2.Substring(0, __lastDot2);
                        var __propName2 = __ownerPropLit2.Substring(__lastDot2 + 1);
                        var __ownerSimple2 = __ownerToken2;
                        var __colonIdx2 = __ownerSimple2.IndexOf(':');
                        if (__colonIdx2 >= 0 && __colonIdx2 < __ownerSimple2.Length - 1)
                            __ownerSimple2 = __ownerSimple2.Substring(__colonIdx2 + 1);
                        var __ownerType2 = CodeGenUtilities.ResolveRuntimeType(__ownerSimple2);
                        if (__ownerType2 is not null)
                        {
                            Builder.AppendLine(MemberIndent + "    " + memberReceiver + "." + assignment.PropertyName + " = typeof(" + CodeGenUtilities.QualifyType(__ownerType2.FullName) + ")." + __propName2 + "Property;");
                            continue;
                        }
                    }
                }

                Builder.AppendLine(
                    MemberIndent + "    " +
                    memberReceiver + "." + assignment.PropertyName + " = " +
                    "__WXSG_ResolveSetterDependencyProperty(" + assignment.ValueExpression + ", " + ambientStyleTargetTypeExpression + ");");
                continue;
            }

            if (string.Equals(node.TypeName.Replace("global::", string.Empty), "System.Windows.Setter", StringComparison.Ordinal) &&
                string.Equals(assignment.PropertyName, "Value", StringComparison.Ordinal))
            {
                var convertedSetterValue = ConvertValueExpression(
                    assignment.ValueExpression,
                    valueTypeName,
                    instanceVariable, valueKind: assignment.ValueKind);
                var convTarget = string.IsNullOrWhiteSpace(ambientStyleTargetTypeExpression) ? "null" : ambientStyleTargetTypeExpression;
                Builder.AppendLine(
                    MemberIndent + "    " +
                    memberReceiver + "." + assignment.PropertyName + " = " +
                    "__WXSG_ConvertSetterValue(" + instanceVariable + ".Property, " + convTarget + ", " + convertedSetterValue +
                    (assignment.ValueKind == ResolvedValueKind.LiteralText ? ", __interpretMarkup: false" : string.Empty) + ");");
                continue;
            }

            // Trigger.Value should be converted using the resolved DependencyProperty's type
            // so enum/string values like "SubmenuHeader" are converted to the proper enum.
            if (string.Equals(node.TypeName.Replace("global::", string.Empty), "System.Windows.Trigger", StringComparison.Ordinal) &&
                string.Equals(assignment.PropertyName, "Value", StringComparison.Ordinal))
            {
                var convertedTriggerValue = ConvertValueExpression(
                    assignment.ValueExpression,
                    valueTypeName,
                    instanceVariable, valueKind: assignment.ValueKind);
                var convTarget2 = string.IsNullOrWhiteSpace(ambientStyleTargetTypeExpression) ? "null" : ambientStyleTargetTypeExpression;
                Builder.AppendLine(
                    MemberIndent + "    " +
                    memberReceiver + "." + assignment.PropertyName + " = " +
                    "__WXSG_ConvertSetterValue(" + instanceVariable + ".Property, " + convTarget2 + ", " + convertedTriggerValue +
                    (assignment.ValueKind == ResolvedValueKind.LiteralText ? ", __interpretMarkup: false" : string.Empty) + ");");
                continue;
            }

            // Custom markup extensions use the binder's \x1e/\x1f encoding.
            // Proven DP targets receive the single opaque result and exact target
            // services; unbound targets retain their existing result dispatch.
            if (assignment.ValueKind != ResolvedValueKind.LiteralText &&
                CodeGenUtilities.TryUnquote(assignment.ValueExpression, out var umeLiteral) &&
                umeLiteral.Length > 0 && umeLiteral[0] == '\x1e' &&
                CodeGenUtilities.TryParseUnknownMarkupExtensionEncoding(umeLiteral, out var ume))
            {
                var umeIdx = _localCounter++;
                var umeValVar = "__meVal_" + umeIdx.ToString(CultureInfo.InvariantCulture);
                var umeBindVar = "__meBinding_" + umeIdx.ToString(CultureInfo.InvariantCulture);
                var umeBindVarExpr = "__meBindingExpr_" + umeIdx.ToString(CultureInfo.InvariantCulture);
                var umeTargetType = string.IsNullOrWhiteSpace(valueTypeName)
                    ? "object"
                    : valueTypeName;
                var umeFrameworkOwnerForMe = assignment.GetFrameworkPropertyOwnerTypeName(WpfFrameworkId);
                var umePropNameEscaped = assignment.PropertyName
                    .Replace("\\", "\\\\")
                    .Replace("\"", "\\\"");
                var umeCall =
                    "__WXSG_EvaluateUnknownMarkupExtension(" +
                    CodeGenUtilities.EscapeStringLiteral(ume.NsUri) + ", " +
                    CodeGenUtilities.EscapeStringLiteral(ume.LocalName) + ", " +
                    CodeGenUtilities.BuildStringArrayExpression(ume.PositionalArgs) + ", " +
                    CodeGenUtilities.BuildStringArrayExpression(ume.NamedArgKeys) + ", " +
                    CodeGenUtilities.BuildStringArrayExpression(ume.NamedArgValues) + ", " +
                    instanceVariable + ", " +
                    "\"" + umePropNameEscaped + "\", " + (ume.ExactType ? "true" : "false") +
                    (boundInstanceProperty is null ? string.Empty : ", " + boundInstanceProperty) + ")";

                Builder.AppendLine(MemberIndent + "    {");
                Builder.AppendLine(MemberIndent + "        var " + umeValVar + " = " + umeCall + ";");
                if (boundInstanceProperty is not null)
                {
                    // A custom extension's single result remains opaque, including null or another extension/binding.
                    Builder.AppendLine(MemberIndent + "        ((global::System.Windows.DependencyObject)" + instanceVariable +
                        ").SetValue(" + boundInstanceProperty + ", " + umeValVar + ");");
                    Builder.AppendLine(MemberIndent + "    }");
                    continue;
                }
                Builder.AppendLine(MemberIndent + "        if (" + umeValVar +
                    " is global::System.Windows.Data.BindingBase " + umeBindVar + ")");
                Builder.AppendLine(MemberIndent + "            __WXSG_TrySetBinding(" +
                    instanceVariable + ", \"" + umePropNameEscaped + "\", " + umeBindVar + ");");
                Builder.AppendLine(MemberIndent + "        else if (" + umeValVar +
                    " is global::System.Windows.Data.BindingExpressionBase " + umeBindVarExpr + ")");
                Builder.AppendLine(MemberIndent + "            __WXSG_TrySetBinding(" +
                    instanceVariable + ", \"" + umePropNameEscaped + "\", " + umeBindVarExpr + ".ParentBindingBase);");
                Builder.AppendLine(MemberIndent + "        else if (" + umeValVar + " is not null)");
                if (!string.IsNullOrWhiteSpace(umeFrameworkOwnerForMe))
                {
                    Builder.AppendLine(MemberIndent + "            " +
                        CodeGenUtilities.QualifyType(umeFrameworkOwnerForMe) + ".Set" + assignment.PropertyName +
                        "(" + instanceVariable + ", (" + CodeGenUtilities.QualifyType(umeTargetType) + ")" + umeValVar + ");");
                }
                else
                {
                    Builder.AppendLine(MemberIndent + "            " +
                        memberReceiver + "." + assignment.PropertyName +
                        " = (" + CodeGenUtilities.QualifyType(umeTargetType) + ")" + umeValVar + ";");
                }

                Builder.AppendLine(MemberIndent + "    }");
                continue;
            }

            var convertedValue = ConvertValueExpression(
                assignment.ValueExpression,
                valueTypeName,
                instanceVariable,
                assignment.FrameworkPayload,
                assignment.ValueKind);
            if (fieldAssignmentProperty is not null)
            {
                Builder.AppendLine(MemberIndent + "    ((global::System.Windows.DependencyObject)" + instanceVariable +
                    ").SetValue(" + fieldAssignmentProperty + ", " + convertedValue + ");");
                continue;
            }
            var frameworkOwner = assignment.GetFrameworkPropertyOwnerTypeName(WpfFrameworkId);
            if (!string.IsNullOrWhiteSpace(frameworkOwner))
            {
                Builder.AppendLine(
                    MemberIndent + "    " +
                    CodeGenUtilities.QualifyType(frameworkOwner) +
                    ".Set" + assignment.PropertyName + "(" + instanceVariable + ", " + convertedValue + ");");
                continue;
            }

            Builder.AppendLine(
                MemberIndent + "    " +
                memberReceiver + "." + assignment.PropertyName + " = " + convertedValue + ";");
        }
    }

    private static string PropertyAssignmentReceiver(ResolvedPropertyAssignment assignment, string instanceVariable, string? fallback = null) =>
        assignment.ClrPropertyAccessTypeName is { } accessType
            ? "((" + CodeGenUtilities.QualifyType(accessType) + ")" + instanceVariable + ")" : fallback ?? instanceVariable;

    private static string? PropertyAssignmentValueType(ResolvedPropertyAssignment assignment) =>
        assignment.FrameworkPayload is { } payload && payload.IsFramework(WpfFrameworkId)
            ? payload.PropertyValueTypeName ?? assignment.ClrPropertyTypeName : assignment.ClrPropertyTypeName;

    private static string? BoundInstanceDependencyProperty(ResolvedPropertyAssignment assignment) =>
        assignment.FrameworkPayload is { PropertyValueTypeName: not null } payload
            ? BuildBoundDependencyPropertyExpression(payload) : null;

    private void EmitBoundDynamicResource(string instanceVariable, string property, string key)
    {
        var suffix = _localCounter++.ToString(CultureInfo.InvariantCulture);
        var target = "__resourceTarget" + suffix;
        var element = "__resourceElement" + suffix;
        var contentElement = "__resourceContentElement" + suffix;
        Builder.AppendLine(MemberIndent + "    {");
        Builder.AppendLine(MemberIndent + "        var " + target + " = (object)" + instanceVariable + ";");
        Builder.AppendLine(MemberIndent + "        if (" + target + " is global::System.Windows.FrameworkElement " + element + ")");
        Builder.AppendLine(MemberIndent + "            " + element + ".SetResourceReference(" + property + ", " + key + ");");
        Builder.AppendLine(MemberIndent + "        else if (" + target + " is global::System.Windows.FrameworkContentElement " + contentElement + ")");
        Builder.AppendLine(MemberIndent + "            " + contentElement + ".SetResourceReference(" + property + ", " + key + ");");
        Builder.AppendLine(MemberIndent + "        else");
        Builder.AppendLine(MemberIndent + "            ((global::System.Windows.DependencyObject)" + target + ").SetValue(" + property +
            ", __WXSG_FindResourceInScope(" + instanceVariable + ", " + key + "));");
        Builder.AppendLine(MemberIndent + "    }");
    }

    private void EmitSetBinding(string? instanceTypeName, ResolvedPropertyAssignment assignment, string instanceVariable, string? clrMemberReceiver = null)
    {
        var memberReceiver = PropertyAssignmentReceiver(assignment, instanceVariable, clrMemberReceiver);
        if (assignment.PreserveBindingValue)
        {
            RegisterPreservedBinding(assignment);
            if (ShouldAssignBindingDirectly(instanceTypeName, assignment))
                Builder.AppendLine(MemberIndent + "    " + memberReceiver + "." + assignment.PropertyName + " = " + assignment.ValueExpression + ";");
            else
            {
                var owner = assignment.GetFrameworkPropertyOwnerTypeName(WpfFrameworkId) ?? assignment.ClrPropertyOwnerTypeName;
                var property = BuildBoundDependencyPropertyExpression(assignment.FrameworkPayload) ??
                    CodeGenUtilities.QualifyType(owner) + "." + assignment.PropertyName + "Property";
                Builder.AppendLine(MemberIndent + "    global::System.Windows.Data.BindingOperations.SetBinding(" + instanceVariable + ", " +
                    property + ", " + assignment.ValueExpression + ");");
            }
            return;
        }
        // Re-parse the raw XAML binding expression stored in ValueExpression.
        if (!CodeGenUtilities.MarkupParser.TryParseMarkupExtension(assignment.ValueExpression, out var info))
            return;

        var bindingExpr = BuildBindingExpression(info, instanceVariable, assignment.FrameworkPayload);

        if (ShouldAssignBindingDirectly(instanceTypeName, assignment))
        {
            Builder.AppendLine(MemberIndent + "    " + memberReceiver +
                               "." + assignment.PropertyName + " = " + bindingExpr + ";");
            return;
        }

        // DependencyProperty field: WPF convention is OwnerType.PropertyNameProperty.
        // For attached properties the framework owner type is stored in FrameworkPayload.
        var ownerTypeName = assignment.GetFrameworkPropertyOwnerTypeName(WpfFrameworkId)
                            ?? assignment.ClrPropertyOwnerTypeName;
        var dpField = BuildBoundDependencyPropertyExpression(assignment.FrameworkPayload) ??
            CodeGenUtilities.QualifyType(ownerTypeName) + "." + assignment.PropertyName + "Property";

        Builder.AppendLine(MemberIndent + "    global::System.Windows.Data.BindingOperations.SetBinding(" +
                           instanceVariable + ", " + dpField + ", " + bindingExpr + ");");
    }

    private string BuildBindingExpression(MarkupExtensionInfo info, string scopeExpression,
        ResolvedFrameworkPropertyPayload? payload)
    {
        var provided = payload is not null && payload.IsFramework(WpfFrameworkId)
            ? payload.ProvidedMarkupArguments : default;
        string? constructorArgument = null;
        foreach (var argument in info.Arguments)
        {
            if (argument.IsNamed) continue;
            constructorArgument = TryGetProvidedBindingArgument(argument, provided, out var expression)
                ? "(string)(object)(" + expression + ")" : ToBindingStringLiteral(argument.Value);
            break;
        }
        // A provided named Path is a PropertyPath assignment, not Binding(string).
        if (constructorArgument is null)
            foreach (var argument in info.Arguments)
                if (argument.IsNamed && argument.Name == "Path" &&
                    !TryGetProvidedBindingArgument(argument, provided, out _))
                { constructorArgument = ToBindingStringLiteral(argument.Value); break; }

        var initParts = new List<string>();
        foreach (var option in info.Arguments)
        {
            if (!option.IsNamed) continue;
            var name = option.Name!;
            var kind = WpfBindingOptions.GetKind(name);
            string value;
            if (TryGetProvidedBindingArgument(option, provided, out var providedExpression))
            {
                var targetType = kind switch
                {
                    WpfBindingOptionKind.Path => "global::System.Windows.PropertyPath",
                    WpfBindingOptionKind.Mode => "global::System.Windows.Data.BindingMode",
                    WpfBindingOptionKind.UpdateSourceTrigger => "global::System.Windows.Data.UpdateSourceTrigger",
                    WpfBindingOptionKind.String or WpfBindingOptionKind.StringFormat => "string",
                    WpfBindingOptionKind.Object => "object",
                    WpfBindingOptionKind.Converter => "global::System.Windows.Data.IValueConverter",
                    WpfBindingOptionKind.RelativeSource => "global::System.Windows.Data.RelativeSource",
                    WpfBindingOptionKind.Boolean => "bool",
                    WpfBindingOptionKind.Delay => "int",
                    _ => null
                };
                if (targetType is null) continue; // Diagnosed by the semantic binder.
                value = "(" + targetType + ")(object)(" + providedExpression + ")";
            }
            else
                switch (kind)
                {
                    case WpfBindingOptionKind.Path when info.PositionalArguments.Length > 0:
                        value = "new global::System.Windows.PropertyPath(" + ToBindingStringLiteral(option.Value) + ")";
                        break;
                    case WpfBindingOptionKind.Mode:
                        value = "global::System.Windows.Data.BindingMode." + XamlQuotedValueSemantics.TrimAndUnquote(option.Value);
                        break;
                    case WpfBindingOptionKind.UpdateSourceTrigger:
                        value = "global::System.Windows.Data.UpdateSourceTrigger." + XamlQuotedValueSemantics.TrimAndUnquote(option.Value);
                        break;
                    case WpfBindingOptionKind.String:
                        value = "(string)" + BuildBindingMarkupArgumentExpression(option.Value, "string", scopeExpression);
                        break;
                    case WpfBindingOptionKind.StringFormat:
                        value = ToBindingFormatLiteral(option.Value);
                        break;
                    case WpfBindingOptionKind.Object:
                        value = BuildBindingMarkupArgumentExpression(option.Value, "object", scopeExpression);
                        break;
                    case WpfBindingOptionKind.Converter:
                        value = "(global::System.Windows.Data.IValueConverter)" +
                            BuildBindingMarkupArgumentExpression(option.Value, "object", scopeExpression);
                        break;
                    case WpfBindingOptionKind.RelativeSource:
                        if (TryBuildRelativeSourceExpression(option.Value, out value, provided, option.Position)) break;
                        value = "(global::System.Windows.Data.RelativeSource)" +
                            BuildBindingMarkupArgumentExpression(option.Value, "object", scopeExpression);
                        break;
                    case WpfBindingOptionKind.Boolean:
                        value = "(bool)" + BuildBindingMarkupArgumentExpression(option.Value, "bool", scopeExpression);
                        break;
                    case WpfBindingOptionKind.Delay:
                        value = "(int)" + BuildBindingMarkupArgumentExpression(option.Value, "int", scopeExpression);
                        break;
                    default:
                        // Literal Path uses Binding(string); unsupported names were diagnosed.
                        continue;
                }
            initParts.Add(name + " = " + value);
        }

        var binding = "new global::System.Windows.Data.Binding(" + constructorArgument + ")";
        return initParts.Count == 0 ? binding : binding + " { " + string.Join(", ", initParts) + " }";
    }

    private static bool TryGetProvidedBindingArgument(MarkupExtensionArgument argument,
        ImmutableArray<ResolvedProvidedMarkupArgument> provided, out string expression, int? parentPosition = null)
    {
        if (!provided.IsDefaultOrEmpty)
            foreach (var value in provided)
            {
                var path = value.ArgumentPath;
                var index = parentPosition.HasValue ? 1 : 0;
                if (!path.IsDefaultOrEmpty && path.Length == index + 1 &&
                    (!parentPosition.HasValue || path[0] == parentPosition.Value) &&
                    path[index] == argument.Position && value.Name == argument.Name)
                { expression = value.ValueExpression; return true; }
            }
        expression = string.Empty;
        return false;
    }

    private void EmitSetTemplateBinding(string? instanceTypeName, ResolvedPropertyAssignment assignment, string instanceVariable)
    {
        if (!CodeGenUtilities.MarkupParser.TryParseMarkupExtension(assignment.ValueExpression, out var info))
            return;

        string? sourcePropName = null;
        if (info.PositionalArguments.Length > 0)
            sourcePropName = info.PositionalArguments[0];
        else
            info.NamedArguments.TryGetValue("Property", out sourcePropName);

        var pathLiteral = string.IsNullOrEmpty(sourcePropName)
            ? string.Empty
            : "\"" + sourcePropName!.Replace("\\", "\\\\").Replace("\"", "\\\"") + "\"";

        var bindingExpr = "new global::System.Windows.Data.Binding(" + pathLiteral + ")" +
                          " { RelativeSource = global::System.Windows.Data.RelativeSource.TemplatedParent }";

        var ownerTypeName = assignment.GetFrameworkPropertyOwnerTypeName(WpfFrameworkId)
                            ?? assignment.ClrPropertyOwnerTypeName;
        var dpField = BuildBoundDependencyPropertyExpression(assignment.FrameworkPayload) ??
            CodeGenUtilities.QualifyType(ownerTypeName) + "." + assignment.PropertyName + "Property";

        Builder.AppendLine(MemberIndent + "    global::System.Windows.Data.BindingOperations.SetBinding(" +
                           instanceVariable + ", " + dpField + ", " + bindingExpr + ");");
    }

    private static bool ShouldAssignBindingDirectly(string? instanceTypeName, ResolvedPropertyAssignment assignment)
    {
        return ShouldAssignBindingDirectly(instanceTypeName, assignment.ClrPropertyTypeName, assignment.PropertyName,
            assignment.GetFrameworkPropertyFieldName(WpfFrameworkId));
    }

    private static bool ShouldAssignBindingDirectly(string? instanceTypeName, string? propertyTypeName, string? propertyName,
        string? dependencyPropertyFieldName)
    {
        // A DP receives a binding expression, even if its value type is BindingBase.
        if (!string.IsNullOrWhiteSpace(dependencyPropertyFieldName)) return false;
        var effectivePropertyTypeName = propertyTypeName ?? string.Empty;
        var effectivePropertyName = propertyName ?? string.Empty;
        var instanceType = instanceTypeName ?? string.Empty;

        // Non-DependencyObject-style binding sinks: assign the Binding instance directly.
        if (effectivePropertyTypeName.Contains("System.Windows.Data.BindingBase", StringComparison.Ordinal) ||
            effectivePropertyTypeName.Contains("System.Windows.Data.Binding", StringComparison.Ordinal))
        {
            return true;
        }

        if (effectivePropertyName.Equals("Binding", StringComparison.Ordinal) &&
            instanceType.EndsWith(".DataTrigger", StringComparison.Ordinal))
        {
            return true;
        }

        if (effectivePropertyName.Equals("DisplayMemberBinding", StringComparison.Ordinal))
        {
            return true;
        }

        if (effectivePropertyName.Equals("Value", StringComparison.Ordinal) &&
            instanceType.EndsWith(".Setter", StringComparison.Ordinal))
        {
            return true;
        }

        return false;
    }

    private string BuildBindingMarkupArgumentExpression(string rawValue, string? targetTypeName, string scopeExpression)
    {
        var trimmedValue = XamlQuotedValueSemantics.TrimAndUnquote(rawValue);
        var quotedValue = CodeGenUtilities.EscapeStringLiteral(trimmedValue);
        if (CodeGenUtilities.MarkupParser.TryParseMarkupExtension(trimmedValue, out var markupInfo))
        {
            switch (XamlMarkupExtensionNameSemantics.Classify(markupInfo.Name))
            {
                case XamlMarkupExtensionKind.Null:
                    return "null";
                case XamlMarkupExtensionKind.StaticResource:
                    return CodeGenUtilities.BuildStaticResourceExpression(trimmedValue, BuildResourceScopeExpression(scopeExpression), quotedValue);
                case XamlMarkupExtensionKind.Static:
                    if (CodeGenUtilities.TryBuildXStaticDirectMemberAccessExpression(trimmedValue, out var directMemberAccess))
                    {
                        return directMemberAccess;
                    }

                    return "__WXSG_ResolveXStatic(" + quotedValue + ")";
                case XamlMarkupExtensionKind.Type:
                    return ConvertValueExpression(quotedValue, "System.Type", scopeExpression);
            }
        }

        // Check if the binder pre-encoded this as a UME (unknown markup extension)
        if (CodeGenUtilities.TryParseUnknownMarkupExtensionEncoding(trimmedValue, out var umeData))
        {
            return "__WXSG_EvaluateUnknownMarkupExtension(" +
                   CodeGenUtilities.EscapeStringLiteral(umeData.NsUri) + ", " +
                   CodeGenUtilities.EscapeStringLiteral(umeData.LocalName) + ", " +
                   CodeGenUtilities.BuildStringArrayExpression(umeData.PositionalArgs) + ", " +
                   CodeGenUtilities.BuildStringArrayExpression(umeData.NamedArgKeys) + ", " +
                   CodeGenUtilities.BuildStringArrayExpression(umeData.NamedArgValues) + ", __exactType: " + (umeData.ExactType ? "true" : "false") + ")";
        }

        if (string.IsNullOrWhiteSpace(targetTypeName) ||
            targetTypeName.Equals("object", StringComparison.Ordinal) ||
            targetTypeName.Equals("System.Object", StringComparison.Ordinal))
        {
            return quotedValue;
        }

        return ConvertValueExpression(quotedValue, targetTypeName, scopeExpression);
    }

    private string ConvertValueExpression(string expression, string? targetType, string? scope,
        ResolvedFrameworkPropertyPayload? payload = null, ResolvedValueKind valueKind = ResolvedValueKind.Unknown)
    {
        var interpretMarkup = valueKind != ResolvedValueKind.LiteralText;
        var provided = payload is not null && payload.IsFramework(WpfFrameworkId)
            ? payload.ProvidedMarkupArguments : default;
        var normalizedType = targetType?.Replace("global::", string.Empty);
        if (interpretMarkup && (normalizedType is "RelativeSource" or "System.Windows.Data.RelativeSource" || !provided.IsDefaultOrEmpty) &&
            CodeGenUtilities.TryUnquote(expression, out var markup) &&
            TryBuildRelativeSourceExpression(markup, out var relativeSource, provided, directAssignment: true))
            return relativeSource;
        var resourceScope = interpretMarkup && expression.IndexOf("{StaticResource ", StringComparison.Ordinal) >= 0
            ? BuildResourceScopeExpression(scope) : null;
        return CodeGenUtilities.ConvertLiteralExpression(expression, targetType, scope, resourceScope, interpretMarkup);
    }

    private string BuildResourceScopeExpression(string? scope)
    {
        var owners = new List<string>();
        if (!string.IsNullOrWhiteSpace(scope) && scope != "null" && scope != "this") owners.Add(scope!);
        for (var index = _resourceAncestors.Count - 1; index >= 0; index--)
            if (!owners.Contains(_resourceAncestors[index])) owners.Add(_resourceAncestors[index]);
        return "new object[] { " + string.Join(", ", owners) + " }";
    }

    private static string ToBindingFormatLiteral(string rawValue)
    {
        var format = XamlQuotedValueSemantics.TrimAndUnquote(rawValue);
        if (format.StartsWith("{}", StringComparison.Ordinal)) format = format.Substring(2);
        return CodeGenUtilities.EscapeStringLiteral(format);
    }

    private static string ToBindingStringLiteral(string rawValue)
    {
        return CodeGenUtilities.EscapeStringLiteral(XamlQuotedValueSemantics.TrimAndUnquote(rawValue));
    }

    private string BuildResolvedRelativeSourceExpression(MarkupExtensionInfo info,
        ImmutableArray<ResolvedProvidedMarkupArgument> provided, int? parentPosition)
    {
        var constructor = new List<string>();
        var properties = new List<string>();
        var positionalIndex = 0;
        foreach (var argument in info.Arguments)
        {
            var name = argument.IsNamed ? argument.Name : positionalIndex++ switch
            { 0 => "Mode", 1 => "AncestorType", _ => "AncestorLevel" };
            var target = name switch
            { "Mode" => "global::System.Windows.Data.RelativeSourceMode", "AncestorType" => "global::System.Type", _ => "int" };
            string value;
            if (TryGetProvidedBindingArgument(argument, provided, out var expression, parentPosition))
                value = "(" + target + ")(object)(" + expression + ")";
            else if (name == "Mode")
                value = target + "." + XamlQuotedValueSemantics.TrimAndUnquote(argument.Value).Trim();
            else
                value = BuildBindingMarkupArgumentExpression(argument.Value, target, "this");
            if (!argument.IsNamed) constructor.Add(value);
            else if (name is "Mode" or "AncestorType" or "AncestorLevel") properties.Add(name + " = " + value);
        }
        var creation = "new global::System.Windows.Data.RelativeSource(" + string.Join(", ", constructor) + ")";
        if (properties.Count > 0) creation += " { " + string.Join(", ", properties) + " }";
        return "__WXSG_CompleteRelativeSource(" + creation + ")";
    }

    private bool TryBuildRelativeSourceExpression(string rawValue, out string expression,
        ImmutableArray<ResolvedProvidedMarkupArgument> provided = default, int? parentPosition = null,
        bool directAssignment = false)
    {
        expression = string.Empty;
        var candidate = XamlQuotedValueSemantics.TrimAndUnquote(rawValue);
        if (!CodeGenUtilities.MarkupParser.TryParseMarkupExtension(candidate, out var markupInfo) ||
            XamlMarkupExtensionNameSemantics.Classify(markupInfo.Name) != XamlMarkupExtensionKind.RelativeSource)
        {
            return false;
        }

        // Direct object-form values need the same ordered setters and WPF completion,
        // even when an argument has no separately bound payload (or there are no arguments).
        if (directAssignment)
        {
            expression = BuildResolvedRelativeSourceExpression(markupInfo, provided, null);
            return true;
        }
        if (parentPosition.HasValue && !provided.IsDefaultOrEmpty)
            foreach (var value in provided)
                if (!value.ArgumentPath.IsDefaultOrEmpty && value.ArgumentPath.Length == 2 && value.ArgumentPath[0] == parentPosition.Value)
                {
                    expression = BuildResolvedRelativeSourceExpression(markupInfo, provided, parentPosition.Value);
                    return true;
                }
        var modeToken = markupInfo.PositionalArguments.Length > 0
            ? XamlQuotedValueSemantics.TrimAndUnquote(markupInfo.PositionalArguments[0]).Trim()
            : string.Empty;
        if (modeToken.Length == 0 &&
            markupInfo.NamedArguments.TryGetValue("Mode", out var namedModeToken))
        {
            modeToken = XamlQuotedValueSemantics.TrimAndUnquote(namedModeToken).Trim();
        }

        // WPF infers FindAncestor when AncestorType or AncestorLevel is set.
        if (modeToken.Length == 0 &&
            (markupInfo.NamedArguments.ContainsKey("AncestorType") ||
             markupInfo.NamedArguments.ContainsKey("AncestorLevel")))
        {
            modeToken = "FindAncestor";
        }

        if (modeToken.Length == 0)
        {
            return false;
        }

        var qualifiedMode = "global::System.Windows.Data.RelativeSourceMode." + modeToken;
        if (!modeToken.Equals("FindAncestor", StringComparison.Ordinal))
        {
            expression = "new global::System.Windows.Data.RelativeSource(" + qualifiedMode + ")";
            return true;
        }

        var ancestorTypeExpression = "null";
        if (markupInfo.NamedArguments.TryGetValue("AncestorType", out var ancestorTypeToken))
        {
            ancestorTypeExpression = BuildBindingMarkupArgumentExpression(
                ancestorTypeToken,
                "System.Type",
                "global::System.Windows.Application.Current");
        }

        var ancestorLevelExpression = "1";
        if (markupInfo.NamedArguments.TryGetValue("AncestorLevel", out var ancestorLevelToken))
        {
            ancestorLevelExpression = BuildBindingMarkupArgumentExpression(
                ancestorLevelToken,
                "System.Int32",
                "global::System.Windows.Application.Current");
        }

        expression =
            "new global::System.Windows.Data.RelativeSource(" +
            qualifiedMode + ", " +
            ancestorTypeExpression + ", " +
            ancestorLevelExpression + ")";
        return true;
    }

    public void EmitHotReloadCollectionCleanup(ResolvedObjectNode rootNode)
    {
        var emittedMemberAccesses = new HashSet<string>(StringComparer.Ordinal);

        if (!string.IsNullOrWhiteSpace(rootNode.ContentPropertyName))
        {
            var contentPropertyName = rootNode.ContentPropertyName;
            // "__self" means the root is itself the collection (e.g. ResourceDictionary implements IDictionary).
            // In that case use "this" directly rather than "this.__self".
            var contentPropertyAccess = contentPropertyName == "__self" ? "this" : "this." + contentPropertyName;
            switch (rootNode.ChildAttachmentMode)
            {
                case ResolvedChildAttachmentMode.Content:
                    var cleanupDependencyPropertyExpression = BuildBoundDependencyPropertyExpression(rootNode.ContentPropertyPayload);
                    if (cleanupDependencyPropertyExpression is not null)
                    {
                        Builder.AppendLine(MemberIndent + "    ((global::System.Windows.DependencyObject)this).SetValue(" + cleanupDependencyPropertyExpression + ", null);");
                    }
                    else
                    {
                        Builder.AppendLine(MemberIndent + "    " + contentPropertyAccess + " = default;");
                    }

                    emittedMemberAccesses.Add(contentPropertyAccess);
                    break;
                case ResolvedChildAttachmentMode.ChildrenCollection:
                case ResolvedChildAttachmentMode.ItemsCollection:
                case ResolvedChildAttachmentMode.DirectAdd:
                case ResolvedChildAttachmentMode.DictionaryAdd:
                    Builder.AppendLine(MemberIndent + "    __WXSG_ClearCollectionLike(" + contentPropertyAccess + ");");
                    emittedMemberAccesses.Add(contentPropertyAccess);
                    break;
            }
        }

        foreach (var propertyElement in rootNode.PropertyElementAssignments)
        {
            if (propertyElement.ObjectValues.IsDefaultOrEmpty)
            {
                continue;
            }

            if (!string.IsNullOrWhiteSpace(propertyElement.GetFrameworkPropertyOwnerTypeName(WpfFrameworkId)))
            {
                continue;
            }

            var forceResourcesDictionaryAdd =
                propertyElement.PropertyName.Equals("Resources", StringComparison.Ordinal) &&
                propertyElement.ObjectValues.Length > 0 &&
                !AllObjectValuesAreResourceDictionaries(propertyElement.ObjectValues);

            if (!(propertyElement.IsCollectionAdd ||
                  IsCollectionLikeTypeName(propertyElement.ClrPropertyTypeName) ||
                  forceResourcesDictionaryAdd))
            {
                continue;
            }

            var memberAccess = PropertyElementReceiver(propertyElement, "this") + "." + propertyElement.PropertyName;
            if (!emittedMemberAccesses.Add(memberAccess))
            {
                continue;
            }

            Builder.AppendLine(MemberIndent + "    __WXSG_ClearCollectionLike(" + memberAccess + ");");
        }
    }

    private void EmitPropertyElementAssignments(
        ResolvedObjectNode node,
        string? ambientStyleTargetTypeExpression,
        string instanceVariable,
        bool suppressNamedFieldRegistration)
    {
        foreach (var propertyElement in node.PropertyElementAssignments)
        {
            var memberReceiver = PropertyElementReceiver(propertyElement, instanceVariable);
            if (propertyElement.IsScalarText)
            {
                if (propertyElement.ScalarValue is { })
                    EmitPropertyAssignments(node, instanceVariable, ambientStyleTargetTypeExpression,
                        ImmutableArray.Create(CreateScalarAssignment(propertyElement)), memberReceiver);
                continue;
            }
            if (propertyElement.ObjectValues.IsDefaultOrEmpty)
            {
                continue;
            }

            if (propertyElement.PropertyName.Equals("VisualTree", StringComparison.Ordinal) &&
                propertyElement.ObjectValues.Length > 0)
            {
                var visualTreeFactory = EmitFrameworkElementFactoryTree(propertyElement.ObjectValues[0]);
                Builder.AppendLine(
                    MemberIndent + "    " +
                    instanceVariable + ".VisualTree = " + visualTreeFactory + ";");
                continue;
            }

            if (TryEmitInitializingPropertyValues(node, propertyElement, instanceVariable,
                ambientStyleTargetTypeExpression, suppressNamedFieldRegistration))
            {
                continue;
            }

            if (propertyElement.PropertyName == "Resources" &&
                string.IsNullOrWhiteSpace(propertyElement.GetFrameworkPropertyOwnerTypeName(WpfFrameworkId)) &&
                !AllObjectValuesAreResourceDictionaries(propertyElement.ObjectValues))
            {
                EmitResourceEntries(propertyElement, instanceVariable, ambientStyleTargetTypeExpression, suppressNamedFieldRegistration);
                continue;
            }

            var createdValues = new List<string>(propertyElement.ObjectValues.Length);
            foreach (var objectValue in propertyElement.ObjectValues)
            {
                createdValues.Add(EmitChildObjectCreation(
                    objectValue,
                    ambientStyleTargetTypeExpression,
                    suppressNamedFieldRegistration));
            }

            if (TryEmitScalarObjectProperty(propertyElement, instanceVariable, createdValues))
                continue;
            if (propertyElement.FrameworkPayload is { UsePropertyFieldForAssignment: true } objectPayload &&
                BuildBoundDependencyPropertyExpression(objectPayload) is { } objectProperty)
            {
                Builder.AppendLine(MemberIndent + "    ((global::System.Windows.DependencyObject)" + instanceVariable +
                    ").SetValue(" + objectProperty + ", " + createdValues[0] + ");");
                continue;
            }
            var frameworkOwner = propertyElement.GetFrameworkPropertyOwnerTypeName(WpfFrameworkId);
            // Install DP bindings before attached setters or collection handling can store them as values.
            if (propertyElement.ObjectValues.Length > 0 &&
                CodeGenUtilities.IsBindingBaseTypeName(propertyElement.ObjectValues[0].TypeName) &&
                (string.IsNullOrWhiteSpace(frameworkOwner) ||
                 !string.IsNullOrWhiteSpace(propertyElement.GetFrameworkPropertyFieldName(WpfFrameworkId))))
            {
                var bindingExpression = BuildChildValueExpression(
                    propertyElement.ObjectValues[0],
                    createdValues[0],
                    "global::System.Windows.Data.BindingBase",
                    instanceVariable);

                if (ShouldAssignBindingDirectly(node.TypeName, propertyElement.ClrPropertyTypeName, propertyElement.PropertyName,
                    propertyElement.GetFrameworkPropertyFieldName(WpfFrameworkId)))
                {
                    Builder.AppendLine(
                        MemberIndent + "    " +
                        memberReceiver + "." + propertyElement.PropertyName + " = " + bindingExpression + ";");
                }
                else
                {
                    var ownerTypeName = propertyElement.GetFrameworkPropertyOwnerTypeName(WpfFrameworkId);
                    if (string.IsNullOrWhiteSpace(ownerTypeName))
                    {
                        ownerTypeName = propertyElement.ClrPropertyOwnerTypeName ?? node.TypeName;
                    }

                    Builder.AppendLine(
                        MemberIndent + "    global::System.Windows.Data.BindingOperations.SetBinding(" +
                        instanceVariable + ", " +
                        CodeGenUtilities.QualifyType(ownerTypeName) + "." + propertyElement.PropertyName + "Property, " +
                        bindingExpression + ");");
                }

                continue;
            }

            if (!string.IsNullOrWhiteSpace(frameworkOwner))
            {
                var normalizedOwner = frameworkOwner.Replace("global::", string.Empty);
                if (normalizedOwner == "Microsoft.Xaml.Behaviors.Interaction" &&
                    (propertyElement.PropertyName.Equals("Behaviors", StringComparison.Ordinal) ||
                     propertyElement.PropertyName.Equals("Triggers", StringComparison.Ordinal)))
                {
                    var getterName = propertyElement.PropertyName.Equals("Behaviors", StringComparison.Ordinal)
                        ? "GetBehaviors"
                        : "GetTriggers";
                    foreach (var childVariable in createdValues)
                    {
                        Builder.AppendLine(
                            MemberIndent + "    " +
                            CodeGenUtilities.QualifyType(frameworkOwner) + "." + getterName + "(" + instanceVariable + ").Add(" + childVariable + ");");
                    }

                    continue;
                }

                foreach (var childVariable in createdValues)
                {
                    Builder.AppendLine(
                        MemberIndent + "    " +
                        CodeGenUtilities.QualifyType(frameworkOwner) +
                        ".Set" + propertyElement.PropertyName + "(" + instanceVariable + ", " + childVariable + ");");
                }

                continue;
            }

            if (propertyElement.PropertyName.Equals("Resources", StringComparison.Ordinal) &&
                AllObjectValuesAreResourceDictionaries(propertyElement.ObjectValues))
            {
                Builder.AppendLine(
                    MemberIndent + "    " +
                    memberReceiver + "." + propertyElement.PropertyName + " = " + createdValues[0] + ";");
                continue;
            }

            var forceResourcesDictionaryAdd =
                propertyElement.PropertyName.Equals("Resources", StringComparison.Ordinal) &&
                propertyElement.ObjectValues.Length > 0;

            if (ShouldAssignPropertyElementDirectly(propertyElement))
            {
                Builder.AppendLine(
                    MemberIndent + "    " +
                    memberReceiver + "." + propertyElement.PropertyName + " = " +
                    BuildChildValueExpression(
                        propertyElement.ObjectValues[0],
                        createdValues[0],
                        propertyElement.ClrPropertyTypeName,
                        instanceVariable) + ";");
                continue;
            }

            // Handle collection properties
            if (propertyElement.IsCollectionAdd ||
                IsCollectionLikeTypeName(propertyElement.ClrPropertyTypeName) ||
                forceResourcesDictionaryAdd)
            {
                var isDictionaryAdd = forceResourcesDictionaryAdd ||
                                      IsDictionaryLikeTypeName(propertyElement.ClrPropertyTypeName);
                var collectionElementTypeName = CodeGenUtilities.GetCollectionElementTypeName(propertyElement.ClrPropertyTypeName);
                if (string.IsNullOrWhiteSpace(collectionElementTypeName) &&
                    propertyElement.PropertyName.Equals("Bindings", StringComparison.Ordinal))
                {
                    collectionElementTypeName = "global::System.Windows.Data.BindingBase";
                }
                for (var index = 0; index < createdValues.Count; index++)
                {
                    var childVariable = createdValues[index];
                    var childValueExpression = BuildChildValueExpression(
                        propertyElement.ObjectValues[index],
                        childVariable,
                        collectionElementTypeName,
                        instanceVariable);
                    if (isDictionaryAdd)
                    {
                        var keyExpression = BuildDictionaryKeyExpression(
                            propertyElement.PropertyName,
                            propertyElement.ObjectValues[index],
                            childVariable);
                        Builder.AppendLine(
                            MemberIndent + "    " +
                            memberReceiver + "." + propertyElement.PropertyName + ".Add(" +
                            keyExpression + ", " + childValueExpression + ");");
                    }
                    else
                    {
                        Builder.AppendLine(
                            MemberIndent + "    " +
                            memberReceiver + "." + propertyElement.PropertyName + ".Add(" + childValueExpression + ");");
                    }
                }

                continue;
            }

            Builder.AppendLine(
                MemberIndent + "    " +
                memberReceiver + "." + propertyElement.PropertyName + " = " +
                BuildChildValueExpression(
                    propertyElement.ObjectValues[0],
                    createdValues[0],
                    propertyElement.ClrPropertyTypeName,
                    instanceVariable) + ";");
        }
    }

    private bool TryEmitScalarObjectProperty(ResolvedPropertyElementAssignment property,
        string instanceVariable, IReadOnlyList<string> createdValues)
    {
        if (property.ScalarObjectTarget is not { } target) return false;
        if (property.ObjectValues.Length != 1 || createdValues.Count != 1)
            throw new InvalidOperationException("A scalar object target requires exactly one value.");

        var member = target.Kind switch
        {
            ResolvedPropertyValueTargetKind.FrameworkProperty => BuildBoundDependencyPropertyExpression(target.FrameworkPayload)
                ?? throw new InvalidOperationException("A framework property target requires a bound WPF field."),
            ResolvedPropertyValueTargetKind.ClrProperty => GetClrPropertyMetadata(target.LookupTypeName,
                target.MemberName, target.ValueTypeName),
            ResolvedPropertyValueTargetKind.StaticSetter => GetStaticSetterMetadata(target),
            _ => throw new InvalidOperationException("Unknown scalar object target kind.")
        };
        var child = property.ObjectValues[0];
        var value = createdValues[0];
        if (!child.HasSemantic(ResolvedObjectNodeSemanticFlags.IsProvidedValue))
        {
            var result = "__provided" + _localCounter++;
            Builder.AppendLine(MemberIndent + "    var " + result +
                " = ((global::System.Windows.Markup.MarkupExtension)" + value +
                ").ProvideValue(new __WxsgContentServiceProvider(" + instanceVariable + ", " + member +
                ", this, __wxsg_document_uri));");
            value = result;
        }

        switch (target.Kind)
        {
            case ResolvedPropertyValueTargetKind.FrameworkProperty:
                Builder.AppendLine(MemberIndent + "    ((global::System.Windows.DependencyObject)" + instanceVariable +
                    ").SetValue(" + member + ", " + value + ");");
                break;
            case ResolvedPropertyValueTargetKind.ClrProperty:
                // Native CLR invocation supplies null defaults and primitive widening.
                // Invoke only the cached, semantically selected member; never probe/fall back.
                Builder.AppendLine(MemberIndent + "    " + member + ".SetValue(" + instanceVariable + ", " + value + ");");
                break;
            case ResolvedPropertyValueTargetKind.StaticSetter:
                Builder.AppendLine(MemberIndent + "    " + member + ".Invoke(null, new object[] { " +
                    instanceVariable + ", " + value + " });");
                break;
        }
        return true;
    }
    private void EmitResourceEntries(ResolvedPropertyElementAssignment resources, string instanceVariable,
        string? ambientStyleTargetTypeExpression, bool suppressNamedFieldRegistration)
    {
        var elementType = CodeGenUtilities.GetCollectionElementTypeName(resources.ClrPropertyTypeName);
        foreach (var child in resources.ObjectValues)
        {
            // Each completed resource becomes visible before the next sibling is initialized.
            var variable = EmitChildObjectCreation(child, ambientStyleTargetTypeExpression, suppressNamedFieldRegistration);
            var value = BuildChildValueExpression(child, variable, elementType, instanceVariable);
            var key = BuildDictionaryKeyExpression(resources.PropertyName, child, variable);
            Builder.AppendLine(MemberIndent + "    " + PropertyElementReceiver(resources, instanceVariable) + "." + resources.PropertyName + ".Add(" + key + ", " + value + ");");
        }
    }

    private static string PropertyElementReceiver(ResolvedPropertyElementAssignment property, string instanceVariable) =>
        property.ClrPropertyAccessTypeName is { } accessType
            ? "((" + CodeGenUtilities.QualifyType(accessType) + ")" + instanceVariable + ")" : instanceVariable;

    private static ResolvedPropertyAssignment CreateScalarAssignment(ResolvedPropertyElementAssignment property)
    {
        var value = property.ScalarValue!.Value;
        return new ResolvedPropertyAssignment(property.PropertyName, value.Expression,
            property.ClrPropertyOwnerTypeName, property.FrameworkPayload?.PropertyValueTypeName ?? property.ClrPropertyTypeName, property.Line, property.Column,
            property.Condition, value.ValueKind, value.RequiresStaticResourceResolver, value.EffectiveRequirements,
            property.FrameworkPayload);
    }

    private bool TryEmitInitializingPropertyValues(
        ResolvedObjectNode node,
        ResolvedPropertyElementAssignment propertyElement,
        string instanceVariable,
        string? ambientStyleTargetTypeExpression,
        bool suppressNamedFieldRegistration)
    {
        var dependencyProperty = propertyElement.FrameworkPayload is { UsePropertyFieldForAssignment: true } payload
            ? BuildBoundDependencyPropertyExpression(payload) : null;
        if ((!propertyElement.UseTopDownInitialization &&
             !string.Equals(propertyElement.PropertyName, node.ContentPropertyName, StringComparison.Ordinal)) ||
            dependencyProperty is null && !string.IsNullOrWhiteSpace(propertyElement.GetFrameworkPropertyOwnerTypeName(WpfFrameworkId)) ||
            !propertyElement.UseTopDownInitialization && IsDictionaryLikeTypeName(propertyElement.ClrPropertyTypeName))
        {
            return false;
        }

        // The bound flag proves a scalar setter; collection-sounding CLR names cannot override it.
        var isCollection = !propertyElement.UseTopDownInitialization && !ShouldAssignPropertyElementDirectly(propertyElement) &&
            (propertyElement.IsCollectionAdd || IsCollectionLikeTypeName(propertyElement.ClrPropertyTypeName));
        if (!isCollection && propertyElement.ObjectValues.Length != 1)
            return false;

        var hasOrdinaryValue = false;
        foreach (var child in propertyElement.ObjectValues)
            hasOrdinaryValue |= CanAttachBeforeEndInit(child);
        if (!hasOrdinaryValue)
            return false;

        var targetTypeName = isCollection
            ? CodeGenUtilities.GetCollectionElementTypeName(propertyElement.ClrPropertyTypeName)
            : propertyElement.ClrPropertyTypeName;
        foreach (var child in propertyElement.ObjectValues)
        {
            void Attach(string variable)
            {
                if (dependencyProperty is not null)
                {
                    Builder.AppendLine(MemberIndent + "    ((global::System.Windows.DependencyObject)" + instanceVariable +
                        ").SetValue(" + dependencyProperty + ", " + variable + ");");
                    return;
                }
                var value = BuildChildValueExpression(child, variable, targetTypeName, instanceVariable);
                Builder.AppendLine(MemberIndent + "    " + PropertyElementReceiver(propertyElement, instanceVariable) + "." + propertyElement.PropertyName +
                    (isCollection ? ".Add(" + value + ");" : " = " + value + ";"));
            }

            // Assignment follows the child's initialization policy, independently of
            // parent usability or logical ownership. Supplied values stay fully constructed.
            var attachBeforeEndInit = CanAttachBeforeEndInit(child);
            var attachTopDown = attachBeforeEndInit && child.UseTopDownInitialization;
            var childVariable = EmitChildObjectCreation(child, ambientStyleTargetTypeExpression,
                suppressNamedFieldRegistration, attachTopDown ? Attach : null,
                attachBeforeEndInit && !attachTopDown ? Attach : null);
            if (!attachBeforeEndInit)
                Attach(childVariable);
        }

        return true;
    }

    private static bool CanAttachBeforeEndInit(ResolvedObjectNode child) =>
        !child.HasSemantic(ResolvedObjectNodeSemanticFlags.IsProvidedValue) &&
        !child.HasSemantic(ResolvedObjectNodeSemanticFlags.IsMarkupExtension) &&
        !child.IsBindingObjectNode && !XamlArrayRegistry.IsXamlArray(child);

    private void EmitEventSubscriptions(ResolvedObjectNode node, string instanceVariable)
    {
        foreach (var subscription in node.EventSubscriptions)
        {
            if (string.IsNullOrWhiteSpace(subscription.HandlerMethodName))
                continue;

            string line;
            if (subscription.Kind == ResolvedEventSubscriptionKind.RoutedEvent &&
                !string.IsNullOrWhiteSpace(subscription.RoutedEventOwnerTypeName) &&
                !string.IsNullOrWhiteSpace(subscription.RoutedEventFieldName))
            {
                var handlerTypeName = string.IsNullOrWhiteSpace(subscription.RoutedEventHandlerTypeName)
                    ? "global::System.Windows.RoutedEventHandler"
                    : CodeGenUtilities.QualifyType(subscription.RoutedEventHandlerTypeName);
                line = MemberIndent + "    " +
                    instanceVariable +
                    ".AddHandler(" +
                    CodeGenUtilities.QualifyType(subscription.RoutedEventOwnerTypeName) +
                    "." + subscription.RoutedEventFieldName +
                    ", new " + handlerTypeName + "(this." +
                    subscription.HandlerMethodName + "));";
            }
            else
            {
                line = MemberIndent + "    " +
                    instanceVariable +
                    "." + subscription.EventName +
                    " += this." + subscription.HandlerMethodName + ";";
            }

            _deferredEventSubscriptions.Add(line);
        }
    }

    public void EmitDeferredEventSubscriptions()
    {
        foreach (var line in _deferredEventSubscriptions)
            Builder.AppendLine(line);
        _deferredEventSubscriptions.Clear();
    }

    private void EmitChildNodes(
        ResolvedObjectNode node,
        string instanceVariable,
        string? ambientStyleTargetTypeExpression,
        bool suppressNamedFieldRegistration)
    {
        if (node.Children.IsDefaultOrEmpty)
        {
            return;
        }

        var contentProperty = node.ContentPropertyName;
        foreach (var child in node.Children)
        {
            if (!string.IsNullOrWhiteSpace(contentProperty) &&
                contentProperty.Equals("VisualTree", StringComparison.Ordinal))
            {
                var visualTreeFactory = EmitFrameworkElementFactoryTree(child);
                Builder.AppendLine(
                    MemberIndent + "    " +
                    instanceVariable + ".VisualTree = " + visualTreeFactory + ";");
                continue;
            }

            // Match the object writer's two ordinary-child phases without assigning
            // markup extensions or supplied values before their construction completes.
            var attachBeforeEndInit = CanAttachBeforeEndInit(child) &&
                node.ChildAttachmentMode is ResolvedChildAttachmentMode.Content or
                    ResolvedChildAttachmentMode.ChildrenCollection or ResolvedChildAttachmentMode.ItemsCollection or
                    ResolvedChildAttachmentMode.DirectAdd;
            var attachTopDown = attachBeforeEndInit && child.UseTopDownInitialization;
            void Attach(string variable) => AttachChild(node, instanceVariable, child, variable);
            var childVariable = EmitChildObjectCreation(
                child,
                ambientStyleTargetTypeExpression,
                suppressNamedFieldRegistration,
                attachTopDown ? Attach : null,
                attachBeforeEndInit && !attachTopDown ? Attach : null);
            if (!attachBeforeEndInit)
                Attach(childVariable);
        }
    }

    private string EmitChildObjectCreation(
        ResolvedObjectNode child,
        string? ambientStyleTargetTypeExpression,
        bool suppressNamedFieldRegistration,
        Action<string>? attachBeforeInitialization = null,
        Action<string>? attachAfterProperties = null)
    {
        var localVariable = "__node" + _localCounter.ToString(CultureInfo.InvariantCulture);
        _localCounter++;

        if (XamlArrayRegistry.IsXamlArray(child))
        {
            var arrayItems = new List<string>(child.Children.Length);
            foreach (var arrayChild in child.Children)
            {
                arrayItems.Add(EmitChildObjectCreation(
                    arrayChild,
                    ambientStyleTargetTypeExpression,
                    suppressNamedFieldRegistration));
            }

            var elementTypeName = string.IsNullOrWhiteSpace(child.ContentPropertyTypeName)
                ? "object"
                : CodeGenUtilities.QualifyType(child.ContentPropertyTypeName);
            var arrayExpression = arrayItems.Count == 0
                ? "new " + elementTypeName + "[0]"
                : "new " + elementTypeName + "[] { " + string.Join(", ", arrayItems) + " }";
            Builder.AppendLine(MemberIndent + "    var " + localVariable + " = " + arrayExpression + ";");
            return localVariable;
        }

        if (child.HasSemantic(ResolvedObjectNodeSemanticFlags.IsProvidedValue))
        {
            Builder.AppendLine(MemberIndent + "    " + CodeGenUtilities.QualifyType(child.TypeName) + " " + localVariable + " = " + child.FactoryExpression + ";");
            EmitNamedFieldAssignment(child, localVariable, suppressNamedFieldRegistration);
            return localVariable;
        }

        var creationExpression = !string.IsNullOrWhiteSpace(child.FactoryExpression)
            ? child.FactoryExpression
            : "new " + CodeGenUtilities.QualifyType(child.TypeName) + "()";

        Builder.AppendLine(MemberIndent + "    var " + localVariable + " = " + creationExpression + ";");
        var initVariable = localVariable + "Init";
        Builder.AppendLine(MemberIndent + "    var " + initVariable + " = (object)" + localVariable + " as global::System.ComponentModel.ISupportInitialize;");
        Builder.AppendLine(MemberIndent + "    " + initVariable + "?.BeginInit();");
        Builder.AppendLine(MemberIndent + "    __WXSG_SetUriContext(" + localVariable + ", __wxsg_document_uri);");
        attachBeforeInitialization?.Invoke(localVariable);
        EmitNodeInitialization(
            child,
            localVariable,
            ambientStyleTargetTypeExpression,
            suppressNamedFieldRegistration);
        attachAfterProperties?.Invoke(localVariable);
        Builder.AppendLine(MemberIndent + "    " + initVariable + "?.EndInit();");
        return localVariable;
    }

    private static bool CreatesNestedNameScope(ResolvedObjectNode node) =>
        node.HasSemantic(ResolvedObjectNodeSemanticFlags.CreatesNameScope);

    private void AttachChild(
        ResolvedObjectNode parent,
        string parentVariable,
        ResolvedObjectNode child,
        string childVariable)
    {
        var contentProperty = parent.ContentPropertyName;
        if (string.IsNullOrWhiteSpace(contentProperty))
        {
            if (IsDictionaryLikeTypeName(parent.TypeName))
            {
                var keyExpression = BuildDictionaryKeyExpression("Resources", child, childVariable);
                Builder.AppendLine(
                    MemberIndent + "    " +
                    parentVariable + ".Add(" + keyExpression + ", " + childVariable + ");");
            }

            return;
        }

        if (contentProperty.Equals("VisualTree", StringComparison.Ordinal))
        {
            var visualTreeFactory = EmitFrameworkElementFactoryTree(child);
            Builder.AppendLine(
                MemberIndent + "    " +
                parentVariable + "." + contentProperty + " = " + visualTreeFactory + ";");
            return;
        }

        switch (parent.ChildAttachmentMode)
        {
            case ResolvedChildAttachmentMode.Content:
                var dependencyPropertyExpression = BuildBoundDependencyPropertyExpression(parent.ContentPropertyPayload);
                var contentValue = childVariable;
                var evaluateMarkup = !child.HasSemantic(ResolvedObjectNodeSemanticFlags.IsProvidedValue) &&
                    child.HasSemantic(ResolvedObjectNodeSemanticFlags.IsMarkupExtension);
                if (evaluateMarkup)
                {
                    var targetProperty = dependencyPropertyExpression ?? GetContentPropertyMetadata(parent);
                    contentValue = "__provided" + _localCounter++;
                    // The original extension has completed EndInit. Its single result is
                    // opaque, including null, another extension or a binding object.
                    Builder.AppendLine(MemberIndent + "    var " + contentValue +
                        " = ((global::System.Windows.Markup.MarkupExtension)" + childVariable +
                        ").ProvideValue(new __WxsgContentServiceProvider(" + parentVariable + ", " +
                        targetProperty + ", this, __wxsg_document_uri));");
                }
                if (dependencyPropertyExpression is not null)
                {
                    Builder.AppendLine(
                        MemberIndent + "    ((global::System.Windows.DependencyObject)" +
                        parentVariable + ").SetValue(" + dependencyPropertyExpression + ", " + contentValue + ");");
                    return;
                }
                var clrValue = evaluateMarkup
                    ? "(" + CodeGenUtilities.QualifyType(parent.ContentPropertyTypeName ?? "object") + ")" + contentValue
                    : contentValue;
                Builder.AppendLine(
                    MemberIndent + "    " +
                    parentVariable + "." + contentProperty + " = " + clrValue + ";");
                return;
            case ResolvedChildAttachmentMode.ChildrenCollection:
            case ResolvedChildAttachmentMode.ItemsCollection:
            case ResolvedChildAttachmentMode.DirectAdd:
                // When attaching a BindingBase (Binding, MultiBinding, PriorityBinding) to a
                // property that is not a BindingCollection (MultiBinding.Bindings), use SetBinding.
                if (CodeGenUtilities.IsBindingBaseTypeName(child.TypeName) &&
                    !contentProperty.Equals("Bindings", StringComparison.Ordinal))
                {
                    Builder.AppendLine(
                        MemberIndent + "    global::System.Windows.Data.BindingOperations.SetBinding(" +
                        parentVariable + ", " +
                        CodeGenUtilities.QualifyType(parent.TypeName) + "." + contentProperty + "Property, " +
                        childVariable + ");");
                    return;
                }

                // When a MarkupExtension that is not a BindingBase is added to a
                // BindingCollection (i.e. MultiBinding.Bindings), call ProvideValue so
                // the extension can return the Binding it wraps.
                var addExpression = childVariable;
                if (contentProperty.Equals("Bindings", StringComparison.Ordinal) &&
                    child.HasSemantic(ResolvedObjectNodeSemanticFlags.IsMarkupExtension) &&
                    !CodeGenUtilities.IsBindingBaseTypeName(child.TypeName))
                {
                    addExpression = "(global::System.Windows.Data.BindingBase)" +
                                    "__WXSG_EvaluateMarkupExtension(" + childVariable + ")";
                }
                Builder.AppendLine(
                    MemberIndent + "    " +
                    parentVariable + "." + contentProperty + ".Add(" + addExpression + ");");
                return;
            case ResolvedChildAttachmentMode.DictionaryAdd:
                var keyExpression = BuildDictionaryKeyExpression(contentProperty, child, childVariable);
                var dictionaryTarget = contentProperty == "__self"
                    ? parentVariable
                    : parentVariable + "." + contentProperty;
                Builder.AppendLine(
                    MemberIndent + "    " +
                    dictionaryTarget + ".Add(" + keyExpression + ", " + childVariable + ");");
                return;
            default:
                return;
        }
    }

    private string EmitFrameworkElementFactoryTree(ResolvedObjectNode node)
    {
        var localVariable = "__fef" + _localCounter.ToString(CultureInfo.InvariantCulture);
        _localCounter++;

        Builder.AppendLine(
            MemberIndent + "    var " + localVariable + " = new global::System.Windows.FrameworkElementFactory(typeof(" +
            CodeGenUtilities.QualifyType(node.TypeName) + "));");

        if (!string.IsNullOrWhiteSpace(node.Name))
        {
            Builder.AppendLine(
                MemberIndent + "    " + localVariable + ".Name = " +
                CodeGenUtilities.EscapeStringLiteral(node.Name) + ";");
        }

        EmitFrameworkElementFactoryPropertyAssignments(node, localVariable);
        foreach (var property in node.PropertyElementAssignments)
            if (property.IsScalarText && property.ScalarValue is { })
                EmitFrameworkElementFactoryPropertyAssignments(node, localVariable,
                    ImmutableArray.Create(CreateScalarAssignment(property)), useBoundProperty: true);

        foreach (var child in node.Children)
        {
            var childFactory = EmitFrameworkElementFactoryTree(child);
            Builder.AppendLine(
                MemberIndent + "    " + localVariable + ".AppendChild(" + childFactory + ");");
        }

        return localVariable;
    }

    private void EmitFrameworkElementFactoryPropertyAssignments(ResolvedObjectNode node, string factoryVariable,
        ImmutableArray<ResolvedPropertyAssignment> assignments = default, bool useBoundProperty = false)
    {
        foreach (var assignment in assignments.IsDefault ? node.PropertyAssignments : assignments)
        {
            if (assignment.ValueKind == ResolvedValueKind.Binding)
            {
                EmitFrameworkElementFactoryBindingAssignment(assignment, factoryVariable);
                continue;
            }

            if (assignment.ValueKind == ResolvedValueKind.TemplateBinding)
            {
                EmitFrameworkElementFactoryTemplateBindingAssignment(assignment, factoryVariable);
                continue;
            }

            var ownerTypeForDp = assignment.GetFrameworkPropertyOwnerTypeName(WpfFrameworkId) ??
                                  assignment.ClrPropertyOwnerTypeName ??
                                  node.TypeName;
            string? dependencyPropertyExpression;
            var dpRequiresRuntimeLookup = false;
            if (assignment.FrameworkPayload is { UsePropertyFieldForAssignment: true } fieldPayload &&
                fieldPayload.IsFramework(WpfFrameworkId))
            {
                dependencyPropertyExpression = BuildBoundDependencyPropertyExpression(fieldPayload);
            }
            else if (useBoundProperty)
            {
                var field = assignment.GetFrameworkPropertyFieldName(WpfFrameworkId);
                dependencyPropertyExpression = field is null ? null : CodeGenUtilities.QualifyType(ownerTypeForDp) + "." + field;
            }
            else
            {
                dependencyPropertyExpression = TryBuildDependencyPropertyExpression(
                    ownerTypeForDp, assignment.PropertyName, out dpRequiresRuntimeLookup);
            }

            if (dependencyPropertyExpression is null)
            {
                continue;
            }

            // Custom markup extensions inside a FrameworkElementFactory must be passed as
            // MarkupExtension instances â€” not their ProvideValue() results â€” because
            // FrameworkElementFactory.SetValue() rejects Visual/ContentElement values.
            // WPF defers ProvideValue to template-instantiation time when it sees a MarkupExtension.
            if (assignment.ValueKind != ResolvedValueKind.ProvidedValue &&
                assignment.ValueKind != ResolvedValueKind.LiteralText &&
                CodeGenUtilities.TryUnquote(assignment.ValueExpression, out var fefUmeLiteral) &&
                fefUmeLiteral.Length > 0 && fefUmeLiteral[0] == '\x1e' &&
                CodeGenUtilities.TryParseUnknownMarkupExtensionEncoding(fefUmeLiteral, out var fefUme))
            {
                var fefUmeExpr =
                    "__WXSG_CreateUnknownMarkupExtensionForFef(" +
                    CodeGenUtilities.EscapeStringLiteral(fefUme.NsUri) + ", " +
                    CodeGenUtilities.EscapeStringLiteral(fefUme.LocalName) + ", " +
                    CodeGenUtilities.BuildStringArrayExpression(fefUme.PositionalArgs) + ", " +
                    CodeGenUtilities.BuildStringArrayExpression(fefUme.NamedArgKeys) + ", " +
                    CodeGenUtilities.BuildStringArrayExpression(fefUme.NamedArgValues) + ", " + (fefUme.ExactType ? "true" : "false") + ")";
                if (dpRequiresRuntimeLookup)
                {
                    var dpVarName = "__dp_" + _localCounter++;
                    Builder.AppendLine(MemberIndent + "    { var " + dpVarName + " = " + dependencyPropertyExpression + ";");
                    Builder.AppendLine(MemberIndent + "    if (" + dpVarName + " != null) " + factoryVariable + ".SetValue(" + dpVarName + ", " + fefUmeExpr + "); }");
                }
                else
                {
                    Builder.AppendLine(MemberIndent + "    " + factoryVariable + ".SetValue(" + dependencyPropertyExpression + ", " + fefUmeExpr + ");");
                }
                continue;
            }

            var assignmentTargetTypeName = assignment.FrameworkPayload is { } valuePayload && valuePayload.IsFramework(WpfFrameworkId) &&
                valuePayload.PropertyValueTypeName is { } valueType ? valueType :
                CodeGenUtilities.ResolveFrameworkElementFactoryPropertyTypeName(ownerTypeForDp, assignment.PropertyName, assignment.ClrPropertyTypeName);
            var convertedValue = assignment.ValueKind == ResolvedValueKind.ProvidedValue
                ? "__WXSG_PrepareTemplateStaticValue((object)(" + assignment.ValueExpression + "), () => (object)(" +
                  assignment.ValueExpression + "), " +
                  CodeGenUtilities.EscapeStringLiteral(ViewModel.Document.FilePath + "(" +
                      assignment.Line.ToString(CultureInfo.InvariantCulture) + "," +
                      assignment.Column.ToString(CultureInfo.InvariantCulture) + "): " + assignment.PropertyName) + ")"
                : ConvertValueExpression(assignment.ValueExpression, assignmentTargetTypeName, "null", assignment.FrameworkPayload, assignment.ValueKind);

            if (dpRequiresRuntimeLookup)
            {
                // The DP field existence cannot be verified at generator time â€” guard with null check.
                var dpVarName = "__dp_" + _localCounter++;
                Builder.AppendLine(MemberIndent + "    { var " + dpVarName + " = " + dependencyPropertyExpression + ";");
                Builder.AppendLine(MemberIndent + "    if (" + dpVarName + " != null) " + factoryVariable + ".SetValue(" + dpVarName + ", " + convertedValue + "); }");
            }
            else
            {
                Builder.AppendLine(
                    MemberIndent + "    " + factoryVariable + ".SetValue(" + dependencyPropertyExpression + ", " + convertedValue + ");");
            };
        }
    }

    private void EmitFrameworkElementFactoryBindingAssignment(
        ResolvedPropertyAssignment assignment,
        string factoryVariable)
    {
        if (assignment.PreserveBindingValue)
        {
            RegisterPreservedBinding(assignment);
            var owner = assignment.GetFrameworkPropertyOwnerTypeName(WpfFrameworkId) ?? assignment.ClrPropertyOwnerTypeName;
            var property = BuildBoundDependencyPropertyExpression(assignment.FrameworkPayload) ??
                CodeGenUtilities.QualifyType(owner) + "." + assignment.PropertyName + "Property";
            Builder.AppendLine(MemberIndent + "    " + factoryVariable + ".SetBinding(" +
                property + ", " + assignment.ValueExpression + ");");
            return;
        }
        if (!CodeGenUtilities.MarkupParser.TryParseMarkupExtension(assignment.ValueExpression, out var info))
        {
            return;
        }

        var dependencyPropertyExpression = BuildBoundDependencyPropertyExpression(assignment.FrameworkPayload) ??
            TryBuildDependencyPropertyExpression(
                assignment.GetFrameworkPropertyOwnerTypeName(WpfFrameworkId) ?? assignment.ClrPropertyOwnerTypeName,
                assignment.PropertyName, out _);
        if (dependencyPropertyExpression is null)
        {
            return;
        }

        var bindingCtor = BuildBindingExpression(info, "this", assignment.FrameworkPayload);

        Builder.AppendLine(
            MemberIndent + "    " + factoryVariable + ".SetBinding(" + dependencyPropertyExpression + ", " + bindingCtor + ");");
    }

    private void EmitFrameworkElementFactoryTemplateBindingAssignment(
        ResolvedPropertyAssignment assignment,
        string factoryVariable)
    {
        if (!CodeGenUtilities.MarkupParser.TryParseMarkupExtension(assignment.ValueExpression, out var info))
        {
            return;
        }

        var dependencyPropertyExpression = BuildBoundDependencyPropertyExpression(assignment.FrameworkPayload) ??
            TryBuildDependencyPropertyExpression(
                assignment.GetFrameworkPropertyOwnerTypeName(WpfFrameworkId) ?? assignment.ClrPropertyOwnerTypeName,
                assignment.PropertyName, out _);
        if (dependencyPropertyExpression is null)
        {
            return;
        }

        // {TemplateBinding PropertyName} â€” positional arg is the source property name
        string? sourcePropName = null;
        if (info.PositionalArguments.Length > 0)
        {
            sourcePropName = info.PositionalArguments[0];
        }
        else
        {
            info.NamedArguments.TryGetValue("Property", out sourcePropName);
        }

        var pathLiteral = string.IsNullOrEmpty(sourcePropName)
            ? string.Empty
            : "\"" + sourcePropName!.Replace("\\", "\\\\").Replace("\"", "\\\"") + "\"";

        var bindingCtor = string.IsNullOrEmpty(pathLiteral)
            ? "new global::System.Windows.Data.Binding()"
            : "new global::System.Windows.Data.Binding(" + pathLiteral + ")";
        bindingCtor += " { RelativeSource = global::System.Windows.Data.RelativeSource.TemplatedParent }";

        Builder.AppendLine(
            MemberIndent + "    " + factoryVariable + ".SetBinding(" + dependencyPropertyExpression + ", " + bindingCtor + ");");
    }

    private string GetContentPropertyMetadata(ResolvedObjectNode parent) =>
        GetClrPropertyMetadata(parent.TypeName, parent.ContentPropertyName!, parent.ContentPropertyTypeName ?? "object");

    private string GetClrPropertyMetadata(string receiverType, string property, string valueType)
    {
        var receiver = CodeGenUtilities.QualifyType(receiverType);
        var propertyType = CodeGenUtilities.QualifyType(valueType);
        foreach (var existing in _contentPropertyMetadata)
            if (existing.Receiver == receiver && existing.Property == property && existing.PropertyType == propertyType)
                return existing.Field;

        var field = "__wxsg_content_property_" + _contentPropertyMetadata.Count.ToString(CultureInfo.InvariantCulture);
        _contentPropertyMetadata.Add((receiver, property, propertyType, field));
        return field;
    }

    private string GetStaticSetterMetadata(ResolvedPropertyValueTarget target)
    {
        var lookup = CodeGenUtilities.QualifyType(target.LookupTypeName);
        var targetType = CodeGenUtilities.QualifyType(target.SetterTargetTypeName
            ?? throw new InvalidOperationException("A static setter requires its exact target parameter type."));
        var valueType = CodeGenUtilities.QualifyType(target.ValueTypeName);
        foreach (var existing in _staticSetterMetadata)
            if (existing.Lookup == lookup && existing.Method == target.MemberName &&
                existing.TargetType == targetType && existing.ValueType == valueType) return existing.Field;

        var field = "__wxsg_static_setter_" + _staticSetterMetadata.Count.ToString(CultureInfo.InvariantCulture);
        _staticSetterMetadata.Add((lookup, target.MemberName, targetType, valueType, field));
        return field;
    }
    public void EmitContentPropertyMetadataFields()
    {
        // Cache exact native metadata. Explicit CLR object results also use its
        // native setter invocation; implicit content keeps its existing typed path.
        foreach (var target in _contentPropertyMetadata)
        {
            Builder.AppendLine(MemberIndent + "private static readonly global::System.Reflection.PropertyInfo " +
                target.Field + " = typeof(" + target.Receiver + ").GetProperty(nameof(" + target.Receiver + "." +
                CodeGenUtilities.EscapeIdentifier(target.Property) + "), " +
                "global::System.Reflection.BindingFlags.Instance | global::System.Reflection.BindingFlags.Public | global::System.Reflection.BindingFlags.NonPublic, " +
                "binder: null, returnType: typeof(" + target.PropertyType + "), types: global::System.Type.EmptyTypes, modifiers: null)" +
                " ?? throw new global::System.InvalidOperationException(" +
                CodeGenUtilities.EscapeStringLiteral("Cannot resolve bound content property " + target.Receiver + "." + target.Property) + ");");
        }
        foreach (var target in _staticSetterMetadata)
        {
            Builder.AppendLine(MemberIndent + "private static readonly global::System.Reflection.MethodInfo " +
                target.Field + " = typeof(" + target.Lookup + ").GetMethod(nameof(" + target.Lookup + "." +
                CodeGenUtilities.EscapeIdentifier(target.Method) + "), genericParameterCount: 0, " +
                "bindingAttr: global::System.Reflection.BindingFlags.Static | global::System.Reflection.BindingFlags.Public | global::System.Reflection.BindingFlags.NonPublic | global::System.Reflection.BindingFlags.FlattenHierarchy, " +
                "binder: null, types: new global::System.Type[] { typeof(" + target.TargetType + "), typeof(" + target.ValueType + ") }, modifiers: null)" +
                " ?? throw new global::System.InvalidOperationException(" +
                CodeGenUtilities.EscapeStringLiteral("Cannot resolve bound static setter " + target.Lookup + "." + target.Method) + ");");
        }
        if (_contentPropertyMetadata.Count > 0 || _staticSetterMetadata.Count > 0) Builder.AppendLine();
    }
    private static string? BuildBoundDependencyPropertyExpression(ResolvedFrameworkPropertyPayload? payload)
    {
        return payload is not null && payload.IsFramework(WpfFrameworkId) &&
            !string.IsNullOrWhiteSpace(payload.PropertyOwnerTypeName) &&
            !string.IsNullOrWhiteSpace(payload.PropertyFieldName)
                ? CodeGenUtilities.QualifyType(payload.PropertyOwnerTypeName) + "." + payload.PropertyFieldName
                : null;
    }

    /// <summary>
    /// Returns the compile-time DP expression (e.g. "Ns.Type.PropProperty") when the DP
    /// backing field is confirmed to exist at generator time, null when it is confirmed to NOT
    /// exist, or a runtime-reflection expression when the type is not loaded in the generator
    /// process (so we fall back to a safe runtime lookup).
    /// The out param <paramref name="requiresRuntimeLookup"/> is set when the returned string
    /// is a runtime-reflection snippet rather than a direct field access.
    /// </summary>
    private static string? TryBuildDependencyPropertyExpression(
        string? ownerTypeName,
        string propertyName,
        out bool requiresRuntimeLookup)
    {
        requiresRuntimeLookup = false;
        if (string.IsNullOrWhiteSpace(ownerTypeName) || string.IsNullOrWhiteSpace(propertyName))
        {
            return null;
        }

        var runtimeType = CodeGenUtilities.ResolveRuntimeType(ownerTypeName);
        if (runtimeType is not null)
        {
            // Type is available at generator time â€” do a definitive check.
            var dpField = runtimeType.GetField(propertyName + "Property",
                System.Reflection.BindingFlags.Public | System.Reflection.BindingFlags.Static | System.Reflection.BindingFlags.FlattenHierarchy);
            if (dpField is null)
            {
                // Confirmed non-DP property â€” skip.
                return null;
            }
            return CodeGenUtilities.QualifyType(ownerTypeName) + "." + propertyName + "Property";
        }

        // Type not available at generator time (e.g. it is defined in the project being compiled).
        // Emit a runtime reflection lookup so we don't generate a compile error if the property
        // turns out to be a plain CLR property.
        requiresRuntimeLookup = true;
        return "(global::System.Windows.DependencyProperty?)typeof(" +
               CodeGenUtilities.QualifyType(ownerTypeName) + ").GetField(\"" + propertyName + "Property\", " +
               "global::System.Reflection.BindingFlags.Public | global::System.Reflection.BindingFlags.Static | global::System.Reflection.BindingFlags.FlattenHierarchy)?.GetValue(null)";
    }

    private static string BuildDictionaryKeyExpression(
        string? parentPropertyName,
        ResolvedObjectNode child,
        string childVariable)
    {
        if (!string.IsNullOrWhiteSpace(child.KeyExpression))
        {
            return child.KeyExpression;
        }

        if (string.Equals(parentPropertyName, "Resources", StringComparison.Ordinal) &&
            string.Equals(child.TypeName.Replace("global::", string.Empty), "System.Windows.Style", StringComparison.Ordinal))
        {
            return childVariable + ".TargetType";
        }

        // DataTemplate and HierarchicalDataTemplate without an explicit x:Key use
        // DataTemplateKey(DataType) as their implicit ResourceDictionary key so that
        // WPF's implicit data template lookup (which searches for DataTemplateKey) works.
        var childTypeName = child.TypeName.Replace("global::", string.Empty);
        if (childTypeName is "System.Windows.DataTemplate" or "System.Windows.HierarchicalDataTemplate")
        {
            return "new global::System.Windows.DataTemplateKey(" + childVariable + ".DataType)";
        }

        return AsFallbackDictionaryKey(child);
    }

    private static string BuildChildValueExpression(
        ResolvedObjectNode child,
        string childVariable,
        string? targetTypeName,
        string? scopeExpression)
    {
        if (child.HasSemantic(ResolvedObjectNodeSemanticFlags.IsProvidedValue)) return childVariable;

        if (string.IsNullOrWhiteSpace(targetTypeName))
        {
            return childVariable;
        }

        if (!child.HasSemantic(ResolvedObjectNodeSemanticFlags.IsMarkupExtension))
        {
            return childVariable;
        }

        if (scopeExpression is null)
        {
            scopeExpression = "global::System.Windows.Application.Current";
        }

        return "(" + CodeGenUtilities.QualifyType(targetTypeName) + ")__WXSG_EvaluateMarkupExtension(" + childVariable + ")";
    }

    private static bool ShouldAssignPropertyElementDirectly(ResolvedPropertyElementAssignment propertyElement)
    {
        if (propertyElement.ObjectValues.Length != 1)
        {
            return false;
        }

        return propertyElement.PropertyName.Equals("ItemsSource", StringComparison.Ordinal);
    }

    private static bool IsCollectionLikeTypeName(string? typeName)
    {
        if (string.IsNullOrWhiteSpace(typeName))
        {
            return false;
        }

        var normalized = typeName.Replace("global::", string.Empty);
        return normalized.Contains("ICollection", StringComparison.Ordinal) ||
               normalized.Contains("IList", StringComparison.Ordinal) ||
               normalized.Contains("Collection", StringComparison.Ordinal) ||
               normalized.Contains("List", StringComparison.Ordinal);
    }

    private static bool IsDictionaryLikeTypeName(string? typeName)
    {
        if (string.IsNullOrWhiteSpace(typeName))
        {
            return false;
        }

        var normalized = typeName.Replace("global::", string.Empty);
        return normalized.Contains("IDictionary", StringComparison.Ordinal) ||
               normalized.EndsWith("Dictionary", StringComparison.Ordinal) ||
               normalized.EndsWith("Dictionary`1", StringComparison.Ordinal) ||
               normalized.EndsWith("Dictionary`2", StringComparison.Ordinal);
    }

    private static bool AllObjectValuesAreResourceDictionaries(ImmutableArray<ResolvedObjectNode> objectValues)
    {
        foreach (var objectValue in objectValues)
        {
            if (!string.Equals(
                    objectValue.TypeName.Replace("global::", string.Empty),
                    "System.Windows.ResourceDictionary",
                    StringComparison.Ordinal))
            {
                return false;
            }
        }

        return objectValues.Length > 0;
    }

    private static string AsFallbackDictionaryKey(ResolvedObjectNode child)
    {
        if (!string.IsNullOrWhiteSpace(child.Name))
        {
            return "\"" + child.Name + "\"";
        }

        return "\"" + child.TypeName.Replace("\"", "\\\"") + "\"";
    }
}
