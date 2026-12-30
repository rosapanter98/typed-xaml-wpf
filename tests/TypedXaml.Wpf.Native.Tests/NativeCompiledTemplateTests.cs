using System;
using System.Collections.Generic;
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
using System.Xml.Linq;
using Microsoft.CodeAnalysis;
using Microsoft.CodeAnalysis.CSharp;
using Microsoft.CodeAnalysis.CSharp.Syntax;
using TypedXaml.Wpf.Core.Native;
using Xunit;

namespace TypedXaml.Wpf.Native.Tests;

public sealed class NativeCompiledTemplateTests
{
    private const string ItemModelSource = """
        using System;
        using System.Collections.ObjectModel;
        using System.ComponentModel;
        using System.Threading;

        namespace NativePrepareFixture;

        public enum ItemSeverity { Info, Warning, Critical }

        public sealed class CardRow : INotifyPropertyChanged
        {
            private string title;
            private int count;
            private bool isActive;
            private ItemSeverity severity;
            private decimal amount;

            public CardRow(string title, int count, bool isActive = true, ItemSeverity severity = ItemSeverity.Info, decimal amount = 0m)
            {
                this.title = title;
                this.count = count;
                this.isActive = isActive;
                this.severity = severity;
                this.amount = amount;
            }

            public event PropertyChangedEventHandler? PropertyChanged;

            public int SubscriberCount => PropertyChanged?.GetInvocationList().Length ?? 0;

            public string Title
            {
                get => Volatile.Read(ref title);
                set { Volatile.Write(ref title, value); PropertyChanged?.Invoke(this, new PropertyChangedEventArgs(nameof(Title))); }
            }

            public int Count
            {
                get => Volatile.Read(ref count);
                set { Volatile.Write(ref count, value); PropertyChanged?.Invoke(this, new PropertyChangedEventArgs(nameof(Count))); }
            }

            public bool IsActive
            {
                get => Volatile.Read(ref isActive);
                set { Volatile.Write(ref isActive, value); PropertyChanged?.Invoke(this, new PropertyChangedEventArgs(nameof(IsActive))); }
            }

            public ItemSeverity Severity
            {
                get => (ItemSeverity)Volatile.Read(ref System.Runtime.CompilerServices.Unsafe.As<ItemSeverity, int>(ref severity));
                set
                {
                    Volatile.Write(ref System.Runtime.CompilerServices.Unsafe.As<ItemSeverity, int>(ref severity), (int)value);
                    PropertyChanged?.Invoke(this, new PropertyChangedEventArgs(nameof(Severity)));
                }
            }

            public decimal Amount
            {
                get => amount;
                set { amount = value; PropertyChanged?.Invoke(this, new PropertyChangedEventArgs(nameof(Amount))); }
            }
        }

        public sealed class CardListVm : INotifyPropertyChanged
        {
            public event PropertyChangedEventHandler? PropertyChanged { add { } remove { } }
            public ObservableCollection<CardRow> Items { get; } =
            [
                new CardRow("Alpha", 42, isActive: true, severity: ItemSeverity.Warning, amount: 12.5m),
                new CardRow("Beta", 7, isActive: false, severity: ItemSeverity.Critical, amount: 99.25m)
            ];
        }
        """;

    private const string CardTemplateBody = """
        <ItemsControl x:Name="List" ItemsSource="{Bind Items}">
            <ItemsControl.ItemTemplate>
                <DataTemplate DataType="{x:Type local:CardRow}">
                    <Border Background="#FF1E1E1E" CornerRadius="4" Padding="8,4">
                        <Grid>
                            <StackPanel>
                                <TextBlock Text="{Bind Title}" Foreground="White" FontWeight="Bold" />
                                <TextBlock Text="{Bind Count}" />
                            </StackPanel>
                        </Grid>
                    </Border>
                </DataTemplate>
            </ItemsControl.ItemTemplate>
        </ItemsControl>
        """;

