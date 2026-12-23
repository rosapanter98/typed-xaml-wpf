using System;
using System.Linq;
using System.Runtime.CompilerServices;
using System.Threading.Tasks;
using System.Windows.Controls;
using Xunit;

namespace TypedXaml.Wpf.Native.Tests;

public sealed partial class DirectBindingTests
{
    [Fact]
    public void Shared_readers_split_at_writers_and_bound_wide_runs()
    {
        const string reader = """<TextBlock Text="{Bind CurrentOrder.Customer.Name}" />""";
        var fixture = PrepareDirect($$"""
            <StackPanel>
                {{string.Concat(Enumerable.Repeat(reader, 10))}}
                <TextBox x:Name="Edit" Text="{Bind CurrentOrder.Customer.Name, Mode=TwoWay, UpdateSourceTrigger=PropertyChanged}" />
                {{reader}}
                {{reader}}
            </StackPanel>
            """);
        fixture.AssertSuccess(13);
        RunOnSta(() =>
        {
            var (asm, view) = LoadLiveView(fixture);
            dynamic vm = Activator.CreateInstance(asm.GetType("NativePrepareFixture.DirectVm", true)!)!;
            view.DataContext = vm;
            dynamic customer = vm.CurrentOrder.Customer;
            Assert.Equal(4, (int)customer.SubscriberCount); // 8 + 2 readers, editor, 2 readers
            ((TextBox)view.FindName("Edit")).Text = "Changed";
            Assert.Equal("Changed", (string)customer.Name);
            var labels = ((StackPanel)view.Content).Children.OfType<TextBlock>().ToArray();
            Assert.Equal(12, labels.Length);
            Assert.All(labels, label => Assert.Equal("Changed", label.Text));
            vm.CurrentOrder = null;
            Assert.Equal(0, (int)customer.SubscriberCount);
            Assert.All(labels, label => Assert.Empty(label.Text));
        });
    }

    [Fact]
    public void A_live_view_releases_the_replaced_customer_for_shared_readers_and_an_editor()
    {
        var fixture = PrepareDirect("""
            <StackPanel>
                <TextBlock x:Name="First" Text="{Bind CurrentOrder.Customer.Name}" />
                <TextBlock x:Name="Last" Text="{Bind CurrentOrder.Customer.Name}" />
                <TextBox x:Name="Edit" Text="{Bind CurrentOrder.Customer.Name, Mode=TwoWay, UpdateSourceTrigger=PropertyChanged}" />
            </StackPanel>
            """);
        fixture.AssertSuccess(3);
        RunOnSta(() =>
        {
            var (asm, view) = LoadLiveView(fixture);
            using var host = new System.Windows.Interop.HwndSource(
                new System.Windows.Interop.HwndSourceParameters("Replace customer") { WindowStyle = 0 });
            host.RootVisual = view;
            view.DataContext = Activator.CreateInstance(asm.GetType("NativePrepareFixture.DirectVm", true)!)!;
            dynamic next = Activator.CreateInstance(asm.GetType("NativePrepareFixture.Customer", true)!)!;
            var retired = ReplaceCustomer(view.DataContext, (object)next);
            GC.Collect();
            GC.WaitForPendingFinalizers();
            GC.Collect();
            Assert.False(retired.IsAlive, "The mounted view retained its previous customer.");
            next.Name = "Current";
            Assert.Equal("Current", ((TextBlock)view.FindName("First")).Text);
            Assert.Equal("Current", ((TextBlock)view.FindName("Last")).Text);
            Assert.Equal("Current", ((TextBox)view.FindName("Edit")).Text);
        });

        [MethodImpl(MethodImplOptions.NoInlining)]
        static WeakReference ReplaceCustomer(dynamic model, dynamic next)
        {
            dynamic old = model.CurrentOrder.Customer;
            Assert.Equal(2, (int)old.SubscriberCount);
            model.CurrentOrder.Customer = next;
            Assert.Equal(0, (int)old.SubscriberCount);
            return new WeakReference((object)old);
        }
    }

    [Fact]
    public void Shared_readers_keep_independent_sources_when_the_same_getter_returns_different_objects()
    {
        var fixture = NativeTestSchema.Prepare("""
            <StackPanel>
                <TextBlock x:Name="First" Text="{Bind Current.Name}" />
                <TextBlock x:Name="Second" Text="{Bind Current.Name}" />
                <TextBlock x:Name="Third" Text="{Bind Current.Name}" />
            </StackPanel>
            """, dataType: "local:SplitVm", extraSource: ModelSource + """

            public sealed class SplitVm : INotifyPropertyChanged
            {
                public Customer Left { get; } = new();
                public Customer Right { get; } = new() { Name = "Right" };
                public int Reads { get; private set; }
                public Customer Current => ++Reads == 2 ? Right : Left;
                public event PropertyChangedEventHandler? PropertyChanged;
            }
            """, implicitProperties: true, implicitExtensions: true, directBindings: true);
        fixture.AssertSuccess(3);
        RunOnSta(() =>
        {
            var (asm, view) = LoadLiveView(fixture);
            dynamic vm = Activator.CreateInstance(asm.GetType("NativePrepareFixture.SplitVm", true)!)!;
            view.DataContext = vm;
            var first = (TextBlock)view.FindName("First");
            var second = (TextBlock)view.FindName("Second");
            var third = (TextBlock)view.FindName("Third");
            Assert.Equal(1, (int)vm.Left.SubscriberCount);
            Assert.Equal(1, (int)vm.Right.SubscriberCount);
            vm.Left.Name = "Only left";
            Assert.Equal("Only left", first.Text);
            Assert.Equal("Right", second.Text);
            Assert.Equal("Only left", third.Text);
            vm.Right.Name = "Reconnect";
            Assert.Equal("Only left", second.Text);
            Assert.Equal(0, (int)vm.Right.SubscriberCount);
            Assert.Equal(1, (int)vm.Left.SubscriberCount);
            // A queued delivery from a previous registration must not run after reattachment.
            Task.Run(() => { vm.Left.Name = "Queued"; }).GetAwaiter().GetResult();
            view.DataContext = null;
            view.DataContext = vm;
            int reads = vm.Reads;
            PumpDispatcher(10);
            Assert.Equal(reads, (int)vm.Reads);
            Assert.Equal("Queued", third.Text);
            view.DataContext = null;
            Assert.Equal(0, (int)vm.Left.SubscriberCount);
        });
    }

