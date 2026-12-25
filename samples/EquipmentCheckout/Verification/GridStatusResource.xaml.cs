#if CHECKOUT_VERIFY_COMPONENTS
using System.Windows.Controls;
using CommunityToolkit.Mvvm.ComponentModel;

namespace EquipmentCheckout.Verification;

// The same notifying rows drive the 3.3 resource and the 3.4 inferred editor.
public enum GridLoanStatus { Reserved, Issued, Returned }

public sealed class GridEditor34Row : ObservableObject
{
    public sealed class Location
    {
        public string City { get; set; } = "Oslo";
    }

    private Location? address = new();
    public Location? Address => address;
    private GridLoanStatus status = GridLoanStatus.Issued;
    public GridLoanStatus Status
    {
        get => status;
        set => SetProperty(ref status, value);
    }
    public GridLoanStatus? Previous { get; set; }
    public DateOnly? Due { get; set; }
    public DateTime Issued { get; set; } = new DateTime(2024, 2, 29, 13, 14, 15, DateTimeKind.Utc).AddTicks(1234567);
    public DateTimeOffset? Received { get; set; } = new DateTimeOffset(2025, 12, 25, 23, 59, 55, TimeSpan.FromHours(-3.5)).AddTicks(3);
    public TimeOnly? Alarm { get; set; }
    public TimeSpan Duration { get; set; } = TimeSpan.FromHours(30);

    internal void MoveTo(string? city) =>
        SetProperty(ref address, city == null ? null : new Location { City = city }, nameof(Address));
}

public sealed class LoanStatuses : List<GridLoanStatus>
{
    public LoanStatuses() : base(Enum.GetValues<GridLoanStatus>()) { }
}

public partial class GridStatusResource : DataGrid
{
    public GridStatusResource() => InitializeComponent();
}
#endif
