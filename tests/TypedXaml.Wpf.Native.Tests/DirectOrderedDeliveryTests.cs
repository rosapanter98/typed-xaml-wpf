using System;
using System.Collections.Generic;
using System.Runtime.CompilerServices;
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
    public void Nested_dispatcher_pump_preserves_the_checkpoint_and_newer_worker_read()
    {
        var fixture = PrepareWorkerText(batch: false);
        RunOnSta(() =>
        {
            var (asm, view) = LoadLiveView(fixture);
            dynamic vm = Activator.CreateInstance(asm.GetType("NativePrepareFixture.TransferVm", true)!)!;
            view.DataContext = vm;
            var label = (TextBlock)view.FindName("Label");
            var dispatcher = view.Dispatcher;
            var context = new AsyncLocal<string>();
            var trace = new List<string>();
            vm.OnRead = new Action(() =>
            {
                trace.Add($"read {context.Value}");
                if (trace.Count != 1) return;

                // A modal UI loop can run the checkpoint and next read before
                // this getter returns its already captured value.
                dispatcher.Invoke(() => { }, DispatcherPriority.Background);
                trace.Add($"resume {context.Value} {label.Text}");
            });

            Task.Run(() =>
            {
                vm.Value = "outer";
                context.Value = "A";
                vm.Send("Title");
                dispatcher.BeginInvoke(DispatcherPriority.Normal, new Action(() =>
                {
                    trace.Add($"checkpoint {label.Text}");
                    vm.Value = "inner";
                }));
                context.Value = "B";
                vm.Send("Title");
            }).GetAwaiter().GetResult();

            dispatcher.Invoke(() => { }, DispatcherPriority.ApplicationIdle);
            Assert.Equal(new[] { "read A", "checkpoint initial", "read B", "resume A inner" }, trace);
            Assert.Equal("inner", label.Text);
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
    public void A_delayed_post_on_one_dispatcher_does_not_block_the_same_property_on_another()
    {
        var fixture = PrepareDirect("""
            <StackPanel>
              <TextBlock Text="{Bind Title}" />
              <TextBlock x:Name="Label" Text="{Bind Query}" />
            </StackPanel>
            """);
        fixture.AssertSuccess(2);
        RunOnSta(() =>
        {
            var (asm, first) = LoadLiveView(fixture);
            var type = asm.GetType("NativePrepareFixture.DirectVm", true)!;
            dynamic firstModel = first.DataContext = Activator.CreateInstance(type)!;
            var delayed = Assert.Single(PostFromWorker(first.Dispatcher, () => firstModel.Query = "first"));
            delayed.Priority = DispatcherPriority.Inactive;
            RunOnSta(() =>
            {
                var other = ParseLiveView(asm, fixture.Result.PreparedXaml);
                dynamic otherModel = other.DataContext = Activator.CreateInstance(type)!;
                var posted = Assert.Single(PostFromWorker(other.Dispatcher, () => otherModel.Query = "other"));
                other.Dispatcher.Invoke(() => { }, DispatcherPriority.Background);
                Assert.Equal(DispatcherOperationStatus.Completed, posted.Status);
                Assert.Equal("other", ((TextBlock)other.FindName("Label")).Text);
            });
            Assert.Equal(DispatcherOperationStatus.Pending, delayed.Status);
            delayed.Priority = DispatcherPriority.Normal;
            first.Dispatcher.Invoke(() => { }, DispatcherPriority.Background);
            Assert.Equal("first", ((TextBlock)first.FindName("Label")).Text);
        });
    }

    [Fact]
    public void A_delayed_worker_notification_does_not_keep_the_replaced_model_alive()
    {
        var fixture = PrepareWorkerText(batch: false);
        RunOnSta(() =>
        {
            var (asm, view) = LoadLiveView(fixture);
            var type = asm.GetType("NativePrepareFixture.TransferVm", true)!;
            using var host = new HwndSource(new HwndSourceParameters("Replace model") { WindowStyle = 0 }) { RootVisual = view };
            var dispatcher = view.Dispatcher;
            dispatcher.Invoke(() => { }, DispatcherPriority.ApplicationIdle);
            Assert.True(view.IsLoaded);

            var (retired, post) = QueueChange(view, type);
            try
            {
                post.Priority = DispatcherPriority.Inactive;
                dynamic current = Activator.CreateInstance(type)!;
                current.Value = "replacement";
                view.DataContext = current;
                dispatcher.Invoke(() => { }, DispatcherPriority.ApplicationIdle);
                var label = (TextBlock)view.FindName("Label");
                Assert.Equal("replacement", label.Text);
                int reads = current.Reads;

                GC.Collect();
                GC.WaitForPendingFinalizers();
                GC.Collect();
                Assert.Equal(DispatcherOperationStatus.Pending, post.Status);
                Assert.False(retired.IsAlive, "A queued notification retained the previous data context.");

                post.Priority = DispatcherPriority.Normal;
                dispatcher.Invoke(() => { }, DispatcherPriority.Background);
                Assert.Equal(DispatcherOperationStatus.Completed, post.Status);
                Assert.Equal(reads, (int)current.Reads);
                Assert.Equal("replacement", label.Text);
            }
            finally
            {
                if (post.Status == DispatcherOperationStatus.Pending) post.Abort();
            }
        });

        [MethodImpl(MethodImplOptions.NoInlining)]
        static (WeakReference, DispatcherOperation) QueueChange(UserControl view, Type type)
        {
            view.DataContext = Activator.CreateInstance(type)!;
            var retired = new WeakReference(view.DataContext);
            var post = Assert.Single(PostFromWorker(view.Dispatcher, () => ((dynamic)retired.Target!).Send("Title")));
            return (retired, post);
        }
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
