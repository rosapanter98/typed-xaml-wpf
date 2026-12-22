using System;
using System.Collections.Generic;
using System.Linq;
using System.Text;
using Microsoft.CodeAnalysis;

namespace TypedXaml.Wpf.Components;

public sealed partial class WpfComponentGenerator
{
    private sealed class CommandInfo(
        IMethodSymbol method, string propertyName, bool isAsync, string? canExecuteName, IMethodSymbol? guard,
        bool allowConcurrent, bool injectToken, string? cancelName, bool flowExceptions)
    {
        public IMethodSymbol Method { get; } = method;
        public string PropertyName { get; } = propertyName;
        public bool IsAsync { get; } = isAsync;
        public string? CanExecuteName { get; } = canExecuteName;
        public IMethodSymbol? Guard { get; } = guard;
        public bool AllowConcurrent { get; } = allowConcurrent;
        public bool InjectToken { get; } = injectToken;
        public string? CancelName { get; } = cancelName;
        public bool FlowExceptions { get; } = flowExceptions;
    }

    private static void EmitCommands(StringBuilder sb, INamedTypeSymbol owner, HashSet<string> generated, List<CommandInfo> commands)
    {
        if (commands.Count == 0) return;
        // Keep the public return type local to the owner so two referenced assemblies
        // can both generate commands without exporting conflicting global types.
        var asyncType = owner.Name + "AsyncCommand";
        while (generated.Contains(asyncType) || HasMemberInHierarchy(owner, asyncType) ||
            owner.TypeParameters.Any(p => p.Name == asyncType))
            asyncType += "_";
        var hasAsync = commands.Any(cmd => cmd.IsAsync);
        if (hasAsync) generated.Add(asyncType);
        foreach (var cmd in commands)
        {
            var fieldName = "__cmd_" + cmd.PropertyName;
            var typeName = cmd.IsAsync ? asyncType : "__TxCommand";
            sb.Append("    private ").Append(typeName).Append("? ").Append(fieldName).AppendLine(";");
            sb.Append("    public ").Append(cmd.IsAsync ? asyncType : "global::System.Windows.Input.ICommand")
                .Append(" @").Append(cmd.PropertyName).Append(" => ").Append(fieldName).Append(" ??= new ").Append(typeName).Append('(');
            // Validate the payload before calling either the command or its guard.
            var argument = "";
            string? condition = null;
            if (cmd.Method.Parameters.Length > (cmd.InjectToken ? 1 : 0))
            {
                var type = cmd.Method.Parameters[0].Type;
                var pattern = type.TypeKind == TypeKind.Dynamic ? "object" : TypeName(UnderlyingType(type));
                argument = $"({type.ToDisplayString(Signature)})__p!";
                condition = type switch
                {
                    ITypeParameterSymbol { IsValueType: false, NullableAnnotation: not NullableAnnotation.NotAnnotated } =>
                        $"(__p is {pattern} || (__p is null && default({pattern}) is null))",
                    _ when type.IsReferenceType && type.NullableAnnotation != NullableAnnotation.NotAnnotated ||
                        type.OriginalDefinition.SpecialType == SpecialType.System_Nullable_T =>
                        $"(__p is null || __p is {pattern})",
                    _ => $"__p is {pattern}"
                };
            }
            sb.Append(cmd.IsAsync ? "(__p, __token) => this.@" : "__p => this.@").Append(cmd.Method.Name).Append('(').Append(argument);
            if (cmd.InjectToken) sb.Append(argument.Length == 0 ? "__token" : ", __token");
            sb.Append(')');
            if (!string.IsNullOrEmpty(cmd.CanExecuteName))
            {
                var check = "this.@" + cmd.CanExecuteName;
                if (cmd.Guard is not null)
                    check += "(" + (cmd.Guard.Parameters.Length == 1 ? argument : "") + ")";
                condition = condition is null ? check : condition + " && " + check;
            }
            sb.Append(condition is null ? ", null" : ", __p => " + condition);
            if (cmd.IsAsync)
                sb.Append(cmd.AllowConcurrent ? ", true" : ", false").Append(cmd.InjectToken ? ", true" : ", false")
                    .Append(cmd.FlowExceptions ? ", true" : ", false");
            sb.AppendLine(");");
            if (cmd.CancelName is not null)
                sb.Append("    public global::System.Windows.Input.ICommand @").Append(cmd.CancelName)
                    .Append(" => @").Append(cmd.PropertyName).AppendLine(".CancelCommand;");
        }

        sb.AppendLine("""
    private sealed class __TxCommand : global::System.Windows.Input.ICommand
    {
        private readonly global::System.Action<object?> _execute;
        private readonly global::System.Func<object?, bool>? _canExecute;

        public __TxCommand(global::System.Action<object?> execute, global::System.Func<object?, bool>? canExecute)
        {
            _execute = execute;
            _canExecute = canExecute;
        }

        public event global::System.EventHandler? CanExecuteChanged;
        public void RaiseCanExecuteChanged() => CanExecuteChanged?.Invoke(this, global::System.EventArgs.Empty);
        public bool CanExecute(object? parameter) => _canExecute is null || _canExecute(parameter);
        public void Execute(object? parameter)
        {
            if (CanExecute(parameter)) _execute(parameter);
        }
    }
""");
        if (hasAsync) sb.AppendLine(AsyncCommandSource.Replace("__CommandType", asyncType));
    }

