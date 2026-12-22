using System;
using System.IO;
using System.Linq;
using System.Reflection;
using System.Runtime.ExceptionServices;
using System.Threading;
using Microsoft.CodeAnalysis;
using Microsoft.CodeAnalysis.CSharp;
using TypedXaml.Wpf.Generator;
using TypedXaml.Wpf.Components;
using Xunit;

namespace TypedXaml.Wpf.Native.Tests;

public sealed class WpfComponentGeneratorTests
{
    private const string Declarations = """
        using TypedXaml.Wpf;
        using System.Windows;
        using System.Windows.Controls;
        namespace Fixture;
        public partial class SearchBox : TextBox
        {
            [DependencyProperty] public partial string? Placeholder { get; set; }
        }
        public static partial class Hints
        {
            [AttachedProperty] public static partial int GetRank(DependencyObject target);
        }
        public sealed class Model { }
        [TypedView(typeof(Model))] public sealed class Editor : UserControl { }
        """;

    [Fact]
    public void Generated_members_round_trip_and_explicit_templates_win()
    {
        var (assembly, _) = Compile(Declarations + """

            public static class Probe
            {
                public static bool Run()
                {
                    var control = new SearchBox { Placeholder = "Filter" };
                    if (!Equals(control.GetValue(SearchBox.PlaceholderProperty), "Filter")) return false;
                    control.SetValue(SearchBox.PlaceholderProperty, "Search");
                    Hints.SetRank(control, 42);
                    if (control.Placeholder != "Search" || Hints.GetRank(control) != 42) return false;

                    var key = new DataTemplateKey(typeof(Model));
                    var resources = new ResourceDictionary();
                    TypedViews.Register(resources);
                    if (((DataTemplate)resources[key]).LoadContent() is not Editor) return false;
                    var existing = new ResourceDictionary();
                    existing.MergedDictionaries.Add(new ResourceDictionary { [key] = new DataTemplate(typeof(Model)) });
                    TypedViews.Register(existing);
                    return existing.Count == 0;
                }
            }
            """);
        using var image = new MemoryStream();
        var result = assembly.Emit(image, cancellationToken: TestContext.Current.CancellationToken);
        Assert.True(result.Success, string.Join("\n", result.Diagnostics));
        var probe = Assembly.Load(image.ToArray()).GetType("Fixture.Probe")!.GetMethod("Run")!;
        ExceptionDispatchInfo? failure = null;
        var thread = new Thread(() =>
        {
            try { Assert.Equal(true, probe.Invoke(null, null)); }
            catch (Exception error) { failure = ExceptionDispatchInfo.Capture(error); }
            finally { System.Windows.Threading.Dispatcher.CurrentDispatcher.InvokeShutdown(); }
        }) { IsBackground = true };
        thread.SetApartmentState(ApartmentState.STA);
        thread.Start();
        Assert.True(thread.Join(TimeSpan.FromSeconds(20)));
        failure?.Throw();
    }

    [Fact]
    public void Reactive_Component_supports_Command_auto_CanExecute_and_collection_aware_computed_properties()
    {
        var (compilation, result) = Compile("""
            using System.Collections.Generic;
            using System.Collections.ObjectModel;
            using System.Threading.Tasks;
            using System.Windows.Controls;
            using TypedXaml.Wpf;

            namespace ReactiveFixture;

            [Component]
            public partial class CartComponent : UserControl
            {
                [Prop] public partial IReadOnlyList<string>? Items { get; set; }
                [Observable] private string note = "";

                public int ItemCount => Items?.Count ?? 0;
                public bool HasItems => ItemCount > 0;
                public bool CanCheckout => HasItems && note.Length > 0;

                public int ClearedCount { get; private set; }
                public int SavedCount { get; private set; }
                public TaskCompletionSource<bool>? Gate { get; set; }

                [Command(CanExecute = nameof(HasItems))]
                public void Clear() => ClearedCount++;

                [Command(CanExecute = nameof(CanCheckout))]
                public async Task SaveAsync()
                {
                    if (Gate is not null) await Gate.Task;
                    SavedCount++;
                }
            }
            """);

        Assert.Empty(result.Diagnostics);
        Assert.DoesNotContain(compilation.GetDiagnostics(TestContext.Current.CancellationToken),
            d => d.Severity == DiagnosticSeverity.Error);

        using var pe = new MemoryStream();
        var emit = compilation.Emit(pe, cancellationToken: TestContext.Current.CancellationToken);
        Assert.True(emit.Success, string.Join("\n", emit.Diagnostics));
        var asm = System.Reflection.Assembly.Load(pe.ToArray());

        System.Runtime.ExceptionServices.ExceptionDispatchInfo? failure = null;
        var thread = new System.Threading.Thread(() =>
        {
            try
            {
                dynamic cart = Activator.CreateInstance(asm.GetType("ReactiveFixture.CartComponent", throwOnError: true)!)!;
                var changed = new System.Collections.Generic.List<string?>();
                ((System.ComponentModel.INotifyPropertyChanged)cart).PropertyChanged += (_, e) => changed.Add(e.PropertyName);

                var clearCmd = (System.Windows.Input.ICommand)cart.ClearCommand;
                var saveCmd = (System.Windows.Input.ICommand)cart.SaveCommand;
                var clearCanExecRaised = 0;
                var saveCanExecRaised = 0;
                clearCmd.CanExecuteChanged += (_, _) => clearCanExecRaised++;
                saveCmd.CanExecuteChanged += (_, _) => saveCanExecRaised++;

                Assert.False(clearCmd.CanExecute(null));
                Assert.False(saveCmd.CanExecute(null));

                // Assign ObservableCollection -> collection mutations auto-notify computed props & CanExecute!
                var list = new System.Collections.ObjectModel.ObservableCollection<string>();
                cart.Items = list;
                changed.Clear();
                clearCanExecRaised = 0;
                saveCanExecRaised = 0;

                list.Add("Keyboard");
                Assert.Contains("ItemCount", changed);
                Assert.Contains("HasItems", changed);
                Assert.Contains("CanCheckout", changed);
                Assert.Equal(1, clearCanExecRaised);
                Assert.Equal(1, saveCanExecRaised);
                Assert.True(clearCmd.CanExecute(null));
                Assert.False(saveCmd.CanExecute(null));

                // Sync command executes
                clearCmd.Execute(null);
                Assert.Equal(1, (int)cart.ClearedCount);

                // Setting [Observable] Note enables SaveCommand automatically
                cart.Note = "Urgent";
                Assert.True(saveCmd.CanExecute(null));

                // Async command blocks re-entrancy while running
                var tcs = new System.Threading.Tasks.TaskCompletionSource<bool>();
                cart.Gate = tcs;
                saveCmd.Execute(null);
                Assert.False(saveCmd.CanExecute(null));
                tcs.SetResult(true);
                // Pump micro-continuations
                System.Threading.Thread.Sleep(30);
                Assert.True(saveCmd.CanExecute(null));
                Assert.Equal(1, (int)cart.SavedCount);
            }
            catch (Exception ex)
            {
                failure = System.Runtime.ExceptionServices.ExceptionDispatchInfo.Capture(ex);
            }
        });
        thread.SetApartmentState(System.Threading.ApartmentState.STA);
        thread.Start();
        Assert.True(thread.Join(TimeSpan.FromSeconds(20)));
        failure?.Throw();
    }

