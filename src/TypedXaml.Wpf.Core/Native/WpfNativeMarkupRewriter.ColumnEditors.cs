using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;
using System.Text;
using System.Xml.Linq;
using Microsoft.CodeAnalysis;
using TypedXaml.Wpf.Core.Binding;
using TypedXaml.Wpf.Core.Emission;
using TypedXaml.Wpf.Core.Framework;

namespace TypedXaml.Wpf.Core.Native;

internal sealed partial class WpfNativeMarkupRewriter
{
    private sealed record ColumnEditor(string TypeName, string? Choices, bool Nullable, bool Numeric);
    private Dictionary<XElement, ColumnEditor>? columnEditors;
    private Dictionary<(string Type, bool Nullable), string>? enumChoices;
    private XName? columnEditorOwner;
    private bool guardNestedEdits;

    private XName ColumnEditorOwner(BindingContext context) =>
        columnEditorOwner ??= XName.Get("__WXSG_ColumnEditors_" + WpfNativeBindingCompiler.Identity(context.Document),
            "clr-namespace:" + context.Document.ClassNamespace);

    private void GuardNestedEdit(XElement column, XElement grid, BindingContext context)
    {
        var owner = ColumnEditorOwner(context);
        var guard = owner.Namespace + (owner.LocalName + ".CheckReceiver");
        grid.SetAttributeValue(guard, "True");
        column.SetAttributeValue(guard, "True");
        guardNestedEdits = true;
    }

    private void PrepareColumnEditor(XElement column, ITypeSymbol type, BindingContext context)
    {
        ColumnEditorOwner(context);
        var value = WpfExpressionPaths.UnwrapNullable(type);
        var nullable = type.OriginalDefinition.SpecialType == SpecialType.System_Nullable_T;
        string? choices = null;
        if (value.TypeKind == TypeKind.Enum)
        {
            if (value.GetAttributes().Any(a => a.AttributeClass?.ToDisplayString() == "System.FlagsAttribute"))
                return;
            enumChoices ??= new();
            var key = (value.ToDisplayString(SymbolDisplayFormat.FullyQualifiedFormat), nullable);
            if (!enumChoices.TryGetValue(key, out choices))
                enumChoices.Add(key, choices = "Choices" + enumChoices.Count.ToString(CultureInfo.InvariantCulture));
        }
        (columnEditors ??= new()).Add(column,
            new ColumnEditor(value.Name, choices, nullable, WpfCompiledBinding.IsNumericColumn(value)));
    }

    private bool ApplyColumnEditor(XElement column)
    {
        if (columnEditors is null || !columnEditors.TryGetValue(column, out var editor)) return false;
        var owner = columnEditorOwner!;
        var prefix = Qualify(owner.NamespaceName);
        if (editor.Choices is { } choices)
        {
            column.Name = owner.Namespace + (owner.LocalName + "_Enum");
            var x = column.GetPrefixOfNamespace(WpfXmlNamespaces.Xaml) ?? Qualify(WpfXmlNamespaces.Xaml);
            column.SetAttributeValue("ItemsSource", "{" + x + ":Static " + prefix + ":" + owner.LocalName + "." + choices + "}");
            if (editor.Nullable)
                column.Add(new XElement(XName.Get("DataGridComboBoxColumn.EditingElementStyle", WpfXmlNamespaces.Presentation),
                    new XElement(NullableEnumEditor.Style)));
            return true;
        }

        column.Name = editor.Numeric ? owner.Namespace + (owner.LocalName + "_Number") : owner;
        if (editor.Numeric && editor.TypeName is "Double" or "Single")
            column.SetAttributeValue("RoundTrip", "True");
        var style = new XElement(TextEditor.Style);
        if (editor.TypeName is "DateTime" or "DateOnly" or "DateTimeOffset")
            style.Add(new XElement(CalendarEditor.Template));
        column.Add(new XElement(XName.Get("DataGridTextColumn.EditingElementStyle", WpfXmlNamespaces.Presentation), style));
        return true;
    }

