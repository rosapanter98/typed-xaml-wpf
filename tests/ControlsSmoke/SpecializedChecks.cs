using System.Collections.ObjectModel;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using System.Windows.Data;
using System.Windows.Input;
using System.Windows.Media;
using System.Windows.Threading;
using TypedXaml.Wpf.Controls;

namespace ControlsSmoke;

internal static class SpecializedChecks
{
    internal static async Task Run()
    {
        var date = new DateTimePicker { Value = new DateTime(2024, 2, 29, 14, 30, 5, DateTimeKind.Utc) };
        var duration = new TimeSpanBox();
        var mask = new MaskedTextBox { Mask = "000-000" };
        var range = new RangeSlider { LowerValue = 20, UpperValue = 80 };
        var color = new ColorPicker();
        var values = new ObservableCollection<string> { "Tablet", "Level" };
        var collection = new CollectionEditor { ItemsSource = values };
        var panel = new StackPanel
        {
            Width = 320, Margin = new Thickness(18), Background = Brushes.White,
            Children = { date, duration, mask, range, color, collection }
        };
        var window = new Window { Content = panel, ShowInTaskbar = false, SizeToContent = SizeToContent.WidthAndHeight };
        try
        {
            window.Show();
            await Dispatcher.Yield(DispatcherPriority.ApplicationIdle);
            var calendar = Part<DatePicker>(date, "PART_Date");
            var clock = Part<TextBox>(date, "PART_Time");
            await CheckDateThemes(date, calendar);
            calendar.SelectedDate = new DateTime(2025, 1, 12);
            Require(date.Value == new DateTime(2025, 1, 12, 14, 30, 5) && date.Value.Value.Kind == DateTimeKind.Utc,
                "calendar preserves time and kind");
            clock.Text = "17:35";
            Press(clock, Key.Enter);
            Require(date.Value?.TimeOfDay == new TimeSpan(17, 35, 0), "time commit");
            clock.Text = "38:10";
            Press(clock, Key.Enter);
            Require(clock.Text == "17:35:00", "invalid time reverts");
            calendar.SelectedDate = null;
            Require(date.Value == null && clock.Text == "" && !clock.IsEnabled, "clear date");

            var source = new DurationRecord();
            duration.SetBinding(TimeSpanBox.ValueProperty, new Binding(nameof(DurationRecord.Duration)) { Source = source });
            duration.Text = "1.01:15:00";
            Press(duration, Key.Enter);
            Press(duration, Key.Up);
            Require(source.Duration == new TimeSpan(1, 1, 16, 0) &&
                    BindingOperations.IsDataBound(duration, TimeSpanBox.ValueProperty), "duration bind and step");
            duration.Text = "oops";
            Press(duration, Key.Escape);
            Require(duration.Text == "1.01:16:00", "duration revert");

            foreach (char digit in "123456")
            {
                mask.SelectedText = digit.ToString();
                mask.Select(mask.SelectionStart + mask.SelectionLength, 0);
            }
            Require(mask.Text == "123-456" && mask.CaretIndex == 7, "typing continues after an inserted literal");
            mask.Clear();
            mask.Text = "123456";
            Require(mask.IsComplete && mask.Text == "123-456", "mask inserts separator");
            mask.SelectAll();
            mask.SelectedText = "1x";
            Require(mask.Text == "123-456", "bad character rejected");
            mask.Text = "12";
            Require(!mask.IsComplete && mask.Text == "12", "incomplete is distinct from invalid");

            CheckPartBindings();

            var span = new SpanRecord();
            range.SetBinding(RangeSlider.LowerValueProperty, new Binding(nameof(SpanRecord.Lower)) { Source = span });
            range.SetBinding(RangeSlider.UpperValueProperty, new Binding(nameof(SpanRecord.Upper)) { Source = span });
            var lower = Part<Slider>(range, "PART_Lower");
            var upper = Part<Slider>(range, "PART_Upper");
            lower.Value = 94;
            Require(span.Lower == 80 && lower.Value == 80 && range.LowerValue == range.UpperValue, "lower thumb stops at upper");
            upper.Value = 10;
            Require(upper.Value == 80 && range.UpperValue == 80, "upper thumb stops at lower");
            range.Maximum = 65;
            Require(range.LowerValue == 65 && range.UpperValue == 65, "range follows maximum");
            range.Minimum = 75;
            Require(range.LowerValue == 75 && range.UpperValue == 75 && range.Maximum == 75, "range follows minimum");

            var hex = Part<TextBox>(color, "PART_Hex");
            hex.Text = "#80304475";
            Press(hex, Key.Enter);
            Require(color.SelectedColor == Color.FromArgb(128, 48, 68, 117), "ARGB commit");
            var palette = Part<ListBox>(color, "PART_Palette");
            palette.SelectedIndex = 0;
            Require(hex.Text == "#1A2A3E" && color.SelectedColor == (Color)palette.SelectedItem, "swatch updates value");
            hex.Text = "#zzzzzz";
            Press(hex, Key.Enter);
            Require(hex.Text == "#1A2A3E", "invalid hex rejected");

            var list = Part<ListBox>(collection, "PART_Items");
            var input = Part<TextBox>(collection, "PART_Text");
            Click(collection, "PART_Down");
            Require(values.SequenceEqual(["Level", "Tablet"]) && list.SelectedIndex == 1, "move entry");
            Click(collection, "PART_Add");
            input.Text = "Probe";
            Press(input, Key.Enter);
            Require(values.SequenceEqual(["Level", "Tablet", "Probe"]), "add and edit entry");
            Click(collection, "PART_Remove");
            Require(values.SequenceEqual(["Level", "Tablet"]), "remove entry");
            int retiredUpdates = 0;
            var originalView = (System.Collections.Specialized.INotifyCollectionChanged)list.ItemsSource;
            originalView.CollectionChanged += (_, _) => retiredUpdates++;
            var template = collection.Template;
            var remove = Part<ButtonBase>(collection, "PART_Remove");
            list.SelectedIndex = 1;
            collection.Template = null;
            remove.RaiseEvent(new RoutedEventArgs(ButtonBase.ClickEvent));
            Require(values.Count == 2, "detached remove button ignored");
            collection.Template = template;
            collection.ApplyTemplate();
            list = Part<ListBox>(collection, "PART_Items");
            input = Part<TextBox>(collection, "PART_Text");
            Require(list.SelectedIndex == 1 && input.Text == "Tablet", "retemplate restores selected string");
            list.SelectedIndex = 0;
            collection.Template = null;
            collection.Template = template;
            collection.ApplyTemplate();
            input = Part<TextBox>(collection, "PART_Text");
            Require(input.Text == "Level", "retemplate hydrates the first row");
            Press(input, Key.Enter);
            Require(values[0] == "Level", "retemplate cannot commit a spurious empty string");
            var activeView = (System.Collections.Specialized.INotifyCollectionChanged)Part<ListBox>(collection, "PART_Items").ItemsSource;
            activeView.CollectionChanged += (_, _) => retiredUpdates++;
            collection.ItemsSource = Array.AsReadOnly(new[] { "Read only" });
            values.Add("Retired source");
            Require(retiredUpdates == 0, "Retired views must unsubscribe on retemplate and source changes");
            Require(input.IsReadOnly && !Part<ButtonBase>(collection, "PART_Add").IsEnabled, "read-only collection");

            int retiredPendingEvents = 0;
            date.PendingChanged += (_, _) => retiredPendingEvents++;
            var retiredDateInput = Part<DatePickerTextBox>(calendar, "PART_TextBox");
            date.Template = null;
            calendar.SelectedDate = DateTime.Today;
            retiredDateInput.Text = "nonsense";
            Require(date.Value == null && retiredPendingEvents == 0, "detached date and pending input ignored");
            color.Template = null;
            palette.SelectedIndex = 1;
            Require(color.SelectedColor == Color.FromRgb(26, 42, 62), "detached palette ignored");
            range.Maximum = 100;
            range.Template = null;
            var last = range.UpperValue;
            upper.Value = 90;
            Require(range.UpperValue == last, "detached thumb ignored");
        }
        finally { window.Close(); }
    }