    [Theory]
    [InlineData("public partial class A : DependencyObject { [DependencyProperty] public partial int Id {get;init;} }", "TX2500")]
    [InlineData("public static partial class A { [AttachedProperty] public static partial int Read(DependencyObject value); }", "TX2501")]
    [InlineData("[TypedView(typeof(int))] public class A {}", "TX2502")]
    [InlineData("[TypedView(typeof(int))] public class A : FrameworkElement { private A() {} }", "TX2502")]
    [InlineData("class Outer { [TypedView(typeof(int))] private class A : FrameworkElement { } }", "TX2502")]
    [InlineData("class Outer { private class Model {} [TypedView(typeof(Model))] public class A : FrameworkElement {} }", "TX2502")]
    [InlineData("[TypedView(typeof(int))] public class A : FrameworkElement {} [TypedView(typeof(int))] public class B : FrameworkElement {}", "TX2503")]
    [InlineData("public partial class A : DependencyObject { public int IdProperty; [DependencyProperty] public partial int Id {get;set;} }", "TX2504")]
    public void Reports_invalid_declarations_at_the_member(string source, string expected)
    {
        var (_, result) = Compile("using TypedXaml.Wpf; using System.Windows;\n" + source);
        Assert.NotEmpty(result.Diagnostics);
        var otherRules = new WpfNativeDesignTimeAnalyzer().SupportedDiagnostics.Concat(new WpfMigrationAnalyzer().SupportedDiagnostics);
        Assert.DoesNotContain(otherRules, rule => rule.Id == expected);
        Assert.All(result.Diagnostics, diagnostic =>
        {
            Assert.Equal(expected, diagnostic.Id);
            Assert.Equal(1, diagnostic.Location.GetLineSpan().StartLinePosition.Line);
        });
    }

    [Theory]
    [InlineData("object", "UserControl", "System.Object")]
    [InlineData("int", "Window", "Window")]
    [InlineData("int", "DialogBase", "Window")]
    public void Rejects_unusable_templates_before_registration(string model, string viewBase, string reason)
    {
        var (assembly, result) = Compile($$"""
            using TypedXaml.Wpf;
            using System.Windows;
            using System.Windows.Controls;
            public class DialogBase : Window { }
            [TypedView(typeof({{model}}))] public class Editor : {{viewBase}} { }
            """);
        var diagnostic = Assert.Single(result.Diagnostics);
        Assert.Equal("TX2502", diagnostic.Id);
        Assert.Contains(reason, diagnostic.GetMessage());
        Assert.Equal(4, diagnostic.Location.GetLineSpan().StartLinePosition.Line);
        Assert.Null(assembly.GetTypeByMetadataName("TypedXaml.Wpf.TypedViews"));
    }

