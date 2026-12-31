using System;
using System.Collections.Generic;
using System.Collections.Immutable;
using System.ComponentModel.Composition;
using System.Diagnostics;
using System.IO;
using System.Linq;
using System.Runtime.InteropServices;
using System.Threading;
using System.Threading.Tasks;
using Microsoft.CodeAnalysis;
using Microsoft.VisualStudio;
using Microsoft.VisualStudio.Editor;
using Microsoft.VisualStudio.Language.Intellisense;
using Microsoft.VisualStudio.LanguageServices;
using Microsoft.VisualStudio.OLE.Interop;
using Microsoft.VisualStudio.Shell;
using Microsoft.VisualStudio.Threading;
using Microsoft.VisualStudio.Shell.Interop;
using Microsoft.VisualStudio.Text;
using Microsoft.VisualStudio.Text.Editor;
using Microsoft.VisualStudio.Text.Operations;
using Microsoft.VisualStudio.TextManager.Interop;
using Microsoft.VisualStudio.Utilities;
using TypedXaml.Wpf.Generator;
using TypedXaml.Wpf.Core.Binding;
using TypedXaml.Wpf.Core.Framework;
using TypedXaml.Wpf.Core.Native;

namespace TypedXaml.Wpf.VisualStudio;

[Export(typeof(IVsTextViewCreationListener))]
[Export(typeof(ICompletionSourceProvider))]
[Name("Typed XAML binding members")]
[ContentType("XAML")]
[TextViewRole(PredefinedTextViewRoles.Editable)]
internal sealed class XamlBindingMemberCompletionProvider : IVsTextViewCreationListener, ICompletionSourceProvider
{
    [Import] internal IVsEditorAdaptersFactoryService Adapters = null!;
    [Import] internal ICompletionBroker Completion = null!;
    [Import] internal ITextDocumentFactoryService Documents = null!;
    [Import] internal ITextBufferUndoManagerProvider UndoManagers = null!;
    [Import] internal VisualStudioWorkspace Workspace = null!;
    [Import(typeof(SVsServiceProvider))] internal System.IServiceProvider Services = null!;

    public void VsTextViewCreated(IVsTextView adapter)
    {
        ThreadHelper.ThrowIfNotOnUIThread();
        if (Adapters.GetWpfTextView(adapter) is { } view)
            view.Properties.GetOrCreateSingletonProperty(() => new ListMembersCommand(this, adapter, view));
    }

    public ICompletionSource TryCreateCompletionSource(ITextBuffer textBuffer) => new Source(textBuffer);

    internal static async Task<WpfBindingMemberCompletion?> FindMembersAsync(IReadOnlyCollection<Project> contexts,
        IReadOnlyCollection<string> owners, string path, string text, int caret, CancellationToken token, bool attributeName = false) =>
        (await FindMembersCoreAsync(contexts, owners, path, text, caret, token, attributeName).ConfigureAwait(false)).Completion;

