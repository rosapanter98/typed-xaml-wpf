#if CONDITIONAL_EXPRESSIONS
using System.ComponentModel;
using System.Diagnostics;
using System.Globalization;
using System.IO;
using System.Runtime.InteropServices;
using System.Text.Json;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Data;
using System.Windows.Input;
using System.Windows.Threading;

namespace WpfBindingBenchmark;

public partial class ConditionalCard : StackPanel
{
    public ConditionalCard() => InitializeComponent();
}

internal static class ConditionalExpressionProbe
{
    private const int Updates = 100_000;
    // Three grid warm-ups are too short here. Let tiered compilation settle
    // before recording these much shorter notification loops.
    private const int Warmup = 25;
    private enum Change { Latest, Frozen, Switch, And, Or, Primary, NestedSwitch }

    private sealed record Targets(StackPanel Host, TextBlock Display, TextBlock Conjunction,
        TextBlock Disjunction, TextBlock NestedDisplay);

    // Compare the same four outputs on the same model. Stock WPF caches
    // unchanged inputs in a MultiBinding, so its getter counts differ.
    private static Targets CreateTargets(bool stock)
    {
        if (!stock)
        {
            var view = new ConditionalCard();
            return new(view, view.Display, view.Conjunction, view.Disjunction, view.NestedDisplay);
        }

        var host = new StackPanel();
        return new(host,
            Add(static v => ((int)v[(bool)v[0] ? 1 : 2]).ToString(CultureInfo.InvariantCulture),
                nameof(ConditionalReading.IsLive), nameof(ConditionalReading.Latest), nameof(ConditionalReading.Frozen)),
            Add(static v => ((bool)v[0] && (bool)v[1]).ToString(),
                nameof(ConditionalReading.CanRefresh), nameof(ConditionalReading.HasLatest)),
            Add(static v => ((bool)v[0] || (bool)v[1]).ToString(),
                nameof(ConditionalReading.CanRefresh), nameof(ConditionalReading.HasFrozen)),
            Add(static v => ((bool)v[0] ? (int)v[(bool)v[1] ? 2 : 3] : -1).ToString(CultureInfo.InvariantCulture),
                nameof(ConditionalReading.Connected), nameof(ConditionalReading.UsePrimary),
                nameof(ConditionalReading.Primary), nameof(ConditionalReading.Backup)));

        TextBlock Add(Func<object[], string> format, params string[] properties)
        {
            var text = new TextBlock();
            var binding = new MultiBinding { Mode = BindingMode.OneWay, Converter = new FormatValues(format) };
            foreach (var property in properties) binding.Bindings.Add(new Binding(property));
            text.SetBinding(TextBlock.TextProperty, binding);
            host.Children.Add(text);
            return text;
        }
    }

    private sealed class FormatValues(Func<object[], string> format) : IMultiValueConverter
    {
        public object Convert(object[] values, Type targetType, object parameter, CultureInfo culture)
        {
            foreach (var value in values)
                if (value == DependencyProperty.UnsetValue) return DependencyProperty.UnsetValue;
            return format(values);
        }

        public object[] ConvertBack(object value, Type[] targetTypes, object parameter, CultureInfo culture) =>
            throw new NotSupportedException();
    }

    internal static int Run(int repetitions, string path, bool stock)
    {
        var focus = Keyboard.FocusedElement;
        var card = CreateTargets(stock);
        var cases = new (string Name, bool Live, Change Change)[]
        {
            ("ActiveLatest", true, Change.Latest),
            ("InactiveLatest", false, Change.Latest),
            ("ActiveFrozen", false, Change.Frozen),
            ("InactiveFrozen", true, Change.Frozen),
            ("Switch", false, Change.Switch),
            ("ActiveAnd", true, Change.And),
            ("InactiveAnd", false, Change.And),
            ("ActiveOr", false, Change.Or),
            ("InactiveOr", true, Change.Or),
            ("ActiveNested", true, Change.Primary),
            ("InactiveNested", false, Change.Primary),
            ("NestedSwitch", false, Change.NestedSwitch)
        };
        var measurements = new List<object>();
        for (int round = 1 - Warmup; round <= repetitions; round++)
        {
            // Rotate the first workload so the same case doesn't always follow a warm-up.
            for (int i = 0; i < cases.Length; i++)
            {
                var (name, live, change) = cases[(i + round + Warmup - 1) % cases.Length];
                var result = Measure(card, name, live, change, round, stock);
                if (round > 0) measurements.Add(result);
            }
        }

        if (Keyboard.FocusedElement != focus || PresentationSource.FromVisual(card.Host) is not null)
            throw new InvalidOperationException("The conditional expression probe must stay detached.");
        using var output = File.Open(path, FileMode.CreateNew);
        JsonSerializer.Serialize(output, new
        {
            Runtime = RuntimeInformation.FrameworkDescription,
            Architecture = RuntimeInformation.ProcessArchitecture.ToString(),
            Updates, Warmup, StockMultiBinding = stock, Measurements = measurements
        }, new JsonSerializerOptions { WriteIndented = true });
        return 0;
    }

