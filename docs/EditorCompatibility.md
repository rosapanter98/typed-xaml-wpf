# Compact settings in Visual Studio 2026

Use the Typed XAML Quick Actions extension to change how a WPF project
interprets shorthand. The extension edits the project's XML in Visual Studio.
It never saves the file or rewrites your views.

1. Place the caret on `Window`, `Page` or `UserControl` in the opening tag.
   You can also use a name such as `Spacing`, `SelectedItems`, `Bind` or `Call`.
2. Press **Ctrl+.** and expand **Open MyApp.csproj for compact settings**.
3. Review the proposed setting. Select the narrowest option that solves
   the conflict.
4. In the project editor, press **Ctrl+Z** to undo the edit or save and
   rebuild. Existing views that depend on shorthand might need prefixes.

| Quick Action | Setting changed to `false` |
| --- | --- |
| Disable implicit properties | `TypedXamlImplicitProperties` |
| Disable implicit markup extensions | `TypedXamlImplicitExtensions` |
| Disable the compact preset | `TypedXamlCompact` |

Disabling the preset leaves explicit property and extension settings
in effect. To change just one expression, keep the project settings and
qualify it, for example `Text="{tx:Bind Name}"` with `xmlns:tx="urn:typed-xaml"`.

The submenu offers enabled settings shared by all loaded target frameworks
of a single owning project. Linked views with multiple owners, incomplete
frameworks, and ambiguous or conditional settings need manual review.
If the project file already has unsaved edits, save or undo those first and
reopen Quick Actions. The extension skips edits if the preview is stale.

The extension offers `SelectedItems` shorthand on stock DataGrid and
ListBox controls only when every project and target using the view supports
it. With a 1.x package, keep `tx:DataGrid.SelectedItems` or
`tx:ListBox.SelectedItems`. Other supported shortcuts remain available.

For a read-only scan across projects, run the
[compact preview](Migration.md#preview-compact-syntax-conflicts). To preview
the same project edit from a terminal, run
`dotnet typed-xaml opt-out MyApp.csproj --properties`.

## Editor verification

| Check | Coverage for 2.8 |
| --- | --- |
| Headless Roslyn workspace | [Conditional content and deferred images](ControlFlow.md#check-bindings-in-visual-studio) use the unsaved buffer for member lists, Go to Definition, hover and reverse references. The smoke test also checks invalid directives and independent template name scopes. |
| Visual Studio 2026 | The local 18.12 private desktop run passed completion, compact views, navigation and the ordinary binding Quick Action with matching 2.8 packages. |
| Designer | The same run verified stock, typed with and without design data, and legacy previews. These fixtures do not cover every control or directive. |
| Hot Reload | A separate .NET 8 C# Hot Reload check updated stock, typed and expression text in the same WPF process. Rebuild and restart after editing generated bindings, templates and directives. The [earlier live results](NativeDevelopment.md#editor-and-hot-reload-coverage) distinguish layout changes from compiled expressions. |

### VSIX distribution

Run the [local VSIX check](Migration.md#typed-xaml-editor-tools) before distributing a build.
It verifies the packaged metadata, compiler isolation, licenses, supported
targets and increasing version numbers. The manifest targets Visual Studio
17.8 through 18.x on x64 and Arm64. Test installation and upgrade on the
intended hosts separately.

The release workflow attaches the VSIX to GitHub releases. Stable releases
can also publish that archive to the [Visual Studio Marketplace](https://marketplace.visualstudio.com/items?itemName=rosapanter98.TypedXamlWpf).
Preserve the [extension ID and increase its version](https://learn.microsoft.com/en-us/visualstudio/extensibility/how-to-update-a-visual-studio-extension).
For a signed package, use a [trusted certificate](https://learn.microsoft.com/en-us/visualstudio/extensibility/signing-vsix-packages)
and verify the final archive before recording its hash. Review the
[Marketplace package details](https://learn.microsoft.com/en-us/visualstudio/extensibility/visualstudio-extensibility/ship/publish-to-marketplace)
before publishing.
