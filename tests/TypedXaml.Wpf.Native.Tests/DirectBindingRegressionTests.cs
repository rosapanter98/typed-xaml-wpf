using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Linq;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using System.Windows.Markup;
using Xunit;

namespace TypedXaml.Wpf.Native.Tests;

public sealed partial class DirectBindingTests
{
    private const string RangeSource = """
        using System.ComponentModel;
        namespace NativePrepareFixture;
        public sealed class RangeModel : INotifyPropertyChanged
        {
            private double value = 80, maximum = 100;
            private bool locked = true;
            private decimal price = 1234.5m;
            public double Value { get => value; set { this.value = value; Raise(nameof(Value)); } }
            public double Maximum { get => maximum; set { maximum = value; Raise(nameof(Maximum)); } }
            public bool Locked { get => locked; set { } }
            public decimal Price { get => price; set { price = value; Raise(nameof(Price)); } }
            public string Broken => throw new System.InvalidOperationException("private detail");
            public string Note { get; set; } = "";
            public event PropertyChangedEventHandler? PropertyChanged;
            private void Raise(string name) => PropertyChanged?.Invoke(this, new(name));
        }
        public class PlainPanel : System.Windows.Controls.StackPanel { }
        public partial class Card : System.Windows.Controls.UserControl { }
        """;

    private static NativeFixture PrepareRange(string body, bool twoWay = true, bool report = false) =>
        NativeTestSchema.Prepare(body, dataType: "local:RangeModel", extraSource: RangeSource,
            implicitProperties: true, implicitExtensions: true, directBindings: true, directBindingsReport: report, directTwoWay: twoWay);

    [Fact]
    public void Changing_a_range_does_not_write_the_coerced_value_to_the_source()
    {
        var fixture = PrepareRange("""<Slider x:Name="Level" Maximum="{Bind Maximum}" Value="{Bind Value}" />""");
        fixture.AssertSuccess(2);
        Assert.DoesNotContain("__WXSG_Binding_", fixture.Result.PreparedXaml);
        RunOnSta(() =>
        {
            var (assembly, view) = LoadLiveView(fixture);
            dynamic model = Activator.CreateInstance(assembly.GetType("NativePrepareFixture.RangeModel", throwOnError: true)!)!;
            view.DataContext = (object)model;
            var slider = (Slider)view.FindName("Level");
            Assert.Equal(80, slider.Value);

            model.Maximum = 50d;
            Assert.Equal(50, slider.Value);
            Assert.Equal(80, (double)model.Value);
            model.Maximum = 100d;
            Assert.Equal(80, slider.Value);

            slider.SetCurrentValue(RangeBase.ValueProperty, 60d);
            Assert.Equal(60, (double)model.Value);
            slider.Maximum = 40;
            Assert.Equal(60, (double)model.Value);
            slider.SetCurrentValue(RangeBase.ValueProperty, 40d);
            slider.SetCurrentValue(RangeBase.ValueProperty, 30d);
            Assert.Equal(30, (double)model.Value);
        });
    }