    [Fact]
    public void Component_Observable_State_Prop_and_auto_tracked_computed_properties_work_at_runtime()
    {
        var (assembly, generated) = Compile("""
            using System.Collections.Generic;
            using System.Windows.Controls;
            using TypedXaml.Wpf;

            namespace Fixture
            {
                [Component]
                public partial class FilterCard : UserControl
                {
                    [Prop("All")] public partial string Scope { get; set; }
                    [Observable] private string query = "";
                    [State] private int count;

                    public bool HasFilter => query.Length > 0;
                    public string Summary => HasFilter ? $"{Scope}:{Query} ({Count})" : $"{Scope} ({Count})";
                }

                public static class ReactiveProbe
                {
                    public static bool Run()
                    {
                        var card = new FilterCard();
                        var raised = new List<string?>();
                        card.PropertyChanged += (_, e) => raised.Add(e.PropertyName);

                        card.Query = "laser";
                        if (!card.HasFilter || card.Summary != "All:laser (0)") return false;
                        if (!raised.Contains("Query") || !raised.Contains("HasFilter") || !raised.Contains("Summary")) return false;

                        raised.Clear();
                        card.Count = 3;
                        if (card.Summary != "All:laser (3)") return false;
                        if (!raised.Contains("Count") || !raised.Contains("Summary")) return false;

                        raised.Clear();
                        card.Scope = "Active";
                        if (card.Summary != "Active:laser (3)") return false;
                        if (!raised.Contains("Scope") || !raised.Contains("Summary")) return false;

                        return true;
                    }
                }
            }
            """);
        Assert.Empty(generated.Diagnostics);
        using var image = new MemoryStream();
        var emit = assembly.Emit(image, cancellationToken: TestContext.Current.CancellationToken);
        Assert.True(emit.Success, string.Join("\n", emit.Diagnostics));
        var probe = Assembly.Load(image.ToArray()).GetType("Fixture.ReactiveProbe")!.GetMethod("Run")!;
        ExceptionDispatchInfo? failure = null;
        var thread = new Thread(() =>
        {
            try { Assert.Equal(true, probe.Invoke(null, null)); }
            catch (Exception error) { failure = ExceptionDispatchInfo.Capture(error); }
            finally { System.Windows.Threading.Dispatcher.CurrentDispatcher.InvokeShutdown(); }
        }) { IsBackground = true };
        thread.SetApartmentState(ApartmentState.STA);
        thread.Start();
        Assert.True(thread.Join(TimeSpan.FromSeconds(20)));
        failure?.Throw();
    }

    [Fact]
    public void Reactive_inline_initialized_ObservableCollection_notifies_and_invalid_usages_emit_TX2507()
    {
        // 1. Inline-initialized ObservableCollection field notifies computed props without setter ever running
        var (okComp, okRes) = Compile("""
            using System.Collections.ObjectModel;
            using TypedXaml.Wpf;

            namespace ReactiveFixture;

            public partial class InlineCollectionVm
            {
                [Observable] private ObservableCollection<string> tags = new();
                public int TagCount => Tags.Count;
            }
            """);

        Assert.Empty(okRes.Diagnostics);
        using var pe = new MemoryStream();
        var emit = okComp.Emit(pe, cancellationToken: TestContext.Current.CancellationToken);
        Assert.True(emit.Success, string.Join("\n", emit.Diagnostics));
        var asm = System.Reflection.Assembly.Load(pe.ToArray());
        dynamic vm = Activator.CreateInstance(asm.GetType("ReactiveFixture.InlineCollectionVm", throwOnError: true)!)!;
        var changed = new System.Collections.Generic.List<string?>();
        ((System.ComponentModel.INotifyPropertyChanged)vm).PropertyChanged += (_, e) => changed.Add(e.PropertyName);
        vm.Tags.Add("wpf");
        Assert.Contains("TagCount", changed);
        Assert.Equal(1, (int)vm.TagCount);

        // 2. Readonly [Observable] field and missing [Command(CanExecute = "...")] both emit TX2507
        var (_, badRes) = Compile("""
            using TypedXaml.Wpf;

            namespace ReactiveFixture;

            public partial class BadReactiveVm
            {
                [Observable] private readonly int locked = 1;

                [Command(CanExecute = "DoesNotExist")]
                public void Run() { }
            }
            """);

        Assert.Equal(2, badRes.Diagnostics.Count(d => d.Id == "TX2507"));
    }

    [Fact]
    public void Reactive_generic_class_cyclic_computed_properties_and_nested_diagnostic()
    {
        // 1. Generic reactive class + cyclic computed properties compile & terminate cleanly
        var (okComp, okRes) = Compile("""
            using TypedXaml.Wpf;

            namespace ReactiveFixture;

            public partial class PickerVm<T>
            {
                [Observable] private T? selected;
                public bool HasSelection => Selected is not null;
                public int CycleA => CycleB;
                public int CycleB => CycleA;
            }
            """);

        Assert.Empty(okRes.Diagnostics);
        Assert.DoesNotContain(okComp.GetDiagnostics(TestContext.Current.CancellationToken),
            d => d.Severity == DiagnosticSeverity.Error);

        // 2. Nested reactive class emits TX2507 cleanly
        var (_, nestedRes) = Compile("""
            using TypedXaml.Wpf;

            namespace ReactiveFixture;

            public partial class Outer
            {
                public partial class InnerVm
                {
                    [Observable] private int count;
                }
            }
            """);

        Assert.Contains(nestedRes.Diagnostics, d => d.Id == "TX2507");
    }

