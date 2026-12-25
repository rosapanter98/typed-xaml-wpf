using System.Windows;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using CommunityToolkit.Mvvm.ComponentModel;

namespace EquipmentCheckout.Verification;

public sealed class PopupProbeDraft(string label, int initialQuantity) : ObservableObject
{
    private bool returned;
    private bool menuOpen;
    private bool popupOpen;
    private int quantity = initialQuantity;

    public string Label { get; } = label;
    public bool Returned { get => returned; set => SetProperty(ref returned, value); }
    public bool MenuOpen { get => menuOpen; set => SetProperty(ref menuOpen, value); }
    public bool PopupOpen { get => popupOpen; set => SetProperty(ref popupOpen, value); }
    public int Quantity { get => quantity; set => SetProperty(ref quantity, value); }
}

public sealed class PopupProbeModel : ObservableObject
{
    private PopupProbeDraft second = new("Second checkout", 9);

    public PopupProbeDraft First { get; } = new("First checkout", 3);
    public PopupProbeDraft Second { get => second; set => SetProperty(ref second, value); }
}

public partial class StockPopupProbes : UserControl
{
    public StockPopupProbes() => InitializeComponent();
}

public partial class CompiledPopupProbes : UserControl
{
    public CompiledPopupProbes() => InitializeComponent();
}

internal static class PopupLifecycleSmoke
{
    internal static int Run()
    {
        var app = new Application { ShutdownMode = ShutdownMode.OnExplicitShutdown };
        app.Dispatcher.InvokeAsync(async () =>
        {
            var failures = new List<string>();
            string[]? stockNames = null;
            foreach (bool stock in new[] { true, false })
            {
                string variant = stock ? "stock" : "compiled";
                try
                {
                    var names = await ExerciseAsync(stock);
                    if (stock)
                        stockNames = names;
                    else if (stockNames is not null)
                        Require(names.SequenceEqual(stockNames),
                            $"Open popup and menu ElementName results differ. Stock [{string.Join(", ", stockNames)}], compiled [{string.Join(", ", names)}].");
                    Console.WriteLine($"{variant}: open-popup name resolution {string.Join(", ", names)}");
                    Console.WriteLine($"{variant}: native menu and popup reopen, placement change, and draft replacement passed.");
                }
                catch (Exception error)
                {
                    failures.Add($"{variant}: {error}");
                }
            }

#if CHECKOUT_VERIFY_GRID34
            try { GridEditor34Probe.VerifyCalendarPopup(); }
            catch (Exception error) { failures.Add($"DataGrid calendar: {error}"); }
#endif
            foreach (string failure in failures)
                Console.Error.WriteLine(failure);
            app.Shutdown(failures.Count == 0 ? 0 : 1);
        });
        return app.Run();
    }

