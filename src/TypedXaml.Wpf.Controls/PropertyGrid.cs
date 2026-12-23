using System.Collections.ObjectModel;
using System.ComponentModel;
using System.ComponentModel.DataAnnotations;
using System.Reflection;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Markup;

namespace TypedXaml.Wpf.Controls;

public sealed class Editor
{
    public string For { get; set; } = "";
    public string? Label { get; set; }
    public string? Unit { get; set; }
    public int? Precision { get; set; }
    public decimal? Min { get; set; }
    public decimal? Max { get; set; }
    public DataTemplate? Template { get; set; }
}

[ContentProperty(nameof(Editors))]
[TemplatedControl]
public sealed partial class PropertyGrid : Control
{
    [DependencyProperty] public partial object? SelectedObject { get; set; }
    [DependencyProperty] public partial bool ShowCategories { get; set; }
    [DependencyProperty("")] public partial string Filter { get; set; }

    partial void OnSelectedObjectChanged(object? value) => Build();
    partial void OnShowCategoriesChanged(bool value) => Build();
    partial void OnFilterChanged(string value) => ApplyFilter();

    public ObservableCollection<Editor> Editors { get; } = [];
    public ReadOnlyObservableCollection<FrameworkElement> Rows { get; }
    public IEnumerable<Field> Fields => Rows.OfType<Field>();

    private readonly ObservableCollection<FrameworkElement> rows = [];

    public PropertyGrid()
    {
        Rows = new(rows);
        Editors.CollectionChanged += (_, _) => Build();
    }

    private void Build()
    {
        // Regrouping the same object must keep each editor, its unsaved text and its Form baseline.
        var previous = Fields.ToArray();
        var reusable = previous.Where(field => ReferenceEquals(field.DataContext, SelectedObject))
            .ToDictionary(field => field.Bind, StringComparer.Ordinal);
        var scope = Form.Owner(this);
        rows.Clear();
        AddRows(reusable, scope);
        var current = Fields.ToHashSet();
        foreach (var field in previous)
            if (!current.Contains(field)) Form.SetOwner(field, null);
        scope?.Arrange(Fields);
    }

    // Rows join the visual tree at a later layout. Track them with the form from the start.
    internal void ScopeFields(Form? form)
    {
        foreach (var field in Fields.ToArray()) Form.SetOwner(field, form);
    }

    private void AddRows(Dictionary<string, Field> reusable, Form? scope)
    {
        if (SelectedObject == null) return;
        // Non-compiled callers can change the collection at runtime. Later overrides win.
        var overrides = new Dictionary<string, Editor>(StringComparer.Ordinal);
        foreach (var editor in Editors)
            if (!string.IsNullOrWhiteSpace(editor.For)) overrides[editor.For] = editor;
        var properties = EnumerateMostDerivedProperties(SelectedObject.GetType())
            .Where(property => property.GetMethod?.IsPublic == true && property.GetIndexParameters().Length == 0 &&
                (Field.Supports(property) || overrides.GetValueOrDefault(property.Name)?.Template != null) &&
                property.GetCustomAttribute<BrowsableAttribute>()?.Browsable != false)
            .Select(property => (Property: property, Display: property.GetCustomAttribute<DisplayAttribute>()))
            .Where(item => item.Display?.GetAutoGenerateField() != false)
            .OrderBy(item => item.Display?.GetOrder() ?? 10000)
            .GroupBy(item => ShowCategories ? item.Display?.GetGroupName() ??
                item.Property.GetCustomAttribute<CategoryAttribute>()?.Category ?? "General" : "");
        foreach (var category in properties)
        {
            if (ShowCategories)
                rows.Add(new TextBlock
                {
                    Text = category.Key,
                    FontWeight = FontWeights.Bold,
                    Margin = new Thickness(0, rows.Count == 0 ? 0 : 16, 0, 0)
                });
            foreach (var (property, _) in category)
            {
                var settings = overrides.GetValueOrDefault(property.Name);
                bool reused = reusable.TryGetValue(property.Name, out var field);
                field ??= new Field();
                field.Label = settings?.Label;
                field.Unit = settings?.Unit;
                field.Min = settings?.Min;
                field.Max = settings?.Max;
                field.Precision = settings?.Precision;
                field.EditorTemplate = settings?.Template;
                field.Margin = new Thickness(0, rows.Count == 0 ? 0 : 10, 0, 0);
                if (!reused)
                {
                    field.DataContext = SelectedObject;
                    field.Bind = property.Name;
                    Form.SetOwner(field, scope);
                }
                rows.Add(field);
            }
        }
        ApplyFilter();
    }

    private void ApplyFilter()
    {
        string filter = Filter?.Trim() ?? "";
        bool Matches(string? value) => value?.Contains(filter, StringComparison.CurrentCultureIgnoreCase) == true;
        // Decide once per category. Hiding and re-showing a matching header
        // invalidates layout even when typing leaves every match unchanged.
        TextBlock? category = null;
        bool categoryMatches = false, hasVisibleField = false;
        void FinishCategory()
        {
            if (category != null)
                category.Visibility = hasVisibleField ? Visibility.Visible : Visibility.Collapsed;
        }

        foreach (var row in rows)
        {
            if (row is TextBlock header)
            {
                FinishCategory();
                category = header;
                categoryMatches = Matches(header.Text);
                hasVisibleField = false;
            }
            else if (row is Field field)
            {
                bool show = categoryMatches || Matches(field.Bind) || Matches(field.Caption);
                row.Visibility = show ? Visibility.Visible : Visibility.Collapsed;
                hasVisibleField |= show;
            }
        }
        FinishCategory();
    }

    private static IEnumerable<PropertyInfo> EnumerateMostDerivedProperties(Type type)
    {
        var seen = new HashSet<string>(StringComparer.Ordinal);
        for (var current = type; current != null; current = current.BaseType)
        {
            foreach (var property in current.GetProperties(BindingFlags.Public | BindingFlags.Instance | BindingFlags.DeclaredOnly))
            {
                if (seen.Add(property.Name))
                    yield return property;
            }
        }
    }
}
