# Typed XAML diagnostics

Search for the `TX` code from the build or start with the symptom.

| Symptom | Check |
| --- | --- |
| Unknown XAML type or member | [TX0101](#tx0101), [TX0102](#tx0102) |
| Unknown model, row type or `DataType="Auto"` | [TX0200](#tx0200) |
| Invalid ordinary `{Binding}` path | [TX0210](#tx0210) |
| Invalid `{tx:Bind}` path or named source | [TX0215](#tx0215) |
| Unsupported directive, layout or control flow | [TX0218](#tx0218) |
| Invalid call or handler | [TX0233](#tx0233) |
| Missing translations or invalid localized formats | [TX0243](#tx0243), [TX0244](#tx0244) |
| Lost text edits or stale computed values | [TX0246](#tx0246), [TX0247](#tx0247) |
| Type mismatch on a custom control or picker | [TX0248](#tx0248) |
| Project or page configuration error | [TX0300](#tx0300), [TX0304](#tx0304) |
| Binding fails only when the app runs | [Runtime binding traces](#runtime-binding-traces) |

Run `dotnet typed-xaml fix App.csproj --json` to [preview verified fixes](Migration.md#preview-and-verify-binding-repairs)
for `TX0210` and `TX0215`. The report includes build diagnostics even when
no safe edit is available.

For `TX0700` through `TX0705`, see the [migration diagnostics](Migration.md#migration-diagnostics).

## Shared compiler diagnostics

Use `TX` IDs in Roslyn severity settings and suppressions. For older `WXSG`
codes, retain the four digits and change the prefix to `TX`. For `AXSG`,
use the table below. Stock WPF, Roslyn and other analyzers keep their own IDs.

| Previous IDs | Typed XAML IDs | Area |
| --- | --- | --- |
| AXSG0001–AXSG0004 | TX0801–TX0804 | XML and XAML directives |
| AXSG0100–AXSG0120 | TX0810–TX0830 | Type, member, binding, and conditional resolution |
| AXSG0200–AXSG0201 | TX0840–TX0841 | Code emission and compiler input reads |
| AXSG0300–AXSG0306 | TX0850–TX0856 | Styles and control themes |
| AXSG0400–AXSG0404 | TX0860–TX0864 | Include resolution |
| AXSG0500–AXSG0506 | TX0870–TX0876 | Template checks |
| AXSG0600–AXSG0601 | TX0880–TX0881 | Routed events and generated URI registration |
| AXSG0700–AXSG0701 | TX0890–TX0891 | Hot Reload fallback and duplicate generated sources |
| AXSG0800–AXSG0801 | TX0894–TX0895 | Compiler metrics |
| AXSG0900–AXSG0933 | TX0900–TX0933 | Project configuration and transform rules |
| AXSG9000 | TX0999 | Internal compiler error |

For example, `TX0801` reports malformed XML at the authored XAML location.
`TX0841` reports an unreadable compiler input. `TX0916` identifies invalid
configuration JSON.

## XAML types and members

### TX0001

Use x:Code only in a file with a class-backed root. Move code for classless markup to a C# type.

### TX0101

Typed XAML could not resolve a XAML type. Check the element name, namespace mapping, and assembly reference.

### TX0102

The XAML type has no matching property or event. Check the member name and its owner, particularly for attached members.

### TX0103

The event handler could not be used. Check its name and signature against the event delegate and ensure it is available on the code-behind class.

### TX0200

A declared data or row type could not be resolved. Check the CLR type name and namespace mapping. See [namespace declarations](SimpleXaml.md#share-namespace-declarations).

For [`tx:Scope.DataType="Auto"`](DataType.md#infer-the-root-type-from-a-constructor), check that every constructor assigns the same model type to the root `DataContext`. Name the model type explicitly when the view uses another initialization pattern.

### TX0204

Typed XAML could not resolve a type used as a value. Check the type name and its namespace mapping.

### TX0205

A markup extension name matched more than one candidate. Use an explicit namespace prefix and an unambiguous extension type name.

### TX0216

An x:Static reference could not be resolved or used. Check the qualified type and accessible static field, property, or enum member.

### TX0217

A runtime name could not be used. Check the reported name, its syntax, and other names in the same XAML namescope.

## Bindings and expressions

### TX0201

Typed XAML could not compile a reactive expression. Check its syntax and the properties on the declared model. A misspelled model property such as `ItemCoutn` in `ItemCoutn > 0` is underlined when the compiler can locate it in the original XAML. The diagnostic suggests `ItemCount` if it is the only close match among readable properties. See [display expressions](SimpleXaml.md#put-small-display-expressions-in-xaml).

For [validation expressions](SimpleXaml.md#show-a-typed-validation-error),
use one readable property on a model implementing `INotifyDataErrorInfo`.
`HasError` also accepts a control name in the same
XAML namescope. Use `tx:Visible` for a visibility target and `tx:Not` for
a Boolean target such as `IsEnabled`.

### TX0202

A binding or related markup extension has invalid options or arguments. Check the argument names and values shown in the diagnostic.

### TX0210

An ordinary `{Binding}` path does not match its declared source type.
Check the underlined member and the type of its owner. For example,
`DataContext.Customer.Naem` may need `DataContext.Customer.Name`.
WPF still resolves the binding at runtime.

The optional [`TypedXamlValidateBindings` check](SimpleXaml.md#check-the-same-binding-at-build-time)
runs during Native compilation even when Roslyn build analyzers are disabled.
The build and the editor can point to the missing member in simple paths,
including literal `Path` attributes on `Binding` elements.

To fail a build on this warning, run `dotnet build -warnaserror:TX0210`.
The Native build reports it through MSBuild, so the C# setting
`TreatWarningsAsErrors` alone can leave it as a warning.

### TX0215

A compiled binding could not be generated. Check the path, source type, binding mode, and target property in the diagnostic. See [compiled bindings](SimpleXaml.md#check-the-same-binding-at-build-time).

For [`{tx:Bind #Editor.Text}`](SimpleXaml.md#bind-to-a-named-element-or-ancestor),
check for one unconditional `x:Name="Editor"` or `Name="Editor"` in the same
namescope. Then check that the named control has a `Text` property. Remove
any additional `ElementName` or `RelativeSource` argument.

For a page with `DataContext = this`, check the [fixed model requirements](SimpleXaml.md#read-a-views-own-model)
and specify the read mode explicitly on `ViewModel.Property`.

If the message asks for an explicit type inside an item template, check
which collection supplies its rows. A derived view can hide a collection
on the named root. Declare the shared row type on the template with
`x:DataType`, or use WPF `Binding` when the rows have no common contract.
See [row type inference](SimpleXaml.md#infer-a-row-type-from-itemssource).

For [optional controls](Controls.md), check `Field.Bind` paths and missing,
repeated or misspelled `Editor.For` names. Use one property name in
`Editor.For`. A `Field.Bind` path can include dots. When you bind
`PropertyGrid.SelectedObject` to a typed property, check the members of
that property's type.

For a supported attribute path with a unique compiler-verified replacement,
the optional [Visual Studio Quick Actions extension](Migration.md#convert-a-binding-from-visual-studio) can correct the misspelled property.

## Values, resources, and templates

### TX0212

A property TypeConverter could not convert a literal. Check that the value uses a format the converter accepts.

### TX0213

A WPF resource key could not be used. Check the key's syntax or type and the resource declaration identified in the message.

### TX0214

The generated template cannot apply the specified property element. Check whether the element belongs to the template body or a template property supported by the selected backend.

### TX0218

Native preparation rejected the XAML construct or could not preserve its ownership. The diagnostic identifies the unsupported target, directive, or markup shape.

For [search, text selection and window placement](SimpleXaml.md#search-a-combobox-copy-text-and-restore-a-window),
use a literal `True` or `False` on the matching control in a class-backed view.

For [collection queries](SimpleXaml.md#search-and-group-a-collection), bind
`ItemsSource` directly with `tx:Bind`. Pair `Search` with `SearchMembers`.
Use direct, readable string properties for search and a Boolean property
for `Filter`. Separate [sort or group keys](Collections25.md)
with commas. Each list must have unique keys. Only sort keys accept `asc` or `desc`.
Pair live sorting, grouping or filtering with the corresponding query. Use
`LoadingText` with `Loading`, and choose either `Header` or `AutoHeader`.
For [deferred images](SimpleXaml.md#defer-thumbnail-bindings), use phase
`1` and a simple stock WPF source binding such as `{Binding Thumbnail}`.

For [master-detail views](Details25.md), name a stock selector with a typed
items source and give the detail a single visual child. For inline `When`,
use a notifying model and a readable Boolean property.

For [control flow](ControlFlow.md), give each branch one visual child.

| Directive | How to fix it |
| --- | --- |
| `tx:If` | Use one visual child and at most one `tx:Else`. |
| `tx:For` | Use one item visual. To add `tx:Empty`, remove explicit `Style`, `Template` and inline state setters from `tx:For`. |
| `tx:Switch` | Bind `Value` to a typed property. Add at least one `tx:Case` with a unique `Is` value and at most one `tx:Default`. For an enum, use the member names. |
| `tx:Match` | Bind `Value` and add at least one `tx:When Type="..."`. Put more specific types first. Remove duplicate or unreachable cases and keep at most one `tx:Default`. |
| `tx:Await` | Use `Task="LoadOrderTask"` or `Task="{tx:Bind LoadOrderTask}"` for a `Task<T>` property. Remove options such as `FallbackValue`. Keep one `tx:Loaded` and at most one each of `tx:Loading`, `tx:Error` and `tx:Canceled`. |

Each `tx:Match` type must be closed and compatible with `Value`. Static
types, `ref struct` and `Nullable<T>` cannot be case types.

For [automatic forms](SimpleXaml.md#build-a-responsive-form), remove explicit
row definitions, positions, spans and splitters when using automatic placement.
Give `StackBelow` a positive width and declare at least two columns.
Use a literal gesture and an explicit `Command` on a shortcut button.

For [compact Grid layout](SimpleXaml.md#shorten-grid-layout), specify each
property once. For example, `tx:Grid.Cell="1,0"` already sets both
`Grid.Row` and `Grid.Column`. Put it on a child of the grid. Use finite,
nonnegative gaps and literal positions on the spaced axis. A GridSplitter
on this axis needs explicit spacer definitions.

Set [the update trigger](SimpleXaml.md#set-live-editing-once-per-view) on
the root of a class-backed view. For [search and empty states](SimpleXaml.md#show-a-placeholder-and-an-empty-list)
use a TextBox for the hint and selection options and an ItemsControl
for the template. Supply a Boolean literal for select-all and a WPF
resource reference for the empty template.

Give [`tx:Label.For`](SimpleXaml.md#connect-a-label-to-its-input) one literal
UI element name in the same namescope and omit `Label.Target`. Set
[`tx:Form.IsTextReadOnly`](SimpleXaml.md#make-form-text-read-only) to a Boolean
literal or a typed Boolean value. Use distinct, direct row properties for
[`tx:DataGrid.Columns`](SimpleXaml.md#infer-a-row-type-from-itemssource).
Remove explicit columns or keep the explicit markup and omit the shorthand.

For [editable compact columns](SimpleXaml.md#edit-compact-columns), use
`Editable="True"` or `IsReadOnly="False"`, never both. Use a literal
Boolean and bind a writable row property. The [grid](GridEditing.md)
accepts strings, numbers, Booleans, enums, dates and times, including nested paths.
Use `Format` on read-only text or editable numeric, date and time columns.
Use `Editor` for a custom editing template.

For [column summaries](GridEditing.md#summarize-the-filtered-rows), use
`Sum` or `Avg` on a number and `Min` or `Max` on a comparable value.
Remove any conflicting `HeaderTemplate`. Calculated summaries accept numeric
row expressions. Keep nullable operands nullable or supply a default with
`??` before conversion.

For `Searchable`, supply `Search` on the grid and bind a string property
such as `Address.City`. A key-backed lookup needs a bound list and a string
`DisplayMemberPath` to search the displayed labels.

For [`ui:Form.GuardSelection`](Forms.md#protect-a-draft-when-switching-rows),
use a read-only, single-selection grid with full rows and
`IsSynchronizedWithCurrentItem="False"`. Bind `SelectedItem` with
`Mode=TwoWay, UpdateSourceTrigger=Explicit`.
For [`tx:Form.IsDirty`](Forms.md#track-unsaved-input), use a typed two-way binding
to a writable, non-nullable Boolean property on the view model.

Use exactly one Boolean dependency property per
[`tx:When`](SimpleXaml.md#write-a-compact-style-or-control-template).
For example, `<tx:When IsEnabled="False" Opacity="0.5" />` is valid.
Two Boolean attributes make the condition ambiguous. Use a WPF `Trigger`
with explicit setters in that case. For `tx:Set`, check that the named
child belongs to this template and supports each property you set.

### TX0219

The first member of a simple `ElementName` or `RelativeSource Self` path
could not be found on the known WPF element. Check its spelling and the
binding source. The development compiler and editor underline that member in
ordinary bindings and the `tx:Self` shorthand when its authored location can
be verified. This advisory is part of `TypedXamlValidateBindings`.

### TX0220

Typed XAML could not assign inline text to this target. Use a scalar property element when the text belongs to a specific property.

### TX0221

The property cannot receive the scalar object value as written. Check that the property is writable and that the supplied type is assignable.

### TX0222

The property or event cannot be accessed as written. Check the member's accessibility and owner.

### TX0223

The dependency-property assignment cannot be generated. Check the dependency property, its target, and whether the supplied value can be applied.

### TX0224

A stock WPF target such as `TextBox.Text` binds TwoWay by default, but the
ordinary binding has a read-only source. Use `Mode=OneWay` for display or
provide a public setter for editing. The warning
requires a path whose runtime receiver types cannot change which property WPF
selects. For example, a derived view model can hide a get-only base property
with a writable property of the same name. This advisory is part of
`TypedXamlValidateBindings`.

### TX0225

The bound generic command cannot accept the supplied argument.
[Enter to submit](SimpleXaml.md#submit-a-search-on-enter) supplies `null`
and [row double-click](SimpleXaml.md#reveal-and-open-rows) supplies the
clicked item. For an explicit `CommandParameter`, compare its value with
the argument type on
the CommunityToolkit relay interface, Prism `DelegateCommand<T>`, or ReactiveUI
`ReactiveCommand<TParam, TResult>`. For an object-valued WPF command parameter,
an untyped XAML literal is a string. To pass a Boolean to a command expecting
`bool`, use a `System.Boolean` property element. A custom control can also
coerce the parameter before the command sees it. Native also checks
Prism 9's `AsyncDelegateCommand<T>`. For example, an untyped literal such as
`CommandParameter="SelectedRow"` passes the text itself. Use
`CommandParameter="{tx:Bind SelectedRow}"` to pass the row object.

For a command taking `Visibility`, pass an enum member such as
`CommandParameter="{x:Static Visibility.Hidden}"`. Native checks
the enum type and underlines an incompatible member reference in the editor.
[Typed command parameters](SimpleXaml.md#check-a-command-parameter)

### TX0226

Native could not lower StackPanel spacing or inline state setters. Set `tx:StackPanel.Spacing`
once with a finite nonnegative length on a WPF StackPanel. The shorter
`tx:Spacing` spelling remains available at build time. For a positive gap, use a literal orientation and supported numeric
margins on children that receive the gap. Use stock WPF margins for dynamic
values or layouts that depend on runtime state.

For inline state setters (`Hover.*`, `Focus.*`, `Pressed.*`, `Disabled.*`, `Checked.*`, `Selected.*`),
do not combine them with an explicit `<Element.Style>` property element on the same control;
use `Style="{StaticResource ...}"` (which is preserved via `BasedOn`) or write a full `<Style>`. Write the base value as an attribute too. A state setter cannot override a base value
from a property element such as `<Button.Background>` or a `TemplateBinding`. The property must be a writable
dependency property. Events, `Style` and read-only properties such as `IsMouseOver` are reported.

State setters compile to a style on the element. On standard WPF controls such as `Button`, `TextBox` and `TextBlock`,
that style extends the implicit style in scope. WPF has no default style to extend for `Border`, panels, `ListView`
and custom controls. Give those an explicit `Style` if they also need a shared implicit style.

Buttons and separators directly inside a `ToolBar`, and separators inside a menu or `StatusBar`, keep the style that
their container gives them. As in WPF, a `TextBlock` inside a template ignores implicit `TextBlock` styles from outside
the template, unless they are in the application resources.

WPF's stock `Button` template paints its own hover and pressed background, so `Hover.Background` has no visible
effect there. Use `Hover.Opacity`, another property the template respects, or a template that binds `Background`.

### TX0227

Native `{tx:Resource Key}` requires one literal string key. Check the nearest XAML resources, merged dictionaries, and application resources for the exact spelling. If the key exists, use a resource whose value can be assigned to the target property. Use WPF's `StaticResource` for nested markup or keys supplied by another extension.

For a directly applied WPF style, the style's `TargetType` must accept the
control. For `Style.BasedOn`, the base style must accept the derived style's
target type. When assigning the stock `Control.Template` property, a
`ControlTemplate` with a known explicit target must accept the receiving
control. For a direct `Template` setter in a stock style, the style and
template target types must have a compatible control type in common.
Native reports these mismatches when the targets and lookup can be resolved.

### TX0228

Native preparation could not verify a resource key or its value type. It checks supported string keys, value types, and literal merges from the BAML packaged in a resolved project reference. Edits to the source take effect after that reference is rebuilt. Unrecognized BAML layouts and runtime-provided value types remain unverified. It defers dictionaries with unavailable build evidence, including packaged dependencies, custom `ResourceDictionary` instances, and resources supplied by a markup extension or application code. The prepared markup uses WPF's `StaticResource`; verify that WPF can resolve and assign the resource in the running application.

### TX0229

The compiled view declares or uses the 0.1 Typed XAML namespace. Change its
`xmlns` declaration or assembly `XmlnsPrefix` mapping to `urn:typed-xaml`.
Use an explicit `Mode=OneWay` where the old default direction matters.

### TX0230

A selector's `DisplayMemberPath` or `SelectedValuePath` contains a member
that could not be read on the known item type of its `ItemsSource`. Check
the property names along that path. This advisory is part of
`TypedXamlValidateBindings`.

### TX0231

Two available dictionaries contribute distinct declarations of the same string
key to one merge. The message identifies both declarations. Check that
the higher-priority declaration is the intended override. When a dictionary
loads a `Source` and appends `MergedDictionaries`, keys defined directly in
the source win first, followed by appended merges and then the source's own
merges.

### TX0232

A stock resource dictionary contains two explicit declarations of the same
string key. Rename or remove one declaration. String keys are case-sensitive.
The resource-key audit recognizes literal keys and public string constants
referenced through `x:Static` on a type in the current project.

### TX0233

For `tx:Handler` on `AutoCompleteBox.SuggestAsync` or
`MultiSelectComboBox.SuggestAsync`, use a public or internal instance method
on the typed view model. It must accept a string and a `CancellationToken`
and return a task containing a [typed sequence](InputControls.md#typed-suggestions).

For `tx:Handler` on a [form](Forms.md), use a method name with a typed
`Edit` binding. The public or internal instance method on the form's outer
view model must take the exact draft type and a `CancellationToken`.
`Validator` returns `Task<IEnumerable<FormError>>` and `SaveHandler`
returns `Task<FormSaveResult>`. Omit parentheses and arguments in XAML.

A `tx:Call` binding could not be compiled. Check the event or command,
the declared source type, and the method and argument types in the diagnostic.
Arguments can be view-model properties, literals (strings, Booleans, numbers,
`null`), named arguments, or enum members matching the target parameter type;
an ambiguous unqualified enum reference across candidate overloads asks for a
qualified enum type name. Multi-hop member chains guard intermediate reference
receivers against `null` at runtime.
A `When` guard requires a Boolean expression. It supplies `IsEnabled` on an
event binding and `CanExecute` on a command. For a `tx:Call` command, pass
arguments inside the call and remove `CommandParameter` and `CommandTarget`.
For `Parent.Return(Item)`, check the list's data type and the item type
inside its inline `DataTemplate`. Keep the original row as the button's data
context. [Parent commands](SimpleXaml.md#call-the-parent-view-model-from-an-item-template) ·
[Typed commands](SimpleXaml.md#call-a-view-model-method-from-a-command) ·
[Typed event calls](SimpleXaml.md#call-a-view-model-method-from-a-wpf-event) ·
[Typed keyboard shortcuts](SimpleXaml.md#call-a-view-model-method-from-a-keyboard-shortcut)

### TX0234

The type supplied to a named [data template](SimpleXaml.md#share-a-typed-template-across-views)
cannot satisfy its declared model type. For example, a list of `Location`
records cannot use a checkout template requiring `Checkout`. Check the
reported `ItemTemplate` against the element type of `ItemsSource`, or
`ContentTemplate` against the type of `Content`. Change the resource key,
the source binding or the template's type declaration. This check also
covers bound headers and templates for known DataGrid and GridView rows.

With the Visual Studio extension, put the caret on the resource key and use
`Ctrl+.`. **Use compatible data template** appears only when one visible
key is proven safe for the supplied model. If several templates fit,
use `Ctrl+Space` on the key and choose one.

This check applies to resolvable literal `StaticResource` and `tx:Resource`
references on stock controls in typed Native pages. A model might arrive
through a subtype, a converter, a custom control, a container style that
redirects the displayed content or a runtime-selected resource. In uncertain cases WPF makes the choice at runtime. A typo in a
compiled template binding is reported separately as [TX0215](#tx0215) in
the dictionary.

### TX0235

A control member or markup extension already owns a shorthand name.
Check which behavior you intended. Qualify the Typed XAML form or use
[the project settings](EditorCompatibility.md) to disable that shorthand.

### TX0236

The compact view has no unique matching class in its companion file.
Declare `x:Class` or check that the corresponding `.xaml.cs` file is included
in the project and contains one matching partial class.
See the [compact view example](Upgrade2.md#try-a-compact-view).

### TX0237

Two buttons in the same view declare the same shortcut. The warning points to
the second button and names the first line. Use distinct gestures if both
buttons can run at once. `Ctrl+Shift+S` and `Shift+Control+S` count as the same
gesture. WPF key aliases such as `Ctrl+Enter` and `Ctrl+Return` also conflict.
The check skips templates, resources, popups and context menus.
It cannot detect conflicts across separate views in a window.
See [form shortcuts](SimpleXaml.md#build-a-responsive-form).

### TX0238

The template contains a named part of an incompatible type, or omits a
part explicitly marked required. Check the template target, part name and
element type. For example, `SearchBox` expects a `Button` named
`PART_ClearButton`. A nested template has its own namescope.
See [component contracts](Components.md#shorter-template-contracts-in-28).

### TX0239

A literal `StaticResource` resolves to a value incompatible with its
target. For example, a brush cannot supply a button's `Style`. Check which
dictionary supplies the key and whether the style targets that control.
Unknown keys and `DynamicResource` stay with WPF. Both TX0238 and TX0239
run on XAML already selected for Native preparation. They do not enable
processing on additional pages.

### TX0240

A Boolean [visual state pair](Components.md#shorter-template-contracts-in-28)
names a missing state or two states in different groups. For example,
`[VisualState("Open", "Closed")]` expects both names in one
`VisualStateGroup` on the template root. Check case and spelling.
The check skips templates without explicit groups, custom visual state
managers and unresolved state names. Runtime templates remain WPF's responsibility.

### TX2500 through TX2507

Check the [fix for your component diagnostic](Components.md#diagnostics).
These codes cover generated properties, view registrations, template parts,
routed events and reactive members.

### TX2508

A reactive declaration compiles but has no effect. `[DependsOn]` belongs on a property with a getter body, a command
guard or a method that one of them calls. `[Component]` sets the data context only for `Window`, `UserControl` and
`Page`, and only if the class and its base leave `OnInitialized` free. On a `UserControl` or `Page`, set
`DataContext` on the root content element to preserve the parent's bindings on the control.

### TX2509

A computed property or command guard reads a plain field or automatic property. Nothing announces a change to it, so
the property or button can show an old value. Mark the member `[State]`, or add `[DependsOn]` for the state that changes
with it. The message also appears if a getter reads a collection's backing field in a class that inherits
`PropertyChanged`. Read the generated property instead. Reading `IsRunning` of a command, or a collection or nested
model that a base class owns, is reported too. A hand-written property that raises `PropertyChanged` itself does not
refresh generated properties that read it. Add `[DependsOn]` there.

### TX0241

Set both `TypedXamlDirectBindings` and `TypedXamlDirectBindingsReport` to
`true` to see an informational summary for each view and one decision for
each compiler-owned binding in XAML order. The report gives the engine,
a stable reason code and the authored value range. A suggestion appears
when the compiler can offer a safe next step.

For example, a `TextBlock` reading a string can use `[direct-one-way]`.
An editable `TextBox` reading the same property uses `[two-way-disabled]`
until direct editing is enabled. A binding using a custom converter still
reports `[converter]`. Keep WPF when you depend on its conversion or
validation behavior.

For a list, check both decisions. If the selection reports
`[selection-items-source]`, read the `ItemsSource` decision. A
`[selection-pair]` message includes the underlying cause when known,
such as a `SelectionChanged` handler that expects the source to have
been updated already. See [nullable selection](Upgrade3.md#select-by-nullable-value-in-32).

`[notify-data-errors]` means WPF owns the live validation state. Retain
that binding if the form needs error adorners, cancellation or the
`BindingExpression` associated with a validation error.

Hover a typed binding in Visual Studio or run
[`dotnet typed-xaml fix App.csproj --json`](Migration.md#preview-and-verify-binding-repairs)
to inspect the same decisions.

### TX0242

Two or more `ResourceDictionary` files sharing the same
[`tx:ThemeGroup`](SimpleXaml.md#verify-theme-dictionary-parity-with-txthemegroup)
name are out of parity. Either one dictionary omits a resource key declared by
a peer dictionary in the same group, or the same key resolves to incompatible
types across dictionaries.

Parity follows `MergedDictionaries` and literal `Source` links. It compares
string, `x:Static`, `{x:Type ...}`, and `DataTemplateKey` keys. Without an
explicit `x:Key`, a `Style` uses its `TargetType` as the key.
A `DataTemplate` or `HierarchicalDataTemplate` uses a separate template key
based on its WPF `DataType`. A literal XML name and a CLR type produce
different template keys. The compiler-only `x:DataType` has no effect on keys.

Exact type matches, inheritance relationships, and types in the same WPF resource family
(such as `SolidColorBrush` and `LinearGradientBrush` under `Brush`, or
`Effect`, `Geometry`, `ImageSource`, `Transform`, `Drawing`,
`EasingFunctionBase`, `IValueConverter`, `IMultiValueConverter`,
`DataTemplateSelector`, and `StyleSelector`) are compatible. Add the missing
key or align the resource type across every dictionary in the theme group.

Place the caret on the `ResourceDictionary` start tag or
`tx:ThemeGroup` in Visual Studio. Press `Ctrl+.` and choose **Add missing
resource 'Key' from 'Peer.xaml'** to copy the entry in one undo step.
If it uses `StaticResource`, add the referenced keys first.

The loaded target frameworks must agree on the edit. The action skips
incompatible types and entries that would depend on missing namespace
prefixes or a different localization source. If the action is unavailable,
check relative paths, event handlers and other dependencies before adding
the resource manually.

### TX0243

A compile-time checked
[`tx:LocSource` / `{tx:Loc Key}`](SimpleXaml.md#localize-strings-with-txlocsource-and-txloc)
localization declaration or lookup failed validation. Check that:

- `tx:LocSource` appears once as an attribute on the root element and resolves
  to an accessible, non-generic type exposing a `public static ResourceManager`
  property (for example, a generated `.resx` class such as `local:Strings`).
- Use `{tx:Loc Key}` or `{Loc Key}` directly on a property attribute. A plain
  lookup also accepts `Key=...`. Nested markup extensions, conditionals and
  `<tx:Loc>` object elements are unsupported.
- Write a formatted lookup as `{Loc LoansDue, Count, NextLoan.Due}`.
  Supply the literal key first and a property path after each comma.
  For an unknown property, see [TX0215](#tx0215).
- The key matches a `public static string` property on the `tx:LocSource` type.
  When one close match exists, the error suggests the intended property name.

### TX0244

The [optional translation check](SimpleXaml.md#check-satellite-translations-at-build-time)
found a problem in a `.resx` file.

- For a missing translation, add the key to the indicated satellite using
  the same spelling and case as the neutral key.
- For a formatted lookup, check that the neutral `.resx` still has
  the referenced string, even if the property exists on the resource class.
  Check the placeholders in the indicated neutral or translated string.
  For example, `{Loc LoansDue, Count, Due}`
  requires both `{0}` and `{1}`. You can reorder or repeat them, including
  formats such as `{1:d}`. Remove extra indices and double literal braces.
- If the file could not be checked, correct the reported XML or file access
  problem first.

`TypedXamlCheckTranslations` defaults to `false`. With it enabled, each
existing satellite is checked independently, even when a parent culture
supplies a fallback. TX0243 still checks the keys used by `{Loc Key}` against
the resource class regardless of this setting.

To fail the build on these warnings, add `TX0244` to `WarningsAsErrors`.
With `TreatWarningsAsErrors` enabled, add `TX0244` to `WarningsNotAsErrors` to
keep it as a warning. Add it to `NoWarn` to suppress it.

### TX0245

A [switch with `Exhaustive="True"`](ControlFlow.md#check-for-missing-enum-cases-38)
omits one or more named enum values. Add one `tx:Case` per reported value,
or remove `Exhaustive` if the switch intentionally handles only part of the
enum. A `tx:Default` branch still handles unmatched input and does not silence
the warning.

In Visual Studio, use **Add missing enum cases** on the switch header.
Replace the generated empty borders with your UI before relying on the new
branches. Use `WarningsAsErrors` with `TX0245` to enforce coverage in CI.

### TX0246

A [conditional branch](ControlFlow.md#keep-pending-text-when-a-branch-closes)
can remove a `TextBox` before it sends pending text to the model. This
warning checks writable `Text` bindings using `{tx:Bind}` or `{Bind}` inside
`tx:If`, its `tx:Else` branch, and `tx:Load`. It accounts for the view's
binding defaults and `LiveEditing`. It skips read-only, disabled and hidden
editors, explicit styles, local implicit styles, separate templates and
bindings that update on each change.

Use `UpdateSourceTrigger=PropertyChanged` when partial input is valid.
Otherwise commit before removing the branch or keep the editor mounted
with `Visibility`. Use `NoWarn` to suppress `TX0246` or `WarningsAsErrors`
to promote it. `TreatWarningsAsErrors` alone can leave it as a warning
during Native preparation.

### TX0247

An observable property changes, but a computed property used by the view
may keep showing its previous value. In this example, changing `Quantity`
must also announce a change to `Total` for `Text="{Bind Total}"` to refresh.

```csharp
public sealed partial class Line : ObservableObject
{
    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(Total))]
    private int quantity;

    public decimal Total => Quantity * 10m;
}
```

The warning points to the XAML consumer. Add the dependent notification to
the CommunityToolkit.Mvvm observable field or partial property, as above.
Check for existing custom notifications before adding one. A one-time read
does not need a notification. The compiler cannot infer the behavior of
arbitrary C# methods or event handlers.

### TX0248

For [typed suggestions](InputControls.md#typed-suggestions), make sure the
bound `SelectedItem` property or `SelectedItems` collection accepts the
item type returned by `ItemsSource` or `SuggestAsync`.

A typed binding supplies a value that a custom control's registered
dependency property cannot accept. For example, a customer picker with a
`Customer` selection cannot display a `Supplier` from `Selected="{Bind Supplier}"`.
Bind the correct property or supply an explicit converter. The check uses
the registered property type when the compiler can establish it from
source. If your app installs a type converter at runtime with
`TypeDescriptor.AddAttributes`, the compiler cannot see it. Specify a
`Converter` on the typed binding or use ordinary `{Binding}` for that
property to retain WPF's runtime conversion behavior.

### TX0249

The compiler could not construct or verify a [generic child control](WpfCompatibility.md#generic-controls).
For `tx:TypeArguments="Auto"`, bind a single collection with a known item
type, for example `ItemsSource="{Bind Suppliers}"`. If the collection type
is only known at runtime, specify `tx:TypeArguments="local:Supplier"`.
Check the number of arguments, the constructor and generic constraints,
and any type declared on `ItemTemplate`. Use `x:TypeArguments` on a
generic root with `x:Class`.

### TX0250

Check the [paged grid](LargeData.md#page-a-read-only-grid) and its source.
Use a typed `PagedRows` collection, read-only columns such as
`<Column Bind="Equipment" />` and row virtualization. Send filtering
and ordering to the provider with `ui:Paging`. Use a separate edit form.
Local searches, filter headers and summaries can scan unloaded rows.
Combining `SelectedValue` with a nonempty `SelectedValuePath` can also
scan the full result when the grid loads or refreshes, even with
`Mode=OneWayToSource` or `SelectedValue="{x:Null}"`. Use
[`LoadByKeyAsync`](LargeData.md#select-a-record-by-key) to select by key.

See [component diagnostics](Components.md#diagnostics) for property metadata, template parts,
routed events and conflicts in the view registry.

## Build configuration and Native preparation

### TX0300

XAML selection failed. Check the reported project option or item metadata, XML, and Link or TargetPath value.

### TX0301

An explicit selection requires a supported class-backed XAML item. Set x:Class where appropriate or remove the item selection. Native supports classless ResourceDictionary pages.

### TX0302

If two [names for a setting](Migration.md#upgrading-project-settings) have different values, keep the preferred name with the intended value and remove the old one.

For retired project properties and item settings, use
`TypedXamlEnabled` to control whether the package runs.
Use `TypedXamlGlobalXmlnsPrefixes` for namespace aliases and declare
`x:Class` explicitly. Set `TypedXamlCompile` on `Page` and
`ApplicationDefinition` items to override automatic discovery.

### TX0303

Retired [SourceGen](SourceGen.md) check for `StartupUri`.

### TX0304

For a `Page` override of [active branch tracking](Upgrade3.md#skip-updates-from-inactive-branches),
specify `TypedXamlActiveBranches="true"` or `TypedXamlActiveBranches="false"`.
Remove the metadata to follow the project setting.

Remove reserved symbols from `DefineConstants` and compiler response files.
The build uses `__TYPEDXAML_WPF_MARKUP_PASS2` for temporary WPF assemblies.
The [verification CLI](BindingProfiler.md#verify-a-wpf-interaction) sets
`TYPEDXAML_WPF_VERIFY` only while compiling a scenario to select its
entry point.

Check that the project uses C# and WPF. Remove `TypedXamlBackend`. Existing `Native` values are accepted for compatibility. If the error reports a missing compiler host, check the package installation.

### TX0305

Retired [SourceGen](SourceGen.md) check for BAML embedding.

### TX0306

If the message names a file that changed during Native preparation, let the save or code generation finish and rebuild. The last successful build remains available. For other host failures, the message identifies the problem with manifest ownership, compiler loading, cancellation, or cleanup. See [Native publication](NativePublication.md).

### TX0307

Native design-time output could not be isolated or restored. Check whether a global override makes IntermediateOutputPath or GeneratedMSBuildEditorConfigFile read-only.

### TX0310

Typed XAML could not initialize the stock WPF markup task adapter. Check the WPF SDK toolchain and the inner error.

### TX0311

Typed XAML could not update or restore C# diagnostic locations for generated WPF code. Inspect the inner error and the generated files under the intermediate output directory.

### TX0312

Retired [SourceGen](SourceGen.md) signing check. Native uses WPF's signing pipeline.

### TX0313

The editor could not read a selected XAML document. Check that the file still exists and can be read. Typed XAML continues checking the other documents.

### TX0314

A Typed XAML compiler callback failed unexpectedly. The message identifies the stage and exception. When a file is shown, check that file and include the diagnostic details if reporting a compiler issue. Typed XAML continues processing other files when possible.

### TX0315

Typed XAML could not reserve the intermediate output directory. It waits up to
three seconds for another process. Wait for the other build or Clean to finish.
If the message names global properties, one build requested the same project
twice with different values for them. Pass the same properties to both requests,
or configure a separate
`IntermediateOutputPath` for each project and target framework. If the
diagnostic identifies another project’s publication, use the original project
to clean its outputs or give this project a fresh intermediate directory.

### TX0316

Retired [SourceGen](SourceGen.md) check for interrupted BAML rewrites.

### TX0317

Selecting SourceGen or enabling a SourceGen-only option
is a build error. Omit `TypedXamlBackend` to use Native. Remove
`TypedXamlAutoMergeClasslessResources`, `TypedXamlAppendPoweredBy` and
`TypedXamlInferClassFromPath`. Native uses explicit resource dictionaries and
`x:Class`. If you rely on SourceGen, [stay on 0.9.0](SourceGen.md).

### TX0318

Typed XAML 0.8.0 removed Visual Basic support. In C#, remove
`TypedXamlTargetLanguage` or set it to `CSharp`. For a VB application,
[pin 0.7.0 or use standard WPF](SourceGen.md#visual-basic-projects).

## Runtime binding traces

Generated CLR accessors and expression evaluators use WPF's data binding trace
source. Build with the `TRACE` compilation symbol and enable the desired trace
level. The message includes the authored XAML file, line, and column.

When Typed XAML emits a stock WPF path, WPF reports runtime failures for that
path. This includes simple typed `ElementName` and `RelativeSource` paths and
the source path for ancestor visibility.

### TX0401

A reactive expression could not read a required source or produce a target value.
Missing sources such as an unset DataContext are logged at Verbose. An
incompatible source, a null dereference, an unchecked nullable read, or a
supported indexing, cast, arithmetic, or formatting exception produces a Warning.
Formatting includes the expression converter's conversion to text.
WPF receives `DependencyProperty.UnsetValue` and uses the configured
`FallbackValue` or its property default. An expression that evaluates to
`null` still follows WPF's null and formatting rules.
Cancellation and unexpected exceptions propagate.

### TX0402

A generated CLR getter received an incompatible source type or failed while
reading its value. This includes the getters WPF uses to watch for changes
to a reactive expression's inputs. The Warning names the member and failure
type. WPF handles
the original getter exception, including async reads and fallback. Cancellation
and unexpected getter exceptions also reach WPF, and setters use WPF's validation
rules.

### TX0403

A `tx:Async` result binding saw a faulted task or failed to convert a completed
result. The warning includes the XAML location, and WPF uses the configured
`FallbackValue` or the target property's default. The application still owns
observing and handling the faulted task. A status binding can display
`Faulted` as a task state.