    // An untemplated null item has no content and only a few pixels of padding.
    // Give it a visible label in the dropdown without replacing the actual null.
    private static class NullableEnumEditor
    {
        internal static readonly XElement Style = XElement.Parse("""
            <Style TargetType="ComboBox" BasedOn="{x:Static DataGridComboBoxColumn.DefaultEditingElementStyle}"
                xmlns="http://schemas.microsoft.com/winfx/2006/xaml/presentation"
                xmlns:x="http://schemas.microsoft.com/winfx/2006/xaml">
                <Setter Property="ItemTemplate">
                    <Setter.Value>
                        <DataTemplate>
                            <TextBlock Text="{Binding TargetNullValue=(blank)}"/>
                        </DataTemplate>
                    </Setter.Value>
                </Setter>
            </Style>
            """);
    }

    // Keep the native text editor and its keyboard, selection, validation and commit
    // behavior. The calendar changes just the date in the pending text.
    private static class CalendarEditor
    {
        internal static readonly XElement Template = XElement.Parse("""
            <Setter Property="Template" xmlns="http://schemas.microsoft.com/winfx/2006/xaml/presentation"
                xmlns:x="http://schemas.microsoft.com/winfx/2006/xaml">
                <Setter.Value>
                    <ControlTemplate TargetType="TextBox">
                        <DockPanel Background="{TemplateBinding Background}">
                            <DatePicker x:Name="CalendarPicker" DockPanel.Dock="Right" Width="24"
                                Focusable="False" IsTabStop="False" AutomationProperties.Name="Choose date">
                                <DatePicker.Template>
                                    <ControlTemplate TargetType="DatePicker">
                                        <Grid>
                                            <Button x:Name="PART_Button" Focusable="False" Content="▾" ToolTip="Choose date"/>
                                            <Popup x:Name="PART_Popup" Placement="Bottom" StaysOpen="False" AllowsTransparency="True"/>
                                        </Grid>
                                    </ControlTemplate>
                                </DatePicker.Template>
                            </DatePicker>
                            <ScrollViewer x:Name="PART_ContentHost" Focusable="False"
                                HorizontalScrollBarVisibility="Hidden" VerticalScrollBarVisibility="Hidden"/>
                        </DockPanel>
                    </ControlTemplate>
                </Setter.Value>
            </Setter>
            """);
    }

    internal string EmitColumnEditors(string classNamespace, string? cellQueue)
    {
        if (IsDesignerPreview || columnEditorOwner is null && lookupColumns is null && columnSummaries is null &&
            directColumns is null && selectionKeyMatchers is null) return string.Empty;
        var source = new StringBuilder("#nullable disable\n");
        if (classNamespace.Length != 0)
            source.Append("namespace ").Append(string.Join(".", classNamespace.Split('.').Select(CodeGenUtilities.EscapeIdentifier))).AppendLine("\n{");
        if (columnEditorOwner is not null) EmitEditorHelpers(source, columnEditorOwner.LocalName);
        if (enumChoices is not null || lookupColumns is not null)
        {
            var label = (columnEditorOwner?.LocalName ?? lookupColumns!.Values.First().Name.LocalName) + "_Label";
            if (enumChoices is not null || (lookupColumns is not null && lookupColumns.Values.Any(c => c.Id >= 0)))
                source.AppendLine(EmitChoiceLabel(label));
            if (enumChoices is not null) source.AppendLine(EmitEnumColumn(columnEditorOwner!.LocalName, label));
            if (lookupColumns is not null) source.AppendLine(EmitLookupColumn(label));
        }
        if (columnSummaries is not null) source.AppendLine(EmitColumnSummaries());
        if (selectionKeyMatchers is not null) source.Append(selectionKeyMatchers);
        if (directColumns is not null) source.AppendLine(EmitDirectColumns(cellQueue));
        if (classNamespace.Length != 0) source.AppendLine("}");
        return source.ToString();
    }

