using System.ComponentModel;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;
using System.Windows.Threading;

namespace ControlsSmoke;

public partial class LoanDetails : UserControl
{
    public LoanDetails() => InitializeComponent();
}

public partial class LoanPage : Page
{
    public Loan ViewModel { get; } = new("Laser level", "James Lee");

    public LoanPage()
    {
        DataContext = this;
        InitializeComponent();
    }
}

public sealed class LoanBook
{
    public Loan[] Loans { get; } = [new("Portable scanner", "Sofia Ruiz"), new("Laser level", "James Lee")];
}

public sealed class Loan(string equipment, string borrower) : INotifyPropertyChanged
{
    public string Equipment { get; } = equipment;
    public string Borrower { get; } = borrower;
    public bool IsOverdue { get; private set; }
    public event PropertyChangedEventHandler? PropertyChanged;

    public void MarkOverdue()
    {
        IsOverdue = true;
        PropertyChanged?.Invoke(this, new PropertyChangedEventArgs(nameof(IsOverdue)));
    }
}

internal static class DetailChecks
{
    internal static async Task Run()
    {
        var page = new LoanPage();
        await Dispatcher.Yield(DispatcherPriority.DataBind);
        if (!Equals(page.Reminder.Content, "Laser level") || page.Reminder.IsEnabled)
            throw new InvalidOperationException("The page did not read its own view model.");
        page.ViewModel.MarkOverdue();
        await Dispatcher.Yield(DispatcherPriority.DataBind);
        if (!page.Reminder.IsEnabled)
            throw new InvalidOperationException("The page missed a view model change.");

        var book = new LoanBook();
        var view = new LoanDetails { DataContext = book };
        var window = new Window { Content = view, Width = 480, Height = 175, ShowActivated = false, ShowInTaskbar = false };
        try
        {
            window.Show();
            await Check("Select a loan");
            Program.Render(view, "detail-empty");
            view.LoanList.SelectedIndex = 0;
            await Check("Sofia Ruiz", FontWeights.Normal);
            Program.Render(view, "detail-selected");
            book.Loans[0].MarkOverdue();
            await Check("Sofia Ruiz", FontWeights.Bold);
            Program.Render(view, "detail-overdue");
            view.LoanList.SelectedIndex = 1;
            await Check("James Lee", FontWeights.Normal);
            view.LoanList.SelectedIndex = -1;
            await Check("Select a loan");
        }
        finally { window.Close(); }

        async Task Check(string text, FontWeight? weight = null)
        {
            await Dispatcher.Yield(DispatcherPriority.ApplicationIdle);
            view.UpdateLayout();
            var label = Labels(view.Detail).SingleOrDefault(label => label.Text == text);
            if (label is null || weight is { } expected && (label.FontWeight != expected || label.FontSize != 17) ||
                !ReferenceEquals(view.LoanList.SelectedItem, view.Detail.Content))
                throw new InvalidOperationException("Selected loan detail did not show " + text + " with the expected style.");
        }
    }

    private static IEnumerable<TextBlock> Labels(DependencyObject parent)
    {
        for (var i = 0; i < VisualTreeHelper.GetChildrenCount(parent); i++)
        {
            var child = VisualTreeHelper.GetChild(parent, i);
            if (child is TextBlock label) yield return label;
            else foreach (var descendant in Labels(child)) yield return descendant;
        }
    }
}
