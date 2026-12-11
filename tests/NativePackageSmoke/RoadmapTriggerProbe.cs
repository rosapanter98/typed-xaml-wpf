using System.ComponentModel;
using System.Runtime.CompilerServices;
using System.Windows;
using System.Windows.Controls;

namespace Wxsg.NativePackageSmoke;

internal static partial class Program
{
    private static void RunDeclarativeTriggers(RoadmapView view)
    {
        var typedStyle = (Style)view.FindResource("RoadmapDeclarativeTriggerStyle");
        var stockStyle = (Style)view.FindResource("RoadmapStockTriggerStyle");
        var idle = view.FindResource("RoadmapTriggerIdleBrush");
        var active = view.FindResource("RoadmapTriggerActiveBrush");
        var state = new RoadmapTriggerState();
        var peerState = new RoadmapTriggerState();
        var typed = new Border { Style = typedStyle, DataContext = state };
        var stock = new Border { Style = stockStyle, DataContext = state };
        var peer = new Border { Style = typedStyle, DataContext = peerState };

        Require(HasBaml("roadmaptriggers.baml") && typedStyle.Triggers.Count == 3 &&
                typedStyle.Triggers.Cast<TriggerBase>().All(trigger => trigger.GetType() == typeof(DataTrigger)),
            "Declarative triggers must be ordinary WPF DataTrigger objects in the packaged dictionary.");

        var dataTemplate = (DataTemplate)view.FindResource("RoadmapDeclarativeDataTemplate");
        var dataHost = new ContentPresenter { ContentTemplate = dataTemplate, Content = state };
        dataHost.Measure(new Size(200, 100));
        dataHost.ApplyTemplate();
        var dataTarget = (Border)dataTemplate.FindName("DataBorder", dataHost);
        var controlTemplate = (ControlTemplate)view.FindResource("RoadmapDeclarativeControlTemplate");
        var controlHost = new ContentControl { Template = controlTemplate, DataContext = state };
        controlHost.ApplyTemplate();
        var controlTarget = (Border)controlTemplate.FindName("ControlBorder", controlHost);

        Compare("idle", idle, "idle");
        state.IsSelected = true;
        Compare("active", active, "active");
        Require(Equals(peer.Tag, "idle"), "A reused style must keep the other control inactive.");
        peerState.IsSelected = true;
        Pump();
        Require(Equals(peer.Tag, "active"), "A reused style must observe the peer's own model.");
        state.IsBusy = true;
        Compare("busy", idle, "idle");
        state.IsPriority = true;
        Compare("priority", idle, "idle");
        state.IsSelected = false;
        Compare("idle", idle, "idle");
        state.IsSelected = true;
        state.IsBusy = false;
        Compare("priority", active, "active");
        typed.DataContext = new RoadmapTriggerState();
        Pump();
        Require(Equals(typed.Tag, "idle") && ReferenceEquals(typed.Background, idle) && Equals(peer.Tag, "active"),
            "Replacing a trigger's DataContext must clear its active setters and leave the peer alone.");
        Require(PresentationSource.FromVisual(controlHost) is null && !controlHost.IsKeyboardFocusWithin,
            "The packaged trigger exercise must stay detached.");

        void Compare(string tag, object brush, string namedTargetTag)
        {
            Pump();
            Require(Equals(typed.Tag, tag) && Equals(stock.Tag, tag) &&
                    ReferenceEquals(typed.Background, brush) && ReferenceEquals(stock.Background, brush) &&
                    Equals(dataTarget.Tag, namedTargetTag) && Equals(controlTarget.Tag, namedTargetTag),
                "Declarative conditions must match stock WPF setter order and restore template target values.");
        }

        static void Require(bool condition, string message)
        {
            if (!condition) throw new InvalidOperationException(message);
        }
    }
}

public sealed class RoadmapTriggerState : INotifyPropertyChanged
{
    private bool isSelected;
    private bool isBusy;
    private bool isPriority;

    public bool IsSelected { get => isSelected; set => Set(ref isSelected, value); }
    public bool IsBusy { get => isBusy; set => Set(ref isBusy, value); }
    public bool IsPriority { get => isPriority; set => Set(ref isPriority, value); }

    public event PropertyChangedEventHandler? PropertyChanged;

    private void Set(ref bool field, bool value, [CallerMemberName] string? property = null)
    {
        if (field == value) return;
        field = value;
        PropertyChanged?.Invoke(this, new PropertyChangedEventArgs(property));
    }
}
