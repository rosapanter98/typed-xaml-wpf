using Microsoft.CodeAnalysis;
using TypedXaml.Wpf.Core.Native;

namespace TypedXaml.Wpf.Core.Emission;

internal static class PropertyDescriptorEmitter
{
    internal sealed class SharedScope(string owner, INamedTypeSymbol? viewType)
    {
        internal string Owner { get; } = owner;
        internal WpfNativeBindingSupport Usage { get; private set; }
        // Attributes on the view (e.g. Obsolete) can change diagnostics inside
        // its members. Keep those getters in the original lexical scope.
        internal bool CanReadOutsideView { get; private set; } = viewType?.GetAttributes().IsEmpty != false;

        // The extension is a sibling of the view. A nested model or a type
        // argument can be visible only from inside the generated partial class.
        internal void CheckReadAccess(ITypeSymbol receiver, ITypeSymbol valueType)
        {
            CanReadOutsideView = CanReadOutsideView && Visible(receiver) && Visible(valueType);

            // Batched validation can supply symbols from a related compilation.
            // Only access independent of the containing view qualifies.
            static bool Visible(ITypeSymbol type)
            {
                if (type is IArrayTypeSymbol array) return Visible(array.ElementType);
                if (type is not INamedTypeSymbol named) return false;
                for (INamedTypeSymbol? current = named; current != null; current = current.ContainingType)
                {
                    if (current.IsFileLocal || current.DeclaredAccessibility is not (Accessibility.Public or Accessibility.Internal))
                        return false;
                    foreach (var argument in current.TypeArguments)
                        if (!Visible(argument)) return false;
                }
                return true;
            }
        }

        internal string UseExpressionHelpers()
        {
            Usage |= WpfNativeBindingSupport.Expression;
            return Owner + ".";
        }

        internal void Record(bool writable) =>
            Usage |= writable ? WpfNativeBindingSupport.Writable : WpfNativeBindingSupport.ReadOnly;
    }

    internal static string EmitAccessor(ITypeSymbol receiver, ITypeSymbol valueType, string name,
        string read, string? write = null, WpfAuthoredLocation? location = null, IEventSymbol? changeEvent = null,
        SharedScope? shared = null)
    {
        if (write is null) shared?.CheckReadAccess(receiver, valueType);
        return EmitAccessor(receiver.ToDisplayString(SymbolDisplayFormat.FullyQualifiedFormat),
            valueType.ToDisplayString(SymbolDisplayFormat.FullyQualifiedFormat), name, read, write, location, changeEvent, shared);
    }

    internal static string EmitAccessor(string receiver, string valueType, string name,
        string read, string? write = null, WpfAuthoredLocation? location = null, IEventSymbol? changeEvent = null,
        SharedScope? shared = null)
    {
        var writable = write is not null;
        shared?.Record(writable);
        return "new " + (shared is null ? "" : shared.Owner + ".") +
            (writable ? "__WXSG_WritableProperty<" : "__WXSG_ObservedProperty<") +
            receiver + ", " + valueType + ">(" +
            name + ", " + Map(read) +
            (changeEvent is null ? "" : ", (__source, __handler) => __source.@" + changeEvent.Name + " += __handler" +
                ", (__source, __handler) => __source.@" + changeEvent.Name + " -= __handler") +
            (write is not null ? ", " + Map("(__source, __value) => " + write) : "") +
            (location is { } authored ? ", location: " + authored.TraceLiteral : "") + ")";

        string Map(string lambda) => location is { } authored
            ? "\n" + authored.LineDirective + "\n" + lambda + "\n#line default\n"
            : lambda;
    }

