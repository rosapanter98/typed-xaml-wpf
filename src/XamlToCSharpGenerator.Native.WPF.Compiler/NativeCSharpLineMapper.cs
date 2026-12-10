using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Security.Cryptography;
using System.Text;
using System.Xml;
using System.Xml.Linq;
using Microsoft.CodeAnalysis;
using Microsoft.CodeAnalysis.CSharp;
using Microsoft.CodeAnalysis.CSharp.Syntax;
using Microsoft.CodeAnalysis.Text;
using XamlToCSharpGenerator.Build.Tasks;

namespace XamlToCSharpGenerator.Native.WPF.Compiler;

internal sealed record NativeCSharpMappingPage(string OriginalPath, string OriginalText, string OriginalByteSHA256,
    string PreparedPath, string PreparedText, string SourceMap, string CSharpEventProof);

internal sealed record NativeCSharpLineMappingResult(string Text, int MappedHookups);

/// <summary>Maps only proven stock event-hookup directives, leaving C# tokens and physical lines intact.</summary>
internal static class NativeCSharpLineMapper
{
    private const string DelegateType = "System.Windows.RoutedEventHandler";
    private const string ConnectorType = "System.Windows.Markup.IComponentConnector";
    private const string Sha256Guid = "{8829d00f-11b8-4213-878b-770e8597ac16}";
    private static readonly XNamespace Xaml = "http://schemas.microsoft.com/winfx/2006/xaml";
    private static readonly UTF8Encoding Utf8 = new(false, true);
    // This helper can appear beside SDK Connect when a page uses local controls.
    // Exact tokens admit that layout without treating arbitrary methods as generated.
    private static readonly (string Version, (int Kind, string Text)[] CreateDelegateTokens)[] KnownSdkLayouts =
        new[] { "10.0.15.0", "10.0.16.0" }.Select(version => (version, SyntaxFactory.ParseMemberDeclaration(
            "[System.Diagnostics.DebuggerNonUserCodeAttribute()] " +
            "[System.CodeDom.Compiler.GeneratedCodeAttribute(\"PresentationBuildTasks\", \"" + version + "\")] " +
            "[System.Diagnostics.CodeAnalysis.SuppressMessageAttribute(\"Microsoft.Performance\", \"CA1811:AvoidUncalledPrivateCode\")] " +
            "internal System.Delegate _CreateDelegate(System.Type delegateType, string handler) " +
            "{ return System.Delegate.CreateDelegate(delegateType, this, handler); }")!
            .DescendantTokens().Select(token => (token.RawKind, token.Text)).ToArray())).ToArray();

    internal static NativeCSharpLineMappingResult Map(string generatedPath, string text,
        IReadOnlyList<NativeCSharpMappingPage> pages, string identity, CSharpParseOptions parseOptions)
    {
        var pristine = NativeCSharpLineEdits.Restore(text, out _);
        try { return MapPristine(generatedPath, pristine, pages, identity, parseOptions); }
        catch (Exception error) when (error is ArgumentException or XmlException or InvalidOperationException or FormatException or InvalidDataException)
        { return new NativeCSharpLineMappingResult(pristine, 0); }
    }

