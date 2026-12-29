using System.ComponentModel;
using System.Globalization;
using System.Runtime.InteropServices;
using System.Text;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Data;
using System.Windows.Input;
using System.Windows.Threading;
using EquipmentCheckout.Data;
using EquipmentCheckout.Views;
using Microsoft.EntityFrameworkCore;

namespace EquipmentCheckout.Verification;

public partial class StockDelayedCompositionProbes : UserControl
{
    public StockDelayedCompositionProbes() => InitializeComponent();
}

public partial class CompiledDelayedCompositionProbes : UserControl
{
    public CompiledDelayedCompositionProbes() => InitializeComponent();
}

public static class TsfCheckoutSmoke
{
    private const uint ReadWriteSync = 0x7;

    internal static int Run(bool stock, bool delayed)
    {
        Console.OutputEncoding = Encoding.UTF8;
        var app = new Application { ShutdownMode = ShutdownMode.OnExplicitShutdown };
        app.Resources.MergedDictionaries.Add(new ResourceDictionary
        {
            Source = new Uri("/EquipmentCheckout;component/Views/Theme.xaml", UriKind.Relative)
        });

        string name = stock ? "stock" : "compiled";
        UserControl view = (stock, delayed) switch
        {
            (true, true) => new StockDelayedCompositionProbes(),
            (false, true) => new CompiledDelayedCompositionProbes(),
            (true, false) => new StockEditor(),
            _ => new CompiledEditor()
        };
        var window = new Window { Content = view, Width = 420, Height = 650, ShowInTaskbar = false };

        app.Dispatcher.InvokeAsync(async () =>
        {
            bool passed = false;
            ITfThreadMgr? manager = null;
            bool activated = false;
            try
            {
                window.Show();
                var first = AppSmoke.Named<TextBox>(view, delayed ? "DelayedCompositionField" : "EquipmentField");
                Focus(first);

                Check(TF_GetThreadMgr(out manager), "finding the current thread manager");
                Require(manager is not null, "No native thread manager for the focused TextBox.");
                Check(manager!.Activate(out uint client), "activating the app-owned TSF client");
                activated = true;

                if (delayed)
                    await VerifyDelayedCompositionAsync(manager, client, view, name);
                else
                    VerifyCheckoutComposition(manager, client, view, name);
                passed = true;
            }
            catch (Exception error)
            {
                Console.Error.WriteLine(error);
            }
            finally
            {
                if (activated) manager!.Deactivate();
                window.Close();
                app.Shutdown(passed ? 0 : 1);
            }
        }, DispatcherPriority.ApplicationIdle);
        return app.Run();
    }

    private static void VerifyCheckoutComposition(ITfThreadMgr manager, uint client, UserControl view, string name)
    {
        var model = new CheckoutViewModel(new CheckoutRepository(new DbContextOptions<CheckoutDb>()));
        model.Draft.Equipment = "Meter";
        model.Draft.Quantity = 4;
        view.DataContext = model;
        var equipment = AppSmoke.Named<TextBox>(view, "EquipmentField");
        VerifyComposition(manager, client, equipment, model.Draft, nameof(CheckoutDraft.Equipment),
            () => model.Draft.Equipment, interim: "か", final: "機材", scenario: $"{name} text commit");
        VerifyComposition(manager, client, equipment, model.Draft, nameof(CheckoutDraft.Equipment),
            () => model.Draft.Equipment, interim: "取り消し", final: "機材", scenario: $"{name} restore before end");
        var quantity = AppSmoke.Named<TextBox>(view, "QuantityField");
        VerifyComposition(manager, client, quantity, model.Draft, nameof(CheckoutDraft.Quantity),
            () => model.Draft.Quantity.ToString(CultureInfo.InvariantCulture), interim: "じゅうに", final: "12",
            scenario: $"{name} numeric commit");
        VerifyDraftReplacement(manager, client, equipment, model, name);
    }

