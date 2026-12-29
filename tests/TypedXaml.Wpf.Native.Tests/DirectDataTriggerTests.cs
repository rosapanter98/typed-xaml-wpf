using System;
using System.IO;
using System.Linq;
using System.Reflection;
using System.Runtime.CompilerServices;
using System.Text.RegularExpressions;
using System.Threading;
using System.Threading.Tasks;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Data;
using System.Windows.Interop;
using System.Windows.Markup;
using System.Windows.Media;
using System.Windows.Threading;
using System.Xml.Linq;
using Microsoft.CodeAnalysis;
using Microsoft.CodeAnalysis.CSharp;
using Microsoft.CodeAnalysis.CSharp.Syntax;
using TypedXaml.Wpf.Core.Native;
using Xunit;

namespace TypedXaml.Wpf.Native.Tests;

public sealed partial class DirectDataTriggerTests
{
    private const string ModelSource = """
        using System;
        using System.Collections.ObjectModel;
        using System.ComponentModel;
        using System.Threading;

        namespace NativePrepareFixture;

        public enum LoanStatus { Normal, Urgent, Closed, [Obsolete("Retired status", true)] Retired }

        public sealed class LoanRow : INotifyPropertyChanged
        {
            private string title;
            private bool isOverdue;
            private bool isArchived;
            private LoanStatus status;
            private string tag;
            private int priority;
            private long code;

            public LoanRow(
                string title,
                bool isOverdue = false,
                LoanStatus status = LoanStatus.Normal,
                bool isArchived = false,
                string tag = "",
                int priority = 0,
                long code = 0)
            {
                this.title = title;
                this.isOverdue = isOverdue;
                this.status = status;
                this.isArchived = isArchived;
                this.tag = tag;
                this.priority = priority;
                this.code = code;
            }

            public event PropertyChangedEventHandler? PropertyChanged;

            public int SubscriberCount => PropertyChanged?.GetInvocationList().Length ?? 0;

            public string Title
            {
                get => Volatile.Read(ref title);
                set { Volatile.Write(ref title, value); Raise(nameof(Title)); }
            }

            public bool ThrowOnOverdueRead { get; set; }
            public Action? OnNextOverdueRead { get; set; }
            public int OverdueReads { get; private set; }

            public bool IsOverdue
            {
                get
                {
                    OverdueReads++;
                    var callback = OnNextOverdueRead;
                    OnNextOverdueRead = null;
                    callback?.Invoke();
                    return ThrowOnOverdueRead ? throw new InvalidOperationException("Unavailable") : Volatile.Read(ref isOverdue);
                }
                set { Volatile.Write(ref isOverdue, value); Raise(nameof(IsOverdue)); }
            }

            public bool IsArchived
            {
                get => Volatile.Read(ref isArchived);
                set { Volatile.Write(ref isArchived, value); Raise(nameof(IsArchived)); }
            }

            public LoanStatus Status
            {
                get => (LoanStatus)Volatile.Read(ref System.Runtime.CompilerServices.Unsafe.As<LoanStatus, int>(ref status));
                set
                {
                    Volatile.Write(ref System.Runtime.CompilerServices.Unsafe.As<LoanStatus, int>(ref status), (int)value);
                    Raise(nameof(Status));
                }
            }

            public string Tag
            {
                get => Volatile.Read(ref tag);
                set { Volatile.Write(ref tag, value); Raise(nameof(Tag)); }
            }

            public int Priority
            {
                get => Volatile.Read(ref priority);
                set { Volatile.Write(ref priority, value); Raise(nameof(Priority)); }
            }

            public long Code
            {
                get => Interlocked.Read(ref code);
                set { Interlocked.Exchange(ref code, value); Raise(nameof(Code)); }
            }

            public void RaiseAll() => PropertyChanged?.Invoke(this, new PropertyChangedEventArgs(string.Empty));
            public void NotifyOverdue(bool value)
            {
                isOverdue = value;
                Raise("isoverdue");
            }

            private void Raise(string name) => PropertyChanged?.Invoke(this, new PropertyChangedEventArgs(name));
        }

        public sealed class LoanListVm : INotifyPropertyChanged
        {
            public event PropertyChangedEventHandler? PropertyChanged { add { } remove { } }
            public ObservableCollection<LoanRow> Loans { get; } =
            [
                new LoanRow("Pump", isOverdue: false, status: LoanStatus.Normal),
                new LoanRow("Valve", isOverdue: true, status: LoanStatus.Normal),
                new LoanRow("Sensor", isOverdue: false, status: LoanStatus.Urgent)
            ];
        }
        """;

    private const string TemplateBody = """
        <ItemsControl x:Name="List" ItemsSource="{Bind Loans}">
            <ItemsControl.ItemTemplate>
                <DataTemplate DataType="{x:Type local:LoanRow}">
                    <Border x:Name="Badge" Opacity="1">
                        <TextBlock x:Name="StatusText">
                            <TextBlock.Style>
                                <Style TargetType="TextBlock">
                                    <Setter Property="Foreground" Value="Black" />
                                </Style>
                            </TextBlock.Style>
                        </TextBlock>
                    </Border>
                    <DataTemplate.Triggers>
                        <DataTrigger Binding="{Bind IsOverdue}" Value="True">
                            <Setter TargetName="StatusText" Property="Foreground" Value="Red" />
                        </DataTrigger>
                        <MultiDataTrigger>
                            <MultiDataTrigger.Conditions>
                                <Condition Binding="{wx:Bind Path=IsOverdue}" Value="True" />
                                <Condition Binding="{Bind IsArchived}" Value="False" />
                                <Condition Binding="{Bind Status}" Value="Urgent" />
                            </MultiDataTrigger.Conditions>
                            <Setter TargetName="StatusText" Property="Foreground" Value="Purple" />
                            <Setter TargetName="Badge" Property="Opacity" Value="0.5" />
                        </MultiDataTrigger>
                    </DataTemplate.Triggers>
                </DataTemplate>
            </ItemsControl.ItemTemplate>
        </ItemsControl>
        """;

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void Named_template_triggers_preserve_WPF_precedence_and_follow_worker_edits_on_every_condition(bool direct)
    {
        var fixture = NativeTestSchema.Prepare(TemplateBody, dataType: "local:LoanListVm", extraSource: ModelSource,
            implicitProperties: true, implicitExtensions: true, directBindings: direct, directBindingsReport: direct);
        fixture.AssertSuccess(5);
        Assert.Equal(direct, fixture.Result.PreparedXaml.Contains("__WXSG_DirectTriggers_", StringComparison.Ordinal));
        Assert.Equal(!direct, HasElement(fixture.Result.PreparedXaml, "MultiDataTrigger"));
        Assert.Equal(!direct, HasElement(fixture.Result.PreparedXaml, "DataTrigger"));
        if (direct)
        {
            var triggers = fixture.Result.BindingExplanations.Where(e => e.ReasonCode == "direct-data-trigger").ToArray();
            Assert.Equal(new[] { "{Bind IsOverdue}", "{wx:Bind Path=IsOverdue}", "{Bind IsArchived}", "{Bind Status}" },
                triggers.Select(e => fixture.Input.Text.Substring(e.Span.Start, e.Span.Length)));
            Assert.Contains("Opacity", triggers[3].Message);
        }

        RunOnSta(() =>
        {
            var (asm, view) = LoadLiveView(fixture);
            dynamic vm = Activator.CreateInstance(asm.GetType("NativePrepareFixture.LoanListVm", true)!)!;
            dynamic urgent = Enum.Parse(asm.GetType("NativePrepareFixture.LoanStatus", true)!, "Urgent");
            view.DataContext = vm;
            using var host = new HwndSource(new HwndSourceParameters("NamedTriggers") { WindowStyle = 0, Width = 400, Height = 260 });
            host.RootVisual = view;
            void Pump() => Dispatcher.CurrentDispatcher.Invoke(() => { }, DispatcherPriority.ApplicationIdle);
            Pump();
            var list = (ItemsControl)view.FindName("List");
            var label = FindTextBlock(list, 0);
            var badge = Assert.IsType<Border>(VisualTreeHelper.GetParent(label));
            void Check(Color color, double opacity)
            {
                Pump();
                Assert.Equal(color, ((SolidColorBrush)label.Foreground).Color);
                Assert.Equal(opacity, badge.Opacity);
            }

            Check(Colors.Black, 1);
            if (direct) Assert.Equal(1, (int)vm.Loans[0].SubscriberCount);
            vm.Loans[0].NotifyOverdue(true);
            Check(Colors.Red, 1);
            vm.Loans[0].Status = urgent;
            Check(Colors.Purple, .5);
            Task.Run(() => { vm.Loans[0].IsArchived = true; }).GetAwaiter().GetResult();
            Check(Colors.Red, 1);
            vm.Loans[0].IsArchived = false;
            Check(Colors.Purple, .5);
            vm.Loans[0].IsOverdue = false;
            Check(Colors.Black, 1);
            Assert.Equal(Colors.Red, ((SolidColorBrush)FindTextBlock(list, 1).Foreground).Color);

            // A template trigger observes the item, even when a child has a different context.
            label.DataContext = vm.Loans[1];
            Check(Colors.Black, 1);
            vm.Loans[0].IsOverdue = true;
            Check(Colors.Purple, .5);

            // Neither deactivation nor a new trigger match may erase application locals.
            label.Foreground = Brushes.Green;
            vm.Loans[0].IsOverdue = false;
            Check(Colors.Green, 1);
            label.SetBinding(TextBlock.ForegroundProperty, new Binding(".") { Source = Brushes.Blue });
            vm.Loans[0].IsOverdue = true;
            Check(Colors.Blue, .5);
            Assert.True(BindingOperations.IsDataBound(label, TextBlock.ForegroundProperty));
            BindingOperations.ClearBinding(label, TextBlock.ForegroundProperty);
            Check(Colors.Purple, .5);
            Assert.Equal(BaseValueSource.ParentTemplateTrigger,
                DependencyPropertyHelper.GetValueSource(label, TextBlock.ForegroundProperty).BaseValueSource);
            host.RootVisual = null;
            Pump();
            if (direct) Assert.Equal(0, (int)vm.Loans[0].SubscriberCount);
        });
    }

    [Fact]
    public void Updating_one_condition_does_not_reread_or_reset_unrelated_conditions()
    {
        var fixture = PrepareDirect(TemplateBody);
        fixture.AssertSuccess(5);
        Assert.False(HasElement(fixture.Result.PreparedXaml, "MultiDataTrigger"));
        RunOnSta(() =>
        {
            var (asm, view) = LoadLiveView(fixture);
            dynamic vm = Activator.CreateInstance(asm.GetType("NativePrepareFixture.LoanListVm", true)!)!;
            dynamic row = vm.Loans[1];
            var template = ((ItemsControl)view.FindName("List")).ItemTemplate;
            var presenter = new ContentPresenter { Content = row, ContentTemplate = template };
            presenter.ApplyTemplate();
            var label = (TextBlock)template.FindName("StatusText", presenter);
            Color CurrentColor()
            {
                Dispatcher.CurrentDispatcher.Invoke(() => { }, DispatcherPriority.ApplicationIdle);
                return ((SolidColorBrush)label.Foreground).Color;
            }

            Assert.Equal(Colors.Red, CurrentColor());
            // A later failure reading IsOverdue must affect only a fresh IsOverdue notification.
            int reads = row.OverdueReads;
            row.ThrowOnOverdueRead = true;
            dynamic urgent = Enum.Parse(asm.GetType("NativePrepareFixture.LoanStatus", true)!, "Urgent");
            row.Status = urgent;
            Assert.Equal(Colors.Purple, CurrentColor());
            Task.Run(() =>
            {
                row.IsArchived = true;
                row.Status = urgent;
            }).GetAwaiter().GetResult();
            Assert.Equal(Colors.Red, CurrentColor());
            Assert.Equal(reads, (int)row.OverdueReads);
            row.RaiseAll();
            Assert.Equal(Colors.Black, CurrentColor());
            // The same getter feeds two comparisons. Evaluate it only once per refresh.
            Assert.Equal(reads + 1, (int)row.OverdueReads);
            row.ThrowOnOverdueRead = false;
            Task.Run(() =>
            {
                row.NotifyOverdue(true);
                row.IsArchived = false;
            }).GetAwaiter().GetResult();
            Assert.Equal(Colors.Purple, CurrentColor());
            Assert.Equal(reads + 2, (int)row.OverdueReads);
        });
    }

    [Fact]
    public void Case_insensitive_notifications_still_read_distinct_CLR_getters_and_compare_each_literal()
    {
        var model = ModelSource.Replace("public bool IsOverdue", """
            public bool ISOVERDUE { get; set; }
            public bool IsOverdue
            """, StringComparison.Ordinal);
        var body = TemplateBody.Replace("</DataTemplate.Triggers>", """
                <DataTrigger Binding="{Bind ISOVERDUE}" Value="True">
                    <Setter TargetName="StatusText" Property="FontStyle" Value="Italic" />
                </DataTrigger>
                <DataTrigger Binding="{Bind IsOverdue}" Value="False">
                    <Setter TargetName="StatusText" Property="FontWeight" Value="Bold" />
                </DataTrigger>
            </DataTemplate.Triggers>
            """, StringComparison.Ordinal);
        var fixture = NativeTestSchema.Prepare(body, dataType: "local:LoanListVm", extraSource: model,
            implicitProperties: true, implicitExtensions: true, directBindings: true);
        fixture.AssertSuccess(7);
        Assert.False(HasElement(fixture.Result.PreparedXaml, "DataTrigger"));
        RunOnSta(() =>
        {
            var (asm, view) = LoadLiveView(fixture);
            dynamic vm = Activator.CreateInstance(asm.GetType("NativePrepareFixture.LoanListVm", true)!)!;
            dynamic row = vm.Loans[1];
            var template = ((ItemsControl)view.FindName("List")).ItemTemplate;
            var presenter = new ContentPresenter { Content = row, ContentTemplate = template };
            presenter.ApplyTemplate();
            var label = (TextBlock)template.FindName("StatusText", presenter);
            Assert.Equal(FontStyles.Normal, label.FontStyle);
            Assert.Equal(FontWeights.Normal, label.FontWeight);
            Assert.Equal(Colors.Red, ((SolidColorBrush)label.Foreground).Color);
            int reads = row.OverdueReads;
            row.ISOVERDUE = true;
            row.NotifyOverdue(false);
            Assert.Equal(FontStyles.Italic, label.FontStyle);
            Assert.Equal(FontWeights.Bold, label.FontWeight);
            Assert.Equal(Colors.Black, ((SolidColorBrush)label.Foreground).Color);
            Assert.Equal(reads + 1, (int)row.OverdueReads);
        });
    }

