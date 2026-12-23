using System;
using System.Threading.Tasks;
using System.Windows.Controls;
using System.Windows.Threading;
using Xunit;

namespace TypedXaml.Wpf.Native.Tests;

public sealed partial class DirectBindingTests
{
    private static NativeFixture PrepareWorkerText(bool batch = true, string extra = "")
    {
        var fixture = PrepareParity($$"""
            <StackPanel>
              <TextBlock x:Name="Label" Text="{Bind Title}" />
              {{extra}}
            </StackPanel>
            """, """
            public sealed class TransferVm : INotifyPropertyChanged
            {
                private readonly int owner = System.Environment.CurrentManagedThreadId;
                private sealed class CustomArgs(int owner) : PropertyChangedEventArgs("Other")
                {
                    public override string PropertyName => owner == System.Environment.CurrentManagedThreadId
                        ? "Title" : throw new System.InvalidOperationException("PropertyName read on worker.");
                }

                public event PropertyChangedEventHandler? PropertyChanged;
                public string Value = "initial";
                public int Reads;
                public System.Action? OnRead;
                public string Title
                {
                    get
                    {
                        var value = Value;
                        Reads++;
                        OnRead?.Invoke();
                        return value;
                    }
                    set => Value = value;
                }
                public string Other => "other";
                public void Send(string? name) => PropertyChanged?.Invoke(this, new(name));
                public void Custom() => PropertyChanged?.Invoke(this, new CustomArgs(owner));
                public void Burst(string value)
                {
                    Value = "intermediate";
                    Send("Title");
                    Value = value;
                    Send("Title");
                }
            }
            """);
        if (batch)
            fixture = fixture with
            {
                Result = fixture.Result with
                {
                    GeneratedSource = "#define TYPEDXAML_WPF_BATCH_WORKER_TEXT\n" + fixture.Result.GeneratedSource
                }
            };
        fixture.AssertSuccess(extra.Length == 0 ? 1 : 2);
        return fixture;
    }