    private static void VerifyComposition(ITfThreadMgr manager, uint client, TextBox editor,
        CheckoutDraft draft, string propertyName, Func<string> readSource, string interim, string final, string scenario)
    {
        Focus(editor);
        string original = readSource();
        Require(editor.Text == original, $"{scenario}: the editor loaded the source value.");
        editor.SelectAll();
        HeadlessWindow.Pump();

        var events = new List<RoutedEvent>();
        var writes = new List<string>();
        TextCompositionEventHandler record = (_, args) => events.Add(args.RoutedEvent);
        PropertyChangedEventHandler sourceChanged = (_, args) =>
        {
            if (args.PropertyName == propertyName) writes.Add(readSource());
        };
        editor.AddHandler(TextCompositionManager.PreviewTextInputStartEvent, record, true);
        editor.AddHandler(TextCompositionManager.PreviewTextInputUpdateEvent, record, true);
        editor.AddHandler(TextCompositionManager.PreviewTextInputEvent, record, true);
        draft.PropertyChanged += sourceChanged;
        try
        {
            var context = GetFocusedContext(manager);

            ITfComposition? composition = null;
            Edit(context, client, cookie =>
            {
                composition = BeginComposition(context, cookie, original, out _);
                ApplyText(composition, cookie, interim);
            });
            HeadlessWindow.Pump();
            Require(editor.Text == interim && readSource() == original && writes.Count == 0 &&
                !Validation.GetHasError(editor) && events.Contains(TextCompositionManager.PreviewTextInputStartEvent),
                $"{scenario}: native preedit must display without writing or validating the source.");

            Edit(context, client, cookie => ApplyText(composition!, cookie, final));
            HeadlessWindow.Pump();
            Require(editor.Text == final && readSource() == original && writes.Count == 0 &&
                !Validation.GetHasError(editor) && events.Contains(TextCompositionManager.PreviewTextInputUpdateEvent),
                $"{scenario}: an updated native preedit is still deferred.");

            Edit(context, client, cookie => Check(composition!.EndComposition(cookie), "ending the native composition"));
            HeadlessWindow.Pump();
            Require(editor.Text == final && readSource() == final && !Validation.GetHasError(editor) &&
                events.Count(item => item == TextCompositionManager.PreviewTextInputEvent) == 1,
                $"{scenario}: ending the composition completes the text on the current binding.");
            Require(final == original ? writes.Count == 0 : writes.SequenceEqual([final]),
                $"{scenario}: no interim value is committed and the source changes at most once.");
            Console.WriteLine($"PASS  {scenario}: {original} → {interim} → {final}, source changes={writes.Count}");
        }
        finally
        {
            draft.PropertyChanged -= sourceChanged;
            editor.RemoveHandler(TextCompositionManager.PreviewTextInputStartEvent, record);
            editor.RemoveHandler(TextCompositionManager.PreviewTextInputUpdateEvent, record);
            editor.RemoveHandler(TextCompositionManager.PreviewTextInputEvent, record);
        }
    }

    private static void VerifyDraftReplacement(ITfThreadMgr manager, uint client, TextBox editor,
        CheckoutViewModel model, string name)
    {
        Focus(editor);
        var retired = model.Draft;
        string previous = retired.Equipment;
        editor.SelectAll();
        HeadlessWindow.Pump();
        var context = GetFocusedContext(manager);
        ITfComposition? composition = null;
        CompositionSink? sink = null;
        Edit(context, client, cookie =>
        {
            composition = BeginComposition(context, cookie, previous, out sink);
            ApplyText(composition, cookie, "いま");
        });
        HeadlessWindow.Pump();
        Require(editor.Text == "いま" && retired.Equipment == previous,
            "The first draft's preedit must be visible and deferred.");

        model.Selection = new Checkout(9001, "Camera", "Lena", 2, false);
        HeadlessWindow.Pump();
        if (!sink!.Terminated)
        {
            Edit(context, client, cookie => Check(composition!.EndComposition(cookie), "ending the replaced composition"));
            HeadlessWindow.Pump();
        }
        Require(!ReferenceEquals(model.Draft, retired) && retired.Equipment == previous &&
            model.Draft.Equipment == "Camera" && editor.Text == "Camera",
            "Replacing the draft settles on the replacement's text without committing preedit to either draft.");
        AppSmoke.SetText(editor, "Updated camera");
        Require(retired.Equipment == previous && model.Draft.Equipment == "Updated camera",
            "Subsequent text edits write to the replacement draft only.");
        Console.WriteLine($"PASS  {name} draft replacement during composition");
    }

