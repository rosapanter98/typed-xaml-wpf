using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Threading;
using Prism.Commands;
using Prism.Mvvm;
using Prism.SourceGenerators;

namespace NativePrismCommandSmoke;

internal static class Program
{
    [STAThread]
    private static void Main(string[] args)
    {
        var focus = Keyboard.FocusedElement;
        var model = new CommandModel();
        var view = new CommandView { DataContext = model };
        Pump();

        CheckCommand(view.StockRow, model.RemoveCommand, model.SelectedRow, nameof(CommandModel.RemoveCommand), nameof(CommandModel.SelectedRow));
        var rowCommandPath = args is ["--skip-native-peers"] ? nameof(CommandModel.RemoveCommand) : "(0)";
        CheckCommand(view.TypedRow, model.RemoveCommand, model.SelectedRow, rowCommandPath, "(0)");
        CheckCommand(view.StockQuantity, model.SetQuantity, model.Quantity, nameof(CommandModel.SetQuantity), nameof(CommandModel.Quantity));
        CheckCommand(view.TypedQuantity, model.SetQuantity, model.Quantity, "(0)", "(0)");

        var replacement = new CheckoutRow("replacement");
        model.SelectedRow = replacement;
        model.Quantity = 15L;
        Pump();
        Execute(view.StockRow, model.RemoveCommand, replacement, () => model.RemovedRow);
        Execute(view.TypedRow, model.RemoveCommand, replacement, () => model.RemovedRow);
        Execute(view.StockQuantity, model.SetQuantity, 15L, () => model.SavedQuantity);
        Execute(view.TypedQuantity, model.SetQuantity, 15L, () => model.SavedQuantity);

        model.Quantity = null;
        Pump();
        Execute(view.StockQuantity, model.SetQuantity, null, () => model.SavedQuantity);
        Execute(view.TypedQuantity, model.SetQuantity, null, () => model.SavedQuantity);

        Require(model.Executions == 6, "Every stock and typed command route must execute.");
        Require(PresentationSource.FromVisual(view) is null && ReferenceEquals(focus, Keyboard.FocusedElement),
            "The command probe must stay detached and leave keyboard focus alone.");
        Console.WriteLine("Native Prism command smoke passed.");
    }

    private static void CheckCommand(Button button, ICommand command, object? parameter, string commandPath, string parameterPath)
    {
        Require(ReferenceEquals(button.Command, command) && Equals(button.CommandParameter, parameter),
            $"{button.Name} did not receive the expected command and parameter.");
        Require(button.GetBindingExpression(Button.CommandProperty)?.ParentBinding.Path.Path == commandPath &&
            button.GetBindingExpression(Button.CommandParameterProperty)?.ParentBinding.Path.Path == parameterPath,
            $"{button.Name} did not use the expected stock or typed command and parameter bindings.");
    }

    private static void Execute(Button button, ICommand command, object? parameter, Func<object?> result)
    {
        Require(ReferenceEquals(button.Command, command) && Equals(button.CommandParameter, parameter) &&
            command.CanExecute(button.CommandParameter), $"{button.Name} did not receive the updated command parameter.");
        command.Execute(button.CommandParameter);
        Require(Equals(result(), parameter), $"{button.Name} executed with a different parameter value.");
    }

    private static void Pump() =>
        Dispatcher.CurrentDispatcher.Invoke(static () => { }, DispatcherPriority.ApplicationIdle);

    private static void Require(bool condition, string message)
    {
        if (!condition) throw new InvalidOperationException(message);
    }
}

public sealed partial class CommandView : UserControl
{
    public CommandView() => InitializeComponent();
}

public sealed record CheckoutRow(string Name);

public sealed partial class CommandModel : BindableBase
{
    private CheckoutRow selectedRow = new("initial");
    private long? quantity = 2L;

    public CommandModel()
    {

        SetQuantity = new DelegateCommand<long?>(value =>
        {
            SavedQuantity = value;
            Executions++;
        });
    }

    [DelegateCommand]
    private void Remove(CheckoutRow row)
    {
        RemovedRow = row;
        Executions++;
    }
    public DelegateCommand<long?> SetQuantity { get; }

    public CheckoutRow SelectedRow
    {
        get => selectedRow;
        set => SetProperty(ref selectedRow, value);
    }

    public long? Quantity
    {
        get => quantity;
        set => SetProperty(ref quantity, value);
    }

    public int WrongQuantity => 2;
    public CheckoutRow? RemovedRow { get; private set; }
    public long? SavedQuantity { get; private set; }
    public int Executions { get; private set; }
}
