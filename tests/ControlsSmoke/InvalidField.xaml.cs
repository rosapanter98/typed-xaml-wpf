#if CHECK_INVALID_FIELD
namespace ControlsSmoke;

public partial class InvalidField : System.Windows.Controls.UserControl { }
public sealed class FieldModel
{
    public DraftModel Draft { get; } = new();
}
public sealed class DraftModel
{
    public int Quantity { get; set; }
}
#endif
