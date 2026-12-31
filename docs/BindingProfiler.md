# Profile binding updates

Use a short Debug capture to find which XAML bindings refresh most often,
spend time evaluating or recover from errors. The counters belong to a source
location. Scrolling through a thousand rows still gives one entry for a
column. Choose the [CLI](nuget/Tool.md) command that matches your input.

| What you have | Command |
| --- | --- |
| Binding counters from `BindingProfiler.Save` or `verify --capture` | `dotnet typed-xaml profile bindings.json` |
| One control property from `BindingProfiler.SaveExplanation` | `dotnet typed-xaml explain save.json` |
| A static scenario method in a trusted WPF executable | `dotnet typed-xaml verify Loans.csproj --scenario Loans.Checks.Rename` |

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

Run the following from the directory containing the capture.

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

## Explain a control

Use the same Debug profiler to inspect one live control on its UI
thread. For example, select a loan, clear its borrower and inspect Save.

In Visual Studio 2026 with matching compiler and extension versions,
enable the Debug profiler above and rebuild. Put the caret on
`x:Name="Save"` in the page and press **Ctrl+.**. Choose **Copy Watch
expression for 'Save.IsEnabled'**. Pause on the UI thread in the view's
code-behind after `InitializeComponent()` and paste into Watch. The
expression calls `BindingProfiler.Describe` to show the current state,
observed causes and binding locations on one line.

Select a built-in dependency property in the XAML to inspect that property
instead. The action requires a unique page field. For a recycled template
or a conditional child, use the actual instance in code. Where the source
is unambiguous, the menu also links to the bound member or to a Toolkit
command's handler and `CanExecute` guard. Following a link or previewing
the expression does not run the application code.

For a report you can save and compare, use the same control and property.

```csharp
#if TYPEDXAML_WPF_BINDING_PROFILER
TypedXaml.Wpf.Diagnostics.BindingProfiler.SaveExplanation(
    Save, UIElement.IsEnabledProperty, "save.json");
#endif
```

```powershell
dotnet typed-xaml explain save.json
dotnet typed-xaml explain save.json --json
```

The report identifies the dependency property's value source, coercion,
animation, control state, validation and known command conditions.
`BindingProfiler.Explain(Save, UIElement.IsEnabledProperty)` returns the
same JSON in memory. Use the exact target instance, especially in a
recycled template. The report can show the selected branch of a direct
conditional and the binding's last transfer. A WPF attachment does not
tell you whether a converter produced the intended value.

For a disabled button, check the ancestor and command observations first.
The Controls form can distinguish a missing edit, validation in
progress, a pending save and a rejection observed during the last submit
check. For a generated `{Call}` command, the report can show an in-flight
call or whether the last `When` check passed, returned false or failed to
evaluate. Disconnecting the row hides its old observations. A validation
error nearby isn't necessarily the reason the button is disabled. The
inspector never calls `CanExecute` or replays a guard to discover the answer.

The capture contains identifiers, source locations and diagnostic state.
It omits application values, error text and command parameters. Review
identifiers and paths before sharing. In Visual Studio 2026 use F12 on a
binding location when the source still matches. Use `profile` for aggregate
counters across instances and `explain` for a single control.

## Verify a WPF interaction

Use the CLI with a trusted SDK-style .NET 8 or later C# WPF executable
and the matching package. Add a static method to the app. For example,
if `LoanView` has a named `TextBlock` called `Title` and its observable
model has a `Name` property, check both the initial and updated display.

```csharp
#if TYPEDXAML_WPF_VERIFY
using TypedXaml.Wpf.Diagnostics;

namespace Loans;

internal static class Checks
{
    internal static void Rename(BindingCheck check)
    {
        var model = new Loan { Name = "Camera" };
        var view = new LoanView { DataContext = model };
        check.Drain();
        check.Equal("Initial title", "Camera", view.Title.Text);
        model.Name = "Tripod";
        check.Drain();
        check.Equal("Updated title", "Tripod", view.Title.Text);
    }
}
#endif
```

```powershell
dotnet typed-xaml verify Loans.csproj --scenario Loans.Checks.Rename --json
```

The CLI builds Debug twice in fresh directories and runs the scenario on
an STA dispatcher in each process. Both builds use the typed compiler.
The baseline leaves binding transfers to WPF. The other build enables
eligible direct bindings. The CLI checks both entry points before running
either. The scenario replaces normal startup, so initialize any required
application resources, test data or hidden presentation source yourself.
Project builds and scenarios can run application code. Use a disposable
database and run only projects you trust.

- Use `check.True` or `check.Equal` for at least one expected result.
  Both modes can agree on the same bug. `check.Observe` adds a value to
  the comparison without requiring a fixed expectation.
- Use unique, stable labels in the same order. Compare scalar values such as
  text, numbers, enums, dates and Boolean flags. Labels can appear in the
  report, so keep application data out of them.
- Return `void` or `Task`. Await asynchronous work explicitly.
  `check.Drain()` lets queued dispatcher work through. It cannot complete
  a network request, timer or database operation for you.
- Use `--framework net10.0-windows` for a multitargeted project. Use
  `--scratch` with an existing directory outside the project for the
  temporary builds.

Use standard build output paths for the app and every referenced project.
`verify` checks the paths before building. It rejects explicit build-property
overrides on `ProjectReference`, such as `AdditionalProperties`, that can
change a child project's output paths. A Windows app can reference a
platform-neutral library targeting its own framework.

If the project uses NuGet lock files, run `dotnet restore` first to
create or update them. Verification uses locked restore and leaves source
lock files alone.

