using System;
using System.ComponentModel;
using System.Text.Json.Serialization;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Threading;

namespace NameDemo;

public sealed record Loan(string Code);

// The SDK generator supplies both Default and Loan. Native must run it too,
// since the authored view binds directly through the generated Loan property.
[JsonSerializable(typeof(Loan))]
public partial class LoanContext : JsonSerializerContext { }

public sealed class NameEditor : INotifyPropertyChanged
{
    public LoanContext Contract => LoanContext.Default;
    public event PropertyChangedEventHandler? PropertyChanged;
    private string name = "";
    public string Name
    {
        get => name;
        set
        {
            name = value;
            PropertyChanged?.Invoke(this, new(nameof(Name)));
        }
    }
}

public partial class MainWindow : Window
{
    [STAThread]
    private static void Main()
    {
        var window = new MainWindow();
        try
        {
            window.InitializeComponent();
            var model = new NameEditor();
            window.DataContext = model;
            var panel = (StackPanel)window.Content;
            var editor = (TextBox)panel.Children[0];
            var label = (TextBlock)panel.Children[1];
            var contract = (TextBlock)panel.Children[2];
            void Pump() => window.Dispatcher.Invoke(static () => { }, DispatcherPriority.ApplicationIdle);
            Pump();
            if (window.IsVisible || label.Text != "Enter a name" || contract.Text != typeof(Loan).FullName)
                throw new InvalidOperationException("The generated JSON contract did not reach the detached view.");
            editor.SetCurrentValue(TextBox.TextProperty, "Edited");
            Pump();
            if (model.Name != "Edited" || label.Text != "Ready")
                throw new InvalidOperationException("Typed writeback did not refresh the expression.");
            Console.WriteLine("SDK-generated JSON contract, expression and writeback passed.");
        }
        finally { window.Close(); }
    }
}