    public static void EmitHelpers(System.Text.StringBuilder builder, string indent, bool includeWritable = false,
        bool shared = false)
    {
        var visibility = shared ? "internal " : "private ";
        foreach (var line in new[]
        {
            visibility + (includeWritable ? "class " : "sealed class ") +
                "__WXSG_ObservedProperty<TSource, TValue> : global::System.ComponentModel.PropertyDescriptor",
            "{",
            "    private readonly global::System.Func<TSource, TValue> read;",
            "    private readonly string location;",
            "    private readonly global::System.Action<TSource, global::System.EventHandler> addChanged, removeChanged;",
            "    public __WXSG_ObservedProperty(string name, global::System.Func<TSource, TValue> read,",
            "        global::System.Action<TSource, global::System.EventHandler> addChanged = null, global::System.Action<TSource, global::System.EventHandler> removeChanged = null, string location = null) : base(name, null)",
            "    { this.read = read; this.addChanged = addChanged; this.removeChanged = removeChanged; this.location = location; }",
            "    public override bool Equals(object other) => global::System.Object.ReferenceEquals(this, other);",
            "    public override int GetHashCode() => global::System.Runtime.CompilerServices.RuntimeHelpers.GetHashCode(this);",
            "    public override bool SupportsChangeEvents => addChanged != null;",
            "    public override void AddValueChanged(object component, global::System.EventHandler handler)",
            "    { if (addChanged != null) { if (component is TSource source) addChanged(source, handler); } else base.AddValueChanged(component, handler); }",
            "    public override void RemoveValueChanged(object component, global::System.EventHandler handler)",
            "    { if (removeChanged != null) { if (component is TSource source) removeChanged(source, handler); } else base.RemoveValueChanged(component, handler); }",
            "    public override global::System.Type ComponentType => typeof(TSource);",
            "    public override global::System.Type PropertyType => typeof(TValue);",
            "    public override bool IsReadOnly => true;",
            "    public override object GetValue(object component)",
            "    {",
            "        if (component is not TSource source)",
            "        {",
            "            if (location != null && component != null) ReportFailure(\"Expected source type '\" + typeof(TSource).FullName + \"'.\");",
            "            return global::System.Windows.DependencyProperty.UnsetValue;",
            "        }",
            "        try { return (object)read(source); }",
            "        catch (global::System.Exception error) when (location != null && error is (global::System.NullReferenceException or",
            "            global::System.ArgumentOutOfRangeException or global::System.IndexOutOfRangeException or",
            "            global::System.Collections.Generic.KeyNotFoundException or global::System.InvalidOperationException or",
            "            global::System.ArithmeticException or global::System.FormatException))",
            "        {",
            "            ReportFailure(\"Getter failed with \" + error.GetType().Name + \".\");",
            // WPF owns getter failures, including failed async requests and fallback.
            "            throw;",
            "        }",
            "    }",
            "    private void ReportFailure(string reason)",
            "    {",
            "        global::System.Diagnostics.PresentationTraceSources.DataBindingSource.TraceEvent(",
            "            global::System.Diagnostics.TraceEventType.Warning, 402,",
            "            \"TX0402 Compiled binding at \" + location + \" (\" + Name + \"): \" + reason);",
            "    }",
            "    public override bool CanResetValue(object component) => false;",
            "    public override bool ShouldSerializeValue(object component) => false;",
            "    public override void ResetValue(object component) => throw new global::System.NotSupportedException();",
            "    public override void SetValue(object component, object value) => throw new global::System.NotSupportedException();",
            "}",
        }) builder.AppendLine(indent + line);

        if (shared)
        {
            builder.AppendLine();
            builder.AppendLine(indent + "internal static void Read<TSource, TValue>(global::System.Windows.Data.Binding binding, string name,");
            builder.AppendLine(indent + "    global::System.Func<TSource, TValue> read, string location,");
            builder.AppendLine(indent + "    global::System.Windows.Data.BindingMode mode = global::System.Windows.Data.BindingMode.OneWay)");
            builder.AppendLine(indent + "{");
            builder.AppendLine(indent + "    binding.Mode = mode;");
            builder.AppendLine(indent + "    binding.Path = new global::System.Windows.PropertyPath(\"(0)\",");
            builder.AppendLine(indent + "        new __WXSG_ObservedProperty<TSource, TValue>(name, read, location: location));");
            builder.AppendLine(indent + "}");
        }

        if (!includeWritable) return;
        builder.AppendLine();
        foreach (var line in new[]
        {
            "[global::System.CodeDom.Compiler.GeneratedCodeAttribute(\"TypedXaml.Wpf.WritableProperty\", \"" +
                typeof(PropertyDescriptorEmitter).Assembly.GetName().Version + "\")]",
            visibility + "sealed class __WXSG_WritableProperty<TSource, TValue> : __WXSG_ObservedProperty<TSource, TValue>",
            "{",
            "    private readonly global::System.Action<TSource, TValue> write;",
            "    public __WXSG_WritableProperty(string name, global::System.Func<TSource, TValue> read,",
            "        global::System.Action<TSource, TValue> write, string location = null) : base(name, read, location: location) => this.write = write;",
            "    public override bool IsReadOnly => false;",
            "    public override void SetValue(object component, object value) => write((TSource)component, (TValue)value);",
            "}",
        }) builder.AppendLine(indent + line);
    }
}