    [Theory]
    [InlineData(false, "", 2)]
    [InlineData(true, "", 1)]
    [InlineData(true, "<TextBlock Text=\"{Bind Other}\" />", 2)]
    [InlineData(true, "<TextBox Text=\"{Bind Title, Mode=TwoWay, UpdateSourceTrigger=LostFocus}\" />", 4)]
    public void Worker_text_batches_only_opted_in_single_property_displays(bool enabled, string extra, int expectedReads)
    {
        var fixture = PrepareWorkerText(enabled, extra);
        RunOnSta(() =>
        {
            var (asm, view) = LoadLiveView(fixture);
            dynamic vm = Activator.CreateInstance(asm.GetType("NativePrepareFixture.TransferVm", true)!)!;
            view.DataContext = vm;
            var label = (TextBlock)view.FindName("Label");
            Assert.Null(label.GetBindingExpression(TextBlock.TextProperty));
            int initial = vm.Reads;
            Task.Run(() => { vm.Burst("latest"); }).GetAwaiter().GetResult();
            Assert.Equal("initial", label.Text);
            view.Dispatcher.Invoke(() => { }, DispatcherPriority.Background);
            Assert.Equal("latest", label.Text);
            Assert.Equal(initial + expectedReads, (int)vm.Reads);
        });
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void A_dispatcher_callback_between_two_views_observes_only_the_first_transfer(bool batch)
    {
        var fixture = PrepareWorkerText(batch);
        RunOnSta(() =>
        {
            var (asm, first) = LoadLiveView(fixture);
            var second = ParseLiveView(asm, fixture.Result.PreparedXaml);
            var type = asm.GetType("NativePrepareFixture.TransferVm", true)!;
            dynamic a = Activator.CreateInstance(type)!;
            dynamic b = Activator.CreateInstance(type)!;
            first.DataContext = a;
            second.DataContext = b;
            var left = (TextBlock)first.FindName("Label");
            var right = (TextBlock)second.FindName("Label");
            var dispatcher = first.Dispatcher;
            (string, string) between = default;
            Task.Run(() =>
            {
                a.Burst("A");
                dispatcher.BeginInvoke(DispatcherPriority.Normal, new Action(() => between = (left.Text, right.Text)));
                b.Burst("B");
            }).GetAwaiter().GetResult();

            dispatcher.Invoke(() => { }, DispatcherPriority.Background);
            Assert.Equal(("A", "initial"), between);
            Assert.Equal(("A", "B"), (left.Text, right.Text));
        });
    }

    [Fact]
    public void Worker_text_keeps_ui_changes_immediate_and_custom_and_wildcard_posts_in_order()
    {
        var fixture = PrepareWorkerText();
        RunOnSta(() =>
        {
            var (asm, view) = LoadLiveView(fixture);
            dynamic vm = Activator.CreateInstance(asm.GetType("NativePrepareFixture.TransferVm", true)!)!;
            view.DataContext = vm;
            var label = (TextBlock)view.FindName("Label");
            var dispatcher = view.Dispatcher;
            int initial = vm.Reads;
            Task.Run(() => { vm.Burst("first"); }).GetAwaiter().GetResult();
            vm.Value = "ui";
            vm.Send("Title");
            Assert.Equal("ui", label.Text);
            Assert.Equal(initial + 1, (int)vm.Reads);

            int midway = 0;
            Task.Run(() =>
            {
                vm.Burst("second");
                vm.Custom();
                dispatcher.BeginInvoke(new Action(() => midway = vm.Reads));
                vm.Burst("third");
                vm.Send("");
                vm.Burst("fourth");
                vm.Send(null);
                vm.Burst("last");
            }).GetAwaiter().GetResult();
            dispatcher.Invoke(() => { }, DispatcherPriority.Background);
            Assert.Equal(initial + 4, midway);
            Assert.Equal(initial + 9, (int)vm.Reads);
            Assert.Equal("last", label.Text);
        });
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public void Worker_text_resumes_after_an_aborted_dispatcher_post(bool duringPost)
    {
        var fixture = PrepareWorkerText();
        RunOnSta(() =>
        {
            var (asm, view) = LoadLiveView(fixture);
            dynamic vm = Activator.CreateInstance(asm.GetType("NativePrepareFixture.TransferVm", true)!)!;
            view.DataContext = vm;
            var label = (TextBlock)view.FindName("Label");
            var dispatcher = view.Dispatcher;
            DispatcherOperation? pending = null;
            void Posted(object? sender, DispatcherHookEventArgs args)
            {
                if (dispatcher.CheckAccess() || args.Operation.Priority != DispatcherPriority.Normal) return;
                pending = args.Operation;
                if (duringPost) pending.Abort();
            }
            dispatcher.Hooks.OperationPosted += Posted;
            try { Task.Run(() => { vm.Send("Title"); }).GetAwaiter().GetResult(); }
            finally { dispatcher.Hooks.OperationPosted -= Posted; }
            Assert.NotNull(pending);
            if (!duringPost) pending.Abort();
            Assert.Equal(DispatcherOperationStatus.Aborted, pending.Status);
            Task.Run(() => { vm.Burst("resumed"); }).GetAwaiter().GetResult();
            dispatcher.Invoke(() => { }, DispatcherPriority.Background);
            Assert.Equal("resumed", label.Text);
        });
    }

    [Fact]
    public void Worker_text_retires_a_pending_burst_on_detach_and_refreshes_on_reconnect()
    {
        var fixture = PrepareWorkerText();
        RunOnSta(() =>
        {
            var (asm, view) = LoadLiveView(fixture);
            dynamic vm = Activator.CreateInstance(asm.GetType("NativePrepareFixture.TransferVm", true)!)!;
            using var host = new System.Windows.Interop.HwndSource(
                new System.Windows.Interop.HwndSourceParameters("Worker") { WindowStyle = 0 });
            var panel = new Grid();
            host.RootVisual = panel;
            panel.Children.Add(view);
            view.DataContext = vm;
            var label = (TextBlock)view.FindName("Label");
            int initial = vm.Reads;
            Task.Run(() => { vm.Burst("queued"); }).GetAwaiter().GetResult();
            panel.Children.Remove(view);
            Task.Run(() => { vm.Burst("detached"); }).GetAwaiter().GetResult();
            view.Dispatcher.Invoke(() => { }, DispatcherPriority.Background);
            Assert.Equal(initial, (int)vm.Reads);
            Assert.Equal("initial", label.Text);
            panel.Children.Add(view);
            Assert.Equal("detached", label.Text);
            Task.Run(() => { vm.Burst("reconnected"); }).GetAwaiter().GetResult();
            view.Dispatcher.Invoke(() => { }, DispatcherPriority.Background);
            Assert.Equal("reconnected", label.Text);
        });
    }

    [Fact]
    public void Worker_text_retires_queued_reads_on_rebind_and_accepts_changes_during_delivery()
    {
        var fixture = PrepareWorkerText();
        RunOnSta(() =>
        {
            var (asm, view) = LoadLiveView(fixture);
            dynamic Vm() => Activator.CreateInstance(asm.GetType("NativePrepareFixture.TransferVm", true)!)!;
            dynamic vm = Vm();
            view.DataContext = vm;
            var label = (TextBlock)view.FindName("Label");
            Task.Run(() => { vm.Burst("old"); }).GetAwaiter().GetResult();
            view.DataContext = Vm();
            view.DataContext = vm;
            int rebound = vm.Reads;
            vm.OnRead = new Action(() =>
            {
                vm.OnRead = null;
                Task.Run(() => { vm.Burst("during read"); }).GetAwaiter().GetResult();
            });
            Task.Run(() => { vm.Burst("new"); }).GetAwaiter().GetResult();
            view.Dispatcher.Invoke(() => { }, DispatcherPriority.Background);
            Assert.Equal(rebound + 2, (int)vm.Reads);
            Assert.Equal("during read", label.Text);
        });
    }
}
