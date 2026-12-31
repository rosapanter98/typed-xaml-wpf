using System.Text;

namespace TypedXaml.Wpf.Tool;

internal static class AiRules
{
    private const string RulesContent = """
        # TypedXaml.Wpf 3.11 reference

        This WPF project uses `TypedXaml.Wpf` for compile-time checked XAML. Declare `xmlns:tx="urn:typed-xaml"` on the root for the qualified forms below.

        ## Bindings & Expressions
        - Set `DataType="local:MyViewModel"` on the root `Window` or `UserControl`, or use `[Component]` on the code-behind class.
        - Use `tx:Scope.DataType="Auto"` on a Native view root when every constructor directly assigns the same notifying model type to `DataContext` from a parameter or a new instance. Name the model explicitly if inference fails (`TX0200`).
        - Use `Command="{tx:Bind #LoanForm.SubmitCommand}"` or `{Bind #LoanForm.SubmitCommand}` with implicit extensions. The name must identify one element in this page's namescope. Omit other source options.
        - `{Bind Path}` — compile-time checked binding (`TX0215` catches typos). Supports `Mode=OneWay|TwoWay|OneTime`, `Debounce=250`, `StringFormat`, `FallbackValue`, `TargetNullValue`, `BindBack=ParseMethod`.
        - Use inline typed expressions such as `Text='{= Count > 0 ? $"{Count} items" : "Empty"}'`.
        - `{Visible BoolProp}` / `{tx:Not BoolProp}` — Boolean-to-Visibility / negated Boolean without converters.
        - `{tx:Error Prop}` binds the first validation error message for `Prop`. Pair it with `{tx:Not HasError(Prop)}` or `Form.FocusFirstError`.
        - Call typed methods from commands or events with `{Call Export('csv', true), When='CanRun'}`. Arguments can include paths such as `Customer.Address.City` or enum members such as `Options.Mode.Fast`. Use `{Call Parent.Method(Item)}` inside templates.

        ## Resources and localization
        - `Background="{tx:Resource AccentBrush}"` checks a literal key at build time (`TX0227`). Keep the `tx:` prefix even in compact XAML.
        - Put the same `tx:ThemeGroup="AppTheme"` on each theme's root `ResourceDictionary`. Check `TX0242` for missing or incompatible resources, including implicit `Style.TargetType` and `DataTemplate.DataType` keys.
        - Set `tx:LocSource="res:Strings"` on the view root and `Text="{tx:Loc WelcomeTitle}"` directly on a control. Map `res:` to the resource class namespace. `TX0243` checks the key. Changing `Language` refreshes the text.
        - Use `Text="{Loc LoansDue, Count, NextLoan.Due}"` for a resource like `{0} loans due by {1:d}`. Use typed paths for the arguments. Enable `TypedXamlCheckTranslations` to check that translated strings preserve the placeholder indices.
        - Enable `<TypedXamlCheckTranslations>true</TypedXamlCheckTranslations>` to warn when a culture-specific `.resx` file lacks a neutral string key (`TX0244`).

        ## Direct bindings and performance
        - WPF bindings are the default. Enable `<TypedXamlDirectBindings>true</TypedXamlDirectBindings>` for eligible displays in class-backed Native views. Direct interpolation follows the target's `Language`. Pass an explicit culture to `string.Format` for consistent output across binding paths.
        - In typed templates, use `DataTrigger` or `MultiDataTrigger` with simple `{Bind Property}` conditions and literal setters. Eligible inline `Style.Triggers` and `DataTemplate.Triggers` can compile directly. For template setters, use `TargetName` to identify a named child.
        - Experimental worker batching can skip intermediate reads. Enable `TypedXamlBatchWorkerText` for eligible one-way text, or `TypedXamlSharedDispatcherQueue` to share dispatcher callbacks across views. The shared queue takes precedence. Keep both off if delivery order matters.
        - Projects with direct bindings and the shared queue can group repeated UI writes with `using (TypedXaml.Wpf.BindingBatch.Begin(Dispatcher)) { ... }`. Dispose on the same UI thread before awaiting or opening a dialog. Keep getters side-effect free.
        - Measure `TypedXamlDirectRenderCells` with direct bindings for single-line read-only grids. Eligible cells no longer contain a `TextBlock`. Use the ordinary display path for multiline content.
        - Edits use WPF unless `TypedXamlDirectTwoWayBindings` is enabled alongside direct bindings. Eligible edits include `TextBox` with `Debounce`, toggles, sliders, single selection, `DatePicker.SelectedDate` and `Expander.IsExpanded`. WPF handles `Popup.IsOpen`, validation and custom converters.
        - Enable `TypedXamlDirectBindingsReport` and run `dotnet typed-xaml fix MyApp.csproj --json` to inspect `TX0241` coverage and fallback reasons in `build.diagnostics`. A WPF decision can preserve selection or validation and requires no repair.
        - Capture existing failures once with `dotnet typed-xaml analyze MyApp.sln --write-baseline bindings.json`. Check in the reviewed file and use `--baseline bindings.json --fail-on-new-broken` in CI.
        - Run `dotnet typed-xaml analyze MyApp.sln --perf --json` for static review. `PERF001` checks visible `ItemsPanel` resources in the same file. Declare static keys before use and check local styles for dynamic overrides.
        - `PERF004` flags `MultiBinding`, `PriorityBinding` and converters in templates. Preserve fallback behavior when changing bindings and measure the result.

        ## CLI checks
        - Start with `dotnet typed-xaml doctor App.csproj` to check package versions. Use `dotnet typed-xaml <command> --help` for syntax. Preview changes before adding `--apply`.
        - Run `dotnet typed-xaml watch App.csproj --check` on a trusted single-target .NET 10 WPF executable to list expression eligibility without launching the app.
        - Compare direct bindings with WPF using `dotnet typed-xaml verify App.csproj --scenario App.Checks.Run`. Use a trusted app, explicit assertions and disposable data. Repeat `--scenario` to reuse both builds. Use `--capture ../profiles` with a new directory outside the projects.
        - Read saved binding profiles with `dotnet typed-xaml profile ../profiles/001-direct.json --sort skipped`. For one control, use `dotnet typed-xaml explain save.json` on a Debug control capture.
        - Measure potential skips before enabling `<Page Update="Live.xaml" TypedXamlActiveBranches="true" />` for inactive direct expression or trigger inputs. Use side-effect-free getters with correct change notifications. Tracking defaults to off.

        ## Layout, Forms & Inline State Setters
        - `<Grid Rows="Auto,*" Columns="*,Auto" Spacing="10">` and child `Row="1" Column="0" Grid.ColumnSpan="2"`.
        - `<StackPanel Spacing="8">` and `<WrapPanel Spacing="8">`.
        - `Hover.*`, `Focus.*`, `Pressed.*`, `Disabled.*`, `Checked.*`, `Selected.*` + optional `Transition="150ms"` (compiles to native WPF `Style.Triggers` + `CubicEase` animations).
        - Use `Shortcut="Ctrl+S"` on `Button` or `MenuItem` and `Placeholder="..."` or `Submit="{Call ...}"` on `TextBox`.
        - Track unsaved input with `tx:Form.IsDirty="{Bind IsDirty}"` on a form container. Bind to a writable, non-nullable `bool` property on a notifying view model. Set it to `false` after saving to accept the current values.
        - Use `<ui:Form Edit="{Bind Draft}" Validator="{tx:Handler ValidateLoanAsync}" SaveHandler="{tx:Handler SaveLoanAsync}" />` with the Controls package. Put accessible public or internal instance methods on the outer view model. Each takes the exact draft type and a `CancellationToken`. Return `Task<IEnumerable<FormError>>` for validation and `Task<FormSaveResult>` for saving.
        - To prompt before leaving a modified draft, set `ConfirmDiscard="True"` on the form and put `<ui:GuardedCommand Form="{Binding ElementName=LoanForm}" Command="{Bind NewCheckoutCommand}" />` inside `Button.Command`. Reuse the guarded command for shortcuts. For navigation in code, proceed only when `await LoanForm.TryLeaveAsync(token)` succeeds.

        ## DataGrid columns, editing, lookups and layout
        ```xml
        <DataGrid ItemsSource="{Bind Loans}" CanUserAddRows="False" Virtualize="True"
                  Search="{Bind Search}" RememberLayout="App.Loans" ShowValidation="True">
            <Column Bind="Equipment" Searchable="True" Sort="Ascending" />
            <Column Bind="Due" Editable="True" Format="yyyy-MM-dd" />
            <Column Bind="Quantity" Editable="True" Format="N0" Filter="{Bind QuantityFilter}" Summary="Sum" />
        </DataGrid>
        ```

        Search the supplier label and sum the unrounded daily charges.

        ```xml
        <DataGrid ItemsSource="{Bind Loans}" Search="{Bind Search}" LiveFiltering="True" CanUserAddRows="False">
            <Column Bind="Customer.Name" Searchable="True" />
            <Column Bind="SupplierId" Lookup="{Bind Suppliers}" SelectedValuePath="Id" DisplayMemberPath="Name" Searchable="True" />
            <Column Header="Daily total" Bind="{= Quantity * DailyRate}" Format="N2" Summary="Sum" />
        </DataGrid>
        ```

        - `Bind` names a row property path or a read-only expression. `Search`, `QuantityFilter` and `Suppliers` come from the grid view model. With shorthand disabled, use `tx:DataGrid.RememberLayout`, `tx:DataGrid.ShowValidation`, `tx:Items.Search`, `tx:Items.Virtualize`, `<tx:Column>` and `{tx:Bind ...}`.
        - With direct bindings enabled, eligible display columns such as `<Column Bind="Address.City" />` follow replacements and nulls along a dotted path. Raise `PropertyChanged` when either `Address` or `City` changes. Lookups and custom editors keep their WPF behavior.
        - Use `Searchable="True"` on string paths such as `Customer.Name` and on bound lookups with a string display path. Lookup search matches the label. Its filter matches the stored key. Use `LiveFiltering="True"` on the grid and raise `PropertyChanged` on the changed object to update membership after edits.
        - Use `Editable="True"` on writable values, including enums, dates, times and nested paths such as `Address.City`. On editable numbers, dates and times, `Format` controls display and copy. The editor starts with the unformatted value. Generated single-line text is vertically centered. Use `Editor="{StaticResource MyEditor}"` for a custom editing template.
        - `Summary="Count"` counts filtered rows and ignores `Format`. Use `Sum`, `Avg` or `Average` for numbers and `Min` or `Max` for comparable values. These summaries skip nulls and use the column format. Omit `HeaderTemplate` when using a summary.
        - `Filter="{Bind ...}"` uses a case-insensitive trimmed substring for string columns. Key-backed lookups, enums, Booleans and other scalars use exact matches. A `null` filter shows all rows.
        - Use `FilterHeaders="True"` on a grid or `FilterHeader="True"` on individual text, enum or Boolean columns. Set `FilterHeaderDelay="150"` on the grid to wait 150 milliseconds after typing in a generated text filter. The delay takes a non-negative integer and defaults to 0. It does not delay enum or Boolean choices, bound filters or search.
        - Add `SearchMode="Find"` (or `tx:DataGrid.SearchMode="Find"`) to a grid with `Search` and either `Searchable` columns or `SearchMembers`. Find scrolls to matches without changing selection or totals. F3 and Shift+F3 move between matches in the grid. The default mode is `Filter`.
        - Use `FilterMin="{Bind FromDate}"` and/or `FilterMax="{Bind ThroughDate}"` on numeric or `DateOnly` column paths. Bounds are inclusive and use the column's underlying type. A null bound leaves that end open. Omit `Lookup`, `Filter` and `FilterHeader="True"` on that column.
        - With the optional Controls package, add `ui:GridPaste.FillDown="True"` alongside `ui:GridPaste.Handler` for Ctrl+D. Select a rectangle of at least two rows. Validate the top row's typed values for all destination cells in one handler call before applying any changes.
        - Use `Lookup="{Bind Suppliers}"` or `Lookup="{StaticResource ...}"`. Omit `SelectedValuePath` to bind whole items.
        - A bound lookup such as `Lookup="{Bind Suppliers}"` copies its displayed label. A `Format` column copies its formatted text. Set `ClipboardContentBinding="{Bind SupplierId}"` on the lookup column to copy the key instead.

        ## Control flow
        - `<tx:If When="{Bind Flag}"><Main/><tx:Else><Fallback/></tx:Else></tx:If>` or `tx:Load="{= HasSelection &amp;&amp; !IsBusy}"` on a visual child. Both take a Boolean property or expression. The subtree is recreated on each load.
        - `TX0246` warns when a conditional branch can remove a TextBox before its text reaches the model. Commit explicit updates first or use `Visibility` to preserve the editor. Choose `UpdateSourceTrigger=PropertyChanged` only when per-keystroke updates suit the form.
        - For `TX0247`, check whether a Toolkit observable member announces changes to the computed property used by XAML. Add `[NotifyPropertyChangedFor(nameof(Total))]` to the input when needed.
        - For `TX0248`, match the bound value to the registered dependency property type. Use a converter only for intentional conversions.
        - Use `tx:TypeArguments="local:Supplier"` on a generic child control in an x:Class view or `tx:TypeArguments="Auto"` for a single typed collection path. For `TX0249` check scope, constraints and template types. Reserve `x:TypeArguments` for a generic root.
        - For optional Controls `PagedRows<T,TKey>`, use `ui:Paging.Enabled="True"`, read-only compact columns such as `Bind="Name"` (or `Bind="Value.Name"`) and provider sort/search. Keep row virtualization on. Select by key with `LoadByKeyAsync` and `SelectedItem`. `TX0250` flags operations that would scan unloaded rows.
        - `LatestSnapshot<T>` can discard intermediate immutable readings. Bind a dashboard to `DataContext="{Bind Feed.Current}"`. Never coalesce commands, edits or alarms.
        - `<tx:Switch Value="{Bind EnumProp}"><tx:Case Is="Ready"><Main/></tx:Case><tx:Default><Fallback/></tx:Default></tx:Switch>` (enum `Is` values validated at compile time).
        - Use `<tx:Match Value="{Bind Page}">` with `<tx:When Type="local:OrdersVm"><TextBlock Text="{Bind OrderTitle}" /></tx:When>` to bind against a runtime subtype. Put derived types first and an optional `<tx:Default>` last. `TX0218` reports incompatible or unreachable branches.
        - `<tx:For Each="{Bind Items}"><Row/><tx:Empty><EmptyView/></tx:Empty></tx:For>`.
        - `<tx:Await Task="{Bind LoadTask}"><tx:Loading>...</tx:Loading><tx:Error>...</tx:Error><tx:Loaded><TextBlock Text="{Bind ResultProp}"/></tx:Loaded></tx:Await>` (`<tx:Loaded>` infers `T` from `Task<T>`).
        - Inside `<tx:Await>`, add `<tx:Canceled><TextBlock Text="Canceled"/></tx:Canceled>` for a separate cancellation view. Otherwise cancellation uses the optional `<tx:Error>` branch. Both branches bind to the outer model.

        ## Reactive components
        - Import `TypedXaml.Wpf`. `[Component]` on `partial class MyCard : UserControl` auto-implements `INotifyPropertyChanged`, sets the content DataContext to the component while preserving the parent context on the control, and auto-infers root XAML `DataType` (no `DataType="..."` attribute needed).
        - `[Observable]` (or `[State]`) on private fields or partial properties generates notifying properties and **auto-tracks** get-only computed properties (`public string Summary => $"{Count}";`) without `[NotifyPropertyChangedFor]`.
        - `[Prop]` on `partial` properties generates WPF `DependencyProperty` + computed-property notifications.
        - When items are added or removed, `[Observable]` and `[Prop]` collections implementing `INotifyCollectionChanged` notify dependent computed properties and command `CanExecute`.
        - `[Command(CanExecute = nameof(CanSave))]` on `Save` or `SaveAsync` generates `SaveCommand` with automatic `CanExecuteChanged`. If the guard reads something untracked (`TX2509`), call the generated private `RefreshSaveCommand()`. Use `void` for synchronous work and `Task` for asynchronous work. Only a returned task lets the command block repeat execution while pending. An `async void` command can run twice.
        - Task commands expose `IsRunning` and `ExecutionTask`. Use `tx:Button.ShowBusy="True"`. Add a trailing `CancellationToken` and `[Command(Cancelable = true)]` to generate `SaveCancelCommand` for `SaveAsync`.
        - For validation use `[State, Required] public partial string? Email { get; set; }` with DataAnnotations. Depend on `!HasErrors` in a computed guard. Add `[DependsOn(nameof(Email))]` to a computed property if a helper hides its dependency.

        ## Templated controls
        - `[TemplatedControl]`, `[DependencyProperty]`, `[Part]`, `[OnClick(nameof(Part))]` for custom templated controls.

        ## Optional Controls (`TypedXaml.Wpf.Controls`, `xmlns:ui="clr-namespace:TypedXaml.Wpf.Controls;assembly=TypedXaml.Wpf.Controls"`)
        - Use a typed `ItemsSource` and a literal `DisplayMemberPath="Company.Name"` on `AutoCompleteBox` or `MultiSelectComboBox`. For remote search, replace `ItemsSource` with `SuggestAsync="{tx:Handler FindBorrowersAsync}"`. Accept the query and a cancellation token, then return a task with the matching items.
        - Return `FormSaveResult.Rejected(new FormError(message, fieldPath))` for a server rejection. After a committed write, use `FormSaveResult.SavedPendingRefresh` with a read-only retry and an apply callback. Never repeat the write on refresh.
        - Set `ui:ControlText.Source` to a resource manager on a window or subtree. Built-in captions use the inherited WPF `Language`. Local text values override the defaults.
        - `<ui:Theme Mode="System" ApplyToStockControls="True" />` + `ui:WindowAppearance.SyncTitleBar="True" ui:WindowAppearance.Backdrop="Mica"`.
        - Key controls: `Field`, `Form`, `NumberBox`, `AutoCompleteBox`, `MultiSelectComboBox`, `NavigationView`, `Drawer`, `ContentDialog`, `InfoBar`, `NotificationHost`, `TagInput`, `FilePathBox`, `FileDropZone`, `HotkeyBox`, `PinCodeBox`, `TransitionContentControl`, `EmptyState`, `SplitContainer`, `Skeleton`, `ProgressRing`, `SegmentedControl`, `Badge`, `Pagination`, `StepBar`, `Avatar`, `Rating`, `CopyButton`, `TextHighlight`, `ui:Clip.Radius="12"`.
        """;

