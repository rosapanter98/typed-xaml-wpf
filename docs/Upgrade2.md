# Upgrade to Typed XAML for WPF 2.0

2.0 enables compact syntax by default in C# WPF projects using the package.
Existing `tx:` syntax, explicit `x:Class` and ordinary WPF `{Binding}` still work.
The compiler prepares standard WPF views. Generated C# compiles into your app
without another runtime DLL.

## Try a compact view

This example uses [CommunityToolkit.Mvvm](Quickstart.md) for property notifications.
In `LoanList.xaml` the view model supplies an observable collection of rows.
Each row has an `Equipment` property.

~~~xml
<UserControl DataType="LoanListModel">
    <Grid Rows="Auto,*" RowSpacing="8">
        <TextBlock Text="Equipment on loan" />
        <DataGrid Row="1" ItemsSource="{Bind Rows}"
                  SelectedItems="{Bind Selection}">
            <Column Bind="Equipment" />
        </DataGrid>
    </Grid>
</UserControl>
~~~

In `LoanList.xaml.cs` keep one matching partial class. Set the data context
when creating the view, or inherit it from the parent.

~~~csharp
using CommunityToolkit.Mvvm.ComponentModel;
using System.Collections.ObjectModel;
using System.Windows.Controls;

namespace Checkout;

public partial class LoanList : UserControl
{
    public LoanList() => InitializeComponent();
}

public sealed class LoanListModel : ObservableObject
{
    public ObservableCollection<Loan> Rows { get; } = new();
    public ObservableCollection<Loan> Selection { get; } = new();
}

public sealed class Loan : ObservableObject
{
    public Loan(string equipment) => Equipment = equipment;
    public string Equipment { get; }
}
~~~

- The compiler infers `x:Class` only for a compact `Window`, `Page` or
  `UserControl` with one eligible top-level partial class in the corresponding
  `.xaml.cs` file. The base class must match the stock root directly.
  You can remove only `x:Class` and keep the usual WPF namespace declarations.
  A stock page without a companion or a Typed XAML directive stays with WPF.
  For other layouts or `TX0236`, write the fully qualified `x:Class`.
- The short model name must identify a unique type in the project.
  Use `tx:Scope.DataType="vm:LoanListModel"` for explicit resolution.
- On stock `DataGrid` and `ListBox`, the short `SelectedItems` form requires
  a direct Typed XAML binding. Selection updates the same notifying collection
  in both directions. Keep [the explicit attached form](SimpleXaml.md#share-a-selection-between-a-list-and-a-grid)
  for ordinary WPF bindings. See the [Checkout example](../samples/EquipmentCheckout/Verification/CompactSelectionProbe.xaml).

## Upgrade an existing project

To keep 1.x syntax defaults, add this before changing the package reference.

~~~xml
<PropertyGroup>
  <TypedXamlCompact>false</TypedXamlCompact>
</PropertyGroup>
~~~

Use the matching 2.0 tool and package in a trusted project. Preview names
that may conflict with custom controls or markup extensions.

~~~powershell
dotnet typed-xaml analyze .\Checkout.csproj --compact-preview
dotnet typed-xaml opt-out .\Checkout.csproj --properties
~~~

Both commands leave the source untouched. The second shows the proposed
project setting. Add `--apply` to that command to update the project,
verify the evaluated setting and rebuild. A failed check rolls back the edit.
Review conditional, duplicate or computed project settings manually.
In Visual Studio 2026 use [Ctrl+. and undo](EditorCompatibility.md) instead.

| What to keep explicit | Setting to put in a project property group |
| --- | --- |
| Only properties such as `tx:StackPanel.Spacing` | `<TypedXamlImplicitProperties>false</TypedXamlImplicitProperties>` |
| Only extensions such as `{tx:Bind Name}` | `<TypedXamlImplicitExtensions>false</TypedXamlImplicitExtensions>` |
| Both, plus the root class, model and namespace declarations | `<TypedXamlCompact>false</TypedXamlCompact>` |

Use `--extensions` for the second option or omit both flags for the third.
Explicit property and extension settings take priority over the preset.
To leave a single stock page to WPF, set
`<Page Update="Legacy.xaml" TypedXamlCompile="false" />` in an item group.

In Visual Studio 2026, place the caret on the root tag or a shorthand name (`Spacing`, `Bind`, `Call`, `SelectedItems`), press **Ctrl+.**, and choose **Open MyApp.csproj for compact settings** to disable implicit properties, implicit extensions, or the compact preset with one undoable edit.

When a real member or custom extension owns a name, check [TX0235](Diagnostics.md#tx0235)
and qualify the intended name. The [preview](Migration.md#preview-compact-syntax-conflicts)
also checks proposed shortenings. It cannot prove every custom control safe.
Build and exercise your views before removing prefixes across a project.

## Other 2.0 features

- [Generate properties and view templates](Components.md) from C#.
  Partial properties require C# 13 or newer.
- [Write back through a method](ControlFlow.md#two-way-function-bindings).
  `BindBack` implies two-way binding when the mode is unspecified.
- [Defer and repeat visuals](ControlFlow.md) with experimental `tx:Load`,
  `tx:If` and `tx:For`. These create WPF template name scopes.
  Use a virtualizing list for large collections.