    [Fact]
    public void Compiled_DataTemplate_bypasses_BAML_hoists_frozen_resources_updates_live_and_handles_recycling_and_unload()
    {
        var fixture = NativeTestSchema.Prepare(CardTemplateBody, dataType: "local:CardListVm", extraSource: ItemModelSource,
            implicitProperties: true, implicitExtensions: true, directBindings: true, directBindingsReport: true);
        fixture.AssertSuccess(3);

        // PreparedXaml replaces the entire DataTemplate body with the generated Decorator host.
        Assert.Contains("__WXSG_Template_", fixture.Result.PreparedXaml, StringComparison.Ordinal);
        Assert.DoesNotContain("Slot=\"", fixture.Result.PreparedXaml, StringComparison.Ordinal);
        Assert.False(HasElement(fixture.Result.PreparedXaml, "Border"));
        Assert.False(HasElement(fixture.Result.PreparedXaml, "Grid"));
        Assert.False(HasElement(fixture.Result.PreparedXaml, "StackPanel"));
        Assert.False(HasElement(fixture.Result.PreparedXaml, "TextBlock"));
        Assert.DoesNotContain("<Binding", fixture.Result.PreparedXaml, StringComparison.Ordinal);
        Assert.DoesNotContain("__TxDirectTemplate_", fixture.Result.PreparedXaml, StringComparison.Ordinal);

        // Generated C# hoists a frozen brush, corner radius, thickness and font weight.
        Assert.Contains(" = global::System.Windows.Controls;", fixture.Result.GeneratedSource, StringComparison.Ordinal);
        Assert.DoesNotContain("new global::System.Windows.Controls", fixture.Result.GeneratedSource, StringComparison.Ordinal);
        Assert.DoesNotContain("class TBorder", fixture.Result.GeneratedSource, StringComparison.Ordinal);
        Assert.DoesNotContain("class TText", fixture.Result.GeneratedSource, StringComparison.Ordinal);
        Assert.Contains("CreateFrozenBrush(0xFF, 0x1E, 0x1E, 0x1E)", fixture.Result.GeneratedSource, StringComparison.Ordinal);
        Assert.Contains("brush.Freeze();", fixture.Result.GeneratedSource, StringComparison.Ordinal);
        Assert.Contains("global::System.Windows.Media.Brushes.White", fixture.Result.GeneratedSource, StringComparison.Ordinal);
        Assert.Contains("new global::System.Windows.CornerRadius(4d)", fixture.Result.GeneratedSource, StringComparison.Ordinal);
        Assert.Contains("new global::System.Windows.Thickness(8d, 4d, 8d, 4d)", fixture.Result.GeneratedSource, StringComparison.Ordinal);
        Assert.Contains("global::System.Windows.FontWeights.Bold", fixture.Result.GeneratedSource, StringComparison.Ordinal);

        // DirectBindingsReport reports [compiled-template] explanations.
        var compiledExplanations = fixture.Result.BindingExplanations.Where(e => e.ReasonCode == "compiled-template").ToArray();
        Assert.Equal(2, compiledExplanations.Length);
        Assert.All(compiledExplanations, e => Assert.Contains("[compiled-template]", e.Message, StringComparison.Ordinal));

        RunOnSta(() =>
        {
            var (asm, view) = LoadLiveView(fixture);
            dynamic vm = Activator.CreateInstance(asm.GetType("NativePrepareFixture.CardListVm", true)!)!;
            view.DataContext = vm;

            using var host = new HwndSource(new HwndSourceParameters("CompiledTemplateHost")
            {
                WindowStyle = 0,
                Width = 400,
                Height = 260
            });
            host.RootVisual = view;
            void Pump() => Dispatcher.CurrentDispatcher.Invoke(() => { }, DispatcherPriority.ApplicationIdle);
            Pump();

            var list = (ItemsControl)view.FindName("List");
            var row0Container = list.ItemContainerGenerator.ContainerFromIndex(0);
            var row1Container = list.ItemContainerGenerator.ContainerFromIndex(1);
            Assert.NotNull(row0Container);
            Assert.NotNull(row1Container);

            var border0 = FindVisualChild<Border>(row0Container!);
            var border1 = FindVisualChild<Border>(row1Container!);
            Assert.NotNull(border0);
            Assert.NotNull(border1);

            // Hoisted & frozen SolidColorBrush singletons shared across realized rows.
            var bg0 = Assert.IsType<SolidColorBrush>(border0!.Background);
            var bg1 = Assert.IsType<SolidColorBrush>(border1!.Background);
            Assert.True(bg0.IsFrozen);
            Assert.Same(bg0, bg1);
            Assert.Equal(Color.FromArgb(0xFF, 0x1E, 0x1E, 0x1E), bg0.Color);
            Assert.Equal(new CornerRadius(4), border0.CornerRadius);
            Assert.Equal(new Thickness(8, 4, 8, 4), border0.Padding);

            var texts0 = FindVisualChildren<TextBlock>(border0);
            var texts1 = FindVisualChildren<TextBlock>(border1);
            Assert.Equal(2, texts0.Count);
            Assert.Equal(2, texts1.Count);

            var title0 = texts0[0];
            var count0 = texts0[1];
            var title1 = texts1[0];
            var count1 = texts1[1];

            // Zero BindingExpression on compiled template TextBlocks.
            Assert.Null(BindingOperations.GetBindingExpression(title0, TextBlock.TextProperty));
            Assert.Null(BindingOperations.GetBindingExpression(count0, TextBlock.TextProperty));

            // Hoisted foreground brush is frozen and shared; FontWeight is Bold.
            var fg0 = Assert.IsType<SolidColorBrush>(title0.Foreground);
            var fg1 = Assert.IsType<SolidColorBrush>(title1.Foreground);
            Assert.True(fg0.IsFrozen);
            Assert.Same(fg0, fg1);
            Assert.Equal(Colors.White, fg0.Color);
            Assert.Equal(FontWeights.Bold, title0.FontWeight);

            // Initial rendered text.
            Assert.Equal("Alpha", title0.Text);
            Assert.Equal("42", count0.Text);
            Assert.Equal("Beta", title1.Text);
            Assert.Equal("7", count1.Text);
            Assert.Equal(1, (int)vm.Items[0].SubscriberCount);
            Assert.Equal(1, (int)vm.Items[1].SubscriberCount);

            // Live UI-thread update.
            vm.Items[0].Title = "Alpha-UI";
            vm.Items[0].Count = 100;
            Assert.Equal("Alpha-UI", title0.Text);
            Assert.Equal("100", count0.Text);

            // Live worker-thread burst coalescing.
            Task.Run(() =>
            {
                for (var i = 0; i < 64; i++)
                {
                    vm.Items[0].Title = "Worker-" + i;
                    vm.Items[0].Count = 200 + i;
                }
            }).GetAwaiter().GetResult();
            Pump();
            Assert.Equal("Worker-63", title0.Text);
            Assert.Equal("263", count0.Text);

            // Unloaded detaches subscriptions; Loaded re-attaches and picks up missed edits.
            host.RootVisual = null;
            Pump();
            Assert.Equal(0, (int)vm.Items[0].SubscriberCount);
            Assert.Equal(0, (int)vm.Items[1].SubscriberCount);

            vm.Items[0].Title = "While-Unloaded";
            vm.Items[0].Count = 555;

            host.RootVisual = view;
            Pump();
            Assert.Equal(1, (int)vm.Items[0].SubscriberCount);
            Assert.Equal("While-Unloaded", title0.Text);
            Assert.Equal("555", count0.Text);

            // DisconnectedSource recycling on a standalone ContentPresenter.
            var template = list.ItemTemplate;
            var presenter = new ContentPresenter { Content = vm.Items[0], ContentTemplate = template };
            presenter.ApplyTemplate();
            var recycledTexts = FindVisualChildren<TextBlock>(presenter);
            Assert.Equal(2, recycledTexts.Count);
            Assert.Equal("While-Unloaded", recycledTexts[0].Text);
            Assert.Equal("555", recycledTexts[1].Text);
            Assert.Equal(2, (int)vm.Items[0].SubscriberCount);

            // Transition to DisconnectedSource detaches immediately.
            presenter.DataContext = BindingOperations.DisconnectedSource;
            Assert.Equal(1, (int)vm.Items[0].SubscriberCount);

            // Stale worker update while disconnected must not revive or overwrite recycled row.
            Task.Run(() => { vm.Items[0].Title = "Stale-Edit"; }).GetAwaiter().GetResult();
            presenter.DataContext = vm.Items[1];
            Pump();
            Assert.Equal("Beta", recycledTexts[0].Text);
            Assert.Equal("7", recycledTexts[1].Text);
            Assert.Equal(2, (int)vm.Items[1].SubscriberCount);

            presenter.DataContext = BindingOperations.DisconnectedSource;
            Assert.Equal(1, (int)vm.Items[1].SubscriberCount);

            host.RootVisual = null;
            Pump();
            Assert.Equal(0, (int)vm.Items[0].SubscriberCount);
            Assert.Equal(0, (int)vm.Items[1].SubscriberCount);
        });
    }

