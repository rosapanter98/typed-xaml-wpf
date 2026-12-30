using System.Reflection;
using System.Windows;
using System.Windows.Controls;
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
                if (button.Command?.CanExecute(null) != true)
                    throw new InvalidOperationException("The generated Clear command was unavailable.");
                button.Command.Execute(null);
                Pump();
                if (label.Text != "No items")
                    throw new InvalidOperationException("Clear must update the conditional label.");
            }
            Console.WriteLine("Detached typed edit, writeback, and conditional label passed.");
        }
        finally
        {
            window.Close();
            application.Shutdown();
        }
    }

    private static void Pump() =>
        Dispatcher.CurrentDispatcher.Invoke(static () => { }, DispatcherPriority.ApplicationIdle);
}
