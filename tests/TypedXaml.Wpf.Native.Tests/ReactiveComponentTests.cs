using System;
using System.Collections.ObjectModel;
using System.ComponentModel;
using System.IO;
using System.Linq;
using System.Reflection;
using System.Runtime.ExceptionServices;
using System.Threading;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Interop;
using System.Windows.Threading;
using Microsoft.CodeAnalysis;
using Xunit;

namespace TypedXaml.Wpf.Native.Tests;

public sealed class ReactiveComponentTests
{
    [Fact]
    public void Derived_state_and_base_state_publish_to_the_same_event()
    {
        var assembly = Build("""
            using TypedXaml.Wpf;
            public partial class Base<T> { [Observable] private T? item; }
            public partial class Editor : Base<string> { [State] private bool active; }
            """);
        dynamic editor = Activator.CreateInstance(assembly.GetType("Editor")!)!;
        var changed = new System.Collections.Generic.List<string?>();
        ((INotifyPropertyChanged)editor).PropertyChanged += (_, e) => changed.Add(e.PropertyName);
        editor.Item = "loan";
        editor.Active = true;
        Assert.Equal(new[] { "Item", "Active" }, changed);
    }

    [Fact]
    public void Synchronous_command_propagates_failures_to_the_caller()
    {
        var assembly = Build("""
            using TypedXaml.Wpf;
            public partial class Editor
            {
                [Command] private void Save() => throw new System.InvalidOperationException("failed");
            }
            """);
        dynamic editor = Activator.CreateInstance(assembly.GetType("Editor")!)!;
        ICommand command = editor.SaveCommand;
        var previous = SynchronizationContext.Current;
        try
        {
            // Keep any incorrectly posted async exception off the test process.
            var context = new DispatcherSynchronizationContext(Dispatcher.CurrentDispatcher);
            SynchronizationContext.SetSynchronizationContext(context);
            Assert.Throws<InvalidOperationException>(() => command.Execute(null));
        }
        finally { SynchronizationContext.SetSynchronizationContext(previous); }
    }

    [Fact]
    public void Sealed_components_preserve_nullable_signatures_without_diagnostics()
    {
        Build("""
            using TypedXaml.Wpf;
            using System.Collections.Generic;
            public sealed partial class Editor : System.Windows.DependencyObject
            {
                [Observable] private string? title;
                partial void OnTitleChanged(string? value) {}
                [State] private IReadOnlyList<string?>? tags;
                [Prop] public partial IReadOnlyList<string?>? Items { get; set; }
                public void Reset() { Title = null; Tags = null; Items = null; }
            }
            """, warningsAsErrors: true);
    }

    [Fact]
    public void Prop_defaults_have_the_declared_runtime_type()
    {
        var assembly = Build("""
            using TypedXaml.Wpf;
            public enum Status { Missing = -1 }
            public partial class Editor : System.Windows.DependencyObject
            {
                [Prop(Status.Missing)] public partial Status Current { get; set; }
                [Prop(0)] public partial double Scale { get; set; }
                [Prop(Default = 12)] public partial double? Value { get; set; }
            }
            """);
        OnSta(() =>
        {
            dynamic editor = Activator.CreateInstance(assembly.GetType("Editor")!)!;
            Assert.Equal("Missing", (string)editor.Current.ToString());
            Assert.Equal(0.0, (double)editor.Scale);
            Assert.Equal(12.0, (double?)editor.Value);
        });
    }

    [Fact]
    public void Incompatible_default_is_diagnosed_before_registration()
    {
        var (_, result) = WpfComponentGeneratorTests.Compile("""
            using TypedXaml.Wpf;
            public partial class Editor : System.Windows.DependencyObject
            {
                [Prop("abc")] public partial double Scale { get; set; }
            }
            """);
        Assert.Contains(result.Diagnostics, d => d.Id == "TX2507" && d.GetMessage().Contains("Scale"));
    }

    [Fact]
    public void Typed_command_rejects_wrong_input_and_accepts_compatible_guard()
    {
        var assembly = Build("""
            using TypedXaml.Wpf;
            public partial class Editor
            {
                public int Saved { get; private set; } = -1;
                [Command(CanExecute = nameof(Valid))] private void Save(int id) => Saved = id;
                private bool Valid(object value) => value is int;
            }
            """);
        dynamic editor = Activator.CreateInstance(assembly.GetType("Editor")!)!;
        ICommand command = editor.SaveCommand;
        Assert.False(command.CanExecute("123"));
        Assert.False(command.CanExecute(null));
        command.Execute("123");
        Assert.Equal(-1, (int)editor.Saved);
        Assert.True(command.CanExecute(42));
        command.Execute(42);
        Assert.Equal(42, (int)editor.Saved);
    }