    private static NativeCSharpLineMappingResult MapPristine(string generatedPath, string pristine,
        IReadOnlyList<NativeCSharpMappingPage> pages, string identity, CSharpParseOptions parseOptions)
    {
        var unchanged = new NativeCSharpLineMappingResult(pristine, 0);
        if (!Path.IsPathFullyQualified(generatedPath) || parseOptions.Kind != SourceCodeKind.Regular) return unchanged;
        var source = SourceText.From(pristine);
        var tree = CSharpSyntaxTree.ParseText(source, parseOptions, generatedPath);
        if (tree.GetDiagnostics().Any(diagnostic => diagnostic.Severity == DiagnosticSeverity.Error)) return unchanged;
        var root = tree.GetCompilationUnitRoot();
        var classes = root.DescendantNodes().OfType<ClassDeclarationSyntax>().ToArray();
        if (classes.Length != 1) return unchanged;
        var type = classes[0];
        if (type.TypeParameterList != null || type.Ancestors().OfType<TypeDeclarationSyntax>().Any()
            || !type.Modifiers.Any(SyntaxKind.PartialKeyword) || type.BaseList == null
            || !type.BaseList.Types.Any(entry => entry.Type.WithoutTrivia().ToString() == ConnectorType)
            || type.Members.Any(member => member is not (FieldDeclarationSyntax or MethodDeclarationSyntax))) return unchanged;
        var methods = type.Members.OfType<MethodDeclarationSyntax>().ToArray();
        // A single published BuildTasks layout must account for every generated method.
        if (methods.Length == 0 || !KnownSdkLayouts.Any(layout =>
                methods.All(method => KnownMethod(method, layout.Version, layout.CreateDelegateTokens)))
            || methods.Count(method => method.Identifier.ValueText == "_CreateDelegate") > 1) return unchanged;
        var className = string.Join(".", type.Ancestors().OfType<BaseNamespaceDeclarationSyntax>().Reverse()
            .Select(scope => scope.Name.ToString()).Append(type.Identifier.ValueText));
        var checksums = root.DescendantTrivia(descendIntoTrivia: true).Select(trivia => trivia.GetStructure())
            .OfType<PragmaChecksumDirectiveTriviaSyntax>().Where(checksum => checksum.IsActive).ToArray();
        var candidates = new List<PageContext>();
        foreach (var page in pages)
        {
            if (!GeneratedRole(generatedPath, page.PreparedPath) || !TryProof(page.CSharpEventProof, className, root, out var proof)
                || !TryPage(page, className, proof!, out var context)) continue;
            var matching = checksums.Where(checksum => SamePath(Resolve(generatedPath, checksum.File.ValueText), page.PreparedPath)).ToArray();
            if (matching.Length == 1 && PreparedChecksum(matching[0], page.PreparedText)) candidates.Add(context!);
        }
        var selected = candidates.Count == 1 ? candidates[0] : null;
        var stampLine = NativeCSharpLineEdits.FindStampLine(pristine);
        if (stampLine < 0) return unchanged;
        var replacements = new Dictionary<int, string>();
        var occurrences = new List<(int DirectiveLine, string Replacement)>();
        var eventAssignments = methods.SelectMany(method => method.DescendantNodes().OfType<AssignmentExpressionSyntax>())
            .Where(assignment => assignment.IsKind(SyntaxKind.AddAssignmentExpression)).ToArray();
        foreach (var assignment in eventAssignments)
        {
            if (selected == null || !TryHook(assignment, type, out var handler, out var eventName, out var receiver, out var castType)
                || assignment.Parent is not ExpressionStatementSyntax statement) continue;
            var statementSpan = tree.GetLineSpan(statement.Span);
            if (statementSpan.StartLinePosition.Line != statementSpan.EndLinePosition.Line) continue;
            var statementLine = statementSpan.StartLinePosition.Line;
            if (!TryDirective(tree, source, generatedPath, statementLine, selected.Page.PreparedPath, out var directiveLine, out var mappedLine)) continue;
            if (!TryAttribute(selected, receiver, castType, eventName, handler!, mappedLine,
                out var originalLine, out var originalNameColumn, out var originalValueColumn, out var originalEndColumn)) continue;
            var handlerColumn = tree.GetLineSpan(handler!.Identifier.Span).StartLinePosition.Character;
            // Enhanced #line uses a one-based directive offset with this documented
            // zero-based token calculation. The generated handler then projects to
            // the exact value; preceding delegate-new errors clamp to the full attribute.
            var offset = handlerColumn - (originalValueColumn - originalNameColumn);
            var constructorColumn = tree.GetLineSpan(((ObjectCreationExpressionSyntax)assignment.Right).NewKeyword.Span)
                .StartLinePosition.Character;
            // A single enhanced span must also clamp delegate-signature errors to
            // the attribute start. Wide authored spacing can otherwise project
            // the generated new-expression into whitespace before the value.
            if (offset <= 0 || offset < constructorColumn) continue;
            var oldLine = source.Lines[directiveLine].ToString();
            var indent = oldLine.Substring(0, oldLine.IndexOf('#'));
            var replacement = string.Format(CultureInfo.InvariantCulture, "{0}#line ({1}, {2}) - ({1}, {3}) {4} \"{5}\"",
                indent, originalLine, originalNameColumn, originalEndColumn, offset, selected.Page.OriginalPath);
            occurrences.Add((directiveLine, replacement));
        }
        foreach (var group in occurrences.GroupBy(item => item.DirectiveLine))
            if (group.Count() == 1) replacements.Add(group.Key, group.Single().Replacement);
        // A known SDK layout can cache an unmapped decision with a comment only.
        // Semantic proof remains mandatory for every enhanced directive/checksum;
        // absent or ambiguous origins retain all stock diagnostic metadata.
        var originalChecksum = replacements.Count == 0 ? null : "#pragma checksum \"" + selected!.Page.OriginalPath
            + "\" \"" + Sha256Guid + "\" \"" + selected.Page.OriginalByteSHA256 + "\"";
        var mapped = NativeCSharpLineEdits.Apply(pristine, identity, stampLine, originalChecksum, replacements);
        var mappedTree = CSharpSyntaxTree.ParseText(mapped, parseOptions, generatedPath);
        if (mappedTree.GetDiagnostics().Any(diagnostic => diagnostic.Severity == DiagnosticSeverity.Error)
            || mappedTree.GetText().Lines.Count != source.Lines.Count
            || !root.DescendantTokens().Select(token => (token.RawKind, token.Text))
                .SequenceEqual(mappedTree.GetRoot().DescendantTokens().Select(token => (token.RawKind, token.Text)))) return unchanged;
        return new NativeCSharpLineMappingResult(mapped, replacements.Count);
    }

