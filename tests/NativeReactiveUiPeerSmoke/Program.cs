using System.Windows;
using System.Windows.Controls;
using System.Windows.Threading;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using ReactiveUI;
using ReactiveUI.Builder;
using ReactiveUI.Primitives.Concurrency;
using ReactiveUI.SourceGenerators;
using XamlSetting = System.Reflection.AssemblyMetadataAttribute;

[assembly: XamlSetting("XamlSourceGen.Parser.GlobalXmlnsPrefixes.authored",
    "http://schemas.microsoft.com/winfx/2006/xaml/presentation")]

[assembly: System.Windows.Markup.XmlnsDefinition("urn:peer-smoke", "NativeReactiveUiPeerSmoke")]

namespace NativeReactiveUiPeerSmoke;

internal static class Program
{
    [STAThread]
    private static void Main(string[] args)
    {
        var builder = RxAppBuilder.CreateReactiveUIBuilder();
        builder.WithMainThreadScheduler(Sequencer.Immediate);
        builder.WithCoreServices();
        builder.BuildApp();

        var model = new PeerModel();
        var view = new PeerView { DataContext = model };
        Pump();

        Require(view.SaveButton.Background is System.Windows.Media.SolidColorBrush { Color: var accent } &&
            accent == System.Windows.Media.Colors.DarkOrange &&
            ReferenceEquals(view.SaveButton.Background, view.FindResource(ThemeKeys.Accent)) &&
            ReferenceEquals(view.SetQuantityButton.Foreground, view.SaveButton.Background),
            "Mapped x:Static and C# did not find the same brush in the dictionary using the peer namespace.");
        Require(Equals(view.MetadataLabel.Tag, ThemeKeys.Accent),
            "The peer-generated property did not expose the generated dictionary key.");
        var expectedLabel = args.Length == 0 ? "From peer metadata" : args.Single();
        Require(view.MetadataLabel.Text == expectedLabel && view.MetadataLabel.Text == model.MetadataLabel,
            "The binding did not read the property supplied by additional-file metadata.");
        Require(view.TitleLabel.Text == "initial", "WPF did not read the generated Reactive property.");
        Require(view.TitleLabel.GetBindingExpression(TextBlock.TextProperty)?.ParentBinding.Path.Path == "(0)",
            "The Reactive property is not using the compiled typed path.");
        model.Title = "edited";
        Pump();
        Require(view.TitleLabel.Text == "edited", "The Reactive property's notification did not reach the view.");

        var command = view.SaveButton.Command;
        Require(command is not null && ReferenceEquals(command, model.SaveCommand) && command.CanExecute(null),
            "The WPF button did not get the generated ReactiveCommand.");
        command!.Execute(null);
        Pump();
        Require(model.SaveCount == 1 && view.TitleLabel.Text == "saved",
            "The bound command did not execute and update the view.");

        var quantityCommand = view.SetQuantityButton.Command;
        var requestedQuantity = view.SetQuantityButton.CommandParameter;
        Require(quantityCommand is not null && ReferenceEquals(quantityCommand, model.SetQuantityCommand) &&
            requestedQuantity is 7 && quantityCommand.CanExecute(requestedQuantity) &&
            view.SetQuantityButton.GetBindingExpression(Button.CommandProperty)?.ParentBinding.Path.Path == "(0)" &&
            view.SetQuantityButton.GetBindingExpression(Button.CommandParameterProperty)?.ParentBinding.Path.Path == "(0)",
            "The parameterized ReactiveCommand did not get the typed WPF bindings.");
        quantityCommand!.Execute(requestedQuantity);
        Pump();
        Require(model.AppliedQuantity == 7, "The bound ReactiveCommand did not receive the boxed int.");

        var defaultParameter = view.SetDefaultQuantityButton.CommandParameter;
        Require(ReferenceEquals(view.SetDefaultQuantityButton.Command, quantityCommand) &&
            defaultParameter is null && quantityCommand.CanExecute(defaultParameter),
            "The parameterized ReactiveCommand did not accept the explicit null WPF parameter.");
        quantityCommand.Execute(defaultParameter);
        Pump();
        Require(model.AppliedQuantity == 0, "Explicit null did not execute the bound ReactiveCommand with default(int).");

        var toolkit = model.Toolkit;
        Require(view.ToolkitLabel.Text == "toolkit initial", "WPF did not read the generated Toolkit property.");
        Require(view.ToolkitLabel.GetBindingExpression(TextBlock.TextProperty)?.ParentBinding.Path.Path == "(0)" &&
            view.ToolkitApplyButton.GetBindingExpression(Button.CommandProperty)?.ParentBinding.Path.Path == "(0)",
            "The Toolkit property and command are not using compiled typed paths.");
        toolkit.Message = "toolkit edited";
        Pump();
        Require(view.ToolkitLabel.Text == "toolkit edited", "The Toolkit property's notification did not reach the view.");

        var toolkitCommand = view.ToolkitApplyButton.Command;
        Require(toolkitCommand is not null && ReferenceEquals(toolkitCommand, toolkit.ApplyCommand) && toolkitCommand.CanExecute(null),
            "The WPF button did not get the generated Toolkit relay command.");
        toolkitCommand!.Execute(null);
        Pump();
        Require(toolkit.ApplyCount == 1 && view.ToolkitLabel.Text == "toolkit applied",
            "The bound Toolkit command did not execute and update the view.");

        Console.WriteLine("Native ReactiveUI peer smoke passed.");
    }

    private static void Pump() =>
        Dispatcher.CurrentDispatcher.Invoke(static () => { }, DispatcherPriority.ApplicationIdle);

    private static void Require(bool value, string message)
    {
        if (!value) throw new InvalidOperationException(message);
    }
}

public sealed partial class PeerView : UserControl
{
    public PeerView() => InitializeComponent();
}

// The project-local XAML element deliberately forces WPF's temporary compilation.
public sealed class ProbeLabel : TextBlock { }

public sealed partial class PeerModel : ReactiveObject
{
    // The generator reads this body. Changing it leaves the declared API intact.
    private static string LabelName() => "OldLabel";

    [Reactive]
    private string _title = "initial";

    public int SaveCount { get; private set; }
    public int RequestedQuantity => 7;
    public int AppliedQuantity { get; private set; }
    public ToolkitModel Toolkit { get; } = new();

    [ReactiveCommand]
    private void Save()
    {
        SaveCount++;
        Title = "saved";
    }

    [ReactiveCommand]
    private void SetQuantity(int quantity) => AppliedQuantity = quantity;
}

public sealed partial class ToolkitModel : ObservableObject
{
    [ObservableProperty]
    private string _message = "toolkit initial";

    public int ApplyCount { get; private set; }

    [RelayCommand]
    private void Apply()
    {
        ApplyCount++;
        Message = "toolkit applied";
    }
}
