# Profile binding updates

Use a short Debug capture to find which XAML bindings refresh most often,
spend time evaluating or recover from errors. The counters belong to a source
location. Scrolling through a thousand rows still gives one entry for a
column.

## Capture one interaction

In an SDK-style C# WPF app targeting .NET 8 or later, enable the profiler for
Debug builds. This example also enables direct bindings so the generated
transfers can be measured. If the app already uses them, keep its existing
settings.

~~~xml
<PropertyGroup Condition="'$(Configuration)' == 'Debug'">
  <TypedXamlDirectBindings>true</TypedXamlDirectBindings>
  <TypedXamlBindingProfiler>true</TypedXamlBindingProfiler>
</PropertyGroup>
~~~

Rebuild the app with a class-backed typed view. In that same project, reset
the counters after the view loads, then save after the interaction and any
queued UI work have finished. For example, these calls can go in separate
Debug command handlers.

~~~csharp
#if TYPEDXAML_WPF_BINDING_PROFILER
global::TypedXaml.Wpf.Diagnostics.BindingProfiler.Reset();
#endif

// Reproduce the interaction. Let the dispatcher process pending work.

#if TYPEDXAML_WPF_BINDING_PROFILER
global::TypedXaml.Wpf.Diagnostics.BindingProfiler.Save(@"E:\TestSpace\Loans\bindings.json");
#endif
~~~

Choose an existing, writable directory. `Save` writes the current snapshot
synchronously and replaces that file. It leaves the counters running. Use
`Reset` to start another measurement. Each assembly has its own internal
profiler and its own totals.

From the directory containing the capture, use the [CLI](nuget/Tool.md).

~~~powershell
dotnet typed-xaml profile bindings.json
dotnet typed-xaml profile bindings.json --sort notifications --top 10
dotnet typed-xaml profile bindings.json --sort failures --json
~~~

Start with a high-notification location and compare evaluations with writes.
For example, a grid cell can reevaluate after its row raises `PropertyChanged`,
then skip a write because the formatted text is unchanged. A throwing getter
can produce both a failure and a write when the binder applies a fallback.

## Read the counters

| Counter | What it counts |
| --- | --- |
| Notifications | Matched source changes delivered to this binding after dispatcher routing and any coalescing. Includes named text changes. |
| Evaluations | Generated refresh attempts, including initial and recycled-view reads. Clearing a direct grid cell for a null row or a new-item placeholder counts even when it skips the getter. Rebinding can cause an evaluation without a notification. |
| Writes | Completed transfers to the target, including fallback assignments. An equal value counts if the setter ran. Canceled and skipped transfers do not count. |
| Failures | Evaluations that encounter an error, including recovered getter, expression, formatting and target validation failures. A missing intermediate object alone is not an error. |
| Time | Cumulative time inside the generated refresh, including conversion and synchronous target callbacks. For grid cells this starts at the display read. Dispatcher wait, layout after the refresh and reverse edits to the model are excluded. |

`direct` covers generated direct paths, expressions and named text transfers.
`direct-grid` measures generated display cells. Both aggregate all view and
row instances at each site. A compiler-owned binding left to WPF appears as
`wpf` with blank counters. Stock markup outside typed compilation, trigger
logic, clipboard formatting and WPF internals are outside the measurement.

The report uses a logical XAML path, one-based line and column, target and
source member. Expressions use the label `expression` and unobserved WPF
sites use `binding`. Captures exclude model values, expression literals,
exception messages and absolute source paths. Source identifiers can still
reveal project details, so review a file before sharing it.

The version 1 JSON stores `elapsedTicks` and the matching `timestampFrequency`.
The first 4,096 sites per assembly are retained. `truncated: true` means the
totals cover only those sites. Counters retain no view or row references
and do not add getter calls. A snapshot is consistent per site. In-flight
updates may finish after a reset or save.

Profiling adds timing and counter work in the opted-in Debug configuration.
Use a separate Release benchmark for performance comparisons. Builds without
the flag, builds without `DEBUG` and Release builds emit no profiler. The
feature adds no runtime DLL.