    private static bool KnownMethod(MethodDeclarationSyntax method, string sdkVersion, (int Kind, string Text)[] createDelegateTokens)
    {
        if (method.Identifier.ValueText == "_CreateDelegate")
            return !method.Ancestors().OfType<CompilationUnitSyntax>().Single().DescendantNodes()
                .OfType<UsingDirectiveSyntax>().Any(directive => directive.Alias != null)
                && method.DescendantTokens().Select(token => (token.RawKind, token.Text)).SequenceEqual(createDelegateTokens);
        if (method.TypeParameterList != null || method.Body == null || method.Modifiers.Any(SyntaxKind.StaticKeyword)
            || method.ReturnType.WithoutTrivia().ToString() != "void" || !Generated(method, sdkVersion)) return false;
        if (method.Identifier.ValueText == "InitializeComponent")
            return method.ExplicitInterfaceSpecifier == null && method.ParameterList.Parameters.Count == 0;
        return method.Identifier.ValueText == "Connect" && method.ExplicitInterfaceSpecifier?.Name.WithoutTrivia().ToString() == ConnectorType
            && method.ParameterList.Parameters.Count == 2 && method.ParameterList.Parameters[0].Type?.ToString() == "int"
            && method.ParameterList.Parameters[1].Type?.ToString() == "object";
    }

    private static bool Generated(MethodDeclarationSyntax method, string sdkVersion) => method.AttributeLists.SelectMany(list => list.Attributes)
        .Any(attribute => attribute.Name.WithoutTrivia().ToString() == "System.CodeDom.Compiler.GeneratedCodeAttribute"
            && attribute.ArgumentList?.Arguments.Count == 2
            && attribute.ArgumentList.Arguments[0].Expression is LiteralExpressionSyntax tool && tool.Token.ValueText == "PresentationBuildTasks"
            && attribute.ArgumentList.Arguments[1].Expression is LiteralExpressionSyntax version && version.Token.ValueText == sdkVersion);