    private void EmitEditorHelpers(StringBuilder source, string owner)
    {
        var types = columnEditors?.Values.Where(editor => editor.Choices is null && !editor.Numeric)
            .Select(editor => editor.TypeName).ToArray() ?? Array.Empty<string>();
        source.Append(types.Length == 0 ? "public static class " : "public sealed class ").Append(owner);
        if (types.Length != 0) source.Append(" : global::System.Windows.Controls.DataGridTextColumn");
        source.AppendLine("\n{");
        if (enumChoices is not null)
        {
            foreach (var pair in enumChoices)
                source.Append("    public static global::System.Collections.IEnumerable ").Append(pair.Value)
                    .Append(" { get; } = Choices(typeof(").Append(pair.Key.Type).Append("), ")
                    .Append(pair.Key.Nullable ? "true" : "false").AppendLine(");");
            source.AppendLine("""
                    private static global::System.Collections.IEnumerable Choices(global::System.Type type, bool nullable)
                    {
                        var items = new global::System.Collections.Generic.List<object>();
                        if (nullable) items.Add(null);
                        foreach (var value in global::System.Enum.GetValues(type))
                            if (items.Count == 0 || !value.Equals(items[items.Count - 1])) items.Add(value);
                        return items.AsReadOnly();
                    }
                """);
        }
        if (guardNestedEdits) source.AppendLine(EmitReceiverGuard(owner));
        if (types.Length != 0) source.AppendLine(EmitTemporalEditor(owner, types));
        source.AppendLine("}");
        if (columnEditors?.Values.Any(editor => editor.Numeric) == true)
        {
            source.Append("public sealed class ").Append(owner)
                .AppendLine("_Number : global::System.Windows.Controls.DataGridTextColumn\n{");
            var floating = columnEditors.Values.Any(editor => editor.Numeric && editor.TypeName is "Double" or "Single");
            if (floating) source.AppendLine(FloatingPointEditor);
            source.AppendLine(EmitUnformattedEditor(temporal: false, floating: floating));
            source.AppendLine("}");
        }
    }

    // A lookup resolves the row value to a choice and follows its display path.
    // An enum needs only the row value. Both use the same WPF text-column style.
    private static string EmitChoiceLabel(string label) => $$"""
        internal sealed class {{label}} : global::System.Windows.Controls.TextBlock
        {
            internal {{label}}()
            {
                Style = global::System.Windows.Controls.DataGridTextColumn.DefaultElementStyle;
                VerticalAlignment = global::System.Windows.VerticalAlignment.Center;
            }
        }
        """;

    // Keep a ComboBox only for the active editor. Sharing its TwoWay binding
    // with the display would allow a recycled TextBlock to write to a row.
    private static string EmitEnumColumn(string owner, string label) => $$"""
        public sealed class {{owner}}_Enum : global::System.Windows.Controls.DataGridComboBoxColumn
        {
            private global::System.Windows.Data.Binding display;

            protected override void RefreshCellContent(global::System.Windows.FrameworkElement element, string propertyName)
            {
                if (!(element is global::System.Windows.Controls.DataGridCell cell)) return;
                if (cell.Content is {{label}} text)
                {
                    if (propertyName == "SelectedItemBinding" &&
                        SelectedItemBinding is global::System.Windows.Data.Binding binding && binding.Path != null)
                    {
                        if (display == null || display.Path != binding.Path)
                            display = new global::System.Windows.Data.Binding
                            {
                                Path = binding.Path, Mode = global::System.Windows.Data.BindingMode.OneWay
                            };
                        text.SetBinding(global::System.Windows.Controls.TextBlock.TextProperty, display);
                    }
                    return;
                }
                base.RefreshCellContent(element, propertyName);
            }

            protected override global::System.Windows.FrameworkElement GenerateElement(
                global::System.Windows.Controls.DataGridCell cell, object item)
            {
                var text = new {{label}}();
                if (SelectedItemBinding is global::System.Windows.Data.Binding binding && binding.Path != null)
                {
                    if (display == null || display.Path != binding.Path)
                        display = new global::System.Windows.Data.Binding
                        {
                            Path = binding.Path, Mode = global::System.Windows.Data.BindingMode.OneWay
                        };
                    text.SetBinding(global::System.Windows.Controls.TextBlock.TextProperty, display);
                }
                return text;
            }
        }
        """;

