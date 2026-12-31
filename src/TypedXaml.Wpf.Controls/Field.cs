using System.ComponentModel;
using System.ComponentModel.DataAnnotations;
using System.Globalization;
using System.Reflection;
using System.Text.RegularExpressions;
using System.Windows;
using System.Windows.Automation;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using System.Windows.Data;
using ValidationResult = System.Windows.Controls.ValidationResult;

namespace TypedXaml.Wpf.Controls;

internal interface IPendingInputEditor
{
    bool HasPendingInput { get; }
    /// <summary>The last commit could not read the text. A Form must not save the previous value in its place.</summary>
    bool InvalidInput { get; }
    string InvalidMessage { get; }
    event EventHandler? PendingChanged;
    void CommitInput();
    void DiscardInput();
}

[TemplatedControl]
public sealed partial class Field : Control
{
    [DependencyProperty("")]
    public partial string Bind { get; set; }

    [DependencyProperty(Changed = nameof(Refresh))] public partial string? Label { get; set; }
    [DependencyProperty(Changed = nameof(Refresh))] public partial decimal? Min { get; set; }
    [DependencyProperty(Changed = nameof(Refresh))] public partial decimal? Max { get; set; }
    [DependencyProperty(Changed = nameof(Refresh))] public partial string? Unit { get; set; }

    [DependencyProperty(Changed = nameof(Refresh), Validate = nameof(ValidPrecision))]
    public partial int? Precision { get; set; }
    private static bool ValidPrecision(int? value) => NumberBox.ValidPrecision(value);

    [DependencyProperty]
    public partial DataTemplate? EditorTemplate { get; set; }

    [DependencyProperty] public partial FrameworkElement? Editor { get; private set; }
    [DependencyProperty] public partial string? Caption { get; private set; }
    [DependencyProperty] public partial string? HelpText { get; private set; }
    [DependencyProperty] public partial string? ErrorMessage { get; private set; }

    private static readonly DependencyProperty OwnerProperty = DependencyProperty.Register(
        "Owner", typeof(object), typeof(Field), new PropertyMetadata(null, Rebuild));

    private PropertyInfo? source;
    private string? generatedName;
    private string? serverError;
    private string? editorError;
    internal int FormOrder { get; set; }
    internal string MessageCaption { get; private set; } = "";

    internal void SetServerError(string? message)
    {
        if (serverError == message) return;
        serverError = message;
        ErrorMessage = editorError ?? serverError;
    }

    private void SetEditorError(string? message)
    {
        editorError = message;
        ErrorMessage = editorError ?? serverError;
    }

    private Annotations? annotations;

    partial void OnEditorTemplateChanged(DataTemplate? value) => Build();

    partial void OnBindChanged(string value)
    {
        var path = value ?? "";
        var dot = path.LastIndexOf('.');
        var oldOwner = GetValue(OwnerProperty);
        SetBinding(OwnerProperty, new Binding(dot < 0 ? "." : path[..dot]) { Mode = BindingMode.OneWay });
        if (ReferenceEquals(oldOwner, GetValue(OwnerProperty))) Build();
    }

    private static void Rebuild(DependencyObject sender, DependencyPropertyChangedEventArgs args) => ((Field)sender).Build();

    private static void Refresh(DependencyObject sender, DependencyPropertyChangedEventArgs args)
    {
        var field = (Field)sender;
        field.UpdatePresentation();
        if (args.Property != LabelProperty) return;
        // Reformat only our own annotation error, leaving application errors and the draft alone.
        if (field.EditBinding is { IsDirty: true, ValidationError.RuleInError: Annotations } invalid)
            invalid.ValidateWithoutUpdate();
        field.RefreshPendingError();
        if (Form.Owner(field) is not { } owner) return;
        if (owner.HasErrors) owner.QueueErrorRefresh();
        owner.NotifyChanges();
    }

    [GeneratedRegex("(?<=[a-z0-9])(?=[A-Z])")]
    private static partial Regex CamelBoundary();

    internal static string DisplayName(PropertyInfo property) =>
        property.GetCustomAttribute<DisplayAttribute>()?.GetName() ??
        property.GetCustomAttribute<DisplayNameAttribute>()?.DisplayName ??
        CamelBoundary().Replace(property.Name, " ");

