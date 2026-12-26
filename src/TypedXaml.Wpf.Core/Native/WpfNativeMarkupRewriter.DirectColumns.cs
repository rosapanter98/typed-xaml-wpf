using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;
using System.Text;
using System.Xml.Linq;
using Microsoft.CodeAnalysis;
using Microsoft.CodeAnalysis.CSharp;
using XamlToCSharpGenerator.Core.Models;
using TypedXaml.Wpf.Core.Binding;
using TypedXaml.Wpf.Core.Emission;

namespace TypedXaml.Wpf.Core.Native;

internal sealed partial class WpfNativeMarkupRewriter
{
    internal bool DirectBindings { get; set; }

    private sealed record DirectColumn(
        int Slot,
        int BindLine,
        int BindColumn,
        string RowType,
        string PropertyName,
        ITypeSymbol PropertyType,
        string? Format,
        bool CultureSensitive);

    private XName? directColumnOwner;
    private Dictionary<XElement, DirectColumn>? directColumns;

    internal int DirectColumnCount => directColumns?.Count ?? 0;

    internal bool TryGetDirectColumn(int line, int column, out string propertyName, out string? format)
    {
        if (directColumns is not null)
        {
            foreach (var entry in directColumns.Values)
            {
                if (entry.BindLine == line && entry.BindColumn == column)
                {
                    propertyName = entry.PropertyName;
                    format = entry.Format;
                    return true;
                }
            }
        }
        propertyName = string.Empty;
        format = null;
        return false;
    }

    private XName DirectColumnOwner(BindingContext context)
    {
        if (directColumnOwner is not null) return directColumnOwner;
        var ns = context.Document.ClassNamespace.Length == 0
            ? "clr-namespace:;assembly=" + context.Compilation.AssemblyName
            : "clr-namespace:" + context.Document.ClassNamespace;
        return directColumnOwner = XName.Get("__WXSG_DirectColumn_" + WpfNativeBindingCompiler.Identity(context.Document), ns);
    }

    private static bool IsDirectColumnTemporal(ITypeSymbol type) =>
        type.SpecialType == SpecialType.System_DateTime ||
        type is INamedTypeSymbol { ContainingNamespace: { Name: "System", ContainingNamespace.IsGlobalNamespace: true }, Name: "DateTimeOffset" or "DateOnly" or "TimeOnly" };

    private static bool IsDirectColumnFormattable(ITypeSymbol type) =>
        type.SpecialType is >= SpecialType.System_SByte and <= SpecialType.System_Double || IsDirectColumnTemporal(type);

    private static bool HasCustomTypeConverter(ITypeSymbol type)
    {
        for (var current = type; current is not null; current = current.BaseType)
            if (current.GetAttributes().Any(a => a.AttributeClass?.ToDisplayString() == "System.ComponentModel.TypeConverterAttribute"))
                return true;
        return false;
    }

    private bool TryPrepareDirectColumn(XElement element, XamlPropertyAssignment bind, INamedTypeSymbol rowType, string path, ITypeSymbol type,
        string? format, BindingContext context)
    {
        if (!DirectBindings || IsDesignerPreview) return false;
        if (path.IndexOf('.') >= 0 || !SyntaxFacts.IsValidIdentifier(path)) return false;

        var unwrapped = WpfExpressionPaths.UnwrapNullable(type);
        bool cultureSensitive;
        if (format is null)
        {
            if (unwrapped.SpecialType is SpecialType.System_String or SpecialType.System_Boolean)
                cultureSensitive = false;
            else if (unwrapped.TypeKind == TypeKind.Enum)
            {
                if (HasCustomTypeConverter(unwrapped)) return false;
                cultureSensitive = false;
            }
            else if (unwrapped.SpecialType is >= SpecialType.System_SByte and <= SpecialType.System_Double)
                cultureSensitive = unwrapped.SpecialType is SpecialType.System_SByte or SpecialType.System_Int16 or SpecialType.System_Int32 or SpecialType.System_Int64
                    or SpecialType.System_Decimal or SpecialType.System_Double or SpecialType.System_Single;
            else
                return false;
        }
        else
        {
            if (format.Length == 0 || format.IndexOf('{') >= 0 || format.IndexOf('}') >= 0 || format.IndexOf('\\') >= 0)
                return false;
            if (!IsDirectColumnFormattable(unwrapped))
                return false;
            cultureSensitive = true;
        }

        DirectColumnOwner(context);
        directColumns ??= new();
        directColumns.Add(element, new DirectColumn(
            directColumns.Count,
            bind.Line,
            bind.Column,
            rowType.ToDisplayString(SymbolDisplayFormat.FullyQualifiedFormat),
            path,
            type,
            format,
            cultureSensitive));
        return true;
    }

