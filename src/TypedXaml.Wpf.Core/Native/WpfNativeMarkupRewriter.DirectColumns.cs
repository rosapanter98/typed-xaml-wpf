using System;
using System.Collections.Generic;
using System.Collections.Immutable;
using System.Globalization;
using System.Linq;
using System.Text;
using System.Xml.Linq;
using Microsoft.CodeAnalysis;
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
        string Path,
        ImmutableArray<WpfNativeDirectBindingPlanner.DirectStep> Steps,
        ITypeSymbol PropertyType,
        string? Format,
        bool CultureSensitive,
        bool UseEnumName,
        string? CachedNumberType);

    private XName? directColumnOwner;
    private Dictionary<XElement, DirectColumn>? directColumns;
    private bool? supportsNumberCache;

    internal int DirectColumnCount => directColumns?.Count ?? 0;

    internal bool TryGetDirectColumn(int line, int column, out string propertyName, out string? format)
    {
        if (directColumns is not null)
        {
            foreach (var entry in directColumns.Values)
            {
                if (entry.BindLine == line && entry.BindColumn == column)
                {
                    propertyName = entry.Path;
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

    private static bool CanReadEnumName(ITypeSymbol type)
    {
        // GetName<T> avoids boxing on modern runtimes. Leave the formatter
        // in charge of flag combinations and choosing between aliases.
        if (type.BaseType?.GetMembers("GetName").OfType<IMethodSymbol>().Any(m => m.Arity == 1) != true ||
            type.GetAttributes().Any(a => a.AttributeClass?.ToDisplayString() == "System.FlagsAttribute"))
            return false;
        var values = new HashSet<object>();
        foreach (var field in type.GetMembers().OfType<IFieldSymbol>())
            if (field.ConstantValue is { } value && !values.Add(value)) return false;
        return true;
    }

    private static bool CanCompareNumberBits(Compilation compilation)
    {
        // The desktop framework and its System.Memory package lack the
        // span factory. Check the consumer's references, not the compiler host.
        var marshal = compilation.GetTypeByMetadataName("System.Runtime.InteropServices.MemoryMarshal");
        return marshal is not null && !SymbolEqualityComparer.Default.Equals(marshal.ContainingAssembly, compilation.Assembly) &&
            marshal.GetMembers("CreateReadOnlySpan").OfType<IMethodSymbol>().Any(method =>
                method.IsStatic && method.DeclaredAccessibility == Accessibility.Public && method.Arity == 1 &&
                method.Parameters.Length == 2 && method.Parameters[0].RefKind != RefKind.None &&
                method.Parameters[1].Type.SpecialType == SpecialType.System_Int32);
    }

    private bool TryPrepareDirectColumn(XElement element, XamlPropertyAssignment bind, INamedTypeSymbol rowType, string path, ITypeSymbol type,
        string? format, BindingContext context)
    {
        if (!DirectBindings || IsDesignerPreview) return false;
        // Use the same CLR member and signal checks as direct bindings. A DP or
        // PropertyNameChanged event in the middle of a path needs WPF observation.
        if (!WpfNativeDirectBindingPlanner.TryResolveSteps(rowType, path, context.Compilation, out var steps))
            return false;
        var leafOwner = steps.Length == 1 ? rowType : steps[steps.Length - 2].PropertyType;
        if (context.Compilation.GetTypeByMetadataName("System.ComponentModel.INotifyDataErrorInfo") is { } errors &&
            (SymbolEqualityComparer.Default.Equals(leafOwner, errors) ||
             leafOwner.AllInterfaces.Contains(errors, SymbolEqualityComparer.Default)))
            return false;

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

        // Plain integers can already reuse the runtime's cached strings.
        var cacheNumber = unwrapped.SpecialType is >= SpecialType.System_SByte and <= SpecialType.System_Double &&
            (format is not null || unwrapped.SpecialType is SpecialType.System_Decimal or SpecialType.System_Double or SpecialType.System_Single) &&
            (supportsNumberCache ??= CanCompareNumberBits(context.Compilation));
        DirectColumnOwner(context);
        directColumns ??= new();
        directColumns.Add(element, new DirectColumn(
            directColumns.Count,
            bind.Line,
            bind.Column,
            rowType.ToDisplayString(SymbolDisplayFormat.FullyQualifiedFormat),
            path,
            steps,
            type,
            format,
            cultureSensitive,
            unwrapped.TypeKind == TypeKind.Enum && CanReadEnumName(unwrapped),
            cacheNumber ? unwrapped.ToDisplayString(SymbolDisplayFormat.FullyQualifiedFormat) : null));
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
        var depthCases = new StringBuilder();
        var cultureCases = new StringBuilder();
        var numberCases = new StringBuilder();
        foreach (var col in ordered)
        {
            var slot = col.Slot.ToString(CultureInfo.InvariantCulture);
            var depth = col.Steps.Length - 1;
            if (depth > 0)
                depthCases.Append("                    case ").Append(slot).Append(": return ")
                    .Append(depth.ToString(CultureInfo.InvariantCulture)).AppendLine(";");
            if (col.CultureSensitive)
                cultureCases.Append("                    case ").Append(slot).AppendLine(": return true;");
            if (col.CachedNumberType is { } number)
                numberCases.Append("            case ").Append(slot).Append(": return new NumberCell<")
                    .Append(number).AppendLine(">(slot, oneTime);");

            readCases.Append("                    case ").Append(slot).AppendLine(":");
            readCases.AppendLine("                    {");
            readCases.Append("                        if (!(item is ").Append(col.RowType).AppendLine(" row)) return string.Empty;");
            matchCases.Append("                    case ").Append(slot).AppendLine(":");
            var receiver = "row";
            for (var i = 0; i <= depth; i++)
            {
                var property = col.Steps[i].PropertyName;
                var index = i.ToString(CultureInfo.InvariantCulture);
                var result = i == depth ? "v" : "o" + index;
                var observed = i == 0 ? "source" :
                    "global::System.Threading.Volatile.Read(ref owners[" + (i - 1).ToString(CultureInfo.InvariantCulture) + "])";
                matchCases.Append("                        if (IsMatch(").Append(observed).Append(", sender, name, ")
                    .Append(CodeGenUtilities.EscapeStringLiteral(property)).Append(")) return ").Append(index).AppendLine(";");
                readCases.Append("                        var ").Append(result).Append(" = ");
                if (i < depth)
                {
                    var type = col.Steps[i].PropertyType.ToDisplayString(SymbolDisplayFormat.FullyQualifiedFormat);
                    readCases.Append("firstChange > ").Append(index).Append(" ? (").Append(type)
                        .Append(")cell.GetOwner(").Append(index).Append(") : ");
                }
                readCases.Append(receiver).Append('.').Append(CodeGenUtilities.EscapeIdentifier(property)).AppendLine(";");
                if (i < depth)
                {
                    readCases.Append("                        if (!cell.Observe(resolved, ").Append(result).AppendLine(")) return string.Empty;");
                    readCases.AppendLine("                        resolved++;");
                }
                receiver = result;
            }
            matchCases.AppendLine("                        break;");
            EmitDirectColumnFormat(readCases, col);
            readCases.AppendLine("                    }");
        }

        return $$"""
            public sealed class {{owner}} : global::System.Windows.Controls.DataGridTextColumn
            {
                public int DirectSlot { get; set; } = -1;

                private static bool IsMatch(object owner, object sender, string name, string property)
                {
                    return global::System.Object.ReferenceEquals(owner, sender) &&
                        (string.IsNullOrEmpty(name) || string.Equals(name, property, global::System.StringComparison.OrdinalIgnoreCase));
                }

                private static int ChangedStep(int slot, object source, object[] owners, object sender, string name)
                {
                    switch (slot)
                    {
            {{matchCases}}                    }
                    return -1;
                }

                private static int PathDepth(int slot)
                {
                    switch (slot)
                    {
            {{depthCases}}                    default: return 0;
                    }
                }

                private static bool UsesCulture(int slot)
                {
                    switch (slot)
                    {
            {{cultureCases}}                    default: return false;
                    }
                }

                private static bool CanRecover(global::System.Exception error) =>
                    !(error is global::System.OutOfMemoryException || error is global::System.StackOverflowException ||
                        error is global::System.AccessViolationException || error is global::System.OperationCanceledException);

                private static string ReadText(CellText cell, int slot, object item, global::System.Globalization.CultureInfo culture, int firstChange)
                {
                    if (item == null || global::System.Object.ReferenceEquals(item, global::System.Windows.Data.CollectionView.NewItemPlaceholder))
                        return string.Empty;
                    var resolved = 0;
                    try
                    {
                        switch (slot)
                        {
            {{readCases}}                        default: return string.Empty;
                        }
                    }
                    catch (global::System.Exception error) when (CanRecover(error))
                    {
                        // Retain the owner whose getter failed so a later change
                        // can recover, but drop the now-unreachable descendants.
                        cell.DetachPath(resolved);
                        return string.Empty;
                    }
                }

                private static void ApplyInitialFont(global::System.Windows.Controls.DataGridTextColumn column, global::System.Windows.Controls.TextBlock text)
                {
                    if (global::System.Windows.DependencyPropertyHelper.GetValueSource(column, FontFamilyProperty).BaseValueSource != global::System.Windows.BaseValueSource.Default)
                        text.FontFamily = column.FontFamily;
                    if (global::System.Windows.DependencyPropertyHelper.GetValueSource(column, FontSizeProperty).BaseValueSource != global::System.Windows.BaseValueSource.Default)
                        text.FontSize = column.FontSize;
                    if (global::System.Windows.DependencyPropertyHelper.GetValueSource(column, FontStyleProperty).BaseValueSource != global::System.Windows.BaseValueSource.Default)
                        text.FontStyle = column.FontStyle;
                    if (global::System.Windows.DependencyPropertyHelper.GetValueSource(column, FontWeightProperty).BaseValueSource != global::System.Windows.BaseValueSource.Default)
                        text.FontWeight = column.FontWeight;
                    if (global::System.Windows.DependencyPropertyHelper.GetValueSource(column, ForegroundProperty).BaseValueSource != global::System.Windows.BaseValueSource.Default)
                        text.Foreground = column.Foreground;
                }

                private InitialBinding initial;

                protected override void OnBindingChanged(global::System.Windows.Data.BindingBase oldBinding,
                    global::System.Windows.Data.BindingBase newBinding)
                {
                    // The generated reader and receiver guard describe only the
                    // original XAML binding. Let WPF rebuild cells for a replacement.
                    if (oldBinding == null && newBinding is global::System.Windows.Data.Binding binding)
                        initial = new InitialBinding(binding);
                    else
                    {
                        initial = null;
                        DirectSlot = -1;
                    }
                    base.OnBindingChanged(oldBinding, newBinding);
                }

                // Application code can customize the binding in place before
                // the first display. Check once per column.
                private sealed class InitialBinding
                {
                    private readonly global::System.Windows.PropertyPath path;
                    private readonly string pathText;
                    private readonly object[] pathParameters;
                    private readonly string format;
                    private readonly object nullValue;
                    private readonly global::System.Windows.Data.IValueConverter converter;
                    private readonly object parameter;
                    private readonly global::System.Windows.Data.BindingMode mode;

                    internal InitialBinding(global::System.Windows.Data.Binding binding)
                    {
                        path = binding.Path;
                        pathText = path?.Path;
                        if (path != null)
                        {
                            pathParameters = new object[path.PathParameters.Count];
                            path.PathParameters.CopyTo(pathParameters, 0);
                        }
                        format = binding.StringFormat;
                        nullValue = binding.TargetNullValue;
                        converter = binding.Converter;
                        parameter = binding.ConverterParameter;
                        mode = binding.Mode;
                    }

                    private bool MatchesPath(global::System.Windows.PropertyPath current)
                    {
                        if (path == null || path != current || path.Path != pathText ||
                            path.PathParameters.Count != pathParameters.Length) return false;
                        for (var i = 0; i < pathParameters.Length; i++)
                            if (!global::System.Object.ReferenceEquals(path.PathParameters[i], pathParameters[i])) return false;
                        return true;
                    }

                    internal bool Matches(global::System.Windows.Data.Binding binding) =>
                        MatchesPath(binding.Path) && binding.Mode == mode &&
                        binding.StringFormat == format && global::System.Object.ReferenceEquals(binding.TargetNullValue, nullValue) &&
                        binding.Converter == converter && global::System.Object.ReferenceEquals(binding.ConverterParameter, parameter) &&
                        binding.ConverterCulture == null && binding.Source == null &&
                        binding.ElementName == null && binding.RelativeSource == null && binding.XPath == null &&
                        !binding.IsAsync && !binding.NotifyOnTargetUpdated && !binding.ShouldSerializeFallbackValue() &&
                        !binding.ValidatesOnDataErrors && !binding.ShouldSerializeValidationRules() &&
                        UsesDataContext(binding);

                    private static bool UsesDataContext(global::System.Windows.Data.Binding binding)
                    {
                        // Binding.Source returns null for both an explicit null
                        // and an unset source. Seal once on a disconnected target
                        // so WPF resolves the difference without reading a row.
                        var disconnected = global::System.Windows.Data.BindingOperations.DisconnectedSource;
                        var probe = new global::System.Windows.FrameworkContentElement { DataContext = disconnected };
                        var tag = global::System.Windows.FrameworkContentElement.TagProperty;
                        var expression = probe.SetBinding(tag, binding) as global::System.Windows.Data.BindingExpression;
                        var usesContext = global::System.Object.ReferenceEquals(expression?.DataItem, disconnected);
                        global::System.Windows.Data.BindingOperations.ClearBinding(probe, tag);
                        return usesContext;
                    }
                }

                protected override global::System.Windows.FrameworkElement GenerateElement(
                    global::System.Windows.Controls.DataGridCell cell, object dataItem)
                {
                    if (DirectSlot < 0 || !(Binding is global::System.Windows.Data.Binding binding))
                        return base.GenerateElement(cell, dataItem);
                    if (initial != null)
                    {
                        var matches = initial.Matches(binding);
                        initial = null;
                        if (!matches)
                        {
                            DirectSlot = -1;
                            return base.GenerateElement(cell, dataItem);
                        }
                    }
                    var text = {{(numberCases.Length == 0 ? "new CellText" : "CreateCell")}}(DirectSlot, binding.Mode == global::System.Windows.Data.BindingMode.OneTime);
                    ApplyInitialFont(this, text);
                    var style = ElementStyle;
                    if (style != null) text.Style = style;
                    return text;
                }

            {{WpfPropertyLinkEmitter.Emit("    ", "CellText")}}

            {{(numberCases.Length == 0 ? "" : EmitNumberCell(numberCases))}}
                private {{(numberCases.Length == 0 ? "sealed " : "")}}class CellText : global::System.Windows.Controls.TextBlock
                {
                    private readonly int slot;
                    private readonly bool usesCulture;
                    private readonly bool oneTime;
                    private readonly object[] owners;
                    private volatile global::System.ComponentModel.INotifyPropertyChanged source;
                    private global::System.WeakReference<CellText> weakSelf;
                    private PropertyLink rowLink;
                    private PropertyLink[] pathLinks;
                    private object currentRow;
                    private global::System.Globalization.CultureInfo cachedCulture;
                    private bool suspended;
                    private bool rebind;
                    private bool updating;
                    private bool dirty;
                    private int pending;
                    private int pendingId;

                    static CellText()
                    {
                        LanguageProperty.OverrideMetadata(typeof(CellText),
                            new global::System.Windows.FrameworkPropertyMetadata(OnLanguageChanged));
                        // WPF suppresses DataContextChanged for DisconnectedSource
                        // during recycling. Observe the property itself to detach immediately.
                        DataContextProperty.OverrideMetadata(typeof(CellText),
                            new global::System.Windows.FrameworkPropertyMetadata(OnDataContextChanged));
                    }

                    private static void OnLanguageChanged(global::System.Windows.DependencyObject d,
                        global::System.Windows.DependencyPropertyChangedEventArgs e)
                    {
                        var cell = (CellText)d;
                        cell.cachedCulture = null;
                        if (cell.currentRow != null) cell.Refresh();
                    }

                    internal CellText(int slot, bool oneTime)
                    {
                        this.slot = slot;
                        usesCulture = UsesCulture(slot);
                        this.oneTime = oneTime;
                        var depth = oneTime ? 0 : PathDepth(slot);
                        if (depth != 0) owners = new object[depth];
                        // A binding owns Text even when its first value is empty.
                        Text = string.Empty;
                        if (!oneTime)
                        {
                            Unloaded += OnUnloaded;
                            Loaded += OnLoaded;
                        }
                    }

                    protected override void OnInitialized(global::System.EventArgs e)
                    {
                        // Wait for both DataContext and Language to be inherited.
                        // ElementStyle can also supply either property.
                        BindRow();
                        base.OnInitialized(e);
                    }

                    private static void OnDataContextChanged(global::System.Windows.DependencyObject d, global::System.Windows.DependencyPropertyChangedEventArgs e)
                    {
                        var cell = (CellText)d;
                        if (cell.IsInitialized && !cell.suspended) cell.BindRow();
                    }

                    private void BindRow()
                    {
                        rebind = true;
                        Refresh();
                    }

                    private void UpdateSource()
                    {
                        rebind = false;
                        var row = suspended ? null : DataContext;
                        if (global::System.Object.ReferenceEquals(row, global::System.Windows.Data.BindingOperations.DisconnectedSource))
                            row = null;
                        if (global::System.Object.ReferenceEquals(currentRow, row)) return;
                        DetachSource();
                        currentRow = null;
                        if (rebind) return;
                        currentRow = row;
                        source = oneTime ? null : row as global::System.ComponentModel.INotifyPropertyChanged;
                        if (source != null)
                        {
                            if (rowLink == null) rowLink = CreateLink();
                            rowLink.Attach(source);
                        }
                    }

                    private PropertyLink CreateLink()
                    {
                        if (weakSelf == null) weakSelf = new global::System.WeakReference<CellText>(this);
                        return new PropertyLink(weakSelf);
                    }

                    // A path can revisit the same instance. Subscribe once while
                    // matching notifications against every position it occupies.
                    private bool ObservedEarlier(int index, object owner)
                    {
                        if (global::System.Object.ReferenceEquals(source, owner)) return true;
                        for (var i = 0; i < index; i++)
                            if (global::System.Object.ReferenceEquals(owners[i], owner)) return true;
                        return false;
                    }

                    internal object GetOwner(int index) => owners[index];

                    internal bool Observe(int index, object owner)
                    {
                        if (suspended || dirty) return false;
                        if (oneTime || global::System.Object.ReferenceEquals(owners[index], owner)) return owner != null;
                        DetachPath(index);
                        if (suspended || dirty) return false;
                        global::System.Threading.Volatile.Write(ref owners[index], owner);
                        if (owner is global::System.ComponentModel.INotifyPropertyChanged notifier && !ObservedEarlier(index, owner))
                        {
                            if (pathLinks == null) pathLinks = new PropertyLink[owners.Length];
                            if (pathLinks[index] == null) pathLinks[index] = CreateLink();
                            pathLinks[index].Attach(notifier);
                        }
                        return owner != null;
                    }

                    internal void DetachPath(int index)
                    {
                        if (owners == null) return;
                        for (var i = owners.Length - 1; i >= index; i--)
                        {
                            global::System.Threading.Volatile.Write(ref owners[i], null);
                            if (pathLinks != null) pathLinks[i]?.Detach();
                        }
                    }

                    private void DetachSource()
                    {
                        DetachPath(0);
                        source = null;
                        rowLink?.Detach();
                        global::System.Threading.Interlocked.Exchange(ref pending, 0);
                    }

                    private void OnLoaded(object sender, global::System.Windows.RoutedEventArgs args)
                    {
                        if (suspended || !global::System.Object.ReferenceEquals(currentRow, DataContext))
                        {
                            suspended = false;
                            BindRow();
                        }
                    }

                    private void OnUnloaded(object sender, global::System.Windows.RoutedEventArgs args)
                    {
                        suspended = true;
                        BindRow();
                    }

                    // WPF retains the displayed value while it recycles a row.
                    // Only the row's own sentinel identifies this transition. A
                    // null item or an explicit disconnect must still clear Text.
                    private bool IsRecycling()
                    {
                        var disconnected = global::System.Windows.Data.BindingOperations.DisconnectedSource;
                        return global::System.Object.ReferenceEquals(DataContext, disconnected) &&
                            global::System.Windows.DependencyPropertyHelper.GetValueSource(this, DataContextProperty).BaseValueSource ==
                                global::System.Windows.BaseValueSource.Inherited &&
                            global::System.Object.ReferenceEquals(
                                global::System.Windows.Controls.DataGridRow.GetRowContainingElement(this)?.Item, disconnected);
                    }

                    internal void OnSourcePropertyChanged(object sender, global::System.ComponentModel.PropertyChangedEventArgs args)
                    {
                        if (sender == null) return;
                        if (Dispatcher.CheckAccess())
                        {
                            var step = ChangedStep(slot, source, owners, sender, args?.PropertyName);
                            if (step < 0) return;
                            // WPF keeps the existing ancestors when only a child
                            // notifies on the UI thread. Cycles use the first match.
                            Refresh(step);
                            return;
                        }
                        if (args == null || args.GetType() == typeof(global::System.ComponentModel.PropertyChangedEventArgs))
                        {
                            if (ChangedStep(slot, source, owners, sender, args?.PropertyName) < 0) return;
                        }
                        var token = global::System.Threading.Interlocked.Increment(ref pendingId);
                        if (token == 0) token = global::System.Threading.Interlocked.Increment(ref pendingId);
                        if (global::System.Threading.Interlocked.CompareExchange(ref pending, token, 0) != 0) return;
                        global::System.Action cb = () =>
                        {
                            if (global::System.Threading.Interlocked.CompareExchange(ref pending, 0, token) == token) Refresh();
                        };
                        global::System.Windows.Threading.DispatcherOperation op;
                        try
                        {
                            op = Dispatcher.BeginInvoke(global::System.Windows.Threading.DispatcherPriority.Normal, cb);
                        }
                        catch
                        {
                            global::System.Threading.Interlocked.CompareExchange(ref pending, 0, token);
                            throw;
                        }
                        op.Aborted += (_, __) => global::System.Threading.Interlocked.CompareExchange(ref pending, 0, token);
                        if (op.Status == global::System.Windows.Threading.DispatcherOperationStatus.Aborted)
                            global::System.Threading.Interlocked.CompareExchange(ref pending, 0, token);
                    }

                    private void Refresh(int firstChange = 0)
                    {
                        if (updating)
                        {
                            dirty = true;
                            return;
                        }
                        // A queued worker may have replaced any owner. A UI
                        // notification can drain that work by rereading the row.
                        if (global::System.Threading.Volatile.Read(ref pending) != 0)
                        {
                            global::System.Threading.Interlocked.Exchange(ref pending, 0);
                            firstChange = 0;
                        }
                        updating = true;
                        try
                        {
                            do
                            {
                                dirty = false;
                                // A model can change DataContext even inside its
                                // event accessor. Finish the current subscription
                                // before starting the next one.
                                if (rebind)
                                {
                                    firstChange = 0;
                                    UpdateSource();
                                }
                                if (suspended || dirty) continue;
                                // Detach every old listener first. Reusing the same
                                // label then requires no Text change or remeasure.
                                if (currentRow == null && IsRecycling()) continue;
                                if (usesCulture && cachedCulture == null)
                                {
                                    var lang = Language;
                                    cachedCulture = lang != null ? lang.GetSpecificCulture() : global::System.Globalization.CultureInfo.InvariantCulture;
                                }
                                var next = ReadText(this, slot, currentRow, cachedCulture, firstChange);
                                firstChange = 0; // A reentrant change may affect a different owner.
                                if (!suspended && !dirty && !string.Equals(Text, next, global::System.StringComparison.Ordinal))
                                    Text = next;
                            }
                            while (dirty);
                        }
                        finally { updating = false; }
                    }
                }
            }
            """;
    }

    private static string EmitNumberCell(StringBuilder cases) => $$"""
            private static CellText CreateCell(int slot, bool oneTime)
            {
                switch (slot)
                {
        {{cases}}            default: return new CellText(slot, oneTime);
                }
            }

            // One value per realized numeric cell. Always read the getter and
            // check the current Text, even when formatting can be skipped.
            private sealed class NumberCell<T> : CellText where T : struct, global::System.IFormattable
            {
                private T last;
                private string display;
                private global::System.Globalization.CultureInfo previous;

                internal NumberCell(int slot, bool oneTime) : base(slot, oneTime) { }

                internal string Format(T value, string format, global::System.Globalization.CultureInfo culture)
                {
                    // Numeric equality loses decimal scale and the sign of zero.
                    if (display != null && global::System.MemoryExtensions.SequenceEqual<byte>(Bits(ref last), Bits(ref value)) &&
                        global::System.Object.ReferenceEquals(culture, previous) && culture.IsReadOnly)
                        return display;
                    var text = value.ToString(format, culture);
                    last = value;
                    previous = culture;
                    return display = text;
                }

                private static global::System.ReadOnlySpan<byte> Bits(ref T value) =>
                    global::System.Runtime.InteropServices.MemoryMarshal.AsBytes(
                        global::System.Runtime.InteropServices.MemoryMarshal.CreateReadOnlySpan(ref value, 1));
            }

        """;

    private static void EmitDirectColumnFormat(StringBuilder sb, DirectColumn col)
    {
        var isNullable = col.PropertyType.OriginalDefinition.SpecialType == SpecialType.System_Nullable_T;
        var unwrapped = WpfExpressionPaths.UnwrapNullable(col.PropertyType);
        var val = isNullable ? "v.Value" : "v";
        if (col.CachedNumberType is { } number)
        {
            if (isNullable) sb.AppendLine("                        if (!v.HasValue) return string.Empty;");
            sb.Append("                        return ((NumberCell<").Append(number).Append(">)cell).Format(")
                .Append(val).Append(", ").Append(col.Format is null ? "null" : CodeGenUtilities.EscapeStringLiteral(col.Format))
                .AppendLine(", culture);");
            return;
        }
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
        else if (col.UseEnumName)
        {
            if (isNullable) sb.AppendLine("                        if (!v.HasValue) return string.Empty;");
            sb.Append("                        return global::System.Enum.GetName(").Append(val)
                .Append(") ?? ").Append(val).AppendLine(".ToString();");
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
