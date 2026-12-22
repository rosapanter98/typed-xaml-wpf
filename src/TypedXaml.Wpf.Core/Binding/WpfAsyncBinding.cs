using System;
using System.Linq;
using Microsoft.CodeAnalysis;
using Microsoft.CodeAnalysis.CSharp;
using Microsoft.CodeAnalysis.CSharp.Syntax;
using XamlToCSharpGenerator.Core.Models;
using TypedXaml.Wpf.Core.Emission;

namespace TypedXaml.Wpf.Core.Binding;

internal static class WpfAsyncBinding
{
    private const string TaskName = "System.Threading.Tasks.Task";
    private const string TaskType = "global::" + TaskName;
    private const string Unset = "global::System.Windows.DependencyProperty.UnsetValue";
    private const string Receiver = "__context";
    private const string Completed = "__completed";

    internal static string? Bind(WpfExpressionOptions options, ITypeSymbol targetType,
        BindingContext context, XamlPropertyAssignment assignment, out string expression,
        Action<WpfCompiledBinding.BoundValueType>? captureBoxedResult = null)
    {
        expression = "new global::System.Windows.Data.Binding()";
        if (context.DataType is not { } dataType)
            return context.MissingTypeReason == MissingDataTypeReason.InvalidDeclaration
                ? null : "Async requires a declared x:DataType for the current DataContext.";
        if (!WpfCompiledBinding.TryParsePath(options.Code, out var members))
            return "Async requires a task property path on the current DataContext.";

        // Let the C# compiler resolve each member in the view's lexical scope. This
        // also handles inherited, hidden, and explicitly typed interface members.
        var input = WpfBindingValidationContext.GetSnapshot(context, "__WXSG_ValidateAsyncPath",
            dataType.ToDisplayString(SymbolDisplayFormat.FullyQualifiedFormat) + " " + Receiver,
            Receiver + "." + string.Join(".", members.Select(member => "@" + member)));
        if (input.Diagnostics.FirstOrDefault(diagnostic => diagnostic.Severity == DiagnosticSeverity.Error) is { } pathError)
            return pathError.GetMessage();

        var inputMethod = FindMethod(input);
        var inputReceiver = input.Model.GetTypeInfo(inputMethod.ParameterList.Parameters[0].Type!).Type;
        if (!WpfValidationTargetTypes.TryMap(dataType, context.Compilation, input.Compilation, out var expectedReceiver) ||
            !SymbolEqualityComparer.Default.Equals(inputReceiver, expectedReceiver))
            return "Cannot name the Async source type in the generated binding without changing its identity.";

        var inputRead = inputMethod.ExpressionBody!.Expression;
        if (!WpfExpressionPaths.TryCollect(inputRead, input.Model, static (_, _) => false, out var paths, out _) ||
            paths.Count != 1 || paths[0].Root != Receiver || paths[0].Properties.Count != members.Length)
            return "Async requires a path of public readable instance properties.";
        if (input.Model.GetTypeInfo(inputRead).Type is not INamedTypeSymbol inputTask ||
            ResolveCanonicalTask(input.Compilation, TaskName) is not { } task ||
            !TypeMemberFinder.IsSameOrDerivedFrom(inputTask, task))
            return "The Async property path must return a System.Threading.Tasks.Task.";

        string read;
        ITypeSymbol? resultType;
        if (options.ReadsTaskStatus)
        {
            read = Completed + ".Status";
            resultType = TypeMemberFinder.FindProperty(task, "Status")?.Type;
        }
        else
        {
            var taskOfResult = FindTaskOfResult(inputTask, ResolveCanonicalTask(input.Compilation, TaskName + "`1"));
            if (taskOfResult is null)
                return "An Async result requires Task<T>. Use Status=True to observe a non-generic Task.";
            read = "((" + taskOfResult.ToDisplayString(SymbolDisplayFormat.FullyQualifiedFormat) + ")" + Completed + ").Result";
            resultType = taskOfResult.TypeArguments[0];
        }

        if (resultType is null || resultType.IsRefLikeType ||
            resultType.TypeKind is TypeKind.Error or TypeKind.Pointer or TypeKind.FunctionPointer ||
            targetType.IsRefLikeType || targetType.TypeKind is TypeKind.Error or TypeKind.Pointer or TypeKind.FunctionPointer)
            return "Cannot project the Async result to the target property's type.";

        if (!options.ReadsTaskStatus && input.Compilation is Microsoft.CodeAnalysis.CSharp.CSharpCompilation csharp)
            captureBoxedResult?.Invoke(new WpfCompiledBinding.BoundValueType(resultType, csharp));

        var displayAsText = targetType.SpecialType == SpecialType.System_String;
        var boxDirectly = displayAsText || targetType.SpecialType == SpecialType.System_Object;
        if (!boxDirectly && (resultType.TypeKind == TypeKind.Dynamic || targetType.TypeKind == TypeKind.Dynamic))
            return "A dynamic Async result cannot be validated for the target property.";

        // Passing the projection through a typed C# return also proves implicit
        // value conversions. Apply those conversions before boxing for WPF.
        var returnType = boxDirectly ? "object" : targetType.ToDisplayString(SymbolDisplayFormat.FullyQualifiedFormat);
        var output = WpfBindingValidationContext.GetSnapshot(context, "__WXSG_ValidateAsyncResult",
            TaskType + " " + Completed, read, returnType);
        if (output.Diagnostics.Any(diagnostic => diagnostic.Severity == DiagnosticSeverity.Error))
            return "Async result type '" + resultType.ToDisplayString() + "' cannot be assigned to '" + targetType.ToDisplayString() + "'.";

        var outputMethod = FindMethod(output);
        if (!WpfValidationTargetTypes.TryMap(resultType, input.Compilation, output.Compilation, out var expectedResult) ||
            !SymbolEqualityComparer.Default.Equals(output.Model.GetTypeInfo(outputMethod.ExpressionBody!.Expression).Type, expectedResult))
            return "Cannot name the Async task result in the generated binding without changing its identity.";
        if (!boxDirectly)
        {
            if (!WpfValidationTargetTypes.TryMap(targetType, context.Compilation, output.Compilation, out var expectedTarget) ||
                !SymbolEqualityComparer.Default.Equals(output.Model.GetTypeInfo(outputMethod.ReturnType).Type, expectedTarget))
                return "Cannot name the Async target type in the generated binding without changing its identity.";
            if (((CSharpCompilation)output.Compilation).ClassifyConversion(expectedResult, expectedTarget).IsUserDefined)
                return "Async result conversion must use a standard implicit conversion.";
        }

        if (context.NativePathQuery?.RecordPathProperty is { } recordPathProperty && assignment.Condition is null)
        {
            INamedTypeSymbol? currentType = dataType;
            for (var index = 0; index < members.Length && currentType is not null; index++)
            {
                var prop = TypeMemberFinder.FindProperty(currentType, members[index]);
                if (prop is null) break;
                recordPathProperty(assignment, index, members.Length, prop);
                currentType = prop.Type as INamedTypeSymbol;
            }
        }

        var authored = new WpfAuthoredLocation(context.Document.FilePath, assignment.Line, assignment.Column);
        var binding = WpfExpressionPaths.EmitBinding(paths[0], elementName: null, authored, context);
        var reader = boxDirectly ? Completed + " => (object)(" + read + ")" :
            Completed + " => { " + returnType + " __result = " + read + "; return (object)__result; }";
        expression = "__WXSG_AsyncBinding.Create(" + binding + ", " + reader + ", " +
            (options.ReadsTaskStatus ? "true" : "false") + ", " + (options.Fallback?.Expression ?? Unset) + ", " +
            (options.TargetNullValue?.Expression ?? Unset) + ", " + authored.TraceLiteral + ")";
        return null;
    }

    private static MethodDeclarationSyntax FindMethod(WpfBindingValidationContext.Snapshot snapshot) =>
        snapshot.Tree.GetRoot().DescendantNodes().OfType<MethodDeclarationSyntax>().Single();

    private static INamedTypeSymbol? ResolveCanonicalTask(Compilation compilation, string metadataName)
    {
        var platform = compilation.GetSpecialType(SpecialType.System_Object).ContainingAssembly;
        var type = platform.GetTypeByMetadataName(metadataName) ?? platform.ResolveForwardedType(metadataName);
        return SymbolEqualityComparer.Default.Equals(type, compilation.GetTypeByMetadataName(metadataName)) ? type : null;
    }

    private static INamedTypeSymbol? FindTaskOfResult(INamedTypeSymbol input, INamedTypeSymbol? definition)
    {
        if (definition is null) return null;
        for (var current = input; current is not null; current = current.BaseType)
            if (SymbolEqualityComparer.Default.Equals(current.OriginalDefinition, definition)) return current;
        return null;
    }
}
