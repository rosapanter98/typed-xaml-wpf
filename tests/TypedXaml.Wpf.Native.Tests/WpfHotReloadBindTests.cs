using System;
using System.ComponentModel;
using System.IO;
using System.Linq;
using System.Reflection;
using System.Runtime.ExceptionServices;
using System.Threading;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Data;
using System.Windows.Markup;
using System.Windows.Threading;
using Microsoft.CodeAnalysis;
using Microsoft.CodeAnalysis.CSharp;
using TypedXaml.Wpf.Core.Native;
using Xunit;

namespace TypedXaml.Wpf.Native.Tests;

public sealed class WpfHotReloadBindTests
{
    private static readonly MetadataReference[] References =
        ((string)AppContext.GetData("TRUSTED_PLATFORM_ASSEMBLIES")!).Split(Path.PathSeparator)
            .Select(path => (MetadataReference)MetadataReference.CreateFromFile(path)).ToArray();

    [Fact]
    public void Inline_state_setters_expand_to_wpf_style_triggers_and_work_at_runtime()
    {
        var compiled = NativeTestSchema.Prepare("""
            <Border Background="White" Opacity="1"
                    Hover.Background="LightBlue"
                    Hover.BorderBrush="SteelBlue"
                    Disabled.Opacity="0.4"
                    Focus.BorderBrush="Navy" />
            """, implicitProperties: true);
        Assert.True(compiled.Result.Success, string.Join(Environment.NewLine, compiled.Result.Diagnostics));
        var xaml = compiled.Result.PreparedXaml;
        Assert.Contains("<Border.Style>", xaml, StringComparison.Ordinal);
        Assert.Contains("Property=\"IsMouseOver\" Value=\"True\"", xaml, StringComparison.Ordinal);
        Assert.Contains("Property=\"IsEnabled\" Value=\"False\"", xaml, StringComparison.Ordinal);
        Assert.Contains("Property=\"IsKeyboardFocusWithin\" Value=\"True\"", xaml, StringComparison.Ordinal);
        Assert.DoesNotContain("Hover.Background", xaml, StringComparison.Ordinal);

        // Verify the expanded Border XAML actually loads in WPF and triggers override base setters!
        var borderMarkup = System.Xml.Linq.XDocument.Parse(xaml).Descendants()
            .First(e => e.Name.LocalName == "Border").ToString();
        RunSta(() =>
        {
            var border = (Border)XamlReader.Parse(borderMarkup);
            Assert.Equal(1.0, border.Opacity);
            border.IsEnabled = false;
            Assert.Equal(0.4, border.Opacity);
        });

        // Explicit Style attribute is preserved via BasedOn.
        var withStyle = NativeTestSchema.Prepare("""
            <Button Style="{StaticResource MyButton}" Content="Go" Pressed.Opacity="0.8" />
            """, implicitProperties: true);
        Assert.True(withStyle.Result.Success, string.Join(Environment.NewLine, withStyle.Result.Diagnostics));
        Assert.Contains("BasedOn=\"{StaticResource MyButton}\"", withStyle.Result.PreparedXaml, StringComparison.Ordinal);

        // Explicit Style property element reports TX0226 conflict.
        NativeTestSchema.Prepare("""
            <Border Hover.Background="Red">
              <Border.Style>
                <Style TargetType="Border" />
              </Border.Style>
            </Border>
            """, implicitProperties: true).AssertFailure("TX0226");
    }

    [Fact]
    public void WrapPanel_spacing_expands_child_margins()
    {
        var compiled = NativeTestSchema.Prepare("""
            <WrapPanel Spacing="8">
              <Button Content="One" />
              <Button Content="Two" Margin="2,0,4,0" />
            </WrapPanel>
            """, implicitProperties: true);
        Assert.True(compiled.Result.Success, string.Join(Environment.NewLine, compiled.Result.Diagnostics));
        Assert.Contains("Margin=\"0,0,8,8\"", compiled.Result.PreparedXaml, StringComparison.Ordinal);
        Assert.Contains("Margin=\"2,0,12,8\"", compiled.Result.PreparedXaml, StringComparison.Ordinal);
        Assert.DoesNotContain("Spacing=", compiled.Result.PreparedXaml, StringComparison.Ordinal);
    }

    [Fact]
    public void MenuItem_shortcut_emits_gesture_and_detects_duplicates()
    {
        var compiled = NativeTestSchema.Prepare("""
            <Menu>
              <MenuItem Header="_File">
                <MenuItem Header="_Save" Command="{Binding Save}" Shortcut="Ctrl+S" />
              </MenuItem>
            </Menu>
            """, implicitProperties: true);
        Assert.True(compiled.Result.Success, string.Join(Environment.NewLine, compiled.Result.Diagnostics));
        Assert.DoesNotContain(compiled.Result.Diagnostics, d => d.IsError);
        Assert.Contains("InputGestureText", compiled.Result.GeneratedSource, StringComparison.Ordinal);
        NativeFixture.AssertCompiles(compiled.Compilation.AddSyntaxTrees(CSharpSyntaxTree.ParseText(compiled.Result.GeneratedSource)));

        var duplicate = NativeTestSchema.Prepare("""
            <StackPanel>
              <Menu>
                <MenuItem Header="_Save" Command="{Binding Save}" wx:MenuItem.Shortcut="Ctrl+S" />
              </Menu>
              <Button Content="Save" Command="{Binding Save}" wx:Button.Shortcut="Ctrl+S" />
            </StackPanel>
            """);
        Assert.Contains(duplicate.Result.Diagnostics, d => d.Message.Contains("Ctrl+S", StringComparison.Ordinal));
    }