    private static async Task<(WpfBindingMemberCompletion? Completion, bool IsSyntaxCompletion)> FindMembersCoreAsync(
        IReadOnlyCollection<Project> contexts,
        IReadOnlyCollection<string> owners, string path, string text, int caret, CancellationToken token, bool attributeName = false)
    {
        var projects = contexts.Where(p => p.Language == LanguageNames.CSharp).ToArray();
        if (!XamlBindingQuickFixProvider.HasCompleteFrameworkCoverage(projects, owners)) return (null, false);
        WpfBindingMemberCompletion? common = null;
        var allSyntax = projects.Length > 0;
        foreach (var project in projects)
        {
            token.ThrowIfCancellationRequested();
            var implicitProperties = XamlBindingQuickFixProvider.UsesImplicitProperties(project);
            var inlineState = attributeName && IsInlineStateAttribute(text, caret);
            var editor36 = XamlBindingQuickFixProvider.SupportsEditor36(project);
            var editor310 = XamlBindingQuickFixProvider.SupportsEditor310(project);
            var editor311 = XamlBindingQuickFixProvider.SupportsEditor311(project);
            var typedSyntax = editor36 && attributeName && WpfTypedXamlSyntaxCompletion.MayBeSyntaxCompletion(text, caret);
            if (attributeName && !implicitProperties && !IsStyleTag(text, caret) && !inlineState &&
                !typedSyntax && TagAt(text, caret) != "Column") return (null, false);
            var scope = await XamlBindingQuickFixProvider.GetEditorInputAsync(project, path, text, token).ConfigureAwait(false);
            if (scope is not { } s) return (null, false);
            if (!attributeName && !XamlFormProperties.Supports(project, "Items.LiveSorting") &&
                caret > 0 && caret <= text.Length)
            {
                var start = text.LastIndexOf('<', caret - 1, Math.Min(65536, caret));
                if (start >= 0)
                {
                    var tag = text.Substring(start + 1, caret - start - 1);
                    if (DetailTarget(tag)) return (null, false);
                    var opening = tag.LastIndexOf('{');
                    if (opening >= 0 && TagName(tag, 0, tag.Length) == "Image" &&
                        TagName(tag, opening + 1, tag.Length) == "Binding" &&
                        !XamlFormProperties.Supports(project, "Image.Phase")) return (null, false);
                    var property = CollectionProperty(tag);
                    if (property is "SortBy" or "GroupBy" && tag.IndexOf(',', tag.LastIndexOf('=') + 1) >= 0 ||
                        property is not null && !XamlFormProperties.Supports(project, "Items.Search") ||
                        !XamlFormProperties.Supports(project, "Form.ValidationSummary") && FormTarget(tag)) return (null, false);
                }
            }
            // Lookup paths and column filter bindings became typed in 3.4. Older
            // compilers still accept the original static-resource column options.
            if (!attributeName && caret > 0 && caret <= text.Length)
            {
                var offset = text.LastIndexOf('<', caret - 1, Math.Min(65536, caret)) + 1;
                var column = offset > 0 && TagName(text, offset, caret) == "Column";
                var tag = column || text.IndexOf(":Form.IsDirty", offset, caret - offset, StringComparison.Ordinal) >= 0
                    ? text.Substring(offset, caret - offset) : null;
                if (tag is not null && TryFindAttributeQuote(tag, out var quote) && quote > 0 &&
                    AttributeName(tag.Substring(0, quote)) is { } attr)
                {
                    if (attr.EndsWith(":Form.IsDirty", StringComparison.Ordinal) && !XamlFormProperties.Supports(project, "Form.IsDirty"))
                    {
                        var start = offset + tag.LastIndexOf(attr, quote, StringComparison.Ordinal);
                        if (XamlFormProperties.AttributeAt(s.Input, s.Compilation, s.Options, start)?.Name.NamespaceName == WpfXmlNamespaces.TypedXaml)
                            return (null, false);
                    }
                    // Let the compiler resolve the column in each project before intersecting candidates.
                    if (column && attr is "Summary" or "Sort" or "ClipboardContentBinding" or "FilterMin" or "FilterMax" &&
                        !XamlFormProperties.Supports(project, "Column." + attr))
                        return (null, false);
                    if (column && !XamlFormProperties.Supports(project, "Column.Sort"))
                    {
                        if (attr is "Filter" or "DisplayMemberPath" or "SelectedValuePath" ||
                            attr == "Lookup" && !tag.Substring(quote + 1).TrimStart().StartsWith("{StaticResource", StringComparison.Ordinal))
                            return (null, false);
                        if (attr == "Bind")
                        {
                            var attrs = ReadStartTagAttributes(text, offset - 1);
                            if (attrs.ContainsKey("Format") && IsEditableColumn(attrs)) return (null, false);
                        }
                    }
                }
            }
            var syntaxCompletion = typedSyntax && s.Compilation.Language == LanguageNames.CSharp &&
                caret >= 0 && caret <= s.Input.Text.Length &&
                s.Input.SourceItemGroup is "Page" or "ApplicationDefinition"
                ? WpfTypedXamlSyntaxCompletion.TryComplete(s.Input, s.Compilation, s.Options, s.Dictionary, caret, token,
                    XamlBindingQuickFixProvider.SupportsEditor38(project), XamlFormProperties.SupportsGrid39(project),
                    XamlBindingQuickFixProvider.SupportsEditor39(project), editor310, editor311)
                : null;
            var isSyntax = syntaxCompletion is not null;
            var current = syntaxCompletion ?? (attributeName || caret < 0 ? null :
                XamlTemplatePartEditor.Find(project, s.Input, s.Compilation, s.Options,
                    new Microsoft.CodeAnalysis.Text.TextSpan(caret, 0), token)?.Complete(caret) ??
                XamlTemplateEditor.Complete(project, s.Input, s.Compilation, s.Options, caret, token, s.Dictionary));
            var implicitExtensions = XamlBindingQuickFixProvider.UsesImplicitExtensions(project);
            current ??= WpfBindingMemberCompletion.Find(s.Input, s.Compilation, s.Options, s.Dictionary,
                caret, token, implicitProperties, attributeName, implicitExtensions,
                supportsGrid35: XamlFormProperties.SupportsGrid35(project), supportsEditor36: editor36,
                supportsGrid37: XamlFormProperties.SupportsGrid37(project),
                supportsGrid38: XamlFormProperties.SupportsGrid38(project),
                supportsGrid39: XamlFormProperties.SupportsGrid39(project),
                supportsEditor39: XamlBindingQuickFixProvider.SupportsEditor39(project),
                supportsEditor310: editor310,
                supportsEditor311: editor311,
                supportsEditor38: XamlBindingQuickFixProvider.SupportsEditor38(project),
                supportsEditor37: XamlBindingQuickFixProvider.SupportsEditor37(project));
            if (typedSyntax && editor310 && current is not null)
            {
                var start = current.Span.Start;
                isSyntax |= start >= 8 && text.Substring(start - 8, 8) == ":Paging." ||
                    start >= 11 && text.Substring(start - 11, 11) == ":GridPaste.";
            }
            // The VSIX can be newer than the project's compiler. Keep older
            // StackPanel spacing, style setters and model members available.
            if (attributeName && !IsStyleTag(text, caret) && !inlineState && !isSyntax)
            {
                var start = caret > 0 ? text.LastIndexOf('<', caret - 1) : -1;
                var control = start >= 0 ? TagName(text, start + 1, caret) : null;
                if (start >= 0 && control == "Column" && !s.Dictionary &&
                    XamlFormProperties.Supports(project, "Column.ClipboardContentBinding"))
                {
                    var wordStart = caret;
                    var wordEnd = caret;
                    while (wordStart > 0 && (char.IsLetterOrDigit(text[wordStart - 1]) || text[wordStart - 1] == '_')) wordStart--;
                    while (wordEnd < text.Length && (char.IsLetterOrDigit(text[wordEnd]) || text[wordEnd] == '_')) wordEnd++;
                    var prefix = text.Substring(wordStart, caret - wordStart);
                    var attrs = ReadStartTagAttributes(text, start);
                    if ("ClipboardContentBinding".StartsWith(prefix, StringComparison.OrdinalIgnoreCase) &&
                        !attrs.ContainsKey("ClipboardContentBinding") &&
                        (current is not null || XamlFormProperties.IsCompactColumnAt(s.Input, s.Compilation, s.Options,
                            wordStart, wordEnd - wordStart, implicitProperties, implicitExtensions, token)))
                    {
                        if (current is null)
                            current = new WpfBindingMemberCompletion(
                                Microsoft.CodeAnalysis.Text.TextSpan.FromBounds(wordStart, wordEnd),
                                ImmutableArray.Create("ClipboardContentBinding"));
                        else if (!current.Members.Contains("ClipboardContentBinding"))
                            current = current with
                            {
                                Members = current.Members.Add("ClipboardContentBinding").Sort(StringComparer.Ordinal)
                            };
                    }
                }
                if (current is not null)
                {
                    var available = current.Members;
                    if (!XamlBindingQuickFixProvider.SupportsSelectionShorthand(project))
                        available = available.Remove("SelectedItems");
                    available = available.RemoveAll(name => !XamlFormProperties.Supports(project,
                        control == "Column" && XamlFormProperties.IsColumnOption(name) ? "Column." + name :
                            WpfImplicitPropertyAliases.OptionalControlProperty(name, control) ??
                            WpfImplicitPropertyAliases.GetCanonicalName(name, control)));
                    if (start >= 0 && control is "DataGrid" or "Column" &&
                        !XamlFormProperties.Supports(project, "Column.Sort"))
                    {
                        var attrs = ReadStartTagAttributes(text, start);
                        if (control == "DataGrid")
                        {
                            if (!attrs.ContainsKey("SortBy") && !attrs.ContainsKey("Items.SortBy"))
                                available = available.Remove("LiveSorting");
                            if (!attrs.ContainsKey("Search") && !attrs.ContainsKey("Items.Search") &&
                                !attrs.ContainsKey("Filter") && !attrs.ContainsKey("Items.Filter"))
                                available = available.Remove("LiveFiltering");
                        }
                        else
                        {
                            if (attrs.ContainsKey("Format"))
                                available = available.Remove("Editable");
                            if (IsEditableColumn(attrs))
                                available = available.Remove("Format");
                        }
                    }
                    current = current with { Members = available };
                    if (current.Members.IsEmpty) return (null, false);
                }
            }
            if (current is null || common is not null &&
                    (common.Span != current.Span || common.Import?.Edits[0] != current.Import?.Edits[0]))
                return (null, false);
            common = common is null ? current : common with
            {
                Members = common.Members.Intersect(current.Members, StringComparer.Ordinal).ToImmutableArray()
            };
            allSyntax &= isSyntax;
            if (common.Members.IsEmpty) return (null, false);
        }
        return (common, common is not null && allSyntax);
    }

