using System;
using System.IO;
using System.Linq;
using System.Reflection;
using System.Text.RegularExpressions;
using System.Threading;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Interop;
using System.Windows.Markup;
using System.Windows.Threading;
using System.Xml.Linq;
using Microsoft.CodeAnalysis;
using Microsoft.CodeAnalysis.CSharp;
using TypedXaml.Wpf.Core.Native;
using Xunit;

namespace TypedXaml.Wpf.Native.Tests;

public sealed class NativeMatchFlowTests
{
    private static readonly XNamespace Wpf = NativeTestSchema.Presentation;
    private static readonly XNamespace Tx = "urn:typed-xaml";

    private const string HierarchySource = """
        namespace NativePrepareFixture
        {
            public interface IPage : System.ComponentModel.INotifyPropertyChanged
            {
                string PageName { get; }
            }

            public interface ISpecial { }

            public abstract class PageBase : IPage
            {
                public abstract string PageName { get; }
                public event System.ComponentModel.PropertyChangedEventHandler? PropertyChanged;
                protected void OnPropertyChanged(string name) =>
                    PropertyChanged?.Invoke(this, new System.ComponentModel.PropertyChangedEventArgs(name));
            }

            public class OrdersVm : PageBase
            {
                private string orderTitle = "Order #100";
                private bool isUrgent;
                public override string PageName => "Orders";
                public string OrderTitle
                {
                    get => orderTitle;
                    set { if (orderTitle == value) return; orderTitle = value; OnPropertyChanged(nameof(OrderTitle)); }
                }
                public bool IsUrgent
                {
                    get => isUrgent;
                    set { if (isUrgent == value) return; isUrgent = value; OnPropertyChanged(nameof(IsUrgent)); }
                }
                public IPage? DetailPage { get; set; }
            }

            public sealed class SpecialOrdersVm : OrdersVm, ISpecial
            {
                private string priorityTag = "VIP";
                public override string PageName => "SpecialOrders";
                public string PriorityTag
                {
                    get => priorityTag;
                    set { if (priorityTag == value) return; priorityTag = value; OnPropertyChanged(nameof(PriorityTag)); }
                }
            }

            public sealed class SettingsVm : PageBase
            {
                private string themeName = "Dark";
                public override string PageName => "Settings";
                public string ThemeName
                {
                    get => themeName;
                    set { if (themeName == value) return; themeName = value; OnPropertyChanged(nameof(ThemeName)); }
                }
            }

            public sealed class UnknownPageVm : PageBase
            {
                public override string PageName => "Unknown";
            }

            public sealed class UnrelatedSealedVm
            {
                public string Info => "Unrelated";
            }

            public sealed class SealedPage : PageBase
            {
                public override string PageName => "Sealed";
            }

            public sealed class OrdersView : System.Windows.Controls.UserControl { }
            public sealed class SettingsView : System.Windows.Controls.UserControl { }

            public sealed class ShellVm : System.ComponentModel.INotifyPropertyChanged
            {
                private IPage? currentPage;
                private IPage? secondaryPage;
                private OrdersVm? ordersOnly;
                private SealedPage? sealedPage;
                private string emptyPrompt = "Select a page";

                public IPage? CurrentPage
                {
                    get => currentPage;
                    set { if (ReferenceEquals(currentPage, value)) return; currentPage = value; OnPropertyChanged(nameof(CurrentPage)); }
                }

                public IPage? SecondaryPage
                {
                    get => secondaryPage;
                    set { if (ReferenceEquals(secondaryPage, value)) return; secondaryPage = value; OnPropertyChanged(nameof(SecondaryPage)); }
                }

                public OrdersVm? OrdersOnly
                {
                    get => ordersOnly;
                    set { if (ReferenceEquals(ordersOnly, value)) return; ordersOnly = value; OnPropertyChanged(nameof(OrdersOnly)); }
                }

                public SealedPage? SealedPage
                {
                    get => sealedPage;
                    set { if (ReferenceEquals(sealedPage, value)) return; sealedPage = value; OnPropertyChanged(nameof(SealedPage)); }
                }

                public string EmptyPrompt
                {
                    get => emptyPrompt;
                    set { if (emptyPrompt == value) return; emptyPrompt = value; OnPropertyChanged(nameof(EmptyPrompt)); }
                }

                public event System.ComponentModel.PropertyChangedEventHandler? PropertyChanged;
                private void OnPropertyChanged(string name) =>
                    PropertyChanged?.Invoke(this, new System.ComponentModel.PropertyChangedEventArgs(name));
            }
        }
        """;

    [Fact]
    public void Live_polymorphic_match_switches_views_and_binds_narrowed_subtypes_and_default()
    {
        var fixture = NativeTestSchema.Prepare("""
            <wx:Match x:Name="PageHost" Value="{Bind CurrentPage}" Grid.Row="1">
                <wx:When Type="local:OrdersVm">
                    <TextBlock Text="{Bind OrderTitle}" />
                </wx:When>
                <wx:When Type="local:SettingsVm">
                    <TextBlock Text="{Bind ThemeName}" />
                </wx:When>
                <wx:Default>
                    <TextBlock Text="{Bind EmptyPrompt}" />
                </wx:Default>
            </wx:Match>
            """, dataType: "local:ShellVm", extraSource: HierarchySource, implicitExtensions: true);
        fixture.AssertSuccess(4);

        var prepared = XDocument.Parse(fixture.Result.PreparedXaml);
        Assert.DoesNotContain(prepared.Descendants(), e => e.Name.Namespace == Tx);
        Assert.DoesNotContain(prepared.Descendants().Attributes(), a => a.Name.Namespace == Tx);
        var hostElement = Assert.Single(prepared.Descendants(Wpf + "ContentControl"));
        Assert.Equal("1", (string?)hostElement.Attribute("Grid.Row"));
        Assert.Equal("False", (string?)hostElement.Attribute("Focusable"));

        RunOnSta(() =>
        {
            var (asm, view) = LoadLiveView(fixture);
            dynamic vm = Create(asm, "NativePrepareFixture.ShellVm");
            dynamic orders1 = Create(asm, "NativePrepareFixture.OrdersVm");
            orders1.OrderTitle = "Order #42";
            dynamic orders2 = Create(asm, "NativePrepareFixture.OrdersVm");
            orders2.OrderTitle = "Order #99";
            dynamic settings = Create(asm, "NativePrepareFixture.SettingsVm");
            settings.ThemeName = "Solarized";
            dynamic unknown = Create(asm, "NativePrepareFixture.UnknownPageVm");

            var host = (ContentControl)view.FindName("PageHost");

            // Initial null -> Default branch bound to outer ShellVm
            view.DataContext = vm;
            FlushDispatcher();
            var defaultText = Assert.IsType<TextBlock>(host.Content);
            Assert.Equal("Select a page", defaultText.Text);
            Assert.Same((object)vm, defaultText.DataContext);

            // Live update on outer VM while Default is active
            vm.EmptyPrompt = "Choose a section";
            FlushDispatcher();
            Assert.Equal("Choose a section", defaultText.Text);

            // Switch null -> OrdersVm
            vm.CurrentPage = orders1;
            FlushDispatcher();
            var ordersText = Assert.IsType<TextBlock>(host.Content);
            Assert.Same((object)orders1, ordersText.DataContext);
            Assert.Equal("Order #42", ordersText.Text);

            // Live INotifyPropertyChanged update inside active OrdersVm branch
            orders1.OrderTitle = "Order #42 (Shipped)";
            FlushDispatcher();
            Assert.Equal("Order #42 (Shipped)", ordersText.Text);

            // Switch OrdersVm #1 -> OrdersVm #2 (same branch reuses visual and updates DataContext)
            vm.CurrentPage = orders2;
            FlushDispatcher();
            Assert.Same(ordersText, host.Content);
            Assert.Same((object)orders2, ordersText.DataContext);
            Assert.Equal("Order #99", ordersText.Text);

            // Switch OrdersVm -> SettingsVm
            vm.CurrentPage = settings;
            FlushDispatcher();
            var settingsText = Assert.IsType<TextBlock>(host.Content);
            Assert.Same((object)settings, settingsText.DataContext);
            Assert.Equal("Solarized", settingsText.Text);
            settings.ThemeName = "HighContrast";
            FlushDispatcher();
            Assert.Equal("HighContrast", settingsText.Text);

            // Switch SettingsVm -> null -> Default
            vm.CurrentPage = null;
            FlushDispatcher();
            var backToDefault = Assert.IsType<TextBlock>(host.Content);
            Assert.Equal("Choose a section", backToDefault.Text);

            // Switch null -> unmatched IPage -> stays Default
            vm.CurrentPage = unknown;
            FlushDispatcher();
            Assert.IsType<TextBlock>(host.Content);
            Assert.Equal("Choose a section", ((TextBlock)host.Content).Text);

            // Switch back to OrdersVm
            vm.CurrentPage = orders1;
            FlushDispatcher();
            var backToOrders = Assert.IsType<TextBlock>(host.Content);
            Assert.Same((object)orders1, backToOrders.DataContext);
            Assert.Equal("Order #42 (Shipped)", backToOrders.Text);
        });
    }

