using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading;
using System.Collections.Immutable;
using System.Security.Cryptography;
using System.Text;
using System.Xml.Linq;
using Microsoft.CodeAnalysis;
using Microsoft.CodeAnalysis.CSharp;
using Microsoft.CodeAnalysis.CSharp.Syntax;
using Microsoft.CodeAnalysis.Operations;
using XamlToCSharpGenerator.WPF.Native;

namespace XamlToCSharpGenerator.Native.WPF.Compiler;

/// <summary>Proves the delegate binding used by one supported SDK-generated hookup shape.</summary>
internal static class NativeCSharpEventProof
{
    private const string DelegateType = "System.Windows.RoutedEventHandler";
    // This order is part of the proof. A generated file with different imports is not covered.
    private static readonly ImmutableArray<string> FrameworkUsings =
    [
        "System", "System.Diagnostics", "System.Windows", "System.Windows.Automation",
        "System.Windows.Controls", "System.Windows.Controls.Primitives", "System.Windows.Controls.Ribbon",
        "System.Windows.Data", "System.Windows.Documents", "System.Windows.Ink", "System.Windows.Input",
        "System.Windows.Markup", "System.Windows.Media", "System.Windows.Media.Animation",
        "System.Windows.Media.Effects", "System.Windows.Media.Imaging", "System.Windows.Media.Media3D",
        "System.Windows.Media.TextFormatting", "System.Windows.Navigation", "System.Windows.Shapes", "System.Windows.Shell"
    ];

    internal static ImmutableArray<string> GetUsingNames(string rootNamespace) =>
        rootNamespace.Length == 0 ? FrameworkUsings : FrameworkUsings.Insert(0, rootNamespace);

