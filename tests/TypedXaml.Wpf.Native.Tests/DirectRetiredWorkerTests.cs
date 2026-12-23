using System;
using System.Threading.Tasks;
using System.Windows.Controls;
using System.Windows.Threading;
using Xunit;

namespace TypedXaml.Wpf.Native.Tests;

public sealed partial class DirectBindingTests
{
    [Fact]
    public void A_worker_with_a_captured_listener_skips_posting_after_the_view_rebinds()
    {
        var fixture = PrepareParity("""<TextBlock x:Name="Label" Text="{Bind Title}" />""", """
            public sealed class TransferVm : INotifyPropertyChanged
            {
                public event PropertyChangedEventHandler? PropertyChanged;
                public string Title { get; set; } = "initial";
                public System.Action Capture()
                {
                    var listeners = PropertyChanged;
                    return () => listeners?.Invoke(this, new(nameof(Title)));
                }
            }
            """);
        fixture.AssertSuccess(1);
        RunOnSta(() =>
        {
            var (asm, view) = LoadLiveView(fixture);
            dynamic vm = Activator.CreateInstance(asm.GetType("NativePrepareFixture.TransferVm", true)!)!;
            using var host = new System.Windows.Interop.HwndSource(
                new System.Windows.Interop.HwndSourceParameters("Worker") { WindowStyle = 0 });
            host.RootVisual = view;
            view.DataContext = vm;
            var label = (TextBlock)view.FindName("Label");
            Assert.Null(label.GetBindingExpression(TextBlock.TextProperty));
            Action stale = vm.Capture();
            view.DataContext = null;
            view.DataContext = vm;
            vm.Title = "current";
            Action live = vm.Capture();

            var dispatcher = view.Dispatcher;
            int posted = 0;
            void Count(object? sender, DispatcherHookEventArgs args)
            {
                if (!dispatcher.CheckAccess() && args.Operation.Priority == DispatcherPriority.Normal)
                    posted++;
            }
            dispatcher.Hooks.OperationPosted += Count;
            try
            {
                Task.Run(stale).GetAwaiter().GetResult();
                Assert.Equal(0, posted);
                Task.Run(live).GetAwaiter().GetResult();
                Assert.Equal(1, posted);
            }
            finally { dispatcher.Hooks.OperationPosted -= Count; }
            dispatcher.Invoke(() => { }, DispatcherPriority.Background);
            Assert.Equal("current", label.Text);
        });
    }
}