    private static async Task<string[]> ExerciseAsync(bool stock)
    {
        var model = new PopupProbeModel();
        UserControl view = stock ? new StockPopupProbes() : new CompiledPopupProbes();
        view.DataContext = model;
        var window = new Window { Content = view, Width = 420, Height = 280, ShowInTaskbar = false, ShowActivated = false };
        var first = AppSmoke.Named<Button>(view, "First");
        var second = AppSmoke.Named<Button>(view, "Second");
        var menu = first.ContextMenu;
        var popup = AppSmoke.Named<Popup>(view, "QuantityPopup");
        var editor = AppSmoke.Named<TextBox>(view, "Quantity");
        var item = (MenuItem)menu.Items[0];
        var inside = AppSmoke.Named<CheckBox>(view, "InsideCheck");
        var outside = AppSmoke.Named<CheckBox>(view, "OutsideCheck");
        var observedNames = new List<string>();
        window.Show();

        try
        {
            HeadlessWindow.Pump();
            Require(ReferenceEquals(popup.PlacementTarget, first), "The native ElementName bridge selects the first button.");
            await OpenAsync(first, menu, popup, item, editor, view);
            AssertValues(model.First);
            CaptureNames();
            inside.SetCurrentValue(ToggleButton.IsCheckedProperty, false);
            outside.SetCurrentValue(ToggleButton.IsCheckedProperty, false);
            HeadlessWindow.Pump();
            CaptureNames();
            item.SetCurrentValue(MenuItem.IsCheckedProperty, true);
            AppSmoke.SetText(editor, "7");
            Require(model.First.Returned && model.First.Quantity == 7 &&
                !model.Second.Returned && model.Second.Quantity == 9, "Both windows write the first draft only.");
            await CloseAsync(menu, popup, item, editor);

            await OpenAsync(second, menu, popup, item, editor, view);
            AssertValues(model.Second);
            CaptureNames();
            AppSmoke.SetText(editor, "12");
            Require(model.Second.Quantity == 12 && model.First.Quantity == 7, "Reopening on a new anchor writes its own draft.");

            var retired = model.Second;
            model.Second = new PopupProbeDraft("Replacement checkout", 15)
            {
                Returned = true, MenuOpen = true, PopupOpen = true
            };
            HeadlessWindow.Pump();
            AssertValues(model.Second);
            item.SetCurrentValue(MenuItem.IsCheckedProperty, false);
            AppSmoke.SetText(editor, "16");
            Require(!model.Second.Returned && model.Second.Quantity == 16 &&
                retired.Quantity == 12 && !retired.Returned, "A live anchor context replacement does not retain the old draft.");
            await CloseAsync(menu, popup, item, editor);

            for (int i = 0; i < 6; i++)
            {
                bool useFirst = i % 2 == 0;
                await OpenAsync(useFirst ? first : second, menu, popup, item, editor, view);
                AssertValues(useFirst ? model.First : model.Second);
                await CloseAsync(menu, popup, item, editor);
            }
        }
        finally
        {
            menu.SetCurrentValue(ContextMenu.IsOpenProperty, false);
            popup.SetCurrentValue(Popup.IsOpenProperty, false);
            window.Close();
        }

        return observedNames.ToArray();

        void CaptureNames()
        {
            var fromInside = AppSmoke.Named<TextBlock>(view, "InsideStatus").Text;
            var fromOutside = AppSmoke.Named<TextBlock>(view, "OutsideStatus").Text;
            var fromPeer = AppSmoke.Named<TextBlock>(view, "PeerStatus").Text;
            Require(fromInside == inside.IsChecked.ToString() && fromPeer == inside.IsChecked.ToString() &&
                fromOutside == outside.IsChecked.ToString(),
                $"The open Popup observes named controls on both sides of its native window: {fromInside}/{fromOutside}/{fromPeer}.");
            observedNames.Add($"{fromInside}/{fromOutside}/{fromPeer}/{((MenuItem)menu.Items[1]).Header}/{((MenuItem)menu.Items[2]).Header}");
        }

        void AssertValues(PopupProbeDraft target)
        {
            Require(Equals(item.Header, target.Label) && item.IsChecked == target.Returned &&
                editor.Text == target.Quantity.ToString(), "Menu and popup read the current placement target.");
        }
    }

    private static async Task OpenAsync(Button target, ContextMenu menu, Popup popup, MenuItem item, TextBox editor, UserControl owner)
    {
        menu.PlacementTarget = target;
        popup.SetCurrentValue(Popup.PlacementTargetProperty, target);
        var draft = (PopupProbeDraft)target.DataContext;
        draft.MenuOpen = true;
        draft.PopupOpen = true;
        var ownerSource = PresentationSource.FromVisual(owner);
        await WaitForAsync(() => PresentationSource.FromVisual(item) is { } menuSource && menuSource != ownerSource &&
            PresentationSource.FromVisual(editor) is { } popupSource && popupSource != ownerSource,
            "The menu and popup must attach native presentation sources separate from the parent window.");
        HeadlessWindow.Pump();
    }

    private static async Task CloseAsync(ContextMenu menu, Popup popup, MenuItem item, TextBox editor)
    {
        var draft = (PopupProbeDraft)menu.DataContext;
        menu.SetCurrentValue(ContextMenu.IsOpenProperty, false);
        popup.SetCurrentValue(Popup.IsOpenProperty, false);
        await WaitForAsync(() => PresentationSource.FromVisual(item) is null && PresentationSource.FromVisual(editor) is null,
            "Closing must detach both popup presentation sources.");
        Require(!draft.MenuOpen && !draft.PopupOpen, "Closing each native window writes back to its open-state binding.");
    }

    private static async Task WaitForAsync(Func<bool> condition, string message)
    {
        for (int attempt = 0; attempt < 100 && !condition(); attempt++)
            await Task.Delay(20);
        Require(condition(), message);
    }

    private static void Require(bool accepted, string message)
    {
        if (!accepted)
            throw new InvalidOperationException(message);
    }
}
