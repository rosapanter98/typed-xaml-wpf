using System;
using System.Collections.Generic;
using System.ComponentModel;
using System.Linq;
using System.Windows.Controls;
using System.Windows.Data;
using System.Windows.Input;
using System.Windows.Threading;
using Xunit;

namespace TypedXaml.Wpf.Native.Tests;

public sealed partial class ReactiveComponentTests
{
    [Fact]
    public void Partial_state_and_field_state_call_both_hooks_once_per_change()
    {
        var assembly = Build("""
            using TypedXaml.Wpf;
            public sealed partial class Draft
            {
                [State] public partial string? Text { get; set; }
                [Observable] public partial int Edits { get; private set; }
                [Observable] private bool dirty;
                public string Log { get; private set; } = "";
                partial void OnTextChanging(string? value) => Log += "before ";
                partial void OnTextChanging(string? oldValue, string? newValue) => Log += $"{oldValue}->{newValue} ";
                partial void OnTextChanged(string? value) { Edits++; Dirty = true; }
                partial void OnTextChanged(string? oldValue, string? newValue) => Log += $"after {oldValue}->{Text} ";
                partial void OnDirtyChanged(bool oldValue, bool newValue) => Log += $"dirty {oldValue}->{newValue} ";
            }
            """, warningsAsErrors: true);
        dynamic draft = Activator.CreateInstance(assembly.GetType("Draft")!)!;
        Assert.False(draft is INotifyDataErrorInfo);
        draft.Text = "A";
        draft.Text = "A";
        draft.Text = "B";
        Assert.Equal(2, (int)draft.Edits);
        Assert.Equal("before ->A dirty False->True after ->A before A->B after A->B ", (string)draft.Log);
    }

    [Fact]
    public void Validation_tracks_initial_values_and_refreshes_commands_and_field_errors()
    {
        var assembly = Build("""
            using System.ComponentModel.DataAnnotations;
            using TypedXaml.Wpf;
            public sealed partial class Draft
            {
                [State, Required(ErrorMessage = "Name required")]
                public partial string? Name { get; set; }
                [Observable, Range(1, 10, ErrorMessage = "Out of range")]
                private int quantity = 2;
                [State, Compare(nameof(Name))] public partial string? Confirmation { get; set; }
                public bool CanSave => !HasErrors && Quantity > 0;
                [Command(CanExecute = nameof(CanSave))] private void Save() { }
            }
            """, warningsAsErrors: true);
        dynamic draft = Activator.CreateInstance(assembly.GetType("Draft")!)!;
        var validation = (INotifyDataErrorInfo)draft;
        var changed = new List<string?>();
        validation.ErrorsChanged += (_, e) => changed.Add(e.PropertyName);
        ICommand command = draft.SaveCommand;
        int invalidations = 0;
        command.CanExecuteChanged += (_, _) => invalidations++;
        Assert.False(command.CanExecute(null));
        Assert.Equal("Name required", Assert.Single(validation.GetErrors("Name").Cast<string>()));
        Assert.Empty(validation.GetErrors(null).Cast<string>());
        draft.Name = "Ada";
        Assert.False(command.CanExecute(null));
        Assert.Single(validation.GetErrors("Confirmation").Cast<string>());
        draft.Confirmation = "Ada";
        Assert.False(validation.HasErrors);
        Assert.True(command.CanExecute(null));
        Assert.Equal(1, invalidations);
        draft.Quantity = 99;
        Assert.Equal(2, invalidations);
        Assert.False(command.CanExecute(null));
        Assert.Equal("Out of range", Assert.Single(validation.GetErrors("Quantity").Cast<string>()));
        draft.ValidateAllProperties();
        Assert.Equal(new[] { "Name", "Confirmation", "Confirmation", "Quantity" }, changed);
    }

