namespace XamlToCSharpGenerator.WPF.Emission;

internal static class PropertyDescriptorEmitter
{
    public static void EmitHelpers(GraphEmitter emitter)
        => EmitHelpers(emitter.Builder, emitter.MemberIndent);

    public static void EmitHelpers(System.Text.StringBuilder builder, string indent, bool includeWritable = false)
    {
        foreach (var line in new[]
        {
            (includeWritable ? "private class " : "private sealed class ") +
                "__WXSG_ObservedProperty<TSource, TValue> : global::System.ComponentModel.PropertyDescriptor",
            "{",
            "    private readonly global::System.Func<TSource, TValue> read;",
            "    private readonly global::System.Action<TSource, global::System.EventHandler> addChanged, removeChanged;",
            "    public __WXSG_ObservedProperty(string name, global::System.Func<TSource, TValue> read,",
            "        global::System.Action<TSource, global::System.EventHandler> addChanged = null, global::System.Action<TSource, global::System.EventHandler> removeChanged = null) : base(name, null)",
            "    { this.read = read; this.addChanged = addChanged; this.removeChanged = removeChanged; }",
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
            "    public override object GetValue(object component) => component is TSource source ? (object)read(source) : global::System.Windows.DependencyProperty.UnsetValue;",
            "    public override bool CanResetValue(object component) => false;",
            "    public override bool ShouldSerializeValue(object component) => false;",
            "    public override void ResetValue(object component) => throw new global::System.NotSupportedException();",
            "    public override void SetValue(object component, object value) => throw new global::System.NotSupportedException();",
            "}",
        }) builder.AppendLine(indent + line);

        if (!includeWritable) return;
        builder.AppendLine();
        foreach (var line in new[]
        {
            "private sealed class __WXSG_WritableProperty<TSource, TValue> : __WXSG_ObservedProperty<TSource, TValue>",
            "{",
            "    private readonly global::System.Action<TSource, TValue> write;",
            "    public __WXSG_WritableProperty(string name, global::System.Func<TSource, TValue> read,",
            "        global::System.Action<TSource, TValue> write) : base(name, read) => this.write = write;",
            "    public override bool IsReadOnly => false;",
            "    public override void SetValue(object component, object value) => write((TSource)component, (TValue)value);",
            "}",
        }) builder.AppendLine(indent + line);
    }
}