    [Fact]
    public void Compiled_templates_support_multiple_slots_grid_tracks_dockpanel_enums_and_language_changes()
    {
        const string body = """
            <StackPanel>
                <ItemsControl x:Name="PrimaryList" ItemsSource="{Bind Items}" Language="en-US">
                    <ItemsControl.ItemTemplate>
                        <DataTemplate>
                            <Border Background="#222" BorderBrush="#444" BorderThickness="1" Margin="4" CornerRadius="2,4,6,8">
                                <Grid>
                                    <Grid.RowDefinitions>
                                        <RowDefinition Height="Auto" />
                                        <RowDefinition Height="2*" />
                                    </Grid.RowDefinitions>
                                    <Grid.ColumnDefinitions>
                                        <ColumnDefinition Width="120" />
                                        <ColumnDefinition Width="*" />
                                    </Grid.ColumnDefinitions>
                                    <TextBlock Grid.Row="0" Grid.Column="0" Text="{Bind Title}" FontStyle="Italic" TextTrimming="CharacterEllipsis" />
                                    <TextBlock Grid.Row="0" Grid.Column="1" Text="{Bind Amount}" TextAlignment="Right" />
                                    <TextBlock Grid.Row="1" Grid.Column="0" Grid.ColumnSpan="2" Text="{Bind Severity}" Opacity="0.8" />
                                </Grid>
                            </Border>
                        </DataTemplate>
                    </ItemsControl.ItemTemplate>
                </ItemsControl>
                <ItemsControl x:Name="SecondaryList" ItemsSource="{Bind Items}">
                    <ItemsControl.ItemTemplate>
                        <DataTemplate DataType="{x:Type local:CardRow}">
                            <DockPanel Background="AliceBlue" LastChildFill="True">
                                <TextBlock DockPanel.Dock="Left" Text="Active:" Margin="0,0,6,0" FontWeight="SemiBold" />
                                <TextBlock Text="{Bind IsActive, Mode=OneTime}" HorizontalAlignment="Right" VerticalAlignment="Center" />
                            </DockPanel>
                        </DataTemplate>
                    </ItemsControl.ItemTemplate>
                </ItemsControl>
            </StackPanel>
            """;

        var fixture = NativeTestSchema.Prepare(body, dataType: "local:CardListVm", extraSource: ItemModelSource,
            implicitProperties: true, implicitExtensions: true, directBindings: true);
        fixture.AssertSuccess(6);

        Assert.Contains("Slot=\"0\"", fixture.Result.PreparedXaml, StringComparison.Ordinal);
        Assert.Contains("Slot=\"1\"", fixture.Result.PreparedXaml, StringComparison.Ordinal);
        Assert.False(HasElement(fixture.Result.PreparedXaml, "Border"));
        Assert.False(HasElement(fixture.Result.PreparedXaml, "DockPanel"));
        Assert.False(HasElement(fixture.Result.PreparedXaml, "TextBlock"));

        RunOnSta(() =>
        {
            var (asm, view) = LoadLiveView(fixture);
            dynamic vm = Activator.CreateInstance(asm.GetType("NativePrepareFixture.CardListVm", true)!)!;
            view.DataContext = vm;

            using var host = new HwndSource(new HwndSourceParameters("MultiSlotHost") { WindowStyle = 0, Width = 500, Height = 300 });
            host.RootVisual = view;
            Dispatcher.CurrentDispatcher.Invoke(() => { }, DispatcherPriority.ApplicationIdle);

            var primary = (ItemsControl)view.FindName("PrimaryList");
            var secondary = (ItemsControl)view.FindName("SecondaryList");

            var p0 = primary.ItemContainerGenerator.ContainerFromIndex(0);
            Assert.NotNull(p0);
            var grid = FindVisualChild<Grid>(p0!);
            Assert.NotNull(grid);
            Assert.Equal(2, grid!.RowDefinitions.Count);
            Assert.True(grid.RowDefinitions[0].Height.IsAuto);
            Assert.Equal(new GridLength(2, GridUnitType.Star), grid.RowDefinitions[1].Height);
            Assert.Equal(2, grid.ColumnDefinitions.Count);
            Assert.Equal(new GridLength(120, GridUnitType.Pixel), grid.ColumnDefinitions[0].Width);
            Assert.Equal(new GridLength(1, GridUnitType.Star), grid.ColumnDefinitions[1].Width);

            var pTexts = FindVisualChildren<TextBlock>(grid);
            Assert.Equal(3, pTexts.Count);
            Assert.Equal("Alpha", pTexts[0].Text);
            Assert.Equal(FontStyles.Italic, pTexts[0].FontStyle);
            Assert.Equal("12.5", pTexts[1].Text);
            Assert.Equal("Warning", pTexts[2].Text);

            // Language change updates culture-sensitive numeric binding live.
            primary.Language = XmlLanguage.GetLanguage("de-DE");
            Assert.Equal("12,5", pTexts[1].Text);

            // Secondary slot (DockPanel + OneTime bool binding).
            var s0 = secondary.ItemContainerGenerator.ContainerFromIndex(0);
            Assert.NotNull(s0);
            var dock = FindVisualChild<DockPanel>(s0!);
            Assert.NotNull(dock);
            var sTexts = FindVisualChildren<TextBlock>(dock!);
            Assert.Equal(2, sTexts.Count);
            Assert.Equal("Active:", sTexts[0].Text);
            Assert.Equal("True", sTexts[1].Text);

            // Mode=OneTime does not react to later property changes.
            vm.Items[0].IsActive = false;
            Assert.Equal("True", sTexts[1].Text);
        });
    }

