using System;
using System.Threading;
using System.Windows.Controls;
using System.Windows.Data;
using System.Windows.Threading;
using Xunit;
using static TypedXaml.Wpf.Native.Tests.NativeDirectView;

namespace TypedXaml.Wpf.Native.Tests;

public sealed class DirectExpressionBranchTests
{
    private const string Active = "TYPEDXAML_WPF_ACTIVE_BRANCHES";
    private const string Shared = "TYPEDXAML_WPF_SHARED_DISPATCHER_QUEUE";
    private const string Choice = """<TextBlock x:Name="Display" Text="{= IsLive ? Latest : Frozen}" />""";
    private const string Nested = """<TextBlock x:Name="Display" Text="{= IsLive ? (Ready ? Latest : Frozen) : -1}" />""";
    private const string ConditionalContent = """
        <StackPanel>
          <wx:If When="{= IsLive &amp;&amp; Ready &amp;&amp; Latest > 0}" Tag="app">
            <TextBlock Text="Live"/>
            <wx:Else><TextBlock Text="Paused"/></wx:Else>
          </wx:If>
          <Border wx:Load="{= IsLive &amp;&amp; Ready &amp;&amp; Latest > 0}"/>
          <ContentControl wx:ContentControl.Load="{= IsLive &amp;&amp; Ready &amp;&amp; Latest > 0}">
            <ContentControl.Template><ControlTemplate TargetType="ContentControl"><Border/></ControlTemplate></ContentControl.Template>
          </ContentControl>
        </StackPanel>
        """;

    [Fact]
    public void Conditional_hosts_share_the_view_session_without_owning_template_or_tag_values()
    {
        Run(ConditionalContent, (view, vm) =>
        {
            using var hwnd = new System.Windows.Interop.HwndSource(new System.Windows.Interop.HwndSourceParameters("ConditionalGuards")
                { WindowStyle = 0, Width = 240, Height = 180 }) { RootVisual = view };
            var children = ((StackPanel)view.Content).Children;
            var host = (ContentControl)children[0];
            void Check(bool active)
            {
                Drain();
                view.UpdateLayout();
                Assert.Equal("app", host.Tag);
                Assert.Equal(active ? "Live" : "Paused", Assert.IsType<TextBlock>(
                    System.Windows.Media.VisualTreeHelper.GetChild(host, 0)).Text);
                for (var i = 1; i < children.Count; i++)
                {
                    var deferred = (ContentControl)children[i];
                    Assert.Equal(active ? System.Windows.Visibility.Visible : System.Windows.Visibility.Collapsed, deferred.Visibility);
                    Assert.Equal(active, deferred.Template is not null);
                }
            }
            Check(false);
            vm.Reset();
            vm.Ready = true;
            vm.Latest = 27;
            Assert.Equal(0, (int)vm.Decisions);
            vm.IsLive = true;
            Check(true);
            vm.Ready = false;
            Check(false);
            vm.Reset();
            vm.Latest = -3;
            Assert.Equal(0, (int)vm.Decisions);
            vm.Ready = true;
            Check(false);
            vm.Latest = 2;
            Check(true);
            view.DataContext = null;
            Check(false);
            view.DataContext = vm;
            Check(true);
        }, [Active]);
    }

    [Fact]
    public void Explanations_distinguish_guarded_and_retained_routes()
    {
        var fixture = NativeTestSchema.Prepare("""
            <StackPanel>
              <TextBlock Text="{= IsLive ? (Ready ? Latest : Frozen) : Frozen}"/>
              <TextBlock Text="{= IsLive ? DoubleLatest : Latest}"/>
              <wx:If When="{= IsLive &amp;&amp; Ready}"><Border/></wx:If>
            </StackPanel>
            """, "local:Reading", extraSource: Source, implicitExtensions: true, directBindings: true,
            directBindingsReport: true, defines: [Active]);
        fixture.AssertSuccess(3);
        var decisions = fixture.Result.BindingExplanations;
        Assert.Equal(3, decisions.Length);
        Assert.Contains("inactive branches", decisions[0].Message);
        Assert.Contains("Shared inputs", decisions[0].Message);
        Assert.Contains("calculated property", decisions[1].Message);
        Assert.DoesNotContain("inactive branches", decisions[1].Message);
        Assert.Contains("WPF applies the conditional template", decisions[2].Message);
    }

