# Upgrading to TypedXaml.Wpf 3.11

**Upgrade the packages first, then try new features one at a time.**
Your existing view models, explicit type declarations and ordinary WPF
bindings still work. Direct bindings remain opt-in. If you're adopting
Typed XAML in a stock app, [preview a migration](Migration.md) first.

| Starting point | Check before upgrading |
| --- | --- |
| 3.10 | [Picker types and save results](#whats-new-in-311). Review the new build defaults if you customize MSBuild. |
| 3.6–3.9 | [Changes since your version](#whats-new-in-310), especially diagnostics, worker notifications and model selection. |
| 3.0–3.5 | Also check [grid alignment and clipboard text](#check-an-existing-grid), [formatting culture](#direct-formatting-in-35) and [expanded direct coverage](#direct-datagrid-cells-and-datatriggers-in-36). |
| 2.x | Review [six two-way defaults and duration parsing](#4-control-defaults) in the optional Controls package. |
| 1.x | Decide whether to [keep explicit syntax defaults](Upgrade2.md#upgrade-an-existing-project) before changing versions. |
| 0.x or SourceGen | Check [retired settings and earlier releases](Migration.md#upgrading-project-settings) first. |

<a id="install-3100"></a>

## Install 3.11.0

Run from the WPF project directory. Use the same version for the packages
you already reference. For a local build, add the folder containing its
packages to your NuGet sources first.

~~~powershell
dotnet add package TypedXaml.Wpf --version 3.11.0
~~~

If you already use the optional Controls package, also run
`dotnet add package TypedXaml.Wpf.Controls --version 3.11.0`.
Then run `dotnet build`.

If you use central package management, update the corresponding
`PackageVersion` entries in `Directory.Packages.props`. Keep the
[CLI and Visual Studio extension](Migration.md#install-the-cli-and-visual-studio-extension)
in step with the compiler. For a local tool manifest that already includes
the CLI, run `dotnet tool update TypedXaml.Wpf.Tool --local --version 3.11.0`.

### Upgrade and rollback

1. Rebuild with your current settings. Open a representative view. Try an
   edit, a validation failure, Save and Cancel. If you use a selector,
   switch records with a pending edit.
2. Resolve new diagnostics before changing the binding engine. For a
   previously failing view, [preview a repair](Migration.md#preview-and-verify-binding-repairs).
3. To test direct updates, compare the same interaction with and without
   [direct bindings](#1-opt-in-direct-bindings). The [verification CLI](BindingProfiler.md#verify-a-wpf-interaction)
   can compare a repeatable scenario in both modes.
4. To undo a version-only update, restore the previous package and tool
   versions together and rebuild. If you adopted new APIs or syntax,
   revert those uses first. For a return to unmodified WPF, see
   [ejection](Migration.md#eject-a-native-project).

## What's new in 3.11

### Check existing views

- **Pickers.** `AutoCompleteBox` and `MultiSelectComboBox` can infer the item
  type from a direct `ItemsSource="{Bind …}"` or a typed suggestion method.
  Check literal `DisplayMemberPath` values and selection types. A mismatch
  can produce [TX0248](Diagnostics.md#tx0248). Dynamic data can keep ordinary
  WPF bindings. See [typed suggestions](InputControls.md#typed-suggestions).
- **Builds.** An eligible local C# edit can keep the compiler process while
  rechecking generators and the model. Eligible .NET 10 and 11 library
  builds can [reuse compiled pages](NativeDevelopment.md#reuse-compiled-markup-in-a-retained-msbuild-host).
  Set `TypedXamlReuseMarkup` to `false` to disable page reuse. Set
  `TypedXamlReuseCompilerProcess` to `false` to request a fresh compiler.
  [Build profiling](NativeDevelopment.md#see-why-a-build-regenerated-pages)
  shows which work ran.

### Adopt only what you need

| Task | Change |
| --- | --- |
| Remove a duplicate model declaration | Try [`tx:Scope.DataType="Auto"`](DataType.md#infer-the-root-type-from-a-constructor) on the root if every constructor assigns the same notifying model. Keep explicit types for ambiguous assignments. |
| Bind a named control | `{Bind #LoanForm.SubmitCommand}` addresses a control in the same [name scope](SimpleXaml.md#bind-to-a-named-element-or-ancestor). |
| Show cancellation separately | Add `tx:Canceled` inside [`tx:Await`](ControlFlow.md). Otherwise a canceled task still uses the error branch. |
| Show server errors beside fields | Return [field-specific rejections](Forms.md#handle-a-rejection-from-the-server). Existing save handlers still work. |
| Handle a successful write followed by a failed reload | Offer a [refresh-only retry](Forms.md#retry-a-read-after-a-committed-write). Keep the committed identity for later edits. Only use this result when you know the write committed. |
| Support multiple languages | [Translate built-in labels](Controls.md#translate-control-labels) and keep explicit captions where needed. |
| Check saved expression edits | Run [`dotnet typed-xaml watch MyApp.csproj --check`](ExpressionHotReload.md) on a trusted .NET 10 WPF executable. It builds without launching the app. |
| Decide where to skip inactive work | [Verify multiple scenarios](BindingProfiler.md#run-a-suite-and-keep-profiles), then try [active branches on one page](#skip-updates-from-inactive-branches). |

To return to 3.10, restore explicit model types, expand `#Name.Path` to
`{Bind Path, ElementName=Name}`, remove `tx:Canceled` and restore previous
picker and save handlers. Remove new page metadata and update CLI invocations
that use newer options.

## Earlier 3.x changes that affect upgrades

For full release details see the [changelog](../CHANGELOG.md). Check the
sections newer than your installed version.

### What's new in 3.10

- [TX0247](Diagnostics.md#tx0247) warns about computed values that can go
  stale after a Toolkit property changes. [TX0248](Diagnostics.md#tx0248)
  rejects proven type mismatches on custom dependency properties. For a
  runtime-only conversion, supply a converter or use ordinary `{Binding}`.
- [Generic child controls](WpfCompatibility.md#generic-controls) can use
  `tx:TypeArguments`. Existing concrete subclasses still work.
- If custom tools inspect temporary method bodies, set
  `TypedXamlMarkupReferenceAssembly` to `false`. The final application
  assembly always includes the implementations.
- The optional Controls package includes [paged rows and latest readings](LargeData.md).
  Apps already using lists and property notifications can keep them.

### What's new in 3.9

The shared worker queue also covers eligible triggers. Check any dependency
on dispatcher ordering. Grids still filter on search and apply header text
on the next dispatcher turn by default. See [finding a row](GridEditing.md#find-a-row-without-hiding-the-others)
to keep all rows visible. Use [typed form handlers](Forms.md#bind-typed-validation-and-save-handlers)
to replace delegate casts.

### What's new in 3.8

Generated Boolean checkboxes center in tall rows. Explicit styles take
precedence. [Guarded selection](Forms.md#protect-a-draft-when-switching-rows)
can save before switching rows. Use stable keys when saving replaces a
collection. A [CI baseline](Migration.md#fail-ci-only-for-new-broken-bindings-38)
can limit failures to newly broken bindings.

### What's new in 3.7

[Grid searches](GridEditing.md#search-and-sort) can follow nested paths
and lookup labels. A key-backed lookup still filters by its stored key.
Localized labels accept [typed arguments](SimpleXaml.md#format-localized-labels).
Keep the same placeholder indices across translations. In Visual Studio,
[Type this view](Migration.md#type-this-view-in-visual-studio-37) previews
a whole page.

### What's new in 3.6

[Direct cells and triggers](#direct-datagrid-cells-and-datatriggers-in-36)
cover more display paths. [`tx:Match`](ControlFlow.md#match-on-a-runtime-type)
narrows the model in each branch. [Theme groups](SimpleXaml.md#verify-theme-dictionary-parity-with-txthemegroup)
compare explicit keys, implicit styles and implicit templates. For
[localization](SimpleXaml.md#localize-strings-with-txlocsource-and-txloc)
use the designer property name. Enable `TypedXamlCheckTranslations` to
warn about missing keys in existing satellite files.

### Check an existing grid

If you previously added padding to center single-line generated text,
recheck display and edit mode in tall rows. Stock columns and custom
editing templates retain their own alignment.

`<Column Bind="Rate" Editable="True" Format="N2" />` displays two decimal
places and edits the original number. Copying a formatted or lookup cell
gives its display text. For an importer expecting a raw value, set
`ClipboardContentBinding="{Binding Rate}"` or supply the key property
instead. See [grid editing](GridEditing.md).

<a id="1-opt-in-direct-bindings"></a>

## Opt-in direct bindings

To try direct display updates and see which properties still use WPF, add
the following to the `.csproj`.

~~~xml
<PropertyGroup>
  <TypedXamlDirectBindings>true</TypedXamlDirectBindings>
  <TypedXamlDirectBindingsReport>true</TypedXamlDirectBindingsReport>
</PropertyGroup>
~~~

Rebuild and inspect [TX0241](Diagnostics.md#tx0241) for each decision.
Direct targets have no persistent WPF binding expression. Keep ordinary
`{Binding}` where code uses `GetBindingExpression`, `UpdateSource` or
`UpdateTarget`. To restore the default binding path, disable the opt-in
and rebuild. See [the measured tradeoffs](BindingComparison.md).

### Eligible bindings

- Direct displays support eligible `OneWay` and `OneTime` paths, including
  null-safe reads like `Order.Customer.Name`, inline expressions, `Visible`,
  `tx:Not` and inline data templates. An eligible [named sibling text display](SimpleXaml.md#bind-to-a-named-element-or-ancestor)
  can also update directly.
- Clearing the model restores the dependency property default or applies
  `FallbackValue`. Reattaching the same model preserves `OneTime` snapshots
  and pending single-property lost-focus edits when the text hasn't changed.
  Recycled rows discard old subscriptions and queued updates.
- **Editing stays on WPF by default**, including for projects that enabled
  direct bindings in the 3.0 release candidate. The experimental
  `TypedXamlDirectTwoWayBindings` switch requires `TypedXamlDirectBindings`.
  Eligible targets include `TextBox.Text`, toggle state, slider and scrollbar
  values, selector properties, `DatePicker.SelectedDate` and `Expander.IsExpanded`.

For direct text editing, `LostFocus`, `PropertyChanged` and `Debounce=200`
are supported. A pending debounced edit normally goes to its original model
on a model switch or close. Canceling a modal dialog discards it. Set
`DialogResult = true` to accept. WPF discards pending debounced edits on close.

A model echo of identical text preserves undo and redo. Reusing the same
editor across identical rows can retain history. For a fresh edit session,
use [editors created on demand](SimpleXaml.md#edit-compact-columns). When
incoming text changes, a stock direct `TextBox` with Undo enabled briefly
uses a WPF `OneTime` binding to clear history. A synchronous `TextChanged`
handler can see it. A replacement binding installed by the handler survives.

### When WPF handles the binding

| Situation | Behavior or action |
| --- | --- |
| Explicit sources, custom converters, `RelativeSource`, `Popup.IsOpen`, style setters, unsupported trigger conditions or collection shaping | Expect WPF to handle the affected binding. Check TX0241 for the actual decision. |
| `BindingGroup`, `ItemBindingGroup` or a grid row with pending text | WPF keeps eligible pending edits together for commit or cancel. Immediate property updates outside a group can still run directly. |
| `Delay`, explicit source updates, a XAML change handler, interface or abstract edit paths | These can retain WPF editing. Use ordinary WPF bindings for runtime groups, shared editors outside their group and writes to non-notifying models. |
| Selectors | If either the item source or the selection needs WPF, the pair can stay on WPF. Check searchable combo boxes and editable text. |
| `INotifyDataErrorInfo` on the declared final owner or value, validation rules or exception validation | WPF handles validation. Use `ValidatesOnExceptions=True` for throwing setters. A display-only copy can use `ValidatesOnNotifyDataErrors=False` when you intentionally omit errors. |

Direct writes trace rejected edits and allow retry. A failed getter uses
`FallbackValue` or the property default. Cancellation and critical exceptions
propagate. Direct paths can read nullable `Amount.HasValue` and `Amount.Value`.
For a path shared with stock WPF, bind to `Amount` itself because WPF sees
its boxed value.

Keep WPF in control when runtime code redirects a child's `DataContext`,
keeps a detached subtree alive, adds validation only on a subclass or
depends on change-handler order. Review external styles that change a
selector's behavior and unnamed content under a control with its own XAML.
The compiler only knows the scopes and types visible at build time.

<a id="select-by-nullable-value-in-32"></a>

### Select by nullable value

With both direct options enabled, a single-select `ListBox` can pair
`int` items with an `int?` selection. Clearing it writes `null`. A
non-editable `ComboBox` can also use a nullable key.

~~~xml
<ListBox ItemsSource="{tx:Bind LoanNumbers}"
         SelectedItem="{tx:Bind LoanNumber, Mode=TwoWay}" />
<ComboBox ItemsSource="{tx:Bind Suppliers}" DisplayMemberPath="Name"
          SelectedValuePath="Id" SelectedValue="{tx:Bind SupplierId, Mode=TwoWay}" />
~~~

Use a single stable, read-only or init-only key on a sealed, non-notifying
item. Its type must match the nullable property's underlying type. Ambiguous
pairs stay on WPF. With a bound `SelectedIndex`, direct updates follow moves,
insertions and removals. Bind both properties with `{Bind}`.

A direct selector reads back the accepted key when the setter silently
rejects or normalizes it. WPF can leave the clicked row selected. Keep both
properties on WPF if the app relies on that behavior.

### Rendering and repeated updates

The direct display option includes eligible compiled templates and formatted
value reuse. The [read-only cell renderer](GridEditing.md#direct-display-cells)
and dispatcher queue are separate opt-ins. [Compare the measurements](BindingComparison.md#templates-and-read-only-grids-in-310)
before choosing them. A `tx:Match` branch can reuse simple display trees.
Switching branches discards editors. Keep draft values on the model.

### Compiled display templates

A simple typed `DataTemplate` can construct its visual tree in generated C#.

~~~xml
<DataTemplate DataType="{x:Type local:OrderEditor}">
    <Border Background="#FFF1F5F9" Padding="6,3" CornerRadius="3">
        <TextBlock Text="{tx:Bind Name}" FontWeight="Bold" />
    </Border>
</DataTemplate>
~~~

Look for `compiled-template` in TX0241. Supported panels, borders, text
and line icons can reuse literal values, frozen brushes and eligible frozen
geometries. Culture-sensitive labels use a `TextBlock` subclass with a local
dynamic reference to the implicit `TextBlock` style. A direct `OneTime`
string retains its snapshot across language changes until the model changes.
Names, template triggers or unsupported markup can keep WPF template
construction while individual bindings still run directly.

<a id="direct-datagrid-cells-and-datatriggers-in-36"></a>

### Direct DataGrid cells and DataTriggers

An eligible compact path column follows changes to each notifying segment
of `Customer.Name`. A missing customer shows an empty value. Read-only
expression columns can use `Bind="{= Price * Quantity}" Format="N2"`.
Editing and clipboard operations on path columns keep WPF bindings.
Replacing a path column's `Binding` in code also restores WPF display.
See [cell eligibility](GridEditing.md#direct-display-cells).

Inside a typed `DataTemplate` or `HierarchicalDataTemplate`, direct
conditions can mix paths and expressions. Use a child's inline
`Style.Triggers` or a named target in `DataTemplate.Triggers`.

~~~xml
<DataTemplate DataType="{x:Type local:OrderEditor}">
    <TextBlock x:Name="Label" Text="{Bind Name}" />
    <DataTemplate.Triggers>
        <MultiDataTrigger>
            <MultiDataTrigger.Conditions>
                <Condition Binding="{Bind IsLive}" Value="True" />
                <Condition Binding="{= Price > 100}" Value="True" />
            </MultiDataTrigger.Conditions>
            <Setter TargetName="Label" Property="FontWeight" Value="Bold" />
        </MultiDataTrigger>
    </DataTemplate.Triggers>
</DataTemplate>
~~~

WPF still applies the setters. Eligible literals include `Foreground`,
`Background`, `Opacity`, `Visibility`, `FontWeight`, `FontStyle`,
`TextDecorations` and `IsEnabled`. Later matching setters win. Named
template setters can override a literal on the target. Inline style
conflicts with local values, actions, dynamic resources, collection
`Count` dependencies and `string.Format` can keep a condition on WPF.

Notify every condition that changes, including computed properties.
The trigger can reuse results for inputs that didn't notify. A moved inline
style follows its new child. Named template triggers follow the template
item. [Verify trigger coverage](Migration.md#verify-which-template-triggers-compile-directly)
before measuring the effect.

<a id="direct-formatting-in-35"></a>

### Direct formatting

Use `StringFormat=N2` or a supported single placeholder such as
`StringFormat='Total {0:N2}'`. Leading braces, repeated placeholders,
alignment, custom converters and object-valued display paths can retain
WPF conversion. Unformatted `DateOnly`, `TimeOnly` and `DateTimeOffset`
text uses WPF converters for midnight and minimum values.

Check prices and dates when the UI thread's culture differs from the
view's `Language`. A direct interpolation such as `{= $"{Price:N2}"}`
follows the target language and changes at runtime. A C# interpolation
on the WPF expression path uses thread culture. Use `string.Format` with
an explicit culture if the format must be independent of the engine.

### Skip updates from inactive branches

In 3.11, try one page before enabling `TypedXamlActiveBranches` project-wide.

~~~xml
<PropertyGroup>
  <TypedXamlDirectBindings>true</TypedXamlDirectBindings>
</PropertyGroup>
<ItemGroup>
  <Page Update="Views\Orders.xaml" TypedXamlActiveBranches="true" />
</ItemGroup>
~~~

An omitted page value follows the project, which defaults to off. Use
`false` on a page to override a project-wide `true`. This optimization is
inactive during expression Hot Reload.

~~~xml
<TextBlock Text="{= IsLive ? (HasPrice ? PriceLabel : PendingLabel) : SavedLabel}" />
<tx:If When="{= IsLive &amp;&amp; HasPrice}">
    <Button Content="Refresh" />
</tx:If>
~~~

With `IsLive` false, a `HasPrice` notification alone can skip both
evaluations. Returning to live reads the latest values. Properties shared
between branches, the active guard and dependencies needed to refresh
computed values still count. Short-circuit Boolean operators follow the
same rule. Escape `&&` as `&amp;&amp;` in XML.

Eligible `MultiDataTrigger` conditions can skip simple inputs guarded by
the same earlier condition. Eligible `tx:If` and `tx:Load` guards use the
view's model. External styles or code that switch a parent model can make
this unsuitable for a page. A cast relying on a null check stays in the
original direct expression with all notifications so C# retains its
nullable proof.

Use side-effect-free getters and resolve [TX0247](Diagnostics.md#tx0247).
Tracking adds work when every input matters. [Measure inactive inputs](BindingProfiler.md#find-inactive-expression-and-trigger-inputs)
before enabling the option across an app.

<a id="batch-worker-text-updates-in-32-experimental"></a>

### Batch worker text updates

By default, a direct view listener posts one normal-priority callback
per matching worker notification. Each callback reads the latest value,
so several can read the same value.

With direct bindings enabled, experimental `TypedXamlBatchWorkerText=true`
shares a pending refresh for a single-property, one-way `TextBlock.Text`
listener. Nested paths, expressions, mixed listeners, editors, custom event
arguments and wildcard notifications keep ordinary delivery. UI-thread
notifications still run immediately.

<a id="coalesce-worker-updates-across-views-in-35-experimental"></a>

### Coalesce worker updates across views

For frequent updates across many listeners, try the experimental shared queue.

~~~xml
<PropertyGroup>
  <TypedXamlDirectBindings>true</TypedXamlDirectBindings>
  <TypedXamlSharedDispatcherQueue>true</TypedXamlSharedDispatcherQueue>
</PropertyGroup>
~~~

Views, templates, direct cells and compiled triggers can share a dispatcher
callback. Repeated worker changes can share one read per property and
listener. Direct cells already merge repeated updates to the same cell.
View and template listeners preserve separate deliveries for custom event
arguments. The first pending notification supplies the logical execution
context. The dispatcher keeps its culture and synchronization context.
Suppressing context flow uses the dispatcher's context.

The shared queue takes precedence over worker text batching. Disable
both if intermediate reads or order relative to other callbacks matter.
Other model subscribers still receive each notification.

### Batch synchronous UI changes

With the shared queue and direct bindings enabled, group synchronous
changes on the owning UI dispatcher.

~~~csharp
using (TypedXaml.Wpf.BindingBatch.Begin(Dispatcher))
{
    foreach (var price in prices)
        model.Price = price;
}
~~~

Eligible displays read the latest value when the outermost scope closes.
Separate records still require separate reads. Direct two-way bindings,
lists feeding two-way selectors and data triggers retain synchronous UI
behavior. Outside an explicit scope, UI notifications still run immediately.

Close the scope before awaiting, opening a dialog or pumping dispatcher
work. A getter failure can make disposal throw. The stock verification build
and [ejected projects](Migration.md#eject-a-native-project) keep the calls
without coalescing.

<a id="2-reactive-component-authoring"></a>

## Reactive component authoring

Existing view models and Toolkit commands can stay in place. For a new
component that owns its own state, add the following files to a .NET 10
WPF project with the core package and compact syntax enabled. The partial
property requires C# 13 or newer.

**QuickFilterBar.xaml**

~~~xml
<UserControl x:Class="MyApp.QuickFilterBar">
  <Grid Columns="*,Auto,Auto" Spacing="8">
    <TextBox Text="{Bind Query, Mode=TwoWay, Debounce=200}" Placeholder="Filter..." />
    <TextBlock Column="1" Text="{Bind Summary}" VerticalAlignment="Center" />
    <Button Column="2" Content="Reset" Command="{Bind ResetCommand}" />
  </Grid>
</UserControl>
~~~

**QuickFilterBar.xaml.cs**

~~~csharp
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
    [Observable] private string query = "";

    public bool HasFilter => Query.Length > 0;
    public int MatchCount => Source?.Count(name => name.Contains(Query, System.StringComparison.OrdinalIgnoreCase)) ?? 0;
    public string Summary => HasFilter ? $"{MatchCount} of {Source?.Count ?? 0}" : $"{Source?.Count ?? 0} total";

    [Command(CanExecute = nameof(HasFilter))]
    public void Reset() => Query = "";
}
~~~

Bind the parent's collection of names to `Source`. The generated
`ResetCommand` follows `HasFilter` as the user types.

- `[Component]` lets the compiler use the view class for the root type.
  A window sets its own `DataContext`. A `UserControl` or `Page` sets it on
  the root content so the parent can still bind `Source`. A local value
  or binding on that target wins.
- For other controls, an overridden `OnInitialized` or a sealed base
  implementation, set the inner content's context yourself. See
  [TX2508](Diagnostics.md#tx2508).
- `[Observable]` and `[State]` work on private fields and partial properties.
  Initialize non-nullable reference properties yourself. A declaration alone
  doesn't supply a runtime value.
- Components use weak collection observation before mounting, direct events
  while attached and detach until reconnected. If friend assemblies generate
  duplicate attributes and report CS0436, verify they are copies of the same
  attribute before suppressing the warning locally.

### Validate a form and cancel an async command

The [Checkout return form](../samples/EquipmentCheckout/Verification/ReactiveReturnProbe.xaml.cs)
combines a reactive model with an existing Toolkit draft. For a smaller
example, put this model in your WPF project.

~~~csharp
using System.ComponentModel.DataAnnotations;
using System.Threading;
using System.Threading.Tasks;
using TypedXaml.Wpf;

namespace MyApp;

public sealed partial class ReturnRequest
{
    [State, Required, EmailAddress]
    public partial string? Email { get; set; }

    public bool CanSend => !HasErrors;

    [Command(CanExecute = nameof(CanSend), Cancelable = true)]
    private Task SendAsync(CancellationToken token) =>
        Task.Delay(1500, token); // Replace with the receipt service.
}
~~~

Declare the root type with `tx:Scope.DataType="local:ReturnRequest"`.
Map `local` to `clr-namespace:MyApp` and `tx` to `urn:typed-xaml`.
Set the runtime `DataContext` to a `ReturnRequest` instance.

~~~xml
<StackPanel>
    <TextBox Text="{tx:Bind Email, Mode=TwoWay, UpdateSourceTrigger=PropertyChanged}" />
    <Button Content="Send" Command="{tx:Bind SendCommand}" tx:Button.ShowBusy="True" />
    <Button Content="Cancel" Command="{tx:Bind SendCancelCommand}" />
</StackPanel>
~~~

**State and errors.** Data annotations enable `INotifyDataErrorInfo`.
The first error query checks initial values. An existing implementation
retains ownership. Use one validation owner per class hierarchy. An
unchanged message list doesn't raise another `ErrorsChanged` event.

Independent scalar rules such as `Required`, `EmailAddress` and numeric
`Range` can validate just the edited member on a sealed model. Cross-field
rules, custom validators and public properties with `Display` still run
on each state edit. Call `ValidateAllProperties()` to recheck after a
culture switch. Write through generated properties for WPF notifications.
A field such as `[State, Required] private string? email;` also works.
Implement `partial void OnEmailChanged(string? oldValue, string? newValue)`
to access both values. Single-value and `Changing` hooks remain available.

**Computed values and guards.** A getter reading `Draft.Borrower` can
follow notifications and draft replacement. Start with state or `[Prop]`
and observable intermediate objects. Inherited state requires an overridable
`OnPropertyChanged`. The generator follows calls to instance methods in
the same class. Declare hidden dependencies with `[DependsOn("Draft.Borrower")]`
on a computed property or guard. [TX2509](Diagnostics.md#tx2509) identifies
untrackable input. Use `RefreshSaveCommand()` to recheck a `SaveCommand`
guard manually. Each `CanExecuteChanged` listener uses its own captured
context or dispatcher, or the raising thread if it has neither.

**Collection changes.** A LINQ query tracks collection membership. To
observe a member on each notifying item, declare the item path. For example,
an observable `Line` has a writable `Selected` property.

~~~csharp
[State(Batch = true)]
private ObservableCollection<Line> lines = new();

[DependsOn("Lines[].Selected")]
public int SelectedCount => Lines.Count(line => line.Selected);

public void SelectAll()
{
    using (DeferLinesNotifications())
        foreach (var line in Lines) line.Selected = true;
}
~~~

Duplicate item references share a listener. The outermost scope refreshes
each affected dependent and command once. WPF still receives individual
row and collection events. Replacing the collection refreshes immediately
and discards pending work from the old one. Custom wrappers should raise
`CollectionChanged` with themselves as sender. `Batch` works for notifying
collections declared with `[State]`, `[Observable]` or `[Prop]`.

### Prevent double submissions

Return `Task` from asynchronous commands. A generated command disables
itself until completion unless `AllowConcurrentExecutions = true`.
An `async void` command has no observable completion and can run twice.

- A command accepts at most one caller-supplied parameter. A trailing
  `CancellationToken` comes from the command. `Cancelable = true` adds
  a cancel command. The operation must observe the token.
- With concurrent execution, `IsRunning` stays true until all operations
  finish. `ExecutionTask` represents the latest. `Cancel()` signals all
  currently cancellable executions before reporting any cancellation
  callback failures as an `AggregateException`.
- Direct callers can await `SendCommand.ExecuteAsync()`. For button
  execution, faults and unexpected cancellation normally propagate to
  the UI context. Catch expected timeouts in the method. With
  `FlowExceptionsToTaskScheduler = true`, observe `ExecutionTask`.
- For progress, use `[Command(Progress = true, Cancelable = true)]` on a
  task method accepting an optional payload, `IProgress<double>` and an
  optional trailing token, in that order. Bind to `UploadCommand.Progress`
  for `UploadAsync`. Start on the UI thread, use the progress bar's units
  and keep a single execution. Queued reports may coalesce. The next run
  resets progress. Late reports are ignored. Without `Progress = true`,
  an `IProgress<double>` argument stays an ordinary parameter.

If a library still exposes task commands generated by a 3.0 preview,
rebuild its consumers. Generated task commands use an owner-specific
`ICommand` implementation. An interface can forward it explicitly with
`ICommand ISave.SaveCommand => SaveCommand;`. Remove injected tokens from
guards and command parameters. Use `SaveCommand.Cancel()` or wrap an
application-owned token in a request. The [3.0.0 guide](https://github.com/rosapanter98/typed-xaml-wpf/blob/v3.0.0/docs/Upgrade3.md)
covers preview-specific transitions.

<a id="3-ai-assistant-rules-cli"></a>

## AI assistant rules CLI

With the [CLI installed](Migration.md#install-the-cli-and-visual-studio-extension),
review the suggested rules without writing a file.

~~~powershell
dotnet typed-xaml ai-rules --stdout
~~~

For file output, pass `--format agents`, `copilot`, `cursor` or `llms`.
The defaults are `AGENTS.md`, `.github/copilot-instructions.md`,
`.cursor/rules/typed-xaml.mdc` and `llms.txt` respectively. Output creates
a new file. If you already maintain instructions, use `--output new-rules.md`
and merge the parts you want.

<a id="4-control-defaults"></a>

## Control defaults

These changes apply when upgrading `TypedXaml.Wpf.Controls` from 2.x,
even with direct bindings off.

| Property or input | 2.x | 3.x |
| --- | --- | --- |
| `Rating.Value`, `Pagination.Page`, `FilePathBox.Path`, `Drawer.IsOpen`, `StepBar.StepIndex`, `FileDropZone.SelectedFiles` | One-way unless overridden | Two-way unless overridden |
| `TimeSpanBox` text without a colon | `90` means 90 days | Rejected as invalid input |

Set `Mode=OneWay` for read-only model properties or when the model should
ignore user changes. Existing explicit `Mode=TwoWay` bindings keep working.

Enter `01:30:00` for 90 minutes or `90.00:00:00` for 90 days. Clearing a
[nullable duration editor](Specialized.md#date-duration-and-identifiers)
sets it to null.

Before rolling back to 2.x, restore any pre-3.x component code and markup.
For a string or non-nullable Boolean compact column, replace `Editable="True"`
with `IsReadOnly="False"`. Use stock WPF columns for numeric and nullable edits.