    [Fact]
    public void Literal_line_icons_share_frozen_WPF_geometry_and_brushes_under_a_decimal_comma_culture()
    {
        const string data = "M 0.5,0 L 8,4 L 0.5,8 Z";
        var body = CardTemplateBody.Replace("<StackPanel>",
            $"""<StackPanel><Path Data="{data}" Margin="2" Fill="#FF1E1E1E" Stroke="White" />""", StringComparison.Ordinal);
        var fixture = NativeTestSchema.Prepare(body, dataType: "local:CardListVm", extraSource: ItemModelSource,
            implicitProperties: true, implicitExtensions: true, directBindings: true);
        fixture.AssertSuccess(3);
        Assert.Contains("__WXSG_Template_", fixture.Result.PreparedXaml, StringComparison.Ordinal);

        RunOnSta(() =>
        {
            Thread.CurrentThread.CurrentCulture = System.Globalization.CultureInfo.GetCultureInfo("nb-NO");
            var (_, view) = LoadLiveView(fixture);
            var template = ((ItemsControl)view.FindName("List")).ItemTemplate;
            var first = template.LoadContent();
            var icon = FindVisualChild<System.Windows.Shapes.Path>(first)!;
            var other = FindVisualChild<System.Windows.Shapes.Path>(template.LoadContent())!;
            var stock = (System.Windows.Shapes.Path)XamlReader.Parse($"""<Path xmlns="{NativeTestSchema.Presentation}" Data="{data}" />""");
            Assert.NotSame(icon, other);
            Assert.Same(icon.Data, other.Data);
            Assert.True(icon.Data.IsFrozen);
            Assert.Equal(stock.Data.Bounds, icon.Data.Bounds);
            Assert.Equal(new Rect(0.5, 0, 7.5, 8), icon.Data.Bounds);
            Assert.Equal(new Thickness(2), icon.Margin);
            Assert.Same(FindVisualChild<Border>(first)!.Background, icon.Fill);
            Assert.Same(FindVisualChild<TextBlock>(first)!.Foreground, icon.Stroke);
        });
    }

    [Theory]
    [InlineData("""<Path Data="{DynamicResource Icon}" />""")]
    [InlineData("""<Path Data="M 0,0 C 0,1 1,0 1,1" />""")]
    [InlineData("""<Path Data="M 0,0 L x" />""")]
    public void Nonliteral_complex_and_invalid_geometry_remain_in_WPF_XAML(string icon)
    {
        var body = CardTemplateBody.Replace("<StackPanel>", "<StackPanel>" + icon, StringComparison.Ordinal);
        var fixture = NativeTestSchema.Prepare(body, dataType: "local:CardListVm", extraSource: ItemModelSource,
            implicitProperties: true, implicitExtensions: true, directBindings: true);
        fixture.AssertSuccess(3);
        Assert.DoesNotContain("__WXSG_Template_", fixture.Result.PreparedXaml, StringComparison.Ordinal);
        Assert.True(HasElement(fixture.Result.PreparedXaml, "Path"));
    }

    [Fact]
    public void Template_with_WPF_triggers_keeps_the_original_trigger_and_visual_tree()
    {
        var body = CardTemplateBody.Replace("</DataTemplate>", """
                <DataTemplate.Triggers>
                    <DataTrigger Binding="{Binding IsActive}" Value="True">
                        <Setter Property="Opacity" Value="0.5"/>
                    </DataTrigger>
                </DataTemplate.Triggers>
            </DataTemplate>
            """, StringComparison.Ordinal);
        var fixture = NativeTestSchema.Prepare(body, dataType: "local:CardListVm", extraSource: ItemModelSource,
            implicitProperties: true, implicitExtensions: true, directBindings: true);
        fixture.AssertSuccess(3);
        Assert.DoesNotContain("__WXSG_Template_", fixture.Result.PreparedXaml, StringComparison.Ordinal);
        Assert.True(HasElement(fixture.Result.PreparedXaml, "Border"));
        Assert.True(HasElement(fixture.Result.PreparedXaml, "DataTrigger"));
    }

    [Fact]
    public void Compiled_template_clears_a_failed_getter_when_recycling_and_recovers_on_the_next_change()
    {
        var source = ItemModelSource.Replace("get => Volatile.Read(ref title);",
            "get => title == \"fail\" ? throw new InvalidOperationException() : title;", StringComparison.Ordinal);
        var fixture = NativeTestSchema.Prepare(CardTemplateBody, dataType: "local:CardListVm", extraSource: source,
            implicitProperties: true, implicitExtensions: true, directBindings: true);
        fixture.AssertSuccess(3);
        Assert.Contains("__WXSG_Template_", fixture.Result.PreparedXaml, StringComparison.Ordinal);

        RunOnSta(() =>
        {
            var (assembly, view) = LoadLiveView(fixture);
            dynamic vm = Activator.CreateInstance(assembly.GetType("NativePrepareFixture.CardListVm", true)!)!;
            var card = (FrameworkElement)((ItemsControl)view.FindName("List")).ItemTemplate.LoadContent();
            card.DataContext = vm.Items[0];
            var labels = FindVisualChildren<TextBlock>(card);
            Assert.Equal("Alpha", labels[0].Text);
            vm.Items[1].Title = "fail";
            card.DataContext = vm.Items[1];
            Assert.Equal(string.Empty, labels[0].Text);
            Assert.Equal("7", labels[1].Text);
            vm.Items[1].Title = "Retry";
            Assert.Equal("Retry", labels[0].Text);
            card.DataContext = null;
            Assert.Equal(0, (int)vm.Items[1].SubscriberCount);
        });
    }

    private static string CountingItemModel => ItemModelSource.Replace("public string Title",
        "public int TitleReads { get; private set; }\n    public Action? ReadingTitle { get; set; }\n    public string Title", StringComparison.Ordinal)
        .Replace("get => Volatile.Read(ref title);",
            "get { TitleReads++; ReadingTitle?.Invoke(); return title; }", StringComparison.Ordinal);

    [Fact]
    public void Compiled_numbers_follow_late_implicit_styles_removals_and_direct_language_changes()
    {
        var body = CardTemplateBody.Replace("{Bind Count}", "{Bind Amount}", StringComparison.Ordinal);
        var fixture = NativeTestSchema.Prepare(body, dataType: "local:CardListVm", extraSource: ItemModelSource,
            implicitProperties: true, implicitExtensions: true, directBindings: true);
        fixture.AssertSuccess(3);
        Assert.Contains("__WXSG_Template_", fixture.Result.PreparedXaml, StringComparison.Ordinal);
        RunOnSta(() =>
        {
            var (assembly, view) = LoadLiveView(fixture);
            dynamic vm = Activator.CreateInstance(assembly.GetType("NativePrepareFixture.CardListVm", true)!)!;
            var card = (FrameworkElement)((ItemsControl)view.FindName("List")).ItemTemplate.LoadContent();
            card.DataContext = vm.Items[0];
            var labels = FindVisualChildren<TextBlock>(card);
            var amount = labels[1];
            Assert.Equal("12.5", amount.Text);
            Assert.False(BindingOperations.IsDataBound(amount, TextBlock.TextProperty));
            var style = new Style(typeof(TextBlock));
            style.Setters.Add(new Setter(FrameworkElement.LanguageProperty, XmlLanguage.GetLanguage("de-DE")));
            style.Setters.Add(new Setter(TextBlock.FontSizeProperty, 22d));
            card.Resources.Add(typeof(TextBlock), style);
            Assert.All(labels, label =>
            {
                Assert.Same(style, label.Style);
                Assert.Equal(22d, label.FontSize);
            });
            Assert.Equal("12,5", amount.Text);
            vm.Items[0].Amount = 33.5m;
            Assert.Equal("33,5", amount.Text);
            card.Language = XmlLanguage.GetLanguage("en-GB");
            Assert.Equal("33,5", amount.Text);
            card.Resources.Remove(typeof(TextBlock));
            Assert.Equal("33.5", amount.Text);
            Assert.Equal(labels[0].FontSize, amount.FontSize);
            amount.Language = XmlLanguage.GetLanguage("nb-NO");
            Assert.Equal("33,5", amount.Text);
            amount.ClearValue(FrameworkElement.LanguageProperty);
            Assert.Equal("33.5", amount.Text);
            Assert.Equal(1, (int)vm.Items[0].SubscriberCount);
            card.DataContext = null;
            Assert.Equal(0, (int)vm.Items[0].SubscriberCount);
        });
    }