    [Fact]
    public void Reactive_CanExecute_method_auto_tracks_dependencies_and_collisions_emit_TX2507()
    {
        // 1. CanExecute METHOD body referencing [Observable] auto-raises CanExecuteChanged
        var (okComp, okRes) = Compile("""
            using TypedXaml.Wpf;

            namespace ReactiveFixture;

            public partial class MethodGuardVm
            {
                [Observable] private string title = "";
                public bool IsNonEmpty => title.Length > 0;
                private bool CanSubmit() => IsNonEmpty;

                [Command(CanExecute = nameof(CanSubmit))]
                public void Submit() { }
            }
            """);

        Assert.Empty(okRes.Diagnostics);
        using var pe = new MemoryStream();
        var emit = okComp.Emit(pe, cancellationToken: TestContext.Current.CancellationToken);
        Assert.True(emit.Success, string.Join("\n", emit.Diagnostics));
        var asm = System.Reflection.Assembly.Load(pe.ToArray());
        dynamic vm = Activator.CreateInstance(asm.GetType("ReactiveFixture.MethodGuardVm", throwOnError: true)!)!;
        var cmd = (System.Windows.Input.ICommand)vm.SubmitCommand;
        var raised = 0;
        cmd.CanExecuteChanged += (_, _) => raised++;
        Assert.False(cmd.CanExecute(null));
        vm.Title = "Ready";
        Assert.Equal(1, raised);
        Assert.True(cmd.CanExecute(null));

        // 2. Duplicate [Observable], duplicate [Command], and non-partial [Prop] all emit TX2507
        var (_, badRes) = Compile("""
            using System.Windows.Controls;
            using TypedXaml.Wpf;

            namespace ReactiveFixture;

            [Component]
            public partial class CollisionVm : UserControl
            {
                [Observable] private string name = "";
                [Observable] private string _name = "";
                [Prop] public string NonPartialProp { get; set; } = "";

                [Command] public void Save() { }
                [Command] public System.Threading.Tasks.Task SaveAsync() => System.Threading.Tasks.Task.CompletedTask;
            }
            """);

        Assert.Equal(3, badRes.Diagnostics.Count(d => d.Id == "TX2507"));
    }

    [Fact]
    public void Reactive_Component_collection_Prop_releases_for_GC_after_window_close_and_nullable_Command_param_preserves_null()
    {
        var (compilation, result) = Compile("""
            using System.Collections.Generic;
            using System.Windows.Controls;
            using TypedXaml.Wpf;

            namespace ReactiveFixture;

            [Component]
            public partial class SharedListComponent : UserControl
            {
                [Prop] public partial IReadOnlyList<string>? Items { get; set; }
                public int ItemCount => Items?.Count ?? 0;
                public int? LastSelected { get; private set; } = -1;

                [Command]
                public void Select(int? id) => LastSelected = id;
            }
            """);

        Assert.Empty(result.Diagnostics);
        using var pe = new MemoryStream();
        var emit = compilation.Emit(pe, cancellationToken: TestContext.Current.CancellationToken);
        Assert.True(emit.Success, string.Join("\n", emit.Diagnostics));
        var asm = System.Reflection.Assembly.Load(pe.ToArray());

        System.Runtime.ExceptionServices.ExceptionDispatchInfo? failure = null;
        var thread = new System.Threading.Thread(() =>
        {
            try
            {
                var longLived = new System.Collections.ObjectModel.ObservableCollection<string>();
                var weakComp = CreateShowAndCloseComponent(asm, longLived);

                for (var i = 0; i < 6 && weakComp.IsAlive; i++)
                {
                    GC.Collect();
                    GC.WaitForPendingFinalizers();
                    GC.Collect();
                    PumpSta(10);
                }

                Assert.False(weakComp.IsAlive, "[Component] leaked via long-lived ObservableCollection [Prop] after Window.Close().");
                GC.KeepAlive(longLived);
            }
            catch (Exception ex)
            {
                failure = System.Runtime.ExceptionServices.ExceptionDispatchInfo.Capture(ex);
            }
            finally
            {
                var dispatcher = System.Windows.Threading.Dispatcher.CurrentDispatcher;
                if (!dispatcher.HasShutdownStarted) dispatcher.InvokeShutdown();
            }
        });
        thread.SetApartmentState(System.Threading.ApartmentState.STA);
        thread.Start();
        Assert.True(thread.Join(TimeSpan.FromSeconds(20)));
        failure?.Throw();

        [System.Runtime.CompilerServices.MethodImpl(System.Runtime.CompilerServices.MethodImplOptions.NoInlining)]
        static WeakReference CreateShowAndCloseComponent(System.Reflection.Assembly assembly, System.Collections.ObjectModel.ObservableCollection<string> shared)
        {
            dynamic comp = Activator.CreateInstance(assembly.GetType("ReactiveFixture.SharedListComponent", throwOnError: true)!)!;
            comp.Items = shared;

            // Verify nullable value-type Command param preserves null vs 42
            var cmd = (System.Windows.Input.ICommand)comp.SelectCommand;
            cmd.Execute(null);
            Assert.Null((int?)comp.LastSelected);
            cmd.Execute(42);
            Assert.Equal(42, (int?)comp.LastSelected);

            var window = new System.Windows.Window
            {
                Content = (System.Windows.UIElement)comp,
                Width = 100,
                Height = 100,
                Left = -10000,
                Top = -10000,
                ShowInTaskbar = false,
                WindowStyle = System.Windows.WindowStyle.None,
                ShowActivated = false
            };
            window.Show();
            PumpSta(20);
            shared.Add("LiveItem");
            Assert.Equal(1, (int)comp.ItemCount);
            window.Close();
            window.Content = null;
            PumpSta(20);
            return new WeakReference((object)comp);
        }

        static void PumpSta(int ms)
        {
            var frame = new System.Windows.Threading.DispatcherFrame();
            var timer = new System.Windows.Threading.DispatcherTimer { Interval = TimeSpan.FromMilliseconds(ms) };
            timer.Tick += (_, _) => { timer.Stop(); frame.Continue = false; };
            timer.Start();
            System.Windows.Threading.Dispatcher.PushFrame(frame);
        }
    }

