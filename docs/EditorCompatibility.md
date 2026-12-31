# Visual Studio editor and project settings

`TypedXaml.Wpf` supplies the WPF editor schema and checks bindings at
build time. For completion, navigation and Quick Actions,
install the [Visual Studio extension](Migration.md#install-the-cli-and-visual-studio-extension).
It targets Visual Studio 2022 (17.8+) and 2026 (18.x) on x64 and Arm64.
Use the .NET desktop development workload.

For 3.11 completion and navigation, upgrade **both the package and the
extension** to 3.11. Restore and build the project.

## Try completion and navigation

Declare `xmlns:tx="urn:typed-xaml"` on the view. Try a named source.

~~~xml
<StackPanel>
    <TextBox x:Name="Editor" />
    <TextBlock Text="{tx:Bind #Editor.Text}" />
</StackPanel>
~~~

- Request **List Members** (`Ctrl+Space`) after `#` for names or after
  `#Editor.` for properties. Use **F12** on `Editor` to open its
  [XAML declaration](SimpleXaml.md#bind-to-a-named-element-or-ancestor).
- For model paths, declare the type explicitly or use
  [`tx:Scope.DataType="Auto"`](DataType.md#infer-the-root-type-from-a-constructor)
  on a view whose constructors assign the same model type. Press **F12**
  on a property declared in your project.
- With `TypedXaml.Wpf.Controls` 3.11, request [suggestion methods](InputControls.md#typed-suggestions)
  in `SuggestAsync` and item properties in `DisplayMemberPath`. **F12**
  works on the display path even when it comes before the suggestion source.

If [List Members](Migration.md#complete-a-typed-property-path) is empty, wait
for all target frameworks to load. If the stock editor underlines shorthand,
try the [prefixed spelling](SimpleXaml.md#wpf-before-and-after) and build.

<a id="compact-settings-in-visual-studio-2026"></a>

## Change compact settings

For one conflict, qualify the extension as in `Text="{tx:Bind Name}"`.
To change the project, use Quick Actions.

1. Place the caret on `Window`, `Page`, `UserControl` or a shorthand name such as `Spacing`.
2. Press **Ctrl+.** and expand **Open MyApp.csproj for compact settings**.
3. Review the change. The action edits only the unsaved project buffer.
   Press **Ctrl+Z** to undo or save and rebuild. Add prefixes where needed.

| Quick Action | Setting changed to `false` |
| --- | --- |
| Disable implicit properties | `TypedXamlImplicitProperties` |
| Disable implicit markup extensions | `TypedXamlImplicitExtensions` |
| Disable the compact preset | `TypedXamlCompact` |

Explicit settings survive disabling the preset. The submenu requires one
owning project and agreement across loaded targets. Review conditional
settings manually. Save or undo any pending project edits and reopen
Quick Actions if the preview is stale.

The CLI can [preview conflicts](Migration.md#preview-compact-syntax-conflicts).
`dotnet typed-xaml opt-out MyApp.csproj --properties` previews the first edit.

## Editor verification

Release verification runs [headless checks](../eng/Test-VisualStudioQuickFix.ps1).
For [live checks](NativeDevelopment.md#verify-diagnostics-in-the-live-visual-studio-editor),
check the run's IDE version, package, VSIX and selected options separately.

| Check | What it exercises |
| --- | --- |
| Headless Roslyn workspace | Diagnostics, fixes, completion, Quick Info and navigation. The [3.11 tests](../tests/VisualStudioQuickFixSmoke/Program.Language311.cs) check `#Name` and `Auto`. Separate [compiler tests](../tests/TypedXaml.Wpf.Native.Tests/NativeSuggestionTests.cs) cover suggestion paths. |
| Live Visual Studio | Unsaved typo and repair in the editor and Error List. Optional probes exercise completion, undo, navigation and Quick Actions. A provider result alone cannot confirm a visible popup. |
| Visual Studio 2026 with Controls | Pass `-ControlsVerificationRoot` for the [3.11 fixture](../tests/VisualStudioLiveSmoke/Editor311/Editor311.cs). It checks Tab and Go To Definition for an inferred property, a named element and its property, a suggestion handler and a display path. |
| Live Designer | `-IncludeDesigner` checks stock, typed, empty-context and legacy previews. For your view, use `d:Text` or [preview bindings](NativeDevelopment.md#editor-and-hot-reload-coverage) with safe design data. |

### Hot Reload

| Edit | How to see the change |
| --- | --- |
| Ordinary text, margins or `{Binding}` | Try Visual Studio XAML Hot Reload. |
| Simple `{tx:Bind Name}` path | Set `<TypedXamlHotReload>true</TypedXamlHotReload>` in a project property group and rebuild in Debug. Live edits use WPF lookup. For a named source, use `{tx:Bind Text, ElementName=Editor}` because the helper cannot expand `#Editor.Text`. |
| Compiled expression | Use the separate [CLI watcher](ExpressionHotReload.md) for eligible saved `TextBlock.Text` expressions in a single-target `net10.0-windows` app. Keep the same model reads in the same order. |
| Changed dependencies, generated templates, trigger conditions or layout directives | Rebuild and restart. |

For C# getter edits, see [Hot Reload in a running view](NativeDevelopment.md#which-edits-apply-to-a-running-view).

### VSIX distribution

The headless check verifies metadata, compiler isolation, licenses, target
versions and upgrade order. Test installation and upgrade on the intended
hosts separately. The release workflow attaches the VSIX to GitHub releases.
Stable releases can also publish it to the [Visual Studio Marketplace](https://marketplace.visualstudio.com/items?itemName=rosapanter98.TypedXamlWpf).