    internal static int Run(string[] args)
    {
        string? format = null;
        string? output = null;
        for (var i = 1; i < args.Length; i++)
        {
            var hasValue = i + 1 < args.Length && !string.IsNullOrWhiteSpace(args[i + 1]) &&
                !args[i + 1].StartsWith("--", StringComparison.Ordinal);
            if (args[i] == "--format" && format is null && hasValue) { format = args[++i].ToLowerInvariant(); continue; }
            if (args[i] == "--output" && output is null && hasValue) { output = args[++i]; continue; }
            if (args[i] == "--stdout" && format is null) { format = "stdout"; continue; }
            Console.Error.WriteLine("Invalid or repeated ai-rules option: " + args[i]);
            return 2;
        }

        if (format is not (null or "stdout" or "agents" or "copilot" or "cursor" or "llms"))
        {
            Console.Error.WriteLine("Supported formats: stdout, agents, copilot, cursor, llms.");
            return 2;
        }
        if (format == "stdout" && output is not null)
        {
            Console.Error.WriteLine("Use either stdout or --output, not both.");
            return 2;
        }
        if (format is null or "stdout" && output is null)
        {
            Console.WriteLine(RulesContent);
            return 0;
        }

        var target = output ?? format switch
        {
            "agents" => "AGENTS.md",
            "copilot" => Path.Combine(".github", "copilot-instructions.md"),
            "cursor" => Path.Combine(".cursor", "rules", "typed-xaml.mdc"),
            "llms" => "llms.txt",
            _ => throw new InvalidOperationException()
        };
        var payload = format == "cursor"
            ? "---\ndescription: TypedXaml.Wpf syntax and component rules\nglobs: [\"**/*.xaml\", \"**/*.xaml.cs\"]\n---\n\n" + RulesContent
            : RulesContent;
        try
        {
            var fullPath = Path.GetFullPath(target);
            if (Path.GetDirectoryName(fullPath) is { Length: > 0 } dir)
                Directory.CreateDirectory(dir);
            using (var stream = new FileStream(fullPath, FileMode.CreateNew, FileAccess.Write))
            using (var writer = new StreamWriter(stream, new UTF8Encoding(encoderShouldEmitUTF8Identifier: false)))
                writer.Write(payload);
            Console.WriteLine($"Wrote TypedXaml.Wpf AI rules to {fullPath}");
            return 0;
        }
        catch (Exception error) when (error is IOException or UnauthorizedAccessException or ArgumentException or NotSupportedException)
        {
            Console.Error.WriteLine($"Could not create '{target}': {error.Message} Use --output with a new path or --stdout.");
            return 1;
        }
    }
}
