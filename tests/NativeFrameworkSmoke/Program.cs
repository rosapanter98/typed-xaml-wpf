using System;
using System.ComponentModel;
using System.Threading.Tasks;
using System.Windows.Controls;
using System.Windows.Threading;

namespace NativeFrameworkSmoke
{
    public partial class Editor : UserControl
    {
        public Editor() => InitializeComponent();
    }

    public sealed class Model : INotifyPropertyChanged
    {
        public event PropertyChangedEventHandler PropertyChanged;
        private string name = "";
        public string Name
        {
            get => name;
            set
            {
                if (name == value) return;
                name = value;
                PropertyChanged?.Invoke(this, new PropertyChangedEventArgs(nameof(Name)));
                PropertyChanged?.Invoke(this, new PropertyChangedEventArgs(nameof(CanSave)));
            }
        }

        public bool CanSave => Name.Length != 0;
        public decimal Amount { get; set; }
        public int Saves { get; private set; }
        public TaskCompletionSource<bool> Pending { get; } = new TaskCompletionSource<bool>();

        public Task SaveAsync()
        {
            Saves++;
            return Pending.Task;
        }
    }

    internal static partial class Program
    {
        static partial void CheckFormattedNumbers();
        static partial void CheckFormattedMessages();

        [STAThread]
        private static int Main()
        {
            try
            {
                var model = new Model();
                var view = new Editor { DataContext = model };
                Pump();
                var save = view.Save;
                save.Command.Execute(null);
                if (save.IsEnabled || model.Saves != 0)
                    throw new InvalidOperationException("The command ignored its disabled guard.");

                model.Name = "Checkout";
                Pump();
                if (view.NameEditor.Text != model.Name || view.Caption.Text != model.Name || !save.IsEnabled)
                    throw new InvalidOperationException("The editor, caption or command guard did not update.");

                view.NameEditor.SetCurrentValue(TextBox.TextProperty, "");
                Pump();
                if (model.Name != "" || view.Caption.Text != "" || save.IsEnabled)
                    throw new InvalidOperationException("Clearing the name must update the model and disable saving.");

                view.NameEditor.SetCurrentValue(TextBox.TextProperty, "Return");
                Pump();
                if (model.Name != "Return" || view.Caption.Text != "Return" || !save.IsEnabled)
                    throw new InvalidOperationException("Editing the name must restore the guard.");

                save.Command.Execute(null);
                save.Command.Execute(null);
                if (save.IsEnabled || model.Saves != 1)
                    throw new InvalidOperationException("The pending save allowed another invocation.");

                model.Pending.SetResult(true);
                Pump();
                if (!save.IsEnabled || model.Saves != 1)
                    throw new InvalidOperationException("The command did not recover after the save.");
                CheckFormattedNumbers();
                CheckFormattedMessages();
                Console.WriteLine("Detached net481 binding and guarded async save passed.");
                return 0;
            }
            catch (Exception error)
            {
                Console.Error.WriteLine(error);
                return 1;
            }
        }

        private static void Pump() =>
            Dispatcher.CurrentDispatcher.Invoke(() => { }, DispatcherPriority.ApplicationIdle);
    }
}
