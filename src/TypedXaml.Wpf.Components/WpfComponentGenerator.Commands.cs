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
        bool allowConcurrent, bool injectToken, string? cancelName, bool flowExceptions, bool progress)
    {
        public IMethodSymbol Method { get; } = method;
        public string PropertyName { get; } = propertyName;
        public bool IsAsync { get; } = isAsync;
        public string? CanExecuteName { get; } = canExecuteName;
        public IMethodSymbol? Guard { get; } = guard;
        public bool AllowConcurrent { get; } = allowConcurrent;
        public bool InjectToken { get; } = injectToken;
        public bool Progress { get; } = progress;
        public string? CancelName { get; } = cancelName;
        public bool FlowExceptions { get; } = flowExceptions;
    }

    private static void EmitCommands(StringBuilder sb, INamedTypeSymbol owner, HashSet<string> generated, List<CommandInfo> commands,
        bool tracksFieldReads, HashSet<string> hiding, bool hasDispatcher)
    {
        var raise = RaiseSource.Replace("__CurrentContext", hasDispatcher ? DispatcherContext : "global::System.Threading.SynchronizationContext.Current");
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
            sb.Append(hiding.Contains(cmd.PropertyName) ? "    public new " : "    public ").Append(cmd.IsAsync ? asyncType : "global::System.Windows.Input.ICommand")
                .Append(" @").Append(cmd.PropertyName).Append(tracksFieldReads ? " { get { __TrackFieldReads(); return " : " => ").Append(fieldName)
                // Two UI threads can ask first at the same time. Both must get the command that is notified later.
                .Append(" ?? global::System.Threading.Interlocked.CompareExchange(ref ").Append(fieldName).Append(", new ").Append(typeName).Append('(');
            // Validate the payload before calling either the command or its guard.
            var argument = "";
            string? condition = null;
            if (cmd.Method.Parameters.Length > (cmd.InjectToken ? 1 : 0) + (cmd.Progress ? 1 : 0))
            {
                var type = cmd.Method.Parameters[0].Type;
                var pattern = type.TypeKind == TypeKind.Dynamic ? "object" : PatternType(UnderlyingType(type));
                argument = $"({type.ToDisplayString(Signature)})__p!";
                condition = type switch
                {
                    { TypeKind: TypeKind.Dynamic } => null,
                    ITypeParameterSymbol { IsValueType: false, NullableAnnotation: not NullableAnnotation.NotAnnotated } =>
                        $"(__p is {pattern} || (__p is null && default({pattern}) is null))",
                    _ when type.IsReferenceType && type.NullableAnnotation != NullableAnnotation.NotAnnotated ||
                        type.OriginalDefinition.SpecialType == SpecialType.System_Nullable_T =>
                        $"(__p is null || __p is {pattern})",
                    _ => $"__p is {pattern}"
                };
            }
            sb.Append(cmd.IsAsync ? "(__p, __token) => this.@" : "__p => this.@").Append(cmd.Method.Name).Append('(').Append(argument);
            if (cmd.Progress)
            {
                if (argument.Length != 0) sb.Append(", ");
                sb.Append("this.@").Append(cmd.PropertyName).Append(".StartProgress(__token)");
            }
            if (cmd.InjectToken) sb.Append(argument.Length == 0 && !cmd.Progress ? "__token" : ", __token");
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
            sb.Append("), null) ?? ").Append(fieldName).AppendLine(tracksFieldReads ? "; } }" : ";");
            // For guards that read something the generator cannot follow.
            var refresh = "Refresh" + cmd.PropertyName;
            if (cmd.CanExecuteName is { Length: > 0 } && !HasMemberInHierarchy(owner, refresh) && generated.Add(refresh))
                sb.Append("    private void @").Append(refresh).Append("() => ").Append(fieldName).AppendLine("?.RaiseCanExecuteChanged();");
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

__RaiseMembers
        public bool CanExecute(object? parameter) => _canExecute is null || _canExecute(parameter);
        public void Execute(object? parameter)
        {
            if (CanExecute(parameter)) _execute(parameter);
        }
    }
