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
using Xunit;

namespace TypedXaml.Wpf.Native.Tests;

public sealed partial class ReactiveComponentTests
{
    [Theory]
    [InlineData("Pattern", "Model", "One,Two,Two2", """
        public partial class Person { [State] private string name = ""; }
        public partial class Model
        {
            [State] private Person person = new(); [State] private int one;
            public bool Two => Person is { Name: "x" };
            public bool Two2 => Person is { Name.Length: 1 } or null;
            public void Act() { One = 1; _ = Two; Person.Name = "x"; }
        }
        """)]
    [InlineData("Partial bodies", "Model", "One,Two", """
        public partial class Model { [State] private int one; public partial string Two { get; } public void Act() => One = 1; }
        public partial class Model { public partial string Two => One + ""; }
        """)]
    [InlineData("Generic helper and overloads at two levels", "Model", "One,Two", """
        public partial class Base { [State] private int one; protected bool Ok() => One > 0; }
        public partial class Model : Base { [State] private int three; private bool Ok(int limit) => limit > 0; private T Pick<T>(T value) => Ok() ? value : value; public int Two => Pick<int>(1); public void Act() => One = 1; }
        """)]
    [InlineData("Override that reads its base", "Model", "One,Hint,Two", """
        public partial class Base { [State] private int one; public virtual string Hint => One + ""; }
        public partial class Model : Base { [State] private int three; public override string Hint => base.Hint + "!"; public string Two => Hint; public void Act() => One = 1; }
        """)]
    [InlineData("Base property that reads an override", "Model", "One,Hint,Two", """
        public partial class Base { [State] private int zero; public virtual string Hint => ""; public string Two => Zero + Hint; }
        public partial class Model : Base { [State] private int one; public override string Hint => One + ""; public void Act() => One = 1; }
        """)]
    [InlineData("Plain class between two generated ones", "Model", "One,Two", """
        public partial class Base { [State] private int zero; }
        public partial class Middle : Base { private int one; public int One { get => one; set { one = value; OnPropertyChanged(nameof(One)); } } }
        public partial class Model : Middle { [State] private int three; public int Two => One + Three; public void Act() => One = 1; }
        """)]
    [InlineData("Base that raises the event arguments itself", "Model", "One,Two", """
        public class Base : System.ComponentModel.INotifyPropertyChanged
        {
            private int one;
            public int One { get => one; set { one = value; OnPropertyChanged(new System.ComponentModel.PropertyChangedEventArgs("One")); } }
            public event System.ComponentModel.PropertyChangedEventHandler? PropertyChanged;
            protected virtual void OnPropertyChanged(string? name) => OnPropertyChanged(new System.ComponentModel.PropertyChangedEventArgs(name));
            protected virtual void OnPropertyChanged(System.ComponentModel.PropertyChangedEventArgs e) => PropertyChanged?.Invoke(this, e);
        }
        public partial class Model : Base { [State] private int three; public int Two => One + Three; public void Act() => One = 1; }
        """)]
    public void Every_read_of_state_notifies(string scenario, string type, string expected, string source)
    {
        dynamic model = Activator.CreateInstance(Build("using TypedXaml.Wpf;\n" + source).GetType(type)!)!;
        var changed = new List<string?>();
        ((INotifyPropertyChanged)model).PropertyChanged += (_, e) => changed.Add(e.PropertyName);
        model.Act();
        Assert.True(expected == string.Join(",", changed), scenario + ": " + string.Join(",", changed));
    }

    [Fact]
    public void A_class_can_raise_its_generated_event_itself()
    {
        dynamic model = Activator.CreateInstance(Build("""
            using TypedXaml.Wpf;
            public partial class Model
            {
                [State] private System.Collections.ObjectModel.ObservableCollection<string> rows = new();
                public int Total => rows.Count;
                public void RefreshAll() => PropertyChanged?.Invoke(this, new System.ComponentModel.PropertyChangedEventArgs(""));
            }
            """, expected: "TX2509").GetType("Model")!)!;
        var changed = new List<string?>();
        ((INotifyPropertyChanged)model).PropertyChanged += (_, e) => changed.Add(e.PropertyName);
        model.RefreshAll();
        Assert.Equal(new[] { "" }, changed);
    }