A passing run requires every assertion to pass, all observations to
match and at least one direct site to execute. Compare `exercisedSites`
with `directSites` to see how much ran. WPF site counts describe compiler
coverage. They do not count runtime reads. Unvisited views and unobserved
side effects are outside the comparison.

See the [working Checkout scenario](../samples/EquipmentCheckout/Verification/LoanBindingScenario.cs)
for editing a real form, inspecting the Save command and checking the
persisted loan in SQLite.

### Run a suite and keep profiles

With the 3.11 CLI and package, repeat `--scenario` for methods in the same
application and framework. For example, suppose the app defines both a rename
check and a save check. Run this from the directory above the project.

~~~powershell
dotnet typed-xaml verify Loans/Loans.csproj --scenario Loans.Checks.Rename --scenario Loans.Checks.Save --capture ./profiles
dotnet typed-xaml profile ./profiles/002-direct.json --sort failures
~~~

The CLI builds the two configurations once. Each method runs in a fresh
process per configuration, with its own dispatcher, working directory and
temporary directory. The build output directory is shared across scenarios
in the same mode. Use separate disposable data per run. The CLI checks each
scenario independently and returns a failure if any scenario fails.

`--capture` requires a new directory outside the application project and
its referenced projects. The two files for the first scenario are
`001-baseline.json` and `001-direct.json`.
The CLI validates the profiles before exporting them. A failed assertion
can still produce a useful profile. A scenario that crashes or fails to
return a valid result may have no profile.

The capture report lists direct sites by XAML location. A **measured** site
ran at least once. An **untouched** site was registered but never evaluated
during this scenario. Check failures even on a passing test. A getter can
throw and recover before the final assertion. WPF registrations alone give
no evidence of runtime reads.

To assert why a command stopped, use the Debug inspector's observed cause
code. In a view with a generated `{Call}` command, this check verifies a
rejected `When` guard without invoking the command or running the guard again.

~~~csharp
check.True("Save disabled", !view.Save.IsEnabled);
check.Cause("Save guard rejected", view.Save, System.Windows.UIElement.IsEnabledProperty, "method-rejected");
~~~

Use `explain` to find the codes associated with a control. Causes can
describe conditions observed alongside the disabled state. For example,
a validation error does not guarantee that a command rejected the save.

For scripts, `--json` keeps the original version 1 report for one scenario
without capture. Repeating `--scenario` or adding `--capture` selects version
2 with a top-level `passed` flag and an ordered `scenarios` array. Each entry
contains its scenario name, results for both modes and failures. With
capture, `captures` identifies each exported file and `sites` lists direct
locations and counters. No observed values or comparison fingerprints are
included.

### Find inactive expression and trigger inputs

~~~powershell
dotnet typed-xaml profile ./profiles/002-direct.json --sort skipped
~~~

For direct expressions and compiled triggers, `branchSignals` counts
signals where the profiler could determine which inputs were active.
Trigger counters include only UI-thread changes outside a reentrant refresh.
A shared input can count once for each affected trigger.
If `activeBranches` is false, a report of
six potential skips out of nine means six signals affected only inactive
inputs. The CLI suggests trying [active branch tracking](Upgrade3.md#skip-updates-from-inactive-branches)
on that view. Enable it only when your model raises the relevant
notifications, then repeat the same scenario.

When tracking is enabled, `skippedSignals` counts actual skips. Comparisons
show both modes separately and omit a numerical skip delta across a mode
change. Skips describe notification routing. Measure the Release build
separately to check the effect on time and allocations.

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
separately. A WPF fallback has no measured cost to subtract.
Check `partial` for incomplete comparisons. `summary.comparablePairs` counts
pairs with direct counters, including a zero when one side never ran. In
version 3, `summary.measuredPairs` counts the pairs that ran on both sides.
Version 2 retains its original count of all comparable pairs.

## Understand the capture file

The report uses a logical XAML path, one-based line and column, target and
source member. Expressions use the label `expression` and unobserved WPF
sites use `binding`. Captures exclude model values, expression literals,
exception messages and absolute source paths. Source identifiers can still
reveal project details, so review a file before sharing it.

Version 2 adds a source fingerprint (`documentHash`), a location identity
(`siteId`), trigger transitions and a dispatcher summary. Hashes use UTF-8
text with line endings normalized to LF. Version 3 adds branch counters
only to sites where signals were observed. Captures without branch counters
remain version 2. The CLI still reads version 1 captures, which lack the
source identities required for comparisons. All versions store `elapsedTicks`
and the matching `timestampFrequency`.
The first 4,096 sites per assembly are retained. `truncated: true` means the
totals cover only those sites. Counters retain no view or row references
and do not add getter calls. A snapshot is consistent per site. In-flight
updates may finish after a reset or save.

Profiling adds timing and counter work in the opted-in Debug configuration.
Use a separate Release benchmark for performance comparisons. Builds without
the flag, builds without `DEBUG` and Release builds emit no profiler. The
feature adds no runtime DLL.

## Jump to XAML in Visual Studio

With the 3.11 extension in Visual Studio 2026, open the solution and a raw
version 2 or 3 `.json` file from `BindingProfiler.Save` or `verify --capture`.
Put the caret anywhere
inside a `bindings` entry, such as on its `elapsedTicks` value, and press
**F12** (Go to Definition). Visual Studio selects the measured XAML location.

The extension matches the logical path against loaded Typed XAML projects,
including linked pages. It checks both the document and the binding location
against the current editor text, including unsaved changes. One physical file
must match. If the source changed, rebuild and capture again. Version 1
captures lack the source information needed for this check. CLI reports
remain separate from the raw capture.
