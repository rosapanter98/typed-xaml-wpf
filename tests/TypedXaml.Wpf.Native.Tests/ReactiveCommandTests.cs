using System;
using System.Collections.Generic;
using System.ComponentModel;
using System.Threading;
using System.Threading.Tasks;
using System.Windows.Input;
using Xunit;

namespace TypedXaml.Wpf.Native.Tests;

public sealed partial class ReactiveComponentTests
{
    [Fact]
    public async Task Task_commands_report_running_cancel_and_recover_with_a_typed_payload()
    {
        var assembly = Build("""
            using System.Threading;
            using System.Threading.Tasks;
            using TypedXaml.Wpf;
            public sealed partial class Editor
            {
                public int Calls { get; private set; }
                [State] private bool enabled = true;
                private bool Allowed(int id) => Enabled && id > 0;
                [Command(Cancelable = true, CanExecute = nameof(Allowed))]
                private Task SaveAsync(int id, CancellationToken token)
                {
                    Calls++;
                    return Task.Delay(Timeout.Infinite, token);
                }
                public bool Busy => SaveCommand.IsRunning;
            }
            """, warningsAsErrors: true);
        dynamic editor = Activator.CreateInstance(assembly.GetType("Editor")!)!;
        ICommand save = editor.SaveCommand;
        ICommand cancel = editor.SaveCancelCommand;
        var changes = new List<string?>();
        ((INotifyPropertyChanged)save).PropertyChanged += (_, e) => changes.Add(e.PropertyName);
        var changesToCancel = 0;
        cancel.CanExecuteChanged += (_, _) => changesToCancel++;
        Assert.False(cancel.CanExecute(null));
        Assert.Null((Task?)editor.SaveCommand.ExecutionTask);
        Assert.False(save.CanExecute("1"));
        Assert.False(save.CanExecute(0));
        editor.Enabled = false;
        Assert.False(save.CanExecute(1));
        editor.Enabled = true;
        Assert.True(save.CanExecute(1));

        save.Execute(1);
        Task pending = editor.SaveCommand.ExecutionTask;
        Assert.True((bool)editor.Busy);
        Assert.True(cancel.CanExecute(null));
        Assert.False(save.CanExecute(2));
        save.Execute(2);
        Assert.Equal(1, (int)editor.Calls);
        Assert.Same(pending, (Task)editor.SaveCommand.ExecutionTask);
        Assert.Contains("IsRunning", changes);
        Assert.Contains("ExecutionTask", changes);
        changes.Clear();
        cancel.Execute(null);
        await Assert.ThrowsAnyAsync<OperationCanceledException>(() => pending.WaitAsync(TimeSpan.FromSeconds(5)));
        Assert.True(pending.IsCanceled);
        Assert.False((bool)editor.Busy);
        Assert.False(cancel.CanExecute(null));
        Assert.True(save.CanExecute(1));
        Assert.True(changesToCancel >= 2);
        Assert.Contains("IsRunning", changes);
    }

    [Fact]
    public async Task Concurrent_commands_remain_busy_until_the_last_active_operation_completes()
    {
        var assembly = Build("""
            using System.Threading;
            using System.Threading.Tasks;
            using TypedXaml.Wpf;
            public partial class Editor
            {
                public TaskCompletionSource<bool> First { get; } = new();
                public TaskCompletionSource<bool> Second { get; } = new();
                [Command(AllowConcurrentExecutions = true)]
                private Task LoadAsync(int page, CancellationToken token)
                    => (page == 1 ? First : Second).Task.WaitAsync(token);
            }
            """);
        dynamic editor = Activator.CreateInstance(assembly.GetType("Editor")!)!;
        dynamic load = editor.LoadCommand;
        Task first = load.ExecuteAsync(1);
        Task second = load.ExecuteAsync(2);
        Assert.Same(second, (Task)load.ExecutionTask);
        editor.Second.SetResult(true);
        await second.WaitAsync(TimeSpan.FromSeconds(5));
        Assert.True((bool)load.IsRunning);
        Assert.True((bool)load.CanBeCanceled);
        load.Cancel();
        await Assert.ThrowsAnyAsync<OperationCanceledException>(() => first.WaitAsync(TimeSpan.FromSeconds(5)));
        Assert.False((bool)load.IsRunning);
        Assert.False((bool)load.CanBeCanceled);
        Assert.Same(second, (Task)load.ExecutionTask);
    }

    [Fact]
    public async Task Opted_in_faults_are_observable_and_commands_can_be_retried()
    {
        var assembly = Build("""
            using System.Threading.Tasks;
            using TypedXaml.Wpf;
            public partial class Editor
            {
                public sealed class EditorAsyncCommand { }
                public TaskCompletionSource<bool> Source { get; } = new();
                [Command(FlowExceptionsToTaskScheduler = true)]
                private Task SaveAsync() => Source.Task;
                [Command(FlowExceptionsToTaskScheduler = true)]
                private Task FailAsync() => throw new System.InvalidOperationException("sync");
                [Command] private async void Legacy() { await Task.Yield(); }
            }
            """, warningsAsErrors: true);
        dynamic editor = Activator.CreateInstance(assembly.GetType("Editor")!)!;
        Assert.IsAssignableFrom<ICommand>((object)editor.LegacyCommand);
        ICommand save = editor.SaveCommand;
        save.Execute(null);
        Task pending = editor.SaveCommand.ExecutionTask;
        editor.Source.SetException(new InvalidOperationException("async"));
        var error = await Assert.ThrowsAsync<InvalidOperationException>(() => pending.WaitAsync(TimeSpan.FromSeconds(5)));
        Assert.Equal("async", error.Message);
        Assert.True(save.CanExecute(null));

        ICommand fail = editor.FailCommand;
        fail.Execute(null);
        Task failed = editor.FailCommand.ExecutionTask;
        var sync = await Assert.ThrowsAsync<InvalidOperationException>(() => failed);
        Assert.Equal("sync", sync.Message);
        Assert.True(fail.CanExecute(null));
    }

    [Theory]
    [InlineData("[Command(Cancelable=true)] Task Save() => Task.CompletedTask;")]
    [InlineData("[Command(Cancelable=true)] void Save(CancellationToken token) { }")]
    [InlineData("[Command(FlowExceptionsToTaskScheduler=true)] void Save() { }")]
    [InlineData("[Command] Task Save(CancellationToken token, int id) => Task.CompletedTask;")]
    [InlineData("[Command] Task Save(CancellationToken a, CancellationToken b) => Task.CompletedTask;")]
    [InlineData("[Command(Cancelable=true)] Task Save(CancellationToken token) => Task.CompletedTask; public int SaveCancelCommand => 1;")]
    public void Invalid_cancel_and_exception_policies_have_actionable_diagnostics(string members)
    {
        var (_, result) = WpfComponentGeneratorTests.Compile($$"""
            using System.Threading;
            using System.Threading.Tasks;
            using TypedXaml.Wpf;
            public partial class Editor { {{members}} }
            """);
        Assert.Contains(result.Diagnostics, d => d.Id == "TX2507" && d.GetMessage().Contains("Save"));
    }
}