    private static object Measure(Targets card, string workload, bool live, Change change, int round, bool stock)
    {
        var model = new ConditionalReading { IsLive = live, CanRefresh = live, UsePrimary = live };
        card.Host.DataContext = model;
        card.Host.Dispatcher.Invoke(static () => { }, DispatcherPriority.ContextIdle);
        foreach (var text in new[] { card.Display, card.Conjunction, card.Disjunction, card.NestedDisplay })
        {
            var expression = BindingOperations.GetBindingExpressionBase(text, TextBlock.TextProperty);
            if (stock ? expression is not MultiBindingExpression : expression is not null)
                throw new InvalidOperationException("Unexpected conditional expression engine.");
        }
        Check();
        model.PredicateReads = model.InnerReads = model.LatestReads = model.FrozenReads = 0;

        // Split at an odd step to check both displayed values in the switching case.
        const int split = Updates / 2 + 1;
        long bytes = 0;
        double milliseconds = 0;
        MeasureRange(0, split);
        MeasureRange(split, Updates);
        var result = new
        {
            Workload = workload, Repetition = round, Milliseconds = milliseconds, AllocatedBytes = bytes,
            model.PredicateReads, model.InnerReads, model.LatestReads, model.FrozenReads
        };
        // An inactive branch must reveal its newest value when it becomes active.
        if (change is Change.And or Change.Or)
        {
            model.HasLatest = model.HasFrozen = true;
            model.CanRefresh = !live;
        }
        else if (change is Change.Primary or Change.NestedSwitch)
        {
            model.UsePrimary = !live;
            Check();
            model.Connected = false;
            Check();
            model.Connected = true;
        }
        else model.IsLive = !model.IsLive;
        Check();
        card.Host.DataContext = null;
        return result;

        void MeasureRange(int first, int end)
        {
            // Time synchronous UI-thread notifications only. Use integers outside
            // the small-number string cache so repeated formatting is visible.
            long before = GC.GetAllocatedBytesForCurrentThread();
            long start = Stopwatch.GetTimestamp();
            switch (change)
            {
                case Change.Latest:
                    for (int i = first; i < end; i++) model.Latest = 10_000 + i;
                    break;
                case Change.Frozen:
                    for (int i = first; i < end; i++) model.Frozen = 10_000 + i;
                    break;
                case Change.Switch:
                    for (int i = first; i < end; i++) model.IsLive = (i & 1) == 0;
                    break;
                case Change.And:
                    for (int i = first; i < end; i++) model.HasLatest = (i & 1) == 0;
                    break;
                case Change.Or:
                    for (int i = first; i < end; i++) model.HasFrozen = (i & 1) == 0;
                    break;
                case Change.Primary:
                    for (int i = first; i < end; i++) model.Primary = 10_000 + i;
                    break;
                case Change.NestedSwitch:
                    for (int i = first; i < end; i++) model.UsePrimary = (i & 1) == 0;
                    break;
            }
            milliseconds += Stopwatch.GetElapsedTime(start).TotalMilliseconds;
            bytes += GC.GetAllocatedBytesForCurrentThread() - before;
            Check();
        }