    [Fact]
    public void Reactive_Component_nullable_value_Prop_custom_OnInitialized_and_tab_resync_work_without_leaks()
    {
        var (compilation, result) = Compile("""
            using System;
            using System.Collections.Generic;
            using System.Windows.Controls;
            using TypedXaml.Wpf;

            namespace ReactiveFixture;

            [Component]
            public partial class CustomInitComponent : UserControl
            {
                [Prop] public partial int? MaxCount { get; set; }
                [Prop] public partial IReadOnlyList<string>? Items { get; set; }
                public int ItemCount => Items?.Count ?? 0;

                protected override void OnInitialized(EventArgs e)
                {
                    base.OnInitialized(e);
                    if (DataContext is null) DataContext = this;
                }
            }
            """);

        Assert.Empty(result.Diagnostics);
        using var pe = new MemoryStream();
        var emit = compilation.Emit(pe, cancellationToken: TestContext.Current.CancellationToken);
        Assert.True(emit.Success, string.Join("\n", emit.Diagnostics));
        var asm = System.Reflection.Assembly.Load(pe.ToArray());

        System.Runtime.ExceptionServices.ExceptionDispatchInfo? failure = null;
        var thread = new System.Threading.Thread(() =>
        {
            try
            {
                var shared = new System.Collections.ObjectModel.ObservableCollection<string>();
                var weakComp = RunTabAndClose(asm, shared);

                for (var i = 0; i < 6 && weakComp.IsAlive; i++)
                {
                    GC.Collect();
                    GC.WaitForPendingFinalizers();
                    GC.Collect();
                    PumpSta(10);
                }

                Assert.False(weakComp.IsAlive, "[Component] with custom OnInitialized leaked via ObservableCollection [Prop].");
                GC.KeepAlive(shared);
            }
            catch (Exception ex)
            {
                failure = System.Runtime.ExceptionServices.ExceptionDispatchInfo.Capture(ex);
            }
            finally
            {
                var dispatcher = System.Windows.Threading.Dispatcher.CurrentDispatcher;
                if (!dispatcher.HasShutdownStarted) dispatcher.InvokeShutdown();
            }
        });
        thread.SetApartmentState(System.Threading.ApartmentState.STA);
        thread.Start();
        Assert.True(thread.Join(TimeSpan.FromSeconds(20)));
        failure?.Throw();

        [System.Runtime.CompilerServices.MethodImpl(System.Runtime.CompilerServices.MethodImplOptions.NoInlining)]
        static WeakReference RunTabAndClose(System.Reflection.Assembly assembly, System.Collections.ObjectModel.ObservableCollection<string> shared)
        {
            dynamic comp = Activator.CreateInstance(assembly.GetType("ReactiveFixture.CustomInitComponent", throwOnError: true)!)!;

            // 1. Nullable value-type [Prop] int? works with null, 10, null without ArgumentException
            Assert.Null((int?)comp.MaxCount);
            comp.MaxCount = 10;
            Assert.Equal(10, (int?)comp.MaxCount);
            comp.MaxCount = null;
            Assert.Null((int?)comp.MaxCount);

            comp.Items = shared;
            var changed = new System.Collections.Generic.List<string?>();
            ((System.ComponentModel.INotifyPropertyChanged)comp).PropertyChanged += (_, e) => changed.Add(e.PropertyName);

            var tabs = new System.Windows.Controls.TabControl();
            tabs.Items.Add(new System.Windows.Controls.TabItem { Header = "A", Content = (System.Windows.UIElement)comp });
            tabs.Items.Add(new System.Windows.Controls.TabItem { Header = "B", Content = new System.Windows.Controls.TextBlock { Text = "Other" } });

            var window = new System.Windows.Window
            {
                Content = tabs,
                Width = 120,
                Height = 120,
                Left = -10000,
                Top = -10000,
                ShowInTaskbar = false,
                WindowStyle = System.Windows.WindowStyle.None,
                ShowActivated = false
            };
            window.Show();
            PumpSta(20);

            // Switch away -> hidden; add item while detached; switch back -> must re-sync ItemCount!
            tabs.SelectedIndex = 1;
            PumpSta(20);
            changed.Clear();
            shared.Add("AddedWhileHidden");
            Assert.DoesNotContain("ItemCount", changed);

            tabs.SelectedIndex = 0;
            PumpSta(20);
            Assert.Contains("ItemCount", changed);
            Assert.Equal(1, (int)comp.ItemCount);

            window.Close();
            window.Content = null;
            tabs.Items.Clear();
            PumpSta(20);
            return new WeakReference((object)comp);
        }

        static void PumpSta(int ms)
        {
            var frame = new System.Windows.Threading.DispatcherFrame();
            var timer = new System.Windows.Threading.DispatcherTimer { Interval = TimeSpan.FromMilliseconds(ms) };
            timer.Tick += (_, _) => { timer.Stop(); frame.Continue = false; };
            timer.Start();
            System.Windows.Threading.Dispatcher.PushFrame(frame);
        }
    }