    private static void CheckPartBindings()
    {
        var number = new NumberBox { Value = 2 };
        var range = new RangeSlider();
        var color = new ColorPicker();
        foreach (Control control in new Control[] { number, range, color })
        {
            control.BeginInit();
            control.EndInit();
            control.ApplyTemplate();
        }

        var input = Part<TextBox>(number, "PART_Input");
        var lower = Part<Slider>(range, "PART_Lower");
        var palette = Part<ListBox>(color, "PART_Palette");
        input.SetBinding(TextBox.TextProperty, new Binding(nameof(NumberBox.Value)) { Source = number, Mode = BindingMode.OneWay });
        lower.SetBinding(Slider.MinimumProperty, new Binding(nameof(RangeSlider.Minimum)) { Source = range });
        palette.SetBinding(ItemsControl.ItemsSourceProperty, new Binding(nameof(ColorPicker.Palette)) { Source = color });

        number.Value = 7;
        range.UpperValue = 75;
        color.SelectedColor = Colors.Red;
        Require(input.Text == "7" && BindingOperations.IsDataBound(input, TextBox.TextProperty), "number keeps the template text binding");
        Require(BindingOperations.IsDataBound(lower, Slider.MinimumProperty), "range keeps the template minimum binding");
        Require(BindingOperations.IsDataBound(palette, ItemsControl.ItemsSourceProperty), "color keeps the template palette binding");
    }

