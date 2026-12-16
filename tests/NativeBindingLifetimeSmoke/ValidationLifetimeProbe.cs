using System.Collections;
using System.ComponentModel;
using System.Runtime.CompilerServices;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Data;
using System.Windows.Interop;
using System.Windows.Threading;

namespace Wxsg.NativeBindingLifetimeSmoke;

internal static class ValidationLifetimeProbe
{
    internal static void Run()
    {
        var source = new ValidationLifetimeModel();
        source.Store(null, "Initial email error", "Another error");
        var view = new TypedValidationLifetimeView { DataContext = source };
        var caption = (TextBlock)view.FindName("Caption");
        Expect(caption, "Initial email error", Visibility.Visible);
        var save = (Button)view.FindName("Save");
        var field = (TextBox)view.FindName("Email");
        var fieldError = (TextBlock)view.FindName("FieldError");
        var apply = (Button)view.FindName("Apply");
        Require(!save.IsEnabled && apply.IsEnabled && fieldError.Visibility == Visibility.Hidden,
            "The model error must not be confused with the control of the same name.");
        Require(source.Subscribers > 0 &&
                BindingOperations.GetMultiBindingExpression(caption, TextBlock.TextProperty) is not null &&
                BindingOperations.GetMultiBindingExpression(caption, UIElement.VisibilityProperty) is not null,
            "The test must exercise both compiled validation bindings and a real ErrorsChanged subscription.");

        source.Store("Background email error");
        var reads = source.Reads;
        RaiseInBackground(source, nameof(ValidationLifetimeModel.Other));
        Expect(caption, "Initial email error", Visibility.Visible);
        Require(source.Reads == reads, "An unrelated property notification refreshed the email validation.");

        RaiseInBackground(source, nameof(ValidationLifetimeModel.Email));
        Expect(caption, "Background email error", Visibility.Visible);

        source.Store();
        RaiseInBackground(source, "");
        Expect(caption, "", Visibility.Collapsed);

        Require(save.IsEnabled, "Clearing the model error must re-enable Save.");
        var binding = field.GetBindingExpression(TextBox.TextProperty)!;
        Validation.MarkInvalid(binding, new ValidationError(new ExceptionValidationRule(), binding));
        Pump();
        Require(save.IsEnabled && !apply.IsEnabled && fieldError.Visibility == Visibility.Visible,
            "MarkInvalid must only change the explicit element bindings.");
        Validation.ClearInvalid(binding);
        Pump();
        Require(apply.IsEnabled && fieldError.Visibility == Visibility.Hidden,
            "ClearInvalid must restore the element bindings without a model notification.");

        source.Store("Obsolete queued error");
        RaiseInBackground(source, nameof(ValidationLifetimeModel.Email));
        Require(caption.Text == "" && caption.Visibility == Visibility.Collapsed,
            "The obsolete event must still be queued when the context changes.");
        var current = new ValidationLifetimeModel();
        current.Store("Replacement error");
        view.DataContext = current;
        Expect(caption, "Replacement error", Visibility.Visible);
        Require(!save.IsEnabled, "The negated validation binding must follow the replacement model.");
        Require(source.Subscribers == 0 && current.Subscribers > 0,
            "The validation subscription must move to the replacement context.");

        reads = current.Reads;
        source.Store("Obsolete later error");
        RaiseInBackground(source, "");
        Expect(caption, "Replacement error", Visibility.Visible);
        Require(current.Reads == reads, "A retired source triggered a read of the replacement validation errors.");
        current.Store();
        RaiseInBackground(current, nameof(ValidationLifetimeModel.Email));
        Expect(caption, "", Visibility.Collapsed);

        view.DataContext = null;
        Pump();
        Require(!save.IsEnabled, "An unavailable model must not enable Save.");

        VerifyFormValidation();
        VerifyTargetIsolation();
        VerifyReentrantBroadcasts();
        VerifySharedBindingDispatcherShutdown();

        var longLived = new ValidationLifetimeModel();
        longLived.Store("Long-lived error");
        var abandoned = BindAndAbandon(longLived);
        for (var attempt = 0; attempt < 8 && abandoned.IsAlive; attempt++)
        {
            Pump();
            GC.Collect();
            GC.WaitForPendingFinalizers();
            GC.Collect();
        }
        Require(!abandoned.IsAlive, "A long-lived validation source retained an abandoned view.");
        Require(source.OffDispatcherReads == 0 && current.OffDispatcherReads == 0 && longLived.OffDispatcherReads == 0,
            "All validation reads must run on the view's dispatcher.");
        GC.KeepAlive(longLived);
    }

