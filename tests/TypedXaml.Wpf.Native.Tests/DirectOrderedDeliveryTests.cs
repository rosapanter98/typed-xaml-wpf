using System;
using System.Collections.Generic;
using System.Threading;
using System.Threading.Tasks;
using System.Windows.Controls;
using System.Windows.Interop;
using System.Windows.Threading;
using Xunit;

namespace TypedXaml.Wpf.Native.Tests;

public sealed partial class DirectBindingTests
{
    [Fact]
    public void Worker_notifications_keep_their_property_when_the_dispatcher_delays_one_and_aborts_another()
    {
        var fixture = PrepareDirect("""
            <StackPanel>
              <TextBlock x:Name="TitleLabel" Text="{Bind Title}" />
              <TextBlock x:Name="QueryLabel" Text="{Bind Query}" />
              <TextBlock x:Name="CountLabel" Text="{Bind Count}" />
            </StackPanel>
            """);
        fixture.AssertSuccess(3);
        RunOnSta(() =>
        {
            var (asm, view) = LoadLiveView(fixture);
            dynamic vm = Activator.CreateInstance(asm.GetType("NativePrepareFixture.DirectVm", true)!)!;
            view.DataContext = vm;
            var title = (TextBlock)view.FindName("TitleLabel");
            var query = (TextBlock)view.FindName("QueryLabel");
            var count = (TextBlock)view.FindName("CountLabel");
            (string, string, string) Read() => (title.Text, query.Text, count.Text);
            Assert.Equal(("Hello", "", "3"), Read());

            var dispatcher = view.Dispatcher;
            var posts = PostFromWorker(dispatcher, () =>
            {
                vm.Title = "delayed";
                vm.Query = "aborted";
                vm.Count = 7;
            });

            // Only Count can run before the checkpoint. A separate FIFO of event
            // args would deliver Title instead, even with one post per change.
            Assert.Equal(3, posts.Count);
            posts[0].Priority = DispatcherPriority.Background;
            Assert.True(posts[1].Abort());
            var checkpoint = dispatcher.InvokeAsync(Read, DispatcherPriority.Normal);
            dispatcher.Invoke(() => { }, DispatcherPriority.ApplicationIdle);
            Assert.Equal(("Hello", "", "7"), checkpoint.Result);
            Assert.Equal(("delayed", "", "7"), Read());
        });
    }

    [Fact]
    public void Concurrent_first_posts_to_two_instances_update_only_their_own_view()
    {
        var fixture = PrepareDirect("""
            <StackPanel>
              <TextBlock x:Name="TitleLabel" Text="{Bind Title}" />
              <TextBlock x:Name="QueryLabel" Text="{Bind Query}" />
            </StackPanel>
            """);
        fixture.AssertSuccess(2);
        RunOnSta(() =>
        {
            var (asm, left) = LoadLiveView(fixture);
            var right = ParseLiveView(asm, fixture.Result.PreparedXaml);
            var type = asm.GetType("NativePrepareFixture.DirectVm", true)!;
            left.DataContext = Activator.CreateInstance(type);
            right.DataContext = Activator.CreateInstance(type);
            using var start = new Barrier(2);
            Task Publish(object model, string value) => Task.Run(() =>
            {
                dynamic vm = model;
                Assert.True(start.SignalAndWait(TimeSpan.FromSeconds(10)));
                vm.Title = value;
                vm.Query = value + " query";
            });

            Task.WhenAll(Publish(left.DataContext!, "left"), Publish(right.DataContext!, "right")).GetAwaiter().GetResult();
            left.Dispatcher.Invoke(() => { }, DispatcherPriority.ApplicationIdle);
            Assert.Equal("left", ((TextBlock)left.FindName("TitleLabel")).Text);
            Assert.Equal("right", ((TextBlock)right.FindName("TitleLabel")).Text);
            Assert.Equal("left query", ((TextBlock)left.FindName("QueryLabel")).Text);
            Assert.Equal("right query", ((TextBlock)right.FindName("QueryLabel")).Text);
        });
    }