    [Fact]
    public void Release_build_emits_zero_hot_reload_types()
    {
        var source = WpfNativeBindingCompiler.EmitHotReloadBindSupport();
        var tree = CSharpSyntaxTree.ParseText(source, new CSharpParseOptions(preprocessorSymbols: []), cancellationToken: TestContext.Current.CancellationToken);
        var compilation = CSharpCompilation.Create("HotReloadRelease_" + Guid.NewGuid().ToString("N"),
            [tree], References, new CSharpCompilationOptions(OutputKind.DynamicallyLinkedLibrary));
        using var stream = new MemoryStream();
        var emit = compilation.Emit(stream, cancellationToken: TestContext.Current.CancellationToken);
        Assert.True(emit.Success, string.Join("\n", emit.Diagnostics));
        Assert.Null(compilation.GetTypeByMetadataName("TypedXaml.Wpf.HotReload.BindExtension"));
        Assert.Null(compilation.GetTypeByMetadataName("TypedXaml.Wpf.HotReload.VisibleExtension"));
        Assert.Null(compilation.GetTypeByMetadataName("TypedXaml.Wpf.HotReload.CallExtension"));
    }

    [Fact]
    public void Debug_bind_extension_resolves_through_wpf_xaml_reader_and_updates_live()
    {
        var source = WpfNativeBindingCompiler.EmitHotReloadBindSupport();
        var tree = CSharpSyntaxTree.ParseText(source, new CSharpParseOptions(preprocessorSymbols: ["DEBUG"]), cancellationToken: TestContext.Current.CancellationToken);
        var compilation = CSharpCompilation.Create("HotReloadDebug_" + Guid.NewGuid().ToString("N"),
            [tree], References, new CSharpCompilationOptions(OutputKind.DynamicallyLinkedLibrary));
        using var stream = new MemoryStream();
        var emit = compilation.Emit(stream, cancellationToken: TestContext.Current.CancellationToken);
        Assert.True(emit.Success, string.Join("\n", emit.Diagnostics));

        var loaded = Assembly.Load(stream.ToArray());
        Assert.NotNull(loaded.GetType("TypedXaml.Wpf.HotReload.BindExtension"));
        Assert.NotNull(loaded.GetType("TypedXaml.Wpf.HotReload.VisibleExtension"));
        Assert.NotNull(loaded.GetType("TypedXaml.Wpf.HotReload.CallExtension"));

        RunSta(() =>
        {
            var xaml = """
                <StackPanel xmlns="http://schemas.microsoft.com/winfx/2006/xaml/presentation"
                            xmlns:x="http://schemas.microsoft.com/winfx/2006/xaml"
                            xmlns:tx="urn:typed-xaml">
                  <TextBlock x:Name="TitleBlock" Text="{tx:Bind Title}" />
                  <TextBlock x:Name="CountBlock" Text="{tx:Bind Count, StringFormat='Count: {0}'}" />
                  <TextBox x:Name="QueryBox" Text="{tx:Bind Query, Debounce=150}" />
                  <TextBlock x:Name="FallbackBlock" Text="{tx:Bind Missing, FallbackValue='Fallback'}" />
                  <TextBlock x:Name="FuncBlock" Text="{tx:Bind Format(Title)}" />
                  <TextBlock x:Name="ReadyBlock" Visibility="{tx:Visible IsReady}" Text="Ready" />
                  <TextBlock x:Name="NotReadyBlock" Visibility="{tx:Visible !IsReady, Hidden=True}" Text="Waiting" />
                  <Button x:Name="BumpButton" Command="{tx:Call Increment(), When='IsReady'}" Content="Bump" />
                </StackPanel>
                """;
            var panel = (StackPanel)XamlReader.Parse(xaml);
            var model = new HotReloadModel { Title = "Before", Count = 3, Query = "laser", IsReady = true };
            panel.DataContext = model;
            PumpDispatcher();

            var title = (TextBlock)panel.FindName("TitleBlock");
            var count = (TextBlock)panel.FindName("CountBlock");
            var query = (TextBox)panel.FindName("QueryBox");
            var fallback = (TextBlock)panel.FindName("FallbackBlock");
            var func = (TextBlock)panel.FindName("FuncBlock");
            var ready = (TextBlock)panel.FindName("ReadyBlock");
            var notReady = (TextBlock)panel.FindName("NotReadyBlock");
            var bump = (Button)panel.FindName("BumpButton");

            Assert.Equal("Before", title.Text);
            Assert.Equal("Count: 3", count.Text);
            Assert.Equal("laser", query.Text);
            Assert.Equal("Fallback", fallback.Text);
            Assert.Equal(string.Empty, func.Text);
            Assert.Equal(Visibility.Visible, ready.Visibility);
            Assert.Equal(Visibility.Hidden, notReady.Visibility);
            Assert.NotNull(bump.Command);
            Assert.True(bump.Command!.CanExecute(null));
            bump.Command.Execute(null);
            PumpDispatcher();
            Assert.Equal(4, model.Count);
            Assert.Equal("Count: 4", count.Text);

            var queryBinding = query.GetBindingExpression(TextBox.TextProperty)?.ParentBinding;
            Assert.NotNull(queryBinding);
            Assert.Equal(150, queryBinding!.Delay);
            Assert.Equal(UpdateSourceTrigger.PropertyChanged, queryBinding.UpdateSourceTrigger);

            model.Title = "After";
            model.Count = 7;
            model.IsReady = false;
            PumpDispatcher();
            Assert.Equal("After", title.Text);
            Assert.Equal("Count: 7", count.Text);
            Assert.Equal(Visibility.Collapsed, ready.Visibility);
            Assert.Equal(Visibility.Visible, notReady.Visibility);
            Assert.False(bump.Command.CanExecute(null));
        });
    }