""".Replace("__RaiseMembers", raise.Replace("__OwnerCommand", "__TxCommand")));
        if (hasAsync)
        {
            var progress = commands.Any(c => c.Progress);
            sb.AppendLine(AsyncCommandSource
                .Replace("__RaiseMembers", raise.Replace("__OwnerCommand", "__CommandType"))
                .Replace("__ProgressMembers", progress ? ProgressSource.Replace("__DispatcherContext", hasDispatcher ? DispatcherContext : "global::System.Threading.SynchronizationContext.Current") : "")
                .Replace("__EndProgress", progress ? "_reporter = null; _progressToken = default;" : "")
                .Replace("__CommandType", asyncType));
        }
    }

    // "is (int, string)" would test the items one by one and also accept other tuple types.
    private static string PatternType(ITypeSymbol type)
    {
        if (type is INamedTypeSymbol { IsTupleType: true } tuple)
        {
            var underlying = tuple.TupleUnderlyingType ?? tuple;
            return "global::System.ValueTuple<" + string.Join(", ", underlying.TypeArguments.Select(PatternType)) + ">";
        }
        return TypeName(type);
    }

    // A thread can build its views before its dispatcher installs a context.
    private const string DispatcherContext = """
global::System.Threading.SynchronizationContext.Current ??
                    (global::System.Windows.Threading.Dispatcher.FromThread(global::System.Threading.Thread.CurrentThread) is { } dispatcher
                        ? new global::System.Windows.Threading.DispatcherSynchronizationContext(dispatcher) : null)
""";

    // WPF buttons accept CanExecuteChanged only on their own thread. WPF already
    // moves scalar property changes there, so state can change on a worker thread.
    // Windows on different UI threads can share a command, so each listener keeps its own context.
    private const string RaiseSource = """
        private volatile Listener[] _listeners = global::System.Array.Empty<Listener>();

        public event global::System.EventHandler? CanExecuteChanged
        {
            add
            {
                if (value is null) return;
                var listener = new Listener(this, value, __CurrentContext);
                lock (_execute)
                {
                    var next = new Listener[_listeners.Length + 1];
                    global::System.Array.Copy(_listeners, next, _listeners.Length);
                    next[_listeners.Length] = listener;
                    _listeners = next;
                }
            }
            remove
            {
                lock (_execute)
                {
                    var index = global::System.Array.FindLastIndex(_listeners, listener => listener.Handler == value);
                    if (index < 0) return;
                    _listeners[index].Removed = true;
                    var next = new Listener[_listeners.Length - 1];
                    global::System.Array.Copy(_listeners, next, index);
                    global::System.Array.Copy(_listeners, index + 1, next, index, next.Length - index);
                    _listeners = next;
                }
            }
        }

        public void RaiseCanExecuteChanged()
        {
            foreach (var listener in _listeners) listener.Raise();
        }

        private sealed class Listener
        {
            internal readonly global::System.EventHandler Handler;
            internal volatile bool Removed;
            private readonly __OwnerCommand _command;
            private readonly global::System.Threading.SynchronizationContext? _context;
            private readonly int _thread = global::System.Environment.CurrentManagedThreadId;

            internal Listener(__OwnerCommand command, global::System.EventHandler handler, global::System.Threading.SynchronizationContext? context)
            {
                _command = command;
                Handler = handler;
                _context = context;
            }

            internal void Raise()
            {
                if (_context is null || _thread == global::System.Environment.CurrentManagedThreadId)
                    Handler(_command, global::System.EventArgs.Empty);
                else
                    _context.Post(static state =>
                    {
                        var listener = (Listener)state!;
                        if (!listener.Removed) listener.Handler(listener._command, global::System.EventArgs.Empty);
                    }, this);
            }
        }
""";

    private const string ProgressSource = """
        private static readonly global::System.ComponentModel.PropertyChangedEventArgs ProgressChanged =
            new global::System.ComponentModel.PropertyChangedEventArgs(nameof(Progress));
        // A reporter identifies one execution. Its weak link can span all
        // executions of this single-flight command without rooting the model.
        private global::System.WeakReference<__CommandType>? _progressOwner;
        // Token registrations can capture the model. Keep them on the weak side.
        private global::System.Threading.CancellationToken _progressToken;
        private volatile Reporter? _reporter;
        public double Progress { get; private set; }

        internal global::System.IProgress<double> StartProgress(global::System.Threading.CancellationToken token)
        {
            _progressOwner ??= new global::System.WeakReference<__CommandType>(this);
            var reporter = new Reporter(_progressOwner);
            _progressToken = token;
            _reporter = reporter;
            SetProgress(0);
            return reporter;
        }

        private void SetProgress(double value)
        {
            if (Progress.Equals(value)) return;
            Progress = value;
            PropertyChanged?.Invoke(this, ProgressChanged);
        }

        private sealed class Reporter : global::System.IProgress<double>
        {
            private readonly global::System.WeakReference<__CommandType> _owner;
            private readonly global::System.Threading.SynchronizationContext? _context = __DispatcherContext;
            private readonly int _thread = global::System.Environment.CurrentManagedThreadId;
            private double _latest;
            private int _posted;

            internal Reporter(global::System.WeakReference<__CommandType> owner) => _owner = owner;

            public void Report(double value)
            {
                if (!_owner.TryGetTarget(out var owner) || owner._reporter != this) return;
                var token = owner._progressToken;
                if (owner._reporter != this || token.IsCancellationRequested) return;
                global::System.Threading.Volatile.Write(ref _latest, value);
                if (_context is null || _thread == global::System.Environment.CurrentManagedThreadId)
                {
                    if (owner._reporter == this && !token.IsCancellationRequested) owner.SetProgress(value);
                }
                else if (global::System.Threading.Interlocked.Exchange(ref _posted, 1) == 0)
                    _context.Post(static state => ((Reporter)state!).Deliver(), this);
            }

            private void Deliver()
            {
                global::System.Threading.Interlocked.Exchange(ref _posted, 0);
                if (!_owner.TryGetTarget(out var owner) || owner._reporter != this) return;
                var token = owner._progressToken;
                if (owner._reporter == this && !token.IsCancellationRequested)
                    owner.SetProgress(global::System.Threading.Volatile.Read(ref _latest));
            }
        }
