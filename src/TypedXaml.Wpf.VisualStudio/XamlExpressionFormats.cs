using System.ComponentModel.Composition;
using Microsoft.VisualStudio.Text.Classification;
using Microsoft.VisualStudio.Utilities;
using Colors = Microsoft.VisualStudio.Language.StandardClassification.PredefinedClassificationTypeNames;

namespace TypedXaml.Wpf.VisualStudio;

// New classifications inherit the editor theme until the user overrides one
// under Fonts and Colors. Never modify the base classifications used by C#.
internal static class XamlExpressionFormats
{
    internal const string Keyword = "TypedXaml.Keyword";
    internal const string Identifier = "TypedXaml.Identifier";
    internal const string String = "TypedXaml.String";
    internal const string Number = "TypedXaml.Number";
    internal const string Option = "TypedXaml.Option";
    internal const string BracePairLevelOne = "TypedXaml.BracePairLevelOne";
    internal const string BracePairLevelTwo = "TypedXaml.BracePairLevelTwo";
    internal const string BracePairLevelThree = "TypedXaml.BracePairLevelThree";

    [Export(typeof(ClassificationTypeDefinition)), Name(Keyword), BaseDefinition(Colors.Keyword)]
    internal static ClassificationTypeDefinition KeywordType = null!;

    [Export(typeof(EditorFormatDefinition)), Name(Keyword), ClassificationType(ClassificationTypeNames = Keyword)]
    [UserVisible(true), Order(After = Priority.Default)]
    internal sealed class KeywordFormat : ClassificationFormatDefinition
    {
        public KeywordFormat() => DisplayName = "Typed XAML keywords";
    }

    [Export(typeof(ClassificationTypeDefinition)), Name(Identifier), BaseDefinition(Colors.Identifier)]
    internal static ClassificationTypeDefinition IdentifierType = null!;

    [Export(typeof(EditorFormatDefinition)), Name(Identifier), ClassificationType(ClassificationTypeNames = Identifier)]
    [UserVisible(true), Order(After = Priority.Default)]
    internal sealed class IdentifierFormat : ClassificationFormatDefinition
    {
        public IdentifierFormat() => DisplayName = "Typed XAML identifiers";
    }

    [Export(typeof(ClassificationTypeDefinition)), Name(String), BaseDefinition(Colors.String)]
    internal static ClassificationTypeDefinition StringType = null!;

    [Export(typeof(EditorFormatDefinition)), Name(String), ClassificationType(ClassificationTypeNames = String)]
    [UserVisible(true), Order(After = Priority.Default)]
    internal sealed class StringFormat : ClassificationFormatDefinition
    {
        public StringFormat() => DisplayName = "Typed XAML strings";
    }

    [Export(typeof(ClassificationTypeDefinition)), Name(Number), BaseDefinition(Colors.Number)]
    internal static ClassificationTypeDefinition NumberType = null!;

    [Export(typeof(EditorFormatDefinition)), Name(Number), ClassificationType(ClassificationTypeNames = Number)]
    [UserVisible(true), Order(After = Priority.Default)]
    internal sealed class NumberFormat : ClassificationFormatDefinition
    {
        public NumberFormat() => DisplayName = "Typed XAML numbers";
    }

    [Export(typeof(ClassificationTypeDefinition)), Name(Option), BaseDefinition(Colors.SymbolReference)]
    internal static ClassificationTypeDefinition OptionType = null!;

    [Export(typeof(EditorFormatDefinition)), Name(Option), ClassificationType(ClassificationTypeNames = Option)]
    [UserVisible(true), Order(After = Priority.Default)]
    internal sealed class OptionFormat : ClassificationFormatDefinition
    {
        public OptionFormat() => DisplayName = "Typed XAML binding options";
    }

    [Export(typeof(ClassificationTypeDefinition)), Name(BracePairLevelOne), BaseDefinition(Colors.BracePairLevelOne)]
    internal static ClassificationTypeDefinition BracePairLevelOneType = null!;

    [Export(typeof(EditorFormatDefinition)), Name(BracePairLevelOne), ClassificationType(ClassificationTypeNames = BracePairLevelOne)]
    [UserVisible(true), Order(After = Priority.Default)]
    internal sealed class BracePairLevelOneFormat : ClassificationFormatDefinition
    {
        public BracePairLevelOneFormat() => DisplayName = "Typed XAML braces 1";
    }

    [Export(typeof(ClassificationTypeDefinition)), Name(BracePairLevelTwo), BaseDefinition(Colors.BracePairLevelTwo)]
    internal static ClassificationTypeDefinition BracePairLevelTwoType = null!;

    [Export(typeof(EditorFormatDefinition)), Name(BracePairLevelTwo), ClassificationType(ClassificationTypeNames = BracePairLevelTwo)]
    [UserVisible(true), Order(After = Priority.Default)]
    internal sealed class BracePairLevelTwoFormat : ClassificationFormatDefinition
    {
        public BracePairLevelTwoFormat() => DisplayName = "Typed XAML braces 2";
    }

    [Export(typeof(ClassificationTypeDefinition)), Name(BracePairLevelThree), BaseDefinition(Colors.BracePairLevelThree)]
    internal static ClassificationTypeDefinition BracePairLevelThreeType = null!;

    [Export(typeof(EditorFormatDefinition)), Name(BracePairLevelThree), ClassificationType(ClassificationTypeNames = BracePairLevelThree)]
    [UserVisible(true), Order(After = Priority.Default)]
    internal sealed class BracePairLevelThreeFormat : ClassificationFormatDefinition
    {
        public BracePairLevelThreeFormat() => DisplayName = "Typed XAML braces 3";
    }
}