    internal static string GetUsingFingerprint(IEnumerable<string> usingNames) =>
        Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(string.Join("\n", usingNames))));

    /// <summary>
    /// Uses the existing post-peer compilation without running generators or emitting code.
    /// Unknown scopes and non-delegate bindings return no proof; this is not a XAML validator.
    /// </summary>
    internal static string Create(Compilation compilation, string xClass, string rootNamespace,
        CancellationToken cancellationToken, IEnumerable<WpfNativeEventReceiver>? receivers = null)
    {
        cancellationToken.ThrowIfCancellationRequested();
        if (compilation is not CSharpCompilation csharp || !IsQualifiedName(xClass)
            || (rootNamespace.Length != 0 && !IsQualifiedName(rootNamespace))) return string.Empty;
        var root = compilation.GetTypeByMetadataName(xClass);
        if (root is null || root.TypeKind != TypeKind.Class || root.ContainingType is not null
            || root.Arity != 0 || root.IsStatic || root.IsRecord || root.IsFileLocal
            || root.DeclaringSyntaxReferences.IsEmpty || !SyntaxFacts.IsValidIdentifier(root.Name)) return string.Empty;
        foreach (var reference in root.DeclaringSyntaxReferences)
            if (reference.GetSyntax(cancellationToken) is not ClassDeclarationSyntax declaration
                || !declaration.Modifiers.Any(SyntaxKind.PartialKeyword)) return string.Empty;
        var namespaceNames = new Stack<string>();
        for (var scope = root.ContainingNamespace; !scope.IsGlobalNamespace; scope = scope.ContainingNamespace)
        {
            if (!SyntaxFacts.IsValidIdentifier(scope.Name)) return string.Empty;
            namespaceNames.Push(scope.Name);
        }
        var containingNamespace = string.Join(".", namespaceNames);
        var imports = GetUsingNames(rootNamespace);
        var memberName = "__WxsgCSharpEventProof";
        while (root.GetMembers(memberName).Length != 0) memberName += "_";
        var probes = new List<(WpfNativeEventReceiver Receiver, string CastType)>();
        foreach (var receiver in receivers ?? Enumerable.Empty<WpfNativeEventReceiver>())
        {
            cancellationToken.ThrowIfCancellationRequested();
            if (ValidReceiver(receiver, out var castType)) probes.Add((receiver, castType));
        }
        var receiverMemberName = memberName + "_Receivers";
        while (root.GetMembers(receiverMemberName).Length != 0) receiverMemberName += "_";
        var code = new StringBuilder();
        foreach (var import in imports) code.Append("using ").Append(import).AppendLine(";");
        if (containingNamespace.Length != 0) code.Append("namespace ").Append(containingNamespace).AppendLine(" {");
        code.Append("partial class ").Append(root.Name).Append(" { private object ").Append(memberName)
            .Append("() => typeof(").Append(DelegateType).AppendLine(");");
        if (probes.Count != 0)
        {
            code.Append("private void ").Append(receiverMemberName).AppendLine("(object __target) {");
            foreach (var probe in probes)
            {
                cancellationToken.ThrowIfCancellationRequested();
                code.Append("((").Append(probe.CastType).Append(")__target).").Append(probe.Receiver.EventName)
                    .Append(" += default(").Append(DelegateType).AppendLine(");");
            }
            code.AppendLine("}");
        }
        code.AppendLine("}");
        if (containingNamespace.Length != 0) code.AppendLine("}");
        var options = csharp.SyntaxTrees.FirstOrDefault()?.Options as CSharpParseOptions ?? CSharpParseOptions.Default;
        var tree = CSharpSyntaxTree.ParseText(code.ToString(), options, cancellationToken: cancellationToken);
        var syntax = tree.GetRoot(cancellationToken);
        if (syntax.ContainsDiagnostics) return string.Empty;
        var typeSyntax = syntax.DescendantNodes().OfType<TypeOfExpressionSyntax>().Single().Type;
        // One generated-scope tree proves the root delegate and every candidate receiver.
        var probeCompilation = csharp.AddSyntaxTrees(tree);
        var model = probeCompilation.GetSemanticModel(tree);
        var type = model.GetTypeInfo(typeSyntax, cancellationToken).Type as INamedTypeSymbol;
        var symbol = model.GetSymbolInfo(typeSyntax, cancellationToken);
        if (type is null || type.TypeKind != TypeKind.Delegate || type.Arity != 0 || type.ContainingType is not null
            || symbol.CandidateReason != CandidateReason.None || !symbol.CandidateSymbols.IsEmpty
            || !SymbolEqualityComparer.Default.Equals(symbol.Symbol, type)) return string.Empty;
        var proof = new XElement("NativeCSharpEventProof", new XAttribute("Version", "1"),
            new XAttribute("XClass", xClass), new XAttribute("RootNamespace", rootNamespace),
            new XAttribute("UsingSHA256", GetUsingFingerprint(imports)), new XAttribute("DelegateType", DelegateType));
        if (probes.Count != 0)
        {
            var method = syntax.DescendantNodes().OfType<MethodDeclarationSyntax>()
                .Single(candidate => candidate.Identifier.ValueText == receiverMemberName);
            var statements = method.Body!.Statements.OfType<ExpressionStatementSyntax>().ToArray();
            for (var index = 0; index < probes.Count; index++)
            {
                cancellationToken.ThrowIfCancellationRequested();
                var candidate = probes[index];
                if (ProvesReceiver(model, probeCompilation, statements[index], candidate.Receiver, type,
                        cancellationToken))
                    proof.Add(ReceiverElement(candidate.Receiver, candidate.CastType));
            }
        }
        return Convert.ToBase64String(Encoding.UTF8.GetBytes(proof.ToString(SaveOptions.DisableFormatting)));
    }

    private static bool ValidReceiver(WpfNativeEventReceiver? receiver, out string castType)
    {
        castType = string.Empty;
        if (receiver is null || receiver.ReceiverType is null
            || !receiver.ReceiverType.StartsWith("global::", StringComparison.Ordinal)) return false;
        castType = receiver.ReceiverType.Substring("global::".Length);
        // Only these two names enter generated C#; all remaining metadata is compared as data.
        return castType.Length != 0 && castType.Split('.').All(IsIdentifier) && IsIdentifier(receiver.EventName) && IsIdentifier(receiver.Handler)
            && receiver.OriginalLine > 0 && receiver.OriginalColumn > 0
            && !string.IsNullOrWhiteSpace(receiver.ReceiverAssemblyIdentity)
            && !string.IsNullOrWhiteSpace(receiver.EventDeclaringType)
            && !string.IsNullOrWhiteSpace(receiver.EventDeclaringAssemblyIdentity)
            && receiver.DelegateType == "global::" + DelegateType
            && !string.IsNullOrWhiteSpace(receiver.DelegateAssemblyIdentity);
    }

    private static bool ProvesReceiver(SemanticModel model, CSharpCompilation compilation,
        ExpressionStatementSyntax statement, WpfNativeEventReceiver descriptor, INamedTypeSymbol provedDelegate,
        CancellationToken cancellationToken)
    {
        if (statement.Expression is not AssignmentExpressionSyntax assignment
            || assignment.Left is not MemberAccessExpressionSyntax access
            || access.Expression is not ParenthesizedExpressionSyntax parenthesized
            || parenthesized.Expression is not CastExpressionSyntax cast
            || assignment.Right is not DefaultExpressionSyntax value) return false;
        var receiverType = BoundType(model, cast.Type, cancellationToken);
        var delegateType = BoundType(model, value.Type, cancellationToken);
        if (receiverType is null || receiverType.TypeKind != TypeKind.Class || receiverType.IsGenericType
            || receiverType.Arity != 0 || receiverType.IsUnboundGenericType
            || receiverType.ToDisplayString(SymbolDisplayFormat.FullyQualifiedFormat) != descriptor.ReceiverType
            || receiverType.ContainingAssembly.Identity.ToString() != descriptor.ReceiverAssemblyIdentity
            || delegateType is null || !SymbolEqualityComparer.Default.Equals(delegateType, provedDelegate)
            || delegateType.ToDisplayString(SymbolDisplayFormat.FullyQualifiedFormat) != descriptor.DelegateType
            || delegateType.ContainingAssembly.Identity.ToString() != descriptor.DelegateAssemblyIdentity) return false;
        if (model.GetOperation(cast, cancellationToken) is not IConversionOperation conversion
            || !conversion.Conversion.Exists || !conversion.Conversion.IsReference || conversion.Conversion.IsUserDefined
            || conversion.OperatorMethod is not null || conversion.Operand.Type?.SpecialType != SpecialType.System_Object)
            return false;
        var scope = model.GetEnclosingSymbol(statement.SpanStart, cancellationToken)?.ContainingType;
        if (scope is null) return false;
        var symbol = model.GetSymbolInfo(access, cancellationToken);
        if (symbol.Symbol is not IEventSymbol @event || symbol.CandidateReason != CandidateReason.None
            || !symbol.CandidateSymbols.IsEmpty || @event.IsStatic || @event.AddMethod is not { } add
            || add.IsStatic || add.MethodKind != MethodKind.EventAdd || !add.ReturnsVoid
            || add.Parameters.Length != 1 || add.Parameters[0].RefKind != RefKind.None
            || !SymbolEqualityComparer.Default.Equals(@event.Type, provedDelegate)
            || !SymbolEqualityComparer.Default.Equals(add.Parameters[0].Type, provedDelegate)
            || @event.ContainingType.ToDisplayString(SymbolDisplayFormat.FullyQualifiedFormat) != descriptor.EventDeclaringType
            || @event.ContainingAssembly.Identity.ToString() != descriptor.EventDeclaringAssemblyIdentity
            || !compilation.IsSymbolAccessibleWithin(add, scope)) return false;
        // Pre-markup errors elsewhere in the application must not invalidate this independent statement.
        return !model.GetDiagnostics(statement.Span, cancellationToken)
            .Any(diagnostic => diagnostic.Severity == DiagnosticSeverity.Error);
    }

    private static INamedTypeSymbol? BoundType(SemanticModel model, TypeSyntax syntax, CancellationToken cancellationToken)
    {
        if (syntax.DescendantNodesAndSelf().OfType<IdentifierNameSyntax>()
            .Any(name => model.GetAliasInfo(name, cancellationToken) is not null)) return null;
        var type = model.GetTypeInfo(syntax, cancellationToken).Type as INamedTypeSymbol;
        var symbol = model.GetSymbolInfo(syntax, cancellationToken);
        return type is not null && type.TypeKind != TypeKind.Error && symbol.CandidateReason == CandidateReason.None
            && symbol.CandidateSymbols.IsEmpty && SymbolEqualityComparer.Default.Equals(symbol.Symbol, type) ? type : null;
    }

    private static XElement ReceiverElement(WpfNativeEventReceiver receiver, string castType) => new("Receiver",
        new XAttribute("OriginalLine", receiver.OriginalLine), new XAttribute("OriginalColumn", receiver.OriginalColumn),
        new XAttribute("Handler", receiver.Handler), new XAttribute("EventName", receiver.EventName), new XAttribute("CastType", castType),
        new XAttribute("ReceiverType", receiver.ReceiverType), new XAttribute("ReceiverAssemblyIdentity", receiver.ReceiverAssemblyIdentity),
        new XAttribute("EventDeclaringType", receiver.EventDeclaringType), new XAttribute("EventDeclaringAssemblyIdentity", receiver.EventDeclaringAssemblyIdentity),
        new XAttribute("DelegateType", receiver.DelegateType), new XAttribute("DelegateAssemblyIdentity", receiver.DelegateAssemblyIdentity));

    private static bool IsIdentifier(string? value) => !string.IsNullOrEmpty(value) && !value.StartsWith("@", StringComparison.Ordinal)
        && SyntaxFacts.IsValidIdentifier(value);
    private static bool IsQualifiedName(string value) => value.Length != 0
        && value.Split('.').All(SyntaxFacts.IsValidIdentifier);
}