    [Fact]
    public void Live_match_sets_matched_value_as_DataContext_on_custom_child_views()
    {
        var fixture = NativeTestSchema.Prepare("""
            <wx:Match x:Name="PageHost" Value="{Bind CurrentPage}">
                <wx:When Type="local:OrdersVm">
                    <local:OrdersView />
                </wx:When>
                <wx:When Type="local:SettingsVm">
                    <local:SettingsView />
                </wx:When>
            </wx:Match>
            """, dataType: "local:ShellVm", extraSource: HierarchySource, implicitExtensions: true);
        fixture.AssertSuccess(1);

        RunOnSta(() =>
        {
            var (asm, view) = LoadLiveView(fixture);
            dynamic vm = Create(asm, "NativePrepareFixture.ShellVm");
            dynamic orders = Create(asm, "NativePrepareFixture.OrdersVm");
            dynamic settings = Create(asm, "NativePrepareFixture.SettingsVm");
            var host = (ContentControl)view.FindName("PageHost");

            // No tx:Default -> null renders empty
            view.DataContext = vm;
            FlushDispatcher();
            Assert.Null(host.Content);

            vm.CurrentPage = orders;
            FlushDispatcher();
            Assert.NotNull(host.Content);
            Assert.Equal("OrdersView", host.Content.GetType().Name);
            Assert.Same((object)orders, ((FrameworkElement)host.Content).DataContext);

            vm.CurrentPage = settings;
            FlushDispatcher();
            Assert.NotNull(host.Content);
            Assert.Equal("SettingsView", host.Content.GetType().Name);
            Assert.Same((object)settings, ((FrameworkElement)host.Content).DataContext);

            vm.CurrentPage = null;
            FlushDispatcher();
            Assert.Null(host.Content);
        });
    }

    [Fact]
    public void Derived_before_base_ordering_compiles_and_matches_most_specific_branch_first()
    {
        var fixture = NativeTestSchema.Prepare("""
            <wx:Match x:Name="PageHost" Value="{Bind CurrentPage}">
                <wx:When Type="local:SpecialOrdersVm">
                    <TextBlock Text="{Bind PriorityTag}" />
                </wx:When>
                <wx:When Type="local:OrdersVm">
                    <TextBlock Text="{Bind OrderTitle}" />
                </wx:When>
                <wx:When Type="local:IPage">
                    <TextBlock Text="{Bind PageName}" />
                </wx:When>
            </wx:Match>
            """, dataType: "local:ShellVm", extraSource: HierarchySource, implicitExtensions: true);
        fixture.AssertSuccess(4);

        RunOnSta(() =>
        {
            var (asm, view) = LoadLiveView(fixture);
            dynamic vm = Create(asm, "NativePrepareFixture.ShellVm");
            dynamic special = Create(asm, "NativePrepareFixture.SpecialOrdersVm");
            special.PriorityTag = "GOLD";
            dynamic orders = Create(asm, "NativePrepareFixture.OrdersVm");
            orders.OrderTitle = "Standard Order";
            dynamic settings = Create(asm, "NativePrepareFixture.SettingsVm");
            var host = (ContentControl)view.FindName("PageHost");

            vm.CurrentPage = special;
            view.DataContext = vm;
            FlushDispatcher();
            Assert.Equal("GOLD", Assert.IsType<TextBlock>(host.Content).Text);

            vm.CurrentPage = orders;
            FlushDispatcher();
            Assert.Equal("Standard Order", Assert.IsType<TextBlock>(host.Content).Text);

            vm.CurrentPage = settings;
            FlushDispatcher();
            Assert.Equal("Settings", Assert.IsType<TextBlock>(host.Content).Text);
        });
    }

