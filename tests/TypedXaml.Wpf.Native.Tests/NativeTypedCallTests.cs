using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Reflection;
using System.Runtime.ExceptionServices;
using System.Threading;
using System.Threading.Tasks;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Threading;
using System.Xml.Linq;
using Microsoft.CodeAnalysis.CSharp;
using Xunit;

namespace TypedXaml.Wpf.Native.Tests;

public sealed class NativeTypedCallTests
{
    private const string CallModel = """
        using System.Collections.Generic;
        using System.ComponentModel;
        using System.Threading.Tasks;
        using System.Windows;
        using System.Windows.Controls;
        using System.Windows.Input;

        namespace NativePrepareFixture;

        public sealed class CallModel : INotifyPropertyChanged
        {
            public bool CanEdit => true;
            public string Selection => "Thermal camera";
            public event PropertyChangedEventHandler? PropertyChanged { add { } remove { } }
            public void Record(Button sender, RoutedEventArgs args) { }
            public Task SearchAsync(TextBox sender, KeyEventArgs args) => Task.CompletedTask;
            public ValueTask Remember(string equipment, int quantity) => default;
            public int Count() => 1;

            public List<TaskCompletionSource> PendingCalls { get; } = new();
            public Task SaveTask() => StartCall();
            public ValueTask SaveValueTask() => new(StartCall());

            private Task StartCall()
            {
                var completion = new TaskCompletionSource();
                PendingCalls.Add(completion);
                return completion.Task;
            }
        }
        """;

    [Theory]
    [InlineData("""<Button Click="{wx:Call Record(sender, args)}" />""", "Button", "Click", false)]
    [InlineData("""<TextBox KeyDown="{wx:Call SearchAsync(sender, args)}" />""", "TextBox", "KeyDown", false)]
    [InlineData("""<Button Click="{wx:Call Remember('camera', 2)}" />""", "Button", "Click", false)]
    [InlineData("""<Button Click="{wx:Call Remember('x', 2)}" />""", "Button", "Click", false)]
    [InlineData("""<Button Click='{wx:Call Remember("camera, thermal", 2), When="CanEdit && Selection.Length > 0"}' />""", "Button", "Click", true)]
    public void Rewrites_a_valid_call_to_a_stock_event_and_compilable_partial_handler(
        string markup, string control, string eventName, bool guarded)
    {
        var fixture = NativeTestSchema.Prepare(markup.Replace("&&", "&amp;&amp;", StringComparison.Ordinal),
            dataType: "local:CallModel", extraSource: CallModel);
        Assert.True(fixture.Result.Success, string.Join(Environment.NewLine, fixture.Result.Diagnostics));
        Assert.Empty(fixture.Result.Diagnostics.Where(diagnostic => diagnostic.IsError));
        var document = XDocument.Parse(fixture.Result.PreparedXaml);
        var target = Assert.Single(document.Descendants(XName.Get(control, NativeTestSchema.Presentation)));
        var handler = Assert.IsType<XAttribute>(target.Attribute(eventName)).Value;
        Assert.Matches(@"^[A-Za-z_][A-Za-z0-9_]*$", handler);
        Assert.Contains(handler, fixture.Result.GeneratedSource, StringComparison.Ordinal);
        Assert.Equal(guarded, target.Attribute("IsEnabled") is not null);
        NativeFixture.AssertCompiles(fixture.Compilation.AddSyntaxTrees(CSharpSyntaxTree.ParseText(fixture.Result.GeneratedSource)));
    }

    [Theory]
    [InlineData("""<Button Click="{wx:Call Missing()}" />""", "local:CallModel")]
    [InlineData("""<TextBox KeyDown="{wx:Call Record(sender, args)}" />""", "local:CallModel")]
    [InlineData("""<Button Click="{wx:Call Count()}" />""", "local:CallModel")]
    [InlineData("""<Button Click="{wx:Call Record(sender, args)}" />""", null)]
    [InlineData("""<Button IsEnabled="False" Click="{wx:Call Record(sender, args), When=CanEdit}" />""", "local:CallModel")]
    [InlineData("""<Button Content="{wx:Call Record(sender, args)}" />""", "local:CallModel")]
    public void Rejects_an_unsupported_event_or_guard_in_authored_xaml(string markup, string? dataType)
    {
        var fixture = NativeTestSchema.Prepare(markup, dataType: dataType, extraSource: CallModel);
        fixture.AssertFailure("TX0233");
        var diagnostic = Assert.Single(fixture.Result.Diagnostics, item => item.Id == "TX0233" && item.IsError);
        Assert.Equal(NativeTestSchema.FilePath, diagnostic.FilePath);
    }

