using System;
using System.Collections.Generic;
using System.ComponentModel;
using System.Linq;
using System.Reflection;
using System.Threading;
using System.Threading.Tasks;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Threading;
using Microsoft.CodeAnalysis;
using Xunit;

namespace TypedXaml.Wpf.Native.Tests;

public sealed partial class ReactiveComponentTests
{
    [Theory]
    [InlineData("public partial class Base { [State] private bool ready; public string Hint => Ready ? \"go\" : \"wait\"; }")]
    [InlineData("""
        public class Base : System.ComponentModel.INotifyPropertyChanged
        {
            private bool ready;
            public bool Ready { get => ready; set { ready = value; OnPropertyChanged(); } }
            public string Hint => Ready ? "go" : "wait";
            public event System.ComponentModel.PropertyChangedEventHandler? PropertyChanged;
            protected virtual void OnPropertyChanged([System.Runtime.CompilerServices.CallerMemberName] string name = "") => PropertyChanged?.Invoke(this, new(name));
        }
        """)]
    [InlineData("""
        public class Base : System.ComponentModel.INotifyPropertyChanged
        {
            private bool ready;
            public bool Ready { get => ready; set { ready = value; OnPropertyChanged(nameof(Ready)); } }
            public string Hint => Ready ? "go" : "wait";
            public event System.ComponentModel.PropertyChangedEventHandler? PropertyChanged;
            protected void OnPropertyChanged(string? name) => OnPropertyChanged(new System.ComponentModel.PropertyChangedEventArgs(name));
            protected virtual void OnPropertyChanged(System.ComponentModel.PropertyChangedEventArgs e) => PropertyChanged?.Invoke(this, e);
        }
        """)]
    public void Derived_guards_and_computed_properties_follow_inherited_state(string baseClass)
    {
        var assembly = Build("using TypedXaml.Wpf;\n" + baseClass + """

            public sealed partial class Derived : Base
            {
                [State] private int count;
                public string Title => (Ready ? "ready " : "busy ") + Count;
                [DependsOn("Ready")] public string Declared => Helper();
                private string Helper() => "x";
                private bool CanGo() => IsReady();
                private bool IsReady() => Ready;
                [Command(CanExecute = nameof(CanGo))] private void Go() { }
                [Command(CanExecute = nameof(Ready))] private void Direct() { }
            }
            """, warningsAsErrors: true);
        dynamic model = Activator.CreateInstance(assembly.GetType("Derived")!)!;
        var changed = new List<string?>();
        ((INotifyPropertyChanged)model).PropertyChanged += (_, e) => changed.Add(e.PropertyName);
        ICommand go = model.GoCommand, direct = model.DirectCommand;
        int goChanges = 0, directChanges = 0;
        go.CanExecuteChanged += (_, _) => goChanges++;
        direct.CanExecuteChanged += (_, _) => directChanges++;
        model.Ready = true;
        Assert.Contains("Title", changed);
        Assert.Contains("Declared", changed);
        Assert.Equal(1, goChanges);
        Assert.Equal(1, directChanges);
        Assert.True(go.CanExecute(null));
        changed.Clear();
        model.Count = 2;
        Assert.Equal(new[] { "Count", "Title" }, changed);
    }

    [Fact]
    public void Reading_a_backing_field_still_tracks_its_collection_and_nested_object()
    {
        var assembly = Build("""
            using System.Collections.ObjectModel;
            using TypedXaml.Wpf;
            public sealed partial class Person { [State] private string name = "Ada"; }
            public sealed partial class Model
            {
                [State] private ObservableCollection<string> rows = new();
                [State] private Person person = new();
                public Person Current => person;
                public ObservableCollection<string> Source => rows;
                public int Total => rows.Count;
                public string Label => person.Name;
                [Command(CanExecute = nameof(HasRows))] private void Clear() { }
                private bool HasRows() => rows.Count != 0;
            }
            """, warningsAsErrors: true);
        dynamic model = Activator.CreateInstance(assembly.GetType("Model")!)!;
        var changed = new List<string?>();
        ((INotifyPropertyChanged)model).PropertyChanged += (_, e) => changed.Add(e.PropertyName);
        model.Source.Add("one");
        Assert.Contains("Total", changed);
        model.Current.Name = "Grace";
        Assert.Contains("Label", changed);

        dynamic other = Activator.CreateInstance(assembly.GetType("Model")!)!;
        ICommand clear = other.ClearCommand;
        int raised = 0;
        clear.CanExecuteChanged += (_, _) => raised++;
        other.Source.Add("one");
        Assert.Equal(1, raised);
    }