    // A BindingGroup cannot commit a dirty path without a leaf receiver.
    private string EmitReceiverGuard(string owner) => $$"""
            public static readonly global::System.Windows.DependencyProperty CheckReceiverProperty =
                global::System.Windows.DependencyProperty.RegisterAttached("CheckReceiver", typeof(bool), typeof({{owner}}),
                    new global::System.Windows.PropertyMetadata(false, ReceiverChanged));

            public static bool GetCheckReceiver(global::System.Windows.DependencyObject target) =>
                (bool)target.GetValue(CheckReceiverProperty);

            public static void SetCheckReceiver(global::System.Windows.DependencyObject target, bool value) =>
                target.SetValue(CheckReceiverProperty, value);

            private static void ReceiverChanged(global::System.Windows.DependencyObject target,
                global::System.Windows.DependencyPropertyChangedEventArgs args)
            {
                if (!(target is global::System.Windows.Controls.DataGrid grid)) return;
                grid.BeginningEdit -= CheckBeginning;
                grid.CellEditEnding -= CheckEnding;
                if (!(bool)args.NewValue) return;
                grid.BeginningEdit += CheckBeginning;
                grid.CellEditEnding += CheckEnding;
            }

            private static void CheckBeginning(object sender, global::System.Windows.Controls.DataGridBeginningEditEventArgs args)
            {
                if (!GetCheckReceiver(args.Column)) return;
                var display = args.Column.GetCellContent(args.Row);
                var row = args.Row.Item;
                // A direct cell has no text expression. A styled cell may bind
                // to a different object. Check the actual row in either case.
                var checkRow = !global::System.Object.ReferenceEquals(display?.DataContext, row) ||
                    display is global::System.Windows.Controls.TextBlock text &&
                    !global::System.Windows.Data.BindingOperations.IsDataBound(text, global::System.Windows.Controls.TextBlock.TextProperty);
                if (checkRow && MissingColumnReceiver(args.Column, row) is bool missing)
                {
                    if (missing) args.Cancel = true;
                    return;
                }
                if (Unresolved(display)) args.Cancel = true;
            }

            private static bool? MissingColumnReceiver(global::System.Windows.Controls.DataGridColumn column, object row)
            {
                if (column is global::System.Windows.Controls.DataGridBoundColumn bound)
                    return bound.Binding is global::System.Windows.Data.Binding binding ? MissingReceiver(binding, row) : null;
                if (column is global::System.Windows.Controls.DataGridComboBoxColumn combo)
                {
                    var selectedValue = combo.SelectedValueBinding is global::System.Windows.Data.Binding valueBinding
                        ? MissingReceiver(valueBinding, row) : null;
                    if (selectedValue == true) return true;
                    var selectedItem = combo.SelectedItemBinding is global::System.Windows.Data.Binding itemBinding
                        ? MissingReceiver(itemBinding, row) : null;
                    if (selectedItem == true) return true;
                    return selectedValue ?? selectedItem;
                }
                return null;
            }

            private static bool UsesDataContext(global::System.Windows.Data.Binding binding)
            {
                // Binding.Source returns null for both an explicit null and an unset source.
                // Probe on a disconnected target so WPF resolves the difference without reading a row.
                var disconnected = global::System.Windows.Data.BindingOperations.DisconnectedSource;
                var probe = new global::System.Windows.FrameworkContentElement { DataContext = disconnected };
                var tag = global::System.Windows.FrameworkContentElement.TagProperty;
                var expression = probe.SetBinding(tag, binding) as global::System.Windows.Data.BindingExpression;
                var usesContext = global::System.Object.ReferenceEquals(expression?.DataItem, disconnected);
                global::System.Windows.Data.BindingOperations.ClearBinding(probe, tag);
                return usesContext;
            }

            private static bool TryParseParameter(string segment, int count, out int index)
            {
                index = -1;
                if (segment.Length < 3 || segment[0] != '(' || segment[segment.Length - 1] != ')') return false;
                for (var i = 1; i < segment.Length - 1; i++)
                    if (segment[i] < '0' || segment[i] > '9') return false;
                return int.TryParse(segment.Substring(1, segment.Length - 2),
                    global::System.Globalization.NumberStyles.None,
                    global::System.Globalization.CultureInfo.InvariantCulture, out index) && index < count;
            }

            private static bool IsPropertyName(string segment)
            {
                if (segment.Length == 0) return false;
                var first = segment[0];
                if (!(char.IsLetter(first) || first == '_')) return false;
                for (var i = 1; i < segment.Length; i++)
                {
                    var c = segment[i];
                    if (!(char.IsLetterOrDigit(c) || c == '_')) return false;
                }
                return true;
            }

            // Null means an application-supplied binding owns path resolution.
            // Stop before the leaf so beginning an edit never reads its value here.
            private static bool? MissingReceiver(global::System.Windows.Data.Binding binding, object receiver)
            {
                var path = binding.Path;
                var text = path?.Path;
                if (binding.Source != null || binding.RelativeSource != null || binding.ElementName != null ||
                    binding.XPath != null || string.IsNullOrEmpty(text) || text.IndexOf('.') < 0) return null;
                var parts = text.Split('.');
                if (parts.Length < 2) return null;
                var steps = path.PathParameters;
                var stepCount = steps == null ? 0 : steps.Count;
                for (var i = 0; i < parts.Length; i++)
                {
                    if (TryParseParameter(parts[i], stepCount, out var paramIndex))
                    {
                        if (i < parts.Length - 1)
                        {
                            var step = steps[paramIndex];
                            if (!(step is global::System.ComponentModel.PropertyDescriptor ||
                                step is global::System.Windows.DependencyProperty ||
                                step is global::System.Reflection.PropertyInfo pi && pi.CanRead && pi.GetIndexParameters().Length == 0))
                                return null;
                        }
                    }
                    else if (!IsPropertyName(parts[i]))
                        return null;
                }
                if (!UsesDataContext(binding)) return null;
                if (receiver == null || global::System.Object.ReferenceEquals(receiver, global::System.Windows.Data.CollectionView.NewItemPlaceholder))
                    return true;
                try
                {
                    for (var i = 0; i < parts.Length - 1; i++)
                    {
                        if (TryParseParameter(parts[i], stepCount, out var paramIndex))
                        {
                            var step = steps[paramIndex];
                            if (step is global::System.ComponentModel.PropertyDescriptor member)
                                receiver = member.GetValue(receiver);
                            else if (step is global::System.Windows.DependencyProperty dp)
                            {
                                if (!(receiver is global::System.Windows.DependencyObject target)) return true;
                                receiver = target.GetValue(dp);
                            }
                            else if (step is global::System.Reflection.PropertyInfo property)
                                receiver = property.GetValue(receiver, null);
                            else
                                return null;
                        }
                        else
                        {
                            var member = global::System.ComponentModel.TypeDescriptor.GetProperties(receiver).Find(parts[i], false);
                            if (member == null && receiver is global::System.Windows.DependencyObject)
                                member = global::System.ComponentModel.DependencyPropertyDescriptor.FromName(parts[i], receiver.GetType(), receiver.GetType());
                            if (member == null) return null;
                            receiver = member.GetValue(receiver);
                        }
                        if (receiver == null || receiver == global::System.Windows.DependencyProperty.UnsetValue) return true;
                    }
                    return false;
                }
                catch (global::System.Exception error) when (!(error is global::System.OutOfMemoryException ||
                    error is global::System.StackOverflowException || error is global::System.AccessViolationException ||
                    error is global::System.OperationCanceledException))
                {
                    return true;
                }
            }

            private static void CheckEnding(object sender, global::System.Windows.Controls.DataGridCellEditEndingEventArgs args)
            {
                if (args.EditAction == global::System.Windows.Controls.DataGridEditAction.Commit &&
                    GetCheckReceiver(args.Column) && Unresolved(args.EditingElement)) args.Cancel = true;
            }

            private static bool Unresolved(global::System.Windows.FrameworkElement element)
            {
                if (element == null) return false;
                var values = element.GetLocalValueEnumerator();
                while (values.MoveNext())
                    if (values.Current.Value is global::System.Windows.Data.BindingExpression binding &&
                        binding.Status == global::System.Windows.Data.BindingStatus.PathError &&
                        (binding.ParentBinding.Path?.PathParameters.Count > 1 ||
                         binding.ParentBinding.Path?.Path?.IndexOf('.') >= 0)) return true;
                return false;
            }
        """;

