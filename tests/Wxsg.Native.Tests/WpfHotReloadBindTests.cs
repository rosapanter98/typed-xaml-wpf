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
using XamlToCSharpGenerator.WPF.Native;
using Xunit;

namespace Wxsg.Native.Tests;

public sealed class WpfHotReloadBindTests
{
    private static readonly MetadataReference[] References =
        ((string)AppContext.GetData("TRUSTED_PLATFORM_ASSEMBLIES")!).Split(Path.PathSeparator)
            .Select(path => (MetadataReference)MetadataReference.CreateFromFile(path)).ToArray();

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
                </StackPanel>
                """;
            var panel = (StackPanel)XamlReader.Parse(xaml);
            var model = new HotReloadModel { Title = "Before", Count = 3, Query = "laser" };
            panel.DataContext = model;
            PumpDispatcher();

            var title = (TextBlock)panel.FindName("TitleBlock");
            var count = (TextBlock)panel.FindName("CountBlock");
            var query = (TextBox)panel.FindName("QueryBox");
            var fallback = (TextBlock)panel.FindName("FallbackBlock");
            var func = (TextBlock)panel.FindName("FuncBlock");

            Assert.Equal("Before", title.Text);
            Assert.Equal("Count: 3", count.Text);
            Assert.Equal("laser", query.Text);
            Assert.Equal("Fallback", fallback.Text);
            Assert.Equal(string.Empty, func.Text);

            var queryBinding = query.GetBindingExpression(TextBox.TextProperty)?.ParentBinding;
            Assert.NotNull(queryBinding);
            Assert.Equal(150, queryBinding!.Delay);
            Assert.Equal(UpdateSourceTrigger.PropertyChanged, queryBinding.UpdateSourceTrigger);

            model.Title = "After";
            model.Count = 7;
            PumpDispatcher();
            Assert.Equal("After", title.Text);
            Assert.Equal("Count: 7", count.Text);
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

    public sealed class HotReloadModel : INotifyPropertyChanged
    {
        private string title = string.Empty;
        private int count;
        private string query = string.Empty;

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