    private static async Task VerifyDelayedCompositionAsync(ITfThreadMgr manager, uint client, UserControl view, string name)
    {
        const string seed = "Original reservation";
        const string completed = "機材";
        const string discarded = "仮予約";
        var retired = new ProbeLeaf { Query = seed };
        var model = new ProbeModel { Leaf = retired };
        view.DataContext = model;
        var editor = AppSmoke.Named<TextBox>(view, "DelayedCompositionField");
        Focus(editor);

        var binding = editor.GetBindingExpression(TextBox.TextProperty) ??
            throw new InvalidOperationException("The delayed TextBox has no WPF BindingExpression.");
        int delay = binding.ParentBinding.Delay;
        Require(delay == 350 && binding.Status == BindingStatus.Active && editor.Text == seed,
            $"{name}: the delayed editor is bound to the original draft.");
        var retiredWrites = new List<string>();
        retired.PropertyChanged += (_, args) =>
        {
            if (args.PropertyName == nameof(ProbeLeaf.Query)) retiredWrites.Add(retired.Query);
        };

        var context = GetFocusedContext(manager);
        var composition = Start("き");
        await WaitPastDelayAsync();
        Require(editor.Text == "き" && retired.Query == seed && retiredWrites.Count == 0,
            $"{name}: even after the configured delay, native preedit stays in the target.");

        Edit(context, client, cookie => ApplyText(composition, cookie, completed));
        HeadlessWindow.Pump();
        Edit(context, client, cookie => Check(composition.EndComposition(cookie), "ending the delayed composition"));
        if (!binding.IsDirty) HeadlessWindow.Pump();
        Require(binding.IsDirty && editor.Text == completed && retiredWrites.Count == 0,
            $"{name}: finishing native composition leaves the binding's delayed write pending.");
        await WaitPastDelayAsync();
        Require(!binding.IsDirty && retired.Query == completed && retiredWrites.SequenceEqual([completed]),
            $"{name}: the delayed binding commits the completed text once.");

        var replacement = new ProbeLeaf { Query = "Replacement reservation" };
        var activeWrites = new List<string>();
        replacement.PropertyChanged += (_, args) =>
        {
            if (args.PropertyName == nameof(ProbeLeaf.Query)) activeWrites.Add(replacement.Query);
        };

        composition = Start(discarded);
        Edit(context, client, cookie => Check(composition.EndComposition(cookie), "ending the composition before draft replacement"));
        if (!binding.IsDirty) HeadlessWindow.Pump();
        Require(binding.IsDirty && editor.Text == discarded && retiredWrites.SequenceEqual([completed]),
            $"{name}: the old draft still has a delayed write when selection changes.");
        model.Leaf = replacement;
        await WaitPastDelayAsync();
        Require(editor.Text == "Replacement reservation" && replacement.Query == "Replacement reservation" &&
            retired.Query == completed && retiredWrites.SequenceEqual([completed]) && activeWrites.Count == 0,
            $"{name}: the displaced pending edit reaches neither draft.");

        const string later = "Revised reservation";
        AppSmoke.SetText(editor, later);
        await WaitPastDelayAsync();
        Require(activeWrites.SequenceEqual([later]) && retiredWrites.SequenceEqual([completed]),
            $"{name}: the delayed binding still writes to the new draft only.");
        Console.WriteLine($"PASS  {name} delayed composition: held preedit, one commit, and no stale draft write");

        ITfComposition Start(string text)
        {
            string selected = editor.Text;
            editor.SelectAll();
            HeadlessWindow.Pump();
            ITfComposition? result = null;
            Edit(context, client, cookie =>
            {
                result = BeginComposition(context, cookie, selected, out _);
                ApplyText(result, cookie, text);
            });
            HeadlessWindow.Pump();
            return result!;
        }

        async Task WaitPastDelayAsync()
        {
            await Task.Delay(delay + 150);
            HeadlessWindow.Pump();
        }
    }