    [Fact]
    public void Multiple_and_nested_matches_work_with_inline_compact_when_and_direct_bindings()
    {
        var fixture = NativeTestSchema.Prepare("""
            <StackPanel>
                <wx:Match x:Name="PrimaryHost" Value="{Bind CurrentPage}">
                    <wx:When Type="local:OrdersVm">
                        <Border>
                            <wx:When Condition="IsUrgent" Background="Red" />
                            <wx:Match x:Name="InnerHost" Value="{Bind DetailPage}">
                                <wx:When Type="local:SettingsVm">
                                    <TextBlock Text="{Bind ThemeName}" />
                                </wx:When>
                                <wx:Default>
                                    <TextBlock Text="{Bind OrderTitle}" />
                                </wx:Default>
                            </wx:Match>
                        </Border>
                    </wx:When>
                </wx:Match>
                <wx:Match x:Name="SecondaryHost" Value="{Bind SecondaryPage}">
                    <wx:When Type="local:SettingsVm">
                        <TextBlock Text="{Bind ThemeName}" />
                    </wx:When>
                </wx:Match>
            </StackPanel>
            """, dataType: "local:ShellVm", extraSource: HierarchySource, implicitExtensions: true, directBindings: true);
        fixture.AssertSuccess(7);

        RunOnSta(() =>
        {
            var (asm, view) = LoadLiveView(fixture);
            dynamic vm = Create(asm, "NativePrepareFixture.ShellVm");
            dynamic orders = Create(asm, "NativePrepareFixture.OrdersVm");
            orders.OrderTitle = "Nested Order";
            dynamic detailSettings = Create(asm, "NativePrepareFixture.SettingsVm");
            detailSettings.ThemeName = "InnerTheme";
            dynamic secondarySettings = Create(asm, "NativePrepareFixture.SettingsVm");
            secondarySettings.ThemeName = "SideTheme";

            orders.DetailPage = detailSettings;
            vm.CurrentPage = orders;
            vm.SecondaryPage = secondarySettings;
            view.DataContext = vm;
            FlushDispatcher();

            var primaryHost = (ContentControl)view.FindName("PrimaryHost");
            var secondaryHost = (ContentControl)view.FindName("SecondaryHost");
            var border = Assert.IsType<Border>(primaryHost.Content);
            var innerHost = Assert.IsType<ContentControl>(border.Child);
            Assert.Equal("InnerTheme", Assert.IsType<TextBlock>(innerHost.Content).Text);
            Assert.Equal("SideTheme", Assert.IsType<TextBlock>(secondaryHost.Content).Text);
        });
    }

    [Theory]
    [InlineData("""
        <wx:Match Value="{wx:Bind CurrentPage}">
            <wx:When Type="local:OrdersVm"><TextBlock /></wx:When>
            <wx:When Type="local:OrdersVm"><Border /></wx:When>
        </wx:Match>
        """, "Duplicate")]
    [InlineData("""
        <wx:Match Value="{wx:Bind CurrentPage}">
            <wx:When Type="local:OrdersVm"><TextBlock /></wx:When>
            <wx:When Type="local:SpecialOrdersVm"><Border /></wx:When>
        </wx:Match>
        """, "Unreachable")]
    [InlineData("""
        <wx:Match Value="{wx:Bind CurrentPage}">
            <wx:When Type="local:IPage"><TextBlock /></wx:When>
            <wx:When Type="local:OrdersVm"><Border /></wx:When>
        </wx:Match>
        """, "Unreachable")]
    [InlineData("""
        <wx:Match Value="{wx:Bind CurrentPage}">
            <wx:When Type="local:UnrelatedSealedVm"><TextBlock /></wx:When>
        </wx:Match>
        """, "incompatible")]
    [InlineData("""
        <wx:Match Value="{wx:Bind CurrentPage, StringFormat='{}{0}'}">
            <wx:When Type="local:UnrelatedSealedVm"><TextBlock /></wx:When>
        </wx:Match>
        """, "incompatible")]
    [InlineData("""
        <wx:Match Value="{wx:Bind CurrentPage, Converter={x:Null}}">
            <wx:When Type="local:UnrelatedSealedVm"><TextBlock /></wx:When>
        </wx:Match>
        """, "incompatible")]
    [InlineData("""
        <wx:Match Value="{wx:Bind SealedPage}">
            <wx:When Type="local:OrdersVm"><TextBlock /></wx:When>
        </wx:Match>
        """, "incompatible")]
    [InlineData("""
        <wx:Match Value="{wx:Bind SealedPage}">
            <wx:When Type="local:ISpecial"><TextBlock /></wx:When>
        </wx:Match>
        """, "incompatible")]
    [InlineData("""
        <wx:Match Value="{wx:Bind OrdersOnly}">
            <wx:When Type="local:SettingsVm"><TextBlock /></wx:When>
        </wx:Match>
        """, "incompatible")]
    [InlineData("""
        <wx:Match Value="{wx:Bind CurrentPage}">
            <wx:When Type="local:DoesNotExist"><TextBlock /></wx:When>
        </wx:Match>
        """, "Cannot resolve")]
    [InlineData("""
        <wx:Match Value="{wx:Bind CurrentPage}">
            <wx:When Type="unknownNs:OrdersVm"><TextBlock /></wx:When>
        </wx:Match>
        """, "Cannot resolve")]
    [InlineData("""
        <wx:Match Value="{wx:Bind CurrentPage}" />
        """, "at least one")]
    [InlineData("""
        <wx:Match Value="{wx:Bind CurrentPage}">
            <wx:When><TextBlock /></wx:When>
        </wx:Match>
        """, "Type")]
    [InlineData("""
        <wx:Match Value="{wx:Bind CurrentPage}">
            <wx:When Type="local:OrdersVm"><TextBlock /><Border /></wx:When>
        </wx:Match>
        """, "visual child")]
    [InlineData("""
        <wx:Match Value="{wx:Bind CurrentPage}">
            <wx:When Type="local:OrdersVm"><TextBlock /></wx:When>
            <wx:Default><TextBlock /></wx:Default>
            <wx:Default><Border /></wx:Default>
        </wx:Match>
        """, "at most one")]
    [InlineData("""
        <wx:Match Value="{wx:Bind CurrentPage}" Content="Conflict">
            <wx:When Type="local:OrdersVm"><TextBlock /></wx:When>
        </wx:Match>
        """, "conflicting")]
    [InlineData("""
        <wx:Match Value="{Binding CurrentPage}">
            <wx:When Type="local:OrdersVm"><TextBlock /></wx:When>
        </wx:Match>
        """, "typed binding")]
    public void Invalid_match_declarations_fail_at_compile_time_with_TX0218(string body, string expectedFragment)
    {
        var fixture = NativeTestSchema.Prepare(body, dataType: "local:ShellVm", extraSource: HierarchySource);
        fixture.AssertFailure("TX0218");
        Assert.Contains(fixture.Result.Diagnostics, d => d.Id == "TX0218" &&
            d.Message.IndexOf(expectedFragment, StringComparison.OrdinalIgnoreCase) >= 0);
    }

    [Fact]
    public void Converter_can_change_match_type_but_not_branch_ordering()
    {
        var fixture = NativeTestSchema.Prepare("""
            <wx:Match Value="{wx:Bind CurrentPage, Converter={StaticResource PageConverter}}">
                <wx:When Type="local:UnrelatedSealedVm"><TextBlock Text="{wx:Bind Info, Mode=OneTime}" /></wx:When>
            </wx:Match>
            """, dataType: "local:ShellVm", extraSource: HierarchySource);
        fixture.AssertSuccess(2);

        var shadowed = NativeTestSchema.Prepare("""
            <wx:Match Value="{wx:Bind CurrentPage, Converter={StaticResource PageConverter}}">
                <wx:When Type="local:IPage"><TextBlock /></wx:When>
                <wx:When Type="local:OrdersVm"><TextBlock /></wx:When>
            </wx:Match>
            """, dataType: "local:ShellVm", extraSource: HierarchySource);
        shadowed.AssertFailure("TX0218");
        Assert.Contains(shadowed.Result.Diagnostics, d => d.Id == "TX0218" && d.Message.Contains("Unreachable"));
    }