    // Only changing the bound model, path or custom template should replace
    // an editor. A caption or bounds change can occur in the middle of an edit.
    private void UpdatePresentation()
    {
        if (Editor is not { } editor || source is not { } property) return;
        string caption = Label ?? DisplayName(property);
        // An intentionally hidden label must still name the editor, errors and summary links.
        string name = string.IsNullOrWhiteSpace(caption) ? DisplayName(property) : caption;
        if (string.IsNullOrWhiteSpace(name)) name = Bind;
        if (annotations != null) annotations.Caption = name;
        bool required = property.IsDefined(typeof(RequiredAttribute));
        Caption = required ? caption + " *" : caption;
        MessageCaption = string.IsNullOrWhiteSpace(caption) ? name : Caption;
        var current = AutomationProperties.GetName(editor);
        if (!BindingOperations.IsDataBound(editor, AutomationProperties.NameProperty) &&
            (string.IsNullOrEmpty(current) || current == generatedName))
        {
            AutomationProperties.SetName(editor, name);
            generatedName = name;
        }
        AutomationProperties.SetIsRequiredForForm(editor, required);
        if (editor is NumberBox number)
        {
            var range = property.GetCustomAttribute<RangeAttribute>();
            number.Minimum = Min ?? Limit(range?.Minimum);
            number.Maximum = Max ?? Limit(range?.Maximum);
            number.Unit = Unit;
            number.Precision = Precision;
        }
    }

    internal object? EditOwner => GetValue(OwnerProperty);
    internal PropertyInfo? EditProperty { get; private set; }
    internal BindingExpression? EditBinding { get; private set; }

    private void Build()
    {
        EditBinding = null;
        EditProperty = null;
        BuildEditor();
        Form.Owner(this)?.Track(this);
    }

    private void BuildEditor()
    {
        if (Editor is { } previous)
        {
            Validation.RemoveErrorHandler(previous, OnError);
            Binding.RemoveSourceUpdatedHandler(previous, OnEdited);
            if (previous is IPendingInputEditor oldPending)
            {
                oldPending.PendingChanged -= OnEdited;
                // Retire the editor even if creating its replacement or reading its baseline fails.
                Form.Owner(this)?.RetireEditor(oldPending);
            }
        }
        source = null;
        serverError = editorError = null;
        generatedName = null;
        MessageCaption = Bind;
        annotations = null;
        ClearValue(EditorPropertyKey);
        ClearValue(CaptionPropertyKey);
        ClearValue(HelpTextPropertyKey);
        ClearValue(ErrorMessagePropertyKey);
        if (GetValue(OwnerProperty) is not { } owner || string.IsNullOrWhiteSpace(Bind)) return;
        string name = Bind[(Bind.LastIndexOf('.') + 1)..];
        var property = ResolveProperty(owner.GetType(), name);
        if (property == null || property.GetMethod?.IsPublic != true || property.GetIndexParameters().Length != 0 ||
            EditorTemplate == null && !Supports(property))
        {
            SetEditorError(ControlText.Get(this, "CannotEdit", "Cannot edit {0}.", Bind));
            return;
        }

        source = property;
        var (editor, target) = EditorTemplate is { } template
            ? ((FrameworkElement)new ContentControl { Content = owner, ContentTemplate = template, Focusable = false }, (DependencyProperty?)null)
            : CreateEditor(property);
        if (target != null && property.IsDefined(typeof(ValidationAttribute), inherit: true))
            annotations = new Annotations(this, owner, property);
        Editor = editor;
        UpdatePresentation();
        HelpText = property.GetCustomAttribute<DisplayAttribute>()?.GetDescription();
        // Writing through a boxed struct or an init-only setter would corrupt immutable models.
        bool editable = !owner.GetType().IsValueType && property.SetMethod is { IsPublic: true } setter &&
            !setter.ReturnParameter.GetRequiredCustomModifiers().Any(m => m.FullName == "System.Runtime.CompilerServices.IsExternalInit") &&
            property.GetCustomAttribute<ReadOnlyAttribute>()?.IsReadOnly != true &&
            property.GetCustomAttribute<EditableAttribute>()?.AllowEdit != false;
        if (!editable) editor.IsEnabled = false;
        else
        {
            EditProperty = property;
            Binding.AddSourceUpdatedHandler(editor, OnEdited);
            if (EditorTemplate != null)
                editor.AddHandler(TextBoxBase.TextChangedEvent, new TextChangedEventHandler(Form.TemplateTextChanged), true);
            if (editor is IPendingInputEditor pending) pending.PendingChanged += OnEdited;
        }
        Validation.AddErrorHandler(editor, OnError);
        if (target == null) return;

        var binding = new Binding(name)
        {
            Source = owner,
            Mode = editable ? BindingMode.TwoWay : BindingMode.OneWay,
            UpdateSourceTrigger = UpdateSourceTrigger.PropertyChanged,
            NotifyOnSourceUpdated = true, ValidatesOnDataErrors = true, ValidatesOnNotifyDataErrors = true,
            ValidatesOnExceptions = true, NotifyOnValidationError = true
        };
        if (annotations != null) binding.ValidationRules.Add(annotations);
        EditBinding = (BindingExpression)editor.SetBinding(target, binding);
    }

    private void OnEdited(object? sender, EventArgs args)
    {
        RefreshPendingError();
        Form.Owner(this)?.Edited(this);
    }