    private static void VerifyFormValidation()
    {
        var view = new TypedFormValidationView();
        // Exercise real Loaded/Unloaded transitions without showing or activating a window.
        using var host = new HwndSource(new HwndSourceParameters("Validation summary")
        {
            Width = 400, Height = 320, WindowStyle = unchecked((int)0x80000000), ExtendedWindowStyle = 0x08000080
        }) { RootVisual = view };
        view.Measure(new Size(400, 320));
        view.Arrange(new Rect(0, 0, 400, 320));
        view.UpdateLayout();
        var list = (ItemsControl)view.FindName("ErrorList");
        var form = (StackPanel)view.FindName("EditorForm");
        var nested = (Border)view.FindName("NestedForm");
        var first = (TextBox)form.Children[0];
        var second = (TextBox)nested.Child;
        var save = (Button)view.FindName("FormSave");
        var nestedSave = (Button)view.FindName("NestedSave");
        var summary = (TextBlock)view.FindName("Summary");
        var firstBinding = first.GetBindingExpression(TextBox.TextProperty)!;
        var secondBinding = second.GetBindingExpression(TextBox.TextProperty)!;

        ExpectForm(false, false, "initially valid");
        Require(!System.Windows.Input.KeyboardNavigation.GetIsTabStop(list),
            "An empty validation summary must not intercept Tab.");
        MarkInvalid(firstBinding, "Original");
        ExpectForm(true, false, "direct child invalid");
        MarkInvalid(firstBinding, "Updated");
        Pump();
        Require(list.Items.Count == 1 && list.Items[0] is Button { Content: "Updated" },
            "A replacement error on the same invalid field must update its button.");
        MarkInvalid(secondBinding, "Nested");
        ExpectForm(true, true, "both anonymous fields invalid");
        Require(list.Items.Count == 2 && list.Items[0] is Button { Content: "Updated" } &&
            list.Items[1] is Button { Content: "Nested" }, "The summary must follow form order.");
        host.RootVisual = null;
        Pump();
        Require(list.Items.Count == 0, "Unloading must release the error buttons.");
        System.Windows.Input.KeyboardNavigation.SetIsTabStop(list, true);
        host.RootVisual = view;
        ExpectForm(true, true, "already invalid view reloaded");
        Require(System.Windows.Input.KeyboardNavigation.GetIsTabStop(list),
            "An explicit Tab stop on the summary must survive reload.");
        Validation.ClearInvalid(firstBinding);
        ExpectForm(true, true, "only nested field still invalid");

        form.Children.Remove(nested);
        ExpectForm(false, true, "invalid subtree removed");
        Require(Validation.GetHasError(second), "The detached field must retain its original error.");
        form.Children.Add(nested);
        ExpectForm(true, true, "already invalid subtree reattached");
        Validation.ClearInvalid(secondBinding);
        ExpectForm(false, false, "last error corrected");

        var extra = new TextBox();
        var extraBinding = extra.SetBinding(TextBox.TextProperty,
            new Binding(nameof(ValidationLifetimeModel.Email)) { Source = new ValidationLifetimeModel(), Mode = BindingMode.OneWay });
        MarkInvalid(extraBinding);
        ExpectForm(false, false, "unrelated invalid field");
        form.Children.Add(extra);
        ExpectForm(true, false, "already invalid field inserted");
        MarkInvalid(firstBinding, "First field");
        Pump();
        Require(list.Items.Count == 2 && list.Items[0] is Button { Content: "First field" } &&
            list.Items[1] is Button { Content: "Invalid" }, "Error order must not depend on arrival order.");
        form.Children.Remove(extra);
        form.Children.Add(extra);
        form.Children.Remove(extra);
        ExpectForm(true, false, "another invalid field remains");
        Require(list.Items.Count == 1 && list.Items[0] is Button { Content: "First field" },
            "Rapid detach and reattach left a stale entry.");
        form.Children.Add(extra);
        Validation.ClearInvalid(firstBinding);
        ExpectForm(true, false, "same-count invalid field replacement");
        Require(list.Items.Count == 1 && list.Items[0] is Button { Content: "Invalid" },
            "A same-count replacement must show the newly invalid control.");
        form.Children.Remove(extra);
        ExpectForm(false, false, "removed field no longer contributes");

        static void MarkInvalid(BindingExpressionBase binding, string message = "Invalid") =>
            Validation.MarkInvalid(binding, new ValidationError(new ExceptionValidationRule(), binding, message, null));

        void ExpectForm(bool hasError, bool nestedHasError, string step)
        {
            Pump();
            Require((list.Items.Count != 0) == hasError && !view.IsKeyboardFocusWithin,
                $"Unexpected summary or focus ({step}). Buttons={list.Items.Count}.");
            Require(save.IsEnabled == !hasError && nestedSave.IsEnabled == !nestedHasError &&
                    summary.Visibility == (hasError ? Visibility.Visible : Visibility.Collapsed),
                $"Form validation failed ({step}). Save={save.IsEnabled}, nested={nestedSave.IsEnabled}, summary={summary.Visibility}.");
        }
    }

