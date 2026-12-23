using System;
using System.Threading.Tasks;
using System.Windows.Controls;
using System.Windows.Threading;
using Xunit;

namespace TypedXaml.Wpf.Native.Tests;

public sealed partial class DirectBindingTests
{
    [Fact]
    public void Worker_changes_skip_unrelated_posts_and_preserve_dispatcher_order_and_registration()
    {
        var fixture = PrepareParity("""<TextBlock x:Name="Label" Text="{Bind Title}" />""", """
            public sealed class TransferVm : INotifyPropertyChanged
            {
                private readonly int owner = System.Environment.CurrentManagedThreadId;
                private sealed class CustomArgs(int owner) : PropertyChangedEventArgs("Other")
                {
                    public override string PropertyName => owner == System.Environment.CurrentManagedThreadId
                        ? "Title" : throw new System.InvalidOperationException("Worker read a custom event.");
                }
                public int Reads { get; private set; }
                public string Title => (++Reads).ToString();
                public event PropertyChangedEventHandler? PropertyChanged;
                public void Send(string? name) => PropertyChanged?.Invoke(this, new(name));
                public void SendCustom() => PropertyChanged?.Invoke(this, new CustomArgs(owner));
            }
            """);
        fixture.AssertSuccess(1);
        RunOnSta(() =>
        {
            var (asm, view) = LoadLiveView(fixture);
            dynamic vm = Activator.CreateInstance(asm.GetType("NativePrepareFixture.TransferVm", true)!)!;
            view.DataContext = vm;
            var label = (TextBlock)view.FindName("Label");
            Assert.Null(label.GetBindingExpression(TextBlock.TextProperty));
            int initial = vm.Reads;
            int posted = 0;
            var dispatcher = view.Dispatcher;
            void Count(object? sender, DispatcherHookEventArgs args)
            {
                if (!dispatcher.CheckAccess() && args.Operation.Priority == DispatcherPriority.Normal)
                    posted++;
            }
            dispatcher.Hooks.OperationPosted += Count;
            try
            {
                Task.Run(() => { vm.Send("Other"); }).GetAwaiter().GetResult();
                Assert.Equal(0, posted);
            }
            finally { dispatcher.Hooks.OperationPosted -= Count; }

            string? between = null;
            Task.Run(() =>
            {
                vm.Send("Title");
                dispatcher.BeginInvoke(new Action(() => between = label.Text));
                vm.Send("");
                vm.Send(null);
                vm.SendCustom();
            }).GetAwaiter().GetResult();
            Assert.Equal(initial, (int)vm.Reads);
            PumpDispatcher(15);
            Assert.Equal((initial + 1).ToString(), between);
            Assert.Equal((initial + 4).ToString(), label.Text);

            Task.Run(() => { vm.Send("Title"); }).GetAwaiter().GetResult();
            view.DataContext = null;
            view.DataContext = vm;
            int rebound = vm.Reads;
            PumpDispatcher(15);
            Assert.Equal(rebound, (int)vm.Reads);
        });
    }
}
