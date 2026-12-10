using System.IO;
using System.Text.Json;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Threading;

namespace HotReloadProbe;

public partial class ProbeView : UserControl
{
    public ProbeView() => InitializeComponent();
}

internal static class Program
{
    [STAThread]
    private static void Main()
    {
        var root = Environment.GetEnvironmentVariable("TYPED_XAML_WATCH_OUTPUT") ?? throw new InvalidOperationException("Probe output is required.");
        var focus = Keyboard.FocusedElement;
        var model = new Model();
        var instance = Guid.NewGuid();
        var view = new ProbeView { DataContext = model };
        var stock = (TextBlock)view.FindName("Stock");
        var typed = (TextBlock)view.FindName("Typed");
        var expression = (TextBlock)view.FindName("Expression");
        var typedPath = typed.GetBindingExpression(TextBlock.TextProperty)?.ParentBinding.Path;
        if (stock.GetBindingExpression(TextBlock.TextProperty)?.ParentBinding.Path.Path != nameof(Model.Caption) ||
            typedPath?.Path != "(0)" || typedPath.PathParameters.Count != 1)
            throw new InvalidOperationException("Expected stock and generated property accessors.");

        string? previous = null;
        var timer = new DispatcherTimer(DispatcherPriority.ApplicationIdle) { Interval = TimeSpan.FromMilliseconds(125) };
        timer.Tick += (_, _) =>
        {
            if (File.Exists(Path.Combine(root, "stop")))
            {
                timer.Stop();
                Dispatcher.CurrentDispatcher.InvokeShutdown();
                return;
            }
            model.Refresh();
            if (!ReferenceEquals(focus, Keyboard.FocusedElement) || PresentationSource.FromVisual(view) is not null)
                throw new InvalidOperationException("Probe must stay detached without moving focus.");
            var entry = JsonSerializer.Serialize(new
            {
                Pid = Environment.ProcessId, Instance = instance, Caption = model.Caption, Stock = stock.Text,
                Typed = typed.Text, Expression = expression.Text,
                GetterExists = model.GetType().GetProperty("ReloadedCaption") is not null
            });
            if (entry != previous)
            {
                File.AppendAllText(Path.Combine(root, "states.jsonl"), entry + Environment.NewLine);
                previous = entry;
            }
        };
        timer.Start();
        Dispatcher.Run();
    }
}