    [Fact]
    public void A_worker_change_queued_before_first_load_survives_promotion_to_a_mounted_listener()
    {
        var fixture = PrepareDirect("""<TextBlock x:Name="Label" Text="{Bind Title}" />""");
        fixture.AssertSuccess(1);
        RunOnSta(() =>
        {
            var (asm, view) = LoadLiveView(fixture);
            dynamic vm = Activator.CreateInstance(asm.GetType("NativePrepareFixture.DirectVm", true)!)!;
            var panel = new Grid();
            using var host = new HwndSource(new HwndSourceParameters("Worker") { WindowStyle = 0 }) { RootVisual = panel };
            var dispatcher = view.Dispatcher;
            dispatcher.Invoke(() => { }, DispatcherPriority.Background);

            view.DataContext = vm;
            var label = (TextBlock)view.FindName("Label");
            Assert.False(view.IsLoaded);
            Assert.Null(label.GetBindingExpression(TextBlock.TextProperty));

            // Hold just the transfer so WPF can raise Loaded and replace the weak listener.
            var queued = Assert.Single(PostFromWorker(dispatcher, () => vm.Title = "queued"));
            queued.Priority = DispatcherPriority.Inactive;
            panel.Children.Add(view);
            dispatcher.Invoke(() => { }, DispatcherPriority.Background);
            Assert.True(view.IsLoaded);
            Assert.Equal("Hello", label.Text);
            Assert.Equal(1, (int)vm.SubscriberCount);

            queued.Priority = DispatcherPriority.Normal;
            dispatcher.Invoke(() => { }, DispatcherPriority.Background);
            Assert.Equal("queued", label.Text);
            Assert.Single(PostFromWorker(dispatcher, () => vm.Title = "mounted"));
            dispatcher.Invoke(() => { }, DispatcherPriority.Background);
            Assert.Equal("mounted", label.Text);

            panel.Children.Remove(view);
            Assert.Equal(0, (int)vm.SubscriberCount);
        });
    }

    [Fact]
    public void Loading_the_view_inside_the_first_subscription_leaves_one_removable_listener()
    {
        var fixture = PrepareParity("""<TextBlock x:Name="Label" Text="{Bind Title}" />""", """
            public class TransferVm : INotifyPropertyChanged
            {
                public string Title { get; private set; } = "Original";
                public System.Action? BeforeAdd;
                public int Listeners => changed?.GetInvocationList().Length ?? 0;
                private PropertyChangedEventHandler? changed;
                public event PropertyChangedEventHandler? PropertyChanged
                {
                    add { BeforeAdd?.Invoke(); changed += value; }
                    remove { changed -= value; }
                }
                public void Publish()
                {
                    Title = "Updated";
                    changed?.Invoke(this, new PropertyChangedEventArgs(nameof(Title)));
                }
            }
            """);
        fixture.AssertSuccess(1);
        RunOnSta(() =>
        {
            var (asm, view) = LoadLiveView(fixture);
            dynamic vm = Activator.CreateInstance(asm.GetType("NativePrepareFixture.TransferVm", true)!)!;
            var panel = new Grid();
            using var host = new HwndSource(new HwndSourceParameters("Reentrant") { WindowStyle = 0 }) { RootVisual = panel };
            var dispatcher = view.Dispatcher;
            dispatcher.Invoke(() => { }, DispatcherPriority.ApplicationIdle);
            vm.BeforeAdd = new Action(() =>
            {
                vm.BeforeAdd = null;
                panel.Children.Add(view);
                dispatcher.Invoke(() => { }, DispatcherPriority.ApplicationIdle);
                Assert.True(view.IsLoaded);
            });
            view.DataContext = vm;
            Assert.Equal(1, (int)vm.Listeners);
            Assert.Single(PostFromWorker(dispatcher, () => vm.Publish()));
            dispatcher.Invoke(() => { }, DispatcherPriority.ApplicationIdle);
            Assert.Equal("Updated", ((TextBlock)view.FindName("Label")).Text);
            panel.Children.Remove(view);
            Assert.Equal(0, (int)vm.Listeners);
        });
    }

    private static List<DispatcherOperation> PostFromWorker(Dispatcher dispatcher, Action change)
    {
        return Task.Run(() =>
        {
            int worker = Environment.CurrentManagedThreadId;
            var posts = new List<DispatcherOperation>();
            void Posted(object? sender, DispatcherHookEventArgs e)
            {
                if (Environment.CurrentManagedThreadId == worker && e.Operation.Priority == DispatcherPriority.Normal)
                    posts.Add(e.Operation);
            }

            dispatcher.Hooks.OperationPosted += Posted;
            try { change(); }
            finally { dispatcher.Hooks.OperationPosted -= Posted; }
            return posts;
        }).GetAwaiter().GetResult();
    }
}