    [Theory]
    [InlineData("[Command] void Save<T>(T item) { }")]
    [InlineData("[Command] void Save(ref int item) { }")]
    [InlineData("[Command(CanExecute = nameof(Valid))] void Save() { } bool Valid(int id) => true;")]
    [InlineData("[Command(CanExecute = nameof(Valid))] void Save(int id) { } bool Valid(string s) => true;")]
    [InlineData("[Command(CanExecute = nameof(Valid))] void Save() { } bool Valid<T>() => true;")]
    public void Invalid_command_signatures_are_diagnosed(string members)
    {
        var (_, result) = WpfComponentGeneratorTests.Compile($$"""
            using TypedXaml.Wpf;
            public partial class Editor { {{members}} }
            """);
        Assert.Contains(result.Diagnostics, d => d.Id == "TX2507" && d.GetMessage().Contains("Save"));
    }

    [Fact]
    public void First_read_after_attachment_and_replacement_while_detached_keep_one_subscription()
    {
        var assembly = Build("""
            using System.Collections.ObjectModel;
            using TypedXaml.Wpf;
            [Component] public partial class Editor : System.Windows.Controls.UserControl
            {
                [State] private ObservableCollection<string> rows = new();
                [Prop] public partial ObservableCollection<string>? Other { get; set; }
                public int Count => Rows.Count;
                public int OtherCount => Other?.Count ?? 0;
            }
            """);
        OnSta(() =>
        {
            using var host = new HwndSource(new HwndSourceParameters("Reactive component test")
            {
                WindowStyle = unchecked((int)0x80000000), ExtendedWindowStyle = 0x08000080, Width = 100, Height = 100
            });
            dynamic editor = Activator.CreateInstance(assembly.GetType("Editor")!)!;
            var changes = 0;
            ((INotifyPropertyChanged)editor).PropertyChanged += (_, e) =>
            {
                if (e.PropertyName is "Count" or "OtherCount") changes++;
            };
            void Attach(bool show)
            {
                host.RootVisual = show ? (UserControl)editor : null;
                Dispatcher.CurrentDispatcher.Invoke(() => {}, DispatcherPriority.ContextIdle);
                changes = 0;
            }
            ((UserControl)editor).BeginInit();
            ((UserControl)editor).EndInit();
            Attach(true);
            ObservableCollection<string> original = editor.Rows;
            original.Add("one");
            Assert.Equal(1, changes);
            Attach(false);
            var rows = new ObservableCollection<string>();
            var other = new ObservableCollection<string>();
            editor.Rows = rows;
            editor.Other = other;
            changes = 0;
            rows.Add("two");
            other.Add("three");
            original.Add("four");
            Assert.Equal(0, changes);
            Attach(true);
            rows.Add("five");
            other.Add("six");
            original.Add("seven");
            Assert.Equal(2, changes);
            Attach(false);
            rows.Clear();
            other.Clear();
            Assert.Equal(0, changes);
        });
    }

    private static Assembly Build(string source, bool warningsAsErrors = false)
    {
        var (compilation, result) = WpfComponentGeneratorTests.Compile(source);
        Assert.Empty(result.Diagnostics);
        using var pe = new MemoryStream();
        var emit = compilation.Emit(pe, cancellationToken: TestContext.Current.CancellationToken);
        Assert.True(emit.Success && (!warningsAsErrors || !emit.Diagnostics.Any(d => d.Severity == DiagnosticSeverity.Warning)),
            string.Join("\n", emit.Diagnostics));
        return Assembly.Load(pe.ToArray());
    }

    private static void OnSta(Action action)
    {
        ExceptionDispatchInfo? failure = null;
        var thread = new Thread(() =>
        {
            try { action(); }
            catch (Exception error) { failure = ExceptionDispatchInfo.Capture(error); }
            finally { Dispatcher.CurrentDispatcher.InvokeShutdown(); }
        });
        thread.SetApartmentState(ApartmentState.STA);
        thread.Start();
        Assert.True(thread.Join(TimeSpan.FromSeconds(20)));
        failure?.Throw();
    }
}