    private static bool TryHook(AssignmentExpressionSyntax assignment, ClassDeclarationSyntax type,
        out IdentifierNameSyntax? handler, out string eventName, out string receiver, out string castType)
    {
        handler = null; eventName = receiver = castType = string.Empty;
        if (assignment.Right is not ObjectCreationExpressionSyntax creation || creation.Type.WithoutTrivia().ToString() != DelegateType
            || creation.Initializer != null || creation.ArgumentList?.Arguments.Count != 1
            || creation.ArgumentList.Arguments[0].Expression is not MemberAccessExpressionSyntax handlerAccess
            || handlerAccess.Expression is not ThisExpressionSyntax || handlerAccess.Name is not IdentifierNameSyntax name
            || name.Identifier.Text != name.Identifier.ValueText || assignment.Left is not MemberAccessExpressionSyntax access
            || access.Name is not IdentifierNameSyntax eventIdentifier || eventIdentifier.Identifier.Text != eventIdentifier.Identifier.ValueText) return false;
        if (access.Expression is ThisExpressionSyntax) receiver = "this";
        else if (access.Expression is MemberAccessExpressionSyntax field && field.Expression is ThisExpressionSyntax
                 && field.Name is IdentifierNameSyntax fieldName && fieldName.Identifier.Text == fieldName.Identifier.ValueText)
        {
            receiver = fieldName.Identifier.ValueText;
            var expectedName = receiver;
            if (type.Members.OfType<FieldDeclarationSyntax>().SelectMany(declaration => declaration.Declaration.Variables)
                .Count(variable => variable.Identifier.ValueText == expectedName) != 1) return false;
        }
        else
        {
            if (Unwrap(access.Expression) is not CastExpressionSyntax cast
                || Unwrap(cast.Expression) is not IdentifierNameSyntax target
                || target.Identifier.Text != target.Identifier.ValueText) return false;
            var method = assignment.Ancestors().OfType<MethodDeclarationSyntax>().FirstOrDefault();
            if (method?.Identifier.ValueText != "Connect" || method.ExplicitInterfaceSpecifier?.Name.WithoutTrivia().ToString() != ConnectorType
                || method.ParameterList.Parameters.Count != 2) return false;
            var parameter = method.ParameterList.Parameters[1];
            if (parameter.Type is not PredefinedTypeSyntax predefined || !predefined.Keyword.IsKind(SyntaxKind.ObjectKeyword)
                || parameter.Identifier.ValueText != target.Identifier.ValueText || parameter.Modifiers.Count != 0
                || parameter.AttributeLists.Count != 0 || parameter.Default != null) return false;
            // The supported SDK hookup is a direct switch/body statement. Nested
            // callbacks/local functions may bind an identically named parameter.
            if (assignment.Ancestors().TakeWhile(node => node != method).Any(node => node is not
                    (ExpressionStatementSyntax or SwitchSectionSyntax or SwitchStatementSyntax or BlockSyntax))
                || method.DescendantNodes().OfType<VariableDeclaratorSyntax>().Any(variable => variable.Identifier.ValueText == target.Identifier.ValueText)) return false;
            castType = cast.Type.WithoutTrivia().ToString();
            if (castType.Length == 0) return false;
        }
        handler = name; eventName = eventIdentifier.Identifier.ValueText;
        return true;
    }

    private static ExpressionSyntax Unwrap(ExpressionSyntax expression)
    {
        while (expression is ParenthesizedExpressionSyntax parentheses) expression = parentheses.Expression;
        return expression;
    }