    private static void VerifyTargetIsolation()
    {
        var view = new TypedValidationLifetimeView();
        var caption = (TextBlock)view.FindName("Caption");
        var otherCaption = (TextBlock)view.FindName("OtherCaption");
        var shared = BindingOperations.GetMultiBindingExpression(caption, TextBlock.TextProperty)!.ParentMultiBinding;
        var other = BindingOperations.GetMultiBindingExpression(otherCaption, TextBlock.TextProperty)!.ParentMultiBinding;
        var first = new ValidationLifetimeModel();
        first.Store("First email error");
        first.StoreOther("First other error");
        var second = new ValidationLifetimeModel();
        second.Store("Second email error");

        var firstTarget = new TextBlock { DataContext = first };
        var secondTarget = new TextBlock { DataContext = second };
        var firstBinding = (MultiBindingExpression)BindingOperations.SetBinding(firstTarget, TextBlock.TextProperty, shared);
        var otherBinding = (MultiBindingExpression)BindingOperations.SetBinding(firstTarget, FrameworkElement.TagProperty, other);
        var secondBinding = (MultiBindingExpression)BindingOperations.SetBinding(secondTarget, TextBlock.TextProperty, shared);
        Pump();
        Require(firstBinding.Status == BindingStatus.Active && otherBinding.Status == BindingStatus.Active &&
                secondBinding.Status == BindingStatus.Active && ReferenceEquals(firstBinding.ParentMultiBinding, secondBinding.ParentMultiBinding) &&
                firstTarget.Text == "First email error" && Equals(firstTarget.Tag, "First other error") &&
                secondTarget.Text == "Second email error",
            "The targets must share the packaged email binding and the first target must also have an active other binding.");

        var otherReads = 0;
        first.AfterRead = name =>
        {
            if (name == nameof(ValidationLifetimeModel.Other)) otherReads++;
        };
        var firstReads = first.Reads;
        var secondReads = second.Reads;
        first.Store("Revised first email error");
        RaiseInBackground(first, nameof(ValidationLifetimeModel.Email));
        Pump();
        Require(firstTarget.Text == "Revised first email error" && first.Reads - firstReads == 1,
            "The changed email binding must read the new error once.");
        Require(secondTarget.Text == "Second email error" && second.Reads == secondReads,
            "A validation event reread a different target that shares the binding.");
        Require(Equals(firstTarget.Tag, "First other error") && otherReads == 0,
            "A validation event reread a different binding on the same element.");

        firstReads = first.Reads;
        first.StoreOther("Revised first other error");
        RaiseInBackground(first, nameof(ValidationLifetimeModel.Other));
        Pump();
        Require(Equals(firstTarget.Tag, "Revised first other error") && otherReads == 1 &&
                first.Reads == firstReads && second.Reads == secondReads,
            "The second binding must refresh without rereading either email binding.");

        first.Store("Explicit first email read");
        firstBinding.UpdateTarget();
        Require(firstTarget.Text == "Explicit first email read" && first.Reads - firstReads == 1 &&
                otherReads == 1 && second.Reads == secondReads,
            "UpdateTarget must still reread only its own binding after another binding has published a refresh.");

        BindingOperations.ClearBinding(firstTarget, TextBlock.TextProperty);
        first.Store("Email read on reattach");
        var reattached = (MultiBindingExpression)BindingOperations.SetBinding(firstTarget, TextBlock.TextProperty, shared);
        Pump();
        Require(reattached.Status == BindingStatus.Active && firstTarget.Text == "Email read on reattach",
            "Attaching the email binding must read its value even when the target holds another binding's refresh.");

        var retired = ClearSharedBindingAndAbandonSource(secondTarget, shared);
        for (var attempt = 0; attempt < 8 && retired.IsAlive; attempt++)
        {
            Pump();
            GC.Collect();
            GC.WaitForPendingFinalizers();
            GC.Collect();
        }
        Require(!retired.IsAlive, "The live target retained the cleared binding's retired source after processing a queued refresh.");
        GC.KeepAlive(firstTarget);
        GC.KeepAlive(secondTarget);
        GC.KeepAlive(view);
    }

