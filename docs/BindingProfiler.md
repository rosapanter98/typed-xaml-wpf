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
dotnet typed-xaml profile bindings.json --sort transitions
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
| Transitions | A compiled trigger changed from active to inactive or vice versa. Initial evaluation and connecting a new row establish the starting state. |
| Failures | Evaluations that encounter an error, including recovered getter, expression, formatting and target validation failures. A missing intermediate object alone is not an error. |
| Time | Cumulative time inside the generated refresh, including conversion and synchronous target callbacks. For grid cells this starts at the display read. Dispatcher wait, layout after the refresh and reverse edits to the model are excluded. |

`direct` covers generated direct paths, expressions and named text transfers.
`direct-grid` measures generated display cells. `direct-trigger` measures
compiled rules. All aggregate view and row instances at each site.
A compiler-owned binding left to WPF appears as `wpf` with blank counters.
Stock markup outside typed compilation, clipboard formatting and WPF
internals are outside the measurement.

After a trigger starts inactive, three more evaluations returning true,
true, false add three evaluations and two transitions. A write counts an
update to the generated match flag, even when several setters use it or
another rule determines the effective value. Time includes shared work for rules evaluated together, so
adding their times can count the same read more than once.

## Check dispatcher delays

The dispatcher section covers worker updates routed by generated bindings,
cells and triggers in this assembly. Inline UI changes are excluded. An
`arrival` is one logical request. Several requests can merge into one
delivery. A canceled request, for example for a retired row, records no
delivery. `posts` counts actual attempts to post work, including retries.
One shared post may carry many deliveries.

The five `waitBuckets` count deliveries that waited under 1 ms, 1 to under
4 ms, 4 to under 16 ms, 16 to under 50 ms, and 50 ms or more. Wait time runs
from the pending request to the start of delivery. It excludes the callback's
own work. Let the dispatcher drain before ending a capture. A reset excludes
pending requests from the next set of wait counts.

## Compare the same interaction

Save a capture, change the app and repeat the same operation on the same
data. Pass the earlier capture to `--compare`.

~~~powershell
dotnet typed-xaml profile after.json --compare before.json --sort evaluations
dotnet typed-xaml profile after.json --compare before.json --sort time --top 10 --json
~~~

Changes are **after minus before**. A positive evaluation count means the
new run evaluated that site more often. The CLI converts stopwatch ticks
in each capture to milliseconds before comparing them. `--top` limits
displayed entries while totals cover all recorded sites.

An unchanged binding can move within its file. The CLI matches unique
source identities and only pairs repeated markup at the same position in
an unchanged document. It reports changed, ambiguous or unverified sites
separately. A WPF fallback has no measured cost to subtract. Check
`summary.measuredPairs` and `partial` before using a JSON comparison.

## Understand the capture file

The report uses a logical XAML path, one-based line and column, target and
source member. Expressions use the label `expression` and unobserved WPF
sites use `binding`. Captures exclude model values, expression literals,
exception messages and absolute source paths. Source identifiers can still
reveal project details, so review a file before sharing it.

Version 2 adds a source fingerprint (`documentHash`), a location identity
(`siteId`), trigger transitions and a dispatcher summary. Hashes use UTF-8
text with line endings normalized to LF. The CLI still reads version 1
captures, which lack the source identities required for comparisons.
Both versions store `elapsedTicks` and the matching `timestampFrequency`.
The first 4,096 sites per assembly are retained. `truncated: true` means the
totals cover only those sites. Counters retain no view or row references
and do not add getter calls. A snapshot is consistent per site. In-flight
updates may finish after a reset or save.

Profiling adds timing and counter work in the opted-in Debug configuration.
Use a separate Release benchmark for performance comparisons. Builds without
the flag, builds without `DEBUG` and Release builds emit no profiler. The
feature adds no runtime DLL.

## Jump to XAML in Visual Studio

With the 3.9 extension in Visual Studio 2026, open the solution and the raw
version 2 `.json` file saved by `BindingProfiler.Save`. Put the caret anywhere
inside a `bindings` entry, such as on its `elapsedTicks` value, and press
**F12** (Go to Definition). Visual Studio selects the measured XAML location.

The extension matches the logical path against loaded Typed XAML projects,
including linked pages. It checks both the document and the binding location
against the current editor text, including unsaved changes. One physical file
must match. If the source changed, rebuild and capture again. Version 1
captures lack the source information needed for this check. CLI reports
remain separate from the raw capture.
