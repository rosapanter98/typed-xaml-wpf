using System;
using System.ComponentModel;
using System.Text.Json;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Data;
using System.Windows.Input;
using System.Windows.Threading;

namespace ExpressionProbe;

public partial class ProbeView : System.Windows.Controls.UserControl
{
    public ProbeView() => InitializeComponent();

    [STAThread]
    private static void Main(string[] args)
    {
        var active = args switch
        {
            ["selective"] => true,
            ["ordinary"] => false,
            _ => throw new ArgumentException("Pass the expected notification behavior.")
        };
        var focus = Keyboard.FocusedElement;
        var model = new Reading();
        var view = new ProbeView { DataContext = model };
        Check("10");
        if (BindingOperations.IsDataBound(view.Display, TextBlock.TextProperty))
            throw new InvalidOperationException("The branch probe requires a direct expression.");

        // Change both hidden branches. Switching must always reveal the latest value.
        model.Reads = 0;
        model.Frozen = 31;
        Check("10");
        var hiddenFrozen = model.Reads;
        model.IsLive = false;
        Check("31");
        model.Reads = 0;
        model.Latest = 42;
        Check("31");
        var hiddenLatest = model.Reads;
        model.IsLive = true;
        Check("42");
        model.Latest = 53;
        Check("53");
        if ((hiddenFrozen == 0) != active || (hiddenLatest == 0) != active)
            throw new InvalidOperationException(
                $"Expected {args[0]} notification behavior, observed {hiddenFrozen} and {hiddenLatest} inactive getter reads.");
        if (Keyboard.FocusedElement != focus || PresentationSource.FromVisual(view) is not null)
            throw new InvalidOperationException("The expression probe must stay detached.");
        Console.WriteLine(JsonSerializer.Serialize(new { Mode = args[0], hiddenFrozen, hiddenLatest }));

        void Check(string expected)
        {
            view.Dispatcher.Invoke(static () => { }, DispatcherPriority.ContextIdle);
            if (view.Display.Text != expected)
                throw new InvalidOperationException($"Displayed '{view.Display.Text}', expected '{expected}'.");
        }
    }
}

public sealed class Reading : INotifyPropertyChanged
{
    internal int Reads;
    private bool live = true;
    private int latest = 10, frozen = 20;
    public bool IsLive
    {
        get { Reads++; return live; }
        set { live = value; PropertyChanged?.Invoke(this, new PropertyChangedEventArgs(nameof(IsLive))); }
    }
    public int Latest
    {
        get { Reads++; return latest; }
        set { latest = value; PropertyChanged?.Invoke(this, new PropertyChangedEventArgs(nameof(Latest))); }
    }
    public int Frozen
    {
        get { Reads++; return frozen; }
        set { frozen = value; PropertyChanged?.Invoke(this, new PropertyChangedEventArgs(nameof(Frozen))); }
    }
    public event PropertyChangedEventHandler? PropertyChanged;
}