    [MethodImpl(MethodImplOptions.NoInlining)]
    private static WeakReference ClearSharedBindingAndAbandonSource(TextBlock target, MultiBinding shared)
    {
        BindingOperations.ClearBinding(target, TextBlock.TextProperty);
        var source = new ValidationLifetimeModel();
        source.Store("Temporary error");
        target.DataContext = source;
        BindingOperations.SetBinding(target, TextBlock.TextProperty, shared);
        Pump();
        Require(target.Text == "Temporary error", "The retired source must be read by the shared binding first.");
        source.Store("Published error");
        source.Raise(nameof(ValidationLifetimeModel.Email));
        Pump();
        Require(target.Text == "Published error", "The retired source must leave a published refresh on the target.");
        source.Raise(nameof(ValidationLifetimeModel.Email));
        BindingOperations.ClearBinding(target, TextBlock.TextProperty);
        target.ClearValue(FrameworkElement.DataContextProperty);
        return new WeakReference(source);
    }

    private static void VerifyReentrantBroadcasts()
    {
        const int maximumReadsPerWave = 24;
        var model = new ValidationLifetimeModel();
        model.Store("Initial email error");
        model.StoreOther("Initial sibling error");
        var view = new TypedValidationLifetimeView { DataContext = model };
        var caption = (TextBlock)view.FindName("Caption");
        var sibling = (TextBlock)view.FindName("OtherCaption");
        var trigger = (TextBlock)view.FindName("TriggerCaption");
        Expect(caption, "Initial email error", Visibility.Visible);
        Require(sibling.Text == "Initial sibling error" &&
                BindingOperations.GetMultiBindingExpression(sibling, TextBlock.TextProperty) is not null,
            "The sibling validation binding must be active before the first update.");

        var independent = new ValidationLifetimeModel();
        independent.StoreOther("Independent error");
        var otherView = new TypedValidationLifetimeView { DataContext = independent };
        var otherCaption = (TextBlock)otherView.FindName("OtherCaption");
        Pump();
        Require(otherCaption.Text == "Independent error", "The independent context must be bound.");
        var independentReads = 0;
        independent.AfterRead = _ => independentReads++;

        Require(RunWave("Named email update", "Named sibling update", nameof(ValidationLifetimeModel.Other)),
            "A named event raised during the email read must refresh the sibling.");
        var nullBroadcast = RunWave("First email update", "First sibling update", null);
        var emptyBroadcast = RunWave("Second email update", "Second sibling update", "");
        Require(nullBroadcast && emptyBroadcast,
            $"Nested broadcasts must refresh the sibling on both updates. null={nullBroadcast}, empty={emptyBroadcast}.");
        var namedReturn = RunReturningCascade(overlap: false, nameof(ValidationLifetimeModel.Email));
        var overlappingReturn = RunReturningCascade(overlap: true, "");
        Require(namedReturn && overlappingReturn,
            $"A finite cascade must refresh its original observation. named={namedReturn}, overlapping={overlappingReturn}.");
        Require(independentReads == 0 && otherCaption.Text == "Independent error",
            "Reentrant validation broadcasts must stay with their source.");
        Require(model.OffDispatcherReads == 0 && independent.OffDispatcherReads == 0,
            "Reentrant validation must be read on the view's dispatcher.");

        bool RunWave(string emailError, string siblingError, string? eventName)
        {
            var reads = 0;
            var siblingUpdated = false;
            model.AfterRead = propertyName =>
            {
                // Let both getters announce the broadcast on every read. Stop emitting
                // beyond the limit so a cyclic implementation cannot hang this check.
                if (++reads > maximumReadsPerWave) return;
                var changesSibling = !siblingUpdated && propertyName == nameof(ValidationLifetimeModel.Email);
                if (changesSibling)
                {
                    model.StoreOther(siblingError);
                    siblingUpdated = true;
                }
                if (changesSibling || string.IsNullOrEmpty(eventName)) model.Raise(eventName);
            };
            try
            {
                model.Store(emailError);
                model.Raise(nameof(ValidationLifetimeModel.Email));
                Expect(caption, emailError, Visibility.Visible);
                Require(siblingUpdated && reads <= maximumReadsPerWave,
                    $"The reentrant validation wave did not settle within {maximumReadsPerWave} reads.");
                return sibling.Text == siblingError;
            }
            finally { model.AfterRead = null; }
        }

        bool RunReturningCascade(bool overlap, string returnEvent)
        {
            var firstRead = false;
            var triggerRead = false;
            var siblingRead = false;
            model.AfterRead = name =>
            {
                switch (name)
                {
                    case nameof(ValidationLifetimeModel.Email) when !firstRead:
                        firstRead = true;
                        model.Raise(nameof(ValidationLifetimeModel.Other));
                        break;
                    case nameof(ValidationLifetimeModel.Trigger) when overlap && !triggerRead:
                        triggerRead = true;
                        model.Raise(nameof(ValidationLifetimeModel.Other));
                        break;
                    case nameof(ValidationLifetimeModel.Other) when !siblingRead:
                        siblingRead = true;
                        model.Store("Returned email update");
                        model.Raise(returnEvent);
                        break;
                }
            };
            try
            {
                model.Store("Starting email update");
                BindingOperations.GetMultiBindingExpression(caption, TextBlock.TextProperty)!.UpdateTarget();
                if (overlap)
                    BindingOperations.GetMultiBindingExpression(trigger, TextBlock.TextProperty)!.UpdateTarget();
                Require(firstRead && triggerRead == overlap && !siblingRead && caption.Text == "Starting email update",
                    "The original read and optional independent read must run before the queued sibling read.");
                Pump();
                Require(siblingRead, "The cascade must read the sibling and update the original model value.");
                return caption.Text == "Returned email update";
            }
            finally { model.AfterRead = null; }
        }
    }

