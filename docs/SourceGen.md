# SourceGen compatibility

SourceGen generates `InitializeComponent()` for WPF views. For the newer typed
bindings path that uses standard WPF XAML compilation, start with the [README](../README.md).

## Enable SourceGen

Reference the package in a C# or Visual Basic WPF project. SourceGen is the
package default. You can select it explicitly:

```xml
<PropertyGroup>
  <UseWPF>true</UseWPF>
  <WpfXsgEnabled>true</WpfXsgEnabled>
  <WpfXsgBackend>SourceGen</WpfXsgBackend>
</PropertyGroup>
```

For Visual Basic, also set
`<WpfXsgTargetLanguage>VisualBasic</WpfXsgTargetLanguage>`.
SourceGen C# expressions in XAML are available in C# projects.

When migrating from LeXtudio WXSG, use explicit merged dictionaries for
classless resources. Set `WpfXsgAutoMergeClasslessResources` to `true` if
your app relies on the earlier automatic merge. Set
`WpfXsgAppendPoweredBy` to `true` if you want the earlier window-title suffix.

The preview's SourceGen regression suite runs on Windows with the .NET
10.0.4xx SDK. A separate MSBuild toolset needs a Roslyn version compatible
with the packaged analyzer. Classic .NET Framework WPF and older Visual
Studio toolsets are outside the preview's CI coverage. Projects using
`packages.config` get the build imports from the package's `build` assets.

See [LeXtudio's documentation](https://github.com/lextudio/wxsg#readme) for
classic project setup, generated code, and custom markup extensions.
