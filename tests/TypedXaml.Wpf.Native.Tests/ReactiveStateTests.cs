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
