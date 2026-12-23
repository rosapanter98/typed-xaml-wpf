using System;
using System.Threading.Tasks;
using System.Windows.Controls;
using System.Windows.Threading;
using Xunit;

namespace TypedXaml.Wpf.Native.Tests;

public sealed partial class DirectBindingTests
{
    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void Worker_changes_skip_unrelated_posts_and_preserve_dispatcher_order_and_registration(bool shared)
    {
        var fixture = PrepareParity(shared ? """
            <StackPanel>
              <TextBlock x:Name="Label" Text="{Bind Title}" />
              <TextBlock x:Name="City" Text="{Bind Address.City}" />
              <TextBlock x:Name="Country" Text="{Bind Address.Country}" />
            </StackPanel>
            """ : """<TextBlock x:Name="Label" Text="{Bind Title}" />""", """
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
                public TransferVm Address => this;
                public string Country { get; set; } = "Norway";
                public string City { get; set; } = "Oslo";
                public event PropertyChangedEventHandler? PropertyChanged;
                public void Send(string? name) => PropertyChanged?.Invoke(this, new(name));
                public void SendCustom() => PropertyChanged?.Invoke(this, new CustomArgs(owner));
            }
            """);
        fixture.AssertSuccess(shared ? 3 : 1);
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

            if (shared)
            {
                var city = (TextBlock)view.FindName("City");
                var country = (TextBlock)view.FindName("Country");
                Assert.Equal(("Oslo", "Norway"), (city.Text, country.Text));
                var checkpoint = Task.Run(() =>
                {
                    vm.City = "Gothenburg";
                    vm.Country = "Sweden";
                    vm.Send("City");
                    var afterCity = dispatcher.InvokeAsync(() => (city.Text, country.Text), DispatcherPriority.Normal);
                    vm.Send("Country");
                    return afterCity;
                }).GetAwaiter().GetResult();
                dispatcher.Invoke(() => { }, DispatcherPriority.Background);
                Assert.Equal(("Gothenburg", "Norway"), checkpoint.Result);
                Assert.Equal(("Gothenburg", "Sweden"), (city.Text, country.Text));
            }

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
            view.Dispatcher.Invoke(() => { }, DispatcherPriority.Background);
            Assert.Equal((initial + 1).ToString(), between);
            Assert.Equal((initial + 4).ToString(), label.Text);

            Task.Run(() => { vm.Send("Title"); }).GetAwaiter().GetResult();
            view.DataContext = null;
            view.DataContext = vm;
            int rebound = vm.Reads;
            view.Dispatcher.Invoke(() => { }, DispatcherPriority.Background);
            Assert.Equal(rebound, (int)vm.Reads);
        });
    }

    [Fact]
    public void Worker_reads_keep_their_own_context_and_queue_position_when_one_post_is_aborted()
    {
        var fixture = PrepareWorkerText(batch: false);
        RunOnSta(() =>
        {
            var (asm, view) = LoadLiveView(fixture);
            dynamic vm = Activator.CreateInstance(asm.GetType("NativePrepareFixture.TransferVm", true)!)!;
            view.DataContext = vm;
            var dispatcher = view.Dispatcher;
            var context = new System.Threading.AsyncLocal<string>();
            string trace = "";
            vm.OnRead = new Action(() => trace += context.Value ?? "?");

            DispatcherOperation? middle = null;
            void Posted(object? sender, DispatcherHookEventArgs e)
            {
                if (context.Value == "B" && e.Operation.Priority == DispatcherPriority.Normal)
                    middle = e.Operation;
            }
            void Post(string value)
            {
                context.Value = value;
                vm.Send("Title");
            }

            dispatcher.Hooks.OperationPosted += Posted;
            try
            {
                Task.Run(() =>
                {
                    Post("A");
                    Post("B");
                    Post("C");
                    dispatcher.BeginInvoke(DispatcherPriority.Normal, new Action(() => trace += "|"));
                    Post("D");
                }).GetAwaiter().GetResult();
            }
            finally { dispatcher.Hooks.OperationPosted -= Posted; }

            Assert.Empty(trace);
            Assert.NotNull(middle);
            Assert.True(middle.Abort());
            dispatcher.Invoke(() => { }, DispatcherPriority.Background);
            Assert.Equal("AC|D", trace);
        });
    }

    [Fact]
    public void Queued_properties_keep_their_own_args_across_reentrant_ui_changes()
    {
        var fixture = PrepareParity("""
            <StackPanel>
              <TextBlock x:Name="First" Text="{Bind First}"/>
              <TextBlock x:Name="Second" Text="{Bind Second}"/>
            </StackPanel>
            """, """
            public sealed class TransferVm : INotifyPropertyChanged
            {
                public string Trace { get; set; } = "";
                public string First
                {
                    get
                    {
                        Trace += "(";
                        Send(nameof(Second));
                        Trace += ")";
                        return Trace;
                    }
                }
                public string Second => Trace += "S";
                public event PropertyChangedEventHandler? PropertyChanged;
                public void Send(string name) => PropertyChanged?.Invoke(this, new(name));
            }
            """);
        fixture.AssertSuccess(2);
        RunOnSta(() =>
        {
            var (asm, view) = LoadLiveView(fixture);
            dynamic vm = Activator.CreateInstance(asm.GetType("NativePrepareFixture.TransferVm", true)!)!;
            view.DataContext = vm;
            var first = (TextBlock)view.FindName("First");
            var second = (TextBlock)view.FindName("Second");
            Assert.Null(first.GetBindingExpression(TextBlock.TextProperty));
            Assert.Null(second.GetBindingExpression(TextBlock.TextProperty));
            vm.Trace = "";
            Task.Run(() =>
            {
                vm.Send("First");
                vm.Send("Second");
            }).GetAwaiter().GetResult();
            Assert.Empty((string)vm.Trace);
            view.Dispatcher.Invoke(() => { }, DispatcherPriority.Background);
            Assert.Equal("(S)", first.Text);
            Assert.Equal("(S)S", second.Text);
        });
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void Worker_getter_cannot_overwrite_a_newer_read_of_the_same_property(bool fail)
    {
        var fixture = PrepareParity("""<TextBlock x:Name="Label" Text="{Bind Title}"/>""", """
            public sealed class TransferVm : INotifyPropertyChanged
            {
                private string title = "initial";
                private bool fail;
                public event PropertyChangedEventHandler? PropertyChanged;
                public string Title
                {
                    get
                    {
                        var value = title;
                        if (value == "outer")
                        {
                            title = "inner";
                            PropertyChanged?.Invoke(this, new(nameof(Title)));
                            if (fail) throw new System.InvalidOperationException();
                        }
                        return value;
                    }
                }
                public void Send(bool throwAfterNotify)
                {
                    fail = throwAfterNotify;
                    title = "outer";
                    PropertyChanged?.Invoke(this, new(nameof(Title)));
                }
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
            Assert.Equal("initial", label.Text);
            Task.Run(() => { vm.Send(fail); }).GetAwaiter().GetResult();
            view.Dispatcher.Invoke(() => { }, DispatcherPriority.Background);
            Assert.Equal("inner", label.Text);
        });
    }
}
