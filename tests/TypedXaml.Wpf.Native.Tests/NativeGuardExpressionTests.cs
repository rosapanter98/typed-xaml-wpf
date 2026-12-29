using System;
using System.Linq;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Interop;
using System.Windows.Threading;
using TypedXaml.Wpf.Core.Binding;
using Xunit;

namespace TypedXaml.Wpf.Native.Tests;

public sealed partial class DirectBindingTests
{
    [Theory]
    [InlineData("""<wx:If When="{= Flag &amp;&amp; Child.Name != null}"><Border/></wx:If>""")]
    [InlineData("""<Border wx:Load="{= Flag &amp;&amp; Child.Name != null}"/>""")]
    public void Guard_expressions_preserve_authored_completion_and_navigation_after_XML_escapes(string body)
    {
        var fixture = NativeTestSchema.Prepare(body);
        fixture.AssertSuccess(1);
        var token = TestContext.Current.CancellationToken;
        var start = fixture.Input.Text.IndexOf("Name !=", StringComparison.Ordinal);
        var references = WpfBindingReferenceService.FindPropertyReferences(fixture.Input, fixture.Compilation, fixture.Options, token);
        var name = Assert.Single(references, r => r.Span.Start == start);
        Assert.Equal("ChildModel", name.Property.ContainingType.Name);
        var completion = WpfBindingMemberCompletion.Find(fixture.Input, fixture.Compilation, fixture.Options, false, start + 2, token);
        Assert.NotNull(completion);
        Assert.Contains("Name", completion.Members);
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void If_and_Load_follow_expression_inputs_including_nested_replacement_on_a_OneTime_view(bool direct)
    {
        var fixture = NativeTestSchema.Prepare("""
            <StackPanel>
              <wx:If When="{= HasSelection &amp;&amp; !Current.Busy}">
                <TextBlock Text="Ready"/>
                <wx:Else><TextBlock Text="Wait"/></wx:Else>
              </wx:If>
              <Border wx:Load="{= HasSelection &amp;&amp; !Current.Busy}"/>
              <ContentControl wx:ContentControl.Load="{= !Current.Busy &amp;&amp; HasSelection}">
                <ContentControl.Template><ControlTemplate TargetType="ContentControl"><Border/></ControlTemplate></ContentControl.Template>
              </ContentControl>
            </StackPanel>
            """, "local:GuardModel", declarations: """wx:Scope.DefaultBindMode="OneTime" """,
            directBindings: direct, extraSource: """
            using System.ComponentModel;
            namespace NativePrepareFixture;
            public sealed class GuardModel : INotifyPropertyChanged
            {
                public event PropertyChangedEventHandler? PropertyChanged;
                public bool HasSelection { get; private set; }
                public Work Current { get; private set; } = new();
                public void Select(bool selected)
                {
                    HasSelection = selected;
                    PropertyChanged?.Invoke(this, new(nameof(HasSelection)));
                }
                public void Replace()
                {
                    Current = new();
                    PropertyChanged?.Invoke(this, new(nameof(Current)));
                }
            }
            public sealed class Work : INotifyPropertyChanged
            {
                public event PropertyChangedEventHandler? PropertyChanged;
                public bool Busy { get; private set; }
                public void Start()
                {
                    Busy = true;
                    PropertyChanged?.Invoke(this, new(nameof(Busy)));
                }
            }
            """);
        fixture.AssertSuccess(3);
        RunOnSta(() =>
        {
            var (assembly, view) = LoadLiveView(fixture);
            using var hwnd = new HwndSource(new HwndSourceParameters("GuardExpressions") { WindowStyle = 0, Width = 200, Height = 150 });
            hwnd.RootVisual = view;
            var panels = ((StackPanel)view.Content).Children.Cast<ContentControl>().ToArray();
            Assert.Equal(3, panels.Length);
            var type = assembly.GetType("NativePrepareFixture.GuardModel", true)!;
            dynamic model = Activator.CreateInstance(type)!;
            view.DataContext = model;
            Check(false);
            model.Select(true);
            Check(true);
            model.Current.Start();
            Check(false);
            model.Replace();
            Check(true);
            view.DataContext = Activator.CreateInstance(type);
            Check(false);
            view.DataContext = null;
            Check(false);

            void Check(bool ready)
            {
                Dispatcher.CurrentDispatcher.Invoke(() => { }, DispatcherPriority.ApplicationIdle);
                view.UpdateLayout();
                Assert.Equal(ready ? "Ready" : "Wait", Assert.IsType<TextBlock>(
                    System.Windows.Media.VisualTreeHelper.GetChild(panels[0], 0)).Text);
                foreach (var deferred in panels.Skip(1))
                {
                    Assert.Equal(ready ? Visibility.Visible : Visibility.Collapsed, deferred.Visibility);
                    Assert.Equal(ready, deferred.Template != null);
                }
            }
        });
    }

    [Theory]
    [InlineData("Count")]
    [InlineData("Missing &amp;&amp; Flag")]
    [InlineData("Flag ? (bool?)null : Flag")]
    public void Guard_expressions_reject_unresolved_or_non_boolean_results(string expression)
    {
        foreach (var markup in new[]
        {
            $"<wx:If When='{{= {expression}}}'><Border/></wx:If>",
            $"<Border wx:Load='{{= {expression}}}'/>"
        })
        {
            var fixture = NativeTestSchema.Prepare(markup);
            fixture.AssertFailure("TX0201");
            Assert.Contains(fixture.Result.Diagnostics, d => d.IsError && d.Line == 2 && d.Column > 2);
        }
    }
}