    [Theory]
    [InlineData("SaveTask")]
    [InlineData("SaveValueTask")]
    public void Guarded_async_handlers_block_only_the_pending_receiver_and_resume_after_completion(string method)
    {
        var fixture = NativeTestSchema.Prepare($$"""
            <StackPanel>
              <Button x:Name="Guarded" Click="{wx:Call {{method}}(), When=CanEdit}" />
              <Button x:Name="Alternate" Click="{wx:Call {{method}}(), When=CanEdit}" />
              <Button x:Name="Unguarded" Click="{wx:Call {{method}}()}" />
            </StackPanel>
            """, dataType: "local:CallModel", extraSource: CallModel);
        Assert.True(fixture.Result.Success, string.Join(Environment.NewLine, fixture.Result.Diagnostics));

        var compilation = fixture.Compilation.AddSyntaxTrees(CSharpSyntaxTree.ParseText(fixture.Result.GeneratedSource));
        using var image = new MemoryStream();
        var emitted = compilation.Emit(image, cancellationToken: TestContext.Current.CancellationToken);
        Assert.True(emitted.Success, string.Join(Environment.NewLine, emitted.Diagnostics));
        var assembly = Assembly.Load(image.ToArray());
        var viewType = assembly.GetType("NativePrepareFixture.View", throwOnError: true)!;
        var modelType = assembly.GetType("NativePrepareFixture.CallModel", throwOnError: true)!;
        var prepared = XDocument.Parse(fixture.Result.PreparedXaml);
        XNamespace wpf = NativeTestSchema.Presentation;
        XNamespace xaml = NativeTestSchema.Xaml;

        InSta(() =>
        {
            var view = Activator.CreateInstance(viewType)!;
            var model = Activator.CreateInstance(modelType)!;
            var replacement = Activator.CreateInstance(modelType)!;
            var pendingProperty = modelType.GetProperty("PendingCalls")!;
            var pending = Assert.IsType<List<TaskCompletionSource>>(pendingProperty.GetValue(model));
            var newPending = Assert.IsType<List<TaskCompletionSource>>(pendingProperty.GetValue(replacement));
            var first = new Button { DataContext = model };
            var second = new Button { DataContext = model };
            var guarded = ReadHandler("Guarded");
            var alternate = ReadHandler("Alternate");
            var unguarded = ReadHandler("Unguarded");
            var args = new RoutedEventArgs(Button.ClickEvent);

            try
            {
                guarded(first, args);
                guarded(first, args);
                var running = Assert.Single(pending);

                guarded(second, args);
                alternate(first, args);
                alternate(first, args);
                Assert.Equal(3, pending.Count);

                unguarded(first, args);
                unguarded(first, args);
                Assert.Equal(5, pending.Count);

                first.DataContext = replacement;
                guarded(first, args);
                Assert.Empty(newPending);

                running.SetResult();
                Pump();
                guarded(first, args);
                Assert.Single(newPending);

                guarded(second, args);
                alternate(first, args);
                Assert.Equal(5, pending.Count);
                Assert.Single(newPending);
            }
            finally
            {
                foreach (var call in pending.Concat(newPending)) call.TrySetResult();
                Pump();
            }

            RoutedEventHandler ReadHandler(string elementName)
            {
                var button = Assert.Single(prepared.Descendants(wpf + "Button"),
                    element => (string?)element.Attribute(xaml + "Name") == elementName);
                var preparedName = Assert.IsType<XAttribute>(button.Attribute("Click")).Value;
                var reflected = viewType.GetMethod(preparedName, BindingFlags.NonPublic | BindingFlags.Instance);
                Assert.NotNull(reflected);
                return reflected.CreateDelegate<RoutedEventHandler>(view);
            }
        });
    }

    private static void Pump() => Dispatcher.CurrentDispatcher.Invoke(static () => { }, DispatcherPriority.ApplicationIdle);

    private static void InSta(Action test)
    {
        ExceptionDispatchInfo? error = null;
        var thread = new Thread(() =>
        {
            var dispatcher = Dispatcher.CurrentDispatcher;
            try { dispatcher.Invoke(test, DispatcherPriority.Normal); }
            catch (Exception failure) { error = ExceptionDispatchInfo.Capture(failure); }
            finally { dispatcher.InvokeShutdown(); }
        }) { IsBackground = true };
        thread.SetApartmentState(ApartmentState.STA);
        thread.Start();
        Assert.True(thread.Join(TimeSpan.FromSeconds(20)), "Detached WPF event test did not finish.");
        error?.Throw();
    }
}
