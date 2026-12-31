using System.Globalization;
using System.Resources;
using System.Windows;
using System.Windows.Data;
using System.Windows.Markup;

namespace TypedXaml.Wpf.Controls;

/// <summary>Optional .resx translations for the built-in text of a view's controls.</summary>
public static class ControlText
{
    public static readonly DependencyProperty SourceProperty = DependencyProperty.RegisterAttached(
        "Source", typeof(ResourceManager), typeof(ControlText),
        new FrameworkPropertyMetadata(null, FrameworkPropertyMetadataOptions.Inherits));

    public static ResourceManager? GetSource(DependencyObject target) => (ResourceManager?)target.GetValue(SourceProperty);
    public static void SetSource(DependencyObject target, ResourceManager? source) => target.SetValue(SourceProperty, source);

    internal static string Get(DependencyObject context, string key, string fallback, params object?[] values)
        => Resolve(GetSource(context), context.GetValue(FrameworkElement.LanguageProperty) as XmlLanguage, key, fallback, values);

    internal static void Bind(FrameworkElement target, DependencyProperty property, string key, string fallback, params object?[] values)
        => target.SetBinding(property, CreateBinding(key, fallback, null, values));

    // FileDialog uses a pair of pipe-separated fields per filter. Resources
    // supply only the caption. Never interpret a translation as a pattern.
    internal static string FileFilter(DependencyObject context, string key, string fallback, string pattern)
    {
        var label = Get(context, key, fallback);
        if (label.Contains('|') || label.Contains('\0')) label = fallback;
        return $"{label} ({pattern})|{pattern}";
    }

    // Owned windows have their own property inheritance tree. Follow the caller's
    // language and resources for the lifetime of the dialog, even during modal waits.
    internal static void Inherit(FrameworkElement target, FrameworkElement source)
    {
        foreach (var property in new[] { SourceProperty, FrameworkElement.LanguageProperty })
            target.SetBinding(property, new Binding { Source = source, Path = new PropertyPath(property), Mode = BindingMode.OneWay });
    }

    internal static MultiBinding CreateBinding(string key, string fallback, string? path, object?[] values)
    {
        var binding = new MultiBinding
        {
            Mode = BindingMode.OneWay,
            Converter = new Translation(key, fallback, values),
            Bindings =
            {
                new Binding { RelativeSource = RelativeSource.Self, Path = new PropertyPath(SourceProperty) },
                new Binding { RelativeSource = RelativeSource.Self, Path = new PropertyPath(FrameworkElement.LanguageProperty) }
            }
        };
        if (path != null) binding.Bindings.Add(new Binding(path));
        return binding;
    }

    private sealed class Translation(string key, string fallback, object?[] arguments) : IMultiValueConverter
    {
        public object Convert(object[] values, Type targetType, object parameter, CultureInfo culture)
        {
            var args = values.Length == 3 ? new[] { values[2] == DependencyProperty.UnsetValue ? null : values[2] } : arguments;
            return Resolve(values[0] as ResourceManager, values[1] as XmlLanguage, key, fallback, args);
        }

        public object[] ConvertBack(object value, Type[] targetTypes, object parameter, CultureInfo culture) =>
            throw new NotSupportedException();
    }

    private static string Resolve(ResourceManager? source, XmlLanguage? language, string key, string fallback, object?[] args)
    {
        if (source == null && args.Length == 0) return fallback;
        CultureInfo culture = CultureInfo.CurrentUICulture;
        try { if (language != null) culture = language.GetEquivalentCulture(); }
        catch (InvalidOperationException) { } // WPF accepts language tags with no .NET culture.
        if (source != null)
        {
            try
            {
                if (source.GetString(key, culture) is { } text && !string.IsNullOrWhiteSpace(text))
                    return args.Length == 0 ? text : string.Format(culture, text, args);
            }
            catch (MissingManifestResourceException) { }
            catch (MissingSatelliteAssemblyException) { }
            catch (InvalidOperationException) { } // The resource exists but is not text.
            catch (FormatException) { } // A malformed translation must not prevent a command.
        }
        return args.Length == 0 ? fallback : string.Format(culture, fallback, args);
    }
}

/// <summary>Use a built-in control label in a custom template. Path supplies one format argument.</summary>
public sealed class ControlStringExtension(string key) : MarkupExtension
{
    public string? Path { get; set; }

    public override object ProvideValue(IServiceProvider serviceProvider)
    {
        var fallback = key switch
        {
            "Add" => "Add",
            "AddItem" => "Add item",
            "AddItemTip" => "Add item (Ctrl+N)",
            "AddTag" => "Add tag...",
            "Browse" => "Browse...",
            "Cancel" => "Cancel",
            "CapsLock" => "Caps Lock is on",
            "ChooseDate" => "Choose date",
            "ChooseDateTip" => "Choose date (Alt+Down)",
            "ChooseItems" => "Choose items",
            "ClearSearch" => "Clear search",
            "ClearShortcut" => "Clear shortcut",
            "Close" => "Close",
            "CommandHelp" => "Use the arrow keys to select, Enter to run and Escape to close.",
            "Copied" => "Copied",
            "Date" => "Date",
            "Decrease" => "Decrease",
            "DecreaseTip" => "Decrease (Down)",
            "Dismiss" => "Dismiss",
            "DropFiles" => "Drop files here or click to browse",
            "EditSelectedItem" => "Edit selected item",
            "FirstPage" => "First page",
            "HexadecimalColor" => "Hexadecimal color",
            "Increase" => "Increase",
            "IncreaseTip" => "Increase (Up)",
            "Items" => "Items",
            "LastPage" => "Last page",
            "Loading" => "Loading",
            "LoadingSuggestions" => "Loading suggestions…",
            "LowerBound" => "Lower bound",
            "MoreActions" => "More actions",
            "MoreActionsTip" => "More actions (Alt+Down)",
            "MoveDown" => "Move down",
            "MoveDownTip" => "Move down (Alt+Down)",
            "MoveUp" => "Move up",
            "MoveUpTip" => "Move up (Alt+Up)",
            "Navigation" => "Navigation",
            "NavigationPane" => "Navigation pane",
            "Next" => "Next",
            "NextPage" => "Next page",
            "NoMatches" => "No matches",
            "NoMatchingCommands" => "No matching commands",
            "NothingHere" => "Nothing here yet",
            "OK" => "OK",
            "Palette" => "Palette",
            "PressShortcut" => "Press shortcut...",
            "Previous" => "Previous",
            "PreviousPage" => "Previous page",
            "Remove" => "Remove",
            "RemoveItem" => "Remove item",
            "RemoveItemTip" => "Remove item (Delete)",
            "RemoveTag" => "Remove tag",
            "RemoveValue" => "Remove {0}",
            "ResizePanes" => "Resize panes",
            "Retry" => "Retry",
            "RetryButton" => "_Retry",
            "Revert" => "Revert",
            "RevertValue" => "Revert {0}",
            "Save" => "Save",
            "SearchCommands" => "Search commands",
            "SearchSuggestions" => "Search suggestions",
            "SelectDate" => "Select date",
            "SelectPath" => "Select a path...",
            "SuggestionsUnavailable" => "Suggestions unavailable",
            "Time" => "Time",
            "UnsavedChanges" => "Unsaved changes",
            "UpperBound" => "Upper bound",
            "ValidationErrors" => "Validation errors",
            _ => throw new ArgumentException($"Unknown control text key '{key}'.", nameof(key))
        };
        return ControlText.CreateBinding(key, fallback, Path, []).ProvideValue(serviceProvider);
    }
}
