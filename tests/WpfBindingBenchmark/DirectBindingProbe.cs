using System.ComponentModel;
using System.Diagnostics;
using System.Globalization;
using System.Text.Json;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Data;

namespace WpfBindingBenchmark;

internal static class DirectBindingProbe
{
    private const int UpdateTicks = 50_000;
    private const int RowInstantiations = 5_000;
    private static readonly BooleanToVisibilityConverter BoolToVis = new();

    internal static int Run()
    {
        // Warmup all three paths before measuring.
        MeasureUpdates("Stock", SetupStock, 1_000);
        MeasureUpdates("Typed2x", SetupTyped2x, 1_000);
        MeasureUpdates("Direct3x", SetupDirect3x, 1_000);
        MeasureInstantiation("Stock", SetupStock, 200);
        MeasureInstantiation("Typed2x", SetupTyped2x, 200);
        MeasureInstantiation("Direct3x", SetupDirect3x, 200);

        var updates = new[]
        {
            MeasureUpdates("Stock", SetupStock, UpdateTicks),
            MeasureUpdates("Typed2x", SetupTyped2x, UpdateTicks),
            MeasureUpdates("Direct3x", SetupDirect3x, UpdateTicks)
        };

        var rows = new[]
        {
            MeasureInstantiation("Stock", SetupStock, RowInstantiations),
            MeasureInstantiation("Typed2x", SetupTyped2x, RowInstantiations),
            MeasureInstantiation("Direct3x", SetupDirect3x, RowInstantiations)
        };

        var report = new
        {
            Runtime = System.Runtime.InteropServices.RuntimeInformation.FrameworkDescription,
            UpdateTicks,
            RowInstantiations,
            HighFrequencyUpdates = updates,
            RowInstantiation = rows
        };
        Console.WriteLine(JsonSerializer.Serialize(report, new JsonSerializerOptions { WriteIndented = true }));
        return 0;
    }

    private sealed record ProbeResult(string Strategy, double ElapsedMs, long AllocatedBytes, double BytesPerOp);

    private sealed record BoundCard(TelemetryModel Model, TextBlock Title, ProgressBar Bar, Border Badge, Button Action, Action Detach);

    private static ProbeResult MeasureUpdates(string name, Func<TelemetryModel, BoundCard> factory, int ticks)
    {
        var model = new TelemetryModel();
        var card = factory(model);
        GC.Collect();
        GC.WaitForPendingFinalizers();
        GC.Collect();

        var allocBefore = GC.GetAllocatedBytesForCurrentThread();
        var sw = Stopwatch.StartNew();
        for (var i = 0; i < ticks; i++)
        {
            model.Name = (i & 1) == 0 ? "ROV-04" : "ROV-07";
            model.Progress = i % 100;
            model.IsActive = (i & 1) == 0;
            model.CanRun = (i & 3) != 0;
        }
        sw.Stop();
        var alloc = GC.GetAllocatedBytesForCurrentThread() - allocBefore;
        if (card.Title.Text != model.Name || Math.Abs(card.Bar.Value - model.Progress) > 0.001)
            throw new InvalidOperationException($"{name} binding did not synchronize final state.");
        card.Detach();
        return new ProbeResult(name, Math.Round(sw.Elapsed.TotalMilliseconds, 2), alloc, Math.Round(alloc / (double)ticks, 1));
    }

    private static ProbeResult MeasureInstantiation(string name, Func<TelemetryModel, BoundCard> factory, int count)
    {
        var model = new TelemetryModel { Name = "ROV-04", Progress = 42.5, IsActive = true, CanRun = true };
        GC.Collect();
        GC.WaitForPendingFinalizers();
        GC.Collect();

        var allocBefore = GC.GetAllocatedBytesForCurrentThread();
        var sw = Stopwatch.StartNew();
        for (var i = 0; i < count; i++)
        {
            var card = factory(model);
            if (card.Title.Text != "ROV-04")
                throw new InvalidOperationException($"{name} did not bind initial text.");
            card.Detach();
        }
        sw.Stop();
        var alloc = GC.GetAllocatedBytesForCurrentThread() - allocBefore;
        return new ProbeResult(name, Math.Round(sw.Elapsed.TotalMilliseconds, 2), alloc, Math.Round(alloc / (double)count, 1));
    }

    private static BoundCard SetupStock(TelemetryModel model)
    {
        var title = new TextBlock();
        var bar = new ProgressBar();
        var badge = new Border();
        var action = new Button();
        title.SetBinding(TextBlock.TextProperty, new Binding(nameof(TelemetryModel.Name)) { Source = model, Mode = BindingMode.OneWay });
        bar.SetBinding(ProgressBar.ValueProperty, new Binding(nameof(TelemetryModel.Progress)) { Source = model, Mode = BindingMode.OneWay });
        badge.SetBinding(UIElement.VisibilityProperty, new Binding(nameof(TelemetryModel.IsActive)) { Source = model, Mode = BindingMode.OneWay, Converter = BoolToVis });
        action.SetBinding(UIElement.IsEnabledProperty, new Binding(nameof(TelemetryModel.CanRun)) { Source = model, Mode = BindingMode.OneWay });
        return new BoundCard(model, title, bar, badge, action, () =>
        {
            BindingOperations.ClearAllBindings(title);
            BindingOperations.ClearAllBindings(bar);
            BindingOperations.ClearAllBindings(badge);
            BindingOperations.ClearAllBindings(action);
        });
    }

