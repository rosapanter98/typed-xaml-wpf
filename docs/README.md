# Typed XAML for WPF syntax index

[Build a first view](Quickstart.md) · [Change an existing view](Migration.md) · [Upgrade to 3.11](Upgrade3.md) · [Look up a TX error](Diagnostics.md)

## Start a view

1. Run `dotnet add package TypedXaml.Wpf` in the C# WPF project.
2. Declare `xmlns:tx="urn:typed-xaml"` and put the model type on the view.
   With `xmlns:vm="clr-namespace:MyApp"`, use `tx:Scope.DataType="vm:OrderViewModel"`.
   In 3.11 you can use [`tx:Scope.DataType="Auto"`](DataType.md#infer-the-root-type-from-a-constructor)
   if the constructor assigns the model.
3. Supply the runtime `DataContext` as usual. Raise `PropertyChanged` for
   changing values. Run `dotnet build`. For [TX0215](Diagnostics.md#tx0215),
   check the path against the type in that scope, especially inside a template.

## Compact syntax

| Inside a typed view | Compact | Explicit |
| --- | --- | --- |
| Read a property | `{Bind Name}` | `{tx:Bind Name}` |
| Run a method | `{Call Save()}` | `{tx:Call Save()}` |
| Space children in a StackPanel | `Spacing="8"` | `tx:StackPanel.Spacing="8"` |
| Define grid rows | `Rows="Auto,*"` | `tx:Grid.Rows="Auto,*"` |

Compact syntax is on by default. Use the explicit form if a name collides
with your own markup. See [project settings](EditorCompatibility.md) and
[the complete XAML reference](SimpleXaml.md).

## WPF how-to guides

| Task | Start here |
| --- | --- |
| Choose a binding | [Declare the type](DataType.md) · [Catch a typo](StronglyTypedBindings.md) · [Mix typed and ordinary bindings](CompiledBindings.md) |
| Replace a converter or switch content | [Inline expressions](InlineConverters.md) · [Conditional and async content](ControlFlow.md) |
| Arrange controls | [Compact layouts](SimplerXaml.md) · [Responsive forms](ResponsiveForms.md) · [Spacing and placeholders](AvaloniaStyle.md) |
| Display records | [Collections](Collections25.md) · [Master and detail](Details25.md) · [Large lists and live readings](LargeData.md) |
| Edit and save | [Typed suggestions](InputControls.md#typed-suggestions) · [Drafts and validation](Forms.md) · [Retry after a save](Forms.md#retry-a-read-after-a-committed-write) |
| Work with grids | [Edit and filter](GridEditing.md) · [Paste and fill down](GridPaste.md) |
| Build a control | [Generate WPF properties](Components.md) · [Use generic controls](WpfCompatibility.md#generic-controls) |
| Investigate a view | [Profile a binding](BindingProfiler.md) · [Check Hot Reload eligibility](ExpressionHotReload.md) · [Compare build times](BindingComparison.md#performance-measurements) |

## Bind and display values

| Task | XAML inside a typed view |
| --- | --- |
| [Check a property](SimpleXaml.md#check-the-same-binding-at-build-time) | `Text="{tx:Bind EditorTitle}"` |
| [Read an indexer](SimpleXaml.md#bind-to-an-indexed-item) | `Text="{tx:Bind Rows[0].Query}"` |
| [Handle nulls and missing paths](SimpleXaml.md#handle-missing-and-null-values) | `Text="{tx:Bind Order.Customer.Name, TargetNullValue=Unnamed, FallbackValue=Unavailable}"` |
| [Read a named control](SimpleXaml.md#bind-to-a-named-element-or-ancestor) | `Text="{Bind #Editor.Text}"` in 3.11 or `Text="{tx:Bind Text, ElementName=Editor}"` |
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
| [Build a responsive form](SimpleXaml.md#build-a-responsive-form) | `MinColumnWidth`, `StackBelow`, `Spacing`, `LabelPosition`, `Required`, `LiveEditing`, `ShowValidation`, `ValidationSummary`, `FocusFirstError` and `Shortcut` |
| [Add spacing to a WrapPanel](SimpleXaml.md#add-spacing-between-stackpanel-children) | `<WrapPanel Spacing="8">` |
| Style interactive states | Use `Hover.Opacity="0.9"` or `Pressed.Opacity="0.75"` on a button. The compiler emits WPF style triggers. |
| [Show an empty list template](SimpleXaml.md#show-a-placeholder-and-an-empty-list) | `tx:Items.EmptyTemplate="{StaticResource Empty}"` |

## Display and edit records

| Task | XAML |
| --- | --- |
| [Generate read-only columns](SimpleXaml.md#infer-a-row-type-from-itemssource) | `<DataGrid ItemsSource="{tx:Bind Loans}" IsReadOnly="True" tx:DataGrid.Columns="Equipment,Borrower" />` |
| [Wait for a pause in filter typing](GridEditing.md#filter-from-the-column-headers) | `<DataGrid ItemsSource="{Bind Loans}" FilterHeaders="True" FilterHeaderDelay="150"><Column Bind="Equipment" /></DataGrid>` waits 150 ms for text filters. The default is 0. |
| [Find rows without hiding their neighbors](GridEditing.md#find-a-row-without-hiding-the-others) | Add `SearchMode="Find"` to a grid with `Search` and `Searchable` columns or `SearchMembers`. Use F3 or Shift+F3 in the grid. |
| [Filter an inclusive range](GridEditing.md#filter-a-range-of-numbers-or-dates) | `<Column Bind="Due" FilterMin="{Bind FromDate}" FilterMax="{Bind ThroughDate}" />` accepts either or both bounds on numeric and `DateOnly` paths. |
| [Fill down with Ctrl+D](GridPaste.md) | Add `ui:GridPaste.FillDown="True"` alongside `ui:GridPaste.Handler` and select a rectangle at least two rows tall. |
| [Edit and summarize a grid](GridEditing.md) | `<Column Bind="Rate" Editable="True" Format="N2" />`, `<Column Bind="{= Rate * Hours}" Summary="Sum"/>`, lookup search, nested filters and [direct display cells](GridEditing.md#direct-display-cells) |
| [Protect an unsaved draft](Forms.md#protect-a-draft-when-switching-rows) | `ui:Form.GuardSelection="{Binding ElementName=LoanForm}"` on a read-only, single-select grid and `<ui:ChangeSummary/>` inside the form |
| [Check form callbacks](Forms.md#bind-typed-validation-and-save-handlers) | `<ui:Form Edit="{Bind Draft}" Validator="{tx:Handler ValidateLoanAsync}" SaveHandler="{tx:Handler SaveLoanAsync}" />` checks both methods on the outer view model. |
| [Ask before leaving a draft](Forms.md#share-one-draft-guard-across-commands) | Put `<ui:GuardedCommand Form="{Binding ElementName=LoanForm}" Command="{Bind NewCheckoutCommand}" />` in `Button.Command`. Use `ConfirmDiscard="True"` on the form to prompt. |
| [Keep conditional edits](ControlFlow.md#create-a-subtree-only-when-needed) | `TX0246` warns when `tx:If` or `tx:Load` could remove a text editor before it commits. |
| [Track unsaved input](Forms.md#track-unsaved-input) | `<StackPanel tx:Form.IsDirty="{Bind IsDirty}">` |
| [Type explicit DataGrid columns](SimpleXaml.md#type-templates-styles-and-grid-columns) | `tx:DataGrid.RowType="vm:Loan"` |

## Templates and resources

| Task | XAML |
| --- | --- |
| [Defer a section](SimpleXaml.md#load-a-view-section-when-it-is-needed) | `tx:ContentControl.Load="{tx:Bind ShowDetails}"` |
| [Read a UserControl property](SimpleXaml.md#bind-a-child-to-its-owning-usercontrol) | `Text="{tx:Control Caption}"` |
| [Read a typed template owner](SimpleXaml.md#bind-to-a-typed-template-owner) | `Text="{tx:TemplateBind Caption}"` |
| [Check a resource](SimpleXaml.md#check-a-resource-key-and-value-type) | `Background="{tx:Resource AccentBrush}"` |
| [Verify theme parity](SimpleXaml.md#verify-theme-dictionary-parity-with-txthemegroup) | `<ResourceDictionary tx:ThemeGroup="AppTheme">` (`TX0242`) |

More examples cover [shared namespaces](SimpleXaml.md#share-namespace-declarations),
[typed style triggers](SimpleXaml.md#apply-setters-with-a-typed-trigger),
[template selection with tx:Match.Cases](SimpleXaml.md#show-a-different-template-for-each-state)
and [resource key constants in C#](SimpleXaml.md#use-resource-keys-from-c).

## Controls and tools

Examples with `ui:` need [TypedXaml.Wpf.Controls](Controls.md). See the
[input editors](InputControls.md), [date and time editors](Specialized.md),
[dialogs and notifications](Feedback.md) and [responsive layout](Layout.md).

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
- The stock WPF editor recognizes the explicit forms. [Shorthand](SimpleXaml.md#wpf-before-and-after)
  such as `x:DataType`, `tx:Spacing` and `{= ItemCount > 0}` also builds.
  For explicit discovery, declare `xmlns:tx="urn:typed-xaml"` or select
  the page with `TypedXamlCompile="true"`.
- Compare the [stock editor](../samples/EquipmentCheckout/Views/StockEditor.xaml)
  and [typed editor](../samples/EquipmentCheckout/Views/CompiledEditor.xaml).
  The [optional CLI](Migration.md) can preview changes before applying them.
- Check [WPF compatibility](WpfCompatibility.md), [2.0 defaults](Upgrade2.md)
  and [diagnostics](Diagnostics.md) for supported behavior. For compiler work, start with
  the [roadmap](Roadmap.md),
  [local builds](NativeDevelopment.md) and [generated bindings](NativePublication.md#read-a-generated-binding).

## Further reading

- [Release notes](../CHANGELOG.md) · [3.11 changes and rollback](Upgrade3.md) · [Direct bindings](Upgrade3.md#1-opt-in-direct-bindings)
- [CLI and Visual Studio setup](Migration.md#install-the-cli-and-visual-studio-extension) · [Upgrade settings](Migration.md#upgrading-project-settings) · [Retired backends](SourceGen.md)
- [Compare WPF binding libraries](BindingComparison.md) · [Build and DataGrid measurements](BindingComparison.md#performance-measurements)
- [Annotated checkout window](CheckoutView.md) · [Checkout demo](Quickstart.md#try-the-checkout-demo) · [Using a coding assistant](Quickstart.md#for-coding-agents)
