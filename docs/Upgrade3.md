# Upgrading to TypedXaml.Wpf 3.0

In `3.0.0-rc.1`, WPF bindings remain the default. The core package generates code in your application without adding a runtime DLL. The optional `TypedXaml.Wpf.Controls` package ships a separate assembly.

1. **Direct bindings** (`<TypedXamlDirectBindings>true</TypedXamlDirectBindings>`)
2. **Reactive Component Authoring** (`[Component]`, `[Observable]` / `[State]`, `[Prop]`, `[Command]`, and collection-aware auto-tracked computed properties)
3. **AI-Ready Rules CLI** (`dotnet typed-xaml ai-rules`)

Existing MVVM views can keep their separate view models and `DataType="local:MyViewModel"` declarations.

## Install the candidate

Use an explicit version inside your WPF project. A versionless install
selects a stable package. For a local build, add the folder containing
the candidate packages to your NuGet sources first.

```powershell
dotnet add package TypedXaml.Wpf --version 3.0.0-rc.1
# Only if the app uses the optional controls
dotnet add package TypedXaml.Wpf.Controls --version 3.0.0-rc.1
```

---

## 1. Opt-in direct bindings

Add to your `.csproj`:

```xml
<PropertyGroup>
  <TypedXamlDirectBindings>true</TypedXamlDirectBindings>
  <!-- Optional: emit TX0241 per-view direct vs fallback coverage summary -->
  <TypedXamlDirectBindingsReport>true</TypedXamlDirectBindingsReport>
</PropertyGroup>
```

### Upgrade and rollback

Start by changing only the package version. Match the Controls version if you
use it. Keep direct bindings off and exercise an existing edit, validation
error, save and cancel. Then enable direct bindings and the report above,
rebuild and compare the same actions. Check the output for `TX0241`.

A direct target has no WPF binding expression for that property. Keep ordinary
`{Binding}` on properties where application or control code calls
`GetBindingExpression`, `UpdateSource` or `UpdateTarget`. WPF owns two-way
edits on notifying paths inside a declared `BindingGroup` or `ItemBindingGroup`
so that commit and cancel act on the same pending values. In inline DataGrid
cell and row detail templates, pending text edits also use WPF so a row can
commit before focus moves. Explicit `UpdateSourceTrigger=PropertyChanged`
without a delay remains eligible for direct updates outside declared groups.
Use ordinary WPF bindings for groups introduced only at runtime, editors
defined in shared templates outside the group or writes to non-notifying models.

To return to the default path, remove `TypedXamlDirectBindings` or set it to
`false` and rebuild. To roll back a version-only upgrade, restore your previous
package references and rebuild. Revert any use of 3.0-only component attributes
or syntax before returning to 2.x.

### Eligible bindings

- `OneWay` and `OneTime` `{Bind Path}` (single-hop and multi-hop `Order.Customer.Name`, null-safe)
- `{= CSharpExpr}` inline expressions, `{Visible Flag}`, `{tx:Not Flag}` use generated C# when supported
- `TwoWay` on:
  - `TextBox.Text` (`LostFocus`, `PropertyChanged`, and `Debounce=200`)
  - `CheckBox` / `ToggleButton.IsChecked`
  - `Slider` / `ScrollBar.Value`
  - `ListBox` / `ComboBox` / `Selector` (`SelectedItem`, `SelectedIndex`, `SelectedValue`)
  - `DatePicker.SelectedDate`
  - `Expander.IsExpanded`
  - `Popup.IsOpen`
- Inline `DataTemplate`s (`__TxDirectTemplate_*` with `BindingOperations.DisconnectedSource` recycling guards)
- `StringFormat`, `FallbackValue`, and `TargetNullValue` (strings, booleans, numerics, enums)
- Automatic `PresentationSource` detach and reattach. Clearing the data context restores the dependency property default or applies `FallbackValue`. Reattaching to the same model preserves `OneTime` snapshots and pending single-property `LostFocus` edits when the underlying text has not changed.

### When WPF handles the binding