    private void RefreshPendingError()
    {
        if (Editor is IPendingInputEditor pending)
            SetEditorError(pending.InvalidInput
                ? ControlText.Get(this, "FieldNeeds", "{0} needs {1}.", MessageCaption, pending.InvalidMessage)
                : Validation.GetErrors(Editor).FirstOrDefault()?.ErrorContent?.ToString());
    }

    internal static PropertyInfo? ResolveProperty(Type type, string name)
    {
        for (var current = type; current != null; current = current.BaseType)
        {
            var property = current.GetProperty(name, BindingFlags.Public | BindingFlags.Instance | BindingFlags.DeclaredOnly);
            if (property != null) return property;
        }
        return null;
    }

    private void OnError(object? sender, ValidationErrorEventArgs args)
    {
        if (EditorTemplate != null)
        {
            // A failed conversion leaves the model unchanged, so no source update is raised.
            if (args.Action == ValidationErrorEventAction.Added &&
                args.Error.BindingInError is BindingExpressionBase { IsDirty: true })
                Form.Owner(this)?.Edited(this);
            return;
        }
        if (Editor is IPendingInputEditor)
            RefreshPendingError();
        else if (Editor is { } editor)
            SetEditorError(Validation.GetErrors(editor).FirstOrDefault()?.ErrorContent?.ToString());
        if (EditBinding?.IsDirty == true) Form.Owner(this)?.Edited(this);
        if (args.Action == ValidationErrorEventAction.Removed) Form.Owner(this)?.RecheckInput(this);
    }

    private static Type Underlying(PropertyInfo property) =>
        Nullable.GetUnderlyingType(property.PropertyType) ?? property.PropertyType;

    internal static bool Supports(PropertyInfo property)
    {
        if (property.GetMethod?.IsPublic != true || property.GetIndexParameters().Length != 0) return false;
        var type = Underlying(property);
        return type.IsEnum || type == typeof(bool) || type == typeof(DateTime) || type == typeof(TimeSpan) || type == typeof(string)
            || (Type.GetTypeCode(type) >= TypeCode.SByte && Type.GetTypeCode(type) <= TypeCode.Decimal);
    }

    private (FrameworkElement, DependencyProperty) CreateEditor(PropertyInfo property)
    {
        var type = Underlying(property);
        var nullable = type != property.PropertyType;
        if (type == typeof(bool))
        {
            var box = new CheckBox { IsThreeState = nullable, VerticalContentAlignment = VerticalAlignment.Center };
            box.SetResourceReference(MinHeightProperty, Theme.Key("Height"));
            return (box, ToggleButton.IsCheckedProperty);
        }
        if (type.IsEnum)
        {
            var values = Enum.GetValues(type).Cast<object?>().ToList();
            if (nullable) values.Insert(0, null);
            var list = new ComboBox { ItemsSource = values };
            list.SetResourceReference(StyleProperty, Theme.Key("ComboBox"));
            return (list, Selector.SelectedItemProperty);
        }
        if (type == typeof(TimeSpan)) return (new TimeSpanBox(), TimeSpanBox.ValueProperty);
        if (type == typeof(DateTime) && property.GetCustomAttribute<DataTypeAttribute>()?.DataType == DataType.DateTime)
            return (new DateTimePicker(), DateTimePicker.ValueProperty);
        if (type == typeof(DateTime))
            return (new DateField { MinHeight = 30 }, DatePicker.SelectedDateProperty);
        if (type == typeof(string))
        {
            int length = property.GetCustomAttribute<MaxLengthAttribute>()?.Length ??
                property.GetCustomAttribute<StringLengthAttribute>()?.MaximumLength ?? 0;
            var text = new TextBox { MaxLength = Math.Max(0, length) };
            text.SetResourceReference(StyleProperty, Theme.Key("TextBox"));
            return (text, TextBox.TextProperty);
        }
        return (new NumberBox { IsInteger = Type.GetTypeCode(type) <= TypeCode.UInt64 }, NumberBox.ValueProperty);
    }

    private static decimal? Limit(object? value) =>
        decimal.TryParse(Convert.ToString(value, CultureInfo.InvariantCulture), NumberStyles.Float,
            CultureInfo.InvariantCulture, out var limit) ? limit : null;

    private sealed class Annotations(Field field, object owner, PropertyInfo property)
        : ValidationRule(ValidationStep.ConvertedProposedValue, true)
    {
        public string Caption { get; set; } = "";

        public override ValidationResult Validate(object value, CultureInfo cultureInfo)
        {
            if (value == null && property.PropertyType.IsValueType && Nullable.GetUnderlyingType(property.PropertyType) == null)
                return new ValidationResult(false, ControlText.Get(field, "FieldRequired", "{0} is required.", Caption));
            var context = new ValidationContext(owner) { MemberName = property.Name, DisplayName = Caption };
            var errors = new List<System.ComponentModel.DataAnnotations.ValidationResult>();
            return Validator.TryValidateProperty(value, context, errors)
                ? ValidationResult.ValidResult : new ValidationResult(false, errors[0].ErrorMessage);
        }
    }
}