    [Fact]
    public void Match_accepts_sealed_collections_implementing_exact_or_covariant_interfaces()
    {
        var fixture = NativeTestSchema.Prepare("""
            <wx:Match x:Name="Host" Value="{wx:Bind Pages, Mode=OneTime}">
                <wx:When Type="local:AllPages"><TextBlock Text="Any page" /></wx:When>
                <wx:When Type="local:OrderPages"><TextBlock Text="Orders" /></wx:When>
            </wx:Match>
            """, dataType: "local:LibraryVm", extraSource: HierarchySource + """
                namespace NativePrepareFixture
                {
                    public sealed class AllPages : System.Collections.Generic.List<IPage> { }
                    public sealed class OrderPages : System.Collections.Generic.List<OrdersVm> { }
                    public sealed class LibraryVm
                    {
                        public System.Collections.Generic.IEnumerable<IPage> Pages { get; } = new OrderPages();
                    }
                }
                """);
        fixture.AssertSuccess(1);
        RunOnSta(() =>
        {
            var (asm, view) = LoadLiveView(fixture);
            view.DataContext = Create(asm, "NativePrepareFixture.LibraryVm");
            FlushDispatcher();
            var host = (ContentControl)view.FindName("Host");
            Assert.Equal("Orders", Assert.IsType<TextBlock>(host.Content).Text);
        });
    }

    [Fact]
    public void Dynamic_match_value_compiles_without_TX0218_and_switches_at_runtime()
    {
        var fixture = NativeTestSchema.Prepare("""
            <tx:Match x:Name="Host" Value="{tx:Bind Item}">
                <tx:When Type="local:OrdersVm">
                    <TextBlock Text="{tx:Bind OrderTitle}" />
                </tx:When>
                <tx:When Type="local:SettingsVm">
                    <TextBlock Text="{tx:Bind ThemeName}" />
                </tx:When>
                <tx:Default>
                    <TextBlock Text="Empty" />
                </tx:Default>
            </tx:Match>
            """, dataType: "local:DynamicVm", declarations: """xmlns:tx="urn:typed-xaml" """,
            extraSource: HierarchySource + """
                namespace NativePrepareFixture
                {
                    public sealed class DynamicVm : System.ComponentModel.INotifyPropertyChanged
                    {
                        private dynamic? item;

                        public dynamic? Item
                        {
                            get => item;
                            set
                            {
                                if (object.ReferenceEquals((object?)item, (object?)value)) return;
                                item = value;
                                PropertyChanged?.Invoke(this, new System.ComponentModel.PropertyChangedEventArgs(nameof(Item)));
                            }
                        }

                        public event System.ComponentModel.PropertyChangedEventHandler? PropertyChanged;
                    }
                }
                """);
        Assert.DoesNotContain(fixture.Result.Diagnostics, d => d.Id == "TX0218");
        fixture.AssertSuccess(3);

        RunOnSta(() =>
        {
            var (asm, view) = LoadLiveView(fixture);
            dynamic vm = Create(asm, "NativePrepareFixture.DynamicVm");
            dynamic orders = Create(asm, "NativePrepareFixture.OrdersVm");
            orders.OrderTitle = "Dynamic Order";
            dynamic settings = Create(asm, "NativePrepareFixture.SettingsVm");
            settings.ThemeName = "Dynamic Theme";
            var host = (ContentControl)view.FindName("Host");

            view.DataContext = vm;
            FlushDispatcher();
            Assert.Equal("Empty", Assert.IsType<TextBlock>(host.Content).Text);

            vm.Item = orders;
            FlushDispatcher();
            var ordersText = Assert.IsType<TextBlock>(host.Content);
            Assert.Same((object)orders, ordersText.DataContext);
            Assert.Equal("Dynamic Order", ordersText.Text);

            vm.Item = settings;
            FlushDispatcher();
            var settingsText = Assert.IsType<TextBlock>(host.Content);
            Assert.Same((object)settings, settingsText.DataContext);
            Assert.Equal("Dynamic Theme", settingsText.Text);

            vm.Item = null;
            FlushDispatcher();
            Assert.Equal("Empty", Assert.IsType<TextBlock>(host.Content).Text);
        });
    }

    [Theory]
    [InlineData("sys:Void", "System.Void")]
    [InlineData("local:Open`1+Nested", "closed type")]
    [InlineData("local:LibraryVm+Hidden", "inaccessible")]
    public void Match_rejects_types_that_cannot_be_tested_by_the_generated_helper(string target, string reason)
    {
        var fixture = NativeTestSchema.Prepare($$"""
            <wx:Match Value="{wx:Bind Value, Mode=OneTime}">
                <wx:When Type="{{target}}"><TextBlock /></wx:When>
            </wx:Match>
            """, dataType: "local:LibraryVm", declarations: """xmlns:sys="clr-namespace:System;assembly=mscorlib" """,
            extraSource: """
                namespace NativePrepareFixture
                {
                    public class LibraryVm
                    {
                        private class Hidden { }
                        public object Value => new Hidden();
                    }
                    public class Open<T> { public struct Nested { } }
                }
                """);
        fixture.AssertFailure("TX0218");
        Assert.Contains(fixture.Result.Diagnostics, item => item.Id == "TX0218" && item.Message.Contains(reason));
    }

    [Theory]
    [InlineData("Number", "sys:Int64")]
    [InlineData("Converted", "local:Other")]
    [InlineData("Pages", "local:TextPages")]
    [InlineData("Pages", "local:ValuePages")]
    public void Match_cannot_change_the_boxed_value_or_apply_variance_to_structs(string property, string target)
    {
        var fixture = NativeTestSchema.Prepare($$"""
            <wx:Match Value="{wx:Bind {{property}}, Mode=OneTime}">
                <wx:When Type="{{target}}"><TextBlock /></wx:When>
            </wx:Match>
            """, dataType: "local:LibraryVm", declarations: """xmlns:sys="clr-namespace:System;assembly=mscorlib" """,
            extraSource: """
                namespace NativePrepareFixture
                {
                    public interface IPage { }
                    public struct ValuePage : IPage { }
                    public sealed class ValuePages : System.Collections.Generic.List<ValuePage> { }
                    public sealed class TextPages : System.Collections.Generic.List<string> { }
                    public sealed class Other { }
                    public sealed class LibraryVm
                    {
                        public int Number => 42;
                        public LibraryVm Converted => this;
                        public static implicit operator Other(LibraryVm _) => new Other();
                        public System.Collections.Generic.IEnumerable<IPage> Pages => System.Array.Empty<IPage>();
                    }
                }
                """);
        fixture.AssertFailure("TX0218");
        Assert.Contains(fixture.Result.Diagnostics, item => item.Id == "TX0218" && item.Message.Contains("incompatible"));
    }

