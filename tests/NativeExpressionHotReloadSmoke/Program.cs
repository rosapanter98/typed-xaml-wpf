using System;
using System.ComponentModel;
using System.Globalization;
using System.IO;
using System.Text.Json;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Data;
using System.Windows.Input;
using System.Windows.Threading;

namespace ExpressionProbe
{
    public partial class ProbeView : global::System.Windows.Controls.UserControl
    {
        public ProbeView() => InitializeComponent();
    }

    public sealed class Model : INotifyPropertyChanged
    {
        public string Caption => "Loan " + Notifications;
        public string OtherCaption => "Different path";
        public int Quantity => 2 + Notifications;
        public decimal Price => 4m;
        public int Notifications { get; private set; }
        public event PropertyChangedEventHandler? PropertyChanged;

        internal void Next()
        {
            Notifications++;
            PropertyChanged?.Invoke(this, new PropertyChangedEventArgs(string.Empty));
        }
    }

    internal static class Program
    {
        [STAThread]
        private static void Main()
        {
            var root = Environment.GetEnvironmentVariable("TYPED_XAML_EXPRESSION_PROBE")
                ?? throw new InvalidOperationException("Run the expression Hot Reload smoke script.");
            var focus = Keyboard.FocusedElement;
            var dispatcher = Dispatcher.CurrentDispatcher;
            var instance = Guid.NewGuid();
            var model = new Model();
            var view = new ProbeView { DataContext = model };
            var label = (TextBlock)view.FindName("Label");
            var amount = (TextBlock)view.FindName("Amount");
            var untouched = (TextBlock)view.FindName("Unchanged");
            var originalLabel = Current(label);
            var originalAmount = Current(amount);

            static MultiBindingExpression Current(TextBlock block) =>
                BindingOperations.GetMultiBindingExpression(block, TextBlock.TextProperty)
                ?? throw new InvalidOperationException("Expected the original compiled expression binding.");

            void Record()
            {
                if (PresentationSource.FromVisual(view) is not null || !ReferenceEquals(Keyboard.FocusedElement, focus) ||
                    !ReferenceEquals(model, view.DataContext) || !ReferenceEquals(originalLabel, Current(label)) ||
                    !ReferenceEquals(originalAmount, Current(amount)) || !ReferenceEquals(label, view.FindName("Label")) ||
                    !ReferenceEquals(amount, view.FindName("Amount")))
                    throw new InvalidOperationException("Hot Reload replaced the model, visual, focus or binding.");
                var state = JsonSerializer.Serialize(new
                {
                    Pid = Environment.ProcessId, Instance = instance, model.Notifications,
                    Label = label.Text, Amount = decimal.Parse(amount.Text, CultureInfo.InvariantCulture),
                    Unchanged = untouched.Text
                });
                File.AppendAllText(Path.Combine(root, "states.jsonl"), state + Environment.NewLine);
            }

            // Only observe dependency property changes. No timer, binding refresh or
            // model notification may drive the first update.
            var text = DependencyPropertyDescriptor.FromProperty(TextBlock.TextProperty, typeof(TextBlock));
            void Changed(object? sender, EventArgs args) => dispatcher.BeginInvoke(DispatcherPriority.ContextIdle, (Action)Record);
            text.AddValueChanged(label, Changed);
            text.AddValueChanged(amount, Changed);
            using var commands = new FileSystemWatcher(root, "*.command");
            commands.Created += (_, args) => dispatcher.BeginInvoke((Action)(() =>
            {
                if (args.Name == "stop.command") dispatcher.InvokeShutdown();
                else if (args.Name == "notify.command") model.Next();
            }));
            commands.EnableRaisingEvents = true;
            dispatcher.BeginInvoke(DispatcherPriority.ContextIdle, (Action)Record);
            Dispatcher.Run();
        }
    }
}
