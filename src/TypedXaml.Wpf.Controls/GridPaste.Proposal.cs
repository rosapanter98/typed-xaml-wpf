using System.CodeDom.Compiler;
using System.ComponentModel;
using System.Globalization;
using System.Reflection;
using System.Runtime.CompilerServices;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Data;
using System.Windows.Media;

namespace TypedXaml.Wpf.Controls;

public static partial class GridPaste
{
    private readonly record struct Column(DataGridColumn Source, int DisplayIndex, bool ReadOnly, Binding? Binding)
    {
        private bool ThreeState { get; } = Source is DataGridCheckBoxColumn { IsThreeState: true };
        private string? ValuePath { get; } = (Source as DataGridComboBoxColumn)?.SelectedValuePath;
        // PropertyPath remains mutable even on a binding already in use.
        private string? Path { get; } = Binding?.Path?.Path;
        private object? Parameter { get; } = Binding?.Path is { PathParameters.Count: 1 } path ? path.PathParameters[0] : null;
    }

    private static IEnumerable<Column> VisibleColumns(DataGrid grid)
    {
        // Asking WPF for display order also initializes its index map before
        // first layout, when individual columns can still report -1.
        for (var i = 0; i < grid.Columns.Count; i++)
        {
            var column = grid.ColumnFromDisplayIndex(i);
            if (column.Visibility == Visibility.Visible)
                yield return new Column(column, i, column.IsReadOnly, column switch
                {
                    DataGridBoundColumn bound => bound.Binding as Binding,
                    DataGridComboBoxColumn { SelectedValueBinding: Binding value, SelectedValuePath.Length: > 0,
                        SelectedItemBinding: null, TextBinding: null } => value,
                    DataGridComboBoxColumn { SelectedItemBinding: Binding item, SelectedValueBinding: null, TextBinding: null } => item,
                    _ => null
                });
        }
    }

    private static int FindStart(DataGrid grid, DataGridCellInfo anchor)
    {
        var item = anchor.Item;
        var items = grid.Items;
        // A cell selected in the UI carries its precise row occurrence. Both
        // the view cursor and ContainerFromItem can point at another copy.
        if (anchor != new DataGridCellInfo(item, anchor.Column))
        {
            if (grid.ItemContainerGenerator.ContainerFromItem(item) is DataGridRow candidate &&
                IsAnchor(candidate)) return candidate.GetIndex();
            return FindRealized(grid);
        }

        // Programmatic anchors can also refer to unrealized rows, before
        // layout or outside the viewport. Avoid scanning the view if possible.
        var position = items.CurrentPosition;
        if (Matches(position)) return position;
        if (grid.ItemContainerGenerator.ContainerFromItem(item) is DataGridRow row)
        {
            position = row.GetIndex();
            if (Matches(position)) return position;
        }
        position = items.IndexOf(item);
        return Matches(position) ? position : -1;

        bool Matches(int index) => index >= 0 && index < items.Count && ReferenceEquals(items[index], item);

        bool IsAnchor(DataGridRow row) => ReferenceEquals(row.Item, item) && Matches(row.GetIndex()) &&
            anchor.Column.GetCellContent(row)?.Parent is DataGridCell cell && new DataGridCellInfo(cell) == anchor;

        int FindRealized(DependencyObject parent)
        {
            for (int i = 0; i < VisualTreeHelper.GetChildrenCount(parent); i++)
            {
                var child = VisualTreeHelper.GetChild(parent, i);
                if (child is DataGridRow row)
                {
                    if (IsAnchor(row)) return row.GetIndex();
                }
                else if (child is not DataGrid)
                {
                    var index = FindRealized(child);
                    if (index >= 0) return index;
                }
            }
            return -1;
        }
    }

