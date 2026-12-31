# Typed XAML for WPF Quick Actions

Navigate from a XAML binding to its C# property, fix a misspelled path
and preview a typed version of an existing WPF view. The extension
supports Visual Studio 2022 (17.8+) and Visual Studio 2026.

![Typed XAML for WPF in Visual Studio](https://rosapanter98.github.io/typed-xaml-wpf/vsix-showcase.jpg)

## Try it on one view

1. Install the matching [compiler package](https://www.nuget.org/packages/TypedXaml.Wpf)
   in a C# WPF project. See [installation and migration](https://rosapanter98.github.io/typed-xaml-wpf/migration.html).
2. Open a XAML view and place the caret on the root `x:Class`.
3. Press **Ctrl+.** and choose **Type this view…**. Review the proposed
   model, each converted binding and any paths that need ordinary WPF.
4. Confirm the runtime model before applying the changes. One Undo
   restores the previous text.

## What's new in 3.11.0

With the matching compiler, type `#` inside a typed binding to see named
elements in scope. Type `.` to list their properties. For example,
use `{Bind #Editor.Text}` to read a text box named `Editor`. Press **F12**
on the name to go to its XAML declaration.

The editor recognizes constructor-inferred
[`Auto` scopes](https://rosapanter98.github.io/typed-xaml-wpf/x-datatype-wpf.html#infer-the-root-type-from-a-constructor),
`tx:Canceled` branches and [typed picker paths](https://rosapanter98.github.io/typed-xaml-wpf/inputs.html#typed-suggestions).

## Everyday shortcuts

| Action | Shortcut |
| --- | --- |
| Complete a binding path or column option | **Ctrl+Space** |
| Go to a property or named element | **F12** |
| Review fixes for a typo, missing scope or missing enum cases | **Ctrl+.** |

In Visual Studio 2026, open a matching [binding profile](https://rosapanter98.github.io/typed-xaml-wpf/binding-profiler.html)
and press **F12** on a binding to go to its XAML source. If the view has
changed, rebuild and capture again.

[Quickstart](https://rosapanter98.github.io/typed-xaml-wpf/getting-started.html) · [Project settings](https://rosapanter98.github.io/typed-xaml-wpf/compact-settings.html) · [Changelog](https://github.com/rosapanter98/typed-xaml-wpf/blob/main/CHANGELOG.md)