    [Fact]
    public void Settable_computed_properties_and_manual_refresh_update_their_dependents()
    {
        var assembly = Build("""
            using TypedXaml.Wpf;
            public sealed partial class Model
            {
                [State] private string text = "";
                public string Upper { get => Text.ToUpperInvariant(); set => Text = value; }
                public bool Allowed;
                [DependsOn(nameof(Text))] private bool CanSave() => Allowed;
                [Command(CanExecute = nameof(CanSave))] private void Save() { }
                public void Allow() { Allowed = true; RefreshSaveCommand(); }
            }
            """, warningsAsErrors: true);
        dynamic model = Activator.CreateInstance(assembly.GetType("Model")!)!;
        var changed = new List<string?>();
        ((INotifyPropertyChanged)model).PropertyChanged += (_, e) => changed.Add(e.PropertyName);
        model.Upper = "a";
        Assert.Equal(new[] { "Text", "Upper" }, changed);
        ICommand save = model.SaveCommand;
        int raised = 0;
        save.CanExecuteChanged += (_, _) => raised++;
        model.Allow();
        Assert.Equal(1, raised);
        Assert.True(save.CanExecute(null));
    }

    [Theory]
    [InlineData("TX2507", "A base class", "public partial class A { [State, System.ComponentModel.DataAnnotations.Required] private string? one; } public partial class B : A { [State, System.ComponentModel.DataAnnotations.Required] private string? two; }")]
    [InlineData("TX2507", "cannot be static", "public partial class A { [State] private static int one; }")]
    [InlineData("TX2507", "Record", "public partial record A { [State] private int one; }")]
    [InlineData("TX2507", "less accessible", "internal class Hidden { } public partial class A { [State] private System.Collections.Generic.List<Hidden>? one; }")]
    [InlineData("TX2508", "has no effect", "public partial class A { [State] private int one; [DependsOn(\"One\")] public int Two { get; set; } }")]
    [InlineData("TX2508", "has no effect", "public partial class A { [State] private int one; [DependsOn(\"One\")] private void Two() { } }")]
    [InlineData("TX2508", "sets the data context only", "[Component] public partial class A : System.Windows.Controls.Button { }")]
    [InlineData("TX2508", "owns OnInitialized", "[Component] public partial class A : System.Windows.Controls.UserControl { protected override void OnInitialized(System.EventArgs e) => base.OnInitialized(e); }")]
    [InlineData("TX2507", "less accessible", "internal partial class A { private enum Kind { X } [State] private Kind one; }")]
    [InlineData("TX2507", "collides", "public partial class A<Two> { [State] private int two; }")]
    [InlineData("TX2507", "not a class", "public partial struct A { [State] private int one; }")]
    [InlineData("TX2508", "hides an inherited member", "public partial class A : System.Windows.Window { [State] private string title = \"\"; }")]
    [InlineData("TX2508", "hides an inherited member", "public partial class A { [Command] private void Save() { } } public partial class B : A { [Command] private void Save() { } }")]
    [InlineData("TX2509", "Rows.Count but cannot follow", "public partial class A { [State] private System.Collections.ObjectModel.ObservableCollection<int> rows = new(); } public partial class B : A { [State] private int one; public int Total => Rows.Count + One; }")]
    [InlineData("TX2509", "LoadCommand.IsRunning but cannot follow", "public partial class A { [State] private int one; [Command] private System.Threading.Tasks.Task LoadAsync() => System.Threading.Tasks.Task.CompletedTask; public bool Busy => One > 0 || LoadCommand.IsRunning; }")]
    [InlineData("TX2509", "cannot follow Ready", "public partial class A { [State] private bool ready; } public partial class B : A { protected sealed override void OnPropertyChanged(string? name) => base.OnPropertyChanged(name); } public partial class C : B { [State] private int one; public string Two => Ready + \"\" + One; }")]
    [InlineData("TX2509", "reads dirty", "public partial class A { [State] private int one; private bool dirty; public bool Two => One > 0 && dirty; public void Set() => dirty = true; }")]
    [InlineData("TX2509", "reads Dirty", "public partial class A { public bool Dirty { get; set; } private bool CanGo() => Dirty; [Command(CanExecute = nameof(CanGo))] private void Go() { } }")]
    public void Declarations_that_cannot_work_are_reported(string id, string message, string source)
    {
        var (_, result) = WpfComponentGeneratorTests.Compile("using TypedXaml.Wpf;\n" + source);
        var diagnostic = Assert.Single(result.Diagnostics);
        Assert.Equal(id, diagnostic.Id);
        Assert.Contains(message, diagnostic.GetMessage(), StringComparison.Ordinal);
    }