    [Theory]
    [InlineData(false, false, "deliver")]
    [InlineData(true, false, "deliver")]
    [InlineData(false, true, "deliver")]
    [InlineData(true, true, "deliver")]
    [InlineData(false, false, "abort")]
    [InlineData(false, true, "abort")]
    [InlineData(false, false, "throw")]
    [InlineData(false, true, "throw")]
    public void Trigger_recycling_uses_the_replacement_rows_first_pending_context(bool shared, bool profiled, string previous)
    {
        var fixture = DirectBindingTests.PrepareQueuedTargets(PrepareDirect(TemplateBody), true,
            shared ? Core.Emission.WpfNativeDirectBindingEmitter.SharedDispatcherQueueSymbol : "DEFAULT_QUEUE",
            "DEBUG", profiled ? ProfileSymbol : "NO_PROFILE");
        RunOnSta(() =>
        {
            var (asm, view) = LoadLiveView(fixture);
            dynamic vm = Activator.CreateInstance(asm.GetType("NativePrepareFixture.LoanListVm", true)!)!;
            dynamic first = vm.Loans[0], second = vm.Loans[1];
            var template = ((ItemsControl)view.FindName("List")).ItemTemplate;
            var presenter = new ContentPresenter { Content = first, ContentTemplate = template };
            presenter.ApplyTemplate();
            var label = (TextBlock)template.FindName("StatusText", presenter);
            var tag = new AsyncLocal<string?>();
            DispatcherOperation? oldPost = null;
            void Posted(object? sender, DispatcherHookEventArgs e)
            {
                if (view.Dispatcher.CheckAccess() || e.Operation.Priority != DispatcherPriority.Normal) return;
                oldPost = e.Operation;
                if (previous == "throw") throw new InvalidOperationException("Posted before failure");
            }
            view.Dispatcher.Hooks.OperationPosted += Posted;
            try
            {
                void Publish() => Task.Run(() => { tag.Value = "old"; first.IsOverdue = true; }).GetAwaiter().GetResult();
                if (previous == "throw")
                    Assert.Equal("Posted before failure", Assert.Throws<InvalidOperationException>(Publish).Message);
                else Publish();
            }
            finally { view.Dispatcher.Hooks.OperationPosted -= Posted; }
            Assert.NotNull(oldPost);
            presenter.DataContext = second;
            string? observed = null;
            second.OnNextOverdueRead = (Action)(() => observed = tag.Value);
            Task.Run(() =>
            {
                tag.Value = "new";
                second.IsOverdue = true;
                tag.Value = "later";
                second.IsOverdue = false;
            }).GetAwaiter().GetResult();
            if (previous == "abort") Assert.True(oldPost.Abort());
            view.Dispatcher.Invoke(() => { }, DispatcherPriority.ApplicationIdle);
            Assert.Equal("new", observed);
            Assert.Equal(Colors.Black, ((SolidColorBrush)label.Foreground).Color);
        });
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void Failed_dispatch_releases_other_trigger_reservations_even_during_retry(bool duringRetry)
    {
        var fixture = DirectBindingTests.PrepareQueuedTargets(PrepareDirect(TemplateBody), shared: false);
        RunOnSta(() =>
        {
            var (asm, view) = LoadLiveView(fixture);
            dynamic vm = Activator.CreateInstance(asm.GetType("NativePrepareFixture.LoanListVm", true)!)!;
            dynamic first = vm.Loans[0], second = vm.Loans[2];
            var template = ((ItemsControl)view.FindName("List")).ItemTemplate;
            var a = new ContentPresenter { Content = first, ContentTemplate = template };
            var b = new ContentPresenter { Content = second, ContentTemplate = template };
            a.ApplyTemplate();
            b.ApplyTemplate();
            var label = (TextBlock)template.FindName("StatusText", b);
            var dispatcher = view.Dispatcher;
            int attempts = 0;
            void Posted(object? sender, DispatcherHookEventArgs e)
            {
                if (dispatcher.CheckAccess() || e.Operation.Priority != DispatcherPriority.Normal) return;
                attempts++;
                e.Operation.Abort();
                if (duringRetry && attempts == 1) return;
                second.IsOverdue = true;
                throw new InvalidOperationException("Failed post");
            }
            dispatcher.Hooks.OperationPosted += Posted;
            try
            {
                void Publish() => Task.Run(() => { first.IsOverdue = true; }).GetAwaiter().GetResult();
                if (duringRetry) Publish();
                else Assert.Equal("Failed post", Assert.Throws<InvalidOperationException>(Publish).Message);
            }
            finally { dispatcher.Hooks.OperationPosted -= Posted; }
            Assert.Equal(duringRetry ? 2 : 1, attempts);
            Assert.Equal(Colors.Black, ((SolidColorBrush)label.Foreground).Color);
            Task.Run(() => { second.IsOverdue = true; }).GetAwaiter().GetResult();
            dispatcher.Invoke(() => { }, DispatcherPriority.ApplicationIdle);
            Assert.Equal(Colors.Purple, ((SolidColorBrush)label.Foreground).Color);
            GC.KeepAlive(a);
            GC.KeepAlive(b);
        });
    }

    [Fact]
    public void Queued_worker_notifications_do_not_reread_a_replaced_or_reconnected_row()
    {
        var fixture = PrepareDirect(TemplateBody);
        fixture.AssertSuccess(5);
        Assert.False(HasElement(fixture.Result.PreparedXaml, "MultiDataTrigger"));
        RunOnSta(() =>
        {
            var (asm, view) = LoadLiveView(fixture);
            dynamic vm = Activator.CreateInstance(asm.GetType("NativePrepareFixture.LoanListVm", true)!)!;
            dynamic old = vm.Loans[0];
            dynamic row = vm.Loans[1];
            var template = ((ItemsControl)view.FindName("List")).ItemTemplate;
            var presenter = new ContentPresenter { Content = old, ContentTemplate = template };
            presenter.ApplyTemplate();
            var label = (TextBlock)template.FindName("StatusText", presenter);
            void Pump() => Dispatcher.CurrentDispatcher.Invoke(() => { }, DispatcherPriority.ApplicationIdle);
            Pump();
            Task.Run(() => { old.IsOverdue = true; }).GetAwaiter().GetResult();
            presenter.DataContext = row;
            int reads = row.OverdueReads;
            Task.Run(() => { row.Title = "An unrelated change"; }).GetAwaiter().GetResult();
            Pump();
            Assert.Equal(reads, (int)row.OverdueReads);
            Assert.Equal(Colors.Red, ((SolidColorBrush)label.Foreground).Color);

            Task.Run(() => { row.IsOverdue = false; }).GetAwaiter().GetResult();
            presenter.DataContext = BindingOperations.DisconnectedSource;
            presenter.DataContext = row;
            reads = row.OverdueReads;
            Pump();
            Assert.Equal(reads, (int)row.OverdueReads);
            Assert.Equal(Colors.Black, ((SolidColorBrush)label.Foreground).Color);
            Task.Run(() => { row.IsOverdue = true; }).GetAwaiter().GetResult();
            Pump();
            Assert.Equal(reads + 1, (int)row.OverdueReads);
            Assert.Equal(Colors.Red, ((SolidColorBrush)label.Foreground).Color);
        });
    }

    [Theory]
    [InlineData(false, 0)] // Removing A restores A.
    [InlineData(false, 2)] // Removing A selects C.
    [InlineData(true, 2)]  // Adding B selects C.
    [InlineData(true, 1)]  // Adding B selects C and then B again.
    public void Reentrant_subscription_changes_leave_only_the_current_template_row_active(bool duringAdd, int finalIndex)
    {
        var model = ModelSource.Replace("public event PropertyChangedEventHandler? PropertyChanged;", """
            private PropertyChangedEventHandler? handlers;
            public Action? OnNextSubscriptionChange { get; set; }
            public event PropertyChangedEventHandler? PropertyChanged
            {
                add { ChangeSubscription(); handlers += value; }
                remove { handlers -= value; ChangeSubscription(); }
            }
            private void ChangeSubscription()
            {
                var callback = OnNextSubscriptionChange;
                OnNextSubscriptionChange = null;
                callback?.Invoke();
            }
            """, StringComparison.Ordinal).Replace("PropertyChanged?.", "handlers?.", StringComparison.Ordinal);
        var fixture = NativeTestSchema.Prepare(TemplateBody, dataType: "local:LoanListVm", extraSource: model,
            implicitProperties: true, implicitExtensions: true, directBindings: true);
        fixture.AssertSuccess(5);
        Assert.False(HasElement(fixture.Result.PreparedXaml, "MultiDataTrigger"));
        RunOnSta(() =>
        {
            var (asm, view) = LoadLiveView(fixture);
            dynamic vm = Activator.CreateInstance(asm.GetType("NativePrepareFixture.LoanListVm", true)!)!;
            dynamic old = vm.Loans[0];
            dynamic requested = vm.Loans[1];
            dynamic current = vm.Loans[finalIndex];
            var template = ((ItemsControl)view.FindName("List")).ItemTemplate;
            var presenter = new ContentPresenter { Content = old, ContentTemplate = template };
            presenter.ApplyTemplate();
            var label = (TextBlock)template.FindName("StatusText", presenter);
            void Pump() => Dispatcher.CurrentDispatcher.Invoke(() => { }, DispatcherPriority.ApplicationIdle);
            Pump();
            Task.Run(() => { old.RaiseAll(); }).GetAwaiter().GetResult();
            dynamic hook = duringAdd ? requested : old;
            hook.OnNextSubscriptionChange = (Action)(() =>
            {
                if (finalIndex == 1) presenter.DataContext = vm.Loans[2];
                presenter.DataContext = current;
            });
            presenter.DataContext = requested;
            Pump();
            Assert.Same((object)current, presenter.DataContext);
            Assert.Equal(finalIndex == 1 ? Colors.Red : Colors.Black, ((SolidColorBrush)label.Foreground).Color);
            if (finalIndex != 1) Assert.Equal(0, (int)requested.OverdueReads);
            for (var i = 0; i < 3; i++)
                Assert.Equal(i == finalIndex ? 1 : 0, (int)vm.Loans[i].SubscriberCount);

            Task.Run(() => { current.IsOverdue = finalIndex != 1; }).GetAwaiter().GetResult();
            Pump();
            var expected = finalIndex switch { 0 => Colors.Red, 1 => Colors.Black, _ => Colors.Purple };
            Assert.Equal(expected, ((SolidColorBrush)label.Foreground).Color);
        });
    }

    [Fact]
    public void Replacing_a_never_loaded_template_releases_the_old_target_and_its_row_listener()
    {
        var fixture = PrepareDirect("""
            <UserControl.Resources>
                <DataTemplate x:Key="Empty"><TextBlock /></DataTemplate>
            </UserControl.Resources>
            """ + TemplateBody);
        fixture.AssertSuccess(5);
        RunOnSta(() =>
        {
            var (asm, view) = LoadLiveView(fixture);
            dynamic vm = Activator.CreateInstance(asm.GetType("NativePrepareFixture.LoanListVm", true)!)!;
            var presenter = new ContentPresenter { Content = vm.Loans[1] };
            var template = ((ItemsControl)view.FindName("List")).ItemTemplate;
            var empty = (DataTemplate)view.Resources["Empty"];

            // A detached presenter can replace its visual tree without ever raising Unloaded.
            var discarded = ShowTarget(presenter, template);
            Assert.False(presenter.IsLoaded);
            Assert.Equal(1, (int)vm.Loans[1].SubscriberCount);
            presenter.ContentTemplate = empty;
            presenter.ApplyTemplate();
            Assert.Equal(0, (int)vm.Loans[1].SubscriberCount);
            presenter.Content = vm.Loans[0];
            presenter.ApplyTemplate();
            Assert.Equal(0, (int)vm.Loans[0].SubscriberCount);
            for (var i = 0; i < 6 && discarded.IsAlive; i++)
            {
                Dispatcher.CurrentDispatcher.Invoke(() => { }, DispatcherPriority.ApplicationIdle);
                GC.Collect();
                GC.WaitForPendingFinalizers();
                GC.Collect();
            }
            Assert.False(discarded.IsAlive, "The presenter retained its discarded trigger target.");

            presenter.ContentTemplate = template;
            presenter.ApplyTemplate();
            Assert.Equal(1, (int)vm.Loans[0].SubscriberCount);
            var label = (TextBlock)template.FindName("StatusText", presenter);
            Assert.Equal(Colors.Black, ((SolidColorBrush)label.Foreground).Color);
            vm.Loans[0].IsOverdue = true;
            Assert.Equal(Colors.Red, ((SolidColorBrush)label.Foreground).Color);
        });

        [MethodImpl(MethodImplOptions.NoInlining)]
        static WeakReference ShowTarget(ContentPresenter presenter, DataTemplate template)
        {
            presenter.ContentTemplate = template;
            presenter.ApplyTemplate();
            var label = (TextBlock)template.FindName("StatusText", presenter);
            Assert.Equal(Colors.Red, ((SolidColorBrush)label.Foreground).Color);
            return new WeakReference(label);
        }
    }

    [Fact]
    public void Hiding_the_first_named_target_keeps_the_other_template_setters_live()
    {
        var body = TemplateBody.Replace("""<TextBlock x:Name="StatusText">""", """
            <TabControl x:Name="Tabs" SelectedIndex="0">
                <TabItem Header="Status">
                    <TextBlock x:Name="StatusText">
            """, StringComparison.Ordinal).Replace("</TextBlock>", """
                    </TextBlock>
                </TabItem>
                <TabItem Header="Other"><TextBlock /></TabItem>
            </TabControl>
            """, StringComparison.Ordinal);
        var fixture = PrepareDirect(body);
        fixture.AssertSuccess(5);
        RunOnSta(() =>
        {
            var (asm, view) = LoadLiveView(fixture);
            dynamic vm = Activator.CreateInstance(asm.GetType("NativePrepareFixture.LoanListVm", true)!)!;
            dynamic row = vm.Loans[2];
            row.IsOverdue = true;
            var template = ((ItemsControl)view.FindName("List")).ItemTemplate;
            var presenter = new ContentPresenter { Content = row, ContentTemplate = template };
            using var host = new HwndSource(new HwndSourceParameters("TabbedTriggers") { WindowStyle = 0, Width = 400, Height = 260 });
            host.RootVisual = presenter;
            void Pump() => Dispatcher.CurrentDispatcher.Invoke(() => { }, DispatcherPriority.ApplicationIdle);
            Pump();
            var tabs = (TabControl)template.FindName("Tabs", presenter);
            var label = (TextBlock)template.FindName("StatusText", presenter);
            var badge = (Border)template.FindName("Badge", presenter);
            Assert.True(label.IsLoaded);
            Assert.Equal(.5, badge.Opacity);

            tabs.SelectedIndex = 1;
            Pump();
            Assert.False(label.IsLoaded);
            Assert.True(badge.IsLoaded);
            row.IsOverdue = false;
            Pump();
            Assert.Equal(1, badge.Opacity);
            tabs.SelectedIndex = 0;
            Pump();
            Assert.Equal(Colors.Black, ((SolidColorBrush)label.Foreground).Color);
            Assert.Equal(1, (int)row.SubscriberCount);
            host.RootVisual = null;
            Pump();
            Assert.Equal(0, (int)row.SubscriberCount);
        });
    }

    private static NativeFixture PrepareInlineAndTemplateTriggers()
    {
        var body = TemplateBody.Replace("</Style>", """
                <Style.Triggers>
                    <DataTrigger Binding="{Bind IsOverdue}" Value="True">
                        <Setter Property="FontWeight" Value="Bold" />
                    </DataTrigger>
                </Style.Triggers>
            </Style>
            """, StringComparison.Ordinal);
        var fixture = PrepareDirect(body);
        fixture.AssertSuccess(6);
        Assert.False(HasElement(fixture.Result.PreparedXaml, "DataTrigger"));
        Assert.False(HasElement(fixture.Result.PreparedXaml, "MultiDataTrigger"));
        return fixture;
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void Sharing_an_inline_style_moves_its_listener_and_preserves_the_template_owner(bool direct)
    {
        var fixture = NativeTestSchema.Prepare("""
            <ItemsControl x:Name="List" ItemsSource="{Bind Loans}">
                <ItemsControl.ItemTemplate>
                    <DataTemplate DataType="{x:Type local:LoanRow}">
                        <StackPanel>
                            <TextBlock x:Name="First">
                                <TextBlock.Style>
                                    <Style TargetType="TextBlock">
                                        <Style.Setters>
                                            <Setter Property="FontWeight" Value="Normal"/>
                                        </Style.Setters>
                                        <Style.Triggers>
                                            <DataTrigger Binding="{Bind IsOverdue}" Value="True">
                                                <Setter Property="FontWeight" Value="Bold"/>
                                            </DataTrigger>
                                        </Style.Triggers>
                                    </Style>
                                </TextBlock.Style>
                            </TextBlock>
                            <TextBlock x:Name="Second"/>
                        </StackPanel>
                        <DataTemplate.Triggers>
                            <DataTrigger Binding="{Bind IsArchived}" Value="True">
                                <Setter TargetName="Second" Property="Opacity" Value="0.5"/>
                            </DataTrigger>
                        </DataTemplate.Triggers>
                    </DataTemplate>
                </ItemsControl.ItemTemplate>
            </ItemsControl>
            """, dataType: "local:LoanListVm", extraSource: ModelSource, implicitProperties: true,
            implicitExtensions: true, directBindings: direct);
        fixture.AssertSuccess(3);
        Assert.Equal(!direct, HasElement(fixture.Result.PreparedXaml, "DataTrigger"));
        RunOnSta(() =>
        {
            var (asm, view) = LoadLiveView(fixture);
            dynamic vm = Activator.CreateInstance(asm.GetType("NativePrepareFixture.LoanListVm", true)!)!;
            dynamic row = vm.Loans[1], other = vm.Loans[0];
            var template = ((ItemsControl)view.FindName("List")).ItemTemplate;
            var presenter = new ContentPresenter { Content = row, ContentTemplate = template };
            presenter.ApplyTemplate();
            var first = (TextBlock)template.FindName("First", presenter);
            var second = (TextBlock)template.FindName("Second", presenter);
            var shared = first.Style;
            Assert.Equal(FontWeights.Bold, first.FontWeight);
            first.Style = null;
            if (direct) Assert.Equal(1, (int)row.SubscriberCount);
            second.Style = shared;
            Assert.Equal(FontWeights.Bold, second.FontWeight);
            Assert.Equal(1, second.Opacity);
            second.DataContext = other;
            Assert.Equal(FontWeights.Normal, second.FontWeight);
            row.IsArchived = true;
            Assert.Equal(.5, second.Opacity);
            Assert.Equal(FontWeights.Normal, second.FontWeight);
            other.IsOverdue = true;
            Assert.Equal(FontWeights.Bold, second.FontWeight);
            second.Style = null;
            if (direct) Assert.Equal(0, (int)other.SubscriberCount);
            Assert.Equal(.5, second.Opacity);
            row.IsArchived = false;
            Assert.Equal(1, second.Opacity);
            first.ClearValue(FrameworkElement.StyleProperty);
            Assert.Equal(FontWeights.Bold, first.FontWeight);
            row.IsOverdue = false;
            Assert.Equal(FontWeights.Normal, first.FontWeight);
        });
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void Discarding_a_never_mounted_template_removes_both_handlers_from_a_silent_row(bool idleBeforeDrop)
    {
        var fixture = PrepareInlineAndTemplateTriggers();
        RunOnSta(() =>
        {
            var (asm, view) = LoadLiveView(fixture);
            dynamic vm = Activator.CreateInstance(asm.GetType("NativePrepareFixture.LoanListVm", true)!)!;
            dynamic row = vm.Loans[1];
            var template = ((ItemsControl)view.FindName("List")).ItemTemplate;
            var (presenter, label) = Discard(template, (object)row, idleBeforeDrop);
            for (var i = 0; i < 6 && (presenter.IsAlive || label.IsAlive); i++)
            {
                GC.Collect();
                GC.WaitForPendingFinalizers();
                GC.Collect();
                Dispatcher.CurrentDispatcher.Invoke(() => { }, DispatcherPriority.ApplicationIdle);
            }
            Assert.False(presenter.IsAlive);
            Assert.False(label.IsAlive);

            DirectBindingTests.ScheduleWeakListenerCleanup();
            if (row.SubscriberCount != 0)
            {
                var frame = new DispatcherFrame();
                var timeout = 50;
                var timer = new DispatcherTimer { Interval = TimeSpan.FromMilliseconds(20) };
                timer.Tick += (_, _) =>
                {
                    if (--timeout > 0 && row.SubscriberCount != 0) return;
                    timer.Stop();
                    frame.Continue = false;
                };
                timer.Start();
                Dispatcher.PushFrame(frame);
            }
            Assert.Equal(0, (int)row.SubscriberCount);
            GC.KeepAlive((object)row);
        });

        [MethodImpl(MethodImplOptions.NoInlining)]
        static (WeakReference Presenter, WeakReference Label) Discard(DataTemplate template, object row, bool idleBeforeDrop)
        {
            var presenter = new ContentPresenter { Content = row, ContentTemplate = template };
            presenter.ApplyTemplate();
            var label = (TextBlock)template.FindName("StatusText", presenter);
            // WPF's registration-time cleanup may run before the template is discarded.
            if (idleBeforeDrop)
                Dispatcher.CurrentDispatcher.Invoke(() => { }, DispatcherPriority.ApplicationIdle);
            Assert.False(presenter.IsLoaded);
            Assert.Equal(Colors.Red, ((SolidColorBrush)label.Foreground).Color);
            Assert.Equal(FontWeights.Bold, label.FontWeight);
            Assert.Equal(2, (int)((dynamic)row).SubscriberCount);
            return (new WeakReference(presenter), new WeakReference(label));
        }
    }

    [Fact]
    public void Disconnected_template_and_inline_triggers_drop_listeners_and_ignore_queued_worker_updates()
    {
        var fixture = PrepareInlineAndTemplateTriggers();
        RunOnSta(() =>
        {
            var (asm, view) = LoadLiveView(fixture);
            dynamic vm = Activator.CreateInstance(asm.GetType("NativePrepareFixture.LoanListVm", true)!)!;
            dynamic old = vm.Loans[1];
            dynamic next = vm.Loans[0];
            var template = ((ItemsControl)view.FindName("List")).ItemTemplate;
            var presenter = new ContentPresenter { Content = old, ContentTemplate = template };
            presenter.ApplyTemplate();
            var label = (TextBlock)template.FindName("StatusText", presenter);
            void Check(bool overdue)
            {
                Dispatcher.CurrentDispatcher.Invoke(() => { }, DispatcherPriority.ApplicationIdle);
                Assert.Equal(overdue ? Colors.Red : Colors.Black, ((SolidColorBrush)label.Foreground).Color);
                Assert.Equal(overdue ? FontWeights.Bold : FontWeights.Normal, label.FontWeight);
            }

            Check(true);
            Assert.Equal(2, (int)old.SubscriberCount);
            Task.Run(() => { old.IsOverdue = false; }).GetAwaiter().GetResult();
            // WPF suppresses DataContextChanged for this sentinel, even while still mounted.
            presenter.DataContext = BindingOperations.DisconnectedSource;
            Assert.Equal(0, (int)old.SubscriberCount);
            Check(true);
            old.RaiseAll();
            Check(true);
            presenter.DataContext = null;
            Check(false);
            presenter.DataContext = next;
            Assert.Equal(2, (int)next.SubscriberCount);
            next.IsOverdue = true;
            Check(true);
        });
    }

    [Fact]
    public void Enum_names_differing_only_by_case_use_WPF_literal_resolution()
    {
        var model = ModelSource.Replace("Normal, Urgent, Closed", "Normal, Urgent = 4, URGENT = 3, Closed = 5",
            StringComparison.Ordinal);
        var fixture = NativeTestSchema.Prepare(TemplateBody, dataType: "local:LoanListVm", extraSource: model,
            implicitProperties: true, implicitExtensions: true, directBindings: true);
        fixture.AssertSuccess(5);
        Assert.True(HasElement(fixture.Result.PreparedXaml, "MultiDataTrigger"));
        RunOnSta(() =>
        {
            var (asm, view) = LoadLiveView(fixture);
            dynamic vm = Activator.CreateInstance(asm.GetType("NativePrepareFixture.LoanListVm", true)!)!;
            var enumType = asm.GetType("NativePrepareFixture.LoanStatus", true)!;
            vm.Loans[1].Status = (dynamic)new System.ComponentModel.EnumConverter(enumType).ConvertFromInvariantString("Urgent")!;
            var presenter = new ContentPresenter
            {
                Content = vm.Loans[1],
                ContentTemplate = ((ItemsControl)view.FindName("List")).ItemTemplate
            };
            presenter.ApplyTemplate();
            Dispatcher.CurrentDispatcher.Invoke(() => { }, DispatcherPriority.ApplicationIdle);
            var label = (TextBlock)presenter.ContentTemplate.FindName("StatusText", presenter);
            Assert.Equal(Colors.Purple, ((SolidColorBrush)label.Foreground).Color);
        });
    }

    [Fact]
    public void Named_trigger_uses_the_item_when_the_target_style_supplies_a_null_context()
    {
        var body = TemplateBody.Replace("""<Style TargetType="TextBlock">""", """
            <Style TargetType="TextBlock">
                <Setter Property="DataContext" Value="{x:Null}" />
            """, StringComparison.Ordinal);
        CheckOverdueSetter(PrepareDirect(body), 5);
    }

    [Fact]
    public void Qualified_template_setter_targets_the_dependency_property_even_with_a_hidden_CLR_wrapper()
    {
        var body = TemplateBody.Replace("<TextBlock x:Name", "<local:HiddenLabel x:Name", StringComparison.Ordinal)
            .Replace("</TextBlock>", "</local:HiddenLabel>", StringComparison.Ordinal)
            .Replace("""TargetName="StatusText" Property="Foreground" """,
                """TargetName="StatusText" Property="TextBlock.Foreground" """, StringComparison.Ordinal);
        var fixture = NativeTestSchema.Prepare(body, dataType: "local:LoanListVm", extraSource: ModelSource + """

            public sealed class HiddenLabel : System.Windows.Controls.TextBlock
            {
                public new System.Windows.Media.Brush Foreground { get; set; }
            }
            """, implicitProperties: true, implicitExtensions: true, directBindings: true);
        CheckOverdueSetter(fixture, 5);
    }

    [Fact]
    public void Dependency_property_condition_updates_even_if_the_row_also_implements_INPC()
    {
        var fixture = NativeTestSchema.Prepare("""
            <ItemsControl x:Name="List" ItemsSource="{Binding Loans}">
                <ItemsControl.ItemTemplate>
                    <DataTemplate DataType="{x:Type local:LoanRow}">
                        <TextBlock x:Name="StatusText" />
                        <DataTemplate.Triggers>
                            <DataTrigger Binding="{Bind IsOverdue}" Value="True">
                                <Setter TargetName="StatusText" Property="Foreground" Value="Red" />
                            </DataTrigger>
                        </DataTemplate.Triggers>
                    </DataTemplate>
                </ItemsControl.ItemTemplate>
            </ItemsControl>
            """, dataType: "local:LoanListVm", extraSource: """
            using System.ComponentModel;
            using System.Windows;
            namespace NativePrepareFixture;
            public sealed class LoanListVm { public LoanRow[] Loans { get; } = [new LoanRow()]; }
            public sealed class LoanRow : DependencyObject, INotifyPropertyChanged
            {
                public event PropertyChangedEventHandler PropertyChanged { add { } remove { } }
                public static readonly DependencyProperty IsOverdueProperty =
                    DependencyProperty.Register(nameof(IsOverdue), typeof(bool), typeof(LoanRow));
                public bool IsOverdue
                {
                    get => (bool)GetValue(IsOverdueProperty);
                    set => SetValue(IsOverdueProperty, value);
                }
            }
            """, implicitProperties: true, implicitExtensions: true, directBindings: true);
        CheckOverdueSetter(fixture, 1);
    }

    private static void CheckOverdueSetter(NativeFixture fixture, int bindings)
    {
        fixture.AssertSuccess(bindings);
        RunOnSta(() =>
        {
            var (asm, view) = LoadLiveView(fixture);
            dynamic vm = Activator.CreateInstance(asm.GetType("NativePrepareFixture.LoanListVm", true)!)!;
            view.DataContext = vm;
            using var host = new HwndSource(new HwndSourceParameters("OverdueSetter") { WindowStyle = 0, Width = 400, Height = 260 });
            host.RootVisual = view;
            void Pump() => Dispatcher.CurrentDispatcher.Invoke(() => { }, DispatcherPriority.ApplicationIdle);
            Pump();
            var label = FindTextBlock((ItemsControl)view.FindName("List"), 0);
            var initial = label.Foreground;
            vm.Loans[0].IsOverdue = true;
            Pump();
            Assert.Equal(Colors.Red, ((SolidColorBrush)label.Foreground).Color);
            vm.Loans[0].IsOverdue = false;
            Pump();
            Assert.Equal(initial, label.Foreground);
        });
    }

    [Fact]
    public void An_obsolete_enum_literal_does_not_break_generated_CSharp()
    {
        var fixture = PrepareDirect(TemplateBody.Replace("Value=\"Urgent\"", "Value=\"Retired\"", StringComparison.Ordinal));
        fixture.AssertSuccess(5);
    }

    [Fact]
    public void MultiDataTrigger_in_an_inline_style_uses_the_same_compiled_tests_and_a_single_listener()
    {
        var fixture = PrepareDirect("""
            <ItemsControl x:Name="List" ItemsSource="{Bind Loans}">
                <ItemsControl.ItemTemplate>
                    <DataTemplate DataType="{x:Type local:LoanRow}">
                        <TextBlock>
                            <TextBlock.Style>
                                <Style TargetType="TextBlock">
                                    <Style.Triggers>
                                        <MultiDataTrigger>
                                            <MultiDataTrigger.Conditions>
                                                <Condition Binding="{Bind Priority}" Value="3" />
                                                <Condition Binding="{Bind Tag}" Value="VIP" />
                                            </MultiDataTrigger.Conditions>
                                            <MultiDataTrigger.Setters>
                                                <Setter Property="FontWeight" Value="Bold" />
                                            </MultiDataTrigger.Setters>
                                        </MultiDataTrigger>
                                    </Style.Triggers>
                                </Style>
                            </TextBlock.Style>
                        </TextBlock>
                    </DataTemplate>
                </ItemsControl.ItemTemplate>
            </ItemsControl>
            """);
        fixture.AssertSuccess(3);
        Assert.DoesNotContain("MultiDataTrigger", fixture.Result.PreparedXaml);
        Assert.Contains("__WXSG_DirectTriggers_", fixture.Result.PreparedXaml);
        RunOnSta(() =>
        {
            var (asm, view) = LoadLiveView(fixture);
            dynamic vm = Activator.CreateInstance(asm.GetType("NativePrepareFixture.LoanListVm", true)!)!;
            view.DataContext = vm;
            using var host = new HwndSource(new HwndSourceParameters("MultiTriggers") { WindowStyle = 0, Width = 400, Height = 260 });
            host.RootVisual = view;
            Dispatcher.CurrentDispatcher.Invoke(() => { }, DispatcherPriority.Loaded);
            var label = FindTextBlock((ItemsControl)view.FindName("List"), 0);
            Assert.Equal(1, (int)vm.Loans[0].SubscriberCount);
            vm.Loans[0].Tag = "VIP";
            Assert.Equal(FontWeights.Normal, label.FontWeight);
            vm.Loans[0].Priority = 3;
            Assert.Equal(FontWeights.Bold, label.FontWeight);
            vm.Loans[0].Tag = "";
            Assert.Equal(FontWeights.Normal, label.FontWeight);

            host.RootVisual = null;
            Dispatcher.CurrentDispatcher.Invoke(() => { }, DispatcherPriority.ApplicationIdle);
            label.DataContext = vm.Loans[1];
            vm.Loans[1].Tag = "VIP";
            vm.Loans[1].Priority = 3;
            Assert.Equal(0, (int)vm.Loans[1].SubscriberCount);
            host.RootVisual = view;
            Dispatcher.CurrentDispatcher.Invoke(() => { }, DispatcherPriority.ApplicationIdle);
            Assert.Equal(FontWeights.Bold, label.FontWeight);
        });
    }

    [Theory]
    [InlineData("Binding=\"{Bind Status}\"", "Binding=\"{Binding Status}\"", 4)]
    [InlineData("x:Name=\"Badge\"", "x:Name=\"Badge\" DataContext=\"{Binding}\"", 5)]
    [InlineData("Value=\"Purple\"", "Value=\"{DynamicResource Accent}\"", 5)]
    [InlineData("TargetName=\"Badge\"", "TargetName=\"Missing\"", 5)]
    [InlineData("Binding=\"{Bind Status}\"", "Binding=\"{Bind Status, Mode=OneWay}\"", 5)]
    public void Unsupported_member_keeps_the_entire_template_collection_in_WPF(string from, string to, int bindings)
    {
        var fixture = PrepareDirect(TemplateBody.Replace(from, to, StringComparison.Ordinal));
        fixture.AssertSuccess(bindings);
        Assert.Contains("DataTemplate.Triggers", fixture.Result.PreparedXaml);
        Assert.Contains("MultiDataTrigger.Conditions", fixture.Result.PreparedXaml);
        Assert.DoesNotContain("__WXSG_DirectTriggers_", fixture.Result.PreparedXaml);
    }

    [Fact]
    public void Invalid_typed_multi_condition_is_still_diagnosed()
    {
        var fixture = PrepareDirect(TemplateBody.Replace("{Bind Status}", "{Bind Statuz}", StringComparison.Ordinal));
        fixture.AssertFailure("TX0215");
    }

    [Fact]
    public void Template_setters_win_over_competing_inline_style_triggers_and_restore_the_style()
    {
        var fixture = PrepareDirect(TemplateBody.Replace("<Setter Property=\"Foreground\" Value=\"Black\" />", """
            <Setter Property="Foreground" Value="Black" />
            <Style.Triggers>
                <DataTrigger Binding="{Bind IsArchived}" Value="True">
                    <Setter Property="Foreground" Value="Blue" />
                </DataTrigger>
            </Style.Triggers>
            """, StringComparison.Ordinal));
        fixture.AssertSuccess(6);
        Assert.Contains("Style.Triggers", fixture.Result.PreparedXaml);
        Assert.False(HasElement(fixture.Result.PreparedXaml, "MultiDataTrigger"));
        Assert.Contains("__WXSG_DirectTriggers_", fixture.Result.PreparedXaml);
        RunOnSta(() =>
        {
            var (asm, view) = LoadLiveView(fixture);
            dynamic vm = Activator.CreateInstance(asm.GetType("NativePrepareFixture.LoanListVm", true)!)!;
            view.DataContext = vm;
            using var host = new HwndSource(new HwndSourceParameters("TriggerPrecedence") { WindowStyle = 0, Width = 400, Height = 260 });
            host.RootVisual = view;
            Dispatcher.CurrentDispatcher.Invoke(() => { }, DispatcherPriority.Loaded);
            var label = FindTextBlock((ItemsControl)view.FindName("List"), 0);
            Color Foreground()
            {
                Dispatcher.CurrentDispatcher.Invoke(() => { }, DispatcherPriority.ApplicationIdle);
                return ((SolidColorBrush)label.Foreground).Color;
            }
            Assert.Equal(Colors.Black, Foreground());
            vm.Loans[0].IsArchived = true;
            Assert.Equal(Colors.Blue, Foreground());
            vm.Loans[0].IsOverdue = true;
            Assert.Equal(Colors.Red, Foreground());
            vm.Loans[0].ThrowOnOverdueRead = true;
            vm.Loans[0].RaiseAll();
            Assert.Equal(Colors.Blue, Foreground());
            vm.Loans[0].ThrowOnOverdueRead = false;
            vm.Loans[0].RaiseAll();
            Assert.Equal(Colors.Red, Foreground());
            vm.Loans[0].IsOverdue = false;
            Assert.Equal(Colors.Blue, Foreground());
            vm.Loans[0].IsArchived = false;
            Assert.Equal(Colors.Black, Foreground());
        });
    }

    [Theory]
    [InlineData(" {}{Bind IsOverdue}")]
    [InlineData(" {Bind IsOverdue}")]
    [InlineData("{}{Bind IsOverdue}")]
    public void Literal_trigger_values_are_never_claimed_as_markup(string value)
    {
        var fixture = PrepareDirect(TemplateBody.Replace("{Bind IsOverdue}", value, StringComparison.Ordinal));
        fixture.AssertSuccess(4);
        Assert.Contains("DataTemplate.Triggers", fixture.Result.PreparedXaml);
        Assert.DoesNotContain("__WXSG_DirectTriggers_", fixture.Result.PreparedXaml);
    }

    [Fact]
    public void A_rebound_Bind_extension_on_a_condition_never_becomes_a_direct_trigger()
    {
        var body = TemplateBody.Replace("<Condition Binding=\"{Bind Status}\"", """
            <p:Condition xmlns:p="http://schemas.microsoft.com/winfx/2006/xaml/presentation"
                         xmlns="clr-namespace:NativePrepareFixture" Binding="{Bind Status}"
            """, StringComparison.Ordinal);
        var fixture = NativeTestSchema.Prepare(body, dataType: "local:LoanListVm", extraSource: ModelSource + """

            public sealed class BindExtension : System.Windows.Markup.MarkupExtension
            {
                public BindExtension(string name) { }
                public override object ProvideValue(System.IServiceProvider provider) => new System.Windows.Data.Binding("Status");
            }
            """, implicitProperties: true, implicitExtensions: true, directBindings: true);
        fixture.AssertSuccess(4);
        Assert.Contains("{Bind Status}", fixture.Result.PreparedXaml);
        Assert.DoesNotContain("__WXSG_DirectTriggers_", fixture.Result.PreparedXaml);
    }

    [Fact]
    public void Trigger_binder_compiles_with_a_keyword_in_the_view_namespace()
    {
        var fixture = PrepareDirect(TemplateBody);
        var input = fixture.Input with { Text = fixture.Input.Text.Replace("NativePrepareFixture.View", "Shop.event.View", StringComparison.Ordinal) };
        var compilation = fixture.Compilation.AddSyntaxTrees(
            CSharpSyntaxTree.ParseText("namespace Shop.@event { public partial class View : System.Windows.Controls.UserControl { } }"));
        var compiler = new WpfNativeBindingCompiler(useBatchedValidation: true, implicitProperties: true, implicitExtensions: true) { DirectBindings = true };
        var result = compiler.Prepare(input, compilation, fixture.Options, TestContext.Current.CancellationToken);
        new NativeFixture(compilation, input, fixture.Options, result).AssertSuccess(5);
        Assert.Contains("__WXSG_DirectTriggers_", result.PreparedXaml);
    }

    [Fact]
    public void Direct_DataTriggers_lower_out_of_DataTemplate_and_update_live_on_UI_and_worker_threads()
    {
        var fixture = PrepareDirect("""
            <ItemsControl x:Name="List" ItemsSource="{Bind Loans}">
                <ItemsControl.ItemTemplate>
                    <DataTemplate DataType="{x:Type local:LoanRow}">
                        <TextBlock x:Name="RowText" Text="{Bind Title}">
                            <TextBlock.Style>
                                <Style TargetType="TextBlock">
                                    <Setter Property="Foreground" Value="Black" />
                                    <Style.Triggers>
                                        <DataTrigger Binding="{Bind IsOverdue}" Value="True">
                                            <Setter Property="Foreground" Value="Red" />
                                            <Setter Property="FontWeight" Value="Bold" />
                                        </DataTrigger>
                                        <DataTrigger Binding="{Bind Status}" Value="Urgent">
                                            <Setter Property="Foreground" Value="#D32F2F" />
                                            <Setter Property="Opacity" Value="0.85" />
                                        </DataTrigger>
                                        <DataTrigger Binding="{Bind IsArchived}" Value="True">
                                            <Setter Property="Visibility" Value="Collapsed" />
                                        </DataTrigger>
                                    </Style.Triggers>
                                </Style>
                            </TextBlock.Style>
                        </TextBlock>
                    </DataTemplate>
                </ItemsControl.ItemTemplate>
            </ItemsControl>
            """);

        // 1 ItemsSource + 1 Text + 3 DataTrigger bindings = 5
        fixture.AssertSuccess(5);
        Assert.False(HasElement(fixture.Result.PreparedXaml, "DataTrigger"));
        Assert.Contains("__WXSG_DirectTriggers_", fixture.Result.PreparedXaml, StringComparison.Ordinal);

        RunOnSta(() =>
        {
            var (asm, view) = LoadLiveView(fixture);
            dynamic vm = Activator.CreateInstance(asm.GetType("NativePrepareFixture.LoanListVm", true)!)!;
            var statusType = asm.GetType("NativePrepareFixture.LoanStatus", true)!;
            dynamic normalStatus = Enum.Parse(statusType, "Normal");
            dynamic urgentStatus = Enum.Parse(statusType, "Urgent");

            view.DataContext = vm;
            var list = (ItemsControl)view.FindName("List");
            var dispatcher = Dispatcher.CurrentDispatcher;
            using var host = new HwndSource(new HwndSourceParameters("DirectTriggerHost") { WindowStyle = 0, Width = 400, Height = 300 });
            host.RootVisual = view;
            dispatcher.Invoke(() => { }, DispatcherPriority.Loaded);

            var tb0 = FindTextBlock(list, 0);
            var tb1 = FindTextBlock(list, 1);
            var tb2 = FindTextBlock(list, 2);

            // Row 0: Normal -> base Setter Foreground=Black, default FontWeight/Opacity/Visibility
            Assert.Equal("Pump", tb0.Text);
            Assert.Equal(Colors.Black, ((SolidColorBrush)tb0.Foreground).Color);
            Assert.Equal(FontWeights.Normal, tb0.FontWeight);
            Assert.Equal(1.0, tb0.Opacity);
            Assert.Equal(Visibility.Visible, tb0.Visibility);

            // Row 1: Initially Overdue -> Red + Bold
            Assert.Equal(Colors.Red, ((SolidColorBrush)tb1.Foreground).Color);
            Assert.Equal(FontWeights.Bold, tb1.FontWeight);
            Assert.Equal(1.0, tb1.Opacity);

            // Row 2: Initially Urgent -> #D32F2F + Opacity 0.85
            Assert.Equal(Color.FromRgb(0xD3, 0x2F, 0x2F), ((SolidColorBrush)tb2.Foreground).Color);
            Assert.True(tb2.Foreground.IsFrozen);
            Assert.All(tb2.Style.Triggers.Cast<TriggerBase>(), trigger => Assert.IsType<Trigger>(trigger));
            Assert.Equal(BaseValueSource.StyleTrigger,
                DependencyPropertyHelper.GetValueSource(tb2, TextBlock.ForegroundProperty).BaseValueSource);
            tb2.Foreground = Brushes.Green;
            tb2.ClearValue(TextBlock.ForegroundProperty);
            Assert.Equal(Color.FromRgb(0xD3, 0x2F, 0x2F), ((SolidColorBrush)tb2.Foreground).Color);
            Assert.Equal(FontWeights.Normal, tb2.FontWeight);
            Assert.Equal(0.85, tb2.Opacity);

            // UI-thread toggle: IsOverdue false -> true
            vm.Loans[0].IsOverdue = true;
            Assert.Equal(Colors.Red, ((SolidColorBrush)tb0.Foreground).Color);
            Assert.Equal(FontWeights.Bold, tb0.FontWeight);

            // Both IsOverdue=true AND Status=Urgent: later trigger wins for Foreground, Bold remains!
            vm.Loans[0].Status = urgentStatus;
            Assert.Equal(Color.FromRgb(0xD3, 0x2F, 0x2F), ((SolidColorBrush)tb0.Foreground).Color);
            Assert.Equal(FontWeights.Bold, tb0.FontWeight);
            Assert.Equal(0.85, tb0.Opacity);

            // Turn off IsOverdue while Status stays Urgent -> FontWeight reverts, Foreground/Opacity stay Urgent
            vm.Loans[0].IsOverdue = false;
            Assert.Equal(Color.FromRgb(0xD3, 0x2F, 0x2F), ((SolidColorBrush)tb0.Foreground).Color);
            Assert.Equal(FontWeights.Normal, tb0.FontWeight);
            Assert.Equal(0.85, tb0.Opacity);

            // Turn off Status -> base Setter Foreground=Black and Opacity=1.0 restored cleanly!
            vm.Loans[0].Status = normalStatus;
            Assert.Equal(Colors.Black, ((SolidColorBrush)tb0.Foreground).Color);
            Assert.Equal(FontWeights.Normal, tb0.FontWeight);
            Assert.Equal(1.0, tb0.Opacity);

            // Toggle Visibility trigger
            vm.Loans[0].IsArchived = true;
            Assert.Equal(Visibility.Collapsed, tb0.Visibility);
            vm.Loans[0].IsArchived = false;
            Assert.Equal(Visibility.Visible, tb0.Visibility);

            // Worker-thread PropertyChanged burst + final state
            Task.Run(() =>
            {
                for (int i = 0; i < 40; i++)
                {
                    vm.Loans[0].IsOverdue = (i % 2 == 0);
                }
                vm.Loans[0].IsOverdue = true;
                vm.Loans[0].Status = urgentStatus;
            }).GetAwaiter().GetResult();
            dispatcher.Invoke(() => { }, DispatcherPriority.ApplicationIdle);

            Assert.Equal(Color.FromRgb(0xD3, 0x2F, 0x2F), ((SolidColorBrush)tb0.Foreground).Color);
            Assert.Equal(FontWeights.Bold, tb0.FontWeight);
            Assert.Equal(0.85, tb0.Opacity);

            // Revert from worker thread
            Task.Run(() =>
            {
                vm.Loans[0].IsOverdue = false;
                vm.Loans[0].Status = normalStatus;
            }).GetAwaiter().GetResult();
            dispatcher.Invoke(() => { }, DispatcherPriority.ApplicationIdle);

            Assert.Equal(Colors.Black, ((SolidColorBrush)tb0.Foreground).Color);
            Assert.Equal(FontWeights.Normal, tb0.FontWeight);
            Assert.Equal(1.0, tb0.Opacity);
        });
    }

    [Fact]
    public void Row_recycling_DataContext_swap_and_unload_reload_update_immediately_and_detach_weakly()
    {
        var fixture = PrepareDirect("""
            <ItemsControl x:Name="List" ItemsSource="{Bind Loans}">
                <ItemsControl.ItemTemplate>
                    <DataTemplate DataType="{x:Type local:LoanRow}">
                        <TextBlock x:Name="RowText" Text="{Bind Title}">
                            <TextBlock.Style>
                                <Style TargetType="TextBlock">
                                    <Setter Property="Foreground" Value="Black" />
                                    <Style.Triggers>
                                        <DataTrigger Binding="{Bind IsOverdue}" Value="True">
                                            <Setter Property="Foreground" Value="Red" />
                                            <Setter Property="FontWeight" Value="Bold" />
                                        </DataTrigger>
                                        <DataTrigger Binding="{Bind Status}" Value="Urgent">
                                            <Setter Property="Foreground" Value="DarkOrange" />
                                            <Setter Property="Opacity" Value="0.7" />
                                        </DataTrigger>
                                    </Style.Triggers>
                                </Style>
                            </TextBlock.Style>
                        </TextBlock>
                    </DataTemplate>
                </ItemsControl.ItemTemplate>
            </ItemsControl>
            """);

        fixture.AssertSuccess(4);
        Assert.False(HasElement(fixture.Result.PreparedXaml, "DataTrigger"));

        RunOnSta(() =>
        {
            var (asm, view) = LoadLiveView(fixture);
            dynamic vm = Activator.CreateInstance(asm.GetType("NativePrepareFixture.LoanListVm", true)!)!;
            var rowType = asm.GetType("NativePrepareFixture.LoanRow", true)!;
            var statusType = asm.GetType("NativePrepareFixture.LoanStatus", true)!;
            dynamic normalStatus = Enum.Parse(statusType, "Normal");
            dynamic urgentStatus = Enum.Parse(statusType, "Urgent");

            view.DataContext = vm;
            var list = (ItemsControl)view.FindName("List");
            var dispatcher = Dispatcher.CurrentDispatcher;
            using var host = new HwndSource(new HwndSourceParameters("RecycleHost") { WindowStyle = 0, Width = 400, Height = 300 });
            host.RootVisual = view;
            dispatcher.Invoke(() => { }, DispatcherPriority.Loaded);

            var tb = FindTextBlock(list, 0);
            dynamic rowNormal = vm.Loans[0];
            dynamic rowOverdue = vm.Loans[1];
            dynamic rowUrgent = vm.Loans[2];

            Assert.Equal(Colors.Black, ((SolidColorBrush)tb.Foreground).Color);
            Assert.Equal(FontWeights.Normal, tb.FontWeight);

            // Reading the old row can itself change the active item. Its result must not win.
            rowNormal.OnNextOverdueRead = (Action)(() => tb.DataContext = rowUrgent);
            rowNormal.IsOverdue = true;
            Assert.Same((object)rowUrgent, tb.DataContext);
            Assert.Equal(Colors.DarkOrange, ((SolidColorBrush)tb.Foreground).Color);
            Assert.Equal(0.7, tb.Opacity);

            // Simulate virtualizing container recycle: DisconnectedSource -> rowOverdue
            tb.DataContext = BindingOperations.DisconnectedSource;
            tb.DataContext = rowOverdue;
            Assert.Equal(Colors.Red, ((SolidColorBrush)tb.Foreground).Color);
            Assert.Equal(FontWeights.Bold, tb.FontWeight);
            Assert.Equal(1.0, tb.Opacity);

            // Swap directly to Urgent row
            tb.DataContext = rowUrgent;
            Assert.Equal(Colors.DarkOrange, ((SolidColorBrush)tb.Foreground).Color);
            Assert.Equal(FontWeights.Normal, tb.FontWeight);
            Assert.Equal(0.7, tb.Opacity);

            // Swap to null -> restores base Setter and clears trigger overrides
            tb.DataContext = null;
            Assert.Equal(Colors.Black, ((SolidColorBrush)tb.Foreground).Color);
            Assert.Equal(FontWeights.Normal, tb.FontWeight);
            Assert.Equal(1.0, tb.Opacity);

            // Bind dedicated fresh row to verify Unloaded detaches and Loaded re-attaches & refreshes
            dynamic freshRow = Activator.CreateInstance(rowType, "Fresh", false, normalStatus, false, "", 0, 0L)!;
            tb.DataContext = freshRow;
            Assert.Equal(Colors.Black, ((SolidColorBrush)tb.Foreground).Color);
            int subsWhileLoaded = (int)freshRow.SubscriberCount;
            Assert.True(subsWhileLoaded >= 1);

            // Detach visual tree -> triggers Unloaded
            host.RootVisual = null;
            dispatcher.Invoke(() => { }, DispatcherPriority.Loaded);
            Assert.Equal(0, (int)freshRow.SubscriberCount);

            // Mutate while unloaded
            freshRow.IsOverdue = true;
            freshRow.Status = urgentStatus;

            // Re-attach visual tree -> triggers Loaded, re-subscribes and refreshes stale visual!
            host.RootVisual = view;
            dispatcher.Invoke(() => { }, DispatcherPriority.Loaded);
            Assert.True((int)freshRow.SubscriberCount >= 1);
            Assert.Equal(Colors.DarkOrange, ((SolidColorBrush)tb.Foreground).Color);
            Assert.Equal(FontWeights.Bold, tb.FontWeight);
            Assert.Equal(0.7, tb.Opacity);
        });
    }

    [Fact]
    public void All_supported_condition_types_and_setter_properties_lower_and_evaluate_cleanly()
    {
        var fixture = PrepareDirect("""
            <ItemsControl x:Name="List" ItemsSource="{Bind Loans}">
                <ItemsControl.ItemTemplate>
                    <DataTemplate DataType="{x:Type local:LoanRow}">
                        <Border x:Name="Card">
                            <Border.Style>
                                <Style TargetType="Border">
                                    <Style.Triggers>
                                        <DataTrigger Binding="{Bind Priority}" Value="3">
                                            <Setter Property="Background" Value="#FFF8E1" />
                                            <Setter Property="IsEnabled" Value="False" />
                                        </DataTrigger>
                                    </Style.Triggers>
                                </Style>
                            </Border.Style>
                            <TextBlock x:Name="Label" Text="{Bind Title}">
                                <TextBlock.Style>
                                    <Style TargetType="TextBlock">
                                        <Style.Triggers>
                                            <DataTrigger Binding="{Bind Tag}" Value="VIP">
                                                <Setter Property="FontStyle" Value="Italic" />
                                                <Setter Property="TextDecorations" Value="Underline" />
                                            </DataTrigger>
                                            <DataTrigger Binding="{Bind Code}" Value="9000000000">
                                                <Setter Property="TextDecorations" Value="Strikethrough" />
                                            </DataTrigger>
                                        </Style.Triggers>
                                    </Style>
                                </TextBlock.Style>
                            </TextBlock>
                        </Border>
                    </DataTemplate>
                </ItemsControl.ItemTemplate>
            </ItemsControl>
            """);

        // 1 ItemsSource + 1 Text + 3 DataTrigger bindings = 5
        fixture.AssertSuccess(5);
        Assert.False(HasElement(fixture.Result.PreparedXaml, "DataTrigger"));
        // An explicit style must keep suppressing implicit styles, even with no base setters.
        Assert.True(HasElement(fixture.Result.PreparedXaml, "Border.Style"));
        Assert.True(HasElement(fixture.Result.PreparedXaml, "TextBlock.Style"));
        Assert.Contains("__WXSG_DirectTriggers_", fixture.Result.PreparedXaml, StringComparison.Ordinal);

        RunOnSta(() =>
        {
            var (asm, view) = LoadLiveView(fixture);
            dynamic vm = Activator.CreateInstance(asm.GetType("NativePrepareFixture.LoanListVm", true)!)!;
            view.DataContext = vm;
            var list = (ItemsControl)view.FindName("List");
            var dispatcher = Dispatcher.CurrentDispatcher;
            using var host = new HwndSource(new HwndSourceParameters("AllTypesHost") { WindowStyle = 0, Width = 400, Height = 300 });
            host.RootVisual = view;
            dispatcher.Invoke(() => { }, DispatcherPriority.Loaded);

            var border = FindElement<Border>(list, 0);
            var label = FindElement<TextBlock>(list, 0);

            Assert.Null(border.Background);
            Assert.True(border.IsEnabled);
            Assert.Equal(FontStyles.Normal, label.FontStyle);
            Assert.Empty(label.TextDecorations);

            // int condition (Priority == 3)
            vm.Loans[0].Priority = 3;
            Assert.Equal(Color.FromRgb(0xFF, 0xF8, 0xE1), Assert.IsType<SolidColorBrush>(border.Background).Color);
            Assert.False(border.IsEnabled);

            // string condition (Tag == "VIP")
            vm.Loans[0].Tag = "VIP";
            Assert.Equal(FontStyles.Italic, label.FontStyle);
            Assert.Equal(TextDecorations.Underline, label.TextDecorations);

            // long condition (Code == 9000000000L) overrides TextDecorations
            vm.Loans[0].Code = 9000000000L;
            Assert.Equal(FontStyles.Italic, label.FontStyle);
            Assert.Equal(TextDecorations.Strikethrough, label.TextDecorations);

            // Revert all
            vm.Loans[0].Priority = 1;
            vm.Loans[0].Tag = "";
            vm.Loans[0].Code = 0L;
            Assert.Null(border.Background);
            Assert.True(border.IsEnabled);
            Assert.Equal(FontStyles.Normal, label.FontStyle);
            Assert.Empty(label.TextDecorations);
        });
    }

    [Fact]
    public void Unsupported_triggers_stay_as_stock_WPF_DataTriggers()
    {
        var fixture = PrepareDirect("""
            <ItemsControl ItemsSource="{Bind Loans}">
                <ItemsControl.ItemTemplate>
                    <DataTemplate DataType="{x:Type local:LoanRow}">
                        <StackPanel>
                            <TextBlock Text="{Bind Title}">
                                <TextBlock.Style>
                                    <Style TargetType="TextBlock">
                                        <Style.Triggers>
                                            <DataTrigger Binding="{Bind IsOverdue}" Value="True">
                                                <DataTrigger.EnterActions>
                                                    <BeginStoryboard>
                                                        <Storyboard />
                                                    </BeginStoryboard>
                                                </DataTrigger.EnterActions>
                                                <Setter Property="Opacity" Value="0.5" />
                                            </DataTrigger>
                                        </Style.Triggers>
                                    </Style>
                                </TextBlock.Style>
                            </TextBlock>
                            <TextBlock Text="{Bind Title}">
                                <TextBlock.Style>
                                    <Style TargetType="TextBlock">
                                        <Style.Triggers>
                                            <DataTrigger Binding="{Bind IsOverdue}" Value="True">
                                                <Setter Property="Foreground" Value="{DynamicResource AccentBrush}" />
                                            </DataTrigger>
                                        </Style.Triggers>
                                    </Style>
                                </TextBlock.Style>
                            </TextBlock>
                            <TextBlock Foreground="Blue" Text="{Bind Title}">
                                <TextBlock.Style>
                                    <Style TargetType="TextBlock">
                                        <Style.Triggers>
                                            <DataTrigger Binding="{Bind IsOverdue}" Value="True">
                                                <Setter Property="Foreground" Value="Red" />
                                            </DataTrigger>
                                        </Style.Triggers>
                                    </Style>
                                </TextBlock.Style>
                            </TextBlock>
                        </StackPanel>
                    </DataTemplate>
                </ItemsControl.ItemTemplate>
            </ItemsControl>
            """);

        // 1 ItemsSource + 3 Text + 3 stock DataTrigger bindings = 7
        fixture.AssertSuccess(7);
        Assert.DoesNotContain("__WXSG_DirectTriggers_", fixture.Result.PreparedXaml, StringComparison.Ordinal);
        Assert.True(HasElement(fixture.Result.PreparedXaml, "DataTrigger"));
        Assert.Contains("DataTrigger.EnterActions", fixture.Result.PreparedXaml, StringComparison.Ordinal);
        Assert.Contains("{DynamicResource AccentBrush}", fixture.Result.PreparedXaml, StringComparison.Ordinal);
    }

    [Fact]
    public void DirectBindings_disabled_and_designer_preview_leave_stock_DataTrigger_untouched()
    {
        const string body = """
            <Grid Rows="*">
                <ItemsControl ItemsSource="{Bind Loans}">
                    <ItemsControl.ItemTemplate>
                        <DataTemplate DataType="{x:Type local:LoanRow}">
                            <TextBlock Text="{Bind Title}">
                                <TextBlock.Style>
                                    <Style TargetType="TextBlock">
                                        <Setter Property="Foreground" Value="Black" />
                                        <Style.Triggers>
                                            <DataTrigger Binding="{Bind IsOverdue}" Value="True">
                                                <Setter Property="Foreground" Value="Red" />
                                            </DataTrigger>
                                        </Style.Triggers>
                                    </Style>
                                </TextBlock.Style>
                            </TextBlock>
                        </DataTemplate>
                    </ItemsControl.ItemTemplate>
                </ItemsControl>
            </Grid>
            """;

        // 1. DirectBindings = false
        var nonDirect = NativeTestSchema.Prepare(body, dataType: "local:LoanListVm", extraSource: ModelSource,
            implicitProperties: true, implicitExtensions: true, directBindings: false);
        nonDirect.AssertSuccess(3);
        Assert.DoesNotContain("__WXSG_DirectTriggers_", nonDirect.Result.PreparedXaml, StringComparison.Ordinal);
        Assert.True(HasElement(nonDirect.Result.PreparedXaml, "DataTrigger"));

        // 2. Designer Preview (CompactPreviewLine on <Grid Rows="*"> at line 2)
        var previewCompiler = new WpfNativeBindingCompiler(useBatchedValidation: true, implicitProperties: true,
            implicitExtensions: true) { DirectBindings = true, CompactPreviewLine = 2 };
        var previewResult = previewCompiler.Prepare(nonDirect.Input, nonDirect.Compilation, nonDirect.Options,
            TestContext.Current.CancellationToken);
        Assert.True(previewResult.Success, string.Join(Environment.NewLine, previewResult.Diagnostics));
        Assert.Equal(0, previewResult.BindingCount);
        Assert.Empty(previewResult.GeneratedSource);
        Assert.DoesNotContain("__WXSG_DirectTriggers_", previewResult.PreparedXaml, StringComparison.Ordinal);
        Assert.True(HasElement(previewResult.PreparedXaml, "DataTrigger"));
    }

    [Fact]
    public void Direct_DataTriggers_emit_csharp73_and_csharp9_compatible_code_without_control_instantiation()
    {
        var fixture = PrepareDirect("""
            <ItemsControl ItemsSource="{Bind Loans}">
                <ItemsControl.ItemTemplate>
                    <DataTemplate DataType="{x:Type local:LoanRow}">
                        <TextBlock Text="{Bind Title}">
                            <TextBlock.Style>
                                <Style TargetType="TextBlock">
                                    <Setter Property="Foreground" Value="Black" />
                                    <Style.Triggers>
                                        <DataTrigger Binding="{Bind IsOverdue}" Value="True">
                                            <Setter Property="Foreground" Value="#D32F2F" />
                                            <Setter Property="FontWeight" Value="Bold" />
                                            <Setter Property="FontStyle" Value="Italic" />
                                            <Setter Property="TextDecorations" Value="Underline, Strikethrough" />
                                        </DataTrigger>
                                        <DataTrigger Binding="{Bind Status}" Value="Urgent">
                                            <Setter Property="Foreground" Value="Red" />
                                            <Setter Property="Opacity" Value="0.85" />
                                            <Setter Property="Visibility" Value="Hidden" />
                                            <Setter Property="IsEnabled" Value="False" />
                                        </DataTrigger>
                                    </Style.Triggers>
                                </Style>
                            </TextBlock.Style>
                        </TextBlock>
                    </DataTemplate>
                </ItemsControl.ItemTemplate>
            </ItemsControl>
            """);

        fixture.AssertSuccess(4);

        var parse9 = new CSharpParseOptions(LanguageVersion.CSharp9);
        var tree9 = CSharpSyntaxTree.ParseText(fixture.Result.GeneratedSource, parse9);
        NativeFixture.AssertCompiles(CSharpCompilation.Create(
            "DirectTriggers9_" + Guid.NewGuid().ToString("N"),
            [tree9],
            fixture.Compilation.References.Append(fixture.Compilation.ToMetadataReference()),
            new CSharpCompilationOptions(OutputKind.DynamicallyLinkedLibrary)));

        // Verify the emitted __WXSG_DirectTriggers_ helper class itself compiles cleanly under C# 7.3 (net48 compatibility).
        var triggerDecl = tree9.GetRoot().DescendantNodes()
            .OfType<ClassDeclarationSyntax>()
            .Single(c => c.Identifier.ValueText.StartsWith("__WXSG_DirectTriggers_", StringComparison.Ordinal));
        var triggerClass = "namespace NativePrepareFixture\n{\n" + triggerDecl.ToFullString() + "\n}\n";
        var parse73 = new CSharpParseOptions(LanguageVersion.CSharp7_3);
        NativeFixture.AssertCompiles(CSharpCompilation.Create(
            "DirectTriggers73_" + Guid.NewGuid().ToString("N"),
            [CSharpSyntaxTree.ParseText(triggerClass, parse73)],
            fixture.Compilation.References.Append(fixture.Compilation.ToMetadataReference()),
            new CSharpCompilationOptions(OutputKind.DynamicallyLinkedLibrary)));
    }

    private const string ExpressionModelSource = """
        using System;
        using System.Collections.ObjectModel;
        using System.ComponentModel;

        namespace NativePrepareFixture;

        public enum RowState { Open, Pending, Closed }

        public sealed class AddressInfo : INotifyPropertyChanged
        {
            private string zip;

            public AddressInfo(string zip) => this.zip = zip;

            public event PropertyChangedEventHandler? PropertyChanged;
            public int SubscriberCount => PropertyChanged?.GetInvocationList().Length ?? 0;

            public string Zip
            {
                get => zip;
                set { zip = value; PropertyChanged?.Invoke(this, new PropertyChangedEventArgs(nameof(Zip))); }
            }
        }

        public sealed class CustomerInfo : INotifyPropertyChanged
        {
            private decimal balance;
            private AddressInfo? address;

            public CustomerInfo(decimal balance = 0m, AddressInfo? address = null)
            {
                this.balance = balance;
                this.address = address;
            }

            public event PropertyChangedEventHandler? PropertyChanged;
            public int SubscriberCount => PropertyChanged?.GetInvocationList().Length ?? 0;

            public decimal Balance
            {
                get => balance;
                set { balance = value; PropertyChanged?.Invoke(this, new PropertyChangedEventArgs(nameof(Balance))); }
            }

            public AddressInfo? Address
            {
                get => address;
                set { address = value; PropertyChanged?.Invoke(this, new PropertyChangedEventArgs(nameof(Address))); }
            }
        }

        public sealed class InvoiceRow : INotifyPropertyChanged
        {
            private string title;
            private decimal amount;
            private int count;
            private RowState status;
            private bool isOverdue;
            private bool isPaid;
            private CustomerInfo? customer;

            public InvoiceRow(
                string title,
                decimal amount = 0m,
                int count = 1,
                RowState status = RowState.Open,
                bool isOverdue = false,
                bool isPaid = false,
                CustomerInfo? customer = null)
            {
                this.title = title;
                this.amount = amount;
                this.count = count;
                this.status = status;
                this.isOverdue = isOverdue;
                this.isPaid = isPaid;
                this.customer = customer;
            }

            public event PropertyChangedEventHandler? PropertyChanged;
            public int SubscriberCount => PropertyChanged?.GetInvocationList().Length ?? 0;
            public int AmountReads { get; private set; }

            public string Title
            {
                get => title;
                set { title = value; Raise(nameof(Title)); }
            }

            public decimal Amount
            {
                get { AmountReads++; return amount; }
                set { amount = value; Raise(nameof(Amount)); }
            }

            public int Count
            {
                get => count;
                set { count = value; Raise(nameof(Count)); }
            }

            public RowState Status
            {
                get => status;
                set { status = value; Raise(nameof(Status)); }
            }

            public bool IsOverdue
            {
                get => isOverdue;
                set { isOverdue = value; Raise(nameof(IsOverdue)); }
            }

            public bool IsPaid
            {
                get => isPaid;
                set { isPaid = value; Raise(nameof(IsPaid)); }
            }

            public CustomerInfo? Customer
            {
                get => customer;
                set { customer = value; Raise(nameof(Customer)); }
            }

            public ObservableCollection<string> Tags { get; } = new();

            public void RaiseAll() => PropertyChanged?.Invoke(this, new PropertyChangedEventArgs(string.Empty));
            private void Raise(string name) => PropertyChanged?.Invoke(this, new PropertyChangedEventArgs(name));
        }

        public sealed class InvoiceListVm : INotifyPropertyChanged
        {
            public event PropertyChangedEventHandler? PropertyChanged { add { } remove { } }
            public ObservableCollection<InvoiceRow> Invoices { get; } =
            [
                new InvoiceRow("Pump", amount: 50m, count: 2, status: RowState.Open, isOverdue: false, isPaid: false,
                    customer: new CustomerInfo(balance: 0m, address: new AddressInfo("94107"))),
                new InvoiceRow("Valve", amount: 250m, count: 0, status: RowState.Closed, isOverdue: true, isPaid: false,
                    customer: new CustomerInfo(balance: 120m, address: new AddressInfo("10001")))
            ];
        }
        """;

    [Fact]
    public void Expression_data_triggers_compile_and_update_live_for_comparisons_enums_and_multi_property_conditions()
    {
        const string body = """
            <ItemsControl x:Name="List" ItemsSource="{Bind Invoices}">
                <ItemsControl.ItemTemplate>
                    <DataTemplate DataType="{x:Type local:InvoiceRow}">
                        <TextBlock x:Name="StatusText">
                            <TextBlock.Style>
                                <Style TargetType="TextBlock">
                                    <Setter Property="Foreground" Value="Black" />
                                    <Setter Property="Opacity" Value="0.5" />
                                    <Style.Triggers>
                                        <DataTrigger Binding="{= Amount > 100}" Value="True">
                                            <Setter Property="Foreground" Value="Red" />
                                        </DataTrigger>
                                        <DataTrigger Binding="{= Status != RowState.Closed}" Value="True">
                                            <Setter Property="Opacity" Value="0.9" />
                                        </DataTrigger>
                                    </Style.Triggers>
                                </Style>
                            </TextBlock.Style>
                        </TextBlock>
                        <DataTemplate.Triggers>
                            <DataTrigger Binding="{= IsOverdue &amp;&amp; !IsPaid}" Value="True">
                                <Setter TargetName="StatusText" Property="FontWeight" Value="Bold" />
                            </DataTrigger>
                            <DataTrigger Binding="{= Count == 0}" Value="True">
                                <Setter TargetName="StatusText" Property="FontStyle" Value="Italic" />
                            </DataTrigger>
                        </DataTemplate.Triggers>
                    </DataTemplate>
                </ItemsControl.ItemTemplate>
            </ItemsControl>
            """;

        var fixture = NativeTestSchema.Prepare(body, dataType: "local:InvoiceListVm", extraSource: ExpressionModelSource,
            implicitProperties: true, implicitExtensions: true, directBindings: true, directBindingsReport: true);
        fixture.AssertSuccess(5);
        Assert.False(HasElement(fixture.Result.PreparedXaml, "DataTrigger"));
        Assert.Contains("__WXSG_DirectTriggers_", fixture.Result.PreparedXaml, StringComparison.Ordinal);
        Assert.DoesNotContain("__WXSG_ExpressionConverter", fixture.Result.GeneratedSource, StringComparison.Ordinal);
        Assert.Equal(4, fixture.Result.BindingExplanations.Count(e => e.ReasonCode == "direct-data-trigger"));

        RunOnSta(() =>
        {
            var (asm, view) = LoadLiveView(fixture);
            dynamic vm = Activator.CreateInstance(asm.GetType("NativePrepareFixture.InvoiceListVm", true)!)!;
            var stateType = asm.GetType("NativePrepareFixture.RowState", true)!;
            dynamic pendingState = Enum.Parse(stateType, "Pending");
            dynamic closedState = Enum.Parse(stateType, "Closed");

            view.DataContext = vm;
            using var host = new HwndSource(new HwndSourceParameters("ExprTriggers") { WindowStyle = 0, Width = 400, Height = 260 });
            host.RootVisual = view;
            void Pump() => Dispatcher.CurrentDispatcher.Invoke(() => { }, DispatcherPriority.ApplicationIdle);
            Pump();

            var list = (ItemsControl)view.FindName("List");
            var tb0 = FindTextBlock(list, 0);
            var tb1 = FindTextBlock(list, 1);
            dynamic row0 = vm.Invoices[0];

            // Row 0 initial: Amount=50, Count=2, Status=Open (!= Closed), IsOverdue=false, IsPaid=false
            Assert.Equal(Colors.Black, ((SolidColorBrush)tb0.Foreground).Color);
            Assert.Equal(0.9, tb0.Opacity);
            Assert.Equal(FontWeights.Normal, tb0.FontWeight);
            Assert.Equal(FontStyles.Normal, tb0.FontStyle);
            Assert.Equal(2, (int)row0.SubscriberCount);

            // Row 1 initial: Amount=250, Count=0, Status=Closed, IsOverdue=true, IsPaid=false
            Assert.Equal(Colors.Red, ((SolidColorBrush)tb1.Foreground).Color);
            Assert.Equal(0.5, tb1.Opacity);
            Assert.Equal(FontWeights.Bold, tb1.FontWeight);
            Assert.Equal(FontStyles.Italic, tb1.FontStyle);

            // {= Amount > 100}
            row0.Amount = 150m;
            Assert.Equal(Colors.Red, ((SolidColorBrush)tb0.Foreground).Color);
            row0.Amount = 80m;
            Assert.Equal(Colors.Black, ((SolidColorBrush)tb0.Foreground).Color);

            // Unrelated property change must not reread Amount
            int amountReads = row0.AmountReads;
            row0.Title = "Renamed";
            Assert.Equal(amountReads, (int)row0.AmountReads);

            // {= Status != RowState.Closed}
            row0.Status = closedState;
            Assert.Equal(0.5, tb0.Opacity);
            row0.Status = pendingState;
            Assert.Equal(0.9, tb0.Opacity);

            // Multi-property {= IsOverdue && !IsPaid}
            row0.IsOverdue = true;
            Assert.Equal(FontWeights.Bold, tb0.FontWeight);
            row0.IsPaid = true;
            Assert.Equal(FontWeights.Normal, tb0.FontWeight);
            row0.IsPaid = false;
            Assert.Equal(FontWeights.Bold, tb0.FontWeight);

            // {= Count == 0}
            row0.Count = 0;
            Assert.Equal(FontStyles.Italic, tb0.FontStyle);
            row0.Count = 3;
            Assert.Equal(FontStyles.Normal, tb0.FontStyle);

            // Worker-thread updates
            Task.Run(() =>
            {
                row0.Amount = 220m;
                row0.IsPaid = true;
                row0.Count = 0;
            }).GetAwaiter().GetResult();
            Pump();
            Assert.Equal(Colors.Red, ((SolidColorBrush)tb0.Foreground).Color);
            Assert.Equal(FontWeights.Normal, tb0.FontWeight);
            Assert.Equal(FontStyles.Italic, tb0.FontStyle);

            host.RootVisual = null;
            Pump();
            Assert.Equal(0, (int)row0.SubscriberCount);
        });
    }

    [Fact]
    public void Dotted_expression_data_triggers_track_nested_hops_and_detach_replaced_owners()
    {
        const string body = """
            <ItemsControl x:Name="List" ItemsSource="{Bind Invoices}">
                <ItemsControl.ItemTemplate>
                    <DataTemplate DataType="{x:Type local:InvoiceRow}">
                        <TextBlock x:Name="StatusText">
                            <TextBlock.Style>
                                <Style TargetType="TextBlock">
                                    <Setter Property="Foreground" Value="Black" />
                                </Style>
                            </TextBlock.Style>
                        </TextBlock>
                        <DataTemplate.Triggers>
                            <DataTrigger Binding="{= Customer.Balance > 0}" Value="True">
                                <Setter TargetName="StatusText" Property="Foreground" Value="Red" />
                            </DataTrigger>
                            <DataTrigger Binding="{= Customer?.Address?.Zip == '10001'}" Value="True">
                                <Setter TargetName="StatusText" Property="FontWeight" Value="Bold" />
                            </DataTrigger>
                        </DataTemplate.Triggers>
                    </DataTemplate>
                </ItemsControl.ItemTemplate>
            </ItemsControl>
            """;

        var fixture = NativeTestSchema.Prepare(body, dataType: "local:InvoiceListVm", extraSource: ExpressionModelSource,
            implicitProperties: true, implicitExtensions: true, directBindings: true);
        fixture.AssertSuccess(3);
        Assert.False(HasElement(fixture.Result.PreparedXaml, "DataTrigger"));
        Assert.Contains("__WXSG_DirectTriggers_", fixture.Result.PreparedXaml, StringComparison.Ordinal);
        Assert.DoesNotContain("__WXSG_ExpressionConverter", fixture.Result.GeneratedSource, StringComparison.Ordinal);

        RunOnSta(() =>
        {
            var (asm, view) = LoadLiveView(fixture);
            dynamic vm = Activator.CreateInstance(asm.GetType("NativePrepareFixture.InvoiceListVm", true)!)!;
            var custType = asm.GetType("NativePrepareFixture.CustomerInfo", true)!;
            var addrType = asm.GetType("NativePrepareFixture.AddressInfo", true)!;

            view.DataContext = vm;
            using var host = new HwndSource(new HwndSourceParameters("HopTriggers") { WindowStyle = 0, Width = 400, Height = 260 });
            host.RootVisual = view;
            void Pump() => Dispatcher.CurrentDispatcher.Invoke(() => { }, DispatcherPriority.ApplicationIdle);
            Pump();

            var list = (ItemsControl)view.FindName("List");
            var tb0 = FindTextBlock(list, 0);
            var tb1 = FindTextBlock(list, 1);
            dynamic row0 = vm.Invoices[0];
            dynamic cust1 = row0.Customer;
            dynamic addr1 = cust1.Address;

            // Row 0 initial: Balance=0, Zip="94107"; Row 1 initial: Balance=120, Zip="10001"
            Assert.Equal(Colors.Black, ((SolidColorBrush)tb0.Foreground).Color);
            Assert.Equal(FontWeights.Normal, tb0.FontWeight);
            Assert.Equal(Colors.Red, ((SolidColorBrush)tb1.Foreground).Color);
            Assert.Equal(FontWeights.Bold, tb1.FontWeight);
            Assert.Equal(1, (int)row0.SubscriberCount);
            Assert.Equal(1, (int)cust1.SubscriberCount);
            Assert.Equal(1, (int)addr1.SubscriberCount);

            // Mutate nested hop property on UI thread and worker thread
            cust1.Balance = 42m;
            Assert.Equal(Colors.Red, ((SolidColorBrush)tb0.Foreground).Color);
            Task.Run(() => { addr1.Zip = "10001"; }).GetAwaiter().GetResult();
            Pump();
            Assert.Equal(FontWeights.Bold, tb0.FontWeight);

            // Replace leaf hop (Address) -> old Address detached, new Address observed
            dynamic addr2 = Activator.CreateInstance(addrType, "02110")!;
            cust1.Address = addr2;
            Assert.Equal(0, (int)addr1.SubscriberCount);
            Assert.Equal(1, (int)addr2.SubscriberCount);
            Assert.Equal(FontWeights.Normal, tb0.FontWeight);
            addr2.Zip = "10001";
            Assert.Equal(FontWeights.Bold, tb0.FontWeight);

            // Replace root hop (Customer) -> old Customer and Address detached
            dynamic cust2 = Activator.CreateInstance(custType, 0m, null)!;
            row0.Customer = cust2;
            Assert.Equal(0, (int)cust1.SubscriberCount);
            Assert.Equal(0, (int)addr2.SubscriberCount);
            Assert.Equal(1, (int)cust2.SubscriberCount);
            Assert.Equal(Colors.Black, ((SolidColorBrush)tb0.Foreground).Color);
            Assert.Equal(FontWeights.Normal, tb0.FontWeight);

            // Detached old Customer changes have no effect; new Customer updates live
            cust1.Balance = 999m;
            Assert.Equal(Colors.Black, ((SolidColorBrush)tb0.Foreground).Color);
            cust2.Balance = 10m;
            Assert.Equal(Colors.Red, ((SolidColorBrush)tb0.Foreground).Color);

            // Nulling Customer cleanly detaches and unsets without throwing
            row0.Customer = null;
            Assert.Equal(0, (int)cust2.SubscriberCount);
            Assert.Equal(Colors.Black, ((SolidColorBrush)tb0.Foreground).Color);

            // Restoring Customer re-subscribes and re-evaluates
            row0.Customer = cust2;
            Assert.Equal(1, (int)cust2.SubscriberCount);
            Assert.Equal(Colors.Red, ((SolidColorBrush)tb0.Foreground).Color);

            host.RootVisual = null;
            Pump();
            Assert.Equal(0, (int)row0.SubscriberCount);
            Assert.Equal(0, (int)cust2.SubscriberCount);
        });
    }

    [Fact]
    public void Expression_triggers_track_notifying_leaves_through_reference_and_struct_properties()
    {
        const string model = ExpressionModelSource + """

            public readonly record struct Route(AddressInfo? Address);
            public sealed record Destination(Route Primary, Route? Backup);
            public sealed class Shipment
            {
                public Destination? Destination { get; set; } =
                    new(new Route(new AddressInfo("10001")), new Route(new AddressInfo("94107")));
            }
            """;
        const string body = """
            <ItemsControl x:Name="List">
                <ItemsControl.ItemTemplate>
                    <DataTemplate DataType="{x:Type local:Shipment}">
                        <TextBlock x:Name="Label" />
                        <DataTemplate.Triggers>
                            <DataTrigger Binding="{= Destination?.Primary.Address?.Zip == '10001'}" Value="True">
                                <Setter TargetName="Label" Property="FontWeight" Value="Bold" />
                            </DataTrigger>
                            <DataTrigger Binding="{= Destination?.Backup?.Address?.Zip == '94107'}" Value="True">
                                <Setter TargetName="Label" Property="FontStyle" Value="Italic" />
                            </DataTrigger>
                        </DataTemplate.Triggers>
                    </DataTemplate>
                </ItemsControl.ItemTemplate>
            </ItemsControl>
            """;
        var fixture = NativeTestSchema.Prepare(body, extraSource: model, implicitProperties: true,
            implicitExtensions: true, directBindings: true);
        fixture.AssertSuccess(2);
        Assert.False(HasElement(fixture.Result.PreparedXaml, "DataTrigger"));

        RunOnSta(() =>
        {
            var (asm, view) = LoadLiveView(fixture);
            var type = asm.GetType("NativePrepareFixture.Shipment", true)!;
            dynamic row = Activator.CreateInstance(type)!;
            dynamic primary = row.Destination.Primary.Address;
            dynamic backup = row.Destination.Backup.Address;
            var template = ((ItemsControl)view.FindName("List")).ItemTemplate;
            var presenter = new ContentPresenter { Content = row, ContentTemplate = template };
            presenter.ApplyTemplate();
            var label = (TextBlock)template.FindName("Label", presenter);
            Assert.Equal(FontWeights.Bold, label.FontWeight);
            Assert.Equal(FontStyles.Italic, label.FontStyle);

            primary.Zip = "02110";
            Task.Run(() => { backup.Zip = "10001"; }).GetAwaiter().GetResult();
            Dispatcher.CurrentDispatcher.Invoke(() => { }, DispatcherPriority.ApplicationIdle);
            Assert.Equal(FontWeights.Normal, label.FontWeight);
            Assert.Equal(FontStyles.Normal, label.FontStyle);

            primary.Zip = "10001";
            Assert.Equal(FontWeights.Bold, label.FontWeight);
            dynamic empty = Activator.CreateInstance(type)!;
            empty.Destination = null;
            presenter.Content = empty;
            presenter.ApplyTemplate();
            Assert.Equal(FontWeights.Normal, label.FontWeight);
            Assert.Equal(0, (int)primary.SubscriberCount);
            Assert.Equal(0, (int)backup.SubscriberCount);
        });
    }

    [Fact]
    public void Expression_trigger_subscription_checks_do_not_bind_user_defined_equality_operators()
    {
        const string model = ExpressionModelSource + """

            // The record also defines Recipient != Recipient, so recipient != null is ambiguous.
            public sealed record Recipient(string Name, AddressInfo Address) : INotifyPropertyChanged
            {
                public event PropertyChangedEventHandler? PropertyChanged { add { } remove { } }
                public static bool operator ==(Recipient? recipient, string? name) => recipient?.Name == name;
                public static bool operator !=(Recipient? recipient, string? name) => recipient?.Name != name;
            }
            public sealed record Order(Recipient? Recipient);
            """;
        var fixture = NativeTestSchema.Prepare("""
            <ItemsControl>
                <ItemsControl.ItemTemplate>
                    <DataTemplate DataType="{x:Type local:Order}">
                        <TextBlock x:Name="Label" />
                        <DataTemplate.Triggers>
                            <DataTrigger Binding="{= Recipient?.Address.Zip == '10001'}" Value="True">
                                <Setter TargetName="Label" Property="FontWeight" Value="Bold" />
                            </DataTrigger>
                        </DataTemplate.Triggers>
                    </DataTemplate>
                </ItemsControl.ItemTemplate>
            </ItemsControl>
            """, extraSource: model, implicitProperties: true, implicitExtensions: true, directBindings: true);
        fixture.AssertSuccess(1);
        Assert.False(HasElement(fixture.Result.PreparedXaml, "DataTrigger"));
    }

    [Fact]
    public void MultiDataTrigger_combines_path_and_expression_syntaxes_including_Bind_equals()
    {
        const string body = """
            <ItemsControl x:Name="List" ItemsSource="{Bind Invoices}">
                <ItemsControl.ItemTemplate>
                    <DataTemplate DataType="{x:Type local:InvoiceRow}">
                        <TextBlock x:Name="StatusText">
                            <TextBlock.Style>
                                <Style TargetType="TextBlock">
                                    <Setter Property="Foreground" Value="Black" />
                                    <Style.Triggers>
                                        <DataTrigger Binding="{Bind = Count == 0}" Value="True">
                                            <Setter Property="FontStyle" Value="Italic" />
                                        </DataTrigger>
                                    </Style.Triggers>
                                </Style>
                            </TextBlock.Style>
                        </TextBlock>
                        <DataTemplate.Triggers>
                            <MultiDataTrigger>
                                <MultiDataTrigger.Conditions>
                                    <Condition Binding="{Bind IsOverdue}" Value="True" />
                                    <Condition Binding="{= Amount > 100}" Value="True" />
                                    <Condition Binding="{tx:Bind = !IsPaid}" Value="True" />
                                </MultiDataTrigger.Conditions>
                                <Setter TargetName="StatusText" Property="Foreground" Value="Crimson" />
                                <Setter TargetName="StatusText" Property="FontWeight" Value="Bold" />
                            </MultiDataTrigger>
                        </DataTemplate.Triggers>
                    </DataTemplate>
                </ItemsControl.ItemTemplate>
            </ItemsControl>
            """;

        var fixture = NativeTestSchema.Prepare(body, dataType: "local:InvoiceListVm",
            declarations: "xmlns:tx=\"urn:typed-xaml\"",
            extraSource: ExpressionModelSource,
            implicitProperties: true, implicitExtensions: true, directBindings: true);
        fixture.AssertSuccess(5);
        Assert.False(HasElement(fixture.Result.PreparedXaml, "MultiDataTrigger"));
        Assert.False(HasElement(fixture.Result.PreparedXaml, "DataTrigger"));
        Assert.Contains("__WXSG_DirectTriggers_", fixture.Result.PreparedXaml, StringComparison.Ordinal);
        Assert.DoesNotContain("__WXSG_ExpressionConverter", fixture.Result.GeneratedSource, StringComparison.Ordinal);

        RunOnSta(() =>
        {
            var (asm, view) = LoadLiveView(fixture);
            dynamic vm = Activator.CreateInstance(asm.GetType("NativePrepareFixture.InvoiceListVm", true)!)!;
            view.DataContext = vm;
            using var host = new HwndSource(new HwndSourceParameters("MultiExprTriggers") { WindowStyle = 0, Width = 400, Height = 260 });
            host.RootVisual = view;
            Dispatcher.CurrentDispatcher.Invoke(() => { }, DispatcherPriority.ApplicationIdle);

            var list = (ItemsControl)view.FindName("List");
            var tb0 = FindTextBlock(list, 0);
            var tb1 = FindTextBlock(list, 1);
            dynamic row0 = vm.Invoices[0];

            // Row 1 matches all 3 MultiDataTrigger conditions and Count == 0
            Assert.Equal(Colors.Crimson, ((SolidColorBrush)tb1.Foreground).Color);
            Assert.Equal(FontWeights.Bold, tb1.FontWeight);
            Assert.Equal(FontStyles.Italic, tb1.FontStyle);

            // Row 0 requires all 3 conditions
            Assert.Equal(Colors.Black, ((SolidColorBrush)tb0.Foreground).Color);
            Assert.Equal(FontWeights.Normal, tb0.FontWeight);
            Assert.Equal(FontStyles.Normal, tb0.FontStyle);

            row0.IsOverdue = true;
            Assert.Equal(Colors.Black, ((SolidColorBrush)tb0.Foreground).Color);
            row0.Amount = 150m;
            Assert.Equal(Colors.Crimson, ((SolidColorBrush)tb0.Foreground).Color);
            Assert.Equal(FontWeights.Bold, tb0.FontWeight);

            row0.IsPaid = true;
            Assert.Equal(Colors.Black, ((SolidColorBrush)tb0.Foreground).Color);
            Assert.Equal(FontWeights.Normal, tb0.FontWeight);

            row0.Count = 0;
            Assert.Equal(FontStyles.Italic, tb0.FontStyle);
            row0.Count = 2;
            Assert.Equal(FontStyles.Normal, tb0.FontStyle);
        });
    }

    [Fact]
    public void Unsupported_expression_triggers_fall_back_and_invalid_expressions_still_diagnose()
    {
        const string templateStart = """
            <ItemsControl ItemsSource="{Bind Invoices}">
                <ItemsControl.ItemTemplate>
                    <DataTemplate DataType="{x:Type local:InvoiceRow}">
                        <TextBlock>
                            <TextBlock.Style>
                                <Style TargetType="TextBlock">
                                    <Style.Triggers>
            """;
        const string templateEnd = """
                                    </Style.Triggers>
                                </Style>
                            </TextBlock.Style>
                        </TextBlock>
                    </DataTemplate>
                </ItemsControl.ItemTemplate>
            </ItemsControl>
            """;

        // Collection .Count requires CollectionCountSignal -> stock WPF fallback
        var collectionCount = NativeTestSchema.Prepare(templateStart + """
            <DataTrigger Binding="{= Tags.Count == 0}" Value="True">
                <Setter Property="Opacity" Value="0.5" />
            </DataTrigger>
            """ + templateEnd, dataType: "local:InvoiceListVm", extraSource: ExpressionModelSource,
            implicitProperties: true, implicitExtensions: true, directBindings: true);
        collectionCount.AssertSuccess(2);
        Assert.True(HasElement(collectionCount.Result.PreparedXaml, "DataTrigger"));
        Assert.DoesNotContain("__WXSG_DirectTriggers_", collectionCount.Result.PreparedXaml, StringComparison.Ordinal);

        // string.Format -> stock WPF fallback
        var stringFormat = NativeTestSchema.Prepare(templateStart + """
            <DataTrigger Binding="{= string.Format('{0}', Title)}" Value="Pump">
                <Setter Property="Opacity" Value="0.5" />
            </DataTrigger>
            """ + templateEnd, dataType: "local:InvoiceListVm", extraSource: ExpressionModelSource,
            implicitProperties: true, implicitExtensions: true, directBindings: true);
        stringFormat.AssertSuccess(2);
        Assert.True(HasElement(stringFormat.Result.PreparedXaml, "DataTrigger"));
        Assert.DoesNotContain("__WXSG_DirectTriggers_", stringFormat.Result.PreparedXaml, StringComparison.Ordinal);

        // Escaped markup literal is never claimed as a direct trigger
        var escapedLiteral = NativeTestSchema.Prepare(templateStart + """
            <DataTrigger Binding="{}{= Amount > 100}" Value="True">
                <Setter Property="Opacity" Value="0.5" />
            </DataTrigger>
            """ + templateEnd, dataType: "local:InvoiceListVm", extraSource: ExpressionModelSource,
            implicitProperties: true, implicitExtensions: true, directBindings: true);
        escapedLiteral.AssertSuccess(1);
        Assert.True(HasElement(escapedLiteral.Result.PreparedXaml, "DataTrigger"));
        Assert.DoesNotContain("__WXSG_DirectTriggers_", escapedLiteral.Result.PreparedXaml, StringComparison.Ordinal);

        // Leading whitespace is never claimed by direct triggers
        var leadingSpace = NativeTestSchema.Prepare(templateStart + """
            <DataTrigger Binding=" {= Amount > 100}" Value="True">
                <Setter Property="Opacity" Value="0.5" />
            </DataTrigger>
            """ + templateEnd, dataType: "local:InvoiceListVm", extraSource: ExpressionModelSource,
            implicitProperties: true, implicitExtensions: true, directBindings: true);
        Assert.True(leadingSpace.Result.Success, string.Join(Environment.NewLine, leadingSpace.Result.Diagnostics));
        Assert.True(HasElement(leadingSpace.Result.PreparedXaml, "DataTrigger"));
        Assert.DoesNotContain("__WXSG_DirectTriggers_", leadingSpace.Result.PreparedXaml, StringComparison.Ordinal);

        // Unresolved property inside expression still produces TX0201 diagnostic
        var invalid = NativeTestSchema.Prepare(templateStart + """
            <DataTrigger Binding="{= UnknownAmount > 100}" Value="True">
                <Setter Property="Opacity" Value="0.5" />
            </DataTrigger>
            """ + templateEnd, dataType: "local:InvoiceListVm", extraSource: ExpressionModelSource,
            implicitProperties: true, implicitExtensions: true, directBindings: true);
        invalid.AssertFailure("TX0201");
    }

    [Fact]
    public void Direct_expression_DataTriggers_compile_cleanly_under_csharp73_and_csharp9()
    {
        const string body = """
            <ItemsControl ItemsSource="{Bind Invoices}">
                <ItemsControl.ItemTemplate>
                    <DataTemplate DataType="{x:Type local:InvoiceRow}">
                        <TextBlock x:Name="StatusText">
                            <TextBlock.Style>
                                <Style TargetType="TextBlock">
                                    <Setter Property="Foreground" Value="Black" />
                                    <Style.Triggers>
                                        <DataTrigger Binding="{= Amount > 100}" Value="True">
                                            <Setter Property="Foreground" Value="Red" />
                                        </DataTrigger>
                                        <DataTrigger Binding="{= Status != RowState.Closed}" Value="True">
                                            <Setter Property="Opacity" Value="0.9" />
                                        </DataTrigger>
                                        <DataTrigger Binding="{= Customer.Balance > 0}" Value="True">
                                            <Setter Property="Background" Value="#FFF8E1" />
                                        </DataTrigger>
                                    </Style.Triggers>
                                </Style>
                            </TextBlock.Style>
                        </TextBlock>
                        <DataTemplate.Triggers>
                            <DataTrigger Binding="{= IsOverdue &amp;&amp; !IsPaid}" Value="True">
                                <Setter TargetName="StatusText" Property="FontWeight" Value="Bold" />
                            </DataTrigger>
                            <DataTrigger Binding="{= Customer?.Address?.Zip == '10001'}" Value="True">
                                <Setter TargetName="StatusText" Property="FontStyle" Value="Italic" />
                            </DataTrigger>
                            <MultiDataTrigger>
                                <MultiDataTrigger.Conditions>
                                    <Condition Binding="{Bind IsOverdue}" Value="True" />
                                    <Condition Binding="{= Amount > 100}" Value="True" />
                                </MultiDataTrigger.Conditions>
                                <Setter TargetName="StatusText" Property="TextDecorations" Value="Underline" />
                            </MultiDataTrigger>
                        </DataTemplate.Triggers>
                    </DataTemplate>
                </ItemsControl.ItemTemplate>
            </ItemsControl>
            """;

        var fixture = NativeTestSchema.Prepare(body, dataType: "local:InvoiceListVm", extraSource: ExpressionModelSource,
            implicitProperties: true, implicitExtensions: true, directBindings: true);
        fixture.AssertSuccess(8);
        Assert.False(HasElement(fixture.Result.PreparedXaml, "DataTrigger"));
        Assert.False(HasElement(fixture.Result.PreparedXaml, "MultiDataTrigger"));
        Assert.DoesNotContain("__WXSG_ExpressionConverter", fixture.Result.GeneratedSource, StringComparison.Ordinal);

        var parse9 = new CSharpParseOptions(LanguageVersion.CSharp9);
        var tree9 = CSharpSyntaxTree.ParseText(fixture.Result.GeneratedSource, parse9);
        NativeFixture.AssertCompiles(CSharpCompilation.Create(
            "DirectExprTriggers9_" + Guid.NewGuid().ToString("N"),
            [tree9],
            fixture.Compilation.References.Append(fixture.Compilation.ToMetadataReference()),
            new CSharpCompilationOptions(OutputKind.DynamicallyLinkedLibrary)));

        var triggerDecl = tree9.GetRoot().DescendantNodes()
            .OfType<ClassDeclarationSyntax>()
            .Single(c => c.Identifier.ValueText.StartsWith("__WXSG_DirectTriggers_", StringComparison.Ordinal));
        var triggerClass = "namespace NativePrepareFixture\n{\n" + triggerDecl.ToFullString() + "\n}\n";
        var parse73 = new CSharpParseOptions(LanguageVersion.CSharp7_3);
        NativeFixture.AssertCompiles(CSharpCompilation.Create(
            "DirectExprTriggers73_" + Guid.NewGuid().ToString("N"),
            [CSharpSyntaxTree.ParseText(triggerClass, parse73)],
            fixture.Compilation.References.Append(fixture.Compilation.ToMetadataReference()),
            new CSharpCompilationOptions(OutputKind.DynamicallyLinkedLibrary)));
    }

    private static bool HasElement(string xaml, string localName) =>
        XElement.Parse(xaml).Descendants(XName.Get(localName, NativeTestSchema.Presentation)).Any();

    private static NativeFixture PrepareDirect(string body) =>
        NativeTestSchema.Prepare(body, dataType: "local:LoanListVm", extraSource: ModelSource,
            implicitProperties: true, implicitExtensions: true, directBindings: true);

    private static TextBlock FindTextBlock(ItemsControl list, int index) => FindElement<TextBlock>(list, index);

    private static T FindElement<T>(ItemsControl list, int index) where T : DependencyObject
    {
        var container = list.ItemContainerGenerator.ContainerFromIndex(index);
        Assert.NotNull(container);
        var found = FindVisualChild<T>(container!);
        Assert.NotNull(found);
        return found!;
    }

    private static T? FindVisualChild<T>(DependencyObject parent) where T : DependencyObject
    {
        for (int i = 0; i < VisualTreeHelper.GetChildrenCount(parent); i++)
        {
            var child = VisualTreeHelper.GetChild(parent, i);
            if (child is T typed) return typed;
            var nested = FindVisualChild<T>(child);
            if (nested is not null) return nested;
        }
        return null;
    }

    private static (Assembly Assembly, UserControl View) LoadLiveView(NativeFixture fixture)
    {
        var compilation = fixture.Compilation.AddSyntaxTrees(
            CSharpSyntaxTree.ParseText(fixture.Result.GeneratedSource, cancellationToken: TestContext.Current.CancellationToken));
        using var pe = new MemoryStream();
        var emit = compilation.Emit(pe, cancellationToken: TestContext.Current.CancellationToken);
        Assert.True(emit.Success, string.Join(Environment.NewLine, emit.Diagnostics));
        pe.Position = 0;
        var asm = System.Runtime.Loader.AssemblyLoadContext.Default.LoadFromStream(pe);
        var asmName = asm.GetName().Name!;
        var xaml = Regex.Replace(fixture.Result.PreparedXaml, "\\s+x:Class=\"[^\"]+\"", string.Empty);
        xaml = xaml.Replace("clr-namespace:NativePrepareFixture\"", $"clr-namespace:NativePrepareFixture;assembly={asmName}\"");
        using var sr = new StringReader(xaml);
        using var xr = System.Xml.XmlReader.Create(sr);
        var schema = XamlReader.GetWpfSchemaContext();
        using var xamlReader = new System.Xaml.XamlXmlReader(xr, schema, new System.Xaml.XamlXmlReaderSettings { LocalAssembly = asm });
        return (asm, (UserControl)XamlReader.Load(xamlReader));
    }

    private static void RunOnSta(Action action)
    {
        Exception? failure = null;
        var thread = new Thread(() =>
        {
            try
            {
                action();
            }
            catch (Exception ex)
            {
                failure = ex;
            }
            finally
            {
                var dispatcher = Dispatcher.CurrentDispatcher;
                if (!dispatcher.HasShutdownStarted)
                    dispatcher.InvokeShutdown();
            }
        });
        thread.SetApartmentState(ApartmentState.STA);
        thread.Start();
        thread.Join();
        if (failure is not null)
            System.Runtime.ExceptionServices.ExceptionDispatchInfo.Capture(failure).Throw();
    }
}