    private static ITfContext GetFocusedContext(ITfThreadMgr manager)
    {
        Check(manager.GetFocus(out var document), "finding the focused document manager");
        if (document is null) throw new InvalidOperationException("No native TSF document for the focused TextBox.");
        Check(document.GetTop(out var context), "finding the focused edit context");
        return context ?? throw new InvalidOperationException("No native TSF edit context for the focused TextBox.");
    }

    private static void Focus(TextBox editor)
    {
        Keyboard.Focus(editor);
        HeadlessWindow.Pump();
        Require(editor.IsKeyboardFocused, "No keyboard focus in the test editor.");
    }

    private static ITfComposition BeginComposition(ITfContext context, int cookie, string expectedText, out CompositionSink sink)
    {
        Check(context.GetSelection(cookie, uint.MaxValue, 1, out var selection, out uint fetched),
            "reading the focused editor selection");
        Require(fetched == 1 && selection.Range != IntPtr.Zero, "The selected text must have its own TSF range.");
        try
        {
            var selected = (ITfRange)Marshal.GetTypedObjectForIUnknown(selection.Range, typeof(ITfRange));
            int capacity = expectedText.Length + 1;
            var buffer = Marshal.AllocHGlobal(capacity * sizeof(char));
            try
            {
                Check(selected.GetText(cookie, 0, buffer, (uint)capacity, out uint count),
                    "reading text from the focused native store");
                Require(count <= capacity, "TSF returned more text than the selection buffer can hold.");
                // GetText reports a character count and does not promise a trailing null.
                var actual = Marshal.PtrToStringUni(buffer, (int)count);
                Require(actual == expectedText,
                    $"Expected TSF selection '{expectedText}', but the focused text store selected '{actual}'.");
            }
            finally { Marshal.FreeHGlobal(buffer); }
            sink = new CompositionSink();
            var sinkPointer = Marshal.GetComInterfaceForObject(sink, typeof(ITfCompositionSink));
            try
            {
                Check(((ITfContextComposition)context).StartComposition(cookie, selection.Range, sinkPointer, out var handle),
                    "starting a native composition");
                Require(handle != IntPtr.Zero, "The focused WPF store must accept the composition.");
                try { return (ITfComposition)Marshal.GetTypedObjectForIUnknown(handle, typeof(ITfComposition)); }
                finally { Marshal.Release(handle); }
            }
            finally { Marshal.Release(sinkPointer); }
        }
        finally { Marshal.Release(selection.Range); }
    }

    private static void ApplyText(ITfComposition composition, int cookie, string text)
    {
        Check(composition.GetRange(out var range), "getting the active composition range");
        Check(range!.SetText(cookie, 0, text, text.Length), "updating the active composition range");
    }

    private static void Edit(ITfContext context, uint client, Action<int> action)
    {
        var callback = new EditSession(action);
        Check(context.RequestEditSession(client, callback, ReadWriteSync, out int sessionResult), "requesting a native edit lock");
        if (callback.Error is { } error) throw error;
        Check(sessionResult, "running the native edit session");
    }

    private static void Check(int result, string action)
    {
        if (result < 0)
            throw new InvalidOperationException($"TSF failed while {action} (0x{result:X8}).");
    }

    private static void Require(bool accepted, string message)
    {
        if (!accepted)
            throw new InvalidOperationException(message);
    }