    internal static bool CanTrigger(string head, bool typedCharacter, string? attribute = null)
    {
        if (head.StartsWith("}", StringComparison.Ordinal)) return false; // {} escapes the entire attribute.
        var end = 0;
        while (end < head.Length && !char.IsWhiteSpace(head[end])) end++;
        if (end == 0) return false;
        if (end == head.Length && (typedCharacter || !head.StartsWith("=", StringComparison.Ordinal) || head.Length <= 1)) return false;
        var colon = head.IndexOf(':', 0, end);
        if (colon == 0) return false;
        var kind = head.Substring(colon + 1, end - colon - 1);
        if (!typedCharacter && colon < 0 && kind.Length > 1 && kind[0] == '=') kind = "=";
        // Explicit List Members only. Native parsing verifies the Image and its phase directive
        // even if Phase appears after the caret.
        if (kind == "Binding" && attribute is not null && !typedCharacter &&
            TagName(attribute, 0, attribute.Length) == "Image" && attribute.EndsWith("=", StringComparison.Ordinal))
        {
            var name = attribute.Substring(0, attribute.Length - 1).TrimEnd();
            return name.EndsWith("Source", StringComparison.Ordinal) && name.Length > 6 && char.IsWhiteSpace(name[name.Length - 7]);
        }
        // The compiler checks project opt-in, in-scope namespaces and custom extensions.
        if (colon < 0 && kind is not ("=" or "StaticResource") && !WpfNativeXamlDiscovery.IsImplicitExtensionName(kind)) return false;
        if (kind is "Resource" or "StaticResource")
        {
            if (attribute is not null && !attribute.EndsWith("=", StringComparison.Ordinal)) return false;
            return !typedCharacter || head.TrimEnd().Length == end || head.EndsWith("Key=", StringComparison.Ordinal);
        }
        if (kind == "Loc")
        {
            if (attribute is not null && !attribute.EndsWith("=", StringComparison.Ordinal)) return false;
            if (!typedCharacter) return true;
            // The outer attribute can use the same delimiter as the key.
            // Start completion when the closing semicolon finishes its entity.
            var arg = System.Net.WebUtility.HtmlDecode(head.Substring(end)).Trim();
            if (arg.EndsWith(",", StringComparison.Ordinal) ||
                arg.IndexOf(',') >= 0 && arg.EndsWith(".", StringComparison.Ordinal))
                return true;
            if (arg.Length > 0 && arg[arg.Length - 1] is '\'' or '"')
                arg = arg.Substring(0, arg.Length - 1).TrimEnd();
            return arg.Length == 0 || arg.EndsWith("=", StringComparison.Ordinal) &&
                arg.Substring(0, arg.Length - 1).TrimEnd() == "Key";
        }
        if (kind == "Handler")
        {
            if (attribute is null) return false;
            var owner = TagName(attribute, 0, attribute.Length);
            var property = AttributeName(attribute);
            if (!(owner == "Form" && property is "Validator" or "SaveHandler" ||
                  owner is "AutoCompleteBox" or "MultiSelectComboBox" && property == "SuggestAsync")) return false;
            return !typedCharacter || System.Net.WebUtility.HtmlDecode(head.Substring(end)).Trim() is "" or "'" or "\"";
        }
        if (kind is "Expression" or "Visible" or "Not" or "Error" or "Async" or "TemplateBind" or "=")
        {
            var tail = head.TrimEnd();
            return !typedCharacter || tail[tail.Length - 1] is '.' or '{' or ',';
        }
        if (kind == "Call")
        {
            var tail = head.TrimEnd();
            return !typedCharacter || tail.Length == end || tail[tail.Length - 1] is '.' or '(' or ',';
        }
        if (kind == "Bind" && typedCharacter && head.EndsWith("#", StringComparison.Ordinal))
            return head.Substring(end).TrimStart() is "#" or "Path=#";
        return (!typedCharacter || head.EndsWith(".", StringComparison.Ordinal)) &&
            kind is "Bind" or "Format";
    }

