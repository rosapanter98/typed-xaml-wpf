using System;
using System.Collections.Generic;
using System.ComponentModel;
using System.Threading;
using System.Threading.Tasks;
using System.Windows.Controls;

namespace LiveDiagnosticsFixture;

// The observer supplies the matching XAML only in the live editor. Keep the
// ordinary Live view's constructor untyped for the model-picker scenario.
public partial class Editor311View : UserControl
{
    public Editor311View() => DataContext = new Editor311Model();
}

public sealed class Editor311Model : INotifyPropertyChanged
{
    public event PropertyChangedEventHandler? PropertyChanged { add { } remove { } }
    public string ProbeTitle => "Equipment";

    public Task<IEnumerable<Borrower>> FindBorrowersAsync(string query, CancellationToken token) =>
        Task.FromResult<IEnumerable<Borrower>>(Array.Empty<Borrower>());

    // A matching prefix alone must not qualify an incompatible handler.
    public Task<IEnumerable<Borrower>> FindBorrowersWithoutToken(string query) =>
        FindBorrowersAsync(query, CancellationToken.None);
}

public sealed class Borrower
{
    public Employer Company { get; } = new();
}

public sealed class Employer
{
    public string CompanyName => "North Marine";
}

public sealed class CaptionEditor : TextBox
{
    public string DisplayCaption => Text;
}