    private bool ApplyDirectColumn(XElement column)
    {
        if (IsDesignerPreview || directColumns is null || !directColumns.TryGetValue(column, out var entry))
            return false;

        var owner = directColumnOwner!;
        Qualify(owner.NamespaceName);
        column.Name = owner;
        column.SetAttributeValue("DirectSlot", entry.Slot.ToString(CultureInfo.InvariantCulture));
        return true;
    }

    private string EmitDirectColumns()
    {
        var owner = directColumnOwner!.LocalName;
        var ordered = directColumns!.Values.OrderBy(c => c.Slot).ToArray();
        var readCases = new StringBuilder();
        var matchCases = new StringBuilder();
        var cultureCases = new StringBuilder();
        foreach (var col in ordered)
        {
            var slot = col.Slot.ToString(CultureInfo.InvariantCulture);
            var propId = CodeGenUtilities.EscapeIdentifier(col.PropertyName);
            var propLiteral = CodeGenUtilities.EscapeStringLiteral(col.PropertyName);
            matchCases.Append("                    case ").Append(slot)
                .Append(": return string.IsNullOrEmpty(name) || string.Equals(name, ").Append(propLiteral)
                .AppendLine(", global::System.StringComparison.Ordinal);");
            if (col.CultureSensitive)
                cultureCases.Append("                    case ").Append(slot).AppendLine(": return true;");

            readCases.Append("                    case ").Append(slot).AppendLine(":");
            readCases.AppendLine("                    {");
            readCases.Append("                        if (!(item is ").Append(col.RowType).AppendLine(" row)) return string.Empty;");
            readCases.Append("                        var v = row.").Append(propId).AppendLine(";");
            EmitDirectColumnFormat(readCases, col);
            readCases.AppendLine("                    }");
        }

        return $$"""
            public sealed class {{owner}} : global::System.Windows.Controls.DataGridTextColumn
            {
                public int DirectSlot { get; set; } = -1;

                private static bool Matches(int slot, string name)
                {
                    switch (slot)
                    {
            {{matchCases}}                    default: return false;
                    }
                }

                private static bool UsesCulture(int slot)
                {
                    switch (slot)
                    {
            {{cultureCases}}                    default: return false;
                    }
                }

                private static string ReadText(int slot, object item, global::System.Globalization.CultureInfo culture)
                {
                    if (item == null || global::System.Object.ReferenceEquals(item, global::System.Windows.Data.CollectionView.NewItemPlaceholder))
                        return string.Empty;
                    try
                    {
                        switch (slot)
                        {
            {{readCases}}                        default: return string.Empty;
                        }
                    }
                    catch (global::System.FormatException) { return string.Empty; }
                }

                private static void SyncFont(global::System.Windows.Controls.DataGridTextColumn column, global::System.Windows.Controls.TextBlock text)
                {
                    if (global::System.Windows.DependencyPropertyHelper.GetValueSource(column, FontFamilyProperty).BaseValueSource != global::System.Windows.BaseValueSource.Default)
                        text.FontFamily = column.FontFamily;
                    else
                        text.ClearValue(global::System.Windows.Controls.TextBlock.FontFamilyProperty);
                    if (global::System.Windows.DependencyPropertyHelper.GetValueSource(column, FontSizeProperty).BaseValueSource != global::System.Windows.BaseValueSource.Default)
                        text.FontSize = column.FontSize;
                    else
                        text.ClearValue(global::System.Windows.Controls.TextBlock.FontSizeProperty);
                    if (global::System.Windows.DependencyPropertyHelper.GetValueSource(column, FontStyleProperty).BaseValueSource != global::System.Windows.BaseValueSource.Default)
                        text.FontStyle = column.FontStyle;
                    else
                        text.ClearValue(global::System.Windows.Controls.TextBlock.FontStyleProperty);
                    if (global::System.Windows.DependencyPropertyHelper.GetValueSource(column, FontWeightProperty).BaseValueSource != global::System.Windows.BaseValueSource.Default)
                        text.FontWeight = column.FontWeight;
                    else
                        text.ClearValue(global::System.Windows.Controls.TextBlock.FontWeightProperty);
                    if (global::System.Windows.DependencyPropertyHelper.GetValueSource(column, ForegroundProperty).BaseValueSource != global::System.Windows.BaseValueSource.Default)
                        text.Foreground = column.Foreground;
                    else
                        text.ClearValue(global::System.Windows.Controls.TextBlock.ForegroundProperty);
                }

                protected override global::System.Windows.FrameworkElement GenerateElement(
                    global::System.Windows.Controls.DataGridCell cell, object dataItem)
                {
                    var text = new CellText(DirectSlot);
                    SyncFont(this, text);
                    var style = ElementStyle;
                    if (style != null) text.Style = style;
                    text.BindRow(dataItem);
                    return text;
                }

                protected override void RefreshCellContent(global::System.Windows.FrameworkElement element, string propertyName)
                {
                    if (element is global::System.Windows.Controls.DataGridCell cell && cell.Content is CellText text)
                    {
                        if (propertyName == "ElementStyle")
                        {
                            var style = ElementStyle;
                            if (style != null) text.Style = style;
                            else text.ClearValue(global::System.Windows.FrameworkElement.StyleProperty);
                            return;
                        }
                        if (propertyName == "FontFamily" || propertyName == "FontSize" ||
                            propertyName == "FontStyle" || propertyName == "FontWeight" ||
                            propertyName == "Foreground")
                        {
                            SyncFont(this, text);
                            return;
                        }
                        text.Refresh();
                        return;
                    }
                    base.RefreshCellContent(element, propertyName);
                }

                private sealed class WeakListener
                {
                    private readonly global::System.WeakReference<CellText> target;
                    internal readonly global::System.ComponentModel.PropertyChangedEventHandler Handler;

                    internal WeakListener(CellText owner)
                    {
                        target = new global::System.WeakReference<CellText>(owner);
                        Handler = OnPropertyChanged;
                    }

                    private void OnPropertyChanged(object sender, global::System.ComponentModel.PropertyChangedEventArgs args)
                    {
                        if (target.TryGetTarget(out var owner))
                            owner.OnSourcePropertyChanged(sender, args);
                        else if (sender is global::System.ComponentModel.INotifyPropertyChanged notifier)
                            notifier.PropertyChanged -= Handler;
                    }
                }

                private sealed class CellText : global::System.Windows.Controls.TextBlock
                {
                    private readonly int slot;
                    private readonly bool usesCulture;
                    private global::System.ComponentModel.INotifyPropertyChanged source;
                    private WeakListener listener;
                    private object currentRow;
                    private global::System.Globalization.CultureInfo cachedCulture;
                    private int pending;
                    private global::System.Action flushCallback;
                    private global::System.EventHandler abortCallback;

                    static CellText()
                    {
                        LanguageProperty.OverrideMetadata(typeof(CellText),
                            new global::System.Windows.FrameworkPropertyMetadata(OnLanguageChanged));
                    }

                    private static void OnLanguageChanged(global::System.Windows.DependencyObject d,
                        global::System.Windows.DependencyPropertyChangedEventArgs e)
                    {
                        var cell = (CellText)d;
                        cell.cachedCulture = null;
                        if (cell.usesCulture && cell.currentRow != null) cell.Refresh();
                    }

                    internal CellText(int slot)
                    {
                        this.slot = slot;
                        usesCulture = UsesCulture(slot);
                        DataContextChanged += OnDataContextChanged;
                        Unloaded += OnUnloaded;
                        Loaded += OnLoaded;
                    }

                    private void OnDataContextChanged(object sender, global::System.Windows.DependencyPropertyChangedEventArgs e)
                    {
                        BindRow(e.NewValue);
                    }

                    internal void BindRow(object row)
                    {
                        if (global::System.Object.ReferenceEquals(currentRow, row))
                        {
                            Refresh();
                            return;
                        }
                        DetachSource();
                        currentRow = row;
                        AttachSource(row);
                        Refresh();
                    }

                    private void AttachSource(object row)
                    {
                        if (row is global::System.ComponentModel.INotifyPropertyChanged notifier)
                        {
                            source = notifier;
                            if (listener == null) listener = new WeakListener(this);
                            notifier.PropertyChanged += listener.Handler;
                        }
                    }

                    private void DetachSource()
                    {
                        if (source != null && listener != null)
                            source.PropertyChanged -= listener.Handler;
                        source = null;
                    }

                    private void OnLoaded(object sender, global::System.Windows.RoutedEventArgs args)
                    {
                        var row = DataContext;
                        if (!global::System.Object.ReferenceEquals(currentRow, row))
                            BindRow(row);
                        else if (source == null && row is global::System.ComponentModel.INotifyPropertyChanged)
                        {
                            AttachSource(row);
                            Refresh();
                        }
                    }

                    private void OnUnloaded(object sender, global::System.Windows.RoutedEventArgs args)
                    {
                        DetachSource();
                        global::System.Threading.Interlocked.Exchange(ref pending, 0);
                    }

                    internal void OnSourcePropertyChanged(object sender, global::System.ComponentModel.PropertyChangedEventArgs args)
                    {
                        if (!global::System.Object.ReferenceEquals(sender, source)) return;
                        if (args != null && !Matches(slot, args.PropertyName)) return;
                        if (Dispatcher.CheckAccess())
                        {
                            Refresh();
                            return;
                        }
                        if (global::System.Threading.Interlocked.Exchange(ref pending, 1) != 0) return;
                        var cb = flushCallback;
                        if (cb == null)
                            flushCallback = cb = () =>
                            {
                                global::System.Threading.Interlocked.Exchange(ref pending, 0);
                                Refresh();
                            };
                        var ab = abortCallback;
                        if (ab == null)
                            abortCallback = ab = (_, __) => global::System.Threading.Interlocked.Exchange(ref pending, 0);
                        global::System.Windows.Threading.DispatcherOperation op;
                        try
                        {
                            op = Dispatcher.BeginInvoke(global::System.Windows.Threading.DispatcherPriority.Normal, cb);
                        }
                        catch
                        {
                            global::System.Threading.Interlocked.Exchange(ref pending, 0);
                            throw;
                        }
                        op.Aborted += ab;
                        if (op.Status == global::System.Windows.Threading.DispatcherOperationStatus.Aborted)
                            global::System.Threading.Interlocked.Exchange(ref pending, 0);
                    }

                    internal void Refresh()
                    {
                        var culture = cachedCulture;
                        if (culture == null)
                        {
                            var lang = Language;
                            culture = lang != null ? lang.GetSpecificCulture() : global::System.Globalization.CultureInfo.InvariantCulture;
                            cachedCulture = culture;
                        }
                        var next = ReadText(slot, currentRow, culture);
                        if (!string.Equals(Text, next, global::System.StringComparison.Ordinal))
                            Text = next;
                    }
                }
            }
            """;
    }

