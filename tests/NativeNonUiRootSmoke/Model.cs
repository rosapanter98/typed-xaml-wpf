using System.ComponentModel;
using System.Windows.Markup;

[assembly: XmlnsDefinition("http://schemas.microsoft.com/winfx/2006/xaml/presentation", "Wxsg.NonUiRoot")]

namespace Wxsg.NonUiRoot;

[ContentProperty(nameof(Child))]
public class PlainRootBase : ISupportInitialize
{
    private Token? child;

    public int BeginCount { get; private set; }
    public int EndCount { get; private set; }
    public int ChildWrites { get; private set; }
    public List<string> Trace { get; } = [];
    public AssignmentState? Assignment { get; private set; }

    public Token? Child
    {
        get => child;
        set
        {
            ChildWrites++;
            child = value;
            Assignment = value is null ? null : new(BeginCount, EndCount, value.BeginCount, value.EndCount, value.Marker);
            Trace.Add($"Child:set root={BeginCount}/{EndCount} child={value?.BeginCount}/{value?.EndCount} marker={value?.Marker}");
        }
    }

    public void BeginInit()
    {
        BeginCount++;
        Trace.Add("Root:BeginInit");
    }

    public void EndInit()
    {
        EndCount++;
        Trace.Add("Root:EndInit");
    }
}

public sealed record AssignmentState(int RootBegin, int RootEnd, int ChildBegin, int ChildEnd, string Marker);

public partial class PlainRoot : PlainRootBase
{
    public PlainRoot() => InitializeComponent();
}

[UsableDuringInitialization(true)]
public sealed class Token : ISupportInitialize
{
    private string marker = "unset";

    public int BeginCount { get; private set; }
    public int EndCount { get; private set; }
    public List<string> Trace { get; } = [];

    public string Marker
    {
        get => marker;
        set
        {
            marker = value;
            Trace.Add("Marker:" + value);
        }
    }

    public void BeginInit()
    {
        BeginCount++;
        Trace.Add("Token:BeginInit");
    }

    public void EndInit()
    {
        EndCount++;
        Trace.Add("Token:EndInit");
    }
}
