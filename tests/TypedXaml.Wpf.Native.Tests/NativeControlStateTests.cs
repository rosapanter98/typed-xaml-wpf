using System;
using System.Linq;
using System.Text.Json;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Data;
using System.Windows.Input;
using System.Windows.Media.Animation;
using System.Windows.Threading;
using Xunit;
using static TypedXaml.Wpf.Native.Tests.NativeControlProfileTests;

namespace TypedXaml.Wpf.Native.Tests;

public sealed class NativeControlStateTests
{
    [Theory]
    [InlineData(true, "10", 1)]
    [InlineData(false, "10-20", 2)]
    public void Composite_bindings_report_only_their_participating_typed_children(
        bool priority, string expected, int sites)
    {
        var children = """<wx:Bind Path="Latest" /><wx:Bind Path="Frozen" />""";
        var binding = priority ? $"<PriorityBinding>{children}</PriorityBinding>" :
            $$"""<MultiBinding StringFormat="{}{0}-{1}">{{children}}</MultiBinding>""";
        Run((assembly, markup) =>
        {
            var view = NativeDirectView.ParseLiveView(assembly, markup);
            view.DataContext = Activator.CreateInstance(assembly.GetType("NativePrepareFixture.Reading")!);
            Dispatcher.CurrentDispatcher.Invoke(static () => { }, DispatcherPriority.ContextIdle);
            var text = (TextBlock)view.Content;
            Assert.Equal(expected, text.Text);
            var observed = Explain(assembly, text, TextBlock.TextProperty).GetProperty("bindings").EnumerateArray().ToArray();
            Assert.Equal(sites, observed.Length);
            Assert.All(observed, child => Assert.Equal("wpf", child.GetProperty("engine").GetString()));
            text.SetBinding(TextBlock.TextProperty, new Binding { Source = "replacement" });
            Assert.Empty(Explain(assembly, text, TextBlock.TextProperty).GetProperty("bindings").EnumerateArray());
        }, $"<TextBlock><TextBlock.Text>{binding}</TextBlock.Text></TextBlock>",
            DirectExpressionBranchTests.Source, "local:Reading", direct: false);
    }

    [Fact]
    public void Unicode_identifiers_survive_inspection_but_format_controls_do_not()
    {
        Run(assembly =>
        {
            var button = new Button { Name = "Lån_2" };
            JsonElement Inspect(string name) => Explain(assembly, button,
                DependencyProperty.RegisterAttached(name, typeof(bool), typeof(NativeControlStateTests)));
            var report = Inspect("Æ\u0301ndre2");
            Assert.Equal("Lån_2", report.GetProperty("name").GetString());
            Assert.Equal("Æ\u0301ndre2", report.GetProperty("property").GetString());
            Assert.Equal("Property", Inspect("Fee\u202Etxt").GetProperty("property").GetString());
            Assert.Equal("Property", Inspect("\u0301Fee").GetProperty("property").GetString());
        });
    }

    [Fact]
    public void A_generated_generic_control_reports_its_authored_name()
    {
        Run(assembly =>
        {
            var type = assembly.GetTypes().Single(candidate => candidate.BaseType?.Name == "Picker`1");
            var control = (FrameworkElement)Activator.CreateInstance(type)!;
            var report = Explain(assembly, control, UIElement.IsEnabledProperty);
            Assert.Equal("Picker", report.GetProperty("control").GetString());
        }, """<local:Picker wx:TypeArguments="local:Model" Tag="{wx:Bind Name}" />""",
            "namespace NativePrepareFixture; public class Picker<T> : System.Windows.Controls.ComboBox { }");
    }