    private static GridPasteError? Prepare(DataGrid grid, string text, GridPasteHandler handler, out List<GridPasteCell> cells)
    {
        cells = [];
        if (text.Length == 0) return new("There is no text to paste.");
        if (!grid.IsEnabled || grid.IsReadOnly) return new("The grid is read-only.");
        if (Editing(grid)) return new("Finish editing the current row before pasting.");
        var anchor = grid.CurrentCell;
        if (!anchor.IsValid) return new("Select a starting cell.");
        var start = FindStart(grid, anchor);
        var columns = VisibleColumns(grid).ToArray();
        var left = Array.FindIndex(columns, c => ReferenceEquals(c.Source, anchor.Column));
        if (left < 0 || start < 0)
            return new("The selected cell is no longer in the view.");

        var language = grid.Language;
        CultureInfo culture;
        try { culture = language.GetSpecificCulture(); }
        catch (InvalidOperationException) { return new("The grid language does not specify a supported culture."); }
        var targets = new Dictionary<(int, Type), Target>();
        var rows = new HashSet<object>(ReferenceEqualityComparer.Instance);
        var members = new HashSet<string>(StringComparer.Ordinal);
        var position = 0;
        var width = 0;
        var row = start;
        do
        {
            if (row >= grid.Items.Count || grid.Items[row] is not { } item ||
                ReferenceEquals(item, CollectionView.NewItemPlaceholder) || item.GetType().IsValueType)
                return new("Paste requires an existing row.", row, columns[left].DisplayIndex);
            if (!rows.Add(item))
                return new("The same item occurs twice in this paste.", row, columns[left].DisplayIndex);
            var container = grid.ItemContainerGenerator.ContainerFromIndex(row) as DataGridRow;
            members.Clear();
            var index = left;
            while (true)
            {
                if (index >= columns.Length) return new("Paste extends past the last visible column.", row);
                var column = columns[index];
                var display = column.DisplayIndex;
                if (width != 0 && index - left >= width)
                    return new("Each pasted row must have the same width.", row, display);
                if (!ReadField(text, ref position, out var field, out var endOfRow))
                    return new("Invalid quotes in pasted text.", row, display);
                if (field.Contains('\0')) return new("Pasted text contains a null character.", row, display);
                if (column.ReadOnly) return new("The column is read-only.", row, display);
                var key = (index, Type: item.GetType());
                if (!targets.TryGetValue(key, out var target))
                {
                    if (!TryGetTarget(column, key.Type, out target))
                        return new("Paste needs a direct editable text or checkbox binding.", row, display);
                    targets.Add(key, target);
                }
                if (container is not null && !TargetsRow(column, container, item))
                    return new("The displayed cell does not bind to this row.", row, display, target.Member);
                if (!members.Add(target.Member))
                    return new("Two columns target the same property.", row, display, target.Member);
                if (!ConvertField(field, target.Type, column.Binding!.ConverterCulture ?? culture, out var value))
                    return new($"Enter a valid value for {target.Member}.", row, display, target.Member);
                cells.Add(new GridPasteCell(item, target.Member, value, row, display));
                index++;
                if (endOfRow) break;
            }
            if (width == 0) width = index - left;
            else if (index - left != width)
                return new("Each pasted row must have the same width.", row, columns[index].DisplayIndex);
            row++;
        } while (position < text.Length);

        // A custom property descriptor can re-enter WPF while targets are being
        // resolved. Never pass a proposal for a previous view to the application.
        if (!ReferenceEquals(GetHandler(grid), handler) || !grid.IsEnabled || grid.IsReadOnly || Editing(grid) ||
            !ReferenceEquals(grid.CurrentItem, anchor.Item) || grid.CurrentCell != anchor ||
            grid.Language != language || !VisibleColumns(grid).SequenceEqual(columns))
            return new("The grid changed. Select the starting cell again.");
        for (var i = 0; i < cells.Count; i += width)
        {
            var cell = cells[i];
            if (cell.RowIndex >= grid.Items.Count || !ReferenceEquals(grid.Items[cell.RowIndex], cell.Item))
                return new(cell, "The row changed. Select the starting cell again.");
        }
        return null;
    }

    // Binding.Source returns null for both an implicit row and an explicit
    // x:Null. Inspect only existing expressions, never create a target or
    // evaluate a binding just to discover its source.
    private static bool TargetsRow(Column column, DataGridRow row, object item)
    {
        var content = column.Source.GetCellContent(row);
        if (content is not null && !ReferenceEquals(content.DataContext, item)) return false;
        var property = content switch
        {
            TextBlock => TextBlock.TextProperty,
            CheckBox => CheckBox.IsCheckedProperty,
            ComboBox => column.Source is DataGridComboBoxColumn { SelectedValueBinding: not null }
                ? ComboBox.SelectedValueProperty : ComboBox.SelectedItemProperty,
            _ => null
        };
        if (property is null || BindingOperations.GetBindingExpressionBase(content!, property) is not { } expression) return true;
        // Generated lookup and enum cells clone the path into a one-way
        // display binding. The clone must still read this row.
        return expression is BindingExpression binding && ReferenceEquals(binding.ParentBinding.Path, column.Binding?.Path) &&
            (binding.Status == BindingStatus.Unattached || ReferenceEquals(binding.DataItem, item));
    }

