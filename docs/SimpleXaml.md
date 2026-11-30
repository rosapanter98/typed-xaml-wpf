# Native bindings in WPF

Native uses standard WPF XAML compilation. WXSG prepares selected pages and
generates typed binding factories at build time. Unselected pages use stock WPF.

## Enable a project

Build a local package using the [Windows instructions](NativeDevelopment.md).
In a C# WPF project, reference it and opt in a view:

```xml
<PropertyGroup>
  <UseWPF>true</UseWPF>
  <WpfXsgEnabled>true</WpfXsgEnabled>
  <WpfXsgBackend>Native</WpfXsgBackend>
  <WpfXsgDefaultCompile>false</WpfXsgDefaultCompile>
  <WpfXsgValidateBindings>true</WpfXsgValidateBindings>
</PropertyGroup>
<ItemGroup>
  <PackageReference Include="XamlToCSharpGenerator.Generator.WPF"
                    Version="0.1.86" PrivateAssets="all" />
  <Page Update="Views/CheckoutView.xaml" WpfXsgCompile="true" />
</ItemGroup>
```

Point restore at the local feed containing that package version. Set the view's
DataContext in the usual WPF way and give WXSG its declared type:

```xml
<UserControl x:Class="Example.Views.CheckoutView"
             xmlns="http://schemas.microsoft.com/winfx/2006/xaml/presentation"
             xmlns:x="http://schemas.microsoft.com/winfx/2006/xaml"
             xmlns:vm="clr-namespace:Example.ViewModels"
             xmlns:wx="urn:wxsg"
             x:DataType="vm:CheckoutViewModel">
  <TextBlock Text="{wx:Bind EditorTitle}" />
</UserControl>
```

With validation enabled, WXSG can also check an ordinary `{Binding EditorTitle}`
under a declared type while leaving its execution to WPF. Use ordinary WPF
bindings where a source or target is resolved dynamically.

## Native resource dictionaries

Opt in each resource dictionary using `WpfXsgCompile`. Declare the data type
locally on supported templates and typed styles. WPF still loads the resource
dictionary and resolves resource keys and component URIs.

## Typed Style read bindings

A typed Style needs its own `x:DataType` and a static `TargetType`. Ordinary
bindings in supported read positions can be validated. The package smoke
fixture under `tests/NativePackageSmoke` shows typed styles and triggers.

## Declare namespaces once

Selected pages can use assembly namespace mappings to share XML namespace
declarations. The project under `tests/NativePackageSmoke` shows scoped Native
markup alongside a conventional WPF page.