    [Theory]
    [InlineData(false, true, false)]
    [InlineData(true, false, false)]
    [InlineData(true, true, true)]
    public void Conditional_hosts_keep_the_original_trigger_without_direct_active_branches(bool direct, bool active, bool hot)
    {
        var fixture = NativeTestSchema.Prepare(ConditionalContent, "local:Reading", extraSource: Source,
            implicitExtensions: true, directBindings: direct,
            defines: hot ? [Active, "DEBUG", "TYPED_XAML_EXPRESSION_HOT_RELOAD"] : active ? [Active] : []);
        fixture.AssertSuccess(3);
        Assert.Contains("DataTrigger", fixture.Result.PreparedXaml);
        Assert.DoesNotContain("WhenProperty", fixture.Result.GeneratedSource);
    }

    [Theory]
    [InlineData("DataContext")]
    [InlineData("FrameworkElement.DataContext")]
    public void An_implicit_style_can_redirect_the_guards_to_a_different_instance_of_the_same_type(string property)
    {
        var fixture = NativeTestSchema.Prepare($$"""
            <UserControl.Resources>
              <Style TargetType="{x:Type StackPanel}"><Setter Property="{{property}}" Value="{Binding Child}"/></Style>
            </UserControl.Resources>
            {{ConditionalContent}}
            """, "local:Reading", extraSource: Source, implicitExtensions: true, directBindings: true, defines: [Active]);
        fixture.AssertSuccess(3);
        Assert.Contains("DataTrigger", fixture.Result.PreparedXaml);
        Assert.DoesNotContain("WhenProperty", fixture.Result.GeneratedSource);
        RunOnSta(() =>
        {
            var (assembly, view) = LoadLiveView(fixture);
            var type = assembly.GetType("NativePrepareFixture.Reading")!;
            dynamic model = Activator.CreateInstance(type)!;
            dynamic child = Activator.CreateInstance(type)!;
            model.Child = child;
            model.IsLive = model.Ready = child.Ready = true;
            view.DataContext = model;
            using var hwnd = new System.Windows.Interop.HwndSource(new System.Windows.Interop.HwndSourceParameters("ScopedGuards")
                { WindowStyle = 0, Width = 240, Height = 180 }) { RootVisual = view };
            Drain();
            var panel = (StackPanel)view.Content;
            Assert.Same((object)child, panel.DataContext);
            Assert.Equal(System.Windows.Visibility.Collapsed, panel.Children[1].Visibility);
            child.IsLive = true;
            Drain();
            Assert.Equal(System.Windows.Visibility.Visible, panel.Children[1].Visibility);
        });
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void A_dependency_property_stays_live_on_a_model_that_also_raises_property_changed(bool active)
    {
        var fixture = NativeTestSchema.Prepare("""
            <StackPanel>
              <Button IsEnabled="{= IsLive &amp;&amp; Ready}"/>
              <wx:If When="{= IsLive &amp;&amp; Ready}"><Border/></wx:If>
              <Border wx:Load="{= IsLive &amp;&amp; Ready}"/>
            </StackPanel>
            """, "local:Source", extraSource: """
            using System.ComponentModel;
            using System.Windows;
            namespace NativePrepareFixture;
            public sealed class Source : DependencyObject, INotifyPropertyChanged
            {
                public static readonly DependencyProperty IsLiveProperty =
                    DependencyProperty.Register(nameof(IsLive), typeof(bool), typeof(Source), new PropertyMetadata(false));
                public bool IsLive { get => (bool)GetValue(IsLiveProperty); set => SetValue(IsLiveProperty, value); }
                private bool ready = true;
                public bool Ready { get => ready; set { ready = value; PropertyChanged?.Invoke(this, new(nameof(Ready))); } }
                public event PropertyChangedEventHandler? PropertyChanged;
            }
            """, implicitExtensions: true, directBindings: true, defines: active ? [Active] : []);
        fixture.AssertSuccess(3);
        RunOnSta(() =>
        {
            var (assembly, view) = LoadLiveView(fixture);
            dynamic model = Activator.CreateInstance(assembly.GetType("NativePrepareFixture.Source")!)!;
            view.DataContext = model;
            using var hwnd = new System.Windows.Interop.HwndSource(new System.Windows.Interop.HwndSourceParameters("DependencyGuards")
                { WindowStyle = 0, Width = 240, Height = 180 }) { RootVisual = view };
            var panel = (StackPanel)view.Content;
            void Check(bool value)
            {
                Drain();
                Assert.Equal(value, ((Button)panel.Children[0]).IsEnabled);
                var visibility = value ? System.Windows.Visibility.Visible : System.Windows.Visibility.Collapsed;
                Assert.Equal(visibility, panel.Children[1].Visibility);
                Assert.Equal(visibility, panel.Children[2].Visibility);
            }
            Check(false);
            model.IsLive = true;
            Check(true);
            model.Ready = false;
            Check(false);
            model.Ready = true;
            Check(true);
            model.IsLive = false;
            Check(false);
        });
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void Only_reached_arms_of_a_nested_condition_are_live(bool enabled)
    {
        Run(Nested, (view, vm) =>
        {
            var text = (TextBlock)view.FindName("Display");
            Assert.Equal("-1", text.Text);
            vm.Ready = true;
            vm.Latest = 31;
            Assert.Equal(enabled ? 0 : 2, (int)vm.Decisions);
            vm.IsLive = true;
            Assert.Equal("31", text.Text);
            vm.Reset();
            vm.Raise("fRoZeN");
            vm.Frozen = 32;
            Assert.Equal(enabled ? 0 : 2, (int)vm.Decisions);
            vm.Reset();
            vm.Ready = false;
            Assert.Equal("32", text.Text);
            Assert.Equal(1, (int)vm.Decisions);
            Assert.Equal(1, (int)vm.Reads);
            vm.Reset();
            vm.Latest = 34;
            vm.Raise("");
            vm.Raise(null);
            Assert.Equal(enabled ? 2 : 3, (int)vm.Decisions);
            vm.Ready = true;
            Assert.Equal("34", text.Text);
        }, enabled ? [Active] : []);
    }

    [Fact]
    public void Left_and_right_associated_short_circuits_and_shared_arms_track_each_target()
    {
        Run("""
            <StackPanel>
                <Button x:Name="Left" IsEnabled="{= IsLive &amp;&amp; Ready &amp;&amp; Latest > 0}"/>
                <Button x:Name="Right" IsEnabled="{= IsLive || (Ready &amp;&amp; Latest > 0)}"/>
                <TextBlock x:Name="Both" Text="{= IsLive ? (Ready ? Latest : Frozen) : (Ready ? Frozen : Latest)}"/>
            </StackPanel>
            """, (view, vm) =>
        {
            var left = (Button)view.FindName("Left");
            var right = (Button)view.FindName("Right");
            var both = (TextBlock)view.FindName("Both");
            vm.Latest = 5;
            Assert.Equal(1, (int)vm.Decisions);
            Assert.Equal("5", both.Text);
            vm.Reset();
            vm.Ready = true;
            Assert.Equal(2, (int)vm.Decisions);
            Assert.False(left.IsEnabled);
            Assert.True(right.IsEnabled);
            Assert.Equal("20", both.Text);
            vm.Reset();
            vm.Latest = -1;
            Assert.Equal(1, (int)vm.Decisions);
            Assert.False(right.IsEnabled);
            vm.IsLive = true;
            Assert.Equal("-1", both.Text);
            Assert.True(right.IsEnabled);
            Assert.False(left.IsEnabled);
            vm.Reset();
            vm.Latest = 6;
            Assert.Equal(2, (int)vm.Decisions);
            Assert.True(left.IsEnabled);
            Assert.Equal("6", both.Text);
            vm.Reset();
            vm.Frozen = 30;
            Assert.Equal(0, (int)vm.Decisions);
        }, [Active]);
    }

    [Fact]
    public void Nested_failures_and_reentrant_changes_discard_incomplete_routes()
    {
        Run(Nested, (view, vm) =>
        {
            var display = (TextBlock)view.FindName("Display");
            vm.IsLive = true;
            vm.Fail = true;
            vm.Ready = true;
            Assert.Equal("", display.Text);
            vm.Fail = false;
            vm.Frozen = 40;
            Assert.Equal("10", display.Text);
            vm.DuringLatest = new Action(() => vm.Ready = false);
            vm.Latest = 52;
            Assert.Equal("40", display.Text);
            vm.Reset();
            vm.Latest = 53;
            Assert.Equal(0, (int)vm.Decisions);
            vm.Frozen = 43;
            Assert.Equal("43", display.Text);
        }, [Active]);
    }

    [Theory]
    [InlineData("DoubleLatest")]
    [InlineData("IndirectLatest")]
    [InlineData("OpaqueLatest")]
    [InlineData("PrivateLatest")]
    [InlineData("ThroughPrivateLatest")]
    public void A_hand_written_getter_can_still_wake_on_its_only_notifying_input(string calculated)
    {
        Run($$"""<TextBlock x:Name="Display" Text="{= IsLive ? (Ready ? {{calculated}} : Latest) : -1}"/>""",
            (view, vm) =>
            {
                var text = (TextBlock)view.FindName("Display");
                vm.IsLive = true;
                vm.Ready = true;
                Assert.Equal("20", text.Text);
                vm.Latest = 41;
                Assert.Equal("82", text.Text);
                vm.Ready = false;
                Assert.Equal("41", text.Text);
            }, [Active]);
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void Intermediate_notifications_can_be_the_only_wake_up_for_a_calculated_chain(bool shared)
    {
        Run("""<TextBlock x:Name="Display" Text="{= IsLive ? IndirectLatest : DoubleLatest}"/>""",
            (view, vm) =>
            {
                var text = (TextBlock)view.FindName("Display");
                vm.IsLive = true;
                vm.Latest = 11;
                vm.Raise("DoubleLatest");
                Assert.Equal("22", text.Text);
                var thread = new Thread(() =>
                {
                    vm.Latest = 15;
                    vm.Raise("DoubleLatest");
                });
                thread.Start();
                Assert.True(thread.Join(TimeSpan.FromSeconds(15)));
                Drain();
                Assert.Equal("30", text.Text);
            }, shared ? [Active, Shared] : [Active]);
    }

    [Fact]
    public void Arithmetic_over_a_calculated_value_can_skip_an_independent_inactive_arm()
    {
        Run("""<TextBlock x:Name="Display" Text="{= 1 + (IsLive ? DoubleLatest : Frozen)}"/>""",
            (view, vm) =>
            {
                var text = (TextBlock)view.FindName("Display");
                vm.IsLive = true;
                Assert.Equal("21", text.Text);
                vm.Reset();
                vm.Frozen = 30;
                Assert.Equal(0, (int)vm.Decisions);
                vm.Latest = 45;
                vm.Raise("DoubleLatest");
                Assert.Equal("91", text.Text);
                vm.IsLive = false;
                Assert.Equal("31", text.Text);
            }, [Active]);
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void Profiling_observes_the_outer_predicate_without_changing_nested_notification_delivery(bool active)
    {
        NativeControlProfileTests.Run((assembly, markup) =>
        {
            var view = ParseLiveView(assembly, markup);
            dynamic model = Activator.CreateInstance(assembly.GetType("NativePrepareFixture.Reading")!)!;
            view.DataContext = model;
            Drain();
            var display = (TextBlock)view.FindName("Display");
            string? Branch() => Assert.Single(NativeControlProfileTests.Explain(assembly, display, TextBlock.TextProperty)
                .GetProperty("bindings").EnumerateArray()).GetProperty("branch").GetString();
            Assert.Equal("false", Branch());
            model.IsLive = true;
            model.Reset();
            model.Latest = 7;
            Assert.Equal("true", Branch());
            Assert.Equal(active ? 0 : 1, (int)model.Decisions);
            model.Reset();
            model.Ready = true;
            Assert.Equal("7", display.Text);
            Assert.Equal("true", Branch());
            Assert.Equal(1, (int)model.Decisions);
            model.Reset();
            model.Frozen = 33;
            Assert.Equal(active ? 0 : 1, (int)model.Decisions);
            var report = NativeControlProfileTests.Capture(assembly);
            Assert.Equal(3, report.GetProperty("schemaVersion").GetInt32());
            var site = Assert.Single(report.GetProperty("bindings").EnumerateArray());
            Assert.Equal(active, site.GetProperty("activeBranches").GetBoolean());
            Assert.Equal(3, site.GetProperty("branchSignals").GetInt32());
            Assert.Equal(2, site.GetProperty("skippedSignals").GetInt32());
            Assert.Equal(active ? 2 : 4, site.GetProperty("notifications").GetInt32());
        }, Nested, Source, "local:Reading", activeBranches: active);
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void Inactive_reads_are_opt_in_and_switching_reveals_the_newest_value(bool active)
    {
        Run(Choice, (view, vm) =>
        {
            var display = (TextBlock)view.FindName("Display");
            Assert.Equal("20", display.Text);
            vm.Latest = 71;
            Assert.Equal(active ? 0 : 1, (int)vm.Decisions);
            Assert.Equal(active ? 0 : 1, (int)vm.Reads);
            Assert.Equal("20", display.Text);
            vm.Reset();
            vm.IsLive = true;
            Assert.Equal("71", display.Text);
            Assert.Equal(1, (int)vm.Decisions);
            Assert.Equal(1, (int)vm.Reads);
            vm.Reset();
            vm.Raise("fRoZeN");
            Assert.Equal(active ? 0 : 1, (int)vm.Decisions);
            vm.Reset();
            vm.Raise("");
            vm.Raise(null);
            Assert.Equal(2, (int)vm.Decisions);
            Assert.Equal(2, (int)vm.Reads);
            vm.Frozen = 72;
            vm.IsLive = false;
            Assert.Equal("72", display.Text);
        }, active ? [Active] : []);
    }

    [Fact]
    public void Short_circuit_routes_are_per_target_and_shared_dependencies_stay_live()
    {
        Run("""
            <StackPanel>
              <Button x:Name="And" IsEnabled="{= IsLive &amp;&amp; Ready}" />
              <Button x:Name="Or" IsEnabled="{= IsLive || Ready}" />
              <TextBlock x:Name="Shared" Text="{= IsLive ? Latest : Latest + Frozen}" />
              <TextBlock x:Name="Predicate" Text="{= Latest > 0 ? Frozen : Latest}" />
              <TextBlock x:Name="Formatted" Text='{= ((IsLive ? $"L{Latest}" : $"F{Frozen}"))}' />
            </StackPanel>
            """, (view, vm) =>
        {
            var and = (Button)view.FindName("And");
            var or = (Button)view.FindName("Or");
            string Text(string name) => ((TextBlock)view.FindName(name)).Text;
            vm.Ready = true;
            Assert.False(and.IsEnabled);
            Assert.True(or.IsEnabled);
            Assert.Equal(1, (int)vm.Decisions);
            Assert.Equal("F20", Text("Formatted"));
            vm.Latest = -3;
            Assert.Equal("17", Text("Shared"));
            Assert.Equal("-3", Text("Predicate"));
            vm.IsLive = true;
            Assert.True(and.IsEnabled);
            vm.Reset();
            vm.Ready = false;
            Assert.False(and.IsEnabled);
            Assert.True(or.IsEnabled);
            Assert.Equal(1, (int)vm.Decisions);
            vm.Latest = 27;
            Assert.Equal("27", Text("Shared"));
            Assert.Equal("20", Text("Predicate"));
            Assert.Equal("L27", Text("Formatted"));
        }, [Active]);
    }

    [Fact]
    public void Failed_and_reentrant_reads_cannot_commit_an_obsolete_decision()
    {
        Run(Choice, (view, vm) =>
        {
            var display = (TextBlock)view.FindName("Display");
            vm.Fail = true;
            vm.IsLive = true;
            Assert.Equal("", display.Text);
            vm.Fail = false;
            vm.Frozen = 39; // A failed read accepts the next change on either arm.
            Assert.Equal("10", display.Text);
            vm.DuringLatest = new Action(() => vm.IsLive = false);
            vm.Latest = 52;
            Assert.Equal("39", display.Text);
            vm.Reset();
            vm.Latest = 53;
            Assert.Equal(0, (int)vm.Decisions);
            vm.Frozen = 43;
            Assert.Equal("43", display.Text);
        }, [Active]);
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void Template_instances_keep_independent_decisions_and_discard_recycled_state(bool shared)
    {
        Run("""
            <ItemsControl>
              <ItemsControl.ItemTemplate>
                <DataTemplate DataType="{x:Type local:Reading}">
                  <StackPanel><TextBlock Text="{= IsLive ? Latest : Frozen}" /></StackPanel>
                </DataTemplate>
              </ItemsControl.ItemTemplate>
            </ItemsControl>
            """, (view, vm) =>
        {
            var template = ((ItemsControl)view.Content).ItemTemplate;
            var first = (StackPanel)template.LoadContent();
            var second = (StackPanel)template.LoadContent();
            dynamic next = Activator.CreateInstance(view.DataContext.GetType())!;
            next.IsLive = true;
            first.DataContext = vm;
            second.DataContext = next;
            Drain();
            var firstValue = (TextBlock)first.Children[0];
            var secondValue = (TextBlock)second.Children[0];
            Assert.Equal("20", firstValue.Text);
            Assert.Equal("10", secondValue.Text);
            vm.Reset();
            next.Reset();
            vm.Latest = 42;
            next.Frozen = 43;
            Assert.Equal(0, (int)vm.Reads);
            Assert.Equal(0, (int)next.Reads);
            first.DataContext = BindingOperations.DisconnectedSource;
            first.DataContext = next;
            next.Latest = 44;
            Assert.Equal("44", firstValue.Text);
            Assert.Equal("44", secondValue.Text);
        }, shared ? [Active, Shared] : [Active]);
    }

    [Theory]
    [InlineData(false, false)]
    [InlineData(false, true)]
    [InlineData(true, false)]
    [InlineData(true, true)]
    public void Worker_notifications_use_the_current_model_and_branch_at_delivery(bool shared, bool nested)
    {
        Run(nested ? """<TextBlock x:Name="Display" Text="{= IsLive ? (Ready ? Frozen : Latest) : Frozen}" />""" : Choice, (view, vm) =>
        {
            var display = (TextBlock)view.FindName("Display");
            Worker(() => vm.Latest = 32);
            vm.IsLive = true;
            vm.Reset();
            Drain();
            Assert.Equal("32", display.Text);
            Assert.Equal(1, (int)vm.Decisions);
            Worker(() => vm.Latest = 33);
            vm.IsLive = false;
            vm.Reset();
            Drain();
            Assert.Equal(0, (int)vm.Decisions);
            Worker(() => vm.Frozen = 99);
            dynamic next = Activator.CreateInstance(view.DataContext.GetType())!;
            next.IsLive = true;
            next.Latest = 44;
            view.DataContext = next;
            next.Reset();
            Drain();
            Assert.Equal("44", display.Text);
            Assert.Equal(0, (int)next.Decisions);
            next.Frozen = 11;
            Assert.Equal(0, (int)next.Decisions);
            next.Latest = 45;
            Assert.Equal("45", display.Text);
        }, shared ? [Active, Shared] : [Active]);

        static void Worker(Action update)
        {
            Exception? failure = null;
            var thread = new Thread(() =>
            {
                try { update(); }
                catch (Exception error) { failure = error; }
            });
            thread.Start();
            Assert.True(thread.Join(TimeSpan.FromSeconds(15)));
            Assert.Null(failure);
        }
    }

    private static void Drain() => Dispatcher.CurrentDispatcher.Invoke(static () => { }, DispatcherPriority.ContextIdle);

    private static void Run(string body, Action<UserControl, dynamic> test, string[] defines)
    {
        var fixture = NativeTestSchema.Prepare(body, "local:Reading", extraSource: Source,
            implicitExtensions: true, directBindings: true, defines: defines);
        Assert.True(fixture.Result.Success, string.Join(Environment.NewLine, fixture.Result.Diagnostics));
        Assert.DoesNotContain("MultiBinding", fixture.Result.GeneratedSource);
        RunOnSta(() =>
        {
            var (assembly, view) = LoadLiveView(fixture);
            dynamic model = Activator.CreateInstance(assembly.GetType("NativePrepareFixture.Reading")!)!;
            view.DataContext = model;
            Drain();
            if (view.FindName("Display") is TextBlock text)
                Assert.False(BindingOperations.IsDataBound(text, TextBlock.TextProperty));
            model.Reset();
            test(view, (object)model);
        });
    }

    internal const string Source = """
        using System;
        using System.ComponentModel;
        namespace NativePrepareFixture;
        public sealed class Reading : INotifyPropertyChanged
        {
            private int latest = 10, frozen = 20;
            private bool live, ready;
            public int Decisions, Reads;
            public bool Fail;
            public Reading? Child { get; set; }
            public Action? DuringLatest;
            public event PropertyChangedEventHandler? PropertyChanged;
            public void Raise(string? name) => PropertyChanged?.Invoke(this, new(name));
            public void Reset() => Decisions = Reads = 0;
            public bool IsLive { get { Decisions++; return live; } set { live = value; Raise(nameof(IsLive)); } }
            public bool Ready { get => ready; set { ready = value; Raise(nameof(Ready)); } }
            public int Frozen { get { Reads++; return frozen; } set { frozen = value; Raise(nameof(Frozen)); } }
            public int DoubleLatest => Latest * 2;
            public int IndirectLatest => DoubleLatest;
            public int PrivateLatest { get => Latest * 2; private set => Latest = value / 2; }
            public int ThroughPrivateLatest => PrivateLatest;
            public int OpaqueLatest => ReadLatest();
            private int ReadLatest() => Latest * 2;
            public int Latest
            {
                get
                {
                    Reads++;
                    if (Fail) throw new FormatException();
                    var action = DuringLatest;
                    DuringLatest = null;
                    action?.Invoke();
                    return latest;
                }
                set { latest = value; Raise(nameof(Latest)); }
            }
        }
        """;
}