    private readonly record struct Target(PropertyInfo Property, PropertyDescriptor? Descriptor)
    {
        public string Member => Property.Name;
        public Type Type => Property.PropertyType;
        public object? Read(object row) => Descriptor is null ? Property.GetValue(row) : Descriptor.GetValue(row);
    }

    // Read the binding, never the header, clipboard display binding or sort path.
    // A compiled single-property path carries one writable PropertyDescriptor.
    private static bool TryGetTarget(Column column, Type row, out Target target, bool fill = false)
    {
        target = default;
        if (column.Source is not (DataGridTextColumn or DataGridCheckBoxColumn) &&
            !(fill && column.Source is DataGridComboBoxColumn) ||
            column.Binding is not { Mode: BindingMode.Default or BindingMode.TwoWay, Path: { } path,
                ElementName: null, Source: null, RelativeSource: null, XPath: null, IsAsync: false } binding)
            return false;
        // Formatted compact columns have a display/clipboard converter. Their
        // editors use the underlying value. Never bypass an application converter.
        if (binding.Converter is { } converter && (binding.StringFormat is null ||
            !Equals(binding.ConverterParameter, binding.StringFormat) ||
            converter.GetType().GetCustomAttribute<GeneratedCodeAttribute>()?.Tool != "TypedXaml.Wpf.ColumnFormat"))
            return false;
        var name = path.Path;
        PropertyDescriptor? descriptor = null;
        if (path.PathParameters.Count != 0)
        {
            if (name != "(0)" || path.PathParameters.Count != 1 ||
                path.PathParameters[0] is not PropertyDescriptor property ||
                property.GetType().GetCustomAttribute<GeneratedCodeAttribute>()?.Tool != "TypedXaml.Wpf.WritableProperty" ||
                property.IsReadOnly || !property.ComponentType.IsAssignableFrom(row)) return false;
            name = property.Name;
            descriptor = property;
        }
        if (string.IsNullOrEmpty(name) || typeof(ICustomTypeDescriptor).IsAssignableFrom(row)) return false;
        PropertyInfo? member;
        try { member = row.GetProperty(name, BindingFlags.Instance | BindingFlags.Public); }
        catch (AmbiguousMatchException) { return false; }
        if (member is not { GetMethod.IsPublic: true, SetMethod.IsPublic: true } ||
            member.GetIndexParameters().Length != 0 ||
            member.SetMethod.ReturnParameter.GetRequiredCustomModifiers().Contains(typeof(IsExternalInit)) ||
            descriptor is not null && descriptor.PropertyType != member.PropertyType) return false;
        var type = Nullable.GetUnderlyingType(member.PropertyType) ?? member.PropertyType;
        if (column.Source is DataGridCheckBoxColumn check &&
            (type != typeof(bool) || !check.IsThreeState && type != member.PropertyType)) return false;
        if (column.Source is DataGridComboBoxColumn { SelectedItemBinding: not null } && !type.IsEnum) return false;
        var scalar = !type.IsEnum && (type == typeof(string) || type == typeof(bool) ||
            Type.GetTypeCode(type) is >= TypeCode.SByte and <= TypeCode.Decimal);
        if (!scalar && !(fill && (type.IsEnum || type == typeof(Guid) || type == typeof(DateTime) ||
            type == typeof(DateTimeOffset) || type == typeof(TimeSpan) || type == typeof(DateOnly) || type == typeof(TimeOnly))))
            return false;
        target = new Target(member, descriptor);
        return true;
    }

