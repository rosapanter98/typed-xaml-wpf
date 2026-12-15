# Compact settings in Visual Studio 2026

Use the 2.0 Typed XAML Quick Actions extension to change how a WPF project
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

The 2.0 extension offers `SelectedItems` shorthand on stock DataGrid and
ListBox controls only when every project and target using the view supports
it. With a 1.x package, keep `tx:DataGrid.SelectedItems` or
`tx:ListBox.SelectedItems`. Other supported shortcuts remain available.

For a read-only scan across projects, run the
[compact preview](Migration.md#preview-compact-syntax-conflicts). To preview
the same project edit from a terminal, run
`dotnet typed-xaml opt-out MyApp.csproj --properties`.
