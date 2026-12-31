using System;
using System.Collections.Immutable;
using System.Globalization;
using System.Linq;
using System.Text;
using Microsoft.CodeAnalysis;
using Microsoft.CodeAnalysis.CSharp;
using Microsoft.CodeAnalysis.CSharp.Syntax;
using XamlToCSharpGenerator.Core.Models;
using TypedXaml.Wpf.Core.Binding;
using TypedXaml.Wpf.Core.Emission;

namespace TypedXaml.Wpf.Core.Native;

/// <summary>Emits compiler-owned binding factories without constructing the native view.</summary>
internal static class WpfNativeBindingEmitter
{
    private const string BindingType = "global::System.Windows.Data.Binding";
    private const string MultiBindingType = "global::System.Windows.Data.MultiBinding";

    private const string BindingParameter = "__wxsgBinding";

    internal readonly record struct MarkupBinding(string BaseType, ImmutableArray<string> Statements,
        WpfNativeBindingSupport Support = WpfNativeBindingSupport.None, bool InlineReader = false);

    internal static string ExtensionTypeName(string name, string baseType)
        => name + (baseType == MultiBindingType ? "MultiExtension" : "Extension");

    internal static string OwningViewSourceExtensionTypeName(string name) => name + "OwningViewSourceExtension";

    // Native XAML applies the compiler's binding initialization to the object created by BAML.
    internal static bool TryLower(string valueExpression, CSharpParseOptions? parseOptions, PropertyDescriptorEmitter.SharedScope? shared,
        out MarkupBinding binding)
    {
        binding = default;
        var syntax = SyntaxFactory.ParseExpression(valueExpression, options: parseOptions);
        if (syntax.ContainsDiagnostics)
            return false;
        if (TryLowerBindingFactory(syntax, shared?.Owner, out binding))
            return true;
        if (syntax is not ObjectCreationExpressionSyntax creation)
            return false;

        var type = creation.Type.ToString();
        if (type is not (BindingType or MultiBindingType))
            return false;
        if (type == BindingType && shared is { CanReadOutsideView: true } &&
            TryLowerReader(creation, shared.Owner, out binding))
            return true;
        var statements = ImmutableArray.CreateBuilder<string>();
        if (creation.ArgumentList is { Arguments.Count: > 0 } arguments)
        {
            if (type != BindingType || arguments.Arguments.Count != 1 ||
                arguments.Arguments[0].Expression is not LiteralExpressionSyntax path ||
                !path.IsKind(SyntaxKind.StringLiteralExpression))
                return false;

            statements.Add(BindingParameter + ".Path = new global::System.Windows.PropertyPath(" + path + ", (object[])null);");
        }

        if (creation.Initializer is { } initializer)
        {
            foreach (var expression in initializer.Expressions)
            {
                if (expression is not AssignmentExpressionSyntax { Left: IdentifierNameSyntax member } assignment ||
                    !assignment.IsKind(SyntaxKind.SimpleAssignmentExpression))
                    return false;

                if (assignment.Right is InitializerExpressionSyntax collection)
                {
                    if (type != MultiBindingType || member.Identifier.ValueText != "Bindings" ||
                        !collection.IsKind(SyntaxKind.CollectionInitializerExpression))
                        return false;

                    foreach (var item in collection.Expressions)
                        statements.Add(BindingParameter + ".Bindings.Add(" + item + ");");
                }
                else
                {
                    statements.Add(BindingParameter + "." + member + " = " + assignment.Right + ";");
                }
            }
        }

        binding = new MarkupBinding(type, statements.ToImmutable());
        return true;
    }