    private static bool TryDirective(SyntaxTree tree, SourceText text, string generatedPath, int statementLine,
        string preparedPath, out int directiveLine, out int mappedLine)
    {
        var expectedDirectiveLine = statementLine - 1;
        directiveLine = expectedDirectiveLine; mappedLine = 0;
        if (directiveLine < 0) return false;
        var directives = tree.GetRoot().DescendantTrivia(descendIntoTrivia: true).Select(trivia => trivia.GetStructure())
            .OfType<LineDirectiveTriviaSyntax>().Where(directive => directive.IsActive
                && text.Lines.GetLineFromPosition(directive.SpanStart).LineNumber == expectedDirectiveLine).ToArray();
        if (directives.Length != 1 || !directives[0].Line.IsKind(SyntaxKind.NumericLiteralToken) || directives[0].File.IsKind(SyntaxKind.None)
            || !int.TryParse(directives[0].Line.ValueText, NumberStyles.None, CultureInfo.InvariantCulture, out mappedLine)
            || mappedLine <= 0 || !SamePath(Resolve(generatedPath, directives[0].File.ValueText), preparedPath)) return false;
        var next = statementLine + 1;
        while (next < text.Lines.Count && string.IsNullOrWhiteSpace(text.Lines[next].ToString())) next++;
        // A stock statement owns only this line region; another code line under
        // the same directive must not inherit the enhanced projection.
        return next < text.Lines.Count && text.Lines[next].ToString().Trim() == "#line default";
    }

    private static bool TryAttribute(PageContext context, string receiver, string castType, string eventName, IdentifierNameSyntax handler, int mappedLine,
        out int originalLine, out int nameColumn, out int valueColumn, out int endColumn)
    {
        originalLine = nameColumn = valueColumn = endColumn = 0;
        var root = context.Document.Root!;
        var targets = castType.Length != 0 ? root.DescendantsAndSelf().ToArray()
            : receiver == "this" ? new[] { root } : root.DescendantsAndSelf()
                .Where(element => (string?)element.Attribute(Xaml + "Name") == receiver).ToArray();
        if (castType.Length == 0 && targets.Length != 1) return false;
        var attributes = targets.SelectMany(element => element.Attributes()).Where(attribute => attribute.Name.NamespaceName.Length == 0
            && attribute.Name.LocalName == eventName && attribute.Value == handler.Identifier.ValueText
            && (castType.Length == 0 || attribute is IXmlLineInfo location && location.HasLineInfo() && location.LineNumber == mappedLine)).ToArray();
        if (attributes.Length != 1 || !RawAttribute(context.Page.PreparedText, attributes[0], out var nameStart, out var valueStart, out var closeQuote)
            || Point(context.Page.PreparedText, nameStart).Line != mappedLine) return false;
        var nameLast = nameStart + eventName.Length - 1;
        var valueLast = closeQuote - 1;
        if (valueLast < valueStart || context.Page.PreparedText.Substring(valueStart, closeQuote - valueStart) != handler.Identifier.ValueText) return false;
        var offsets = new[] { nameStart, nameLast, valueStart, valueLast };
        var locations = new List<(int Line, int Column)>();
        foreach (var offset in offsets)
        {
            var point = Point(context.Page.PreparedText, offset);
            if (!context.Map.TryMap(context.Page.OriginalText, context.Page.PreparedText, point.Line, point.Column, out var line, out var column)) return false;
            locations.Add((line, column));
        }
        if (locations.Any(location => location.Line != locations[0].Line)
            || locations[1].Column - locations[0].Column != eventName.Length - 1
            || locations[3].Column - locations[2].Column != handler.Identifier.ValueText.Length - 1) return false;
        var originalName = Offset(context.Page.OriginalText, locations[0].Line, locations[0].Column);
        if (!RawAttribute(context.Page.OriginalText, originalName, eventName, out var originalValue, out var originalClose)
            || originalValue != Offset(context.Page.OriginalText, locations[2].Line, locations[2].Column)
            || context.Page.OriginalText.Substring(originalValue, originalClose - originalValue) != handler.Identifier.ValueText
            || Point(context.Page.OriginalText, originalClose).Line != locations[0].Line) return false;
        originalLine = locations[0].Line; nameColumn = locations[0].Column; valueColumn = locations[2].Column;
        endColumn = Point(context.Page.OriginalText, originalClose).Column;
        return castType.Length == 0 || HasReceiverProof(context.Proof, castType, eventName,
            handler.Identifier.ValueText, originalLine, nameColumn);
    }

