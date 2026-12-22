using System;
using System.Collections.Generic;
using System.Linq;
using System.Text;
using Microsoft.CodeAnalysis;
using XamlToCSharpGenerator.MiniLanguageParsing.Text;

namespace TypedXaml.Wpf.Core.Binding;

/// <summary>
/// Decodes the quoted-string shorthand and the XML-friendly operator words (AND, OR, LT, GT, LTE, GTE).
/// Lowercase "and" and "or" stay C# pattern combinators where they join two patterns.
/// </summary>
internal static class WpfExpressionText
{
    public static string Normalize(string code, BindingContext? context)
    {
        if (string.IsNullOrWhiteSpace(code)) return string.Empty;
        // The normalizer hands over code between string literals, in source order.
        var aliases = new AliasRewriter(context);
        return CSharpQuotedStringNormalizer.Normalize(code.Trim(), aliases.Rewrite).Trim();
    }

    private sealed class AliasRewriter(BindingContext? context)
    {
        private readonly Stack<Frame> frames = new([new Frame()]);
        private string previous = "";

        private sealed class Frame
        {
            public bool StartsInPattern;
            public bool Pattern;
            public bool PropertyPattern;
            public bool Switch;
        }

        public string Rewrite(string code)
        {
            var result = new StringBuilder(code.Length);
            var index = 0;
            while (index < code.Length)
            {
                var token = ReadToken(code, ref index);
                if (IsTrivia(token))
                {
                    result.Append(token);
                    continue;
                }
                var frame = frames.Peek();
                if (IsWord(token) && previous != "." && previous != "?." && Alias(token) is { } alias)
                {
                    if (token is not ("and" or "or") || !frame.Pattern || !StartsPattern(code, index))
                    {
                        token = alias;
                        if (alias is "&&" or "||") frame.Pattern = false;
                    }
                }
                else
                    Track(token, frame);
                result.Append(token);
                previous = token;
            }
            return result.ToString();
        }

        private void Track(string token, Frame frame)
        {
            switch (token)
            {
                case "is": frame.Pattern = true; break;
                case "(" or "[":
                    var nested = frame.Pattern && (previous is "is" or "not" or "and" or "or" or "(");
                    frames.Push(new Frame { StartsInPattern = nested, Pattern = nested });
                    break;
                case "{":
                    frames.Push(new Frame { Switch = previous == "switch", Pattern = previous == "switch",
                        PropertyPattern = frame.Pattern && previous != "switch" });
                    break;
                case ")" or "]" or "}": if (frames.Count > 1) frames.Pop(); break;
                case ":": frame.Pattern = frame.PropertyPattern; break;
                case ",": frame.Pattern = frame.Switch || frame.StartsInPattern; break;
                case "=>" or "&&" or "||" or "?" or "??" or "==" or "!=" or "switch" or "when": frame.Pattern = false; break;
            }
        }

        /// <summary>A right operand is a pattern unless it can only be an independent Boolean expression.</summary>
        private bool StartsPattern(string code, int index)
        {
            var token = Next(code, ref index);
            while (token == "(") token = Next(code, ref index);
            // A following literal string is outside this code range.
            if (token.Length == 0 || token is "not" or "null" or "{" or "[" or "<" or ">" or "<=" or ">=" ||
                IsWord(token) && Alias(token) is "<" or ">" or "<=" or ">=") return true;
            if (token is "!" or "typeof" or "default" or "new") return false;
            if (token is "-" or "+") token = Next(code, ref index);

            var root = token.TrimStart('@');
            string? member = null;
            var follow = Next(code, ref index);
            while (follow is "." or "::")
            {
                var name = Next(code, ref index);
                member ??= name.TrimStart('@');
                follow = Next(code, ref index);
            }
            if (follow is "==" or "!=" or "<" or ">" or "<=" or ">=" or "is" or "+" or "-" or "*" or "/" or "%" or
                "(" or "[" or "?." or "??" || IsWord(follow) && Alias(follow) is "<" or ">" or "<=" or ">=") return false;
            if (!IsWord(root) || root is "true" or "false") return true;
            return !IsExpressionRoot(root, member);
        }