    [Fact]
    public void OneTime_and_live_targets_survive_reload_and_rebind_when_the_context_changes_while_unloaded()
    {
        var body = CardTemplateBody.Replace("{Bind Title}", "{Bind Title, Mode=OneTime}", StringComparison.Ordinal);
        var fixture = NativeTestSchema.Prepare(body, dataType: "local:CardListVm", extraSource: CountingItemModel,
            implicitProperties: true, implicitExtensions: true, directBindings: true);
        fixture.AssertSuccess(3);
        Assert.Contains("__WXSG_Template_", fixture.Result.PreparedXaml, StringComparison.Ordinal);

        RunOnSta(() =>
        {
            var (assembly, view) = LoadLiveView(fixture);
            dynamic vm = Activator.CreateInstance(assembly.GetType("NativePrepareFixture.CardListVm", true)!)!;
            var card = (FrameworkElement)((ItemsControl)view.FindName("List")).ItemTemplate.LoadContent();
            using var host = new HwndSource(new HwndSourceParameters("MixedTemplate") { WindowStyle = 0, Width = 200, Height = 80 });
            void Pump() => Dispatcher.CurrentDispatcher.Invoke(() => { }, DispatcherPriority.ApplicationIdle);
            card.DataContext = vm.Items[0];
            host.RootVisual = card;
            Pump();
            var labels = FindVisualChildren<TextBlock>(card);
            Assert.Equal("Alpha", labels[0].Text);
            host.RootVisual = null;
            Pump();
            Assert.Equal(0, (int)vm.Items[0].SubscriberCount);
            vm.Items[0].Title = "Changed";
            vm.Items[0].Count = 99;
            host.RootVisual = card;
            Pump();
            Assert.Equal("Alpha", labels[0].Text);
            Assert.Equal("99", labels[1].Text);
            Assert.Equal(1, (int)vm.Items[0].TitleReads);
            Assert.Equal(1, (int)vm.Items[0].SubscriberCount);
            host.RootVisual = null;
            Pump();
            card.DataContext = vm.Items[1];
            host.RootVisual = card;
            Pump();
            Assert.Equal("Beta", labels[0].Text);
            Assert.Equal("7", labels[1].Text);
            Assert.Equal(1, (int)vm.Items[1].TitleReads);
        });
    }

    [Fact]
    public void Replacing_the_row_inside_a_getter_reads_the_new_OneTime_value_only_once()
    {
        var body = CardTemplateBody.Replace("{Bind Title}", "{Bind Title, Mode=OneTime}", StringComparison.Ordinal);
        var fixture = NativeTestSchema.Prepare(body, dataType: "local:CardListVm", extraSource: CountingItemModel,
            implicitProperties: true, implicitExtensions: true, directBindings: true);
        fixture.AssertSuccess(3);
        RunOnSta(() =>
        {
            var (assembly, view) = LoadLiveView(fixture);
            dynamic vm = Activator.CreateInstance(assembly.GetType("NativePrepareFixture.CardListVm", true)!)!;
            var card = (FrameworkElement)((ItemsControl)view.FindName("List")).ItemTemplate.LoadContent();
            vm.Items[0].ReadingTitle = (Action)(() => card.DataContext = vm.Items[1]);
            card.DataContext = vm.Items[0];
            var labels = FindVisualChildren<TextBlock>(card);
            Assert.Equal("Beta", labels[0].Text);
            Assert.Equal("7", labels[1].Text);
            Assert.Equal(1, (int)vm.Items[1].TitleReads);
            Assert.Equal(0, (int)vm.Items[0].SubscriberCount);
            Assert.Equal(1, (int)vm.Items[1].SubscriberCount);
        });
    }

    [Fact]
    public void Template_only_batch_coalesces_repeated_changes_and_ignores_the_old_row_after_recycling()
    {
        var body = CardTemplateBody.Replace(" ItemsSource=\"{Bind Items}\"", string.Empty, StringComparison.Ordinal);
        var fixture = NativeTestSchema.Prepare(body, dataType: "local:CardListVm", extraSource: CountingItemModel,
            implicitProperties: true, implicitExtensions: true, directBindings: true,
            defines: ["TYPEDXAML_WPF_SHARED_DISPATCHER_QUEUE"]);
        fixture.AssertSuccess(2);
        Assert.Contains("__WXSG_Template_", fixture.Result.PreparedXaml, StringComparison.Ordinal);

        RunOnSta(() =>
        {
            var (assembly, view) = LoadLiveView(fixture);
            dynamic vm = Activator.CreateInstance(assembly.GetType("NativePrepareFixture.CardListVm", true)!)!;
            var card = (FrameworkElement)((ItemsControl)view.FindName("List")).ItemTemplate.LoadContent();
            var queue = assembly.GetTypes().Single(t => t.Name.StartsWith("__TxObservation_", StringComparison.Ordinal));
            var begin = queue.GetMethod("BeginBatch", BindingFlags.NonPublic | BindingFlags.Static)!;
            IDisposable BeginBatch() => (IDisposable)begin.Invoke(null, [Dispatcher.CurrentDispatcher])!;

            card.DataContext = vm.Items[0];
            var labels = FindVisualChildren<TextBlock>(card);
            Assert.Equal("Alpha", labels[0].Text);
            int reads = vm.Items[0].TitleReads;
            using (BeginBatch())
            {
                for (var i = 0; i < 500; i++) vm.Items[0].Title = "Value " + i;
                vm.Items[0].Count = 999;
                Assert.Equal("Alpha", labels[0].Text);
                Assert.Equal("42", labels[1].Text);
                Assert.Equal(reads, (int)vm.Items[0].TitleReads);
            }
            Assert.Equal(reads + 1, (int)vm.Items[0].TitleReads);
            Assert.Equal("Value 499", labels[0].Text);
            Assert.Equal("999", labels[1].Text);

            using (BeginBatch())
            {
                vm.Items[0].Title = "Old";
                card.DataContext = vm.Items[1];
                Assert.Equal("Beta", labels[0].Text);
                vm.Items[1].Count = 12;
                Assert.Equal("7", labels[1].Text);
            }
            Assert.Equal(1, (int)vm.Items[1].TitleReads);
            Assert.Equal("Beta", labels[0].Text);
            Assert.Equal("12", labels[1].Text);
            card.DataContext = null;
            Assert.Equal(0, (int)vm.Items[0].SubscriberCount);
            Assert.Equal(0, (int)vm.Items[1].SubscriberCount);
        });
    }

