using System.Text;

namespace XamlToCSharpGenerator.WPF.Emission;

internal static class FormValidationBindingEmitter
{
    internal const string HelperName = "__WXSG_FormValidation";

    internal static void EmitHelpers(StringBuilder builder, string indent, bool shared = false)
    {
        builder.AppendLine(indent + (shared ? "internal" : "private") + " static class " + HelperName);
        foreach (var line in """
            {
                private static readonly global::System.Windows.DependencyProperty ActiveProperty =
                    global::System.Windows.DependencyProperty.RegisterAttached("Active", typeof(bool), typeof(__WXSG_FormValidation),
                        new global::System.Windows.PropertyMetadata(false));
                private static readonly global::System.Windows.DependencyProperty ScopeProperty =
                    global::System.Windows.DependencyProperty.RegisterAttached("Scope", typeof(Scope), typeof(__WXSG_FormValidation),
                        new global::System.Windows.FrameworkPropertyMetadata(null,
                            global::System.Windows.FrameworkPropertyMetadataOptions.Inherits, ChangeScope, IncludeForm));
                private static readonly global::System.Windows.DependencyProperty FieldProperty =
                    global::System.Windows.DependencyProperty.RegisterAttached("Field", typeof(bool), typeof(__WXSG_FormValidation),
                        new global::System.Windows.PropertyMetadata(false, ChangeField));
                private static readonly global::System.Windows.DependencyProperty CountProperty =
                    global::System.Windows.DependencyProperty.RegisterAttached("Count", typeof(int), typeof(__WXSG_FormValidation),
                        new global::System.Windows.PropertyMetadata(0));

                // Inherit the chain of enclosing forms. Counters never hold fields or target controls.
                private sealed class Scope
                {
                    private readonly global::System.Windows.DependencyObject form;
                    private readonly Scope parent;

                    internal Scope(global::System.Windows.DependencyObject form, Scope parent)
                    {
                        this.form = form;
                        this.parent = parent;
                    }

                    internal void Update(int delta)
                    {
                        form.SetValue(CountProperty, (int)form.GetValue(CountProperty) + delta);
                        parent?.Update(delta);
                    }
                }

                // Coercion adds this form without replacing the inherited base value,
                // so an enclosing scope can be activated, removed or replaced later.
                private static object IncludeForm(global::System.Windows.DependencyObject sender, object inherited) =>
                    (bool)sender.GetValue(ActiveProperty) ? new Scope(sender, (Scope)inherited) : inherited;

                private static void ChangeScope(global::System.Windows.DependencyObject sender,
                    global::System.Windows.DependencyPropertyChangedEventArgs args)
                {
                    if (!(sender is global::System.Windows.FrameworkElement)) return;
                    if ((bool)sender.GetValue(FieldProperty))
                    {
                        ((Scope)args.OldValue)?.Update(-1);
                        ((Scope)args.NewValue)?.Update(1);
                    }
                    // WPF's routed Validation.Error is opt-in. Observe the existing HasError
                    // property instead, including conversion failures and already-invalid fields.
                    if (args.NewValue == null)
                        global::System.Windows.Data.BindingOperations.ClearBinding(sender, FieldProperty);
                    else if (args.OldValue == null)
                        global::System.Windows.Data.BindingOperations.SetBinding(sender, FieldProperty,
                            new global::System.Windows.Data.Binding
                            {
                                Path = new global::System.Windows.PropertyPath(global::System.Windows.Controls.Validation.HasErrorProperty),
                                Mode = global::System.Windows.Data.BindingMode.OneWay,
                                RelativeSource = global::System.Windows.Data.RelativeSource.Self,
                                ValidatesOnNotifyDataErrors = false
                            });
                }

                private static void ChangeField(global::System.Windows.DependencyObject sender,
                    global::System.Windows.DependencyPropertyChangedEventArgs args) =>
                    ((Scope)sender.GetValue(ScopeProperty))?.Update((bool)args.NewValue ? 1 : -1);

                internal static global::System.Windows.Data.MultiBinding Create(string name, bool negate, bool hidden, object fallback) =>
                    Initialize(new global::System.Windows.Data.MultiBinding(), name, negate, hidden, fallback);

                internal static global::System.Windows.Data.MultiBinding Initialize(
                    global::System.Windows.Data.MultiBinding binding, string name, bool negate, bool hidden, object fallback)
                {
                    binding.Mode = global::System.Windows.Data.BindingMode.OneWay;
                    binding.ValidatesOnNotifyDataErrors = false;
                    binding.Converter = new Project(negate, hidden);
                    if (!global::System.Object.ReferenceEquals(fallback, global::System.Windows.DependencyProperty.UnsetValue))
                        binding.FallbackValue = fallback;
                    binding.Bindings.Add(new global::System.Windows.Data.Binding { ElementName = name, ValidatesOnNotifyDataErrors = false });
                    binding.Bindings.Add(new global::System.Windows.Data.Binding
                    {
                        ElementName = name, ValidatesOnNotifyDataErrors = false,
                        Path = new global::System.Windows.PropertyPath(CountProperty)
                    });
                    return binding;
                }

                private sealed class Project : global::System.Windows.Data.IMultiValueConverter
                {
                    private readonly bool negate;
                    private readonly global::System.Windows.Visibility empty;

                    internal Project(bool negate, bool hidden)
                    {
                        this.negate = negate;
                        empty = hidden ? global::System.Windows.Visibility.Hidden : global::System.Windows.Visibility.Collapsed;
                    }

                    public object Convert(object[] values, global::System.Type targetType, object parameter,
                        global::System.Globalization.CultureInfo culture)
                    {
                        if (!(values[0] is global::System.Windows.FrameworkElement form))
                            return global::System.Windows.DependencyProperty.UnsetValue;
                        if (!(bool)form.GetValue(ActiveProperty))
                        {
                            form.SetValue(ActiveProperty, true);
                            form.CoerceValue(ScopeProperty);
                        }
                        // A summary needs a fresh notification for every change of membership,
                        // including transitions between two non-empty sets of invalid fields.
                        if (targetType == typeof(global::System.WeakReference<global::System.Windows.FrameworkElement>))
                            return new global::System.WeakReference<global::System.Windows.FrameworkElement>(form);
                        var invalid = (int)form.GetValue(CountProperty) != 0;
                        if (negate) return !invalid;
                        return invalid ? global::System.Windows.Visibility.Visible : empty;
                    }

                    public object[] ConvertBack(object value, global::System.Type[] targetTypes, object parameter,
                        global::System.Globalization.CultureInfo culture) => throw new global::System.NotSupportedException();
                }
            }
            """.Split('\n'))
            builder.AppendLine(indent + line.TrimEnd('\r'));
    }
}
