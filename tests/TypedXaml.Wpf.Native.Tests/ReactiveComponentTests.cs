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

public sealed partial class ReactiveComponentTests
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
    public void Shared_collections_do_not_keep_a_never_mounted_component_alive()
    {
        var assembly = Build("""
            using System.Collections.ObjectModel;
            using TypedXaml.Wpf;
            [Component] public partial class Editor : System.Windows.Controls.UserControl
            {
                [State] private ObservableCollection<string> rows = new();
                [Prop] public partial ObservableCollection<string>? Other { get; set; }
                public bool CanSave => Rows.Count > 0 && Other?.Count > 0;
                [Command(CanExecute = nameof(CanSave))] public void Save() { }
            }
            """);

        OnSta(() =>
        {
            var rows = new ObservableCollection<string>();
            var other = new ObservableCollection<string>();
            var weak = CreateEditor(assembly, rows, other);
            for (var i = 0; i < 5 && weak.IsAlive; i++)
            {
                Dispatcher.CurrentDispatcher.Invoke(() => { }, DispatcherPriority.ContextIdle);
                GC.Collect();
                GC.WaitForPendingFinalizers();
                GC.Collect();
            }
            Assert.False(weak.IsAlive);
            GC.KeepAlive(rows);
            GC.KeepAlive(other);
        });

        [System.Runtime.CompilerServices.MethodImpl(System.Runtime.CompilerServices.MethodImplOptions.NoInlining)]
        static WeakReference CreateEditor(Assembly assembly, ObservableCollection<string> rows, ObservableCollection<string> other)
        {
            dynamic editor = Activator.CreateInstance(assembly.GetType("Editor")!)!;
            editor.Rows = rows;
            editor.Other = other;
            ICommand command = editor.SaveCommand;
            var changes = 0;
            command.CanExecuteChanged += (_, _) => changes++;
            Assert.False(command.CanExecute(null));
            rows.Add("one");
            other.Add("two");
            Assert.True(command.CanExecute(null));
            Assert.Equal(2, changes);
            return new WeakReference((object)editor);
        }
    }

    [Fact]
    public void Rejected_collection_replacement_keeps_notifying_for_the_original_collection()
    {
        var assembly = Build("""
            using System.Collections.ObjectModel;
            using TypedXaml.Wpf;
            public partial class Editor
            {
                [State] private ObservableCollection<string> rows = new();
                public int Count => Rows.Count;
                partial void OnRowsChanging(ObservableCollection<string> value) => throw new System.ArgumentException();
            }
            """);
        dynamic editor = Activator.CreateInstance(assembly.GetType("Editor")!)!;
        ObservableCollection<string> rows = editor.Rows;
        var changes = 0;
        ((INotifyPropertyChanged)editor).PropertyChanged += (_, e) => { if (e.PropertyName == "Count") changes++; };
        Assert.Throws<ArgumentException>(() => { editor.Rows = new ObservableCollection<string>(); });
        rows.Add("one");
        Assert.Equal(1, changes);
    }

    [Fact]
    public void Reentrant_collection_replacement_observes_only_the_final_value()
    {
        var assembly = Build("""
            using System.Collections.ObjectModel;
            using TypedXaml.Wpf;
            [Component] public partial class Editor : System.Windows.Controls.UserControl
            {
                [State] private ObservableCollection<string> rows = new();
                public ObservableCollection<string> Interim { get; } = new();
                public int Count => Rows.Count;
                partial void OnRowsChanging(ObservableCollection<string> value)
                {
                    if (value != Interim) Rows = Interim;
                }
            }
            """);
        OnSta(() =>
        {
            dynamic editor = Activator.CreateInstance(assembly.GetType("Editor")!)!;
            ObservableCollection<string> original = editor.Rows;
            var final = new ObservableCollection<string>();
            var replacement = new ObservableCollection<string>();
            final.CollectionChanged += (_, _) => editor.Rows = replacement;
            editor.Rows = final;
            var changes = 0;
            ((INotifyPropertyChanged)editor).PropertyChanged += (_, e) => { if (e.PropertyName == "Count") changes++; };
            original.Add("first");
            editor.Interim.Add("second");
            Assert.Equal(0, changes);
            GC.Collect();
            // The earlier listener replaces Rows with Interim and then replacement.
            // The old relay in the invocation list must not cause a third notification.
            final.Add("third");
            Assert.Equal(2, changes);
            replacement.Add("fourth");
            Assert.Equal(3, changes);
            GC.KeepAlive(editor);
        });
    }

    [Fact]
    public void Panel_component_preserves_an_explicit_context_binding_that_initially_returns_null()
    {
        var assembly = Build("""
            using TypedXaml.Wpf;
            [Component] public partial class Editor : System.Windows.Controls.Grid { }
            """, expected: "TX2508");
        OnSta(() =>
        {
            var editor = (Grid)Activator.CreateInstance(assembly.GetType("Editor")!)!;
            var source = new Border();
            editor.BeginInit();
            editor.SetBinding(FrameworkElement.DataContextProperty, new System.Windows.Data.Binding("Tag") { Source = source });
            editor.EndInit();
            Assert.Null(editor.DataContext);
            source.Tag = new object();
            Assert.Same(source.Tag, editor.DataContext);
        });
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

    [Fact]
    public void Reactive_generator_handles_hint_collisions_inheritance_and_command_edge_cases()
    {
        var assembly = Build("""
            using System;
            using System.ComponentModel;
            using System.Threading.Tasks;
            using System.Windows.Controls;
            using TypedXaml.Wpf;

            namespace Sample;

            public partial class Box<T> { [Observable] private T? _value; }
            public partial class Box_T_ { [Observable] private int _value; }

            public partial class ManualEventBase : INotifyPropertyChanged
            {
                public event PropertyChangedEventHandler? PropertyChanged;
                [Observable] private string _name = "";
                [State] private bool _canRun = true;
                public bool CanAct => _canRun;
                public bool CanCheck(string s) => !string.IsNullOrEmpty(s);
            }

            public partial class ManualEventDerived : ManualEventBase
            {
                [State] private bool _active;
                [Command(CanExecute = nameof(CanAct))] private void RunProp() { }
                [Command(CanExecute = nameof(CanRun))] private void RunState() { }
                [Command(CanExecute = nameof(CanCheck))] private void RunParam(string s) { }
            }

            public partial class GrandBase { [Observable] private string? _x; }
            public partial class MidPrivate : GrandBase { [Observable] private string? _y; private new void OnPropertyChanged(string? n) { } }
            public partial class LeafDerived : MidPrivate { [State] private bool _z; }

            public class SealedInitBase : UserControl
            {
                protected sealed override void OnInitialized(EventArgs e) => base.OnInitialized(e);
            }

            [Component]
            public partial class SealedInitDerived : SealedInitBase
            {
                [State] private int _count;
            }
            """, warningsAsErrors: true, expected: "TX2508");

        Assert.NotNull(assembly.GetType("Sample.Box`1"));
        Assert.NotNull(assembly.GetType("Sample.Box_T_"));
        dynamic derived = Activator.CreateInstance(assembly.GetType("Sample.ManualEventDerived", true)!)!;
        Assert.True(((System.Windows.Input.ICommand)derived.RunPropCommand).CanExecute(null));
        Assert.True(((System.Windows.Input.ICommand)derived.RunStateCommand).CanExecute(null));
        Assert.True(((System.Windows.Input.ICommand)derived.RunParamCommand).CanExecute("ok"));
        Assert.False(((System.Windows.Input.ICommand)derived.RunParamCommand).CanExecute(""));
        Assert.NotNull(assembly.GetType("Sample.LeafDerived"));
        Assert.NotNull(assembly.GetType("Sample.SealedInitDerived"));
    }

    [Fact]
    public void Reactive_generator_diagnoses_invalid_fields_and_guards_but_accepts_async_void()
    {
        var (_, result) = WpfComponentGeneratorTests.Compile("""
            using TypedXaml.Wpf;

            namespace Sample;

            public partial class BadVm
            {
                [State] private int _1;
                [Observable] private string? _propertyChanged;
                [Observable] private string? _onPropertyChanged;
                [Command] private async void CompatibleAsyncVoid() { await System.Threading.Tasks.Task.Yield(); }
                [Command(CanExecute = nameof(ValidString))] private void BadDynamic(dynamic value) { }
                private bool ValidString(string s) => s.Length > 0;
            }
            """);

        Assert.Equal(4, result.Diagnostics.Count(d => d.Id == "TX2507"));
    }

    private static Assembly Build(string source, bool warningsAsErrors = false, string? expected = null)
    {
        var (compilation, result) = WpfComponentGeneratorTests.Compile(source);
        Assert.Equal(expected is null ? [] : new[] { expected }, result.Diagnostics.Select(d => d.Id));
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
