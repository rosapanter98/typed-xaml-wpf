# Upgrade to Typed XAML for WPF 2.0

**2.0 turned compact syntax on by default.** Explicit `tx:` names, `x:Class`
and ordinary WPF `{Binding}` still work. If you're moving from 1.x to
[the current release](Upgrade3.md), you can keep the old syntax defaults
without installing each intermediate version.

## Upgrade an existing project

1. To keep 1.x defaults, add the following setting to the WPF project
   before updating its package reference. Keep your existing explicit
   property and extension settings if you use them.

   ~~~xml
   <PropertyGroup>
     <TypedXamlCompact>false</TypedXamlCompact>
   </PropertyGroup>
   ~~~

2. Update the package and rebuild. Open a view that uses custom controls,
   markup extensions or styles. Check any [TX0235](Diagnostics.md#tx0235)
   name conflicts. Qualify the intended name when a real member or custom
   extension owns a shorthand name.
3. To try shorter names later, run a [compact preview](Migration.md#preview-compact-syntax-conflicts)
   with the matching CLI in the trusted project. The preview builds the
   project and reports possible conflicts without editing it.

   ~~~powershell
   dotnet typed-xaml analyze .\MyApp.csproj --compact-preview
   ~~~

Use the narrowest setting that resolves the conflict.

| What you want to keep explicit | Project property | CLI preview |
| --- | --- | --- |
| Attached properties such as `tx:StackPanel.Spacing` | `<TypedXamlImplicitProperties>false</TypedXamlImplicitProperties>` | `dotnet typed-xaml opt-out MyApp.csproj --properties` |
| Extensions such as `{tx:Bind Name}` | `<TypedXamlImplicitExtensions>false</TypedXamlImplicitExtensions>` | `dotnet typed-xaml opt-out MyApp.csproj --extensions` |
| Both, plus the root class, model and namespace declarations | `<TypedXamlCompact>false</TypedXamlCompact>` | `dotnet typed-xaml opt-out MyApp.csproj` |

Explicit settings for properties or extensions take precedence over the
compact preset. Add `--apply` to an `opt-out` command to edit the project,
verify the evaluated setting and rebuild. The CLI rolls back a failed check.
Review conditional, duplicate or computed settings manually.

To keep one page on standard WPF, use
`<Page Update="Views\Legacy.xaml" TypedXamlCompile="false" />` in an
`ItemGroup`. That page must use syntax the WPF compiler understands.

## Try a compact view

Suppose `Views\Orders.xaml.cs` already declares a matching partial
`Orders : UserControl` and the parent supplies an `OrderEditor` as the
runtime `DataContext`. With the compact preset enabled, the entire
`Views\Orders.xaml` can be this short.

~~~xml
<UserControl DataType="OrderEditor">
    <TextBlock Text="{Bind Name, Mode=OneTime}" />
</UserControl>
~~~

`Mode=OneTime` takes a snapshot. For a name that can change, use a
notifying model and `Mode=OneWay`. The short model name must be unique.
For ambiguity, restore the namespace declarations and use
`tx:Scope.DataType="local:OrderEditor"`.

The compiler can infer `x:Class` on a compact `Window`, `Page` or
`UserControl` with a single eligible top-level partial class in its
matching `.xaml.cs` file. The class must directly inherit the stock root.
You can keep the WPF namespace declarations even when omitting `x:Class`.
For other layouts or [TX0236](Diagnostics.md#tx0236), write the fully
qualified `x:Class`.

For existing views, [shorten one spelling at a time](Migration.md#shorten-an-existing-view).
On a stock `ListBox` or `DataGrid`, short `SelectedItems` requires a direct
typed binding to a notifying collection. Keep the
[explicit attached form](SimpleXaml.md#share-a-selection-between-a-list-and-a-grid)
for ordinary WPF bindings.

## Other 2.0 features

- [Generate properties and view templates](Components.md) from C#. Partial
  properties require C# 13 or newer.
- [Write back through a method](ControlFlow.md#two-way-function-bindings).
  `BindBack` implies two-way binding when the mode is omitted.
- [Defer or repeat content](ControlFlow.md) with `tx:Load`, `tx:If` and
  `tx:For`. Each template has its own WPF name scope. For large collections,
  use a virtualizing list.

For the original release and its full selection example, see the
[2.0.0 guide](https://github.com/rosapanter98/typed-xaml-wpf/blob/v2.0.0/docs/Upgrade2.md).
