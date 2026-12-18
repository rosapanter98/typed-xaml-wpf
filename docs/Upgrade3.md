# Upgrading to TypedXaml.Wpf 3.0

`TypedXaml.Wpf 3.0` is **100% additive** in `3.0.0-preview.1` while introducing three major pillars with **zero runtime DLLs**:

1. **Direct Zero-Boxing Binding Engine** (`<TypedXamlDirectBindings>true</TypedXamlDirectBindings>`)
2. **Reactive Component Authoring** (`[Component]`, `[Observable]` / `[State]`, `[Prop]`, `[Command]`, and collection-aware auto-tracked computed properties)
3. **AI-Ready Rules CLI** (`dotnet typed-xaml ai-rules`)

Classic MVVM (separate ViewModels + `DataType="local:MyViewModel"`) remains 100% supported and unchanged.

---

## 1. Opt-In Direct Zero-Boxing Bindings

Add to your `.csproj`:

```xml
<PropertyGroup>
  <TypedXamlDirectBindings>true</TypedXamlDirectBindings>
  <!-- Optional: emit TX0241 per-view direct vs fallback coverage summary -->
  <TypedXamlDirectBindingsReport>true</TypedXamlDirectBindingsReport>
</PropertyGroup>
```

### What runs on the Direct Engine
- `OneWay` and `OneTime` `{Bind Path}` (single-hop and multi-hop `Order.Customer.Name`, null-safe)
- `{= CSharpExpr}` inline expressions, `{Visible Flag}`, `{tx:Not Flag}` — **zero `MultiBinding`, zero `IMultiValueConverter`, zero `object[]` boxing**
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
- Automatic `PresentationSource` detach/re-attach (zero GC leaks on closed windows or hidden tabs)

### Automatic Fallback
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

Generate a compact, token-efficient reference for Copilot, Claude Code, Codex, Cursor, or Antigravity:

```powershell
dotnet typed-xaml ai-rules --format copilot   # .github/copilot-instructions.md
dotnet typed-xaml ai-rules --format agents    # AGENTS.md
dotnet typed-xaml ai-rules --format cursor    # .cursor/rules/typed-xaml.mdc
dotnet typed-xaml ai-rules --format llms      # llms.txt
dotnet typed-xaml ai-rules --stdout           # print to terminal
```