    [Fact]
    public void Large_templates_never_alias_a_OneTime_binding_with_a_live_notification()
    {
        var live = string.Concat(Enumerable.Repeat("""<TextBlock Text="{Bind Count}" />""", 31));
        var body = $$"""
            <ItemsControl x:Name="List">
                <ItemsControl.ItemTemplate>
                    <DataTemplate DataType="{x:Type local:CardRow}">
                        <StackPanel>
                            {{live}}
                            <TextBlock Text="{Bind Title, Mode=OneTime}" />
                        </StackPanel>
                    </DataTemplate>
                </ItemsControl.ItemTemplate>
            </ItemsControl>
            """;
        var fixture = NativeTestSchema.Prepare(body, dataType: "local:CardListVm", extraSource: ItemModelSource,
            implicitProperties: true, implicitExtensions: true, directBindings: true);
        fixture.AssertSuccess(32);
        Assert.DoesNotContain("__WXSG_Template_", fixture.Result.PreparedXaml, StringComparison.Ordinal);
    }

    [Fact]
    public void Ineligible_and_disabled_templates_fall_back_cleanly_to_stock_WPF()
    {
        // 1. DirectBindings = false -> stock WPF
        var disabled = NativeTestSchema.Prepare(CardTemplateBody, dataType: "local:CardListVm", extraSource: ItemModelSource,
            implicitProperties: true, implicitExtensions: true, directBindings: false);
        disabled.AssertSuccess(3);
        Assert.DoesNotContain("__WXSG_Template_", disabled.Result.PreparedXaml, StringComparison.Ordinal);
        Assert.True(HasElement(disabled.Result.PreparedXaml, "Border"));
        Assert.True(HasElement(disabled.Result.PreparedXaml, "TextBlock"));

        // 2. IsDesignerPreview (CompactPreviewLine on <Grid Rows="*"> at line 2) -> stock WPF
        var previewSource = NativeTestSchema.Prepare("<Grid Rows=\"*\">\n" + CardTemplateBody + "\n</Grid>",
            dataType: "local:CardListVm", extraSource: ItemModelSource,
            implicitProperties: true, implicitExtensions: true, directBindings: false);
        var previewCompiler = new WpfNativeBindingCompiler(useBatchedValidation: true, implicitProperties: true, implicitExtensions: true)
        {
            DirectBindings = true,
            CompactPreviewLine = 2
        };
        var previewResult = previewCompiler.Prepare(previewSource.Input, previewSource.Compilation, previewSource.Options, TestContext.Current.CancellationToken);
        Assert.True(previewResult.Success, string.Join(Environment.NewLine, previewResult.Diagnostics));
        Assert.Equal(0, previewResult.BindingCount);
        Assert.Empty(previewResult.GeneratedSource);
        Assert.DoesNotContain("__WXSG_Template_", previewResult.PreparedXaml, StringComparison.Ordinal);
        Assert.True(HasElement(previewResult.PreparedXaml, "Border"));

        // 3. x:Name inside DataTemplate -> falls back so external FindName cannot break
        var namedBody = CardTemplateBody.Replace("<TextBlock Text=\"{Bind Title}\"", "<TextBlock x:Name=\"TitleBlock\" Text=\"{Bind Title}\"");
        var named = NativeTestSchema.Prepare(namedBody, dataType: "local:CardListVm", extraSource: ItemModelSource,
            implicitProperties: true, implicitExtensions: true, directBindings: true);
        named.AssertSuccess(3);
        Assert.DoesNotContain("__WXSG_Template_", named.Result.PreparedXaml, StringComparison.Ordinal);
        Assert.True(HasElement(named.Result.PreparedXaml, "Border"));

        // 4. {DynamicResource} inside DataTemplate -> falls back cleanly
        var dynamicBody = CardTemplateBody.Replace("Background=\"#FF1E1E1E\"", "Background=\"{DynamicResource CardBg}\"");
        var dynamicRes = NativeTestSchema.Prepare(dynamicBody, dataType: "local:CardListVm", extraSource: ItemModelSource,
            implicitProperties: true, implicitExtensions: true, directBindings: true);
        dynamicRes.AssertSuccess(3);
        Assert.DoesNotContain("__WXSG_Template_", dynamicRes.Result.PreparedXaml, StringComparison.Ordinal);
        Assert.True(HasElement(dynamicRes.Result.PreparedXaml, "Border"));

        // 5. Missing property typo inside otherwise-eligible template still produces TX0215 error
        var typoBody = CardTemplateBody.Replace("{Bind Title}", "{Bind DoesNotExist}");
        var typo = NativeTestSchema.Prepare(typoBody, dataType: "local:CardListVm", extraSource: ItemModelSource,
            implicitProperties: true, implicitExtensions: true, directBindings: true);
        typo.AssertFailure("TX0215");
    }

