# Typed XAML for WPF syntax index

Find examples by task below. For release history, see the [changelog](../CHANGELOG.md).

The [3.10 upgrade guide](Upgrade3.md#whats-new-in-310) covers new binding checks. It also explains [grid defaults](Upgrade3.md#check-an-existing-grid), [Controls defaults](Upgrade3.md#4-control-defaults), [direct bindings](Upgrade3.md#1-opt-in-direct-bindings) and [how to prevent double submissions](Upgrade3.md#prevent-double-submissions).

## Compact syntax

Compact syntax is enabled by default starting with 2.0. The explicit
forms below still work.

| Task | Guide |
| --- | --- |
| Upgrade an existing app | [Check 3.10 features, defaults and rollback](Upgrade3.md) · [Preview a whole view](Migration.md#type-this-view-in-visual-studio-37) · [Visual Studio settings](EditorCompatibility.md) |
| Work with many rows | [Filter from column headers](GridEditing.md#filter-from-the-column-headers) · [Validate a paste](GridPaste.md) |
| Reuse a generic control | [Specify or infer the child type and check the item template](WpfCompatibility.md#generic-controls) |
| Load large or changing data | [Page a read-only grid](LargeData.md#page-a-read-only-grid) · [Update a dashboard](LargeData.md#show-the-latest-reading) |
| Check a live interaction | [Explain a disabled button](BindingProfiler.md#explain-a-control) · [Run the same scenario in both binding modes](BindingProfiler.md#verify-a-wpf-interaction) |
| Investigate a view | [Compare against a CI baseline](Migration.md#fail-ci-only-for-new-broken-bindings-38) · [Profile runtime updates](BindingProfiler.md) · [Try expression Hot Reload](ExpressionHotReload.md) |
| Shorten a view | [Infer the class and model](Upgrade2.md#try-a-compact-view) · [Omit control prefixes](NativeDevelopment.md#control-properties-without-the-tx-prefix) · [Shorten Bind, Call and Visible](SimpleXaml.md#omit-the-prefix-on-bind-call-and-visible) |
| Browse records (2.5) | [Search, filter, sort and group](SimpleXaml.md#search-and-group-a-collection) · [Defer thumbnails](SimpleXaml.md#defer-thumbnail-bindings) · [Checkout example](../samples/EquipmentCheckout/Views/LoanBrowser.xaml) |
| Protect a draft or edit a grid cell | [Form, Section, FormActions, ValidationSummary, ConfirmButton, Lookup and Editor](Forms.md) |
| Build a responsive form (2.3) | [Adaptive columns (`MinColumnWidth`, `StackBelow`), inline `Label`/`Required`/`ShowValidation`, `LiveEditing`, `ValidationSummary`, `FocusFirstError`, and button `Shortcut`/`ShowShortcut`](ResponsiveForms.md) |
| Query collections & details (2.5) | [Search, filter, sort, group & column `Format`](Collections25.md) · [`DetailOf` selection & inline `<When>` setters](Details25.md) |
| Optional controls package (2.5–2.10) | [`TypedXaml.Wpf.Controls` overview](Controls.md) (`WindowAppearance` Mica/Acrylic + dark title bar, `Theme.ApplyToStockControls`, `FileDropZone`, `HotkeyBox`, `TransitionContentControl`, `PinCodeBox`, `EmptyState`, `SplitContainer`, `Clip.Radius`, `Skeleton`, `Drawer`, `TagInput`, `ProgressRing`, `FilePathBox`, `CopyButton`, `SegmentedControl`, `Badge`, `Pagination`, `StepBar`, `Avatar`, `Rating`, `DataGridBehaviors.ColumnChooser`) · [Draft `Form`, `ValidationSummary` & grid cell editors](Forms.md) · [`Field` & `PropertyGrid`](InputControls.md) · [`DateTimePicker`, `TimeSpanBox`, `MaskedTextBox`](Specialized.md) · [`InfoBar`, `StatusBadge`, dialogs & notifications](Feedback.md) · [Grid `Loading`/`Error`/`RetryCommand`](AsyncState.md) · [`ResponsiveWrapPanel` & `HideBelow`](Layout.md) |
| Debug Hot Reload & CLI health (2.9) | [`<TypedXamlHotReload>true</TypedXamlHotReload>` Debug-only `{tx:Bind}`/`{tx:Visible}`/`{tx:Call}` shims](NativeDevelopment.md#editor-and-hot-reload-coverage) · [`dotnet typed-xaml doctor` & `analyze --broken-only --fail-on-broken --json`](Migration.md) |
| Work with data | [Edit compact columns](SimpleXaml.md#edit-compact-columns) · [Synchronize selection](Upgrade2.md#try-a-compact-view) · [Write back using a method](ControlFlow.md#two-way-function-bindings) |
| Build a reusable control | [Generate WPF properties](Components.md) · [Wire templates and events](Components.md#wire-a-template-and-raise-a-routed-event) · [Register a view by model type](Components.md#register-a-view-by-model-type) |
| Defer, switch, match, or repeat content | [tx:Load, tx:If / tx:Else, tx:Switch, tx:Match / tx:When, tx:Await, and tx:For / tx:Empty](ControlFlow.md) |
| Audit performance & theme parity (3.6) | [`dotnet typed-xaml analyze --perf [--json]`](Migration.md#analyze-performance-and-allocations) · [`tx:ThemeGroup` (`TX0242`)](SimpleXaml.md#verify-theme-dictionary-parity-with-txthemegroup) · [`tx:LocSource` / `{tx:Loc}` (`TX0243`)](SimpleXaml.md#localize-strings-with-txlocsource-and-txloc) |

## Start a view

1. [Install the package](Quickstart.md) with `dotnet add package TypedXaml.Wpf`.
2. Keep the normal WPF and `x:` declarations. Add `xmlns:tx="urn:typed-xaml"`,
   `xmlns:vm="clr-namespace:CheckoutDemo"` and `tx:Scope.DataType="vm:CheckoutViewModel"`
   to the root. Substitute your actual namespace and type.
3. Supply the runtime `DataContext` as usual. Raise `PropertyChanged` for values
   that change. MVVM Toolkit is optional.
4. Use `dotnet build` on the WPF project. For [TX0215](Diagnostics.md#tx0215),
   check the binding path against the type in that scope, especially inside a template.

## WPF how-to guides

- [Strongly typed bindings in WPF](StronglyTypedBindings.md)
- [Using x:DataType in WPF](DataType.md)
- [Compiled vs. ordinary bindings](CompiledBindings.md)
- [Inline expressions and converters](InlineConverters.md)
- [Simpler WPF layouts](SimplerXaml.md)
- [Avalonia-style features in WPF](AvaloniaStyle.md)

## Bind and display values

| Task | XAML inside a typed view |
| --- | --- |
| [Check a property](SimpleXaml.md#check-the-same-binding-at-build-time) | `Text="{tx:Bind EditorTitle}"` |
| [Read an indexer](SimpleXaml.md#bind-to-an-indexed-item) | `Text="{tx:Bind Rows[0].Query}"` |
| [Handle nulls and missing paths](SimpleXaml.md#handle-missing-and-null-values) | `Text="{tx:Bind Order.Customer.Name, TargetNullValue=Unnamed, FallbackValue=Unavailable}"` |
| [Read a named control](SimpleXaml.md#bind-to-a-named-element-or-ancestor) | `Text="{tx:Bind Text, ElementName=Editor}"` |
| [Read an ancestor](SimpleXaml.md#bind-to-a-named-element-or-ancestor) | `Text="{tx:Bind Tag, RelativeSource={RelativeSource FindAncestor, AncestorType={x:Type StackPanel}}}"` |
| [Show or hide](SimpleXaml.md#bind-a-boolean-without-a-converter) | `Visibility="{tx:Visible IsBusy}"` or `IsEnabled="{tx:Not IsBusy}"` |
| [Match a property pattern](SimpleXaml.md#match-properties-in-an-expression) | `Visibility="{tx:Visible 'Item is { Schedule.DaysLate: > 7 }'}"` |
| [Write an expression](SimpleXaml.md#put-small-display-expressions-in-xaml) | `IsEnabled='{tx:Expression Code="ItemCount > 0"}'` |
| [Combine values](SimpleXaml.md#format-a-label-or-choose-a-brush) | `Text="{tx:Format 'Showing {VisibleCount} of {TotalCount} items'}"` |
| [Localize a string](SimpleXaml.md#localize-strings-with-txlocsource-and-txloc) | `tx:LocSource="res:Strings"` on root and `Text="{Loc SaveButton}"` or `Text="{Loc LoansDue, Count, NextLoan.Due}"` |
| [Find missing translations](SimpleXaml.md#check-satellite-translations-at-build-time) | Set `TypedXamlCheckTranslations` to `true` for [TX0244](Diagnostics.md#tx0244) warnings in existing satellite files |
| [Show a task result](SimpleXaml.md#show-an-async-result-and-command-state) | `Text="{tx:Async LookupTask, FallbackValue=Loading}"` |

## Edit and validate

| Task | XAML |
| --- | --- |
| [Update while typing across a view](SimpleXaml.md#set-live-editing-once-per-view) | `tx:Scope.DefaultUpdateSourceTrigger="PropertyChanged"` |
| [Delay a search by 250 ms](SimpleXaml.md#debounce-a-text-edit) | `Text="{tx:Bind Query, Mode=TwoWay, Debounce=250}"` |
| [Format and parse edits](SimpleXaml.md#write-an-edited-value-back-through-a-method) | `Text="{tx:Bind FormatKm(DistanceMeters), BindBack=ParseKm, Mode=TwoWay, ValidatesOnExceptions=True}"` |
| [Link a label to a named field](SimpleXaml.md#connect-a-label-to-its-input) | `<Label Content="_Name" tx:Label.For="NameField" />` |
| [Add a hint and select text on focus](SimpleXaml.md#show-a-placeholder-and-an-empty-list) | `<TextBox tx:TextBox.Placeholder="Search" tx:TextBox.SelectAllOnFocus="True" />` |
| [Focus a field](SimpleXaml.md#focus-a-control-when-editing-starts) | `tx:Focus.When="{tx:Bind IsEditing}"` |
| [Make text fields read-only](SimpleXaml.md#make-form-text-read-only) | `tx:Form.IsTextReadOnly="{tx:Not CanEdit}"` |
| [Disable Save for a named form with errors](SimpleXaml.md#guard-an-entire-editor) | `IsEnabled="{tx:Not HasError(EditorForm)}"` |
| [Read an INotifyDataErrorInfo error](SimpleXaml.md#read-model-errors) | `Text="{tx:Error Email}"` |

## Call methods and commands

| Task | XAML |
| --- | --- |
| [Use an existing command](SimpleXaml.md#check-a-command-parameter) | `Command="{tx:Bind SaveCommand}"` |
| [Call a public method](SimpleXaml.md#call-a-view-model-method-from-a-command) | `Command="{tx:Call SaveAsync(), When='CanSave'}"` or `Command="{Call Export('csv', true)}"` |
| [Pass event arguments](SimpleXaml.md#call-a-view-model-method-from-a-wpf-event) | `KeyDown="{tx:Call SearchOnEnterAsync(sender, args)}"` |
| [Pass an inline template row to its parent](SimpleXaml.md#call-the-parent-view-model-from-an-item-template) | `Command="{tx:Call Parent.Return(Item)}"` |
| [Add a keyboard shortcut](SimpleXaml.md#call-a-view-model-method-from-a-keyboard-shortcut) | `<Button Command="{Call SaveAsync()}" Shortcut="Ctrl+S" />` or `<MenuItem Header="_Save" Command="{Call SaveAsync()}" Shortcut="Ctrl+S" />` |

## Lay out a view and reuse resources

| Task | XAML |
| --- | --- |
| [Declare a Grid](SimpleXaml.md#shorten-grid-layout) | `tx:Grid.Rows="Auto,*" tx:Grid.Columns="Auto,*" tx:Grid.ColumnSpacing="12"` |
| [Span two columns](SimpleXaml.md#shorten-grid-layout) | `tx:Grid.Cell="1,0,1,2"` on a direct child |
| [Build a responsive form](SimpleXaml.md#build-a-responsive-form) (2.3) | `MinColumnWidth`, `StackBelow`, `Spacing`, `LabelPosition`, `Required`, `LiveEditing`, `ShowValidation`, `ValidationSummary`, `FocusFirstError` and `Shortcut` |
| [Add spacing to a WrapPanel](SimpleXaml.md#add-spacing-between-stackpanel-children) | `<WrapPanel Spacing="8">` |
| Inline state setters (2.10) | `Hover.Background="..."`, `Focus.BorderBrush="..."`, `Pressed.Opacity="..."`, `Disabled.Opacity="..."`, `Checked.*`, `Selected.*` — compiled into native WPF `Style` triggers (moves matching base attributes into base `Setter`s and preserves `Style="..."` via `BasedOn`) |
| [Show an empty list template](SimpleXaml.md#show-a-placeholder-and-an-empty-list) | `tx:Items.EmptyTemplate="{StaticResource Empty}"` |
| [Generate read-only columns](SimpleXaml.md#infer-a-row-type-from-itemssource) | `<DataGrid ItemsSource="{tx:Bind Loans}" IsReadOnly="True" tx:DataGrid.Columns="Equipment,Borrower" />` |
| [Wait for a pause in filter typing](GridEditing.md#filter-from-the-column-headers) (3.9) | `<DataGrid ItemsSource="{Bind Loans}" FilterHeaders="True" FilterHeaderDelay="150"><Column Bind="Equipment" /></DataGrid>` waits 150 ms for text filters. The default is 0. |
| [Find rows without hiding their neighbors](GridEditing.md#find-a-row-without-hiding-the-others) (3.9) | Add `SearchMode="Find"` to a grid with `Search` and `Searchable` columns or `SearchMembers`. Use F3 or Shift+F3 in the grid. |
| [Filter an inclusive range](GridEditing.md#filter-a-range-of-numbers-or-dates) (3.9) | `<Column Bind="Due" FilterMin="{Bind FromDate}" FilterMax="{Bind ThroughDate}" />` accepts either or both bounds on numeric and `DateOnly` paths. |
| [Fill down with Ctrl+D](GridPaste.md) (3.9) | Add `ui:GridPaste.FillDown="True"` alongside `ui:GridPaste.Handler` and select a rectangle at least two rows tall. |
| [Edit and summarize a grid](GridEditing.md) | `<Column Bind="Rate" Editable="True" Format="N2" />`, `<Column Bind="{= Rate * Hours}" Summary="Sum"/>`, lookup search, nested filters and [direct display cells](GridEditing.md#direct-display-cells) |
| [Protect an unsaved draft](Forms.md#protect-a-draft-when-switching-rows) | `ui:Form.GuardSelection="{Binding ElementName=LoanForm}"` on a read-only, single-select grid and `<ui:ChangeSummary/>` inside the form |
| [Check form callbacks](Forms.md#bind-typed-validation-and-save-handlers) (3.9) | `<ui:Form Edit="{Bind Draft}" Validator="{tx:Handler ValidateLoanAsync}" SaveHandler="{tx:Handler SaveLoanAsync}" />` checks both methods on the outer view model. |
| [Ask before leaving a draft](Forms.md#share-one-draft-guard-across-commands) (3.9) | Put `<ui:GuardedCommand Form="{Binding ElementName=LoanForm}" Command="{Bind NewCheckoutCommand}" />` in `Button.Command`. Use `ConfirmDiscard="True"` on the form to prompt. |
| [Keep conditional edits](ControlFlow.md#create-a-subtree-only-when-needed) (3.9) | `TX0246` warns when `tx:If` or `tx:Load` could remove a text editor before it commits. |
| [Track unsaved input](Forms.md#track-unsaved-input) (3.5) | `<StackPanel tx:Form.IsDirty="{Bind IsDirty}">` |
| [Type explicit DataGrid columns](SimpleXaml.md#type-templates-styles-and-grid-columns) | `tx:DataGrid.RowType="vm:Loan"` |
| [Defer a section](SimpleXaml.md#load-a-view-section-when-it-is-needed) | `tx:ContentControl.Load="{tx:Bind ShowDetails}"` |
| [Read a UserControl property](SimpleXaml.md#bind-a-child-to-its-owning-usercontrol) | `Text="{tx:Control Caption}"` |
| [Read a typed template owner](SimpleXaml.md#bind-to-a-typed-template-owner) | `Text="{tx:TemplateBind Caption}"` |
| [Check a resource](SimpleXaml.md#check-a-resource-key-and-value-type) | `Background="{tx:Resource AccentBrush}"` |
| [Verify theme parity (3.6)](SimpleXaml.md#verify-theme-dictionary-parity-with-txthemegroup) | `<ResourceDictionary tx:ThemeGroup="AppTheme">` (`TX0242`) |

More examples cover [shared namespaces](SimpleXaml.md#share-namespace-declarations),
[typed style triggers](SimpleXaml.md#apply-setters-with-a-typed-trigger),
[template selection with tx:Match.Cases](SimpleXaml.md#show-a-different-template-for-each-state)
and [resource key constants in C#](SimpleXaml.md#use-resource-keys-from-c).

## Controls and tools

For 2.5 see [collection views](Collections25.md), [master-detail and inline conditions](Details25.md) and [optional WPF controls](Controls.md). The [input guide](InputControls.md), [specialized editors](Specialized.md) and [feedback guide](Feedback.md) include examples.

| Task | Examples |
| --- | --- |
| Edit text | [Enter to submit](SimpleXaml.md#submit-a-search-on-enter) · [Clear buttons and tooltips](SimpleXaml.md#clear-a-field-and-reveal-trimmed-text) · [Search, selection and window placement](SimpleXaml.md#search-a-combobox-copy-text-and-restore-a-window) |
| Work with lists | [Shared selection](SimpleXaml.md#share-a-selection-between-a-list-and-a-grid) · [Row actions and scrolling](SimpleXaml.md#reveal-and-open-rows) · [Context menus](SimpleXaml.md#keep-a-context-menu-bound-to-its-current-row) · [Tree selection and log following](SimpleXaml.md#select-a-tree-item-and-follow-a-log) |
| Display a grid | [Compact columns](SimpleXaml.md#write-a-compact-datagrid) · [Group virtualization](SimpleXaml.md#virtualize-grouped-lists) |
| Reuse markup | [Compact styles](SimpleXaml.md#write-a-compact-style-or-control-template) · [Shared templates](SimpleXaml.md#share-a-typed-template-across-views) |
| Update an app | [Compact preset](NativeDevelopment.md#compact-project-preset) · [Conflict preview](Migration.md#preview-compact-syntax-conflicts) · [Perf analysis (`--perf`)](Migration.md#analyze-performance-and-allocations) · [Rename references](Migration.md#preview-xaml-references-before-renaming-a-viewmodel-property) · [Binding repairs](Migration.md#preview-and-verify-binding-repairs) |

## Working in an existing app

- Check the installed version and actual view model first. Preserve
  [WPF binding defaults](SimpleXaml.md#follow-wpf-binding-defaults), validation and
  [ordinary bindings](SimpleXaml.md#mix-typed-and-ordinary-bindings) where appropriate.
  Changing a text field from lost-focus updates to live editing changes behavior.
- Prefer the Visual Studio forms above for new code. [Shorthand](SimpleXaml.md#wpf-before-and-after)
  such as `x:DataType`, `tx:Spacing` and `{= ItemCount > 0}` also builds.
  For explicit discovery, declare `xmlns:tx="urn:typed-xaml"` or select
  the page with `TypedXamlCompile="true"`.
- Compare the [stock editor](../samples/EquipmentCheckout/Views/StockEditor.xaml)
  and [typed editor](../samples/EquipmentCheckout/Views/CompiledEditor.xaml).
  The [optional CLI](Migration.md) can preview changes before applying them.
- Check [WPF compatibility](WpfCompatibility.md), [2.0 defaults](Upgrade2.md)
  and [diagnostics](Diagnostics.md) for supported behavior. The
  [roadmap](Roadmap.md) includes proposals. For compiler work, start with
  [local builds](NativeDevelopment.md) and [generated bindings](NativePublication.md#read-a-generated-binding).

## Further reading

- [CLI and Visual Studio setup](Migration.md#install-the-cli-and-visual-studio-extension) · [Upgrade settings](Migration.md#upgrading-project-settings) · [Retired backends](SourceGen.md)
- [Compare WPF binding libraries](BindingComparison.md) · [Build and DataGrid measurements](BindingComparison.md#performance-measurements)
- [Annotated checkout window](CheckoutView.md) · [Checkout demo](Quickstart.md#try-the-checkout-demo) · [Using a coding assistant](Quickstart.md#for-coding-agents)