Check `TX0241` for coverage per view. WPF handles nested data contexts that need their own binding source, implicit binding modes on custom controls, and searchable ComboBox item sources. WPF also handles `Delay`, explicit source updates and default update triggers on derived controls. For one-way numeric text, the direct binder formats non-nullable `double`, `float` and `decimal` values, including simple formats like `StringFormat=N2`. Simple formats also work directly for `int` and `long`. A separate WPF binding observes the target’s inherited `Language` so changing it refreshes the text. For notifying models, WPF still handles composite formats, nullable formatted values, custom converters and object-valued display paths. This preserves inherited `Language`, type converters, `Binding.DoNothing` and `DependencyProperty.UnsetValue`. A property with its own `NameChanged` event or a registered dependency property can use WPF notifications within a checked path. For a direct text editor with a pause before writing, use `Debounce=200`.

Direct two-way `SelectedIndex` follows moves, insertions and removals in the selector's item view. Bind both `ItemsSource` and `SelectedIndex` with `{Bind}` to use this path. If either needs WPF, both stay together so switching models preserves the incoming selection.

When the declared owner or value of the final property implements `INotifyDataErrorInfo`, WPF handles the binding and updates validation errors. For a setter that throws on invalid input, use `ValidatesOnExceptions=True` to display errors. Direct writes trace rejected edits and allow the next edit. A failed getter uses `FallbackValue` or the target property default. Cancellation and critical runtime exceptions propagate.

Direct paths can read C# nullable members such as `Amount.Value` and `Amount.HasValue`. WPF path lookup sees a boxed value instead. Bind to `Amount` itself when sharing a path with stock WPF.

For a display-only copy that should never show validation errors, you can explicitly disable notify-data validation on that binding. The editor still displays errors, and the preview can update directly.

```xml
<TextBox Text="{tx:Bind Draft.Name, Mode=TwoWay}" />
<TextBlock Text="{tx:Bind Draft.Name, ValidatesOnNotifyDataErrors=False}" />
```

Bindings using `ValidationRules`, `ValidatesOnDataErrors`, `ValidatesOnNotifyDataErrors=True`, `ValidatesOnExceptions`, custom `Converter`, `RelativeSource`, `ElementName`, `Style` setters/triggers, or `Items.Search`/`SortBy`/`Filter` automatically fall back to stock WPF bindings with zero changes to your XAML.

---

## 2. Reactive `[Component]` Authoring

Add these two files to a .NET 10 WPF project with the candidate package. Bind a list of names from the parent to `Source`. The component owns the query and reset command.

**`QuickFilterBar.xaml`**
```xml
<UserControl x:Class="MyApp.QuickFilterBar">
  <Grid Columns="*,Auto,Auto" Spacing="8">
    <TextBox Text="{Bind Query, Mode=TwoWay, Debounce=200}" Placeholder="Filter..." />
    <TextBlock Column="1" Text="{Bind Summary}" VerticalAlignment="Center" />
    <Button Column="2" Content="Reset" Command="{Bind ResetCommand}" />
  </Grid>
</UserControl>
```

**`QuickFilterBar.xaml.cs`**
```csharp
using System.Collections.ObjectModel;
using System.Linq;
using System.Windows.Controls;
using TypedXaml.Wpf;

namespace MyApp;

[Component]
public partial class QuickFilterBar : UserControl
{
    public QuickFilterBar() => InitializeComponent();

    [Prop] public partial ObservableCollection<string>? Source { get; set; }
    [Observable] private string query = ""; // [State] is also supported as an alias

    public bool HasFilter => Query.Length > 0;
    public int MatchCount => Source?.Count(name => name.Contains(Query, System.StringComparison.OrdinalIgnoreCase)) ?? 0;
    public string Summary => HasFilter ? $"{MatchCount} of {Source?.Count ?? 0}" : $"{Source?.Count ?? 0} total";

    // ResetCommand follows HasFilter as the query changes.
    [Command(CanExecute = nameof(HasFilter))]
    public void Reset() => Query = "";
}
```

- **No `DataType="..."` required:** `[Component]` automatically infers the root XAML `DataType` for the compiler, Direct Bindings, and Visual Studio IntelliSense.
- **`[Observable]` and `[State]`** are interchangeable aliases on private fields and partial properties.
- WPF components observe tracked collections weakly before first mount.
  Mounted components use direct events. Removing a component from its presentation
  source detaches it until reattachment. The generator emits a shared helper
  only for projects with WPF components that track collection changes.