    [Fact]
    public void Emitted_compiled_template_compiles_cleanly_under_csharp9_and_csharp73()
    {
        var fixture = NativeTestSchema.Prepare(CardTemplateBody, dataType: "local:CardListVm", extraSource: ItemModelSource,
            implicitProperties: true, implicitExtensions: true, directBindings: true);
        fixture.AssertSuccess(3);
        Assert.Contains("__WXSG_Template_", fixture.Result.GeneratedSource, StringComparison.Ordinal);

        // Compile full generated output under C# 9.
        var parse9 = new CSharpParseOptions(LanguageVersion.CSharp9);
        var tree9 = CSharpSyntaxTree.ParseText(fixture.Result.GeneratedSource, parse9);
        NativeFixture.AssertCompiles(CSharpCompilation.Create(
            "CompiledTemplate9_" + Guid.NewGuid().ToString("N"),
            [tree9],
            fixture.Compilation.References.Append(fixture.Compilation.ToMetadataReference()),
            new CSharpCompilationOptions(OutputKind.DynamicallyLinkedLibrary)));

        // Compile the emitted __WXSG_Template_* namespace block independently under C# 7.3 (net48) with zero warnings.
        var templateDecl = tree9.GetRoot().DescendantNodes()
            .OfType<ClassDeclarationSyntax>()
            .Single(c => c.Identifier.ValueText.StartsWith("__WXSG_Template_", StringComparison.Ordinal));
        var templateNamespace = templateDecl.Ancestors().OfType<NamespaceDeclarationSyntax>().First();
        var templateClass = templateNamespace.ToString() + "\n";
        var parse73 = new CSharpParseOptions(LanguageVersion.CSharp7_3);
        var comp73 = CSharpCompilation.Create(
            "CompiledTemplate73_" + Guid.NewGuid().ToString("N"),
            [CSharpSyntaxTree.ParseText(templateClass, parse73)],
            fixture.Compilation.References.Append(fixture.Compilation.ToMetadataReference()),
            new CSharpCompilationOptions(OutputKind.DynamicallyLinkedLibrary, generalDiagnosticOption: ReportDiagnostic.Error));
        NativeFixture.AssertCompiles(comp73);
    }

    [Fact]
    public void Compiled_DataTemplate_applies_implicit_WPF_styles_to_ordinary_and_numeric_text()
    {
        const string body = """
            <ItemsControl x:Name="List" ItemsSource="{Bind Items}">
                <ItemsControl.Resources>
                    <Style TargetType="TextBlock">
                        <Setter Property="Foreground" Value="Crimson" />
                    </Style>
                    <Style TargetType="Border">
                        <Setter Property="BorderThickness" Value="2" />
                    </Style>
                </ItemsControl.Resources>
                <ItemsControl.ItemTemplate>
                    <DataTemplate DataType="{x:Type local:CardRow}">
                        <Border Background="#FF1E1E1E" CornerRadius="4" Padding="8,4">
                            <StackPanel>
                                <TextBlock Text="{Bind Title}" />
                                <TextBlock Text="{Bind Count}" />
                            </StackPanel>
                        </Border>
                    </DataTemplate>
                </ItemsControl.ItemTemplate>
            </ItemsControl>
            """;

        // A real application may already have a WpfControls type in the view namespace.
        var fixture = NativeTestSchema.Prepare(body, dataType: "local:CardListVm", extraSource: ItemModelSource + "\npublic sealed class WpfControls {}",
            implicitProperties: true, implicitExtensions: true, directBindings: true);
        fixture.AssertSuccess(3);

        Assert.Contains("__WXSG_Template_", fixture.Result.PreparedXaml, StringComparison.Ordinal);
        Assert.DoesNotContain("new global::System.Windows.Controls", fixture.Result.GeneratedSource, StringComparison.Ordinal);

        RunOnSta(() =>
        {
            var (asm, view) = LoadLiveView(fixture);
            dynamic vm = Activator.CreateInstance(asm.GetType("NativePrepareFixture.CardListVm", true)!)!;
            view.DataContext = vm;

            using var host = new HwndSource(new HwndSourceParameters("ImplicitStyleHost")
            {
                WindowStyle = 0,
                Width = 400,
                Height = 260
            });
            host.RootVisual = view;
            Dispatcher.CurrentDispatcher.Invoke(() => { }, DispatcherPriority.ApplicationIdle);

            var list = (ItemsControl)view.FindName("List");
            var row0 = list.ItemContainerGenerator.ContainerFromIndex(0);
            Assert.NotNull(row0);

            var border = FindVisualChild<Border>(row0!);
            Assert.NotNull(border);
            Assert.Equal(typeof(Border), border!.GetType());
            Assert.Equal(new Thickness(2), border.BorderThickness);

            var stack = FindVisualChild<StackPanel>(border);
            Assert.NotNull(stack);
            Assert.Equal(typeof(StackPanel), stack!.GetType());

            var texts = FindVisualChildren<TextBlock>(border);
            Assert.Equal(2, texts.Count);
            Assert.IsType<TextBlock>(texts[0]);
            Assert.Same(texts[0].Style, texts[1].Style);
            Assert.All(texts, tb =>
            {
                var fg = Assert.IsType<SolidColorBrush>(tb.Foreground);
                Assert.Equal(Colors.Crimson, fg.Color);
            });
            Assert.Equal("Alpha", texts[0].Text);
            Assert.Equal("42", texts[1].Text);
        });
    }

    [Fact]
    public void Compiled_DataTemplate_clears_stale_text_after_Unloaded_and_DataContext_null()
    {
        var fixture = NativeTestSchema.Prepare(CardTemplateBody, dataType: "local:CardListVm", extraSource: ItemModelSource,
            implicitProperties: true, implicitExtensions: true, directBindings: true);
        fixture.AssertSuccess(3);

        RunOnSta(() =>
        {
            var (asm, view) = LoadLiveView(fixture);
            dynamic vm = Activator.CreateInstance(asm.GetType("NativePrepareFixture.CardListVm", true)!)!;
            var list = (ItemsControl)view.FindName("List");

            var presenter = new ContentPresenter { Content = vm.Items[0], ContentTemplate = list.ItemTemplate };
            using var host = new HwndSource(new HwndSourceParameters("UnloadNullHost")
            {
                WindowStyle = 0,
                Width = 400,
                Height = 200
            });
            host.RootVisual = presenter;
            void Pump() => Dispatcher.CurrentDispatcher.Invoke(() => { }, DispatcherPriority.ApplicationIdle);
            Pump();

            var texts = FindVisualChildren<TextBlock>(presenter);
            Assert.Equal(2, texts.Count);
            Assert.Equal("Alpha", texts[0].Text);
            Assert.Equal("42", texts[1].Text);
            Assert.Equal(1, (int)vm.Items[0].SubscriberCount);

            // Unloaded -> DataContext = null -> Loaded must clear stale text.
            host.RootVisual = null;
            Pump();
            Assert.Equal(0, (int)vm.Items[0].SubscriberCount);

            presenter.DataContext = null;
            host.RootVisual = presenter;
            Pump();

            Assert.Equal(string.Empty, texts[0].Text);
            Assert.Equal(string.Empty, texts[1].Text);
            Assert.Equal(0, (int)vm.Items[0].SubscriberCount);

            // DisconnectedSource -> DataContext = null must also clear stale text.
            presenter.DataContext = vm.Items[0];
            Assert.Equal("Alpha", texts[0].Text);
            Assert.Equal("42", texts[1].Text);

            presenter.DataContext = BindingOperations.DisconnectedSource;
            Assert.Equal(0, (int)vm.Items[0].SubscriberCount);

            presenter.DataContext = null;
            Assert.Equal(string.Empty, texts[0].Text);
            Assert.Equal(string.Empty, texts[1].Text);
        });
    }