    private static bool HasReceiverProof(XmlElement proof, string castType, string eventName, string handler, int line, int column)
    {
        var matches = proof.ChildNodes.OfType<XmlElement>().Where(entry => entry.Name == "Receiver" && entry.NamespaceURI.Length == 0
            && entry.GetAttribute("CastType") == castType && entry.GetAttribute("ReceiverType") == "global::" + castType
            && entry.GetAttribute("EventName") == eventName && entry.GetAttribute("Handler") == handler
            && entry.GetAttribute("DelegateType") == "global::" + DelegateType
            && entry.GetAttribute("ReceiverAssemblyIdentity").Length != 0
            && entry.GetAttribute("EventDeclaringType").Length != 0 && entry.GetAttribute("EventDeclaringAssemblyIdentity").Length != 0
            && entry.GetAttribute("DelegateAssemblyIdentity").Length != 0
            && int.TryParse(entry.GetAttribute("OriginalLine"), NumberStyles.None, CultureInfo.InvariantCulture, out var entryLine) && entryLine == line
            && int.TryParse(entry.GetAttribute("OriginalColumn"), NumberStyles.None, CultureInfo.InvariantCulture, out var entryColumn) && entryColumn == column).ToArray();
        return matches.Length == 1;
    }

    private static bool RawAttribute(string text, XAttribute attribute, out int nameStart, out int valueStart, out int closeQuote)
    {
        nameStart = valueStart = closeQuote = 0;
        var location = (IXmlLineInfo)attribute;
        if (!location.HasLineInfo()) return false;
        nameStart = Offset(text, location.LineNumber, location.LinePosition);
        return RawAttribute(text, nameStart, attribute.Name.LocalName, out valueStart, out closeQuote);
    }

    private static bool RawAttribute(string text, int nameStart, string name, out int valueStart, out int closeQuote)
    {
        valueStart = closeQuote = 0;
        if (nameStart < 0 || name.Length > text.Length - nameStart || string.CompareOrdinal(text, nameStart, name, 0, name.Length) != 0) return false;
        var cursor = nameStart + name.Length;
        while (cursor < text.Length && text[cursor] is ' ' or '\t') cursor++;
        if (cursor >= text.Length || text[cursor++] != '=') return false;
        while (cursor < text.Length && text[cursor] is ' ' or '\t') cursor++;
        if (cursor >= text.Length || text[cursor] is not ('\'' or '"')) return false;
        var quote = text[cursor++]; valueStart = cursor;
        closeQuote = text.IndexOf(quote, cursor);
        return closeQuote >= cursor && text.Substring(cursor, closeQuote - cursor).IndexOfAny(new[] { '\r', '\n', '&', '\\' }) < 0;
    }

    private static bool TryProof(string encoded, string className, CompilationUnitSyntax root, out XmlElement? proof)
    {
        proof = null;
        if (string.IsNullOrWhiteSpace(encoded)) return false;
        var candidate = Xml(Utf8.GetString(Convert.FromBase64String(encoded))).DocumentElement;
        if (candidate?.Name != "NativeCSharpEventProof" || candidate.NamespaceURI.Length != 0 || candidate.GetAttribute("Version") != "1"
            || candidate.GetAttribute("XClass") != className || candidate.GetAttribute("DelegateType") != DelegateType) return false;
        var rootNamespace = candidate.GetAttribute("RootNamespace");
        if (root.Usings.Any(usingDirective => usingDirective.Alias != null || !usingDirective.StaticKeyword.IsKind(SyntaxKind.None)
            || !usingDirective.GlobalKeyword.IsKind(SyntaxKind.None))) return false;
        var names = root.Usings.Select(usingDirective => usingDirective.Name?.ToString() ?? string.Empty).ToArray();
        var expected = NativeCSharpEventProof.GetUsingNames(rootNamespace);
        if (!names.SequenceEqual(expected) || candidate.GetAttribute("UsingSHA256") != NativeCSharpEventProof.GetUsingFingerprint(names)) return false;
        proof = candidate;
        return true;
    }

