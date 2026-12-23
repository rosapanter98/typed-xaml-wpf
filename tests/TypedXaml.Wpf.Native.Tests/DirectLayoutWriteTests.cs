using System;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Data;
using System.Windows.Media.Animation;
using Xunit;

namespace TypedXaml.Wpf.Native.Tests;

public sealed partial class DirectBindingTests
{
    [Fact]
    public void Direct_layout_updates_keep_matching_local_values_and_repair_external_changes()
    {
        var fixture = PrepareDirect("""
            <Border x:Name="Banner" Visibility="{Visible CanSave}" Width="{Bind Progress}" Height="{= Count + 1}" />
            """);
        fixture.AssertSuccess(3);
        Assert.DoesNotContain("__WXSG_Binding_", fixture.Result.PreparedXaml);
        RunOnSta(() =>
        {
            var (assembly, view) = LoadLiveView(fixture);
            var type = assembly.GetType("NativePrepareFixture.DirectVm", true)!;
            dynamic model = Activator.CreateInstance(type)!;
            view.DataContext = (object)model;
            var banner = (Border)view.FindName("Banner");
            Assert.Equal(Visibility.Visible, banner.ReadLocalValue(UIElement.VisibilityProperty));
            Assert.Equal(42.5, banner.Width);
            Assert.Equal(4d, banner.Height);

            // The Visibility setter uses cached boxes. A separate box reveals a
            // redundant write even though WPF suppresses change notifications.
            object marker = Visibility.Visible;
            banner.SetValue(UIElement.VisibilityProperty, marker);
            var width = banner.ReadLocalValue(FrameworkElement.WidthProperty);
            var height = banner.ReadLocalValue(FrameworkElement.HeightProperty);
            model.RaiseAll();
            Assert.Same(marker, banner.ReadLocalValue(UIElement.VisibilityProperty));
            Assert.Same(width, banner.ReadLocalValue(FrameworkElement.WidthProperty));
            Assert.Same(height, banner.ReadLocalValue(FrameworkElement.HeightProperty));

            banner.ClearValue(UIElement.VisibilityProperty);
            banner.Width = 10;
            model.RaiseAll();
            Assert.Equal(Visibility.Visible, banner.ReadLocalValue(UIElement.VisibilityProperty));
            Assert.Equal(42.5, banner.Width);

            dynamic next = Activator.CreateInstance(type)!;
            view.DataContext = (object)next;
            model.CanSave = false;
            Assert.Equal(Visibility.Visible, banner.Visibility);
            next.CanSave = false;
            next.Count = 8;
            Assert.Equal(Visibility.Collapsed, banner.Visibility);
            Assert.Equal(9d, banner.Height);
        });
    }

    [Fact]
    public void Direct_width_updates_replace_current_values_bindings_and_animation_bases()
    {
        var fixture = PrepareDirect("""<Border x:Name="Banner" Width="{Bind Progress}" />""");
        fixture.AssertSuccess(1);
        RunOnSta(() =>
        {
            var (assembly, view) = LoadLiveView(fixture);
            dynamic model = Activator.CreateInstance(assembly.GetType("NativePrepareFixture.DirectVm", true)!)!;
            view.DataContext = (object)model;
            var banner = (Border)view.FindName("Banner");
            var width = FrameworkElement.WidthProperty;
            banner.SetCurrentValue(width, 21d);
            Assert.True(DependencyPropertyHelper.GetValueSource(banner, width).IsCurrent);
            model.Progress = 21d;
            Assert.False(DependencyPropertyHelper.GetValueSource(banner, width).IsCurrent);
            Assert.Equal(21d, banner.Width);

            banner.SetBinding(width, new Binding { Source = 21d });
            Assert.True(BindingOperations.IsDataBound(banner, width));
            model.Progress = 21d;
            Assert.False(BindingOperations.IsDataBound(banner, width));

            // A disconnected view has no rendering ticks. Seek synchronously so
            // the animated value already matches the incoming source value.
            var clock = new DoubleAnimation(17d, 17d, TimeSpan.FromSeconds(1)).CreateClock();
            banner.ApplyAnimationClock(width, clock);
            clock.Controller!.SeekAlignedToLastTick(TimeSpan.FromMilliseconds(500), TimeSeekOrigin.BeginTime);
            Assert.Equal(17d, banner.Width);
            model.Progress = 17d;
            banner.ApplyAnimationClock(width, null);
            Assert.Equal(17d, banner.Width);

            model.Progress = 0d;
            model.Progress = BitConverter.Int64BitsToDouble(long.MinValue);
            Assert.Equal(long.MinValue, BitConverter.DoubleToInt64Bits((double)model.Progress));
            Assert.Equal(long.MinValue, BitConverter.DoubleToInt64Bits(banner.Width));
        });
    }

    [Fact]
    public void Direct_refresh_reapplies_custom_coercion_and_equal_but_distinct_objects()
    {
        var fixture = NativeTestSchema.Prepare("""
            <local:Badge x:Name="Banner" Width="{Bind Progress, Mode=OneWay}" Tag="{Bind Title, Mode=OneWay}" />
            """, dataType: "local:DirectVm", extraSource: ModelSource + "\n" + """
            public sealed class Badge : System.Windows.Controls.Border
            {
                public bool Clamp { get; set; }
                static Badge() => WidthProperty.OverrideMetadata(typeof(Badge),
                    new FrameworkPropertyMetadata(double.NaN, FrameworkPropertyMetadataOptions.None,
                        null, (target, value) => ((Badge)target).Clamp ? 12d : value));
            }
            """, implicitProperties: true, implicitExtensions: true, directBindings: true);
        fixture.AssertSuccess(2);
        Assert.DoesNotContain("__WXSG_Binding_", fixture.Result.PreparedXaml);
        RunOnSta(() =>
        {
            var (assembly, view) = LoadLiveView(fixture);
            dynamic model = Activator.CreateInstance(assembly.GetType("NativePrepareFixture.DirectVm", true)!)!;
            view.DataContext = (object)model;
            var banner = (Border)view.FindName("Banner");
            Assert.Equal(42.5, banner.Width);
            ((dynamic)banner).Clamp = true;
            model.RaiseAll();
            Assert.Equal(12d, banner.Width);
            model.Progress = 12d;
            ((dynamic)banner).Clamp = false;
            banner.CoerceValue(FrameworkElement.WidthProperty);
            Assert.Equal(12d, banner.Width);

            var replacement = new string("Hello".ToCharArray());
            Assert.NotSame(replacement, banner.Tag);
            model.Title = replacement;
            Assert.Same(replacement, banner.Tag);
        });
    }
}