    // Avoid starting a compilation for List Members on ordinary WPF attributes.
    // The compiler still verifies the actual XML namespace and template namescope.
    private static bool IsStyleTag(string text, int caret) =>
        TagAt(text, caret) is "Style" or "Template" or "When" or "Set";

    private static bool IsPrefixedSyntaxToken(string tag, out bool endsWithColon)
    {
        endsWithColon = false;
        if (tag.Length == 0 || tag[0] is '/' or '!' or '?') return false;
        var wordStart = tag.Length;
        while (wordStart > 0 && (char.IsLetterOrDigit(tag[wordStart - 1]) || tag[wordStart - 1] is '_' or ':' or '.' or '-'))
            wordStart--;
        if (wordStart > 0 && !char.IsWhiteSpace(tag[wordStart - 1])) return false;
        var token = tag.Substring(wordStart);
        var colon = token.IndexOf(':');
        if (colon <= 0) return false;
        // Dots are valid in XML aliases. A second colon never belongs to a QName.
        if (token.IndexOf(':', colon + 1) >= 0 || token.StartsWith("xmlns:", StringComparison.Ordinal)) return false;
        endsWithColon = colon == token.Length - 1;
        return true;
    }

    private static bool IsInlineStateAttribute(string text, int caret)
    {
        if (caret <= 0 || caret > text.Length) return false;
        var word = caret;
        while (word > 0 && char.IsLetterOrDigit(text[word - 1])) word--;
        if (word <= 1 || text[word - 1] != '.') return false;
        var stateEnd = word - 1;
        var stateStart = stateEnd;
        while (stateStart > 0 && char.IsLetter(text[stateStart - 1])) stateStart--;
        if (stateStart == stateEnd) return false;
        var state = text.Substring(stateStart, stateEnd - stateStart);
        if (!WpfNativeInlineStateSetters.IsStatePrefix(state)) return false;
        if (stateStart == 0) return false;
        if (char.IsWhiteSpace(text[stateStart - 1])) return true;
        if (text[stateStart - 1] != ':') return false;
        var prefixStart = stateStart - 1;
        while (prefixStart > 0 && (char.IsLetterOrDigit(text[prefixStart - 1]) || text[prefixStart - 1] is '_' or '-'))
            prefixStart--;
        return prefixStart > 0 && prefixStart < stateStart - 1 && char.IsWhiteSpace(text[prefixStart - 1]);
    }

    private static bool IsEditableColumn(Dictionary<string, string> attrs) =>
        attrs.TryGetValue("Editable", out var editable) && bool.TryParse(editable, out var isEditable) && isEditable ||
        attrs.TryGetValue("IsReadOnly", out var readOnly) && bool.TryParse(readOnly, out var isReadOnly) && !isReadOnly;