""";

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
__ProgressMembers
        private int _running;
        private int _sequence;
        private Completion? _active;
        private global::System.Action? _resume;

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
__RaiseMembers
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
            _cancelCommand ?? global::System.Threading.Interlocked.CompareExchange(ref _cancelCommand,
                new __TxCommand(_ => Cancel(), _ => CanBeCanceled), null) ?? _cancelCommand;

        public void Cancel()
        {
            if (_pending is null) return;
            global::System.Threading.CancellationTokenSource? single = null;
            global::System.Threading.CancellationTokenSource[]? batch = null;
            lock (_pending)
            {
                if (_pending.Count == 0) return;
                if (_pending.Count == 1) single = _pending[0];
                else batch = _pending.ToArray();
                _pending.Clear();
            }
            // A callback may complete its own operation, start another or throw.
            // Never hold the list lock while invoking user code.
            try
            {
                if (single is not null) RequestCancellation(single);
                else
                {
                    global::System.Collections.Generic.List<global::System.Exception>? failures = null;
                    foreach (var source in batch!)
                    {
                        try { RequestCancellation(source); }
                        catch (global::System.AggregateException error)
                        {
                            (failures ??= new global::System.Collections.Generic.List<global::System.Exception>()).AddRange(error.InnerExceptions);
                        }
                    }
                    if (failures is not null) throw new global::System.AggregateException(failures);
                }
            }
            finally { NotifyCancellation(); }
        }

        private static void RequestCancellation(global::System.Threading.CancellationTokenSource source)
        {
            try { source.Cancel(); }
            catch (global::System.ObjectDisposedException) { /* Completion won the race. */ }
        }

        public bool CanExecute(object? parameter) =>
            (_allowConcurrent || !IsRunning) && (_canExecute is null || _canExecute(parameter));

        public void Execute(object? parameter)
        {
            var task = Start(parameter, out var source);
            if (!_flowExceptions && task.Status != global::System.Threading.Tasks.TaskStatus.RanToCompletion) Propagate(task, source);
        }

        // Only this command's own cancellation is expected. A timeout inside the
        // operation also ends as canceled, and it must not disappear.
        private static async void Propagate(global::System.Threading.Tasks.Task task, global::System.Threading.CancellationTokenSource? source)
        {
#if NET8_0_OR_GREATER
            await task.ConfigureAwait(global::System.Threading.Tasks.ConfigureAwaitOptions.ContinueOnCapturedContext |
                global::System.Threading.Tasks.ConfigureAwaitOptions.SuppressThrowing);
            if (task.IsCompletedSuccessfully || source?.IsCancellationRequested == true && OnlyCanceled(task)) return;
            task.GetAwaiter().GetResult();
#else
            try { await task; }
            catch (global::System.OperationCanceledException) when (source?.IsCancellationRequested == true && OnlyCanceled(task)) { }
#endif
        }

        // Task.Run without the token reports a cancellation as a fault.
        private static bool OnlyCanceled(global::System.Threading.Tasks.Task task) => task.IsCanceled ||
            task.Exception is { } error && global::System.Linq.Enumerable.All(error.InnerExceptions, e => e is global::System.OperationCanceledException);

        public global::System.Threading.Tasks.Task ExecuteAsync(object? parameter = null) => Start(parameter, out _);

        private global::System.Threading.Tasks.Task Start(object? parameter, out global::System.Threading.CancellationTokenSource? source)
        {
            source = null;
            if (!CanExecute(parameter)) return global::System.Threading.Tasks.Task.CompletedTask;
            if (!_allowConcurrent && global::System.Threading.Interlocked.CompareExchange(ref _running, 1, 0) != 0)
                return global::System.Threading.Tasks.Task.CompletedTask;
            bool first = !_allowConcurrent || global::System.Threading.Interlocked.Increment(ref _running) == 1;
            // A concurrent method may start another execution before returning its own task.
            int sequence = _allowConcurrent ? global::System.Threading.Interlocked.Increment(ref _sequence) : 0;
            bool becameCancelable = false;
            if (_pending is not null)
            {
                source = new global::System.Threading.CancellationTokenSource();
                lock (_pending)
                {
                    becameCancelable = _pending.Count == 0;
                    _pending.Add(source);
                }
            }

            global::System.Threading.Tasks.Task operation;
            try
            {
                operation = _execute(parameter, source?.Token ?? default) ??
                    throw new global::System.InvalidOperationException("An async command must return a non-null Task.");
            }
            catch (global::System.OperationCanceledException error) when (error.CancellationToken.IsCancellationRequested)
            {
                operation = global::System.Threading.Tasks.Task.FromCanceled(error.CancellationToken);
            }
            catch (global::System.Exception error) { operation = global::System.Threading.Tasks.Task.FromException(error); }

            // Only pending operations need a completion signal. The returned task
            // completes after the command's busy and cancellation state is restored.
            var completion = operation.IsCompleted ? null : new Completion(this, operation, source);
            var task = completion?.Task ?? operation;
            if (!_allowConcurrent) ExecutionTask = task;
            else
            {
                // The delegate is private to this command. Serialize publication only,
                // never user code or property notifications.
                lock (_execute)
                    if (sequence == global::System.Threading.Volatile.Read(ref _sequence)) ExecutionTask = task;
            }
            try
            {
                if (first) NotifyRunning();
                if (becameCancelable && CanBeCanceled) NotifyCancellation();
                if (global::System.Object.ReferenceEquals(ExecutionTask, task)) NotifyTaskChanged();
            }
            finally
            {
                if (completion is null) Finish(source);
                else if (operation.IsCompleted) completion.FinishOperation();
                else if (_allowConcurrent) operation.GetAwaiter().OnCompleted(completion.FinishOperation);
                else
                {
                    _active = completion;
                    operation.GetAwaiter().OnCompleted(_resume ??= FinishCurrent);
                }
            }
            return task;
        }

        private void FinishCurrent()
        {
            // The next execution can start inside a completion notification.
            var current = _active!;
            _active = null;
            current.FinishOperation();
        }

        // TaskAwaiter captures the WPF context. Transfer the outcome without
        // throwing and catching a cancellation exception just to observe it.
#if NET9_0_OR_GREATER
        private sealed class Completion : global::System.Threading.Tasks.TaskCompletionSource
#else
        private sealed class Completion : global::System.Threading.Tasks.TaskCompletionSource<object?>
#endif
        {
            private readonly __CommandType _owner;
            private readonly global::System.Threading.Tasks.Task _operation;
            private readonly global::System.Threading.CancellationTokenSource? _source;

            internal Completion(__CommandType owner, global::System.Threading.Tasks.Task operation,
                global::System.Threading.CancellationTokenSource? source)
                : base(global::System.Threading.Tasks.TaskCreationOptions.RunContinuationsAsynchronously)
            {
                _owner = owner;
                _operation = operation;
                _source = source;
            }

            internal void FinishOperation()
            {
                try { _owner.Finish(_source); }
                finally
                {
#if NET9_0_OR_GREATER
                    SetFromTask(_operation);
#else
                    if (_operation.IsCanceled)
                    {
                        try { _operation.GetAwaiter().GetResult(); }
                        catch (global::System.OperationCanceledException error) { TrySetCanceled(error.CancellationToken); }
                    }
                    else if (_operation.IsFaulted) SetException(_operation.Exception!.InnerExceptions);
                    else SetResult(null);
#endif
                }
                if (global::System.Object.ReferenceEquals(_owner.ExecutionTask, Task))
                    _owner.NotifyTaskChanged();
            }
        }

        private void NotifyTaskChanged() => PropertyChanged?.Invoke(this, TaskChanged);

        private void Finish(global::System.Threading.CancellationTokenSource? source)
        {
            __EndProgress
            bool lastCancelable = false;
            if (source is not null)
            {
                lock (_pending!) lastCancelable = _pending.Remove(source) && _pending.Count == 0;
                source.Dispose();
            }
            bool last = global::System.Threading.Interlocked.Decrement(ref _running) == 0;
            if (lastCancelable) NotifyCancellation();
            if (last) NotifyRunning();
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