    // The display binding owns StringFormat and copy conversion. An editor must
    // start from the original value so editing a rounded amount cannot truncate it.
    // Framework can shorten G to 15/7 digits and even R can lose a digit.
    // Only expand to G17/G9 if reading the shorter text would change the value.
    private const string FloatingPointEditor = """
            public bool RoundTrip { get; set; }

            private sealed class FloatingPointText : global::System.Windows.Data.IValueConverter
            {
                internal static readonly FloatingPointText Instance = new FloatingPointText();

                public object Convert(object value, global::System.Type target, object parameter, global::System.Globalization.CultureInfo culture)
                {
                    const global::System.Globalization.NumberStyles style = global::System.Globalization.NumberStyles.Float;
                    if (value is double d)
                    {
                        var text = d.ToString("R", culture);
                        return double.TryParse(text, style, culture, out var parsed) && parsed.Equals(d)
                            ? text : d.ToString("G17", culture);
                    }
                    if (value is float f)
                    {
                        var text = f.ToString("R", culture);
                        return float.TryParse(text, style, culture, out var parsed) && parsed.Equals(f)
                            ? text : f.ToString("G9", culture);
                    }
                    return value;
                }

                // Leave blank handling, validation and source conversion to WPF.
                public object ConvertBack(object value, global::System.Type target, object parameter, global::System.Globalization.CultureInfo culture) => value;
            }
        """;