    private static void EmitDirectColumnFormat(StringBuilder sb, DirectColumn col)
    {
        var isNullable = col.PropertyType.OriginalDefinition.SpecialType == SpecialType.System_Nullable_T;
        var unwrapped = WpfExpressionPaths.UnwrapNullable(col.PropertyType);
        var val = isNullable ? "v.Value" : "v";
        if (col.Format is not null)
        {
            var fmtLiteral = CodeGenUtilities.EscapeStringLiteral(col.Format);
            if (isNullable)
                sb.Append("                        return v.HasValue ? ").Append(val).Append(".ToString(").Append(fmtLiteral).AppendLine(", culture) : string.Empty;");
            else
                sb.Append("                        return ").Append(val).Append(".ToString(").Append(fmtLiteral).AppendLine(", culture);");
            return;
        }
        if (unwrapped.SpecialType == SpecialType.System_String)
        {
            sb.AppendLine("                        return v ?? string.Empty;");
        }
        else if (unwrapped.SpecialType == SpecialType.System_Boolean || unwrapped.TypeKind == TypeKind.Enum)
        {
            if (isNullable)
                sb.Append("                        return v.HasValue ? ").Append(val).AppendLine(".ToString() : string.Empty;");
            else
                sb.Append("                        return ").Append(val).AppendLine(".ToString();");
        }
        else
        {
            if (isNullable)
                sb.Append("                        return v.HasValue ? ").Append(val).AppendLine(".ToString(culture) : string.Empty;");
            else
                sb.Append("                        return ").Append(val).AppendLine(".ToString(culture);");
        }
    }
}