    private static void VerifySharedBindingDispatcherShutdown()
    {
        var timeout = TimeSpan.FromSeconds(5);
        var ready = new TaskCompletionSource<(Dispatcher Dispatcher, ValidationLifetimeModel Source, MultiBinding Binding)>(
            TaskCreationOptions.RunContinuationsAsynchronously);
        var notificationThread = Environment.CurrentManagedThreadId;
        var collectLeadOperations = false;
        var leadOperations = new List<DispatcherOperation>();
        Exception? leadFailure = null;
        var leadThread = new Thread(() =>
        {
            try
            {
                var dispatcher = Dispatcher.CurrentDispatcher;
                var source = new ValidationLifetimeModel();
                source.Store("Lead initial error");
                var view = new TypedValidationLifetimeView();
                var caption = (TextBlock)view.FindName("Caption");
                // Only the shared text binding should subscribe to the lead source.
                BindingOperations.ClearBinding(caption, UIElement.VisibilityProperty);
                caption.DataContext = source;
                Pump();
                var binding = BindingOperations.GetMultiBindingExpression(caption, TextBlock.TextProperty)
                    ?? throw new InvalidOperationException("The lead target has no packaged validation binding.");
                Require(binding.Status == BindingStatus.Active && caption.Text == "Lead initial error",
                    "The lead validation binding must be active before notifying it.");
                dispatcher.Hooks.OperationPosted += (_, args) =>
                {
                    if (Environment.CurrentManagedThreadId == notificationThread && collectLeadOperations &&
                        args.Operation.Priority == DispatcherPriority.DataBind)
                        leadOperations.Add(args.Operation);
                };
                ready.SetResult((dispatcher, source, binding.ParentMultiBinding));
                Dispatcher.Run();
                GC.KeepAlive(view);
            }
            catch (Exception error)
            {
                leadFailure = error;
                ready.TrySetException(error);
            }
        }) { IsBackground = true };
        leadThread.SetApartmentState(ApartmentState.STA);
        leadThread.Start();

        var lead = ready.Task.WaitAsync(timeout).GetAwaiter().GetResult();
        using var entered = new ManualResetEventSlim();
        using var release = new ManualResetEventSlim();
        try
        {
            var source = new ValidationLifetimeModel();
            source.Store("Live initial error");
            var caption = new TextBlock { DataContext = source };
            BindingOperations.SetBinding(caption, TextBlock.TextProperty, lead.Binding);
            Pump();
            var binding = BindingOperations.GetMultiBindingExpression(caption, TextBlock.TextProperty);
            Require(!ReferenceEquals(lead.Dispatcher, caption.Dispatcher) &&
                    ReferenceEquals(binding?.ParentMultiBinding, lead.Binding) && lead.Binding.Converter is not null &&
                    source.Subscribers > 0 && caption.Text == "Live initial error",
                "Both STA dispatchers must use the same active packaged validation binding.");

            var pause = lead.Dispatcher.InvokeAsync(() =>
            {
                entered.Set();
                if (!release.Wait(timeout))
                    throw new TimeoutException("The lead dispatcher was not released.");
            }, DispatcherPriority.Send);
            Require(entered.Wait(timeout), "The lead dispatcher did not enter the notification barrier.");

            lead.Source.Store("Lead queued error");
            collectLeadOperations = true;
            try { lead.Source.Raise(nameof(ValidationLifetimeModel.Email)); }
            finally { collectLeadOperations = false; }
            Require(leadOperations.Count == 1 && leadOperations[0].Status == DispatcherOperationStatus.Pending,
                "The lead notification must queue exactly one pending DataBind refresh.");
            source.Store("Live queued error");
            source.Raise(nameof(ValidationLifetimeModel.Email));
            Pump();
            var textWhileLeadPaused = caption.Text;

            lead.Dispatcher.BeginInvokeShutdown(DispatcherPriority.Send);
            release.Set();
            Require(leadThread.Join(timeout), "The lead dispatcher did not shut down.");
            pause.Task.GetAwaiter().GetResult();
            if (leadFailure is not null)
                throw new InvalidOperationException("The lead dispatcher failed.", leadFailure);
            Require(leadOperations[0].Status == DispatcherOperationStatus.Aborted,
                "The lead dispatcher must abort the captured refresh.");
            Pump();
            Require(textWhileLeadPaused == "Live queued error" && caption.Text == "Live queued error" &&
                    source.OffDispatcherReads == 0,
                $"The surviving dispatcher lost its validation refresh. Text was '{caption.Text}'.");
        }
        finally
        {
            if (!lead.Dispatcher.HasShutdownStarted)
                lead.Dispatcher.BeginInvokeShutdown(DispatcherPriority.Send);
            release.Set();
            Require(leadThread.Join(timeout), "The lead dispatcher did not finish cleanup.");
        }
    }

