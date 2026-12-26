using System.Text;

namespace TypedXaml.Wpf.Tool;

internal static class AiRules
{
    private const string RulesContent = """
        # TypedXaml.Wpf Reference (Compact 2.10 / 3.0 - 3.5)

        This WPF project uses `TypedXaml.Wpf` (compile-time checked XAML bindings, zero runtime DLLs).

        ## Bindings & Expressions
        - Set `DataType="local:MyViewModel"` on the root `Window` or `UserControl` (or, in 3.0, use `[Component]` on the code-behind class).
        - `{Bind Path}` — compile-time checked binding (`TX0215` catches typos). Supports `Mode=OneWay|TwoWay|OneTime`, `Debounce=250`, `StringFormat`, `FallbackValue`, `TargetNullValue`, `BindBack=ParseMethod`.
        - `{= CSharpExpr}` — inline typed expression (zero converters): `Text='{= Count > 0 ? $"{Count} items" : "Empty"}'`.
        - `{Visible BoolProp}` / `{tx:Not BoolProp}` — Boolean-to-Visibility / negated Boolean without converters.
        - `{tx:Error Prop}` — binds the first validation error message for `Prop`; pair with `{tx:Not HasError(Prop)}` or `Form.FocusFirstError`.
        - `{Call Method(arg), When='CanRun'}` — typed `ICommand` / event call directly to ViewModel methods (`Parent.Method(Item)` inside templates).
        - `Background="{tx:Resource AccentBrush}"` checks a literal key at build time (`TX0227`). Keep the `tx:` prefix and declare `xmlns:tx="urn:typed-xaml"` on the root.
        - 3.x uses WPF bindings by default. Enable `<TypedXamlDirectBindings>true</TypedXamlDirectBindings>` for eligible displays. Use `TypedXamlDirectBindingsReport` for TX0241 coverage and fallback reasons. In 3.5 direct interpolation follows the target's `Language`. Pass an explicit culture to `string.Format` for consistent output across binding paths.
        - Experimental worker batching can skip intermediate reads. Enable `TypedXamlBatchWorkerText` for eligible one-way text, or `TypedXamlSharedDispatcherQueue` (3.5) to share dispatcher callbacks across views. The shared queue takes precedence. Keep both off if delivery order matters.
        - Edits use WPF unless `TypedXamlDirectTwoWayBindings` is enabled alongside direct bindings. Eligible edits include `TextBox` with `Debounce`, toggles, sliders, single selection, `DatePicker.SelectedDate` and `Expander.IsExpanded`. WPF handles `Popup.IsOpen`, validation and custom converters.
        - In 3.1 with reporting enabled, use `dotnet typed-xaml fix MyApp.csproj --json` to inspect `build.diagnostics` for the source range, `engine`, `reasonCode` and optional `suggestion` of each binding. A WPF decision can preserve selection or validation and requires no repair.

        ## Layout, Forms & Inline State Setters
        - `<Grid Rows="Auto,*" Columns="*,Auto" Spacing="10">` and child `Row="1" Column="0" Grid.ColumnSpan="2"`.
        - `<StackPanel Spacing="8">` and `<WrapPanel Spacing="8">`.
        - `Hover.*`, `Focus.*`, `Pressed.*`, `Disabled.*`, `Checked.*`, `Selected.*` + optional `Transition="150ms"` (compiles to native WPF `Style.Triggers` + `CubicEase` animations).
        - Use `Shortcut="Ctrl+S"` on `Button` or `MenuItem` and `Placeholder="..."` or `Submit="{Call ...}"` on `TextBox`.
        - Track unsaved input with `tx:Form.IsDirty="{Bind IsDirty}"` on a form container. Bind to a writable, non-nullable `bool` property on a notifying view model. Set it to `false` after saving to accept the current values.

        ## DataGrid Columns, Editing, Lookups & Layout (3.5)
        ```xml
        <DataGrid ItemsSource="{Bind Loans}" CanUserAddRows="False" Virtualize="True"
                  Search="{Bind Search}" RememberLayout="App.Loans" ShowValidation="True">
            <Column Bind="Equipment" Searchable="True" Sort="Ascending" />
            <Column Bind="Due" Editable="True" Format="yyyy-MM-dd" />
            <Column Bind="Quantity" Editable="True" Format="N0" Filter="{Bind QuantityFilter}" Summary="Sum" />
            <Column Bind="SupplierId" Lookup="{Bind Suppliers}" SelectedValuePath="Id" DisplayMemberPath="Name" />
        </DataGrid>
        ```

        - `Bind` names a row property. `Search`, `QuantityFilter` and `Suppliers` come from the grid view model. With shorthand disabled, use `tx:DataGrid.RememberLayout`, `tx:DataGrid.ShowValidation`, `tx:Items.Search`, `tx:Items.Virtualize`, `<tx:Column>` and `{tx:Bind ...}`.
        - Use `Searchable="True"` on direct string properties. Use `Editable="True"` on writable values, including enums, dates, times and nested paths such as `Address.City`. On editable numbers, dates and times, `Format` controls display and copy. The editor starts with the unformatted value. Generated single-line text is vertically centered. Use `Editor="{StaticResource MyEditor}"` for a custom editing template.
        - `Summary="Count"` counts filtered rows and ignores `Format`. Use `Sum`, `Avg` or `Average` for numbers and `Min` or `Max` for comparable values. These summaries skip nulls and use the column format. Omit `HeaderTemplate` when using a summary.
        - Typed column `Filter="{Bind ...}"` supports string columns (case-insensitive trimmed substring), key-backed string lookups (exact match), and enum, Boolean, or scalar columns including key-backed lookups (exact match when non-null; `null` shows all rows).
        - Lookup columns: `<Column Bind="SupplierId" Lookup="{Bind Suppliers}" SelectedValuePath="Id" DisplayMemberPath="Name" />` (or `Lookup="{StaticResource ...}"`, omitting `SelectedValuePath` to bind whole items).
        - A bound lookup such as `Lookup="{Bind Suppliers}"` copies its displayed label. A `Format` column copies its formatted text. Set `ClipboardContentBinding="{Bind SupplierId}"` on the lookup column to copy the key instead.

        ## Control Flow (Zero Runtime DLLs)
        - `<tx:If When="{Bind Flag}"><Main/><tx:Else><Fallback/></tx:Else></tx:If>` or `tx:Load="{Bind Flag}"` on a visual child. The subtree is recreated on each load.
        - `<tx:Switch Value="{Bind EnumProp}"><tx:Case Is="Ready"><Main/></tx:Case><tx:Default><Fallback/></tx:Default></tx:Switch>` (enum `Is` values validated at compile time).
        - `<tx:For Each="{Bind Items}"><Row/><tx:Empty><EmptyView/></tx:Empty></tx:For>`.
        - `<tx:Await Task="{Bind LoadTask}"><tx:Loading>...</tx:Loading><tx:Error>...</tx:Error><tx:Loaded><TextBlock Text="{Bind ResultProp}"/></tx:Loaded></tx:Await>` (`<tx:Loaded>` infers `T` from `Task<T>`).

        ## Reactive components (3.0)
        - Import `TypedXaml.Wpf`. `[Component]` on `partial class MyCard : UserControl` auto-implements `INotifyPropertyChanged`, sets the content DataContext to the component while preserving the parent context on the control, and auto-infers root XAML `DataType` (no `DataType="..."` attribute needed).
        - `[Observable]` (or `[State]`) on private fields or partial properties generates notifying properties and **auto-tracks** get-only computed properties (`public string Summary => $"{Count}";`) without `[NotifyPropertyChangedFor]`.
        - `[Prop]` on `partial` properties generates WPF `DependencyProperty` + computed-property notifications.
        - Collection-aware: `[Observable]`/`[Prop]` collections implementing `INotifyCollectionChanged` automatically notify dependent computed properties & command `CanExecute` when items are added/removed.
        - `[Command(CanExecute = nameof(CanSave))]` on `Save` or `SaveAsync` generates `SaveCommand` with automatic `CanExecuteChanged`. If the guard reads something untracked (`TX2509`), call the generated private `RefreshSaveCommand()`. Use `void` for synchronous work and `Task` for asynchronous work. Only a returned task lets the command block repeat execution while pending. An `async void` command can run twice.
        - Task commands expose `IsRunning` and `ExecutionTask`. Use `tx:Button.ShowBusy="True"`. Add a trailing `CancellationToken` and `[Command(Cancelable = true)]` to generate `SaveCancelCommand` for `SaveAsync`.
        - For validation use `[State, Required] public partial string? Email { get; set; }` with DataAnnotations. Depend on `!HasErrors` in a computed guard. Add `[DependsOn(nameof(Email))]` to a computed property if a helper hides its dependency.

        ## Templated controls
        - `[TemplatedControl]`, `[DependencyProperty]`, `[Part]`, `[OnClick(nameof(Part))]` for custom templated controls.

        ## Optional Controls (`TypedXaml.Wpf.Controls`, `xmlns:ui="clr-namespace:TypedXaml.Wpf.Controls;assembly=TypedXaml.Wpf.Controls"`)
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