    // Keep the actual getter and its #line trivia at the authored site, but
    // compile the repeated WPF path and descriptor setup once per assembly.
    private static bool TryLowerReader(ObjectCreationExpressionSyntax creation, string owner, out MarkupBinding binding)
    {
        binding = default;
        if (creation.ArgumentList != null || creation.Initializer?.Expressions is not { Count: 2 } assignments ||
            assignments[0] is not AssignmentExpressionSyntax mode || !mode.IsKind(SyntaxKind.SimpleAssignmentExpression) ||
            mode.Left.ToString() != "Mode")
            return false;

        const string prefix = "global::System.Windows.Data.BindingMode.";
        var modeValue = mode.Right.ToString();
        if (modeValue is not (prefix + "OneWay" or prefix + "Default" or prefix + "OneTime") ||
            assignments[1] is not AssignmentExpressionSyntax path || !path.IsKind(SyntaxKind.SimpleAssignmentExpression) ||
            path.Left.ToString() != "Path" ||
            path.Right is not ObjectCreationExpressionSyntax { Initializer: null } propertyPath ||
            propertyPath.Type.ToString() != "global::System.Windows.PropertyPath" ||
            propertyPath.ArgumentList?.Arguments is not { Count: 2 } parameters || parameters[0].ToString() != "\"(0)\"" ||
            parameters[1].Expression is not ObjectCreationExpressionSyntax { Initializer: null } descriptor ||
            descriptor.Type is not QualifiedNameSyntax { Right: GenericNameSyntax generic } name ||
            name.Left.ToString() != owner || generic.Identifier.ValueText != "__WXSG_ObservedProperty" ||
            descriptor.ArgumentList?.Arguments is not { Count: 3 } args ||
            args[0].Expression is not LiteralExpressionSyntax || args[2].NameColon?.Name.Identifier.ValueText != "location" ||
            args[2].Expression is not LiteralExpressionSyntax ||
            args[1].Expression is not SimpleLambdaExpressionSyntax
                { Body: MemberAccessExpressionSyntax { Expression: IdentifierNameSyntax source } } lambda ||
            source.Identifier.ValueText != lambda.Parameter.Identifier.ValueText)
            return false;

        var modeArgument = modeValue == prefix + "OneWay" ? "" : ", mode: " + modeValue;
        binding = new MarkupBinding(BindingType, ImmutableArray.Create(owner + ".Read" + generic.TypeArgumentList +
            "(" + BindingParameter + ", " + args + modeArgument + ");"), InlineReader: true);
        return true;
    }

    private static bool TryLowerBindingFactory(ExpressionSyntax syntax, string? sharedSupportOwner, out MarkupBinding binding)
    {
        binding = default;
        if (syntax is not InvocationExpressionSyntax
            {
                Expression: MemberAccessExpressionSyntax { Expression: IdentifierNameSyntax owner, Name: var factory }
            } invocation ||
            factory.Identifier.ValueText != "Create")
            return false;

        var helper = owner.Identifier.ValueText;
        var (support, typeArguments) = (helper, factory, invocation.ArgumentList.Arguments.Count) switch
        {
            (ValidationBindingEmitter.HelperName, GenericNameSyntax generic, 5)
                when generic.TypeArgumentList.Arguments.Count == 1 => (WpfNativeBindingSupport.Validation, generic.TypeArgumentList.ToString()),
            (FormValidationBindingEmitter.HelperName, IdentifierNameSyntax, 4) => (WpfNativeBindingSupport.FormValidation, string.Empty),
            (AsyncBindingEmitter.HelperName, IdentifierNameSyntax, 6) => (WpfNativeBindingSupport.Async, string.Empty),
            _ => (WpfNativeBindingSupport.None, null)
        };
        if (support == WpfNativeBindingSupport.None) return false;

        var initialize = (sharedSupportOwner is null ? "" : sharedSupportOwner + ".") + helper + ".Initialize" + typeArguments + "(";
        binding = new MarkupBinding(MultiBindingType, ImmutableArray.Create(
            initialize + BindingParameter + ", " + invocation.ArgumentList.Arguments + ");"), support);
        return true;
    }

