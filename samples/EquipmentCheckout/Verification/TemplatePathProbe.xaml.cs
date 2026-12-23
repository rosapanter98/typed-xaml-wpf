using System.ComponentModel;
using System.Diagnostics;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Data;

namespace EquipmentCheckout.Verification;

public sealed class TemplateContact(string name) : INotifyPropertyChanged
{
    private static readonly PropertyChangedEventArgs Changed = new(nameof(Name));
    public event PropertyChangedEventHandler? PropertyChanged;
    internal int Listeners => PropertyChanged?.GetInvocationList().Length ?? 0;
    internal int Reads;
    public string Name
    {
        get { Reads++; return name; }
        set { name = value; PropertyChanged?.Invoke(this, Changed); }
    }
}

public sealed class TemplateLoan(TemplateContact contact) : INotifyPropertyChanged
{
    private static readonly PropertyChangedEventArgs Changed = new(nameof(Contact));
    public event PropertyChangedEventHandler? PropertyChanged;
    internal int Listeners => PropertyChanged?.GetInvocationList().Length ?? 0;
    public TemplateContact Contact
    {
        get => contact;
        set { contact = value; PropertyChanged?.Invoke(this, Changed); }
    }
}

public partial class TemplatePathProbe : StackPanel
{
    private const int Count = 128;
    private const int Rounds = 128;

    public TemplatePathProbe() => InitializeComponent();

    internal static void Run()
    {
        var resources = new TemplatePathProbe().Resources;
        for (int pass = 0; pass <= 5; pass++)
        {
            foreach (string scenario in new[] { "same-row", "same-contact", "independent", "replace-contact" })
            {
                foreach (string key in pass % 2 == 0 ? new[] { "Stock", "Typed" } : new[] { "Typed", "Stock" })
                    Measure((DataTemplate)resources[key], key, scenario, pass);
            }
        }
    }

    private static void Measure(DataTemplate template, string key, string scenario, int pass)
    {
        var alternatives = scenario == "replace-contact"
            ? Enumerable.Range(0, Count).Select(i => new TemplateContact($"Alternate {i}")).ToArray() : null;
        var contacts = Enumerable.Range(0, scenario == "independent" || alternatives != null ? Count : 1)
            .Select(i => new TemplateContact($"Initial {i}")).ToArray();
        var rows = Enumerable.Range(0, scenario == "same-row" ? 1 : Count)
            .Select(i => new TemplateLoan(contacts[i % contacts.Length])).ToArray();
        var labels = new TextBlock[Count];
        var panel = new StackPanel();
        for (int i = 0; i < Count; i++)
            panel.Children.Add(labels[i] = (TextBlock)template.LoadContent());

        // Time DataContext attachment on already-loaded instances, excluding layout and template creation.
        using var host = new HeadlessWindow(panel, 240, 320);
        long bytes = GC.GetAllocatedBytesForCurrentThread();
        long start = Stopwatch.GetTimestamp();
        for (int i = 0; i < Count; i++)
            labels[i].DataContext = rows[i % rows.Length];
        double attachMs = Stopwatch.GetElapsedTime(start).TotalMilliseconds;
        long attachBytes = GC.GetAllocatedBytesForCurrentThread() - bytes;
        HeadlessWindow.Pump();

        bool direct = !BindingOperations.IsDataBound(labels[0], TextBlock.TextProperty);
        if (direct && key == "Stock")
            throw new InvalidOperationException("Missing stock binding.");
#if CHECKOUT_DIRECT
        if (!direct && key == "Typed")
            throw new InvalidOperationException("Expected a direct template binding.");
#endif
        Check();
        int rowListeners = rows.Sum(row => row.Listeners);
        int contactListeners = contacts.Sum(c => c.Listeners);
        foreach (var c in contacts) c.Reads = 0;

        // Each round changes all labels, with one or Count notifications depending on source identity.
        bytes = GC.GetAllocatedBytesForCurrentThread();
        start = Stopwatch.GetTimestamp();
        for (int round = 0; round < Rounds; round++)
        {
            if (alternatives == null)
            {
                foreach (var c in contacts)
                    c.Name = (round & 1) == 0 ? "Alice" : "Bob";
            }
            else
            {
                var next = (round & 1) == 0 ? alternatives : contacts;
                for (int i = 0; i < Count; i++) rows[i].Contact = next[i];
            }
        }
        double updateMs = Stopwatch.GetElapsedTime(start).TotalMilliseconds;
        long updateBytes = GC.GetAllocatedBytesForCurrentThread() - bytes;
        int reads = contacts.Sum(c => c.Reads) + (alternatives?.Sum(c => c.Reads) ?? 0);
        if (alternatives != null && (reads != Count * Rounds || direct && alternatives.Any(c => c.Listeners != 0)))
            throw new InvalidOperationException("A contact replacement missed a read or retained a listener.");
        Check();

        // Recycle alternate instances while the others still need the old sources.
        var replacement = new TemplateLoan(new TemplateContact("Recycled"));
        for (int i = 0; i < Count; i += 2)
            labels[i].DataContext = replacement;
        foreach (var c in contacts) c.Name = "Original";
        var retired = replacement.Contact;
        replacement.Contact = new TemplateContact("New");
        retired.Name = "Stale";
        HeadlessWindow.Pump();
        Check();

        foreach (var label in labels) label.DataContext = null;
        HeadlessWindow.Pump();
        replacement.Contact.Name = "Detached";
        foreach (var c in contacts) c.Name = "Detached";
        if (labels.Any(label => label.Text.Length != 0))
            throw new InvalidOperationException("A detached template still displays a contact.");
        if (direct && (rows.Any(row => row.Listeners != 0) || contacts.Any(c => c.Listeners != 0)
            || replacement.Listeners != 0 || replacement.Contact.Listeners != 0 || retired.Listeners != 0))
            throw new InvalidOperationException("Direct template retained a source listener.");

        if (pass > 0)
            Console.WriteLine(FormattableString.Invariant($"Template paths key={key} direct={direct} scenario={scenario} pass={pass} instances={Count} rowListeners={rowListeners} contactListeners={contactListeners} attachMs={attachMs:F3} attachBytes={attachBytes} rounds={Rounds} reads={reads} updateMs={updateMs:F3} updateBytes={updateBytes}"));

        void Check()
        {
            foreach (var label in labels)
                if (!label.IsLoaded || label.Text != ((TemplateLoan)label.DataContext).Contact.Name)
                    throw new InvalidOperationException($"Stale template path ({key}, {scenario}).");
        }
    }
}