    [Fact]
    public void Reactive_Component_supports_NaN_Prop_default_and_TaskOfT_Command()
    {
        var (compilation, result) = Compile("""
            using System.Threading.Tasks;
            using System.Windows.Controls;
            using TypedXaml.Wpf;

            namespace ReactiveFixture;

            [Component]
            public partial class NanAndTaskResultComponent : UserControl
            {
                [Prop(double.NaN)] public partial double CardWidth { get; set; }
                public int RunCount { get; private set; }

                [Command]
                public async Task<bool> ConfirmAsync()
                {
                    await Task.Yield();
                    RunCount++;
                    return true;
                }
            }
            """);

        Assert.Empty(result.Diagnostics);
        using var pe = new MemoryStream();
        var emit = compilation.Emit(pe, cancellationToken: TestContext.Current.CancellationToken);
        Assert.True(emit.Success, string.Join("\n", emit.Diagnostics));
        var asm = System.Reflection.Assembly.Load(pe.ToArray());

        System.Runtime.ExceptionServices.ExceptionDispatchInfo? failure = null;
        var thread = new System.Threading.Thread(() =>
        {
            try
            {
                dynamic comp = Activator.CreateInstance(asm.GetType("ReactiveFixture.NanAndTaskResultComponent", throwOnError: true)!)!;
                Assert.True(double.IsNaN((double)comp.CardWidth));
                var cmd = (System.Windows.Input.ICommand)comp.ConfirmCommand;
                cmd.Execute(null);
                System.Threading.Thread.Sleep(30);
                Assert.Equal(1, (int)comp.RunCount);
            }
            catch (Exception ex)
            {
                failure = System.Runtime.ExceptionServices.ExceptionDispatchInfo.Capture(ex);
            }
        });
        thread.SetApartmentState(System.Threading.ApartmentState.STA);
        thread.Start();
        Assert.True(thread.Join(TimeSpan.FromSeconds(20)));
        failure?.Throw();
    }

    [Fact]
    public void Hosted_Component_UserControl_preserves_parent_DataContext_for_outer_Prop_and_binds_inner_Content_to_self()
    {
        var (compilation, result) = Compile("""
            using System.ComponentModel;
            using System.Windows.Controls;
            using System.Windows.Data;
            using TypedXaml.Wpf;

            namespace ReactiveFixture;

            public sealed class ParentVm : INotifyPropertyChanged
            {
                private string parentLabel = "FromParent";
                public string ParentLabel
                {
                    get => parentLabel;
                    set { parentLabel = value; PropertyChanged?.Invoke(this, new(nameof(ParentLabel))); }
                }
                public event PropertyChangedEventHandler? PropertyChanged;
            }

            [Component]
            public partial class HostedBadge : UserControl
            {
                [Prop] public partial string? Label { get; set; }
                [Observable] private int clicks;
                public string Display => $"[{Label}] ({Clicks})";

                public TextBlock InnerText { get; }

                public HostedBadge()
                {
                    BeginInit();
                    InnerText = new TextBlock();
                    InnerText.SetBinding(TextBlock.TextProperty, new Binding(nameof(Display)));
                    Content = InnerText;
                    EndInit();
                }
            }
            """);

        Assert.Empty(result.Diagnostics);
        using var pe = new MemoryStream();
        var emit = compilation.Emit(pe, cancellationToken: TestContext.Current.CancellationToken);
        Assert.True(emit.Success, string.Join("\n", emit.Diagnostics));
        var asm = System.Reflection.Assembly.Load(pe.ToArray());

        System.Runtime.ExceptionServices.ExceptionDispatchInfo? failure = null;
        var thread = new System.Threading.Thread(() =>
        {
            try
            {
                dynamic parentVm = Activator.CreateInstance(asm.GetType("ReactiveFixture.ParentVm", throwOnError: true)!)!;
                var badgeType = asm.GetType("ReactiveFixture.HostedBadge", throwOnError: true)!;
                dynamic badge = Activator.CreateInstance(badgeType)!;
                var labelDp = (System.Windows.DependencyProperty)badgeType.GetField("LabelProperty")!.GetValue(null)!;
                ((System.Windows.FrameworkElement)badge).SetBinding(labelDp, new System.Windows.Data.Binding("ParentLabel"));

                var window = new System.Windows.Window
                {
                    DataContext = (object)parentVm,
                    Content = (System.Windows.UIElement)badge,
                    Width = 150,
                    Height = 100,
                    Left = -10000,
                    Top = -10000,
                    ShowInTaskbar = false,
                    WindowStyle = System.Windows.WindowStyle.None,
                    ShowActivated = false
                };
                try
                {
                    window.Show();
                    var frame = new System.Windows.Threading.DispatcherFrame();
                    var timer = new System.Windows.Threading.DispatcherTimer { Interval = TimeSpan.FromMilliseconds(20) };
                    timer.Tick += (_, _) => { timer.Stop(); frame.Continue = false; };
                    timer.Start();
                    System.Windows.Threading.Dispatcher.PushFrame(frame);

                    var inner = (System.Windows.Controls.TextBlock)badge.InnerText;
                    Assert.Equal("FromParent", (string?)badge.Label);
                    Assert.Equal("[FromParent] (0)", inner.Text);

                    parentVm.ParentLabel = "Updated";
                    Assert.Equal("Updated", (string?)badge.Label);
                    Assert.Equal("[Updated] (0)", inner.Text);

                    badge.Clicks = 3;
                    Assert.Equal("[Updated] (3)", inner.Text);
                }
                finally
                {
                    window.Close();
                }
            }
            catch (Exception ex)
            {
                failure = System.Runtime.ExceptionServices.ExceptionDispatchInfo.Capture(ex);
            }
            finally
            {
                var dispatcher = System.Windows.Threading.Dispatcher.CurrentDispatcher;
                if (!dispatcher.HasShutdownStarted) dispatcher.InvokeShutdown();
            }
        });
        thread.SetApartmentState(System.Threading.ApartmentState.STA);
        thread.Start();
        Assert.True(thread.Join(TimeSpan.FromSeconds(20)));
        failure?.Throw();
    }