    [Fact]
    public void Inspection_observes_current_button_state_without_running_the_command_or_retaining_a_parameter()
    {
        Run(assembly =>
        {
            var command = new ApplicationCommand();
            var button = new Button { Name = "Save", CommandParameter = "private-input", Command = command };
            var panel = new StackPanel { Children = { button } };
            JsonElement Inspect()
            {
                var before = command.Calls;
                var report = Explain(assembly, button, UIElement.IsEnabledProperty);
                Assert.Equal(before, command.Calls);
                Assert.DoesNotContain("private-input", report.GetRawText(), StringComparison.Ordinal);
                Assert.Equal("Button", report.GetProperty("control").GetString());
                Assert.Equal("Save", report.GetProperty("name").GetString());
                Assert.Equal("IsEnabled", report.GetProperty("property").GetString());
                Assert.Equal(button.IsEnabled, report.GetProperty("enabled").GetBoolean());
                Assert.Contains("command-present", Codes(report));
                Assert.Contains("command-unknown", Codes(report));
                return report;
            }

            Assert.False(Inspect().GetProperty("enabled").GetBoolean());
            button.CommandParameter = null;
            Assert.True(Inspect().GetProperty("enabled").GetBoolean());
            panel.IsEnabled = false;
            Assert.Contains("ancestor-disabled", Codes(Inspect()));
            panel.IsEnabled = true;
            button.IsEnabled = false;
            var local = Inspect();
            Assert.Equal("Local", local.GetProperty("valueSource").GetString());
            Assert.Contains("disabled-value", Codes(local));
            Assert.DoesNotContain("ancestor-disabled", Codes(local));
            button.ClearValue(UIElement.IsEnabledProperty);
            button.Style = new Style(typeof(Button)) { Setters = { new Setter(UIElement.IsEnabledProperty, false) } };
            Assert.Equal("Style", Inspect().GetProperty("valueSource").GetString());
        });
    }

    [Fact]
    public void Validation_reports_only_the_flag_and_never_reads_the_source_or_error_text()
    {
        Run(assembly =>
        {
            var source = new PrivateModel();
            var field = new TextBox();
            var expression = field.SetBinding(TextBox.TextProperty, new Binding(nameof(PrivateModel.Content))
                { Source = source, Mode = BindingMode.OneWay });
            Assert.Equal("private-content", field.Text);
            Validation.MarkInvalid(expression, new ValidationError(new ExceptionValidationRule(), expression, new PrivateError(), null));
            int reads = source.Reads;
            var report = Explain(assembly, field, TextBox.TextProperty);
            Assert.Equal(reads, source.Reads);
            Assert.DoesNotContain("private-content", report.GetRawText(), StringComparison.Ordinal);
            Assert.True(report.GetProperty("expression").GetBoolean());
            Assert.True(report.GetProperty("hasError").GetBoolean());
            Assert.Contains("validation-error", Codes(report));
            Validation.ClearInvalid(expression);
            Assert.DoesNotContain("validation-error", Codes(Explain(assembly, field, TextBox.TextProperty)));
        });
    }

    [Fact]
    public void Coercion_animation_and_untrusted_command_sources_do_not_require_value_reads()
    {
        Run(assembly =>
        {
            var slider = new Slider { Minimum = 10, Value = 1 };
            var report = Explain(assembly, slider, Slider.ValueProperty);
            Assert.True(report.GetProperty("coerced").GetBoolean());
            Assert.Contains("coerced", Codes(report));
            var control = new UntrustedSource();
            var clock = new DoubleAnimation(0.5, TimeSpan.FromMinutes(1)).CreateClock();
            control.ApplyAnimationClock(UIElement.OpacityProperty, clock);
            clock.Controller!.SeekAlignedToLastTick(TimeSpan.FromSeconds(1), TimeSeekOrigin.BeginTime);
            report = Explain(assembly, control, UIElement.OpacityProperty);
            Assert.True(report.GetProperty("animated").GetBoolean());
            Assert.Contains("animated", Codes(report));
            Assert.DoesNotContain("command-present", Codes(report));
        });
    }

    private static string[] Codes(JsonElement report) => report.GetProperty("causes").EnumerateArray()
        .Select(cause => cause.GetProperty("code").GetString()!).ToArray();

    private sealed class ApplicationCommand : ICommand
    {
        internal int Calls { get; private set; }
        public event EventHandler? CanExecuteChanged { add { } remove { } }
        public bool CanExecute(object? parameter) { Calls++; return parameter is null; }
        public void Execute(object? parameter) => throw new InvalidOperationException();
        public override string ToString() => throw new InvalidOperationException();
    }

    private sealed class PrivateModel
    {
        internal int Reads { get; private set; }
        public string Content { get { Reads++; return "private-content"; } }
    }

    private sealed class PrivateError
    {
        public override string ToString() => throw new InvalidOperationException();
    }

    private sealed class UntrustedSource : FrameworkElement, ICommandSource
    {
        public ICommand Command => throw new InvalidOperationException();
        public object CommandParameter => throw new InvalidOperationException();
        public IInputElement CommandTarget => throw new InvalidOperationException();
    }
}
