using System.Reflection;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Interop;
using System.Windows.Media;
using System.Windows.Threading;

internal static class Program
{
    [STAThread]
    public static void Main(string[] args)
    {
        var assembly = Assembly.LoadFrom(args[0]);
        var project = assembly.GetName().Name;
        if (args.Length == 3)
        {
            var view = assembly.GetType($"{project}.{args[1]}", throwOnError: true)!;
            view.GetMethod("Verify")!.Invoke(null, [args[2] == "repaired"]);
            return;
        }

        var application = new Application { ShutdownMode = ShutdownMode.OnExplicitShutdown };

        var windowType = assembly.GetType($"{project}.MainWindow", throwOnError: true)!;
        var window = (Window)Activator.CreateInstance(windowType)!;
        try
        {
            if (args is [_, "checkout"])
            {
                VerifyCheckout(window);
                return;
            }
            var model = window.DataContext;
            var toolkit = project == "CheckoutDemo";
            var name = model.GetType().GetProperty(toolkit ? "EditorTitle" : "Name")!;
            var panel = (StackPanel)window.Content;
            var editor = (TextBox)panel.Children[0];
            var label = (TextBlock)panel.Children[1];
            Pump();

            var binding = editor.GetBindingExpression(TextBox.TextProperty)?.ParentBinding;
            var initial = toolkit ? "Items ready" : "Enter a name";
            if (window.IsVisible || label.Text != initial || binding?.Path.Path != "(0)")
                throw new InvalidOperationException("The detached quickstart did not start with a compiled Name binding and its empty label.");

            editor.SetCurrentValue(TextBox.TextProperty, "Name from the view");
            Pump();
            if (!Equals(name.GetValue(model), "Name from the view") || label.Text != (toolkit ? initial : "Ready"))
                throw new InvalidOperationException("Editing the text did not write back to Name and refresh the label.");

            name.SetValue(model, "");
            Pump();
            if (editor.Text != "" || label.Text != initial)
                throw new InvalidOperationException("Changing Name did not refresh the text and label.");

            if (toolkit)
            {
                var button = (Button)panel.Children[2];
                if (!button.IsEnabled || button.Command?.CanExecute(null) != true)
                    throw new InvalidOperationException("The generated Clear command was unavailable.");
                button.Command.Execute(null);
                Pump();
                if (label.Text != "No items" || button.IsEnabled || button.Command.CanExecute(null))
                    throw new InvalidOperationException("Clear must update the conditional label and disable itself.");
            }
            Console.WriteLine("Detached typed edit, writeback, and conditional label passed.");
        }
        finally
        {
            window.Close();
            application.Shutdown();
        }
    }

    private static void VerifyCheckout(Window window)
    {
        var search = (TextBox)window.FindName("SearchBox");
        var escape = window.InputBindings.OfType<KeyBinding>().Single(k => k.Key == Key.Escape);
        var root = (FrameworkElement)window.Content;
        window.Content = null;
        root.DataContext = window.DataContext;
        using var host = new HwndSource(new HwndSourceParameters("Checkout example")
        {
            WindowStyle = 0, Width = 520, Height = 340
        }) { RootVisual = root };

        var clear = Descendants(root).OfType<Button>().Single(b => Equals(b.Content, "Clear"));
        void Check(string text, bool canClear)
        {
            Pump();
            if (!Descendants(root).OfType<TextBlock>().Any(t => t.Text == text) ||
                clear.IsEnabled != canClear || escape.Command?.CanExecute(null) != canClear)
                throw new InvalidOperationException($"Expected '{text}' with Clear enabled={canClear}.");
        }

        Check("Showing 3 of 3 loans", false);
        search.SetCurrentValue(TextBox.TextProperty, "Ada");
        // Let the documented debounce deliver the edit. A forced UpdateSource would mask a broken trigger.
        var frame = new DispatcherFrame();
        var timeout = new DispatcherTimer { Interval = TimeSpan.FromSeconds(5) };
        timeout.Tick += (_, _) => frame.Continue = false;
        void StopWaiting(object sender, DependencyPropertyChangedEventArgs e) => frame.Continue = false;
        clear.IsEnabledChanged += StopWaiting;
        timeout.Start();
        try
        {
            if (!clear.IsEnabled) Dispatcher.PushFrame(frame);
        }
        finally
        {
            timeout.Stop();
            clear.IsEnabledChanged -= StopWaiting;
        }
        Check("Showing 1 of 3 loans", true);
        var action = Descendants(root).OfType<Button>().Single(b => Equals(b.Content, "Return"));
        if (!action.IsEnabled || action.Command?.CanExecute(action.CommandParameter) != true)
            throw new InvalidOperationException("The matching loan cannot be returned.");
        action.Command.Execute(action.CommandParameter);
        Check("Showing 0 of 2 loans", true);
        escape.Command.Execute(null);
        Check("Showing 2 of 2 loans", false);
        Console.WriteLine("Checkout search, return and Escape passed.");
    }

    private static IEnumerable<DependencyObject> Descendants(DependencyObject root)
    {
        for (var i = 0; i < VisualTreeHelper.GetChildrenCount(root); i++)
        {
            var child = VisualTreeHelper.GetChild(root, i);
            yield return child;
            foreach (var descendant in Descendants(child)) yield return descendant;
        }
    }

    private static void Pump() =>
        Dispatcher.CurrentDispatcher.Invoke(static () => { }, DispatcherPriority.ApplicationIdle);
}