    private static async Task CheckDateThemes(DateTimePicker owner, DatePicker date)
    {
        var theme = new Theme { Accent = Colors.Yellow };
        owner.Resources.MergedDictionaries.Add(theme);
        foreach (var mode in new[] { PaletteMode.Dark, PaletteMode.Light })
        {
            theme.Mode = mode;
            var edit = Part<DatePickerTextBox>(date, "PART_TextBox");
            edit.Focus();
            await Dispatcher.Yield(DispatcherPriority.ApplicationIdle);
            var frame = Part<Border>(date, "Frame");
            Require(edit.Background is SolidColorBrush { Color.A: 0 } && edit.Foreground == theme["Tx.Text"] &&
                    frame.Background == theme["Tx.Surface"] && frame.BorderBrush == theme["Tx.Focus"],
                $"date contrast and keyboard focus in {mode}");
            Click(date, "PART_Button");
            await Dispatcher.Yield(DispatcherPriority.ApplicationIdle);
            var popup = Part<Popup>(date, "PART_Popup");
            var calendar = (Calendar)popup.Child;
            Require(popup.IsOpen && calendar.Background == theme["Tx.Surface"] && calendar.Foreground == theme["Tx.Text"],
                $"calendar palette in {mode}");
            var page = Part<CalendarItem>(calendar, "PART_CalendarItem");
            Click(page, "PART_HeaderButton");
            await Dispatcher.Yield(DispatcherPriority.ApplicationIdle);
            Require(calendar.DisplayMode == CalendarMode.Year && Part<Grid>(page, "PART_YearView").IsVisible,
                "calendar month chooser");
            calendar.DisplayMode = CalendarMode.Month;
            date.IsDropDownOpen = false;
            await Dispatcher.Yield(DispatcherPriority.ApplicationIdle);
        }
    }

    private static T Part<T>(Control owner, string name) where T : FrameworkElement =>
        owner.Template?.FindName(name, owner) as T ?? throw new InvalidOperationException($"Missing {owner.GetType().Name}.{name}.");

    private static void Click(Control owner, string name) =>
        Part<ButtonBase>(owner, name).RaiseEvent(new RoutedEventArgs(ButtonBase.ClickEvent));

    private static void Press(UIElement target, Key key) =>
        target.RaiseEvent(new KeyEventArgs(Keyboard.PrimaryDevice, PresentationSource.FromVisual(target)!, 0, key)
            { RoutedEvent = Keyboard.PreviewKeyDownEvent });

    private static void Require(bool result, string message)
    {
        if (!result) throw new InvalidOperationException("Specialized controls: " + message);
    }

    private sealed class SpanRecord
    {
        public double Lower { get; set; } = 20;
        public double Upper { get; set; } = 80;
    }

    private sealed class DurationRecord
    {
        public TimeSpan? Duration { get; set; }
    }
}