    [Fact]
    public void Generic_match_uses_all_type_parameter_constraints()
    {
        var compilation = NativeTestSchema.Prepare("<TextBlock />", extraSource: HierarchySource + """
            namespace NativePrepareFixture
            {
                public class Selection<TAny, TPage, TSpecial, TStruct, TClass>
                    where TPage : PageBase
                    where TSpecial : TPage, ISpecial
                    where TStruct : struct
                    where TClass : class { }
            }
            """).Compilation;
        var parameters = compilation.GetTypeByMetadataName("NativePrepareFixture.Selection`5")!.TypeParameters;
        var orders = compilation.GetTypeByMetadataName("NativePrepareFixture.OrdersVm")!;
        var sealedPage = compilation.GetTypeByMetadataName("NativePrepareFixture.SealedPage")!;
        var unrelated = compilation.GetTypeByMetadataName("NativePrepareFixture.UnrelatedSealedVm")!;
        var number = compilation.GetSpecialType(SpecialType.System_Int32);
        Assert.True(WpfNativeControlFlow.CanEverMatch(compilation, parameters[0], unrelated));
        Assert.True(WpfNativeControlFlow.CanEverMatch(compilation, parameters[1], orders));
        Assert.False(WpfNativeControlFlow.CanEverMatch(compilation, parameters[1], unrelated));
        Assert.True(WpfNativeControlFlow.CanEverMatch(compilation, parameters[2], orders));
        Assert.False(WpfNativeControlFlow.CanEverMatch(compilation, parameters[2], sealedPage));
        Assert.True(WpfNativeControlFlow.CanEverMatch(compilation, parameters[3], number));
        Assert.True(WpfNativeControlFlow.CanEverMatch(compilation, parameters[3], compilation.GetSpecialType(SpecialType.System_ValueType)));
        Assert.True(WpfNativeControlFlow.CanEverMatch(compilation, parameters[3], compilation.GetSpecialType(SpecialType.System_Enum)));
        Assert.False(WpfNativeControlFlow.CanEverMatch(compilation, parameters[3], orders));
        Assert.False(WpfNativeControlFlow.CanEverMatch(compilation, parameters[4], number));
    }

    [Fact]
    public void Binding_to_wrong_subtype_member_inside_When_reports_TX0215()
    {
        var fixture = NativeTestSchema.Prepare("""
            <wx:Match Value="{Bind CurrentPage}">
                <wx:When Type="local:OrdersVm">
                    <TextBlock Text="{Bind ThemeName}" />
                </wx:When>
            </wx:Match>
            """, dataType: "local:ShellVm", extraSource: HierarchySource, implicitExtensions: true);
        fixture.AssertFailure("TX0215");
    }

    [Fact]
    public void Binding_to_missing_member_inside_Default_reports_TX0215()
    {
        var fixture = NativeTestSchema.Prepare("""
            <wx:Match Value="{Bind CurrentPage}">
                <wx:When Type="local:OrdersVm">
                    <TextBlock Text="{Bind OrderTitle}" />
                </wx:When>
                <wx:Default>
                    <TextBlock Text="{Bind OrderTitle}" />
                </wx:Default>
            </wx:Match>
            """, dataType: "local:ShellVm", extraSource: HierarchySource, implicitExtensions: true);
        fixture.AssertFailure("TX0215");
    }

    [Fact]
    public void Design_time_exposes_only_the_named_match_host()
    {
        var fixture = NativeTestSchema.Prepare("""
            <wx:Match x:Name="PageHost" Value="{wx:Bind CurrentPage}">
                <wx:When Type="local:OrdersVm"><TextBlock x:Name="OrdersTitle" /></wx:When>
                <wx:Default><Border x:Name="EmptyPage" /></wx:Default>
            </wx:Match>
            """, dataType: "local:ShellVm", extraSource: HierarchySource);
        fixture.AssertSuccess(1);
        var design = new WpfNativeDesignTimeCompiler().Prepare(fixture.Input, fixture.Compilation,
            fixture.Options, TestContext.Current.CancellationToken);
        Assert.True(design.Success, string.Join(Environment.NewLine, design.Diagnostics));
        Assert.Contains("global::System.Windows.Controls.ContentControl", design.GeneratedSource);
        Assert.Contains("PageHost", design.GeneratedSource);
        Assert.DoesNotContain("OrdersTitle", design.GeneratedSource);
        Assert.DoesNotContain("EmptyPage", design.GeneratedSource);
    }

    [Fact]
    public void Designer_preview_strips_match_runtime_wiring_and_renders_preview_branch_cleanly()
    {
        var fixture = NativeTestSchema.Prepare("""
            <wx:Match Value="{Bind CurrentPage}">
                <wx:When Type="local:OrdersVm">
                    <Grid wx:Grid.Rows="Auto">
                        <TextBlock Text="{Bind OrderTitle}" />
                    </Grid>
                </wx:When>
                <wx:When Type="local:SettingsVm">
                    <TextBlock Text="{Bind ThemeName}" />
                </wx:When>
                <wx:Default>
                    <TextBlock Text="{Bind EmptyPrompt}" />
                </wx:Default>
            </wx:Match>
            """, dataType: "local:ShellVm", extraSource: HierarchySource, implicitExtensions: true);

        var compiler = new WpfNativeBindingCompiler(useBatchedValidation: true, implicitProperties: false, implicitExtensions: true) { CompactPreviewLine = 4 };
        var preview = compiler.Prepare(fixture.Input, fixture.Compilation, fixture.Options, TestContext.Current.CancellationToken);
        Assert.True(preview.Success, string.Join(Environment.NewLine, preview.Diagnostics));
        Assert.Equal(0, preview.BindingCount);
        Assert.Empty(preview.GeneratedSource);

        var xml = XDocument.Parse(preview.PreparedXaml);
        Assert.DoesNotContain(xml.Descendants(), e => e.Name.Namespace == Tx);
        Assert.DoesNotContain(xml.Descendants().Attributes(), a => a.Name.LocalName.Contains("__WXSG_ControlFlow_", StringComparison.Ordinal));
        var host = Assert.Single(xml.Descendants(Wpf + "ContentControl"));
        Assert.Null(host.Attribute("Value"));
        Assert.Single(host.Descendants(Wpf + "Grid"));
    }

