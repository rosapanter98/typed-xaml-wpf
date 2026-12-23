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
    [InlineData(true, "typed")]
    [InlineData(false, "")]
    [InlineData(null, "")]
    public void A_cancelled_dialog_discards_a_debounced_edit(bool? result, string expected)
    {
        var fixture = PrepareRange("""<TextBox x:Name="Editor" Text="{Bind Note, Debounce=60000}" />""");
        fixture.AssertSuccess(1);
        RunOnSta(() =>
        {
            var (assembly, view) = LoadLiveView(fixture);
            dynamic model = Activator.CreateInstance(assembly.GetType("NativePrepareFixture.RangeModel", throwOnError: true)!)!;
            view.DataContext = (object)model;
            var window = new Window { Content = view, Left = -10000, Top = -10000, ShowInTaskbar = false, ShowActivated = false };
            window.ContentRendered += (_, _) =>
            {
                ((TextBox)view.FindName("Editor")).Text = "typed";
                if (result is { } value) window.DialogResult = value;
                else window.Close();
            };
            window.ShowDialog();
            PumpDispatcher(20);
            Assert.Equal(expected, (string)model.Note);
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

    private const string EdgeSource = """
        using System.Collections.ObjectModel;
        using System.ComponentModel;
        using System.Windows;
        namespace NativePrepareFixture;
        public abstract class Notifier : INotifyPropertyChanged
        {
            public event PropertyChangedEventHandler? PropertyChanged;
            protected void Raise(string name) => PropertyChanged?.Invoke(this, new(name));
        }
        public abstract class Contact : Notifier { public string Name { get; set; } = ""; }
        public sealed class EdgeModel : Notifier
        {
            private string? title = "first", query = "", choice = "b";
            private System.Windows.Media.FontFamily? font = new("Arial");
            public string? Title { get => title; set { title = value; Raise(nameof(Title)); } }
            public string? Query { get => query; set { query = value; Raise(nameof(Query)); } }
            public string? Choice { get => choice; set { choice = value; Raise(nameof(Choice)); } }
            public System.Windows.Media.FontFamily? Font { get => font; set { font = value; Raise(nameof(Font)); } }
            public bool Flag { get; set; }
            public int Index { get; set; }
            public Contact? Person { get; set; }
            public ObservableCollection<string> Names { get; } = ["a", "b"];
        }
        public class Tile : System.Windows.Controls.Control
        {
            public static readonly DependencyProperty LabelProperty = DependencyProperty.Register("Label", typeof(string), typeof(Tile), new PropertyMetadata("default"));
            public string? Label { get => (string?)GetValue(LabelProperty); set => SetValue(LabelProperty, value); }
        }
        """;

    private static NativeFixture PrepareEdge(string body, bool report = false) =>
        NativeTestSchema.Prepare(body, dataType: "local:EdgeModel", extraSource: EdgeSource,
            implicitProperties: true, implicitExtensions: true, directBindings: true, directBindingsReport: report, directTwoWay: true);

    [Fact]
    public void Null_reaches_a_target_as_WPF_would_deliver_it()
    {
        var fixture = PrepareEdge("""
            <StackPanel><TextBlock x:Name="Text" FontFamily="{Bind Font}" /><local:Tile x:Name="Tile" Label="{Bind Title, Mode=OneWay}" /></StackPanel>
            """);
        fixture.AssertSuccess(2);
        RunOnSta(() =>
        {
            var (assembly, view) = LoadLiveView(fixture);
            dynamic model = Activator.CreateInstance(assembly.GetType("NativePrepareFixture.EdgeModel", throwOnError: true)!)!;
            view.DataContext = (object)model;
            var text = (TextBlock)view.FindName("Text");
            dynamic tile = view.FindName("Tile");
            Assert.Equal("Arial", text.FontFamily.Source);
            Assert.Equal("first", (string)tile.Label);
            // FontFamily does not accept null. WPF falls back to the default value.
            model.Font = null;
            model.Title = null;
            Assert.NotNull(text.FontFamily);
            Assert.NotEqual("Arial", text.FontFamily.Source);
            Assert.Null((string?)tile.Label);
        });
    }

    [Fact]
    public void Saving_a_pending_edit_can_replace_the_model()
    {
        var fixture = PrepareEdge("""<TextBox x:Name="Editor" Text="{Bind Query, Debounce=60000}" />""");
        fixture.AssertSuccess(1);
        RunOnSta(() =>
        {
            var (assembly, view) = LoadLiveView(fixture);
            var type = assembly.GetType("NativePrepareFixture.EdgeModel", throwOnError: true)!;
            dynamic Create(string query) { dynamic model = Activator.CreateInstance(type)!; model.Query = query; return model; }
            var first = Create("first");
            var second = Create("second");
            var third = Create("third");
            view.DataContext = (object)first;
            ((System.ComponentModel.INotifyPropertyChanged)first).PropertyChanged += (_, _) => view.DataContext = (object)third;
            var editor = (TextBox)view.FindName("Editor");
            editor.Text = "typed";
            view.DataContext = (object)second;
            Assert.Equal("typed", (string)first.Query);
            Assert.Same((object)third, view.DataContext);
            Assert.Equal("third", editor.Text);
        });
    }

    [Theory]
    [InlineData("""ItemsSource="{Bind Names}" SelectedItem="{Bind Choice}" """)]
    [InlineData("""SelectedItem="{Bind Choice}" ItemsSource="{Bind Names}" """)]
    public void ItemsSource_reports_why_selection_needs_Wpf(string attributes)
    {
        var fixture = PrepareEdge($"""<ListBox {attributes} SelectionChanged="OnChanged" />""", report: true);
        Assert.Contains(fixture.Result.Diagnostics, item => item.Id == "TX0241" &&
            item.Message.Contains("[selection-pair]", StringComparison.Ordinal) &&
            item.Message.Contains("SelectionChanged handler", StringComparison.Ordinal));
    }

    [Fact]
    public void ItemsSource_respects_only_selection_styles_compatible_with_each_control()
    {
        var fixture = PrepareEdge("""
            <StackPanel>
              <StackPanel.Resources>
                <Style x:Key="Status" TargetType="TextBlock">
                  <Setter Property="Text" Value="{Binding Query}" />
                </Style>
                <Style TargetType="{x:Type ComboBox}">
                  <Setter Property="SelectedItem" Value="{Binding Choice}" />
                </Style>
              </StackPanel.Resources>
              <ListBox x:Name="Rows" ItemsSource="{Bind Names}" />
              <ComboBox x:Name="Picker" ItemsSource="{Bind Names}" />
            </StackPanel>
            """);
        fixture.AssertSuccess(2);
        RunOnSta(() =>
        {
            var (assembly, view) = LoadLiveView(fixture);
            var type = assembly.GetType("NativePrepareFixture.EdgeModel", throwOnError: true)!;
            var list = (ListBox)view.FindName("Rows");
            var picker = (ComboBox)view.FindName("Picker");
            Assert.Null(list.GetBindingExpression(ItemsControl.ItemsSourceProperty));
            Assert.NotNull(picker.GetBindingExpression(ItemsControl.ItemsSourceProperty));
            for (var i = 0; i < 2; i++)
            {
                dynamic model = Activator.CreateInstance(type)!;
                view.DataContext = (object)model;
                PumpDispatcher(5);
                Assert.Same((object)model.Names, list.ItemsSource);
                Assert.Same((object)model.Names, picker.ItemsSource);
            }
        });
    }

    [Theory]
    [InlineData("""<ComboBox IsEditable="True" ItemsSource="{Bind Names}" Text="{Bind Choice, Mode=TwoWay}" />""", "selection element")]
    [InlineData("""<ListBox ItemsSource="{Bind Names}"><ListBox.SelectedItem><Binding Path="Choice" /></ListBox.SelectedItem></ListBox>""", "selection element")]
    [InlineData("""<ListBox ItemsSource="{Bind Names}"><ListBox.Style><Style TargetType="ListBox"><Setter Property="SelectedItem" Value="{Binding Choice}" /></Style></ListBox.Style></ListBox>""", "selection element")]
    [InlineData("""<TextBox Text="{Bind Query, UpdateSourceTrigger=PropertyChanged}" TextChanged="OnChanged" />""", "TextChanged handler")]
    [InlineData("""<CheckBox IsChecked="{Bind Flag}" Unchecked="OnChanged" />""", "Unchecked handler")]
    [InlineData("""<TextBox Text="{Bind Person.Name}" />""", "abstract type or interface")]
    public void WPF_keeps_bindings_whose_order_or_errors_depend_on_it(string markup, string reason)
    {
        var fixture = PrepareEdge(markup, report: true);
        Assert.Contains(fixture.Result.Diagnostics, item => item.Id == "TX0241" && item.Message.Contains(reason, StringComparison.Ordinal));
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