    [Theory]
    [InlineData("add")]
    [InlineData("remove")]
    [InlineData("replace-context")]
    public void Shared_readers_follow_replacement_from_event_accessors(string action)
    {
        var fixture = NativeTestSchema.Prepare("""
            <StackPanel>
                <TextBlock x:Name="First" Text="{Bind Current.Name}" />
                <TextBlock x:Name="Last" Text="{Bind Current.Name}" />
            </StackPanel>
            """, dataType: "local:Node", extraSource: """
            using System.ComponentModel;
            namespace NativePrepareFixture;
            public sealed class Node(string name) : INotifyPropertyChanged
            {
                private Node? current;
                public Node? Current
                {
                    get => current;
                    set { current = value; handlers?.Invoke(this, new(nameof(Current))); }
                }
                public string Name { get; } = name;
                public System.Action? OnAdd, OnRemove;
                private PropertyChangedEventHandler? handlers;
                public int Listeners => handlers?.GetInvocationList().Length ?? 0;
                public event PropertyChangedEventHandler? PropertyChanged
                {
                    add { OnAdd?.Invoke(); handlers += value; }
                    remove { handlers -= value; OnRemove?.Invoke(); }
                }
            }
            """, implicitProperties: true, implicitExtensions: true, directBindings: true);
        fixture.AssertSuccess(2);
        RunOnSta(() =>
        {
            var (asm, view) = LoadLiveView(fixture);
            dynamic Node(string name) => Activator.CreateInstance(asm.GetType("NativePrepareFixture.Node", true)!, name)!;
            dynamic root = Node("Root"), old = Node("Old"), next = Node("Next"), winner = Node("Winner");
            root.Current = old;
            view.DataContext = root;
            dynamic other = Node("Other");
            if (action == "replace-context")
            {
                other.Current = winner;
                old.OnRemove = (Action)(() => view.DataContext = other);
                view.DataContext = next;
            }
            else
            {
                Action replace = () => root.Current = winner;
                if (action == "add") next.OnAdd = replace;
                else old.OnRemove = replace;
                root.Current = next;
            }
            Assert.Equal("Winner", ((TextBlock)view.FindName("First")).Text);
            Assert.Equal("Winner", ((TextBlock)view.FindName("Last")).Text);
            Assert.Equal(0, (int)old.Listeners);
            Assert.Equal(0, (int)next.Listeners);
            Assert.Equal(1, (int)winner.Listeners);
            view.DataContext = null;
            Assert.Equal(0, (int)winner.Listeners);
            Assert.Equal(0, (int)other.Listeners);
            Assert.Equal(0, (int)root.Listeners);
        });
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void Shared_readers_discard_a_getter_result_or_failure_after_reentrant_replacement(bool fail)
    {
        var fixture = NativeTestSchema.Prepare("""
            <StackPanel>
                <TextBlock x:Name="First" Text="{Bind Current.Name}" />
                <TextBlock x:Name="Last" Text="{Bind Current.Name}" />
            </StackPanel>
            """, dataType: "local:ReentrantVm", extraSource: ModelSource + """

            public sealed class ReentrantVm : INotifyPropertyChanged
            {
                public Customer Old { get; } = new();
                public Customer New { get; } = new() { Name = "New" };
                public bool Fail { get; set; }
                private bool replaced;
                public Customer Current
                {
                    get
                    {
                        if (replaced) return New;
                        replaced = true;
                        PropertyChanged?.Invoke(this, new(nameof(Current)));
                        if (Fail) throw new System.InvalidOperationException();
                        return Old;
                    }
                }
                public event PropertyChangedEventHandler? PropertyChanged;
            }
            """, implicitProperties: true, implicitExtensions: true, directBindings: true);
        fixture.AssertSuccess(2);
        RunOnSta(() =>
        {
            var (asm, view) = LoadLiveView(fixture);
            dynamic vm = Activator.CreateInstance(asm.GetType("NativePrepareFixture.ReentrantVm", true)!)!;
            vm.Fail = fail;
            view.DataContext = vm;
            Assert.Equal("New", ((TextBlock)view.FindName("First")).Text);
            Assert.Equal("New", ((TextBlock)view.FindName("Last")).Text);
            Assert.Equal(0, (int)vm.Old.SubscriberCount);
            Assert.Equal(1, (int)vm.New.SubscriberCount);
            vm.New.Name = "Still live";
            Assert.Equal("Still live", ((TextBlock)view.FindName("First")).Text);
        });
    }
}