    [Fact]
    public void Fallback_values_apply_before_the_first_data_context()
    {
        var fixture = PrepareRange("""<TextBlock x:Name="Note" Text="{Bind Note, FallbackValue='Nothing selected'}" />""");
        fixture.AssertSuccess(1);
        RunOnSta(() =>
        {
            var (assembly, view) = LoadLiveView(fixture);
            var note = (TextBlock)view.FindName("Note");
            Assert.Equal("Nothing selected", note.Text);
            view.DataContext = Activator.CreateInstance(assembly.GetType("NativePrepareFixture.RangeModel", throwOnError: true)!);
            Assert.Equal("", note.Text);
        });
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void A_debounced_edit_reaches_its_own_model_before_the_view_leaves_it(bool close)
    {
        var fixture = PrepareRange("""<TextBox x:Name="Editor" Text="{Bind Note, Debounce=60000}" />""");
        fixture.AssertSuccess(1);
        RunOnSta(() =>
        {
            var (assembly, view) = LoadLiveView(fixture);
            var type = assembly.GetType("NativePrepareFixture.RangeModel", throwOnError: true)!;
            dynamic first = Activator.CreateInstance(type)!;
            dynamic second = Activator.CreateInstance(type)!;
            view.DataContext = (object)first;
            var window = new Window { Content = view, Left = -10000, Top = -10000, ShowInTaskbar = false, ShowActivated = false };
            window.Show();
            PumpDispatcher(20);
            ((TextBox)view.FindName("Editor")).Text = "typed";
            Assert.Equal("", (string)first.Note);
            if (close) window.Close();
            else view.DataContext = (object)second;
            PumpDispatcher(20);
            Assert.Equal("typed", (string)first.Note);
            Assert.Equal("", (string)second.Note);
            window.Close();
        });
    }

    [Fact]
    public void Controls_show_the_value_the_source_kept()
    {
        var fixture = PrepareRange("""<CheckBox x:Name="Locked" IsChecked="{Bind Locked}" />""");
        fixture.AssertSuccess(1);
        RunOnSta(() =>
        {
            var (assembly, view) = LoadLiveView(fixture);
            view.DataContext = Activator.CreateInstance(assembly.GetType("NativePrepareFixture.RangeModel", throwOnError: true)!);
            var box = (CheckBox)view.FindName("Locked");
            box.SetCurrentValue(ToggleButton.IsCheckedProperty, false);
            Assert.True(box.IsChecked);
        });
    }

    [Fact]
    public void Expression_results_use_the_language_of_the_target()
    {
        var fixture = PrepareRange("""<TextBlock x:Name="Price" Text="{= Price + 1}" />""");
        fixture.AssertSuccess(1);
        Assert.DoesNotContain("MultiBinding", fixture.Result.GeneratedSource);
        RunOnSta(() =>
        {
            var (assembly, view) = LoadLiveView(fixture);
            view.Language = XmlLanguage.GetLanguage("de-DE");
            view.DataContext = Activator.CreateInstance(assembly.GetType("NativePrepareFixture.RangeModel", throwOnError: true)!);
            Assert.Equal("1235,5", ((TextBlock)view.FindName("Price")).Text);
        });
    }

    [Fact]
    public void A_failing_getter_is_traced_without_its_message()
    {
        var fixture = PrepareRange("""<TextBlock Text="{Bind Broken}" />""");
        fixture.AssertSuccess(1);
        // SDK projects define TRACE. TraceSource calls compile away without it.
        fixture = fixture with { Result = fixture.Result with { GeneratedSource = "#define TRACE\n" + fixture.Result.GeneratedSource } };
        RunOnSta(() =>
        {
            var (assembly, view) = LoadLiveView(fixture);
            var trace = new TraceLines();
            var source = PresentationTraceSources.DataBindingSource;
            var level = source.Switch.Level;
            source.Listeners.Add(trace);
            source.Switch.Level = SourceLevels.Error;
            try
            {
                view.DataContext = Activator.CreateInstance(assembly.GetType("NativePrepareFixture.RangeModel", throwOnError: true)!);
            }
            finally { source.Listeners.Remove(trace); source.Switch.Level = level; }
            Assert.Contains(trace.Lines, line => line.Contains("could not read Broken (InvalidOperationException)", StringComparison.Ordinal));
            Assert.DoesNotContain(trace.Lines, line => line.Contains("private detail", StringComparison.Ordinal));
        });
    }

    [Fact]
    public void Content_of_a_XAML_control_gets_no_generated_name()
    {
        var fixture = PrepareRange("""
            <StackPanel>
              <local:Card><TextBlock Text="{Bind Note}" /></local:Card>
              <local:PlainPanel><TextBlock Text="{Bind Note}" /></local:PlainPanel>
            </StackPanel>
            """, report: true);
        fixture.AssertSuccess(2);
        Assert.Equal(1, fixture.Result.PreparedXaml.Split("__tx_d").Length - 1);
        Assert.Contains(fixture.Result.Diagnostics, item => item.Id == "TX0241" && item.Message.Contains("own XAML namescope", StringComparison.Ordinal));
    }

    [Fact]
    public void Two_way_bindings_stay_with_WPF_until_the_app_opts_in()
    {
        var fixture = PrepareDirect(twoWay: false, body: """
            <StackPanel>
              <TextBlock Text="{Bind Title}" />
              <TextBox Text="{Bind Title}" />
              <ListBox ItemsSource="{Bind Customers}" SelectedItem="{Bind SelectedCustomer}" />
            </StackPanel>
            """);
        fixture.AssertSuccess(4);
        var report = fixture.Result.Diagnostics.Where(item => item.Id == "TX0241").ToArray();
        Assert.Contains("1/4", report[0].Message);
        Assert.Contains(report, item => item.Message.Contains("TypedXamlDirectTwoWayBindings", StringComparison.Ordinal));
        Assert.Contains(report, item => item.Message.Contains("same binding engine", StringComparison.Ordinal));
    }

    private static NativeFixture PrepareDirect(string body, bool twoWay) =>
        NativeTestSchema.Prepare(body, dataType: "local:DirectVm", extraSource: ModelSource, implicitProperties: true,
            implicitExtensions: true, directBindings: true, directBindingsReport: true, directTwoWay: twoWay);

    private sealed class TraceLines : TraceListener
    {
        internal List<string> Lines { get; } = new();
        public override void Write(string? message) { }
        public override void WriteLine(string? message) => Lines.Add(message ?? "");
    }
}