    [MethodImpl(MethodImplOptions.NoInlining)]
    private static WeakReference BindAndAbandon(ValidationLifetimeModel model)
    {
        var view = new TypedValidationLifetimeView { DataContext = model };
        Expect((TextBlock)view.FindName("Caption"), "Long-lived error", Visibility.Visible);
        Require(model.Subscribers > 0, "The abandoned view never subscribed to validation errors.");
        return new WeakReference(view);
    }

    private static void RaiseInBackground(ValidationLifetimeModel model, string? name) =>
        Task.Run(() => model.Raise(name)).WaitAsync(TimeSpan.FromSeconds(5)).GetAwaiter().GetResult();

    private static void Expect(TextBlock caption, string text, Visibility visibility)
    {
        Pump();
        Require(caption.Text == text && caption.Visibility == visibility,
            $"Expected validation text '{text}' and {visibility}, got '{caption.Text}' and {caption.Visibility}.");
    }

    private static void Pump() => Dispatcher.CurrentDispatcher.Invoke(static () => { }, DispatcherPriority.ApplicationIdle,
        CancellationToken.None, TimeSpan.FromSeconds(5));

    private static void Require(bool condition, string message)
    {
        if (!condition) throw new InvalidOperationException(message);
    }
}

public partial class TypedFormValidationView : UserControl
{
    public TypedFormValidationView() => InitializeComponent();
}