    [Fact]
    public void Reactive_Page_Component_and_integral_Prop_defaults_long_byte_register_cleanly()
    {
        var (compilation, result) = Compile("""
            using System.Windows.Controls;
            using TypedXaml.Wpf;

            namespace ReactiveFixture;

            [Component]
            public partial class SettingsPage : Page
            {
                [Prop(10L)] public partial long MaxBytes { get; set; }
                [Prop((byte)5)] public partial byte Retries { get; set; }
                [Observable] private string heading = "Settings";

                public TextBlock Body { get; }

                public SettingsPage()
                {
                    BeginInit();
                    Body = new TextBlock();
                    Content = Body;
                    EndInit();
                }
            }
            """);

        Assert.Empty(result.Diagnostics);
        using var pe = new MemoryStream();
        var emit = compilation.Emit(pe, cancellationToken: TestContext.Current.CancellationToken);
        Assert.True(emit.Success, string.Join("\n", emit.Diagnostics));
        var asm = System.Reflection.Assembly.Load(pe.ToArray());

        System.Runtime.ExceptionServices.ExceptionDispatchInfo? failure = null;
        var thread = new System.Threading.Thread(() =>
        {
            try
            {
                dynamic page = Activator.CreateInstance(asm.GetType("ReactiveFixture.SettingsPage", throwOnError: true)!)!;
                Assert.Equal(10L, (long)page.MaxBytes);
                Assert.Equal((byte)5, (byte)page.Retries);
                Assert.Same((object)page, ((System.Windows.FrameworkElement)page.Body).DataContext);
            }
            catch (Exception ex)
            {
                failure = System.Runtime.ExceptionServices.ExceptionDispatchInfo.Capture(ex);
            }
        });
        thread.SetApartmentState(System.Threading.ApartmentState.STA);
        thread.Start();
        Assert.True(thread.Join(TimeSpan.FromSeconds(20)));
        failure?.Throw();
    }

    [Fact]
    public void Reactive_derived_class_respects_base_OnPropertyChanged_accessibility_and_diagnoses_inaccessible_base()
    {
        // 1. Base class with protected OnPropertyChanged(string?) works cleanly
        var (okComp, okRes) = Compile("""
            using System.ComponentModel;
            using TypedXaml.Wpf;

            namespace ReactiveFixture;

            public class GoodBaseVm : INotifyPropertyChanged
            {
                public event PropertyChangedEventHandler? PropertyChanged;
                protected void OnPropertyChanged(string? name) => PropertyChanged?.Invoke(this, new(name));
            }

            public partial class GoodDerivedVm : GoodBaseVm
            {
                [Observable] private int extra;
            }
            """);

        Assert.Empty(okRes.Diagnostics);
        Assert.DoesNotContain(okComp.GetDiagnostics(TestContext.Current.CancellationToken),
            d => d.Severity == DiagnosticSeverity.Error);

        // 2. Base class with private OnPropertyChanged(string?) emits TX2507 instead of broken CS0122/CS0070
        var (_, badRes) = Compile("""
            using System.ComponentModel;
            using TypedXaml.Wpf;

            namespace ReactiveFixture;

            public class PrivateBaseVm : INotifyPropertyChanged
            {
                public event PropertyChangedEventHandler? PropertyChanged;
                private void OnPropertyChanged(string? name) => PropertyChanged?.Invoke(this, new(name));
            }

            public partial class BadDerivedVm : PrivateBaseVm
            {
                [Observable] private int extra;
            }
            """);

        Assert.Contains(badRes.Diagnostics, d => d.Id == "TX2507");
    }

    [Fact]
    public void Derived_reactive_class_does_not_emit_CS0122_when_base_has_private_OnPropertyChanged()
    {
        var (compilation, result) = Compile("""
            using TypedXaml.Wpf;
            namespace ReactiveInheritance;

            [Observable]
            public partial class BaseVm
            {
                [State] private int count;
                private void OnPropertyChanged(string? name) { }
            }

            [Observable]
            public partial class DerivedVm : BaseVm
            {
                [State] private string name = "";
            }
            """);

        Assert.Contains(result.Diagnostics, d => d.Id == "TX2507");
        Assert.DoesNotContain(
            compilation.GetDiagnostics(TestContext.Current.CancellationToken),
            d => d.Id == "CS0122");
    }