    [Fact]
    public void Multi_slot_switch_from_OneTime_slot_to_live_slot_attaches_listener_and_receives_updates()
    {
        const string body = """
            <StackPanel>
                <ItemsControl x:Name="LiveList" ItemsSource="{Bind Items}">
                    <ItemsControl.ItemTemplate>
                        <DataTemplate DataType="{x:Type local:CardRow}">
                            <Border Background="#222" Padding="4">
                                <StackPanel>
                                    <TextBlock Text="{Bind Title}" />
                                    <TextBlock Text="{Bind Count}" />
                                </StackPanel>
                            </Border>
                        </DataTemplate>
                    </ItemsControl.ItemTemplate>
                </ItemsControl>
                <ItemsControl x:Name="OneTimeList" ItemsSource="{Bind Items}">
                    <ItemsControl.ItemTemplate>
                        <DataTemplate DataType="{x:Type local:CardRow}">
                            <Border Background="AliceBlue" Padding="4">
                                <StackPanel>
                                    <TextBlock Text="Active:" />
                                    <TextBlock Text="{Bind IsActive, Mode=OneTime}" />
                                </StackPanel>
                            </Border>
                        </DataTemplate>
                    </ItemsControl.ItemTemplate>
                </ItemsControl>
            </StackPanel>
            """;

        var fixture = NativeTestSchema.Prepare(body, dataType: "local:CardListVm", extraSource: ItemModelSource,
            implicitProperties: true, implicitExtensions: true, directBindings: true);
        fixture.AssertSuccess(5);

        Assert.Contains("Slot=\"0\"", fixture.Result.PreparedXaml, StringComparison.Ordinal);
        Assert.Contains("Slot=\"1\"", fixture.Result.PreparedXaml, StringComparison.Ordinal);

        RunOnSta(() =>
        {
            var (asm, view) = LoadLiveView(fixture);
            dynamic vm = Activator.CreateInstance(asm.GetType("NativePrepareFixture.CardListVm", true)!)!;
            var oneTimeList = (ItemsControl)view.FindName("OneTimeList");

            var presenter = new ContentPresenter { Content = vm.Items[0], ContentTemplate = oneTimeList.ItemTemplate };
            using var host = new HwndSource(new HwndSourceParameters("SlotSwitchHost")
            {
                WindowStyle = 0,
                Width = 400,
                Height = 200
            });
            host.RootVisual = presenter;
            void Pump() => Dispatcher.CurrentDispatcher.Invoke(() => { }, DispatcherPriority.ApplicationIdle);
            Pump();

            // Initially on Slot 1 (OneTime): no PropertyChanged subscriber attached.
            var templateHost = FindVisualChild<Decorator>(presenter);
            Assert.NotNull(templateHost);
            var slotProp = templateHost!.GetType().GetProperty("Slot", BindingFlags.Public | BindingFlags.Instance);
            Assert.NotNull(slotProp);
            Assert.Equal(1, (int)slotProp!.GetValue(templateHost)!);
            Assert.Equal(0, (int)vm.Items[0].SubscriberCount);

            var oneTimeTexts = FindVisualChildren<TextBlock>(templateHost);
            Assert.Equal(2, oneTimeTexts.Count);
            Assert.Equal("True", oneTimeTexts[1].Text);

            // Switch Slot 1 (OneTime) -> Slot 0 (live): must rebuild visual tree, attach listener, and receive live updates.
            slotProp.SetValue(templateHost, 0);
            Assert.Equal(1, (int)vm.Items[0].SubscriberCount);

            var liveTexts = FindVisualChildren<TextBlock>(templateHost);
            Assert.Equal(2, liveTexts.Count);
            Assert.Equal("Alpha", liveTexts[0].Text);
            Assert.Equal("42", liveTexts[1].Text);

            vm.Items[0].Title = "Alpha-Live";
            vm.Items[0].Count = 99;
            Assert.Equal("Alpha-Live", liveTexts[0].Text);
            Assert.Equal("99", liveTexts[1].Text);

            // Switch back Slot 0 (live) -> Slot 1 (OneTime): must detach listener cleanly.
            slotProp.SetValue(templateHost, 1);
            Assert.Equal(0, (int)vm.Items[0].SubscriberCount);
        });
    }

    private static bool HasElement(string xaml, string localName) =>
        XElement.Parse(xaml).Descendants(XName.Get(localName, NativeTestSchema.Presentation)).Any();

    private static T? FindVisualChild<T>(DependencyObject parent) where T : DependencyObject
    {
        for (var i = 0; i < VisualTreeHelper.GetChildrenCount(parent); i++)
        {
            var child = VisualTreeHelper.GetChild(parent, i);
            if (child is T typed) return typed;
            var nested = FindVisualChild<T>(child);
            if (nested is not null) return nested;
        }
        return null;
    }

    private static List<T> FindVisualChildren<T>(DependencyObject parent) where T : DependencyObject
    {
        var results = new List<T>();
        Collect(parent, results);
        return results;

        static void Collect(DependencyObject current, List<T> list)
        {
            for (var i = 0; i < VisualTreeHelper.GetChildrenCount(current); i++)
            {
                var child = VisualTreeHelper.GetChild(current, i);
                if (child is T typed) list.Add(typed);
                Collect(child, list);
            }
        }
    }

    private static (Assembly Assembly, UserControl View) LoadLiveView(NativeFixture fixture)
    {
        var compilation = fixture.Compilation.AddSyntaxTrees(
            CSharpSyntaxTree.ParseText(fixture.Result.GeneratedSource, (CSharpParseOptions)fixture.Compilation.SyntaxTrees.First().Options,
                cancellationToken: TestContext.Current.CancellationToken));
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