    // The declarations include the earlier slots required by each native COM interface.
    [DllImport("msctf.dll")]
    private static extern int TF_GetThreadMgr([MarshalAs(UnmanagedType.Interface)] out ITfThreadMgr? threadManager);

    [ComVisible(true)]
    private sealed class EditSession(Action<int> action) : ITfEditSession
    {
        internal Exception? Error { get; private set; }

        public int DoEditSession(int cookie)
        {
            try { action(cookie); return 0; }
            catch (Exception error)
            {
                Error = error;
                return error.HResult;
            }
        }
    }

    [ComVisible(true), Guid("AA80E803-2021-11D2-93E0-0060B067B86E"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
    public interface ITfEditSession
    {
        [PreserveSig] int DoEditSession(int cookie);
    }

    [ComImport, Guid("AA80E801-2021-11D2-93E0-0060B067B86E"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
    private interface ITfThreadMgr
    {
        [PreserveSig] int Activate(out uint clientId);
        [PreserveSig] int Deactivate();
        [PreserveSig] int CreateDocumentMgr(out ITfDocumentMgr? document);
        [PreserveSig] int EnumDocumentMgrs(out IntPtr enumeration);
        [PreserveSig] int GetFocus(out ITfDocumentMgr? document);
    }

    [ComImport, Guid("AA80E7F4-2021-11D2-93E0-0060B067B86E"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
    private interface ITfDocumentMgr
    {
        [PreserveSig] int CreateContext(uint clientId, uint flags, IntPtr owner, out ITfContext? context, out int cookie);
        [PreserveSig] int Push(ITfContext context);
        [PreserveSig] int Pop(uint flags);
        [PreserveSig] int GetTop(out ITfContext? context);
    }

    [ComImport, Guid("AA80E7FD-2021-11D2-93E0-0060B067B86E"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
    private interface ITfContext
    {
        [PreserveSig] int RequestEditSession(uint clientId, ITfEditSession session, uint flags, out int sessionResult);
        [PreserveSig] int InWriteSession(uint clientId, out int inWriteSession);
        [PreserveSig] int GetSelection(int cookie, uint index, uint count, out Selection selection, out uint fetched);
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct Selection
    {
        public IntPtr Range;
        public int ActiveEnd;
        public int InterimCharacter;
    }

    [ComVisible(true), Guid("A781718C-579A-4B15-A280-32B8577ACC5E"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
    public interface ITfCompositionSink
    {
        [PreserveSig] int OnCompositionTerminated(int cookie, IntPtr composition);
    }

    [ComVisible(true)]
    private sealed class CompositionSink : ITfCompositionSink
    {
        internal bool Terminated { get; private set; }

        public int OnCompositionTerminated(int cookie, IntPtr composition)
        {
            Terminated = true;
            return 0;
        }
    }

    [ComImport, Guid("D40C8AAE-AC92-4FC7-9A11-0EE0E23AA39B"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
    private interface ITfContextComposition
    {
        [PreserveSig] int StartComposition(int cookie, IntPtr range, IntPtr sink, out IntPtr composition);
    }

    [ComImport, Guid("20168D64-5A8F-4A5A-B7BD-CFA29F4D0FD9"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
    private interface ITfComposition
    {
        [PreserveSig] int GetRange(out ITfRange? range);
        [PreserveSig] int ShiftStart(int cookie, ITfRange range);
        [PreserveSig] int ShiftEnd(int cookie, ITfRange range);
        [PreserveSig] int EndComposition(int cookie);
    }

    [ComImport, Guid("AA80E7FF-2021-11D2-93E0-0060B067B86E"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
    private interface ITfRange
    {
        [PreserveSig] int GetText(int cookie, uint flags, IntPtr buffer, uint capacity, out uint count);
        [PreserveSig] int SetText(int cookie, uint flags, [MarshalAs(UnmanagedType.LPWStr)] string text, int length);
    }
}
