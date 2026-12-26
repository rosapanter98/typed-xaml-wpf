using System;
using System.IO;
using System.Linq;
using System.Reflection;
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
using Microsoft.CodeAnalysis;
using Microsoft.CodeAnalysis.CSharp;
using Microsoft.CodeAnalysis.CSharp.Syntax;
using TypedXaml.Wpf.Core.Native;
using Xunit;

namespace TypedXaml.Wpf.Native.Tests;

public sealed class DirectDataTriggerTests
{
    private const string ModelSource = """
        using System;
        using System.Collections.ObjectModel;
        using System.ComponentModel;
        using System.Threading;

        namespace NativePrepareFixture;

        public enum LoanStatus { Normal, Urgent, Closed }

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

            public bool IsOverdue
            {
                get => Volatile.Read(ref isOverdue);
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
        Assert.DoesNotContain("<DataTrigger", fixture.Result.PreparedXaml, StringComparison.Ordinal);
        Assert.DoesNotContain("Style.Triggers", fixture.Result.PreparedXaml, StringComparison.Ordinal);
        Assert.Contains("__WXSG_DirectTriggers_", fixture.Result.PreparedXaml, StringComparison.Ordinal);
        Assert.Contains("Slot=\"0\"", fixture.Result.PreparedXaml, StringComparison.Ordinal);
        Assert.Contains("CreateFrozenBrush(255, 211, 47, 47)", fixture.Result.GeneratedSource, StringComparison.Ordinal);
        Assert.Contains("static readonly global::System.Windows.Media.SolidColorBrush", fixture.Result.GeneratedSource, StringComparison.Ordinal);
        Assert.Contains("static readonly global::System.Windows.FontWeight", fixture.Result.GeneratedSource, StringComparison.Ordinal);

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
        Assert.DoesNotContain("<DataTrigger", fixture.Result.PreparedXaml, StringComparison.Ordinal);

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
        Assert.DoesNotContain("<DataTrigger", fixture.Result.PreparedXaml, StringComparison.Ordinal);
        // Styles with NO base setters are removed completely!
        Assert.DoesNotContain("<Border.Style", fixture.Result.PreparedXaml, StringComparison.Ordinal);
        Assert.DoesNotContain("<TextBlock.Style", fixture.Result.PreparedXaml, StringComparison.Ordinal);
        Assert.Contains("Slot=\"0\"", fixture.Result.PreparedXaml, StringComparison.Ordinal);
        Assert.Contains("Slot=\"1\"", fixture.Result.PreparedXaml, StringComparison.Ordinal);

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
        Assert.Contains("<DataTrigger", fixture.Result.PreparedXaml, StringComparison.Ordinal);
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
        Assert.Contains("<DataTrigger", nonDirect.Result.PreparedXaml, StringComparison.Ordinal);

        // 2. Designer Preview (CompactPreviewLine on <Grid Rows="*"> at line 2)
        var previewCompiler = new WpfNativeBindingCompiler(useBatchedValidation: true, implicitProperties: true,
            implicitExtensions: true) { DirectBindings = true, CompactPreviewLine = 2 };
        var previewResult = previewCompiler.Prepare(nonDirect.Input, nonDirect.Compilation, nonDirect.Options,
            TestContext.Current.CancellationToken);
        Assert.True(previewResult.Success, string.Join(Environment.NewLine, previewResult.Diagnostics));
        Assert.Equal(0, previewResult.BindingCount);
        Assert.Empty(previewResult.GeneratedSource);
        Assert.DoesNotContain("__WXSG_DirectTriggers_", previewResult.PreparedXaml, StringComparison.Ordinal);
        Assert.Contains("<DataTrigger", previewResult.PreparedXaml, StringComparison.Ordinal);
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