    private static bool ConvertField(string field, Type destination, CultureInfo culture, out object? value)
    {
        value = null;
        if (destination == typeof(string)) { value = field; return true; }
        var type = Nullable.GetUnderlyingType(destination) ?? destination;
        if (field.Length == 0 && type != destination) return true;
        if (type == typeof(bool))
        {
            if (field is "0" or "1") { value = field == "1"; return true; }
            if (!bool.TryParse(field, out var flag)) return false;
            value = flag;
            return true;
        }

        // Numeric parsers accept misplaced group separators, e.g. "1,5" as
        // fifteen in en-US. Only remove complete, correctly sized groups.
        var number = field.Trim();
        var format = culture.NumberFormat;
        var separator = format.NumberGroupSeparator;
        if (separator.Length > 0 && number.Contains(separator, StringComparison.Ordinal))
        {
            var integerEnd = number.IndexOf(format.NumberDecimalSeparator, StringComparison.Ordinal);
            if (type == typeof(float) || type == typeof(double))
            {
                var exponent = number.AsSpan().IndexOfAny('e', 'E');
                if (exponent >= 0 && (integerEnd < 0 || exponent < integerEnd)) integerEnd = exponent;
            }
            if (integerEnd >= 0 && number.IndexOf(separator, integerEnd, StringComparison.Ordinal) >= 0) return false;
            var integer = integerEnd < 0 ? number : number[..integerEnd];
            if (integer.StartsWith(format.NegativeSign, StringComparison.Ordinal)) integer = integer[format.NegativeSign.Length..];
            else if (integer.StartsWith(format.PositiveSign, StringComparison.Ordinal)) integer = integer[format.PositiveSign.Length..];
            var groups = integer.Split(separator);
            var sizes = format.NumberGroupSizes;
            if (sizes.Length == 0) return false;
            for (var i = groups.Length - 1; i >= 0; i--)
            {
                var size = sizes[Math.Min(groups.Length - 1 - i, sizes.Length - 1)];
                if (groups[i].Length == 0 || !groups[i].All(char.IsAsciiDigit) ||
                    (i == 0 ? size > 0 && groups[i].Length > size : groups[i].Length != size)) return false;
            }
            number = number.Replace(separator, "", StringComparison.Ordinal);
        }
        if (type == typeof(decimal))
        {
            if (!decimal.TryParse(number, NumberStyles.AllowLeadingSign | NumberStyles.AllowDecimalPoint, culture,
                    out var amount)) return false;
            // Decimal.TryParse can silently round a long fractional part.
            var point = number.IndexOf(format.NumberDecimalSeparator, StringComparison.Ordinal);
            if (point >= 0 && number.AsSpan(point + format.NumberDecimalSeparator.Length).TrimEnd('0').Length > amount.Scale)
                return false;
            value = amount;
            return true;
        }
        // AllowThousands also accepts ordinary spaces in cultures that group with
        // non-breaking spaces. Only the groups validated above may be removed.
        if (type == typeof(float))
        {
            if (!float.TryParse(number, NumberStyles.Float, culture, out var single) || !float.IsFinite(single) ||
                single == 0 && HasNonZeroMantissa(number)) return false;
            value = single;
            return true;
        }
        if (type == typeof(double))
        {
            if (!double.TryParse(number, NumberStyles.Float, culture, out var real) || !double.IsFinite(real) ||
                real == 0 && HasNonZeroMantissa(number)) return false;
            value = real;
            return true;
        }
        try
        {
            value = Convert.ChangeType(number, type, culture);
            return true;
        }
        catch (Exception error) when (error is FormatException or OverflowException) { return false; }
    }

    // TryParse reports success when a tiny nonzero value rounds all the way to zero.
    private static bool HasNonZeroMantissa(ReadOnlySpan<char> number)
    {
        var exponent = number.IndexOfAny('e', 'E');
        return (exponent < 0 ? number : number[..exponent]).ContainsAnyInRange('1', '9');
    }

    private static bool ReadField(string text, ref int position, out string value, out bool endOfRow)
    {
        endOfRow = false;
        value = "";
        var start = position;
        if (position < text.Length && text[position] == '"')
        {
            start = ++position;
            while (true)
            {
                var quote = text.IndexOf('"', position);
                if (quote < 0) return false;
                position = quote + 1;
                if (position < text.Length && text[position] == '"') { position++; continue; }
                if (position < text.Length && text[position] is not ('\t' or '\r' or '\n')) return false;
                value = text[start..quote].Replace("\"\"", "\"", StringComparison.Ordinal);
                break;
            }
        }
        else
        {
            while (position < text.Length && text[position] is not ('\t' or '\r' or '\n'))
                if (text[position++] == '"') return false;
            value = text[start..position];
        }
        endOfRow = position == text.Length || text[position] != '\t';
        if (position < text.Length && text[position++] == '\r' && position < text.Length && text[position] == '\n')
            position++;
        return true;
    }
}