    internal static string Emit(
        XamlDocumentModel document,
        string extensionTypeName,
        string factoryMethodName,
        ImmutableArray<ResolvedPropertyAssignment> bindings,
        ImmutableArray<MarkupBinding> markupBindings,
        WpfNativeBindingSupport support,
        string? factoryOwnerName = null,
        bool includeLocalSupport = true,
        bool includeOwningViewSource = false,
        bool exposeRunning = false,
        WpfBindingProfileEmitter? profiler = null)
    {
        if (bindings.IsDefaultOrEmpty)
        {
            return string.Empty;
        }

        var builder = new StringBuilder();
        var namespaceName = string.Join(".", document.ClassNamespace.Split('.')
            .Select(CodeGenUtilities.EscapeIdentifier));
        var hasNamespace = !string.IsNullOrEmpty(namespaceName);
        var ownerName = CodeGenUtilities.EscapeIdentifier(factoryOwnerName ?? document.ClassName);
        var initializeName = "__WXSG_Initialize_" + CodeGenUtilities.EscapeIdentifier(extensionTypeName);
        var bindingTypes = markupBindings.Select(binding => binding.BaseType).Distinct(StringComparer.Ordinal).ToArray();
        var ownerTypeName = CodeGenUtilities.QualifyType(
            hasNamespace ? namespaceName + "." + ownerName : ownerName);
        var indent = hasNamespace ? "    " : string.Empty;
        var memberIndent = indent + "    ";

        builder.AppendLine("// <auto-generated/>");
        builder.AppendLine("#nullable disable");
        builder.AppendLine();
        if (hasNamespace)
        {
            builder.AppendLine("namespace " + namespaceName);
            builder.AppendLine("{");
        }

        if (!includeLocalSupport && !includeOwningViewSource && profiler == null &&
            markupBindings.All(binding => binding.InlineReader))
        {
            EmitReaderExtension(builder, indent, extensionTypeName, markupBindings);
            if (hasNamespace) builder.AppendLine("}");
            return builder.ToString();
        }

        builder.AppendLine(indent + "partial class " + ownerName);
        builder.AppendLine(indent + "{");
        // Standalone preparations expose a factory for programmatic callers. In a
        // packaged build BAML creates the binding and sets Id on the extension,
        // so a second dispatch over the same IDs would never run.
        if (includeLocalSupport)
        {
            var factoryName = CodeGenUtilities.EscapeIdentifier(factoryMethodName);
            builder.AppendLine(memberIndent + "internal static global::System.Windows.Data.BindingBase " + factoryName + "(int id)");
            builder.AppendLine(memberIndent + "{");
            builder.AppendLine(memberIndent + "    switch (id)");
            builder.AppendLine(memberIndent + "    {");
            for (var index = 0; index < bindings.Length; index++)
            {
                builder.AppendLine(memberIndent + "        case " + index.ToString(CultureInfo.InvariantCulture) +
                    ": return " + initializeName + "(new " + markupBindings[index].BaseType + "(), id);");
            }
            builder.AppendLine(memberIndent + "        default: throw new global::System.ArgumentOutOfRangeException(nameof(id), id, \"Unknown compiled binding id.\");");
            builder.AppendLine(memberIndent + "    }");
            builder.AppendLine(memberIndent + "}");
            builder.AppendLine();
        }
        foreach (var bindingType in bindingTypes)
        {
            var returnType = includeLocalSupport ? bindingType : "void";
            builder.AppendLine(memberIndent + "internal static " + returnType + " " + initializeName +
                "(" + bindingType + " " + BindingParameter + ", int id)");
            builder.AppendLine(memberIndent + "{");
            builder.AppendLine(memberIndent + "    switch (id)");
            builder.AppendLine(memberIndent + "    {");
            for (var index = 0; index < markupBindings.Length; index++)
            {
                var binding = markupBindings[index];
                if (binding.BaseType != bindingType)
                    continue;

                builder.AppendLine(memberIndent + "        case " + index.ToString(CultureInfo.InvariantCulture) + ":");
                foreach (var statement in binding.Statements)
                    builder.AppendLine(memberIndent + "            " + statement);
                if (profiler?.Adapter(bindings[index].Line, bindings[index].Column) is { } site)
                    builder.AppendLine(memberIndent + "            " + site + ".Attach(" + BindingParameter + ");");
                builder.AppendLine(memberIndent + "            return" + (includeLocalSupport ? " " + BindingParameter : "") + ";");
            }
            builder.AppendLine(memberIndent + "        default: throw new global::System.ArgumentOutOfRangeException(nameof(id), id, \"Unknown compiled binding id.\");");
            builder.AppendLine(memberIndent + "    }");
            builder.AppendLine(memberIndent + "}");
            builder.AppendLine();
        }

        if (includeLocalSupport)
        {
            var hasTwoWay = bindings.Any(binding => binding.FrameworkPayload is
                { FrameworkId: "WPF", BindingKind: WpfCompiledBinding.TwoWayBindingKind });
            PropertyDescriptorEmitter.EmitHelpers(builder, memberIndent, includeWritable: hasTwoWay);
        }
        if (includeLocalSupport && bindings.Any(binding => binding.FrameworkPayload is not
                { FrameworkId: "WPF", BindingKind: WpfCompiledBinding.BindingKind or WpfCompiledBinding.TwoWayBindingKind
                    or WpfNativeCommandCalls.BindingKind or WpfNativeFormHandlers.BindingKind or WpfNativeSuggestions.DisplayKind }))
        {
            builder.AppendLine();
            ExpressionBindingEmitter.EmitHelpers(builder, memberIndent);
        }
        if (bindings.Any(binding => binding.FrameworkPayload is { FrameworkId: "WPF", BindingKind: WpfNativeCommandCalls.BindingKind }))
        {
            builder.AppendLine();
            WpfNativeCommandEmitter.EmitHelpers(builder, memberIndent, exposeRunning, profiler is not null);
        }
        if (bindings.Any(binding => binding.FrameworkPayload is { FrameworkId: "WPF", BindingKind: WpfNativeFormHandlers.BindingKind }))
            WpfNativeFormHandlers.EmitHelpers(builder, memberIndent, document);
        if (markupBindings.Any(binding => binding.Statements.Any(statement =>
                statement.IndexOf(CollectionCountSignalEmitter.HelperName + ".For", StringComparison.Ordinal) >= 0)))
        {
            builder.AppendLine();
            CollectionCountSignalEmitter.EmitHelpers(builder, memberIndent);
        }
        if (includeLocalSupport && (support & WpfNativeBindingSupport.Validation) != 0)
        {
            builder.AppendLine();
            ValidationBindingEmitter.EmitHelpers(builder, memberIndent);
        }
        if (includeLocalSupport && (support & WpfNativeBindingSupport.FormValidation) != 0)
        {
            builder.AppendLine();
            FormValidationBindingEmitter.EmitHelpers(builder, memberIndent);
        }
        if (includeLocalSupport && (support & WpfNativeBindingSupport.Async) != 0)
        {
            builder.AppendLine();
            AsyncBindingEmitter.EmitHelpers(builder, memberIndent);
        }
        builder.AppendLine(indent + "}");
        builder.AppendLine();
        // WPF skips journaled property values unless their XAML object is already
        // assignable to BindingBase (or is a DynamicResourceExtension).
        foreach (var bindingType in bindingTypes)
        {
            var extension = ExtensionTypeName(extensionTypeName, bindingType);
            builder.AppendLine(indent + "public sealed class " + extension + " : " + bindingType);
            builder.AppendLine(indent + "{");
            builder.AppendLine(memberIndent + "private int id;");
            builder.AppendLine(memberIndent + "public int Id");
            builder.AppendLine(memberIndent + "{");
            builder.AppendLine(memberIndent + "    get => id;");
            builder.AppendLine(memberIndent + "    set");
            builder.AppendLine(memberIndent + "    {");
            builder.AppendLine(memberIndent + "        " + ownerTypeName + "." + initializeName + "(this, value);");
            builder.AppendLine(memberIndent + "        id = value;");
            builder.AppendLine(memberIndent + "    }");
            builder.AppendLine(memberIndent + "}");
            builder.AppendLine(indent + "}");
            builder.AppendLine();
        }
        if (includeOwningViewSource)
        {
            builder.AppendLine(indent + "public sealed class " + OwningViewSourceExtensionTypeName(extensionTypeName) +
                " : global::System.Windows.Markup.MarkupExtension");
            builder.AppendLine(indent + "{");
            builder.AppendLine(memberIndent + "public override object ProvideValue(global::System.IServiceProvider serviceProvider)");
            builder.AppendLine(memberIndent + "{");
            builder.AppendLine(memberIndent + "    var provider = serviceProvider?.GetService(typeof(global::System.Xaml.IRootObjectProvider)) as global::System.Xaml.IRootObjectProvider;");
            builder.AppendLine(memberIndent + "    return provider?.RootObject as " + ownerTypeName +
                " ?? throw new global::System.InvalidOperationException(\"Typed XAML could not resolve the lexical owning view.\");");
            builder.AppendLine(memberIndent + "}");
            builder.AppendLine(indent + "}");
        }
        if (hasNamespace)
        {
            builder.AppendLine("}");
        }

        return builder.ToString();
    }