- **`[Command]`** generates an `ICommand` for a method with zero or one parameter. Changes to tracked dependencies raise `CanExecuteChanged`.

### Validate a form and cancel an async command

The [Checkout return form](../samples/EquipmentCheckout/Verification/ReactiveReturnProbe.xaml.cs)
uses a reactive view model and an existing Toolkit `CheckoutDraft` in the same
view. For a smaller version, put this model in your WPF project.

```csharp
using System.ComponentModel.DataAnnotations;
using System.Threading;
using System.Threading.Tasks;
using TypedXaml.Wpf;

public sealed partial class ReturnRequest
{
    [State, Required, EmailAddress]
    public partial string? Email { get; set; }

    public bool CanSend => !HasErrors;

    [Command(CanExecute = nameof(CanSend), Cancelable = true)]
    private Task SendAsync(CancellationToken token) =>
        Task.Delay(1500, token); // Replace with the receipt service.
}
```

Set the view's DataContext to a `ReturnRequest` instance and declare its type
with `tx:Scope.DataType`. These controls use the standard `urn:typed-xaml` prefix.

```xml
<StackPanel>
    <TextBox Text="{tx:Bind Email, Mode=TwoWay, UpdateSourceTrigger=PropertyChanged}" />
    <Button Content="Send" Command="{tx:Bind SendCommand}" tx:Button.ShowBusy="True" />
    <Button Content="Cancel" Command="{tx:Bind SendCancelCommand}" />
</StackPanel>
```

**State and validation.** Partial properties require C# 13 or newer. A private
field such as `[State, Required] private string? email;` also works. Implement
`partial void OnEmailChanged(string? oldValue, string? newValue)` for both
values. The single-value hook and the corresponding `Changing` hooks remain
available. DataAnnotations opt the model into `INotifyDataErrorInfo`. The
first error query checks initial values. An existing `INotifyDataErrorInfo`
implementation retains control. Use one validation owner per class hierarchy.

**Editing a form.** Independent rules such as `[Required]`, `[EmailAddress]`
and numeric `[Range]` can run just for the edited scalar value. This applies
to generated field wrappers and partial properties on sealed models. The
generator reuses a validation context per eligible member. Cross-field rules
such as `[Compare(nameof(Email))]`, custom validators and members with
`[Display]` on the public property still run on every state edit with fresh
contexts. An unchanged message list raises no new `ErrorsChanged` event.

Write through the generated properties to update WPF. Call
`ValidateAllProperties()` to check the entire form again, for example after
changing the UI culture or loading backing fields directly. A validation
pass alone does not raise property notifications for direct field writes.

**Dependencies.** A getter such as `public string Title => Draft.Borrower;`
tracks a notifying borrower property and follows replacement of the draft.
The same applies to command guards. Start with a state property or `[Prop]`
and use public properties on observable intermediate objects. Dependencies
hidden inside helpers can be declared on the getter's property or guard
method with `[DependsOn(nameof(Email))]` or `[DependsOn("Draft.Borrower")]`.
Use declared properties when a different generator supplies the nested
model. Collection membership changes and edits to individual items are
separate events. A LINQ query over a collection does not subscribe to every item.
When a listener replaces a collection during an event, a pending notification
from the old collection is ignored. Shared collections can outlive the view
model observing them. Custom collection wrappers should raise
`CollectionChanged` with the wrapper itself as sender.

**Item changes and batches.** Declare the row property that affects your
summary. Use `Batch = true` if the user can change many rows at once.

```csharp
[State(Batch = true)]
private ObservableCollection<Line> lines = new();

[DependsOn("Lines[].Selected")]
public int SelectedCount => Lines.Count(line => line.Selected);

public void SelectAll()
{
    using (DeferLinesNotifications())
        foreach (var line in Lines) line.Selected = true;
}
```

`Lines[].Selected` watches one readable property on each notifying row.
You can also put it on a command guard method. The generator follows rows
added, removed or replaced in the collection. Duplicate references share
one listener. Without the item path, only membership changes trigger the
collection dependency.