    private static void PumpDispatcher()
    {
        var frame = new DispatcherFrame();
        Dispatcher.CurrentDispatcher.BeginInvoke(DispatcherPriority.Background, () => frame.Continue = false);
        Dispatcher.PushFrame(frame);
    }

    private static void RunSta(Action action)
    {
        Exception? failure = null;
        var thread = new Thread(() =>
        {
            try { action(); }
            catch (Exception error) { failure = error; }
        });
        thread.SetApartmentState(ApartmentState.STA);
        thread.Start();
        thread.Join();
        if (failure is not null) ExceptionDispatchInfo.Capture(failure).Throw();
    }

    [Fact]
    public void Inline_state_setter_rejects_typed_binding_value_with_TX0226()
    {
        var fixture = NativeTestSchema.Prepare("""
            <Button Hover.Background="{tx:Bind Name}" />
            """, implicitProperties: true);
        fixture.AssertFailure("TX0226");
    }

    [Fact]
    public void Inline_state_setter_transition_emits_valid_wpf_animations()
    {
        var fixture = NativeTestSchema.Prepare("""
            <Border Background="#1E293B" Opacity="0.85" Hover.Background="#334155" Hover.Opacity="1" Hover.Cursor="Hand" Transition="150ms" />
            """, implicitProperties: true);
        fixture.AssertSuccess(0);
        Assert.Contains("ColorAnimation", fixture.Result.PreparedXaml);
        Assert.Contains("DoubleAnimation", fixture.Result.PreparedXaml);
        Assert.Contains("CubicEase", fixture.Result.PreparedXaml);
        Assert.Contains("Trigger.EnterActions", fixture.Result.PreparedXaml);
        Assert.Contains("Trigger.ExitActions", fixture.Result.PreparedXaml);
        Assert.Contains("SolidColorBrush Color=\"#1E293B\"", fixture.Result.PreparedXaml);
        Assert.Contains("Property=\"Cursor\" Value=\"Hand\"", fixture.Result.PreparedXaml);
        Assert.DoesNotContain("Transition=", fixture.Result.PreparedXaml);

        // Parse the generated Border Style directly in real WPF to prove zero XAML/animation syntax errors.
        var xml = System.Xml.Linq.XDocument.Parse(fixture.Result.PreparedXaml);
        var border = xml.Descendants(System.Xml.Linq.XNamespace.Get(NativeTestSchema.Presentation) + "Border").Single();
        RunSta(() =>
        {
            var parsed = (Border)XamlReader.Parse(border.ToString());
            Assert.NotNull(parsed.Style);
            Assert.Single(parsed.Style.Triggers);
        });
    }

    [Fact]
    public void Inline_state_setter_invalid_transition_reports_TX0226()
    {
        var fixture = NativeTestSchema.Prepare("""
            <Border Opacity="0.8" Hover.Opacity="1" Transition="-5ms" />
            """, implicitProperties: true);
        fixture.AssertFailure("TX0226");
    }

    public sealed class HotReloadModel : INotifyPropertyChanged
    {
        private string title = string.Empty;
        private int count;
        private string query = string.Empty;
        private bool isReady;

        public bool IsReady
        {
            get => isReady;
            set { isReady = value; PropertyChanged?.Invoke(this, new PropertyChangedEventArgs(nameof(IsReady))); }
        }

        public void Increment() => Count++;

        public string Title
        {
            get => title;
            set { title = value; PropertyChanged?.Invoke(this, new PropertyChangedEventArgs(nameof(Title))); }
        }

        public int Count
        {
            get => count;
            set { count = value; PropertyChanged?.Invoke(this, new PropertyChangedEventArgs(nameof(Count))); }
        }

        public string Query
        {
            get => query;
            set { query = value; PropertyChanged?.Invoke(this, new PropertyChangedEventArgs(nameof(Query))); }
        }

        public event PropertyChangedEventHandler? PropertyChanged;
    }
}