        private bool IsExpressionRoot(string root, string? member)
        {
            if (root is "sender" or "args" or "Element" or "Parent" or "Item") return true;
            if (context?.DataType is not { } model) return member is null;
            if (TypeMemberFinder.FindProperty(model, root) is { } property)
                return member is null ? !SharesEnumName(property) : ColorColorEnum(property, member) is null;
            return TypeMemberFinder.EnumerateInstanceMemberLookupTypes(model).Any(type => !type.GetMembers(root).IsDefaultOrEmpty) ||
                WpfElementSource.TryResolveDirect(root, context, out _, out _);
        }

        private static string Next(string code, ref int index)
        {
            while (index < code.Length)
            {
                var token = ReadToken(code, ref index);
                if (!IsTrivia(token)) return token;
            }
            return "";
        }

        private static bool IsTrivia(string token) => char.IsWhiteSpace(token[0]) || token.StartsWith("/*", StringComparison.Ordinal);
        private static bool IsWord(string token) => token.Length != 0 && (char.IsLetter(token[0]) || token[0] == '_');

        private static string ReadToken(string code, ref int index)
        {
            var start = index;
            var ch = code[index++];
            if (char.IsWhiteSpace(ch))
                while (index < code.Length && char.IsWhiteSpace(code[index])) index++;
            else if (char.IsLetterOrDigit(ch) || ch == '_')
                while (index < code.Length && (char.IsLetterOrDigit(code[index]) || code[index] == '_' ||
                    char.IsDigit(ch) && code[index] == '.' && index + 1 < code.Length && char.IsDigit(code[index + 1]))) index++;
            else if (ch == '@' && index < code.Length && (char.IsLetter(code[index]) || code[index] == '_'))
                // An escaped identifier is always a name.
                while (index < code.Length && (char.IsLetterOrDigit(code[index]) || code[index] == '_')) index++;
            else if (ch == '/' && index < code.Length && code[index] == '*')
            {
                var end = code.IndexOf("*/", index + 1, StringComparison.Ordinal);
                index = end < 0 ? code.Length : end + 2;
            }
            else if (index < code.Length && code.Substring(start, 2) is "=>" or "&&" or "||" or "??" or "==" or "!=" or "<=" or ">=" or "::")
                index++;
            else if (ch == '?' && index + 1 < code.Length && code[index] == '.' && !char.IsDigit(code[index + 1]))
                index++;
            return code.Substring(start, index - start);
        }

        private static string? Alias(string token) => token.ToUpperInvariant() switch
        {
            "AND" => "&&", "OR" => "||", "LT" => "<", "GT" => ">", "LTE" => "<=", "GTE" => ">=", _ => null
        };
    }

    // An enum is no Boolean operand, so after "or" this name can only be the type.
    private static bool SharesEnumName(IPropertySymbol property)
    {
        var type = property.Type is INamedTypeSymbol { OriginalDefinition.SpecialType: SpecialType.System_Nullable_T } nullable
            ? nullable.TypeArguments[0] : property.Type;
        return type.TypeKind == TypeKind.Enum && type.Name == property.Name;
    }

    /// <summary>
    /// Finds Kind.A when a model property named Kind has the enum type Kind. C# resolves this
    /// name to the type, but qualifying the model property would turn it into an instance access.
    /// </summary>
    internal static IFieldSymbol? ColorColorEnum(IPropertySymbol property, string member)
    {
        var type = property.Type;
        if (type is INamedTypeSymbol { OriginalDefinition.SpecialType: SpecialType.System_Nullable_T } nullable)
        {
            if (member is "Value" or "HasValue") return null;
            type = nullable.TypeArguments[0];
        }
        return type.TypeKind == TypeKind.Enum && type.Name == property.Name
            ? type.GetMembers(member).OfType<IFieldSymbol>().FirstOrDefault(field => field.IsConst && field.HasConstantValue)
            : null;
    }
}