    private static readonly PropertyDescriptor NameAccessor = new DirectAccessor<TelemetryModel, string>(nameof(TelemetryModel.Name), m => m.Name);
    private static readonly PropertyDescriptor ProgressAccessor = new DirectAccessor<TelemetryModel, double>(nameof(TelemetryModel.Progress), m => m.Progress);
    private static readonly PropertyDescriptor IsActiveAccessor = new DirectAccessor<TelemetryModel, bool>(nameof(TelemetryModel.IsActive), m => m.IsActive);
    private static readonly PropertyDescriptor CanRunAccessor = new DirectAccessor<TelemetryModel, bool>(nameof(TelemetryModel.CanRun), m => m.CanRun);

    private static BoundCard SetupTyped2x(TelemetryModel model)
    {
        var title = new TextBlock();
        var bar = new ProgressBar();
        var badge = new Border();
        var action = new Button();
        title.SetBinding(TextBlock.TextProperty, new Binding { Source = model, Path = new PropertyPath("(0)", NameAccessor), Mode = BindingMode.OneWay });
        bar.SetBinding(ProgressBar.ValueProperty, new Binding { Source = model, Path = new PropertyPath("(0)", ProgressAccessor), Mode = BindingMode.OneWay });
        badge.SetBinding(UIElement.VisibilityProperty, new Binding { Source = model, Path = new PropertyPath("(0)", IsActiveAccessor), Mode = BindingMode.OneWay, Converter = BoolToVis });
        action.SetBinding(UIElement.IsEnabledProperty, new Binding { Source = model, Path = new PropertyPath("(0)", CanRunAccessor), Mode = BindingMode.OneWay });
        return new BoundCard(model, title, bar, badge, action, () =>
        {
            BindingOperations.ClearAllBindings(title);
            BindingOperations.ClearAllBindings(bar);
            BindingOperations.ClearAllBindings(badge);
            BindingOperations.ClearAllBindings(action);
        });
    }

    // Prototype of what Typed XAML 3.0 Direct Zero-Boxing Bindings would generate.
    private static BoundCard SetupDirect3x(TelemetryModel model)
    {
        var title = new TextBlock { Text = model.Name };
        var bar = new ProgressBar { Value = model.Progress };
        var badge = new Border { Visibility = model.IsActive ? Visibility.Visible : Visibility.Collapsed };
        var action = new Button { IsEnabled = model.CanRun };

        PropertyChangedEventHandler handler = (_, e) =>
        {
            switch (e.PropertyName)
            {
                case nameof(TelemetryModel.Name):
                    title.Text = model.Name;
                    break;
                case nameof(TelemetryModel.Progress):
                    bar.Value = model.Progress;
                    break;
                case nameof(TelemetryModel.IsActive):
                    badge.Visibility = model.IsActive ? Visibility.Visible : Visibility.Collapsed;
                    break;
                case nameof(TelemetryModel.CanRun):
                    action.IsEnabled = model.CanRun;
                    break;
                case null or "":
                    title.Text = model.Name;
                    bar.Value = model.Progress;
                    badge.Visibility = model.IsActive ? Visibility.Visible : Visibility.Collapsed;
                    action.IsEnabled = model.CanRun;
                    break;
            }
        };
        model.PropertyChanged += handler;
        return new BoundCard(model, title, bar, badge, action, () => model.PropertyChanged -= handler);
    }

    private sealed class DirectAccessor<TSource, TValue>(string name, Func<TSource, TValue> getter) : PropertyDescriptor(name, null)
    {
        public override Type ComponentType => typeof(TSource);
        public override bool IsReadOnly => true;
        public override Type PropertyType => typeof(TValue);
        public override bool CanResetValue(object component) => false;
        public override object? GetValue(object? component) => component is TSource typed ? getter(typed) : null;
        public override void ResetValue(object component) { }
        public override void SetValue(object? component, object? value) { }
        public override bool ShouldSerializeValue(object component) => false;
    }

    private sealed class TelemetryModel : INotifyPropertyChanged
    {
        private static readonly PropertyChangedEventArgs NameArgs = new(nameof(Name));
        private static readonly PropertyChangedEventArgs ProgressArgs = new(nameof(Progress));
        private static readonly PropertyChangedEventArgs IsActiveArgs = new(nameof(IsActive));
        private static readonly PropertyChangedEventArgs CanRunArgs = new(nameof(CanRun));

        private string name = string.Empty;
        private double progress;
        private bool isActive;
        private bool canRun;

        public string Name
        {
            get => name;
            set { if (name != value) { name = value; PropertyChanged?.Invoke(this, NameArgs); } }
        }

        public double Progress
        {
            get => progress;
            set { if (progress != value) { progress = value; PropertyChanged?.Invoke(this, ProgressArgs); } }
        }

        public bool IsActive
        {
            get => isActive;
            set { if (isActive != value) { isActive = value; PropertyChanged?.Invoke(this, IsActiveArgs); } }
        }

        public bool CanRun
        {
            get => canRun;
            set { if (canRun != value) { canRun = value; PropertyChanged?.Invoke(this, CanRunArgs); } }
        }

        public event PropertyChangedEventHandler? PropertyChanged;
    }
}
