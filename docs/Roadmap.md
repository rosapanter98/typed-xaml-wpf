# Typed XAML for WPF roadmap

Start with the [3.11 upgrade guide](Upgrade3.md) for changes that affect
an existing app. The [syntax index](README.md) links to working examples.

## 3.11.0 · Faster edits and safer forms

1. Reuse [the compiler process across C# edits](NativeDevelopment.md#benchmark-wpf-builds)
   while rechecking every affected view. [Reuse compiled WPF pages](NativeDevelopment.md#reuse-compiled-markup-in-a-retained-msbuild-host)
   when the local assembly metadata matches. Show [which expressions can reload](ExpressionHotReload.md)
   before launching an app and reduce the work on each eligible save.
2. Compile [typed search paths and async suggestions](InputControls.md#typed-suggestions)
   for single and multiple selection. Keep selected items visible when the query changes.
3. Infer a [root model from its constructor](DataType.md#infer-the-root-type-from-a-constructor),
   bind to `#Name.Property` and give canceled tasks a separate [view](ControlFlow.md).
4. Update form summaries as fields change, put [server errors beside fields](Forms.md#handle-a-rejection-from-the-server),
   retry a failed refresh without repeating a write and [translate control labels](Controls.md#translate-control-labels).
5. [Verify several scenarios](BindingProfiler.md#run-a-suite-and-keep-profiles)
   in isolated processes, inspect the causes of failures and measure whether
   [skipping inactive inputs](BindingProfiler.md#find-inactive-expression-and-trigger-inputs) helps an individual view.

## How to verify 3.11

- [Compare warm and separate-process builds](BindingComparison.md#warm-builds-of-200-views-in-311).
  Include a C# edit that changes metadata so a cached page cannot hide a broken binding.
- Run the [quickstart](Quickstart.md) with and without the MVVM Toolkit.
  Check the XAML location for a misspelled binding and rebuild after correcting it.
- [Check the release candidate](NativeDevelopment.md#release-a-version) on
  the commit that will ship. Include the 3.10.0 upgrade and rollback, both
  Visual Studio versions, Windows CI and a dry run with publishing disabled.

## Earlier releases

The [changelog](../CHANGELOG.md) records shipped behavior. The
[3.10 roadmap snapshot](https://github.com/rosapanter98/typed-xaml-wpf/blob/v3.10.0/docs/Roadmap.md)
preserves earlier experiments, measurements and design decisions. See
[the archived build benchmarks](https://github.com/rosapanter98/typed-xaml-wpf/blob/v2.3.0/docs/BindingComparison.md)
for the original 1.x and 2.x measurements.