    private static Dictionary<string, string> ReadStartTagAttributes(string text, int tagStart)
    {
        var result = new Dictionary<string, string>(StringComparer.Ordinal);
        var i = tagStart + 1;
        while (i < text.Length && !char.IsWhiteSpace(text[i]) && text[i] is not ('>' or '/')) i++;
        while (i < text.Length)
        {
            while (i < text.Length && char.IsWhiteSpace(text[i])) i++;
            if (i >= text.Length || text[i] is '>' or '/') break;
            var nameStart = i;
            while (i < text.Length && !char.IsWhiteSpace(text[i]) && text[i] is not ('=' or '>' or '/')) i++;
            var name = text.Substring(nameStart, i - nameStart);
            while (i < text.Length && char.IsWhiteSpace(text[i])) i++;
            if (i >= text.Length || text[i] != '=') continue;
            i++;
            while (i < text.Length && char.IsWhiteSpace(text[i])) i++;
            if (i >= text.Length || text[i] is not ('"' or '\'')) continue;
            var quote = text[i++];
            var valueStart = i;
            while (i < text.Length && text[i] != quote) i++;
            var value = text.Substring(valueStart, i - valueStart);
            if (i < text.Length) i++;
            if (name.Length == 0) continue;
            var colon = name.IndexOf(':');
            var key = colon >= 0 && name.IndexOf('.', colon + 1) > 0 ? name.Substring(colon + 1) : name;
            result[key] = value;
        }
        return result;
    }

    private static string? TagAt(string text, int caret)
    {
        if (caret <= 0 || caret > text.Length) return null;
        var start = text.LastIndexOf('<', caret - 1, Math.Min(65536, caret));
        return start < 0 ? null : TagName(text, start + 1, caret);
    }

    private static string TagName(string text, int start, int limit)
    {
        var end = start;
        while (end < limit && !char.IsWhiteSpace(text[end]))
        {
            if (text[end] == ':') start = end + 1;
            end++;
        }
        return text.Substring(start, end - start);
    }

    private static string? CollectionProperty(string tag)
    {
        // A custom control can own a normal binding target called Search or Loading.
        if (TagName(tag, 0, tag.Length) is not ("ListBox" or "ListView" or "DataGrid")) return null;
        var name = AttributeName(tag);
        if (name is null) return null;
        var prefix = name.IndexOf(":Items.", StringComparison.Ordinal);
        if (prefix > 0) name = name.Substring(prefix + ":Items.".Length);
        return name is "SearchMembers" or "SortBy" or "GroupBy" or "Filter" or "Search" or "Loading" ? name : null;
    }

    private static string? AttributeName(string tag)
    {
        var end = tag.LastIndexOf('=');
        if (end < 0) return null;
        while (end > 0 && char.IsWhiteSpace(tag[end - 1])) end--;
        var start = end;
        while (start > 0 && !char.IsWhiteSpace(tag[start - 1])) start--;
        return tag.Substring(start, end - start);
    }

    private static bool DetailTarget(string tag)
    {
        var equals = tag.LastIndexOf('=');
        if (equals < 0) return false;
        var name = tag.Substring(0, equals).TrimEnd();
        return TagName(tag, 0, tag.Length) switch
        {
            "ContentControl" => name.EndsWith(":ContentControl.DetailOf", StringComparison.Ordinal) ||
                name.EndsWith("DetailOf", StringComparison.Ordinal) && name.Length > 8 && char.IsWhiteSpace(name[name.Length - 9]),
            "When" => name.EndsWith("Condition", StringComparison.Ordinal) && name.Length > 9 && char.IsWhiteSpace(name[name.Length - 10]),
            _ => false
        };
    }

    private static bool FormTarget(string tag)
    {
        var equals = tag.LastIndexOf('=');
        if (equals < 0) return false;
        var name = tag.Substring(0, equals).TrimEnd();
        return name.EndsWith(":Form.ValidationSummary", StringComparison.Ordinal) ||
            name.EndsWith(":Button.FocusFirstError", StringComparison.Ordinal) ||
            name.EndsWith("ValidationSummary", StringComparison.Ordinal) && name.Length > 17 && char.IsWhiteSpace(name[name.Length - 18]) ||
            name.EndsWith("FocusFirstError", StringComparison.Ordinal) && name.Length > 15 && char.IsWhiteSpace(name[name.Length - 16]);
    }

    internal static bool InTypedAttribute(string tag, bool typedCharacter) =>
        TryGetTrigger(tag, typedCharacter, out var attributeName) && !attributeName;

    private static bool TryFindAttributeQuote(string tag, out int start)
    {
        // XML entities cannot close the attribute. Ignore inner XAML quotes
        // and completed attributes, even when they contain several format holes.
        start = -1;
        for (var i = 0; i < tag.Length; i++)
        {
            if (start >= 0)
            {
                if (tag[i] == tag[start]) start = -1;
            }
            else if (tag[i] is '\'' or '"') start = i;
            else if (tag[i] == '>') return false;
        }
        return true;
    }