    private static string EmitUnformattedEditor(bool temporal, bool floating = false) => $$"""
            protected override global::System.Windows.FrameworkElement GenerateEditingElement(
                global::System.Windows.Controls.DataGridCell cell, object item)
            {
                var box = (global::System.Windows.Controls.TextBox)base.GenerateEditingElement(cell, item);
                var source = (global::System.Windows.Data.Binding)Binding;
                box.SetBinding(global::System.Windows.Controls.TextBox.TextProperty, new global::System.Windows.Data.Binding
                {
                    Path = source.Path,
                    Mode = global::System.Windows.Data.BindingMode.TwoWay,
                    UpdateSourceTrigger = source.UpdateSourceTrigger,
                    ValidatesOnExceptions = true,
                    ValidatesOnDataErrors = source.ValidatesOnDataErrors,
                    ValidatesOnNotifyDataErrors = source.ValidatesOnNotifyDataErrors,
                    NotifyOnValidationError = source.NotifyOnValidationError,
                    ConverterCulture = source.ConverterCulture,
                    {{(temporal ? "Converter = new EditValue()" :
                        (floating ? "Converter = RoundTrip ? FloatingPointText.Instance : null, " : "") + "TargetNullValue = source.TargetNullValue")}}
                });
                return box;
            }
        """;

