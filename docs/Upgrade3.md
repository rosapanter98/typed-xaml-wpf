# Upgrading to TypedXaml.Wpf 3.0

In `3.0.0-preview.2`, WPF bindings remain the default. The core package generates code in your application without adding a runtime DLL. The optional `TypedXaml.Wpf.Controls` package ships a separate assembly.

1. **Direct bindings** (`<TypedXamlDirectBindings>true</TypedXamlDirectBindings>`)
2. **Reactive Component Authoring** (`[Component]`, `[Observable]` / `[State]`, `[Prop]`, `[Command]`, and collection-aware auto-tracked computed properties)
3. **AI-Ready Rules CLI** (`dotnet typed-xaml ai-rules`)

Existing MVVM views can keep their separate view models and `DataType="local:MyViewModel"` declarations.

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

Add these two files to a .NET 10 WPF project with the preview package. Bind a list of names from the parent to `Source`. The component owns the query and reset command.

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
- **`[Observable]` and `[State]`** are interchangeable aliases on private fields.
- **`[Command]`** generates an `ICommand` for a method with zero or one parameter. Changes to tracked dependencies raise `CanExecuteChanged`.

### Prevent double submissions

Return `Task` from asynchronous commands. The generated command disables itself while the task is pending, unless you set `AllowConcurrentExecutions = true`.

```csharp
[Command]
private async Task SaveAsync() => await repository.SaveAsync();
```

This generates `SaveCommand`. The compiler still accepts `async void` for compatibility. With that signature the command cannot observe completion, so a second click can start another save while the first is pending. Change the return type to `Task` to enable the guard.

---

## 3. AI Assistant Rules CLI

Run `dotnet typed-xaml ai-rules --stdout` to review the rules. File output creates a new file. If you already maintain instructions, use `--output new-rules.md` and merge the sections you want.

```powershell
dotnet typed-xaml ai-rules --format copilot   # .github/copilot-instructions.md
dotnet typed-xaml ai-rules --format agents    # AGENTS.md
dotnet typed-xaml ai-rules --format cursor    # .cursor/rules/typed-xaml.mdc
dotnet typed-xaml ai-rules --format llms      # llms.txt
dotnet typed-xaml ai-rules --stdout           # print to terminal
```