    private const string AsyncCommandSource = """
    public sealed class __CommandType : global::System.Windows.Input.ICommand, global::System.ComponentModel.INotifyPropertyChanged
    {
        private static readonly global::System.ComponentModel.PropertyChangedEventArgs RunningChanged = new global::System.ComponentModel.PropertyChangedEventArgs(nameof(IsRunning));
        private static readonly global::System.ComponentModel.PropertyChangedEventArgs TaskChanged = new global::System.ComponentModel.PropertyChangedEventArgs(nameof(ExecutionTask));
        private static readonly global::System.ComponentModel.PropertyChangedEventArgs CancelChanged = new global::System.ComponentModel.PropertyChangedEventArgs(nameof(CanBeCanceled));
        private readonly global::System.Func<object?, global::System.Threading.CancellationToken, global::System.Threading.Tasks.Task> _execute;
        private readonly global::System.Func<object?, bool>? _canExecute;
        private readonly bool _allowConcurrent;
        private readonly bool _flowExceptions;
        private readonly global::System.Collections.Generic.List<global::System.Threading.CancellationTokenSource>? _pending;
        private __TxCommand? _cancelCommand;
        private int _running;

        internal __CommandType(global::System.Func<object?, global::System.Threading.CancellationToken, global::System.Threading.Tasks.Task> execute,
            global::System.Func<object?, bool>? canExecute, bool allowConcurrent, bool injectToken, bool flowExceptions)
        {
            _execute = execute;
            _canExecute = canExecute;
            _allowConcurrent = allowConcurrent;
            _flowExceptions = flowExceptions;
            if (injectToken) _pending = new global::System.Collections.Generic.List<global::System.Threading.CancellationTokenSource>();
        }

        public event global::System.ComponentModel.PropertyChangedEventHandler? PropertyChanged;
        public event global::System.EventHandler? CanExecuteChanged;
        internal void RaiseCanExecuteChanged() => CanExecuteChanged?.Invoke(this, global::System.EventArgs.Empty);
        public bool IsRunning => global::System.Threading.Volatile.Read(ref _running) != 0;
        public global::System.Threading.Tasks.Task? ExecutionTask { get; private set; }
        public bool CanBeCanceled
        {
            get
            {
                if (_pending is null) return false;
                lock (_pending) return _pending.Count != 0;
            }
        }

        internal global::System.Windows.Input.ICommand CancelCommand =>
            _cancelCommand ??= new __TxCommand(_ => Cancel(), _ => CanBeCanceled);

        public void Cancel()
        {
            if (_pending is null) return;
            global::System.Threading.CancellationTokenSource[] active;
            lock (_pending)
            {
                if (_pending.Count == 0) return;
                active = _pending.ToArray();
                _pending.Clear();
            }
            // Cancellation callbacks can complete operations or start new ones.
            foreach (var source in active)
            {
                try { source.Cancel(); }
                catch (global::System.ObjectDisposedException) { /* Operation completed after the snapshot. */ }
            }
            NotifyCancellation();
        }

        public bool CanExecute(object? parameter) =>
            (_allowConcurrent || !IsRunning) && (_canExecute is null || _canExecute(parameter));

        public void Execute(object? parameter)
        {
            var task = ExecuteAsync(parameter);
            if (!_flowExceptions && task.Status != global::System.Threading.Tasks.TaskStatus.RanToCompletion) Propagate(task);
        }

        private static async void Propagate(global::System.Threading.Tasks.Task task)
        {
            try { await task; }
            catch (global::System.OperationCanceledException) when (task.IsCanceled) { }
        }

        public global::System.Threading.Tasks.Task ExecuteAsync(object? parameter = null)
        {
            if (!CanExecute(parameter)) return global::System.Threading.Tasks.Task.CompletedTask;
            if (!_allowConcurrent && global::System.Threading.Interlocked.CompareExchange(ref _running, 1, 0) != 0)
                return global::System.Threading.Tasks.Task.CompletedTask;
            bool first = !_allowConcurrent || global::System.Threading.Interlocked.Increment(ref _running) == 1;
            global::System.Threading.CancellationTokenSource? source = null;
            if (_pending is not null)
            {
                source = new global::System.Threading.CancellationTokenSource();
                lock (_pending) _pending.Add(source);
            }

            global::System.Threading.Tasks.Task operation;
            try { operation = _execute(parameter, source?.Token ?? default); }
            catch (global::System.OperationCanceledException error) when (error.CancellationToken.IsCancellationRequested)
            {
                operation = global::System.Threading.Tasks.Task.FromCanceled(error.CancellationToken);
            }
            catch (global::System.Exception error) { operation = global::System.Threading.Tasks.Task.FromException(error); }

            // Only pending operations need a completion signal. The returned task
            // completes after the command's busy and cancellation state is restored.
            var completion = operation.IsCompleted ? null : new global::System.Threading.Tasks.TaskCompletionSource<object?>(
                global::System.Threading.Tasks.TaskCreationOptions.RunContinuationsAsynchronously);
            var task = completion?.Task ?? operation;
            ExecutionTask = task;
            if (first) NotifyRunning();
            if (source is not null) NotifyCancellation();
            PropertyChanged?.Invoke(this, TaskChanged);
            if (completion is null) Finish(source);
            else Observe(operation, completion, source);
            return task;
        }

        private async void Observe(global::System.Threading.Tasks.Task operation,
            global::System.Threading.Tasks.TaskCompletionSource<object?> completion, global::System.Threading.CancellationTokenSource? source)
        {
            try { await operation; }
            catch (global::System.Exception) { /* Transfer the original fault or cancellation below. */ }
            Finish(source);
            if (operation.IsCanceled) completion.SetCanceled();
            else if (operation.IsFaulted) completion.SetException(operation.Exception!.InnerExceptions);
            else completion.SetResult(null);
            if (global::System.Object.ReferenceEquals(ExecutionTask, completion.Task)) PropertyChanged?.Invoke(this, TaskChanged);
        }

        private void Finish(global::System.Threading.CancellationTokenSource? source)
        {
            if (source is not null)
            {
                lock (_pending!) _pending.Remove(source);
                source.Dispose();
                NotifyCancellation();
            }
            if (global::System.Threading.Interlocked.Decrement(ref _running) == 0) NotifyRunning();
        }

        private void NotifyRunning()
        {
            PropertyChanged?.Invoke(this, RunningChanged);
            RaiseCanExecuteChanged();
        }

        private void NotifyCancellation()
        {
            PropertyChanged?.Invoke(this, CancelChanged);
            _cancelCommand?.RaiseCanExecuteChanged();
        }
    }
""";
}