`Batch` works independently on a notifying collection declared with `[State]`,
`[Observable]` or `[Prop]` and used by a computed property or command guard.
The outermost scope refreshes each affected dependent and command once.
You can still read current values inside the scope. Individual row events
and the collection's own events continue immediately, including those seen
by WPF controls. Replacing the collection refreshes immediately and clears
pending changes from the old collection.

**Async commands.** A trailing `CancellationToken` is supplied by the generated
command. A payload can precede it. `Cancelable = true` also generates a cancel
command. `IsRunning` stays true until all active operations finish. When
`AllowConcurrentExecutions = true`, cancellation requests stop all currently
cancellable executions and `ExecutionTask` represents the latest execution.
The operation must observe its token. If a cancellation callback throws,
`Cancel()` still signals the other operations in its snapshot before reporting
the callback failures as an `AggregateException`.

Direct callers can await `SendCommand.ExecuteAsync()` and catch exceptions.
A cancelled execution preserves the token from the underlying task. An
invalid null task faults that execution and allows retry. For button execution,
faults normally propagate to the UI context. With
`FlowExceptionsToTaskScheduler = true`, observe faults through `ExecutionTask`.

**Upgrading task commands from preview.2.** Rebuild consumers of libraries
that export generated task commands. Their properties now return an
owner-specific command type implementing `ICommand`. If your class previously
satisfied an interface such as `ISave` through the generated property,
forward that interface member explicitly.

```csharp
ICommand ISave.SaveCommand => SaveCommand;
```

A trailing `CancellationToken` now comes from the command, even when
`Cancelable` is omitted. If you previously supplied the token through
`CommandParameter`, that value no longer controls cancellation. Call
`SaveCommand.Cancel()` or pass your own request object containing the
token. Remove the injected token from any `CanExecute` guard. A guard
may take the request object or no parameters.

**Command progress.** Opt in on a task command and bind to its `Progress`.
Report values in the same units as the progress bar.

```csharp
[Command(Progress = true, Cancelable = true)]
private async Task UploadAsync(IProgress<double> progress, CancellationToken token)
{
    var files = Files.ToArray();
    for (int i = 0; i < files.Length; i++)
    {
        await UploadFileAsync(files[i], token);
        progress.Report(100d * (i + 1) / files.Length);
    }
}
```

```xml
<ProgressBar Maximum="100" Value="{tx:Bind UploadCommand.Progress}" />
```

An optional command parameter comes first, followed by `IProgress<double>`
and an optional cancellation token. Start on the UI thread so worker reports
can use its synchronization context. Queued updates may coalesce. The last
delivered value stays visible until the next run resets it to zero. Reports
after cancellation or completion are ignored. Use a single execution per
progress command. With `Progress` omitted, an existing `IProgress<double>`
argument remains an ordinary command parameter.

### Prevent double submissions

Return `Task` from asynchronous commands. The generated command disables itself while the task is pending, unless you set `AllowConcurrentExecutions = true`.

```csharp
[Command]
private async Task SaveAsync() => await repository.SaveAsync();
```

This generates `SaveCommand`. The compiler still accepts `async void` for compatibility. With that signature the command cannot observe completion, so a second click can start another save while the first is pending. Change the return type to `Task` to enable the guard.

---

## 3. AI Assistant Rules CLI

Install the CLI separately. A local tool manifest pins its version for
the repository.

```powershell
dotnet new tool-manifest  # Skip if the repository already has one
dotnet tool install TypedXaml.Wpf.Tool --local --version 3.0.0-rc.1
```

If the manifest already lists the tool, use `dotnet tool update` in place of
`dotnet tool install`. After cloning a repository with a tool manifest, run
`dotnet tool restore`.

Run `dotnet typed-xaml ai-rules --stdout` to review the rules. File output creates a new file. If you already maintain instructions, use `--output new-rules.md` and merge the sections you want.

```powershell
dotnet typed-xaml ai-rules --format copilot   # .github/copilot-instructions.md
dotnet typed-xaml ai-rules --format agents    # AGENTS.md
dotnet typed-xaml ai-rules --format cursor    # .cursor/rules/typed-xaml.mdc
dotnet typed-xaml ai-rules --format llms      # llms.txt
dotnet typed-xaml ai-rules --stdout           # print to terminal
```
