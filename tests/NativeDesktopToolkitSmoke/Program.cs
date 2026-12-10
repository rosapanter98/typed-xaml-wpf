using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Threading;

namespace NameDemo;

public partial class MainWindow : Window
{
    public MainWindow()
    {
        InitializeComponent();
        DataContext = new NameEditor();
    }
}

public partial class NameEditor : ObservableObject
{
    [ObservableProperty]
    private string name = "";

    [RelayCommand]
    private void ResetName() => Name = "";
}

internal static class Program
{
    [STAThread]
    private static void Main()
    {
        var app = new Application { ShutdownMode = ShutdownMode.OnExplicitShutdown };
        var window = new MainWindow();
        try
        {
            var panel = (StackPanel)window.Content;
            var editor = (TextBox)panel.Children[0];
            var label = (TextBlock)panel.Children[1];
            var button = (Button)panel.Children[2];
            var model = (NameEditor)window.DataContext;
            Pump();
            if (window.IsVisible || label.Text != "Enter a name" ||
                editor.GetBindingExpression(TextBox.TextProperty)?.ParentBinding.Path.Path != "(0)" ||
                button.GetBindingExpression(Button.CommandProperty)?.ParentBinding.Path.Path != "(0)")
                throw new InvalidOperationException("Expected the detached view and typed Toolkit bindings.");
            editor.SetCurrentValue(TextBox.TextProperty, "Edited");
            Pump();
            if (model.Name != "Edited" || label.Text != "Ready")
                throw new InvalidOperationException("The edit did not write through to the generated Toolkit property.");
            if (!ReferenceEquals(button.Command, model.ResetNameCommand) || !button.Command.CanExecute(null))
                throw new InvalidOperationException("The WPF command did not resolve the generated Toolkit command.");
            button.Command.Execute(null);
            Pump();
            if (model.Name != "" || editor.Text != "" || label.Text != "Enter a name")
                throw new InvalidOperationException("Executing the generated command did not refresh the view.");
            Console.WriteLine("SDK 8 desktop Toolkit view passed typed property writeback, expression, and command.");
        }
        finally
        {
            window.Close();
            app.Shutdown();
        }
    }

    private static void Pump() => Dispatcher.CurrentDispatcher.Invoke(static () => { }, DispatcherPriority.ApplicationIdle);
}