    [Theory]
    [InlineData("[State] private string? address;")]
    [InlineData("[Observable] public partial string? Address { get; set; }")]
    public void Validation_publishes_only_changed_messages_and_preserves_previous_results(string declaration)
    {
        var assembly = Build($$"""
            using System.ComponentModel.DataAnnotations;
            using TypedXaml.Wpf;
            public sealed partial class Draft
            {
                [Required(ErrorMessage = "Required"), MinLength(3, ErrorMessage = "Too short")]
                {{declaration}}
                [State, Range(1, 10, ErrorMessage = "Out of range")] private int count;
            }
            """, warningsAsErrors: true);
        dynamic draft = Activator.CreateInstance(assembly.GetType("Draft")!)!;
        var validation = (INotifyDataErrorInfo)draft;
        var changed = new List<string?>();
        validation.ErrorsChanged += (_, e) => changed.Add(e.PropertyName);
        var initial = validation.GetErrors("Address");
        Assert.True(validation.HasErrors);
        draft.Address = "A";
        var tooShort = validation.GetErrors("Address");
        draft.Address = "AB";
        Assert.Equal("Out of range", Assert.Single(validation.GetErrors("Count").Cast<string>()));
        draft.ValidateAllProperties();
        Assert.Equal(new[] { "Address" }, changed);
        Assert.True(validation.HasErrors);
        draft.Address = "ABC";
        Assert.True(validation.HasErrors);
        Assert.Equal(new[] { "Address", "Address" }, changed);
        draft.Count = 1;
        Assert.False(validation.HasErrors);
        Assert.Equal(new[] { "Address", "Address", "Count" }, changed);
        Assert.Empty(validation.GetErrors("Address").Cast<string>());
        Assert.Equal("Required", Assert.Single(initial.Cast<string>()));
        Assert.Equal("Too short", Assert.Single(tooShort.Cast<string>()));
    }

    [Fact]
    public void Required_suppresses_other_failures_but_nonempty_values_report_every_failed_rule()
    {
        var assembly = Build("""
            using System.ComponentModel.DataAnnotations;
            using TypedXaml.Wpf;
            public sealed partial class Draft
            {
                [State, MinLength(3, ErrorMessage = "Too short"), RegularExpression("[A-Z]+", ErrorMessage = "Uppercase only")]
                [Required(ErrorMessage = "Required")]
                public partial string? Code { get; set; }
            }
            """, warningsAsErrors: true);
        dynamic draft = Activator.CreateInstance(assembly.GetType("Draft")!)!;
        var validation = (INotifyDataErrorInfo)draft;
        draft.Code = " ";
        Assert.Equal("Required", Assert.Single(validation.GetErrors("Code").Cast<string>()));
        draft.Code = "a";
        var messages = validation.GetErrors("Code").Cast<string>().OrderBy(message => message, StringComparer.Ordinal);
        Assert.Equal(new[] { "Too short", "Uppercase only" }, messages);
        draft.Code = "ABC";
        Assert.False(validation.HasErrors);
    }

    [Fact]
    public void Derived_required_rule_tracks_other_state_with_a_fresh_context()
    {
        var assembly = Build("""
            using System.ComponentModel.DataAnnotations;
            using TypedXaml.Wpf;
            public sealed class RequiredForDeliveryAttribute : RequiredAttribute
            {
                protected override ValidationResult? IsValid(object? value, ValidationContext context)
                {
                    if (context.Items.ContainsKey("seen")) return new ValidationResult("Stale context");
                    context.Items.Add("seen", true);
                    return ((Draft)context.ObjectInstance).Delivery && !base.IsValid(value)
                        ? new ValidationResult("Address needed") : ValidationResult.Success;
                }
            }
            public sealed partial class Draft
            {
                [State] private bool delivery;
                [State, RequiredForDelivery] private string? address;
            }
            """, warningsAsErrors: true);
        dynamic draft = Activator.CreateInstance(assembly.GetType("Draft")!)!;
        var validation = (INotifyDataErrorInfo)draft;
        Assert.False(validation.HasErrors);
        draft.Delivery = true;
        Assert.Equal("Address needed", Assert.Single(validation.GetErrors("Address").Cast<string>()));
        draft.Delivery = false;
        Assert.False(validation.HasErrors);
    }

