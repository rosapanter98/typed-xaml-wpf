# Earlier releases

<a id="migrating-from-sourcegen-in-06"></a>
<a id="switch-a-c-project-to-native"></a>
<a id="enable-sourcegen"></a>

## C# SourceGen projects

[TypedXaml.Wpf 0.9.0](https://www.nuget.org/packages/TypedXaml.Wpf/0.9.0)
is the last release with the SourceGen backend. Version 1.0
uses WPF's markup compiler for all views. Selecting SourceGen or enabling
its options causes build error [TX0317](Diagnostics.md#tx0317).

[SourceGen documentation for 0.9.0](https://github.com/rosapanter98/typed-xaml-wpf/blob/v0.9.0/docs/SourceGen.md)

## Visual Basic projects

Starting with 0.8.0, Typed XAML supports C# projects only. A VB project that
uses Typed XAML can pin the package to 0.7.0. To use standard WPF, remove the
package reference or set `<TypedXamlEnabled>false</TypedXamlEnabled>` in the
VB project if the reference is shared. See [TX0318](Diagnostics.md#tx0318).