    private static bool TryPage(NativeCSharpMappingPage page, string className, XmlElement proof, out PageContext? context)
    {
        context = null;
        if (!Path.IsPathFullyQualified(page.OriginalPath) || page.OriginalPath.IndexOfAny(new[] { '"', '\r', '\n', '\0' }) >= 0
            || page.OriginalByteSHA256.Length != 64 || !page.OriginalByteSHA256.All(character => character is >= '0' and <= '9' or >= 'A' and <= 'F')
            || !NativeXamlSourceMap.TryParse(page.SourceMap, out var map) || map == null || !SamePath(map.OriginalPath, page.OriginalPath)) return false;
        var mapXml = Xml(Utf8.GetString(Convert.FromBase64String(page.SourceMap))).DocumentElement!;
        if (mapXml.GetAttribute("OriginalSHA256") != Hash(page.OriginalText, false) || mapXml.GetAttribute("PreparedSHA256") != Hash(page.PreparedText, false)) return false;
        var document = XDocument.Parse(page.PreparedText, LoadOptions.SetLineInfo | LoadOptions.PreserveWhitespace);
        if ((string?)document.Root?.Attribute(Xaml + "Class") != className) return false;
        context = new PageContext(page, document, map, proof);
        return true;
    }

    private static bool PreparedChecksum(PragmaChecksumDirectiveTriviaSyntax checksum, string prepared)
    {
        var algorithm = checksum.Guid.ValueText.Trim('{', '}');
        if (algorithm.Equals("ff1816ec-aa5e-4d10-87f7-6f4963833460", StringComparison.OrdinalIgnoreCase)) return checksum.Bytes.ValueText == Hash(prepared, true);
        return algorithm.Equals(Sha256Guid.Trim('{', '}'), StringComparison.OrdinalIgnoreCase) && checksum.Bytes.ValueText == Hash(prepared, false);
    }

    private static bool GeneratedRole(string generatedPath, string preparedPath)
    {
        if (!Path.IsPathFullyQualified(preparedPath) || Path.GetFileName(generatedPath) != Path.GetFileNameWithoutExtension(preparedPath) + ".g.cs") return false;
        var prepared = new DirectoryInfo(Path.GetDirectoryName(preparedPath)!);
        var objects = prepared.Parent?.Parent;
        var content = objects?.Parent;
        var wxsg = content?.Parent;
        var intermediate = wxsg?.Parent;
        return prepared.Name == "prepared" && objects?.Name == "objects" && content?.Name == "native-content" && wxsg?.Name == "wxsg"
            && intermediate != null && Path.GetFullPath(generatedPath).StartsWith(intermediate.FullName.TrimEnd(Path.DirectorySeparatorChar)
                + Path.DirectorySeparatorChar, StringComparison.OrdinalIgnoreCase);
    }

    private static XmlDocument Xml(string text)
    {
        using var input = new StringReader(text);
        using var reader = XmlReader.Create(input, new XmlReaderSettings { DtdProcessing = DtdProcessing.Prohibit, XmlResolver = null });
        var document = new XmlDocument { XmlResolver = null }; document.Load(reader); return document;
    }
    private static string Hash(string text, bool sha1)
    {
        using HashAlgorithm hash = sha1 ? SHA1.Create() : SHA256.Create();
        return BitConverter.ToString(hash.ComputeHash(Utf8.GetBytes(text))).Replace("-", string.Empty);
    }
    private static string Resolve(string source, string target) => Path.GetFullPath(Path.IsPathFullyQualified(target)
        ? target : Path.Combine(Path.GetDirectoryName(source)!, target));
    private static bool SamePath(string first, string second) => string.Equals(Path.GetFullPath(first), Path.GetFullPath(second), StringComparison.OrdinalIgnoreCase);
    private static (int Line, int Column) Point(string text, int offset)
    {
        var lines = SourceText.From(text).Lines; var position = lines.GetLinePosition(offset); return (position.Line + 1, position.Character + 1);
    }
    private static int Offset(string text, int line, int column) => SourceText.From(text).Lines[line - 1].Start + column - 1;
    private sealed record PageContext(NativeCSharpMappingPage Page, XDocument Document, NativeXamlSourceMap Map, XmlElement Proof);
}