    private static void EmitReaderExtension(StringBuilder builder, string indent, string name,
        ImmutableArray<MarkupBinding> bindings)
    {
        // Retain the public, parameterless Binding subclass and its Id setter
        // for both WPF markup passes. No partial view or bridge is needed.
        builder.AppendLine(indent + "public sealed class " + ExtensionTypeName(name, BindingType) + " : " + BindingType);
        builder.AppendLine(indent + "{");
        builder.AppendLine(indent + "    private int id;");
        builder.AppendLine(indent + "    public int Id");
        builder.AppendLine(indent + "    {");
        builder.AppendLine(indent + "        get => id;");
        builder.AppendLine(indent + "        set");
        builder.AppendLine(indent + "        {");
        // Markup pass 2 resolves the extension and its public property. Keep
        // their signatures identical, but compile user getters only in the app.
        builder.AppendLine("#if !" + WpfNativeDirectBindingEmitter.TemporarySymbol);
        builder.AppendLine(indent + "            var " + BindingParameter + " = this;");
        builder.AppendLine(indent + "            switch (value)");
        builder.AppendLine(indent + "            {");
        for (int i = 0; i < bindings.Length; i++)
        {
            builder.AppendLine(indent + "                case " + i.ToString(CultureInfo.InvariantCulture) + ":");
            builder.AppendLine(indent + "                    " + bindings[i].Statements[0]);
            builder.AppendLine(indent + "                    break;");
        }
        builder.AppendLine(indent + "                default: throw new global::System.ArgumentOutOfRangeException(nameof(id), value, \"Unknown compiled binding id.\");");
        builder.AppendLine(indent + "            }");
        builder.AppendLine("#endif");
        builder.AppendLine(indent + "            id = value;");
        builder.AppendLine(indent + "        }");
        builder.AppendLine(indent + "    }");
        builder.AppendLine(indent + "}");
    }
}
