using System.Text;

namespace TypedXaml.Wpf.Tool;

internal static class AiRules
{
    private const string RulesContent = """
        # TypedXaml.Wpf Reference (Compact 2.10 / 3.0)

        This WPF project uses `TypedXaml.Wpf` (compile-time checked XAML bindings, zero runtime DLLs).

        ## Bindings & Expressions
        - Set `DataType="local:MyViewModel"` on the root `Window` or `UserControl` (or use `[Component]` on the code-behind class).
        - `{Bind Path}` — compile-time checked binding (`TX0215` catches typos). Supports `Mode=OneWay|TwoWay|OneTime`, `Debounce=250`, `StringFormat`, `FallbackValue`, `TargetNullValue`, `BindBack=ParseMethod`.
        - `{= CSharpExpr}` — inline typed expression (zero converters): `Text='{= Count > 0 ? $"{Count} items" : "Empty"}'`.
        - `{Visible BoolProp}` / `{Not BoolProp}` — Boolean-to-Visibility / negated Boolean without converters.
        - `{Call Method(arg), When='CanRun'}` — typed `ICommand` / event call directly to ViewModel methods (`Parent.Method(Item)` inside templates).
        - `{Resource Key}` — compile-time verified resource lookup (`TX0227`).
        - Opt-in 3.0 direct zero-boxing bindings: `<TypedXamlDirectBindings>true</TypedXamlDirectBindings>` in `.csproj` (optional coverage report: `<TypedXamlDirectBindingsReport>true</TypedXamlDirectBindingsReport>`). Supports `OneWay`, `OneTime`, multi-hop paths, `{= expr}`, `{Visible}`, `{tx:Not}`, `DataTemplate`s, and `TwoWay` (`TextBox` + `Debounce`, `CheckBox`/`ToggleButton`, `Slider`, `Selector` `SelectedItem`/`SelectedIndex`/`SelectedValue`, `DatePicker.SelectedDate`, `Expander.IsExpanded`, `Popup.IsOpen`).

        ## Layout, Forms & Inline State Setters
        - `<Grid Rows="Auto,*" Columns="*,Auto" Spacing="10">` and child `Row="1" Column="0" ColumnSpan="2"`.
        - `<StackPanel Spacing="8">` and `<WrapPanel Spacing="8">`.
        - `Hover.*`, `Focus.*`, `Pressed.*`, `Disabled.*`, `Checked.*`, `Selected.*` + optional `Transition="150ms"` (compiles to native WPF `Style.Triggers` + `CubicEase` animations).
        - `Shortcut="Ctrl+S"` on `Button` / `MenuItem`; `Placeholder="..."` and `Submit="{Call ...}"` on `TextBox`.

        ## Control Flow (Zero Runtime DLLs)
        - `<tx:If When="{Bind Flag}"><Main/><tx:Else><Fallback/></tx:Else></tx:If>` or `tx:Load="{Bind Flag}"` on any element.
        - `<tx:Switch Value="{Bind EnumProp}"><tx:Case Is="Ready"><Main/></tx:Case><tx:Default><Fallback/></tx:Default></tx:Switch>` (enum `Is` values validated at compile time).
        - `<tx:For Each="{Bind Items}"><Row/><tx:Empty><EmptyView/></tx:Empty></tx:For>`.
        - `<tx:Await Task="{Bind LoadTask}"><tx:Loading>...</tx:Loading><tx:Error>...</tx:Error><tx:Loaded><TextBlock Text="{Bind ResultProp}"/></tx:Loaded></tx:Await>` (`<tx:Loaded>` infers `T` from `Task<T>`).

        ## Component Authoring (`[Component]`, `[Observable]` / `[State]`, `[Prop]`, `[Command]`)
        - `[Component]` on `partial class MyCard : UserControl` auto-implements `INotifyPropertyChanged`, wires `DataContext = this`, and auto-infers root XAML `DataType` (no `DataType="..."` attribute needed).
        - `[Observable]` (or `[State]`) on private fields generates notifying properties and **auto-tracks** get-only computed properties (`public string Summary => $"{Count}";`) without `[NotifyPropertyChangedFor]`.
        - `[Prop]` on `partial` properties generates WPF `DependencyProperty` + computed-property notifications.
        - Collection-aware: `[Observable]`/`[Prop]` collections implementing `INotifyCollectionChanged` automatically notify dependent computed properties & command `CanExecute` when items are added/removed.
        - `[Command(CanExecute = nameof(CanSave))]` on `void` or `async Task` methods generates a zero-dependency `ICommand` (`SaveCommand`) with automatic `CanExecuteChanged` and async re-entrancy protection.
        - `[TemplatedControl]`, `[DependencyProperty]`, `[Part]`, `[OnClick(nameof(Part))]` for custom templated controls.

        ## Optional Controls (`TypedXaml.Wpf.Controls`, `xmlns:ui="clr-namespace:TypedXaml.Wpf.Controls;assembly=TypedXaml.Wpf.Controls"`)
        - `<ui:Theme Mode="System" ApplyToStockControls="True" />` + `ui:WindowAppearance.SyncTitleBar="True" ui:WindowAppearance.Backdrop="Mica"`.
        - Key controls: `Field`, `Form`, `NumberBox`, `AutoCompleteBox`, `MultiSelectComboBox`, `NavigationView`, `Drawer`, `ContentDialog`, `InfoBar`, `NotificationHost`, `TagInput`, `FilePathBox`, `FileDropZone`, `HotkeyBox`, `PinCodeBox`, `TransitionContentControl`, `EmptyState`, `SplitContainer`, `Skeleton`, `ProgressRing`, `SegmentedControl`, `Badge`, `Pagination`, `StepBar`, `Avatar`, `Rating`, `CopyButton`, `TextHighlight`, `ui:Clip.Radius="12"`.
        """;

    internal static int Run(string[] args)
    {
        var format = "stdout";
        string? output = null;
        for (var i = 1; i < args.Length; i++)
        {
            if (args[i] == "--format" && i + 1 < args.Length) { format = args[++i].ToLowerInvariant(); continue; }
            if (args[i] == "--output" && i + 1 < args.Length) { output = args[++i]; continue; }
            if (args[i] == "--stdout") { format = "stdout"; continue; }
            Console.Error.WriteLine("Unknown ai-rules option: " + args[i]);
            return 2;
        }

        if (format == "stdout" && output is null)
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
            _ => null
        };
        if (target is null)
        {
            Console.Error.WriteLine("Supported formats: stdout, agents, copilot, cursor, llms.");
            return 2;
        }

        var fullPath = Path.GetFullPath(target);
        var dir = Path.GetDirectoryName(fullPath);
        if (!string.IsNullOrEmpty(dir)) Directory.CreateDirectory(dir);
        var payload = format == "cursor"
            ? "---\ndescription: TypedXaml.Wpf syntax and component rules\nglobs: [\"**/*.xaml\", \"**/*.xaml.cs\"]\n---\n\n" + RulesContent
            : RulesContent;
        File.WriteAllText(fullPath, payload, new UTF8Encoding(encoderShouldEmitUTF8Identifier: false));
        Console.WriteLine($"Wrote TypedXaml.Wpf AI rules to {fullPath}");
        return 0;
    }
}