public partial class TypedValidationLifetimeView : UserControl
{
    public TypedValidationLifetimeView() => InitializeComponent();
}

public sealed class ValidationLifetimeModel : INotifyDataErrorInfo
{
    private readonly int dispatcherThread = Environment.CurrentManagedThreadId;
    private object?[] errors = [];
    private object?[] otherErrors = [];
    private int offDispatcherReads;

    public string Email => "sample@example.invalid";
    public string Other => "";
    public string Trigger => "";
    public bool HasErrors => errors.Length != 0 || otherErrors.Length != 0;
    internal int Reads { get; private set; }
    internal Action<string>? AfterRead { get; set; }
    internal int OffDispatcherReads => Volatile.Read(ref offDispatcherReads);
    internal int Subscribers => ErrorsChanged?.GetInvocationList().Length ?? 0;

    public event EventHandler<DataErrorsChangedEventArgs>? ErrorsChanged;

    public IEnumerable GetErrors(string? propertyName)
    {
        if (Environment.CurrentManagedThreadId != dispatcherThread)
        {
            Interlocked.Increment(ref offDispatcherReads);
            throw new InvalidOperationException("Validation was read off the view's dispatcher.");
        }
        if (propertyName == nameof(Email))
        {
            Reads++;
            AfterRead?.Invoke(propertyName);
            return errors;
        }
        if (propertyName == nameof(Other))
        {
            AfterRead?.Invoke(propertyName);
            return otherErrors;
        }
        if (propertyName == nameof(Trigger))
            AfterRead?.Invoke(propertyName);
        return Array.Empty<object>();
    }

    internal void Store(params object?[] entries) => errors = entries;
    internal void StoreOther(string error) => otherErrors = [error];
    internal void Raise(string? name) => ErrorsChanged?.Invoke(this, new DataErrorsChangedEventArgs(name));
}
