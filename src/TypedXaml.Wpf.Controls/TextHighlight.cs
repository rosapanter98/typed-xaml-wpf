using System.Windows;
using System.Windows.Controls;
using System.Windows.Documents;
using System.Windows.Media;

namespace TypedXaml.Wpf.Controls;

/// <summary>Highlights matching search substrings inside a stock WPF <see cref="TextBlock"/>.</summary>
public static class TextHighlight
{
    private static readonly SolidColorBrush DefaultBrush = CreateDefaultBrush();

    public static readonly DependencyProperty TextProperty = DependencyProperty.RegisterAttached(
        "Text", typeof(string), typeof(TextHighlight), new PropertyMetadata(null, OnChanged));

    public static readonly DependencyProperty QueryProperty = DependencyProperty.RegisterAttached(
        "Query", typeof(string), typeof(TextHighlight), new PropertyMetadata(null, OnChanged));

    public static readonly DependencyProperty HighlightBrushProperty = DependencyProperty.RegisterAttached(
        "HighlightBrush", typeof(Brush), typeof(TextHighlight), new PropertyMetadata(null, OnChanged));

    public static readonly DependencyProperty IgnoreCaseProperty = DependencyProperty.RegisterAttached(
        "IgnoreCase", typeof(bool), typeof(TextHighlight), new PropertyMetadata(true, OnChanged));

    public static string? GetText(TextBlock element) => (string?)element.GetValue(TextProperty);
    public static void SetText(TextBlock element, string? value) => element.SetValue(TextProperty, value);

    public static string? GetQuery(TextBlock element) => (string?)element.GetValue(QueryProperty);
    public static void SetQuery(TextBlock element, string? value) => element.SetValue(QueryProperty, value);

    public static Brush? GetHighlightBrush(TextBlock element) => (Brush?)element.GetValue(HighlightBrushProperty);
    public static void SetHighlightBrush(TextBlock element, Brush? value) => element.SetValue(HighlightBrushProperty, value);

    public static bool GetIgnoreCase(TextBlock element) => (bool)element.GetValue(IgnoreCaseProperty);
    public static void SetIgnoreCase(TextBlock element, bool value) => element.SetValue(IgnoreCaseProperty, value);

    private static SolidColorBrush CreateDefaultBrush()
    {
        var brush = new SolidColorBrush(Color.FromArgb(90, 234, 179, 8));
        brush.Freeze();
        return brush;
    }

    private static void OnChanged(DependencyObject d, DependencyPropertyChangedEventArgs e)
    {
        if (d is not TextBlock block) return;
        UpdateInlines(block);
    }

    private static void UpdateInlines(TextBlock block)
    {
        var text = GetText(block);
        block.Inlines.Clear();
        if (string.IsNullOrEmpty(text)) return;
        var query = GetQuery(block);
        if (string.IsNullOrEmpty(query))
        {
            block.Inlines.Add(new Run(text));
            return;
        }

        var comparison = GetIgnoreCase(block) ? StringComparison.OrdinalIgnoreCase : StringComparison.Ordinal;
        var explicitBrush = GetHighlightBrush(block);

        var index = 0;
        while (index < text.Length)
        {
            var match = text.IndexOf(query, index, comparison);
            if (match < 0)
            {
                block.Inlines.Add(new Run(text.Substring(index)));
                break;
            }
            if (match > index)
                block.Inlines.Add(new Run(text.Substring(index, match - index)));

            var highlighted = new Run(text.Substring(match, query.Length))
            {
                FontWeight = FontWeights.SemiBold
            };
            if (explicitBrush is not null)
                highlighted.Background = explicitBrush;
            else
                highlighted.SetResourceReference(TextElement.BackgroundProperty, Theme.Key("WarningSurface"));
            block.Inlines.Add(highlighted);
            index = match + query.Length;
        }
    }
}