    [Fact]
    public void Threads_that_read_a_command_first_get_the_same_command()
    {
        var type = Build("""
            using System.Threading; using System.Threading.Tasks; using TypedXaml.Wpf;
            public partial class Model
            {
                [Command] private void Go() { }
                [Command(Cancelable = true)] private Task WorkAsync(CancellationToken token) => Task.CompletedTask;
            }
            """).GetType("Model")!;
        var readers = new[] { "GoCommand", "WorkCommand", "WorkCancelCommand" }
            .Select(name => type.GetProperty(name)).OfType<PropertyInfo>().ToArray();
        Assert.True(readers.Length >= 2);
        const int threads = 8, rounds = 500;
        var models = Enumerable.Range(0, rounds).Select(_ => Activator.CreateInstance(type)!).ToArray();
        var seen = new object?[readers.Length, rounds, threads];
        using var start = new Barrier(threads);
        var workers = Enumerable.Range(0, threads).Select(thread => new Thread(() =>
        {
            for (var round = 0; round < rounds; round++)
            {
                start.SignalAndWait();
                for (var i = 0; i < readers.Length; i++) seen[i, round, thread] = readers[i].GetValue(models[round]);
            }
        }) { IsBackground = true }).ToArray();
        foreach (var worker in workers) worker.Start();
        foreach (var worker in workers) Assert.True(worker.Join(TimeSpan.FromSeconds(60)));
        for (var i = 0; i < readers.Length; i++)
            for (var round = 0; round < rounds; round++)
                for (var thread = 1; thread < threads; thread++)
                    Assert.Same(seen[i, round, 0], seen[i, round, thread]);
    }

    [Fact]
    public void A_command_serves_buttons_on_two_ui_threads()
    {
        dynamic model = Activator.CreateInstance(Build("""
            using TypedXaml.Wpf;
            public partial class Model { [State] private bool ready; [Command(CanExecute = nameof(Ready))] private void Go() { } }
            """).GetType("Model")!)!;
        using var listening = new CountdownEvent(2);
        using var enabled = new CountdownEvent(2);
        var failures = new System.Collections.Concurrent.ConcurrentQueue<Exception>();
        var threads = Enumerable.Range(0, 2).Select(_ => new Thread(() =>
        {
            // Create the button before the dispatcher runs, as Main can do.
            var dispatcher = Dispatcher.CurrentDispatcher;
            dispatcher.UnhandledException += (_, e) => { failures.Enqueue(e.Exception); e.Handled = true; };
            var button = new Button { Command = (ICommand)model.GoCommand };
            button.IsEnabledChanged += (_, _) => { enabled.Signal(); dispatcher.BeginInvokeShutdown(DispatcherPriority.Background); };
            listening.Signal();
            Dispatcher.Run();
            GC.KeepAlive(button);
        }) { IsBackground = true }).ToArray();
        foreach (var thread in threads) { thread.SetApartmentState(ApartmentState.STA); thread.Start(); }
        Assert.True(listening.Wait(TimeSpan.FromSeconds(20), TestContext.Current.CancellationToken));
        model.Ready = true;
        Assert.True(enabled.Wait(TimeSpan.FromSeconds(20), TestContext.Current.CancellationToken), string.Join("\n", failures));
        Assert.Empty(failures);
    }

    [Fact]
    public void Cancelling_work_that_reports_a_fault_is_silent()
    {
        var type = Build("""
            using System.Threading; using System.Threading.Tasks; using TypedXaml.Wpf;
            public partial class Model
            {
                public readonly ManualResetEventSlim Started = new();
                [Command(Cancelable = true)] private Task WorkAsync(CancellationToken token) => Task.Factory.StartNew(() =>
                {
                    Started.Set();
                    token.WaitHandle.WaitOne();
                    token.ThrowIfCancellationRequested();
                });
            }
            """).GetType("Model")!;
        OnSta(() =>
        {
            SynchronizationContext.SetSynchronizationContext(new DispatcherSynchronizationContext());
            var failures = new List<Exception>();
            Dispatcher.CurrentDispatcher.UnhandledException += (_, e) => { failures.Add(e.Exception); e.Handled = true; };
            dynamic model = Activator.CreateInstance(type)!;
            ((ICommand)model.WorkCommand).Execute(null);
            Assert.True(((ManualResetEventSlim)model.Started).Wait(TimeSpan.FromSeconds(10)));
            model.WorkCommand.Cancel();
            var task = (Task)model.WorkCommand.ExecutionTask;
            for (var i = 0; i < 200 && !task.IsCompleted; i++)
            {
                Dispatcher.CurrentDispatcher.Invoke(() => { }, DispatcherPriority.ApplicationIdle);
                Thread.Sleep(10);
            }
            Dispatcher.CurrentDispatcher.Invoke(() => { }, DispatcherPriority.ApplicationIdle);
            Assert.True(task.IsFaulted);
            Assert.Empty(failures);
        });
    }

    [Fact]
    public void A_tuple_parameter_accepts_empty_items_and_only_its_own_type()
    {
        dynamic model = Activator.CreateInstance(Build("""
            using TypedXaml.Wpf;
            public partial class Model { public string Last = ""; [Command] private void Go((int Id, string? Name) row) => Last = row.Id + row.Name; }
            """).GetType("Model")!)!;
        ICommand go = model.GoCommand;
        Assert.False(go.CanExecute(Tuple.Create(1, "a")));
        go.Execute((2, (string?)null));
        Assert.Equal("2", model.Last);
    }
}