        void Check()
        {
            string expected = model.Expected.ToString(CultureInfo.InvariantCulture);
            if (card.Display.Text != expected)
                throw new InvalidOperationException($"{workload}: displayed '{card.Display.Text}', expected '{expected}'.");
            if (card.Conjunction.Text != model.ExpectedAnd.ToString() || card.Disjunction.Text != model.ExpectedOr.ToString())
                throw new InvalidOperationException($"{workload}: incorrect short-circuit result.");
            if (card.NestedDisplay.Text != model.ExpectedNested.ToString(CultureInfo.InvariantCulture))
                throw new InvalidOperationException($"{workload}: incorrect nested result.");
        }
    }
}

public sealed class ConditionalReading : INotifyPropertyChanged
{
    private static readonly PropertyChangedEventArgs LiveArgs = new(nameof(IsLive));
    private static readonly PropertyChangedEventArgs LatestArgs = new(nameof(Latest));
    private static readonly PropertyChangedEventArgs FrozenArgs = new(nameof(Frozen));
    private static readonly PropertyChangedEventArgs RefreshArgs = new(nameof(CanRefresh));
    private static readonly PropertyChangedEventArgs HasLatestArgs = new(nameof(HasLatest));
    private static readonly PropertyChangedEventArgs HasFrozenArgs = new(nameof(HasFrozen));
    private static readonly PropertyChangedEventArgs ConnectedArgs = new(nameof(Connected));
    private static readonly PropertyChangedEventArgs UsePrimaryArgs = new(nameof(UsePrimary));
    private static readonly PropertyChangedEventArgs PrimaryArgs = new(nameof(Primary));
    private static readonly PropertyChangedEventArgs BackupArgs = new(nameof(Backup));
    private bool isLive, canRefresh, hasLatest, hasFrozen;
    private bool connected = true, usePrimary;
    private int primary = 1000, backup = 2000;
    private int latest = 1000, frozen = 2000;
    internal int PredicateReads, InnerReads, LatestReads, FrozenReads;
    internal int Expected => isLive ? latest : frozen;
    internal bool ExpectedAnd => canRefresh && hasLatest;
    internal bool ExpectedOr => canRefresh || hasFrozen;
    internal int ExpectedNested => connected ? (usePrimary ? primary : backup) : -1;

    public bool IsLive
    {
        get { PredicateReads++; return isLive; }
        set { if (isLive != value) { isLive = value; PropertyChanged?.Invoke(this, LiveArgs); } }
    }

    public int Latest
    {
        get { LatestReads++; return latest; }
        set { if (latest != value) { latest = value; PropertyChanged?.Invoke(this, LatestArgs); } }
    }

    public int Frozen
    {
        get { FrozenReads++; return frozen; }
        set { if (frozen != value) { frozen = value; PropertyChanged?.Invoke(this, FrozenArgs); } }
    }

    // A separate predicate keeps the numeric switching measurement independent.
    public bool CanRefresh
    {
        get { PredicateReads++; return canRefresh; }
        set { if (canRefresh != value) { canRefresh = value; PropertyChanged?.Invoke(this, RefreshArgs); } }
    }

    public bool HasLatest
    {
        get { LatestReads++; return hasLatest; }
        set { if (hasLatest != value) { hasLatest = value; PropertyChanged?.Invoke(this, HasLatestArgs); } }
    }

    public bool HasFrozen
    {
        get { FrozenReads++; return hasFrozen; }
        set { if (hasFrozen != value) { hasFrozen = value; PropertyChanged?.Invoke(this, HasFrozenArgs); } }
    }

    // These routes do not wake the other targets. The outer predicate remains
    // true during measurement, isolating the inner decision's notification cost.
    public bool Connected
    {
        get { PredicateReads++; return connected; }
        set { if (connected != value) { connected = value; PropertyChanged?.Invoke(this, ConnectedArgs); } }
    }

    public bool UsePrimary
    {
        get { InnerReads++; return usePrimary; }
        set { if (usePrimary != value) { usePrimary = value; PropertyChanged?.Invoke(this, UsePrimaryArgs); } }
    }

    public int Primary
    {
        get { LatestReads++; return primary; }
        set { if (primary != value) { primary = value; PropertyChanged?.Invoke(this, PrimaryArgs); } }
    }

    public int Backup
    {
        get { FrozenReads++; return backup; }
        set { if (backup != value) { backup = value; PropertyChanged?.Invoke(this, BackupArgs); } }
    }

    public event PropertyChangedEventHandler? PropertyChanged;
}
#endif
