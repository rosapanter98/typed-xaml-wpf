# Typed XAML for WPF syntax index

> Use this guide with the C# Native compiler in TypedXaml.Wpf 1.8.
> Follow a task link for a complete example, restrictions and WPF behavior.

Version 1.1 adds [prefix-free control properties](NativeDevelopment.md#control-properties-without-the-tx-prefix)
and [compact styles and templates](SimpleXaml.md#write-a-compact-style-or-control-template).

Version 1.2 adds [shorter Bind, Call and Visible syntax](SimpleXaml.md#omit-the-prefix-on-bind-call-and-visible),
[Enter to submit](SimpleXaml.md#submit-a-search-on-enter),
[shared ListBox and DataGrid selections](SimpleXaml.md#share-a-selection-between-a-list-and-a-grid),
[clear buttons and automatic tooltips](SimpleXaml.md#clear-a-field-and-reveal-trimmed-text),
and [row actions and scrolling](SimpleXaml.md#reveal-and-open-rows).

Version 1.3 adds [tree selection and log following](SimpleXaml.md#select-a-tree-item-and-follow-a-log)
and [rename previews for ordinary WPF bindings](Migration.md#preview-xaml-references-before-renaming-a-viewmodel-property).

Version 1.5 adds [shared typed templates](SimpleXaml.md#share-a-typed-template-across-views),
[verified binding repairs](Migration.md#preview-and-verify-binding-repairs)
and [ComboBox search, selectable text and window placement](SimpleXaml.md#search-a-combobox-copy-text-and-restore-a-window).

[Version 1.8](Roadmap.md) includes [empty list messages](SimpleXaml.md#show-a-placeholder-and-an-empty-list),
[async button progress](SimpleXaml.md#call-a-view-model-method-from-a-command) and
[context menu data binding](SimpleXaml.md#keep-a-context-menu-bound-to-its-current-row).

It also adds the [compact preset](NativeDevelopment.md#compact-project-preset),
[typed DataGrid columns](SimpleXaml.md#write-a-compact-datagrid) and
[grouped list virtualization](SimpleXaml.md#virtualize-grouped-lists).

## Start a view

1. [Install the package](Quickstart.md) with `dotnet add package TypedXaml.Wpf --version 1.8.0`.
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
| [Call a public method](SimpleXaml.md#call-a-view-model-method-from-a-command) | `Command="{tx:Call SaveAsync(), When='CanSave'}"` |
| [Pass event arguments](SimpleXaml.md#call-a-view-model-method-from-a-wpf-event) | `KeyDown="{tx:Call SearchOnEnterAsync(sender, args)}"` |
| [Pass an inline template row to its parent](SimpleXaml.md#call-the-parent-view-model-from-an-item-template) | `Command="{tx:Call Parent.Return(Item)}"` |
| [Add a keyboard shortcut](SimpleXaml.md#call-a-view-model-method-from-a-keyboard-shortcut) | `<KeyBinding Gesture="Ctrl+S" Command="{tx:Call SaveAsync()}" />` in `Window.InputBindings` |

## Lay out a view and reuse resources

| Task | XAML |
| --- | --- |
| [Declare a Grid](SimpleXaml.md#shorten-grid-layout) | `tx:Grid.Rows="Auto,*" tx:Grid.Columns="Auto,*" tx:Grid.ColumnSpacing="12"` |
| [Span two columns](SimpleXaml.md#shorten-grid-layout) | `tx:Grid.Cell="1,0,1,2"` on a direct child |
| [Space children](SimpleXaml.md#add-spacing-between-stackpanel-children) | `tx:StackPanel.Spacing="8"` |
| [Show an empty list template](SimpleXaml.md#show-a-placeholder-and-an-empty-list) | `tx:Items.EmptyTemplate="{StaticResource Empty}"` |
| [Generate read-only columns](SimpleXaml.md#infer-a-row-type-from-itemssource) | `<DataGrid ItemsSource="{tx:Bind Loans}" IsReadOnly="True" tx:DataGrid.Columns="Equipment,Borrower" />` |
| [Type explicit DataGrid columns](SimpleXaml.md#type-templates-styles-and-grid-columns) | `tx:DataGrid.RowType="vm:Loan"` |
| [Defer a section](SimpleXaml.md#load-a-view-section-when-it-is-needed) | `tx:ContentControl.Load="{tx:Bind ShowDetails}"` |
| [Read a UserControl property](SimpleXaml.md#bind-a-child-to-its-owning-usercontrol) | `Text="{tx:Control Caption}"` |
| [Read a typed template owner](SimpleXaml.md#bind-to-a-typed-template-owner) | `Text="{tx:TemplateBind Caption}"` |
| [Check a resource](SimpleXaml.md#check-a-resource-key-and-value-type) | `Background="{tx:Resource AccentBrush}"` |

More examples cover [shared namespaces](SimpleXaml.md#share-namespace-declarations),
[typed style triggers](SimpleXaml.md#apply-setters-with-a-typed-trigger),
[template selection with tx:Match.Cases](SimpleXaml.md#show-a-different-template-for-each-state)
and [resource key constants in C#](SimpleXaml.md#use-resource-keys-from-c).

## Working in an existing app

- Check the installed version and actual view model first. Preserve
  [WPF binding defaults](SimpleXaml.md#follow-wpf-binding-defaults), validation and
  [ordinary bindings](SimpleXaml.md#mix-typed-and-ordinary-bindings) where appropriate.
  Changing a text field from lost-focus updates to live editing changes behavior.
- Prefer the Visual Studio forms above for new code. [Shorthand](SimpleXaml.md#wpf-before-and-after)
  such as `x:DataType`, `tx:Spacing` and `{= ItemCount > 0}` also builds.
  Keep `xmlns:tx="urn:typed-xaml"` for discovery or select the page explicitly
  with `TypedXamlCompile="true"`.
- Compare the [stock editor](../samples/EquipmentCheckout/Views/StockEditor.xaml)
  and [typed editor](../samples/EquipmentCheckout/Views/CompiledEditor.xaml).
  The [optional CLI](Migration.md) can preview changes before applying them.
- Check the [1.x contract](WpfCompatibility.md#what-stays-compatible-in-1x)
  and [diagnostics](Diagnostics.md) for supported behavior. The
  [roadmap](Roadmap.md) includes proposals. For compiler work, start with
  [local builds](NativeDevelopment.md) and [generated bindings](NativePublication.md#read-a-generated-binding).

## Further reading

- [CLI and Visual Studio setup](Migration.md#install-the-cli-and-visual-studio-extension) · [Upgrade settings](Migration.md#upgrading-project-settings) · [Retired backends](SourceGen.md)
- [Compare WPF binding libraries](BindingComparison.md) · [Build and DataGrid measurements](BindingComparison.md#performance-measurements)
- [Annotated checkout window](CheckoutView.md) · [Checkout demo](Quickstart.md#try-the-checkout-demo) · [Using a coding assistant](Quickstart.md#for-coding-agents)