    [Fact]
    public void Field_rules_are_available_when_the_model_initializes_its_own_default_instance()
    {
        var assembly = Build("""
            using System.ComponentModel.DataAnnotations;
            using TypedXaml.Wpf;
            public sealed partial class Draft
            {
                public static Draft Default { get; } = new() { Name = " " };
                [State, Required(ErrorMessage = "Name required")] private string? name;
            }
            """, warningsAsErrors: true);
        var type = assembly.GetType("Draft")!;
        var original = (INotifyDataErrorInfo)type.GetProperty("Default")!.GetValue(null)!;
        Assert.Equal("Name required", Assert.Single(original.GetErrors("Name").Cast<string>()));
        var next = (INotifyDataErrorInfo)Activator.CreateInstance(type)!;
        Assert.Equal("Name required", Assert.Single(next.GetErrors("Name").Cast<string>()));
    }

    [Fact]
    public void Compare_rechecks_confirmation_when_only_the_unannotated_source_changes()
    {
        var assembly = Build("""
            using System.ComponentModel.DataAnnotations;
            using TypedXaml.Wpf;
            public sealed partial class Draft
            {
                [State] private string email = "a@example.org";
                [State, Compare(nameof(Email), ErrorMessage = "Mismatch")]
                public partial string? Confirmation { get; set; }
            }
            """, warningsAsErrors: true);
        dynamic draft = Activator.CreateInstance(assembly.GetType("Draft")!)!;
        var validation = (INotifyDataErrorInfo)draft;
        draft.Confirmation = draft.Email;
        Assert.False(validation.HasErrors);
        var changed = new List<string?>();
        validation.ErrorsChanged += (_, e) => changed.Add(e.PropertyName);
        draft.Email = "b@example.org";
        Assert.Equal("Mismatch", Assert.Single(validation.GetErrors("Confirmation").Cast<string>()));
        draft.Email = "a@example.org";
        Assert.False(validation.HasErrors);
        Assert.Equal(new[] { "Confirmation", "Confirmation" }, changed);
    }

    [Fact]
    public void Custom_validation_observes_other_state_and_gets_a_clean_context()
    {
        var assembly = Build("""
            using System.ComponentModel.DataAnnotations;
            using TypedXaml.Wpf;
            public sealed class WithinLimitAttribute : ValidationAttribute
            {
                protected override ValidationResult? IsValid(object? value, ValidationContext context)
                {
                    if (context.MemberName != "Quantity" || context.Items.ContainsKey("seen"))
                        return new ValidationResult("Stale context");
                    context.Items.Add("seen", true);
                    return (int)value! <= ((Draft)context.ObjectInstance).Limit
                        ? ValidationResult.Success : new ValidationResult("Limit exceeded");
                }
            }
            public sealed partial class Draft
            {
                [State] private int limit = 4;
                [State, WithinLimit] private int quantity = 3;
            }
            """, warningsAsErrors: true);
        dynamic draft = Activator.CreateInstance(assembly.GetType("Draft")!)!;
        var validation = (INotifyDataErrorInfo)draft;
        Assert.False(validation.HasErrors);
        draft.Limit = 1;
        Assert.Equal("Limit exceeded", Assert.Single(validation.GetErrors("Quantity").Cast<string>()));
        draft.Limit = 3;
        Assert.False(validation.HasErrors);
    }

    [Fact]
    public void Explicit_revalidation_refreshes_localized_display_names()
    {
        var assembly = Build("""
            using System.ComponentModel.DataAnnotations;
            using TypedXaml.Wpf;
            public static class Labels
            {
                public static string Recipient { get; set; } = "Email";
            }
            public sealed partial class Draft
            {
                [State, Required(ErrorMessage = "{0} required")]
                [Display(ResourceType = typeof(Labels), Name = nameof(Labels.Recipient))]
                public partial string? Address { get; set; }
            }
            """, warningsAsErrors: true);
        dynamic draft = Activator.CreateInstance(assembly.GetType("Draft")!)!;
        var validation = (INotifyDataErrorInfo)draft;
        Assert.Equal("Email required", Assert.Single(validation.GetErrors("Address").Cast<string>()));
        assembly.GetType("Labels")!.GetProperty("Recipient")!.SetValue(null, "Address");
        draft.ValidateAllProperties();
        Assert.Equal("Address required", Assert.Single(validation.GetErrors("Address").Cast<string>()));
    }