    [Fact]
    public void Match_emits_csharp73_and_csharp9_compatible_zero_reflection_code()
    {
        var fixture = NativeTestSchema.Prepare("""
            <wx:Match Value="{Bind CurrentPage}">
                <wx:When Type="local:SpecialOrdersVm">
                    <TextBlock Text="{Bind PriorityTag}" />
                </wx:When>
                <wx:When Type="local:OrdersVm">
                    <TextBlock Text="{Bind OrderTitle}" />
                </wx:When>
                <wx:When Type="local:SettingsVm">
                    <TextBlock Text="{Bind ThemeName}" />
                </wx:When>
                <wx:Default>
                    <TextBlock Text="{Bind EmptyPrompt}" />
                </wx:Default>
            </wx:Match>
            """, dataType: "local:ShellVm", extraSource: HierarchySource, implicitExtensions: true);
        fixture.AssertSuccess(5);

        Assert.DoesNotContain("System.Reflection", fixture.Result.GeneratedSource, StringComparison.Ordinal);
        Assert.DoesNotContain("Activator.CreateInstance", fixture.Result.GeneratedSource, StringComparison.Ordinal);
        Assert.Contains("value is global::NativePrepareFixture.SpecialOrdersVm", fixture.Result.GeneratedSource, StringComparison.Ordinal);
        Assert.Contains("else if (value is global::NativePrepareFixture.OrdersVm)", fixture.Result.GeneratedSource, StringComparison.Ordinal);
        Assert.Contains("else if (value is global::NativePrepareFixture.SettingsVm)", fixture.Result.GeneratedSource, StringComparison.Ordinal);

        var parse9 = new CSharpParseOptions(LanguageVersion.CSharp9);
        var comp9 = CSharpCompilation.Create(
            "MatchFlow9_" + Guid.NewGuid().ToString("N"),
            [CSharpSyntaxTree.ParseText(fixture.Result.GeneratedSource, parse9)],
            fixture.Compilation.References.Append(fixture.Compilation.ToMetadataReference()),
            new CSharpCompilationOptions(OutputKind.DynamicallyLinkedLibrary));
        NativeFixture.AssertCompiles(comp9);

        var tree9 = CSharpSyntaxTree.ParseText(fixture.Result.GeneratedSource, parse9);
        var flowDecl = tree9.GetRoot().DescendantNodes()
            .OfType<Microsoft.CodeAnalysis.CSharp.Syntax.ClassDeclarationSyntax>()
            .Single(c => c.Identifier.ValueText.StartsWith("__WXSG_ControlFlow_", StringComparison.Ordinal));
        var flowClass = "namespace NativePrepareFixture\n{\n" + flowDecl.ToFullString() + "\n}\n";
        var parse73 = new CSharpParseOptions(LanguageVersion.CSharp7_3);
        var comp73 = CSharpCompilation.Create(
            "MatchFlow73_" + Guid.NewGuid().ToString("N"),
            [CSharpSyntaxTree.ParseText(flowClass, parse73)],
            fixture.Compilation.References.Append(fixture.Compilation.ToMetadataReference()),
            new CSharpCompilationOptions(OutputKind.DynamicallyLinkedLibrary));
        Assert.DoesNotContain(comp73.GetDiagnostics(TestContext.Current.CancellationToken),
            d => d.Severity is DiagnosticSeverity.Error or DiagnosticSeverity.Warning);
        NativeFixture.AssertCompiles(comp73);
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void Live_match_does_not_show_another_records_draft_when_returning_to_an_editor(bool directBindings)
    {
        var fixture = PrepareMatchEditor(directBindings);
        RunOnSta(() =>
        {
            var (asm, view) = LoadLiveView(fixture);
            dynamic shell = Create(asm, "NativePrepareFixture.ShellVm");
            dynamic first = Create(asm, "NativePrepareFixture.OrdersVm");
            dynamic second = Create(asm, "NativePrepareFixture.OrdersVm");
            second.OrderTitle = "Order #2";
            shell.CurrentPage = first;
            view.DataContext = shell;
            using var source = Mount(view);
            var host = (ContentControl)view.FindName("PageHost");
            var original = Assert.IsType<StackPanel>(host.Content);
            Assert.IsType<TextBox>(original.Children[1]).Text = "draft for #1";
            shell.CurrentPage = Create(asm, "NativePrepareFixture.SettingsVm");
            FlushDispatcher();
            Assert.IsType<TextBlock>(host.Content);
            shell.CurrentPage = second;
            FlushDispatcher();
            var current = Assert.IsType<StackPanel>(host.Content);
            Assert.Equal("Order #2", Assert.IsType<TextBlock>(current.Children[0]).Text);
            Assert.Empty(Assert.IsType<TextBox>(current.Children[1]).Text);
            Assert.Null(original.DataContext);
        });
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void Live_match_keeps_the_current_draft_through_a_real_unload_and_reload(bool directBindings)
    {
        var fixture = PrepareMatchEditor(directBindings);
        RunOnSta(() =>
        {
            var (asm, view) = LoadLiveView(fixture);
            dynamic shell = Create(asm, "NativePrepareFixture.ShellVm");
            dynamic orders = Create(asm, "NativePrepareFixture.OrdersVm");
            shell.CurrentPage = orders;
            view.DataContext = shell;
            var root = new Border { Child = view };
            using var source = Mount(root);
            var host = (ContentControl)view.FindName("PageHost");
            var editor = Assert.IsType<TextBox>(Assert.IsType<StackPanel>(host.Content).Children[1]);
            editor.Text = "pending";
            var unloaded = false;
            var loaded = false;
            host.Unloaded += (_, _) => unloaded = true;
            host.Loaded += (_, _) => loaded = true;
            root.Child = null;
            FlushDispatcher();
            Assert.True(unloaded);
            root.Child = view;
            FlushDispatcher();
            Assert.True(loaded);
            var current = Assert.IsType<StackPanel>(host.Content);
            Assert.Same((object)orders, current.DataContext);
            Assert.Equal("pending", Assert.IsType<TextBox>(current.Children[1]).Text);
            Assert.Same(editor, current.Children[1]);
        });
    }

    private static NativeFixture PrepareMatchEditor(bool directBindings)
    {
        var fixture = NativeTestSchema.Prepare("""
            <wx:Match x:Name="PageHost" Value="{Bind CurrentPage}">
                <wx:When Type="local:OrdersVm">
                    <StackPanel>
                        <TextBlock Text="{Bind OrderTitle}" />
                        <TextBox />
                    </StackPanel>
                </wx:When>
                <wx:When Type="local:SettingsVm">
                    <TextBlock Text="{Bind ThemeName}" />
                </wx:When>
            </wx:Match>
            """, dataType: "local:ShellVm", extraSource: HierarchySource, implicitExtensions: true,
            directBindings: directBindings);
        fixture.AssertSuccess(3);
        return fixture;
    }

    private static HwndSource Mount(FrameworkElement root)
    {
        var source = new HwndSource(new HwndSourceParameters("Match lifecycle")
            { WindowStyle = 0, Width = 440, Height = 260 }) { RootVisual = root };
        FlushDispatcher();
        return source;
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void Live_match_reuses_display_branches_and_releases_inactive_views_on_unload(bool directBindings)
    {
        var fixture = NativeTestSchema.Prepare("""
            <wx:Match x:Name="PageHost" Value="{Bind CurrentPage}">
                <wx:When Type="local:OrdersVm">
                    <StackPanel><TextBlock Text="{Bind OrderTitle}" /></StackPanel>
                </wx:When>
                <wx:When Type="local:SettingsVm">
                    <Border Padding="2"><TextBlock Text="{wx:Bind ThemeName}" /></Border>
                </wx:When>
                <wx:Default><TextBlock Text="{Bind EmptyPrompt}" /></wx:Default>
            </wx:Match>
            """, dataType: "local:ShellVm", extraSource: HierarchySource, implicitExtensions: true,
            directBindings: directBindings);
        fixture.AssertSuccess(4);

        RunOnSta(() =>
        {
            var (asm, view) = LoadLiveView(fixture);
            dynamic vm = Create(asm, "NativePrepareFixture.ShellVm");
            dynamic orders = Create(asm, "NativePrepareFixture.OrdersVm");
            dynamic settings = Create(asm, "NativePrepareFixture.SettingsVm");
            var host = (ContentControl)view.FindName("PageHost");
            view.DataContext = vm;
            var root = new Border { Child = view };
            using var source = Mount(root);
            var prompt = Assert.IsType<TextBlock>(host.Content);
            Assert.Same((object)vm, prompt.DataContext);
            Assert.Equal("Select a page", prompt.Text);

            vm.CurrentPage = orders;
            FlushDispatcher();
            var ordersPanel = Assert.IsType<StackPanel>(host.Content);
            var title = Assert.IsType<TextBlock>(ordersPanel.Children[0]);
            Assert.Equal("Order #100", title.Text);
            Assert.Null(prompt.DataContext);

            vm.CurrentPage = settings;
            FlushDispatcher();
            var settingsBorder = Assert.IsType<Border>(host.Content);
            Assert.Equal("Dark", Assert.IsType<TextBlock>(settingsBorder.Child).Text);
            Assert.Null(ordersPanel.DataContext);
            orders.OrderTitle = "Updated while hidden";
            FlushDispatcher();
            Assert.NotEqual("Updated while hidden", title.Text);

            vm.CurrentPage = orders;
            FlushDispatcher();
            Assert.Same(ordersPanel, host.Content);
            Assert.Null(settingsBorder.DataContext);
            Assert.Equal("Updated while hidden", title.Text);

            vm.EmptyPrompt = "Select a different page";
            vm.CurrentPage = null;
            FlushDispatcher();
            Assert.Same(prompt, host.Content);
            Assert.Equal("Select a different page", prompt.Text);
            Assert.Same((object)vm, prompt.DataContext);

            vm.CurrentPage = settings;
            FlushDispatcher();
            Assert.Same(settingsBorder, host.Content);
            root.Child = null;
            FlushDispatcher();
            root.Child = view;
            FlushDispatcher();
            Assert.Same(settingsBorder, host.Content);
            vm.CurrentPage = orders;
            FlushDispatcher();
            Assert.NotSame(ordersPanel, host.Content);
            Assert.Null(ordersPanel.DataContext);

            var current = Assert.IsType<StackPanel>(host.Content);
            var property = MatchProperty(host);
            var savedBinding = System.Windows.Data.BindingOperations.GetBindingBase(host, property);
            host.SetValue(property, System.Windows.Data.BindingOperations.DisconnectedSource);
            FlushDispatcher();
            Assert.Null(host.Content);
            Assert.Null(current.DataContext);
            System.Windows.Data.BindingOperations.SetBinding(host, property, savedBinding!);
            FlushDispatcher();
            Assert.NotSame(current, host.Content);
            Assert.Same((object)orders, Assert.IsType<StackPanel>(host.Content).DataContext);
        });
    }

    [Theory]
    [InlineData("editor")]
    [InlineData("custom")]
    [InlineData("implicitStyle")]
    [InlineData("contentTemplate")]
    public void Live_match_does_not_recycle_stateful_or_styled_fallbacks(string scenario)
    {
        var extra = scenario switch
        {
            "editor" => "<TextBox />",
            "custom" => "<local:OrdersView />",
            _ => ""
        };
        var fixture = NativeTestSchema.Prepare($$"""
            <wx:Match x:Name="PageHost" Value="{Bind CurrentPage}">
                <wx:When Type="local:OrdersVm"><TextBlock Text="{Bind OrderTitle}" /></wx:When>
                <wx:Default>
                    <StackPanel>
                        <TextBlock Text="{Bind EmptyPrompt}" />
                        {{extra}}
                    </StackPanel>
                </wx:Default>
            </wx:Match>
            """, dataType: "local:ShellVm", extraSource: HierarchySource, implicitExtensions: true);
        fixture.AssertSuccess(3);

        RunOnSta(() =>
        {
            var (asm, view) = LoadLiveView(fixture);
            dynamic shell = Create(asm, "NativePrepareFixture.ShellVm");
            var host = (ContentControl)view.FindName("PageHost");
            if (scenario == "contentTemplate")
                host.ContentTemplate = new DataTemplate();
            if (scenario == "implicitStyle")
                view.Resources.Add(typeof(TextBlock), new Style(typeof(TextBlock)));
            view.DataContext = shell;
            using var source = Mount(view);
            var original = Assert.IsType<StackPanel>(host.Content);
            if (scenario == "implicitStyle")
                Assert.NotNull(Assert.IsType<TextBlock>(original.Children[0]).Style);
            if (scenario == "editor")
                Assert.IsType<TextBox>(original.Children[1]).Text = "temporary";
            shell.CurrentPage = Create(asm, "NativePrepareFixture.OrdersVm");
            FlushDispatcher();
            Assert.IsType<TextBlock>(host.Content);
            shell.CurrentPage = null;
            FlushDispatcher();
            var current = Assert.IsType<StackPanel>(host.Content);
            Assert.NotSame(original, current);
            if (scenario == "editor")
                Assert.Empty(Assert.IsType<TextBox>(current.Children[1]).Text);
        });
    }

    [Fact]
    public void Live_match_uses_the_current_template_after_an_application_replaces_a_branch_resource()
    {
        var fixture = NativeTestSchema.Prepare("""
            <wx:Match x:Name="PageHost" Value="{Bind CurrentPage}">
                <wx:When Type="local:OrdersVm"><TextBlock Text="{Bind OrderTitle}" /></wx:When>
            </wx:Match>
            """, dataType: "local:ShellVm", extraSource: HierarchySource, implicitExtensions: true);
        fixture.AssertSuccess(2);

        RunOnSta(() =>
        {
            var (asm, view) = LoadLiveView(fixture);
            dynamic shell = Create(asm, "NativePrepareFixture.ShellVm");
            dynamic orders = Create(asm, "NativePrepareFixture.OrdersVm");
            shell.CurrentPage = orders;
            view.DataContext = shell;
            FlushDispatcher();
            var host = (ContentControl)view.FindName("PageHost");
            Assert.IsType<TextBlock>(host.Content);
            shell.CurrentPage = null;
            FlushDispatcher();
            var key = host.Resources.Keys.Cast<object>().Single();
            host.Resources[key] = (DataTemplate)XamlReader.Parse("""
                <DataTemplate xmlns="http://schemas.microsoft.com/winfx/2006/xaml/presentation"><TextBox/></DataTemplate>
                """);
            shell.CurrentPage = orders;
            FlushDispatcher();
            Assert.IsType<TextBox>(host.Content).Text = "draft";
            shell.CurrentPage = null;
            FlushDispatcher();
            shell.CurrentPage = orders;
            FlushDispatcher();
            Assert.Empty(Assert.IsType<TextBox>(host.Content).Text);
        });
    }

    [Theory]
    [InlineData("logical")]
    [InlineData("visual")]
    [InlineData("editor")]
    public void Live_match_rechecks_hidden_display_panels_before_reuse(string mutation)
    {
        var fixture = NativeTestSchema.Prepare("""
            <wx:Match x:Name="PageHost" Value="{Bind CurrentPage}">
                <wx:When Type="local:OrdersVm">
                    <StackPanel><TextBlock Text="{Bind OrderTitle}" /></StackPanel>
                </wx:When>
            </wx:Match>
            """, dataType: "local:ShellVm", extraSource: HierarchySource, implicitExtensions: true);
        fixture.AssertSuccess(2);
        RunOnSta(() =>
        {
            var (asm, view) = LoadLiveView(fixture);
            dynamic shell = Create(asm, "NativePrepareFixture.ShellVm");
            shell.CurrentPage = Create(asm, "NativePrepareFixture.OrdersVm");
            view.DataContext = shell;
            using var source = Mount(view);
            var host = (ContentControl)view.FindName("PageHost");
            var old = Assert.IsType<StackPanel>(host.Content);
            shell.CurrentPage = null;
            FlushDispatcher();
            Assert.Null(host.Content);

            var preview = new Border();
            var visual = new System.Windows.Media.ContainerVisual();
            if (mutation == "logical")
                preview.Child = old;
            else if (mutation == "visual")
                visual.Children.Add(old);
            else
                old.Children.Add(new TextBox { Text = "draft" });
            shell.CurrentPage = Create(asm, "NativePrepareFixture.OrdersVm");
            FlushDispatcher();
            var current = Assert.IsType<StackPanel>(host.Content);
            Assert.NotSame(old, current);
            Assert.Single(current.Children);
            Assert.Null(old.DataContext);
            if (mutation == "logical")
                Assert.Same(old, preview.Child);
            else if (mutation == "visual")
                Assert.Same(old, visual.Children[0]);
        });
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void Live_match_rejects_stale_child_contexts_and_modified_labels(bool directBindings)
    {
        var fixture = NativeTestSchema.Prepare("""
            <wx:Match x:Name="PageHost" Value="{Bind CurrentPage}">
                <wx:When Type="local:OrdersVm">
                    <StackPanel><TextBlock Text="{Bind OrderTitle}" /></StackPanel>
                </wx:When>
            </wx:Match>
            """, dataType: "local:ShellVm", extraSource: HierarchySource, implicitExtensions: true,
            directBindings: directBindings);
        fixture.AssertSuccess(2);
        RunOnSta(() =>
        {
            var (asm, view) = LoadLiveView(fixture);
            dynamic shell = Create(asm, "NativePrepareFixture.ShellVm");
            shell.CurrentPage = Create(asm, "NativePrepareFixture.OrdersVm");
            view.DataContext = shell;
            using var source = Mount(view);
            var host = (ContentControl)view.FindName("PageHost");
            foreach (var mutation in new[] { "context", "replace", "inline", "text" })
            {
                var panel = Assert.IsType<StackPanel>(host.Content);
                var label = Assert.IsType<TextBlock>(panel.Children[0]);
                if (mutation == "context") label.DataContext = shell.CurrentPage;
                shell.CurrentPage = null;
                FlushDispatcher();
                switch (mutation)
                {
                    case "replace":
                        panel.Children.Clear();
                        panel.Children.Add(new TextBlock { Text = "stale" });
                        break;
                    case "inline":
                        label.Inlines.Add(new System.Windows.Documents.InlineUIContainer(new TextBox { Text = "draft" }));
                        break;
                    case "text":
                        label.Text = "stale";
                        break;
                }
                dynamic next = Create(asm, "NativePrepareFixture.OrdersVm");
                next.OrderTitle = mutation;
                shell.CurrentPage = next;
                FlushDispatcher();
                var current = Assert.IsType<TextBlock>(Assert.IsType<StackPanel>(host.Content).Children[0]);
                Assert.Same((object)next, current.DataContext);
                Assert.Equal(mutation, current.Text);
                Assert.Empty(current.Inlines.OfType<System.Windows.Documents.InlineUIContainer>());
            }
        });
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void Live_match_navigation_during_initialization_keeps_the_newest_selection(bool sameBranch)
    {
        var fixture = NativeTestSchema.Prepare("""
            <wx:Match x:Name="PageHost" Value="{Bind CurrentPage}">
                <wx:When Type="local:OrdersVm"><local:RedirectView /></wx:When>
                <wx:When Type="local:SettingsVm"><TextBlock Text="{Bind ThemeName}" /></wx:When>
            </wx:Match>
            """, dataType: "local:ShellVm", extraSource: HierarchySource + """
                namespace NativePrepareFixture
                {
                    public sealed class RedirectView : System.Windows.Controls.UserControl
                    {
                        public static System.Action? Redirect { get; set; }
                        public RedirectView()
                        {
                            DataContextChanged += (_, args) =>
                            {
                                if (args.NewValue is null) return;
                                var action = Redirect;
                                Redirect = null;
                                action?.Invoke();
                            };
                        }
                    }
                }
                """, implicitExtensions: true);
        fixture.AssertSuccess(2);

        RunOnSta(() =>
        {
            var (asm, view) = LoadLiveView(fixture);
            var host = (ContentControl)view.FindName("PageHost");
            view.DataContext = Create(asm, "NativePrepareFixture.ShellVm");
            FlushDispatcher();
            var property = MatchProperty(host);
            object next = Create(asm, sameBranch ? "NativePrepareFixture.OrdersVm" : "NativePrepareFixture.SettingsVm");
            asm.GetType("NativePrepareFixture.RedirectView", true)!.GetProperty("Redirect")!
                .SetValue(null, new Action(() => host.SetValue(property, next)));
            host.SetValue(property, (object)Create(asm, "NativePrepareFixture.OrdersVm"));
            FlushDispatcher();
            Assert.Same(next, host.GetValue(property));
            Assert.Same(next, Assert.IsAssignableFrom<FrameworkElement>(host.Content).DataContext);
        });
    }

    private static DependencyProperty MatchProperty(ContentControl host)
    {
        var localProps = host.GetLocalValueEnumerator();
        while (localProps.MoveNext())
            if (localProps.Current.Property.Name == "Match0") return localProps.Current.Property;
        throw new InvalidOperationException("Missing match property.");
    }

    private static dynamic Create(Assembly asm, string fullName) =>
        Activator.CreateInstance(asm.GetType(fullName, true)!)!;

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

    private static void FlushDispatcher()
    {
        var frame = new DispatcherFrame();
        Dispatcher.CurrentDispatcher.BeginInvoke(DispatcherPriority.Background, new Action(() => frame.Continue = false));
        Dispatcher.PushFrame(frame);
    }

    private static void RunOnSta(Action action)
    {
        Exception? failure = null;
        var thread = new Thread(() =>
        {
            try { action(); }
            catch (Exception ex) { failure = ex; }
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