    internal static bool TryGetTrigger(string tag, bool typedCharacter, out bool attributeName)
    {
        attributeName = false;
        if (!TryFindAttributeQuote(tag, out var start)) return false;
        if (start < 0)
        {
            if (IsInlineStateAttribute(tag, tag.Length))
            {
                attributeName = !typedCharacter || tag.EndsWith(".", StringComparison.Ordinal);
                return attributeName;
            }
            if (IsPrefixedSyntaxToken(tag, out var endsWithColon))
            {
                attributeName = !typedCharacter || endsWithColon || tag.EndsWith(":GridPaste.", StringComparison.Ordinal) ||
                    tag.EndsWith(":Paging.", StringComparison.Ordinal);
                return attributeName;
            }
            // Only explicit List Members or continued filtering may request property names.
            // Never take over normal stock WPF completion when a space is typed.
            if (typedCharacter) return false;
            var word = tag.Length;
            while (word > 0 && char.IsLetter(tag[word - 1])) word--;
            attributeName = word > 0 && char.IsWhiteSpace(tag[word - 1]);
            return attributeName;
        }
        var attribute = tag.Substring(0, start).TrimEnd();
        if (attribute.EndsWith("=", StringComparison.Ordinal))
        {
            var name = attribute.Substring(0, attribute.Length - 1).TrimEnd();
            if (name.EndsWith(":TypeArguments", StringComparison.Ordinal))
                return !typedCharacter || start == tag.Length - 1 || tag.EndsWith(":", StringComparison.Ordinal);
            if (XamlTemplatePartEditor.IsName(name, name.Length))
                return !typedCharacter || tag.Substring(start + 1).Equals("PART_", StringComparison.OrdinalIgnoreCase);
            if (name.EndsWith("TargetName", StringComparison.Ordinal) &&
                name.Length > 10 && char.IsWhiteSpace(name[name.Length - 11]) && TagName(name, 0, name.Length) == "Set")
                return !typedCharacter || start == tag.Length - 1;
            if (TagName(name, 0, name.Length) == "Column" && AttributeName(attribute) is "Summary" or "Sort")
                return !typedCharacter || start == tag.Length - 1;
            if (TagName(name, 0, name.Length) == "DataGrid" &&
                (name.EndsWith(":DataGrid.SearchMode", StringComparison.Ordinal) || AttributeName(attribute) == "SearchMode"))
                return !typedCharacter || start == tag.Length - 1;
            if (name.EndsWith("Is", StringComparison.Ordinal) &&
                name.Length > 2 && char.IsWhiteSpace(name[name.Length - 3]) && TagName(name, 0, name.Length) == "Case")
                return !typedCharacter || start == tag.Length - 1;
            if (DetailTarget(attribute) || FormTarget(attribute) || name.EndsWith(":Label.For", StringComparison.Ordinal) ||
                name.EndsWith("For", StringComparison.Ordinal) && name.Length > 3 && char.IsWhiteSpace(name[name.Length - 4]))
                return !typedCharacter || start == tag.Length - 1;
            if (name.EndsWith("Bind", StringComparison.Ordinal) && name.Length > 4 &&
                char.IsWhiteSpace(name[name.Length - 5]) && TagName(name, 0, name.Length) is "Column" or "Field" ||
                TagName(name, 0, name.Length) == "Column" && AttributeName(attribute) is "DisplayMemberPath" or "SelectedValuePath" ||
                TagName(name, 0, name.Length) is "AutoCompleteBox" or "MultiSelectComboBox" && AttributeName(attribute) == "DisplayMemberPath")
                return !typedCharacter || start == tag.Length - 1 || tag.EndsWith(".", StringComparison.Ordinal);
            if (CollectionProperty(attribute) is "SearchMembers" or "SortBy" or "GroupBy" or "Filter")
                return !typedCharacter || start == tag.Length - 1 || tag.TrimEnd().EndsWith(",", StringComparison.Ordinal);
            if (name.EndsWith(":DataGrid.Columns", StringComparison.Ordinal))
                return !typedCharacter || start == tag.Length - 1 || tag.TrimEnd().EndsWith(",", StringComparison.Ordinal);
        }
        do { start++; } while (start < tag.Length && char.IsWhiteSpace(tag[start]));
        return start < tag.Length && tag[start] == '{' && CanTrigger(tag.Substring(start + 1), typedCharacter, attribute);
    }

    internal static bool OwnsCommit(uint command, CompletionSet? selectedSet, CompletionSet typedSet) =>
        ReferenceEquals(selectedSet, typedSet) &&
        command is (uint)VSConstants.VSStd2KCmdID.TAB or (uint)VSConstants.VSStd2KCmdID.RETURN;

    private sealed class ImportCompletion : Completion, ICustomCommit
    {
        private readonly Action<string> commit;

        internal ImportCompletion(string member, Action<string> commit) : base(member)
        {
            this.commit = commit;
            InsertionText = member;
            Description = "Also adds xmlns:tx to this view.";
        }

        public void Commit() => commit(InsertionText);
    }

    private sealed class Source(ITextBuffer buffer) : ICompletionSource
    {
        public void AugmentCompletionSession(ICompletionSession session, IList<CompletionSet> sets)
        {
            if (!session.Properties.TryGetProperty(typeof(Source), out CompletionSet set) ||
                set.ApplicableTo.TextBuffer != buffer) return;
            sets.Insert(0, set);
        }

        public void Dispose() { }
    }

    // The WPF XAML editor uses the synchronous completion broker. Leave its command and
    // completion sources in place while resolving the current Roslyn compilations off the UI thread.
    private sealed class ListMembersCommand : IOleCommandTarget
    {
        private readonly XamlBindingMemberCompletionProvider provider;
        private readonly IWpfTextView view;
        private readonly IOleCommandTarget next;
        private CancellationTokenSource? pending;
        private (ICompletionSession Session, CompletionSet Set, ITextSnapshot Snapshot, Solution Solution,
            string Path, IReadOnlyCollection<string> Owners)? active;

