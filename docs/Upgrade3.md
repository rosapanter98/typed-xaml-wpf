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
- Automatic `PresentationSource` detach and reattach. Clearing the data context clears stale values or applies `FallbackValue`.

### When WPF handles the binding

Check `TX0241` for coverage per view. WPF handles nested data contexts that need their own binding source, implicit binding modes on custom controls, and searchable ComboBox item sources. WPF also handles `Delay`, explicit source updates, and formats requiring the XAML parser. For a direct text editor with a pause before writing, use `Debounce=200`.

Bindings using `ValidationRules`, `ValidatesOnDataErrors`, `ValidatesOnNotifyDataErrors`, `ValidatesOnExceptions`, custom `Converter`, `RelativeSource`, `ElementName`, `Style` setters/triggers, or `Items.Search`/`SortBy`/`Filter` automatically fall back to stock WPF bindings with zero changes to your XAML.

---

## 2. Reactive `[Component]` Authoring

Pair `.xaml` + `.xaml.cs` with zero ViewModel boilerplate and zero external MVVM dependencies:

**`QuickFilterBar.xaml`**
```xml
<UserControl x:Class="MyApp.QuickFilterBar">
  <Grid Columns="*,Auto,Auto" Spacing="8">
    <TextBox Text="{Bind Query, Debounce=200}" Placeholder="Filter..." />
    <TextBlock Column="1" Text="{Bind Summary}" VerticalAlignment="Center" />
    <Button Column="2" Content="Reset" Command="{Bind ResetCommand}" />
  </Grid>
</UserControl>
```

**`QuickFilterBar.xaml.cs`**
```csharp
using System.Collections.Generic;
using System.Linq;
using System.Windows.Controls;
using TypedXaml.Wpf;

namespace MyApp;

[Component]
public partial class QuickFilterBar : UserControl
{
    [Prop] public partial IReadOnlyList<Order>? Source { get; set; }
    [Observable] private string query = ""; // [State] is also supported as an alias

    // Auto-tracked at compile time (including ObservableCollection.CollectionChanged!)
    public bool HasFilter => query.Length > 0;
    public int MatchCount => Source?.Count(o => o.Matches(query)) ?? 0;
    public string Summary => HasFilter ? $"{MatchCount} matches" : $"{Source?.Count ?? 0} total";

    // Zero-dependency ICommand with automatic CanExecuteChanged + async re-entrancy guard
    [Command(CanExecute = nameof(HasFilter))]
    public void Reset() => Query = "";
}
```

- **No `DataType="..."` required:** `[Component]` automatically infers the root XAML `DataType` for the compiler, Direct Bindings, and Visual Studio IntelliSense.
- **`[Observable]` and `[State]`** are interchangeable aliases on private fields.
- **`[Command]`** supports `void` and `async Task` (0 or 1 parameter), automatically wires `CanExecuteChanged` through the static dependency graph, and prevents concurrent re-entrancy on async commands unless `AllowConcurrentExecutions = true`.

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