    [Fact]
    public void Existing_validation_owner_keeps_control_of_annotated_state()
    {
        var assembly = Build("""
            using System;
            using System.Collections;
            using System.ComponentModel;
            using System.ComponentModel.DataAnnotations;
            using TypedXaml.Wpf;
            public class ExternalValidator : INotifyDataErrorInfo
            {
                public bool HasErrors => true;
                public IEnumerable GetErrors(string? name) => new[] { "Server error" };
                public event EventHandler<DataErrorsChangedEventArgs>? ErrorsChanged { add { } remove { } }
            }
            public sealed partial class Draft : ExternalValidator
            {
                [State, Required] public partial string? Email { get; set; }
            }
            """, warningsAsErrors: true);
        dynamic draft = Activator.CreateInstance(assembly.GetType("Draft")!)!;
        draft.Email = "valid@example.org";
        var validation = (INotifyDataErrorInfo)draft;
        Assert.True(validation.HasErrors);
        Assert.Equal("Server error", Assert.Single(validation.GetErrors("Email").Cast<string>()));
    }

    [Fact]
    public void State_validation_updates_native_WPF_error_state()
    {
        var assembly = Build("""
            using System.ComponentModel.DataAnnotations;
            using TypedXaml.Wpf;
            public partial class Draft
            {
                [Observable, Required] public partial string? Name { get; set; }
            }
            """, warningsAsErrors: true);
        OnSta(() =>
        {
            var editor = new TextBox();
            editor.SetBinding(TextBox.TextProperty, new Binding("Name")
            {
                Source = Activator.CreateInstance(assembly.GetType("Draft")!),
                UpdateSourceTrigger = UpdateSourceTrigger.PropertyChanged
            });
            Dispatcher.CurrentDispatcher.Invoke(() => { }, DispatcherPriority.ApplicationIdle);
            Assert.True(Validation.GetHasError(editor));
            editor.SetCurrentValue(TextBox.TextProperty, "Ada");
            Dispatcher.CurrentDispatcher.Invoke(() => { }, DispatcherPriority.ApplicationIdle);
            Assert.False(Validation.GetHasError(editor));
            editor.SetCurrentValue(TextBox.TextProperty, "");
            Dispatcher.CurrentDispatcher.Invoke(() => { }, DispatcherPriority.ApplicationIdle);
            Assert.True(Validation.GetHasError(editor));
        });
    }

    [Fact]
    public void Nested_property_and_local_state_with_same_name_do_not_suppress_error_notifications()
    {
        var assembly = Build("""
            using System.ComponentModel.DataAnnotations;
            using TypedXaml.Wpf;
            public partial class Draft
            {
                [State] private string borrower = "Ada";
            }
            public partial class Editor
            {
                [State] private Draft draft = new();
                [State, Required] public partial string? Borrower { get; set; }
                public bool CanSave => !HasErrors && Draft.Borrower.Length > 0;
                [Command(CanExecute = nameof(CanSave))] private void Save() { }
            }
            """, warningsAsErrors: true);
        dynamic editor = Activator.CreateInstance(assembly.GetType("Editor")!)!;
        ICommand save = editor.SaveCommand;
        Assert.False(save.CanExecute(null));
        int changed = 0;
        save.CanExecuteChanged += (_, _) => changed++;
        editor.Borrower = "Ben";
        Assert.True(save.CanExecute(null));
        Assert.Equal(1, changed);
    }

    [Theory]
    [InlineData("[State] public string? Name { get; set; }")]
    [InlineData("[State] public partial int Count { get; init; }")]
    [InlineData("[Observable] public static partial bool Value { get; set; }")]
    [InlineData("[State, Required] private string? name; public bool HasErrors => true;")]
    public void Invalid_state_contracts_report_a_reactive_diagnostic(string member)
    {
        var (_, result) = WpfComponentGeneratorTests.Compile($$"""
            using TypedXaml.Wpf;
            using System.ComponentModel.DataAnnotations;
            public partial class Draft { {{member}} }
            """);
        Assert.Contains(result.Diagnostics, d => d.Id == "TX2507");
    }
}