        internal ListMembersCommand(XamlBindingMemberCompletionProvider provider, IVsTextView adapter, IWpfTextView view)
        {
            ThreadHelper.ThrowIfNotOnUIThread();
            this.provider = provider;
            this.view = view;
            ErrorHandler.ThrowOnFailure(adapter.AddCommandFilter(this, out next));
            view.Closed += (_, _) => pending?.Cancel();
        }

        public int QueryStatus(ref Guid group, uint count, OLECMD[] commands, IntPtr text)
        {
            ThreadHelper.ThrowIfNotOnUIThread();
            return next.QueryStatus(ref group, count, commands, text);
        }

        public int Exec(ref Guid group, uint id, uint options, IntPtr input, IntPtr output)
        {
            ThreadHelper.ThrowIfNotOnUIThread();
            var show = group == VSConstants.VSStd2K && id == (uint)VSConstants.VSStd2KCmdID.SHOWMEMBERLIST;
            var typing = group == VSConstants.VSStd2K && id == (uint)VSConstants.VSStd2KCmdID.TYPECHAR;
            var continuing = typing && (pending is not null || active is { } current && !current.Session.IsDismissed &&
                ReferenceEquals(current.Session.SelectedCompletionSet, current.Set));
            pending?.Cancel();
            if (group == VSConstants.VSStd2K && active is { } list && !list.Session.IsDismissed)
            {
                // This session can also contain completion sets supplied by the WPF editor.
                var commit = OwnsCommit(id, list.Session.SelectedCompletionSet, list.Set);
                if (commit &&
                    list.Set.SelectionStatus is { Completion: not null } selection &&
                    (selection.IsSelected || id == (uint)VSConstants.VSStd2KCmdID.TAB) &&
                    ReferenceEquals(list.Snapshot.TextBuffer.CurrentSnapshot, list.Snapshot) &&
                    view.Caret.Position.Point.GetPoint(list.Snapshot, PositionAffinity.Predecessor) is { } caretPosition &&
                    list.Set.ApplicableTo.GetSpan(list.Snapshot) is var applicable &&
                    applicable.Start <= caretPosition && caretPosition <= applicable.End &&
                    ReferenceEquals(provider.Workspace.CurrentSolution, list.Solution) &&
                    provider.Services.GetService(typeof(SVsSolution)) is IVsSolution vs &&
                    XamlProjectOwnership.FindOwners(vs, list.Path) is { } owners &&
                    new HashSet<string>(list.Owners, StringComparer.OrdinalIgnoreCase).SetEquals(owners))
                {
                    list.Session.Commit();
                    return VSConstants.S_OK;
                }
                if (commit || show || continuing || id == (uint)VSConstants.VSStd2KCmdID.CANCEL) list.Session.Dismiss();
            }
            var hr = next.Exec(ref group, id, options, input, output);
            if ((!show && !typing) || view.IsClosed) return hr;
            if (typing)
            {
                var position = view.Caret.Position.BufferPosition;
                if (position.Position == 0) return hr;
                var character = position.Snapshot[position.Position - 1];
                if (character is not ('.' or '(' or '{' or '=' or ',' or '"' or '\'' or ' ' or '_' or ':' or ';' or '#') &&
                    !(continuing && (char.IsLetterOrDigit(character) || character == '@')))
                    return hr;
            }
            var point = view.Caret.Position.Point.GetPoint(b => b.ContentType.IsOfType("XAML") &&
                provider.Documents.TryGetTextDocument(b, out _), PositionAffinity.Predecessor);
            if (point is not { } caret || !provider.Documents.TryGetTextDocument(caret.Snapshot.TextBuffer, out var doc) ||
                !string.Equals(Path.GetExtension(doc.FilePath), ".xaml", StringComparison.OrdinalIgnoreCase)) return hr;
            // Avoid querying the solution while typing ordinary WPF markup.
            // A Format pattern may have several {...} placeholders before the caret.
            // Look back within this tag only. Native parsing verifies the exact operand.
            var start = caret.Position;
            var lowerBound = Math.Max(0, start - 65536);
            while (start > lowerBound && caret.Snapshot[start - 1] != '<') start--;
            var tag = caret.Snapshot.GetText(start, caret.Position - start);
            if (!TryGetTrigger(tag, typing && !continuing, out var attributeName)) return hr;
            var path = Path.GetFullPath(doc.FilePath);
            var request = new CancellationTokenSource();
            pending = request;
            ShowAsync(path, caret, request, attributeName).Forget();
            return hr;
        }

        private static bool TrySelectSet(ICompletionSession session, CompletionSet set, bool startSession)
        {
            var selected = false;
            session.Properties[typeof(Source)] = set;
            try
            {
                if (startSession) session.Start();
                else session.Recalculate();
                if (session.IsDismissed || !session.CompletionSets.Contains(set)) return false;
                session.SelectedCompletionSet = set;
                selected = !session.IsDismissed && ReferenceEquals(session.SelectedCompletionSet, set);
                return selected;
            }
            finally
            {
                if (!selected) RemoveOwnedSet(session, set);
            }
        }

