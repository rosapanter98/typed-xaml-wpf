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
    public async Task Cancellation_preserves_the_operation_token_and_raises_one_change_per_transition()
    {
        var assembly = Build("""
            using System.Threading;
            using System.Threading.Tasks;
            using TypedXaml.Wpf;
            public sealed partial class Editor
            {
                public CancellationToken Token { get; private set; }
                [Command(Cancelable = true)] private Task SendAsync(CancellationToken token)
                {
                    Token = token;
                    return Task.Delay(Timeout.Infinite, token);
                }
            }
            """, warningsAsErrors: true);
        dynamic editor = Activator.CreateInstance(assembly.GetType("Editor")!)!;
        dynamic send = editor.SendCommand;
        var changes = new List<bool>();
        ((INotifyPropertyChanged)send).PropertyChanged += (_, e) =>
        {
            if (e.PropertyName == "CanBeCanceled") changes.Add((bool)send.CanBeCanceled);
        };
        Task pending = send.ExecuteAsync();
        send.Cancel();
        send.Cancel();
        var error = await Assert.ThrowsAnyAsync<OperationCanceledException>(() => pending.WaitAsync(TimeSpan.FromSeconds(5)));
        Assert.Equal((CancellationToken)editor.Token, error.CancellationToken);
        Assert.Equal(new[] { true, false }, changes);
        Assert.False((bool)send.IsRunning);
    }

    [Fact]
    public async Task Throwing_cancellation_callback_does_not_strand_concurrent_operations()
    {
        var assembly = Build("""
            using System.Threading;
            using System.Threading.Tasks;
            using TypedXaml.Wpf;
            public sealed partial class Editor
            {
                [Command(AllowConcurrentExecutions = true)] private Task SendAsync(bool fail, CancellationToken token)
                {
                    if (fail) token.Register(() => throw new System.InvalidOperationException("callback"));
                    return Task.Delay(Timeout.Infinite, token);
                }
            }
            """, warningsAsErrors: true);
        dynamic editor = Activator.CreateInstance(assembly.GetType("Editor")!)!;
        dynamic send = editor.SendCommand;
        Task first = send.ExecuteAsync(true);
        Task second = send.ExecuteAsync(false);
        var failure = Assert.Throws<AggregateException>(() => { send.Cancel(); });
        Assert.Equal("callback", Assert.Single(failure.Flatten().InnerExceptions).Message);
        await Assert.ThrowsAnyAsync<OperationCanceledException>(() => first.WaitAsync(TimeSpan.FromSeconds(3)));
        await Assert.ThrowsAnyAsync<OperationCanceledException>(() => second.WaitAsync(TimeSpan.FromSeconds(3)));
        Assert.False((bool)send.IsRunning);
        Assert.False((bool)send.CanBeCanceled);
    }

    [Fact]
    public async Task A_reentrant_concurrent_start_keeps_the_latest_execution()
    {
        var assembly = Build("""
            using System.Threading.Tasks;
            using TypedXaml.Wpf;
            public sealed partial class Editor
            {
                public TaskCompletionSource Outer { get; } = new();
                public TaskCompletionSource Inner { get; } = new();
                public Task? Nested { get; private set; }
                [Command(AllowConcurrentExecutions = true)]
                private Task SendAsync(bool nest)
                {
                    if (!nest) return Inner.Task;
                    Nested = SendCommand.ExecuteAsync(false);
                    return Outer.Task;
                }
            }
            """, warningsAsErrors: true);
        dynamic editor = Activator.CreateInstance(assembly.GetType("Editor")!)!;
        Task first = editor.SendCommand.ExecuteAsync(true);
        Task latest = editor.Nested;
        editor.Outer.SetResult();
        await first.WaitAsync(TimeSpan.FromSeconds(3));
        Assert.Same(latest, (Task)editor.SendCommand.ExecutionTask);
        Assert.True((bool)editor.SendCommand.IsRunning);
        editor.Inner.SetResult();
        await latest.WaitAsync(TimeSpan.FromSeconds(3));
        Assert.False((bool)editor.SendCommand.IsRunning);
    }

    [Fact]
    public async Task Missing_task_faults_the_command_without_permanently_disabling_retry()
    {
        var assembly = Build("""
            using System.Threading.Tasks;
            using TypedXaml.Wpf;
            public sealed partial class Editor
            {
                private int attempts;
                [Command] private Task SendAsync() => ++attempts == 1 ? null! : Task.CompletedTask;
            }
            """, warningsAsErrors: true);
        dynamic editor = Activator.CreateInstance(assembly.GetType("Editor")!)!;
        Task first = editor.SendCommand.ExecuteAsync();
        await Assert.ThrowsAsync<InvalidOperationException>(() => first);
        Assert.False((bool)editor.SendCommand.IsRunning);
        Task retry = editor.SendCommand.ExecuteAsync();
        Assert.True(retry.IsCompletedSuccessfully);
    }

    [Fact]
    public async Task Suspended_commands_forward_all_faults_and_restore_availability()
    {
        var assembly = Build("""
            using System.Threading.Tasks;
            using TypedXaml.Wpf;
            public sealed partial class Editor
            {
                public TaskCompletionSource Gate { get; } = new();
                [Command] private Task SaveAsync() => Gate.Task;
            }
            """, warningsAsErrors: true);
        dynamic editor = Activator.CreateInstance(assembly.GetType("Editor")!)!;
        Task task = editor.SaveCommand.ExecuteAsync();
        var faults = new Exception[] { new InvalidOperationException(), new ArgumentException() };
        ((TaskCompletionSource)editor.Gate).SetException(faults);
        await Assert.ThrowsAsync<InvalidOperationException>(() => task.WaitAsync(TimeSpan.FromSeconds(3)));
        Assert.Equal(faults, task.Exception!.InnerExceptions);
        Assert.True((bool)editor.SaveCommand.CanExecute(null));
    }

    [Fact]
    public void A_replaced_collection_cannot_invalidate_the_new_model_mid_notification()
    {
        var assembly = Build("""
            using System.Collections.ObjectModel;
            using TypedXaml.Wpf;
            public sealed partial class Editor
            {
                [State] private ObservableCollection<int> rows = new();
                public int Count => Rows.Count;
                [Command(CanExecute = nameof(HasRows))] private void Save() { }
                private bool HasRows => Count > 0;
            }
            """, warningsAsErrors: true);
        dynamic editor = Activator.CreateInstance(assembly.GetType("Editor")!)!;
        var old = new System.Collections.ObjectModel.ObservableCollection<int>();
        var current = new System.Collections.ObjectModel.ObservableCollection<int>();
        old.CollectionChanged += (_, _) => editor.Rows = current;
        editor.Rows = old;
        int changes = 0, guards = 0;
        ((INotifyPropertyChanged)editor).PropertyChanged += (_, e) => { if (e.PropertyName == "Count") changes++; };
        ICommand save = editor.SaveCommand;
        save.CanExecuteChanged += (_, _) => guards++;
        old.Add(1);
        current.Add(2);
        Assert.Equal((2, 2), (changes, guards));
        Assert.True(save.CanExecute(null));
    }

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

    [Fact]
    public void Task_command_forwards_an_ICommand_interface_and_owns_its_trailing_token()
    {
        var assembly = Build("""
            using System.Threading;
            using System.Threading.Tasks;
            using System.Windows.Input;
            using TypedXaml.Wpf;
            public interface ISave { ICommand SaveCommand { get; } }
            public sealed partial class Editor : ISave
            {
                ICommand ISave.SaveCommand => SaveCommand;
                public CancellationToken Received { get; private set; }
                [Command] private Task SaveAsync(CancellationToken token)
                {
                    Received = token;
                    return Task.CompletedTask;
                }
            }
            """, warningsAsErrors: true);
        dynamic editor = Activator.CreateInstance(assembly.GetType("Editor")!)!;
        var contract = assembly.GetType("ISave")!.GetProperty("SaveCommand")!;
        var command = Assert.IsAssignableFrom<ICommand>(contract.GetValue((object)editor));
        Assert.Same((object)editor.SaveCommand, command);
        command.Execute(new CancellationToken(canceled: true));
        CancellationToken token = editor.Received;
        Assert.True(token.CanBeCanceled);
        Assert.False(token.IsCancellationRequested);
    }

    [Theory]
    [InlineData("[Command(Cancelable=true)] Task Save() => Task.CompletedTask;")]
    [InlineData("[Command(CanExecute=nameof(Allowed))] Task Save(CancellationToken token) => Task.CompletedTask; bool Allowed(CancellationToken token) => true;")]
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