    [Theory]
    [InlineData("[Component] public partial class A : System.Windows.Controls.UserControl { public A() { DataContext = this; } protected override void OnInitialized(System.EventArgs e) => base.OnInitialized(e); }")]
    [InlineData("public partial class A { [State] private int one; private object? cache; public object Two => cache ??= One; }")]
    [InlineData("public partial class A { [State] private int one; private readonly int step = 2; public int Limit { get; init; } public int Two => One * step + Limit; }")]
    [InlineData("public partial class A { [State] private int one; private int plain; public int Two => plain; public void Set() => plain = 1; }")]
    [InlineData("public partial class A { [State] private int one; private int dirty; public int Two => System.Linq.Enumerable.Sum(new[] { One }, dirty => dirty) + nameof(dirty).Length; public void Set() => dirty = 1; }")]
    [InlineData("public partial class A { [State] private string[] tags = []; public int Count => Tags.Length; private bool Can() => Tags.Length > 0; [Command(CanExecute = nameof(Can))] private void Go() { } }")]
    [InlineData("public partial class A { [State] private System.Collections.ObjectModel.ObservableCollection<int> url = new(); [State] private int uRL; public int Two => Url.Count + URL; }")]
    [InlineData("namespace My.@event { public partial class @do : System.Windows.Controls.Control { [DependencyProperty] public partial string? A { get; set; } } public partial class @new { [State] private int one; } }")]
    [InlineData("public partial class Item { [State] private int one; } public partial class ITEM { [State] private int one; }")]
    [InlineData("public partial class A { [State] private bool one; [DependsOn(\"One\")] protected bool Core() => true; } public partial class B : A { [Command(CanExecute = nameof(Core))] private void Go() { } }")]
    [InlineData("public class A : System.ComponentModel.INotifyPropertyChanged { public event System.ComponentModel.PropertyChangedEventHandler? PropertyChanged; public string One { get; private set; } = \"\"; protected internal virtual void OnPropertyChanged(string? name) => PropertyChanged?.Invoke(this, new(name)); } public partial class B : A { [State] private int two; public int Three => Two; }")]
    public void Working_declarations_are_not_reported(string source)
    {
        var (compilation, result) = WpfComponentGeneratorTests.Compile("using TypedXaml.Wpf;\n" + source);
        Assert.Empty(result.Diagnostics);
        Assert.All(result.Results, generator => Assert.Null(generator.Exception));
        Assert.DoesNotContain(compilation.GetDiagnostics(TestContext.Current.CancellationToken), d => d.Severity == DiagnosticSeverity.Error);
    }

    [Fact]
    public void A_component_control_keeps_the_context_of_its_parent()
    {
        var (compilation, _) = WpfComponentGeneratorTests.Compile("""
            using TypedXaml.Wpf;
            [Component] public partial class Chip : System.Windows.Controls.Button { }
            """);
        using var image = new System.IO.MemoryStream();
        Assert.True(compilation.Emit(image, cancellationToken: TestContext.Current.CancellationToken).Success);
        var type = Assembly.Load(image.ToArray()).GetType("Chip")!;
        OnSta(() =>
        {
            var chip = (Button)Activator.CreateInstance(type)!;
            chip.BeginInit();
            chip.EndInit();
            var parent = new Grid { DataContext = "parent" };
            parent.Children.Add(chip);
            Assert.Equal("parent", chip.DataContext);
        });
    }

    [Fact]
    public void Guard_changes_from_a_worker_reach_the_thread_that_uses_the_command()
    {
        var assembly = Build("""
            using System.Threading.Tasks;
            using TypedXaml.Wpf;
            public sealed partial class Model
            {
                [State] private bool ready;
                [Command(CanExecute = nameof(Ready))] private void Go() { }
                [Command(CanExecute = nameof(Ready))] private Task LoadAsync() => Task.CompletedTask;
            }
            """, warningsAsErrors: true);
        OnSta(() =>
        {
            SynchronizationContext.SetSynchronizationContext(new DispatcherSynchronizationContext());
            dynamic model = Activator.CreateInstance(assembly.GetType("Model")!)!;
            var button = new Button { Command = model.GoCommand };
            var load = new Button { Command = model.LoadCommand };
            Assert.False(button.IsEnabled);
            Task.Run(() => model.Ready = true, TestContext.Current.CancellationToken).GetAwaiter().GetResult();
            Dispatcher.CurrentDispatcher.Invoke(() => { }, DispatcherPriority.ApplicationIdle);
            Assert.True(button.IsEnabled);
            Assert.True(load.IsEnabled);
        });
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void Only_the_commands_own_cancellation_is_silent(bool own)
    {
        var assembly = Build("""
            using System.Threading;
            using System.Threading.Tasks;
            using TypedXaml.Wpf;
            public sealed partial class Model
            {
                [Command]
                private async Task LoadAsync(CancellationToken token)
                {
                    using var timeout = new CancellationTokenSource(20);
                    using var linked = CancellationTokenSource.CreateLinkedTokenSource(token, timeout.Token);
                    await Task.Delay(Timeout.Infinite, linked.Token);
                }
            }
            """, warningsAsErrors: true);
        OnSta(() =>
        {
            SynchronizationContext.SetSynchronizationContext(new DispatcherSynchronizationContext());
            var errors = new List<Exception>();
            Dispatcher.CurrentDispatcher.UnhandledException += (_, e) => { errors.Add(e.Exception); e.Handled = true; };
            dynamic model = Activator.CreateInstance(assembly.GetType("Model")!)!;
            model.LoadCommand.Execute(null);
            if (own) model.LoadCommand.Cancel();
            var frame = new DispatcherFrame();
            var timer = new DispatcherTimer(TimeSpan.FromMilliseconds(400), DispatcherPriority.Normal, (_, _) => frame.Continue = false, Dispatcher.CurrentDispatcher);
            Dispatcher.PushFrame(frame);
            timer.Stop();
            Assert.Equal(own ? 0 : 1, errors.Count);
            Assert.All(errors, error => Assert.IsAssignableFrom<OperationCanceledException>(error));
        });
    }
}