        private static void RemoveOwnedSet(ICompletionSession session, CompletionSet set)
        {
            if (session.Properties.TryGetProperty(typeof(Source), out CompletionSet owned) && ReferenceEquals(owned, set))
                session.Properties.RemoveProperty(typeof(Source));
        }

        private async Task ShowAsync(string path, SnapshotPoint caret, CancellationTokenSource request, bool attributeName)
        {
            var token = request.Token;
            try
            {
                // Return TYPECHAR to the editor before asking the VS project system for
                // owners. A newer keystroke can cancel this request without a COM scan.
                await ThreadHelper.JoinableTaskFactory.SwitchToMainThreadAsync(alwaysYield: true, cancellationToken: token);
                var snapshot = caret.Snapshot;
                if (view.IsClosed || snapshot.TextBuffer.CurrentSnapshot != snapshot ||
                    provider.Services.GetService(typeof(SVsSolution)) is not IVsSolution vs ||
                    XamlProjectOwnership.FindOwners(vs, path) is not { Count: > 0 } owners) return;
                var solution = provider.Workspace.CurrentSolution;
                var (result, describe) = await Task.Run(async () =>
                {
                    var contexts = XamlProjectOwnership.Contexts(solution, owners, token);
                    var text = snapshot.GetText();
                    var (members, isSyntax) = await FindMembersCoreAsync(contexts, owners, path, text, caret.Position, token, attributeName)
                        .ConfigureAwait(false);
                    Func<string, string?>? descriptions = null;
                    if (members is not null && attributeName)
                    {
                        descriptions = isSyntax
                            ? WpfTypedXamlSyntaxCompletion.DescribeMember
                            : TagAt(text, caret.Position) == "Column"
                                ? XamlFormProperties.ColumnDescriptions(contexts)
                                : null;
                    }
                    return (members, descriptions);
                }, token).ConfigureAwait(false);
                if (result is null) return;
                await ThreadHelper.JoinableTaskFactory.SwitchToMainThreadAsync(token);
                if (view.IsClosed || snapshot.TextBuffer.CurrentSnapshot != snapshot ||
                    !ReferenceEquals(solution, provider.Workspace.CurrentSolution) ||
                    view.Caret.Position.Point.GetPoint(snapshot, PositionAffinity.Predecessor) != caret ||
                    XamlProjectOwnership.FindOwners(vs, path) is not { } now ||
                    !new HashSet<string>(owners, StringComparer.OrdinalIgnoreCase).SetEquals(now)) return;

                void CommitImport(string member)
                {
                    ThreadHelper.ThrowIfNotOnUIThread();
                    var buffer = snapshot.TextBuffer;
                    if (view.IsClosed || buffer.CurrentSnapshot != snapshot || buffer.EditInProgress ||
                        !ReferenceEquals(solution, provider.Workspace.CurrentSolution) ||
                        XamlProjectOwnership.FindOwners(vs, path) is not { } current ||
                        !new HashSet<string>(owners, StringComparer.OrdinalIgnoreCase).SetEquals(current) ||
                        result.WithImport(member) is not { } fix) return;
                    if (provider.UndoManagers.GetTextBufferUndoManager(buffer)?.TextBufferUndoHistory is not { } history) return;
                    XamlBindingQuickFixProvider.ApplyEdits(buffer, snapshot, history, fix, CancellationToken.None);
                }

                Completion Item(string name)
                {
                    if (result.Import is not null) return new ImportCompletion(name, CommitImport);
                    var item = new Completion(name) { InsertionText = name };
                    if (describe?.Invoke(name) is { } description) item.Description = description;
                    return item;
                }
                var set = new CompletionSet("TypedXamlMembers", "Typed XAML",
                    snapshot.CreateTrackingSpan(result.Span.Start, result.Span.Length, SpanTrackingMode.EdgeInclusive),
                    result.Members.Select(Item), null);
                var point = snapshot.CreateTrackingPoint(caret.Position, PointTrackingMode.Positive);
                // Reuse an active editor session when it admits supplemental sources.
                var session = provider.Completion.GetSessions(view).FirstOrDefault(s =>
                    !s.IsDismissed && s.GetTriggerPoint(snapshot) == caret);
                if (session is null || !TrySelectSet(session, set, startSession: false))
                {
                    session = provider.Completion.CreateCompletionSession(view, point, true);
                    if (!TrySelectSet(session, set, startSession: true)) return;
                }
                active = (session, set, snapshot, solution, path, owners);
                session.Dismissed += OnDismissed;

                void OnDismissed(object sender, EventArgs args)
                {
                    session.Dismissed -= OnDismissed;
                    RemoveOwnedSet(session, set);
                    if (active is { } current && ReferenceEquals(current.Session, session) &&
                        ReferenceEquals(current.Set, set))
                        active = null;
                }
            }
            catch (OperationCanceledException) when (token.IsCancellationRequested) { }
            catch (Exception error) when (error is COMException or IOException or UnauthorizedAccessException or
                ArgumentException or InvalidOperationException)
            {
                Trace.TraceWarning("Typed XAML member completion could not analyze the active view: {0}", error.Message);
            }
            finally
            {
                await ThreadHelper.JoinableTaskFactory.SwitchToMainThreadAsync();
                if (ReferenceEquals(pending, request)) pending = null;
                request.Dispose();
            }
        }
    }
}