    // A column is shared across rows. Keep original Kind on the active editor only,
    // and never reference DateOnly/TimeOnly in projects that do not use them.
    private static string EmitTemporalEditor(string owner, string[] types) => $$"""
            private static readonly global::System.Globalization.CultureInfo Invariant = global::System.Globalization.CultureInfo.InvariantCulture;
        {{EmitUnformattedEditor(temporal: true)}}
        {{(types.Any(type => type is "DateOnly" or "DateTime" or "DateTimeOffset") ? EmitCalendarSelection(owner) : "")}}

            private sealed class EditValue : global::System.Windows.Data.IValueConverter
            {
                private static readonly string[] DateTimeFormats =
                    new[] { "yyyy-MM-dd HH:mm:ss.FFFFFFF", "yyyy-MM-ddTHH:mm:ss.FFFFFFF", "yyyy-MM-dd H:mm:ss.FFFFFFF", "yyyy-MM-dd H:mm:ss", "yyyy-MM-dd H:mm", "yyyy-MM-ddTHH:mm", "yyyy-MM-dd" };
                private static readonly string[] DateTimeOffsetFormats =
                    new[] { "yyyy-MM-dd HH:mm:ss.FFFFFFF zzz", "yyyy-MM-ddTHH:mm:ss.FFFFFFF zzz", "yyyy-MM-dd H:mm:ss.FFFFFFF zzz", "yyyy-MM-dd HH:mm:ss.FFFFFFFK", "yyyy-MM-ddTHH:mm:ss.FFFFFFFK", "yyyy-MM-dd H:mm:ss zzz", "yyyy-MM-dd H:mm zzz", "yyyy-MM-dd H:mm:ssK", "yyyy-MM-dd H:mmK", "yyyy-MM-ddTHH:mmK" };
        {{(types.Contains("TimeOnly") ? "        private static readonly string[] TimeOnlyFormats = new[] { \"HH:mm:ss.FFFFFFF\", \"H:mm:ss.FFFFFFF\", \"H:mm:ss\", \"H:mm\" };" : "")}}
                private object original;

                public object Convert(object value, global::System.Type target, object parameter, global::System.Globalization.CultureInfo culture)
                {
                    original = value;
                    if (value is global::System.DateTime date)
                        return date.ToString("yyyy-MM-dd HH:mm:ss.FFFFFFF", Invariant);
                    if (value is global::System.DateTimeOffset stamp)
                        return stamp.ToString("yyyy-MM-dd HH:mm:ss.FFFFFFF zzz", Invariant);
        {{(types.Contains("DateOnly") ? "            if (value is global::System.DateOnly day) return day.ToString(\"yyyy-MM-dd\", Invariant);" : "")}}
        {{(types.Contains("TimeOnly") ? "            if (value is global::System.TimeOnly clock) return clock.ToString(\"HH:mm:ss.FFFFFFF\", Invariant);" : "")}}
                    return value is global::System.TimeSpan span ? span.ToString("c", Invariant) : "";
                }

                public object ConvertBack(object value, global::System.Type target, object parameter, global::System.Globalization.CultureInfo culture)
                {
                    if (!(value is string raw)) return global::System.Windows.DependencyProperty.UnsetValue;
                    var text = raw.Trim();
                    var nullable = global::System.Nullable.GetUnderlyingType(target);
                    if (text.Length == 0 && nullable != null) return null;
                    var type = nullable ?? target;
                    const global::System.Globalization.DateTimeStyles style = global::System.Globalization.DateTimeStyles.None;
                    if (type == typeof(global::System.DateTime) && global::System.DateTime.TryParseExact(text, DateTimeFormats, Invariant, style, out var date))
                    {
                        if (!(original is global::System.DateTime before)) return date;
                        return global::System.DateTime.SpecifyKind(text.Length == 10 ? date + before.TimeOfDay : date, before.Kind);
                    }
                    if (type == typeof(global::System.DateTimeOffset))
                    {
                        // The K specifier also matches an omitted offset and would assume the machine's zone.
                        if (global::System.DateTime.TryParseExact(text, DateTimeFormats, Invariant, style, out var localStamp))
                        {
                            try
                            {
                                if (!(original is global::System.DateTimeOffset previous))
                                    return new global::System.DateTimeOffset(localStamp);
                                if (text.Length == 10) localStamp += previous.TimeOfDay;
                                return new global::System.DateTimeOffset(localStamp, previous.Offset);
                            }
                            catch (global::System.ArgumentOutOfRangeException)
                            {
                                // A valid wall clock at either end of the calendar can fall outside the UTC range.
                                return global::System.Windows.DependencyProperty.UnsetValue;
                            }
                        }
                        if (global::System.DateTimeOffset.TryParseExact(text, DateTimeOffsetFormats, Invariant, style, out var stamp)) return stamp;
                    }
        {{(types.Contains("DateOnly") ? "            if (type == typeof(global::System.DateOnly) && global::System.DateOnly.TryParseExact(text, \"yyyy-MM-dd\", Invariant, style, out var day)) return day;" : "")}}
        {{(types.Contains("TimeOnly") ? "            if (type == typeof(global::System.TimeOnly) && global::System.TimeOnly.TryParseExact(text, TimeOnlyFormats, Invariant, style, out var clock)) return clock;" : "")}}
                    if (type == typeof(global::System.TimeSpan) && global::System.TimeSpan.TryParse(text, Invariant, out var span)) return span;
                    return global::System.Windows.DependencyProperty.UnsetValue;
                }
            }
        """;