    [Fact]
    public void Does_not_emit_helpers_for_unrelated_attributes()
    {
        var (_, result) = Compile("""
            namespace Other;
            public sealed class DependencyPropertyAttribute : System.Attribute { }
            public class Example { [DependencyProperty] public string Value { get; set; } = ""; }
            """);
        Assert.Empty(result.GeneratedTrees);
        Assert.Empty(result.Diagnostics);
    }

    [Fact]
    public void Existing_property_users_keep_their_third_party_part_attribute()
    {
        var (assembly, result) = Compile("""
            using Other;
            using TypedXaml.Wpf;
            namespace Other { public sealed class PartAttribute : System.Attribute { } }
            public partial class Widget : System.Windows.DependencyObject
            {
                [DependencyProperty] public partial bool Ready { get; set; }
                [Part] public int Component { get; set; }
            }
            """);
        Assert.Empty(result.Diagnostics);
        Assert.Null(assembly.GetTypeByMetadataName("TypedXaml.Wpf.PartAttribute"));
        Assert.Null(assembly.GetTypeByMetadataName("TypedXaml.Wpf.RoutedEventAttribute"));
        Assert.DoesNotContain(assembly.GetDiagnostics(TestContext.Current.CancellationToken), d => d.Severity == DiagnosticSeverity.Error);
    }

    [Theory]
    [InlineData("", true)]
    [InlineData("protected override void OnStartup(StartupEventArgs e) { base.OnStartup(e); }", false)]
    public void Startup_registration_respects_existing_override(string startup, bool generated)
    {
        var (assembly, _) = Compile(Declarations +
            $"\npublic partial class App : Application {{ [AttachedProperty] public static partial bool GetBusy(DependencyObject target); {startup} public static void Main() {{}} }}",
            OutputKind.WindowsApplication);
        Assert.DoesNotContain(assembly.GetDiagnostics(TestContext.Current.CancellationToken), d => d.Severity == DiagnosticSeverity.Error);
        var method = Assert.Single(assembly.GetTypeByMetadataName("Fixture.App")!.GetMembers("OnStartup"));
        Assert.Equal(generated, method.Locations[0].SourceTree!.FilePath.EndsWith(".g.cs", StringComparison.Ordinal));
    }

    [Fact]
    public void Keyword_names_and_names_that_differ_in_case_generate_separate_files()
    {
        var (compilation, result) = Compile("""
            using TypedXaml.Wpf;
            namespace My.@event { public partial class @do : System.Windows.Controls.Control { [DependencyProperty] public partial string? A { get; set; } } }
            public partial class Item : System.Windows.Controls.Control { [DependencyProperty] public partial string? A { get; set; } }
            public partial class ITEM : System.Windows.Controls.Control { [DependencyProperty] public partial string? A { get; set; } }
            """);
        Assert.All(result.Results, generator => Assert.Null(generator.Exception));
        Assert.DoesNotContain(compilation.GetDiagnostics(TestContext.Current.CancellationToken), d => d.Severity == DiagnosticSeverity.Error);
    }

    [Fact]
    public void Cross_assembly_generated_components_bind_and_validate_in_consuming_app()
    {
        var (library, _) = Compile(Declarations);
        using var image = new MemoryStream();
        var emitted = library.Emit(image, cancellationToken: TestContext.Current.CancellationToken);
        Assert.True(emitted.Success, string.Join("\n", emitted.Diagnostics));
        var reference = MetadataReference.CreateFromImage(image.ToArray());
        var declarations = " xmlns:lib=\"clr-namespace:Fixture;assembly=" + library.AssemblyName + "\"";

        NativeTestSchema.Prepare("""
            <StackPanel>
              <lib:SearchBox Placeholder="{wx:Bind Name}" lib:Hints.Rank="{wx:Bind Count}" />
            </StackPanel>
            """, declarations: declarations, reference: reference).AssertSuccess(2);

        NativeTestSchema.Prepare("""
            <StackPanel>
              <lib:SearchBox Placeholder="{wx:Bind Missing}" />
            </StackPanel>
            """, declarations: declarations, reference: reference).AssertFailure("TX0215");
    }

    private static readonly MetadataReference[] References =
        ((string)AppContext.GetData("TRUSTED_PLATFORM_ASSEMBLIES")!).Split(Path.PathSeparator)
            .Select(path => (MetadataReference)MetadataReference.CreateFromFile(path)).ToArray();

    internal static (Compilation Compilation, GeneratorDriverRunResult Result) Compile(string source,
        OutputKind outputKind = OutputKind.DynamicallyLinkedLibrary)
    {
        var token = TestContext.Current.CancellationToken;
        var input = CSharpCompilation.Create("ComponentTest_" + Guid.NewGuid().ToString("N"),
            [CSharpSyntaxTree.ParseText(source, cancellationToken: token)], References,
            new CSharpCompilationOptions(outputKind).WithNullableContextOptions(NullableContextOptions.Enable));
        var driver = CSharpGeneratorDriver.Create(new WpfComponentGenerator())
            .RunGeneratorsAndUpdateCompilation(input, out var result, out _, token);
        return (result, driver.GetRunResult());
    }
}
