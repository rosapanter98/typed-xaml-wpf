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

        var application = new Application { ShutdownMode = ShutdownMode.OnExplicitShutdown };

        var windowType = assembly.GetType("NameDemo.MainWindow", throwOnError: true)!;
        var window = (Window)Activator.CreateInstance(windowType)!;
        try
        {
            var model = window.DataContext;
            var name = model.GetType().GetProperty("Name")!;
            var panel = (StackPanel)window.Content;
            var editor = (TextBox)panel.Children[0];
            var label = (TextBlock)panel.Children[1];
            Pump();

            var binding = editor.GetBindingExpression(TextBox.TextProperty)?.ParentBinding;
            if (window.IsVisible || label.Text != "Enter a name" || binding?.Path.Path != "(0)")
                throw new InvalidOperationException("The detached quickstart did not start with a compiled Name binding and its empty label.");

            editor.SetCurrentValue(TextBox.TextProperty, "Name from the view");
            Pump();
            if (!Equals(name.GetValue(model), "Name from the view") || label.Text != "Ready")
                throw new InvalidOperationException("Editing the text did not write back to Name and refresh the label.");

            name.SetValue(model, "");
            Pump();
            if (editor.Text != "" || label.Text != "Enter a name")
                throw new InvalidOperationException("Changing Name did not refresh the text and label.");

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