    private static string EmitCalendarSelection(string owner) => $$"""
            private sealed class CalendarState
            {
                internal global::System.Windows.Controls.DatePicker Picker;
                internal global::System.Windows.RoutedEventHandler Opened;
                internal global::System.EventHandler<global::System.Windows.Controls.SelectionChangedEventArgs> Changed;
                internal bool Syncing;
            }

            private static readonly global::System.Windows.DependencyProperty CalendarStateProperty =
                global::System.Windows.DependencyProperty.RegisterAttached("CalendarState", typeof(CalendarState), typeof({{owner}}));

            private static bool TryReadDatePrefix(string raw, out global::System.DateTime date, out string suffix)
            {
                var trimmed = (raw ?? "").Trim();
                if (trimmed.Length >= 10 && (trimmed.Length == 10 || trimmed[10] == ' ' || trimmed[10] == 'T') &&
                    global::System.DateTime.TryParseExact(trimmed.Substring(0, 10), "yyyy-MM-dd",
                        Invariant, global::System.Globalization.DateTimeStyles.None, out date))
                {
                    suffix = trimmed.Length > 10 ? trimmed.Substring(10) : "";
                    return true;
                }
                date = default;
                suffix = "";
                return false;
            }

            protected override object PrepareCellForEdit(global::System.Windows.FrameworkElement element, global::System.Windows.RoutedEventArgs args)
            {
                var box = (global::System.Windows.Controls.TextBox)element;
                box.ApplyTemplate();
                if (box.Template?.FindName("CalendarPicker", box) is global::System.Windows.Controls.DatePicker picker)
                {
                    var state = box.GetValue(CalendarStateProperty) as CalendarState;
                    if (state == null)
                    {
                        state = new CalendarState();
                        box.SetValue(CalendarStateProperty, state);
                        box.PreviewKeyDown += (_, key) =>
                        {
                            if (state.Picker != null && (key.Key == global::System.Windows.Input.Key.F4 &&
                                key.KeyboardDevice.Modifiers == global::System.Windows.Input.ModifierKeys.None ||
                                key.SystemKey == global::System.Windows.Input.Key.Down &&
                                (key.KeyboardDevice.Modifiers & global::System.Windows.Input.ModifierKeys.Alt) != 0))
                            {
                                state.Picker.IsDropDownOpen = !state.Picker.IsDropDownOpen;
                                key.Handled = true;
                            }
                        };
                    }
                    if (!global::System.Object.ReferenceEquals(state.Picker, picker))
                    {
                        if (state.Picker != null)
                        {
                            if (state.Opened != null) state.Picker.CalendarOpened -= state.Opened;
                            if (state.Changed != null) state.Picker.SelectedDateChanged -= state.Changed;
                        }
                        state.Picker = picker;
                        state.Opened = (s, e) =>
                        {
                            state.Syncing = true;
                            try
                            {
                                picker.SelectedDate = TryReadDatePrefix(box.Text, out var parsed, out _) ? (global::System.DateTime?)parsed : null;
                            }
                            finally { state.Syncing = false; }
                        };
                        state.Changed = (s, e) =>
                        {
                            if (state.Syncing || !picker.SelectedDate.HasValue) return;
                            var date = picker.SelectedDate.Value;
                            TryReadDatePrefix(box.Text, out _, out var suffix);
                            box.SetCurrentValue(global::System.Windows.Controls.TextBox.TextProperty, date.ToString("yyyy-MM-dd", Invariant) + suffix);
                        };
                        picker.CalendarOpened += state.Opened;
                        picker.SelectedDateChanged += state.Changed;
                    }
                    state.Syncing = true;
                    try
                    {
                        picker.SelectedDate = TryReadDatePrefix(box.Text, out var initial, out _) ? (global::System.DateTime?)initial : null;
                    }
                    finally { state.Syncing = false; }
                }
                return base.PrepareCellForEdit(element, args);
            }
        """;
}
