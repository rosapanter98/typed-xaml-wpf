# Native publication protocol

In a Native build, a **publication** is the local record of prepared XAML,
generated C# and the inputs WPF needs to compile them. It lives under
`IntermediateOutputPath` and can be reused on later builds. Start with
[the build profile](NativeDevelopment.md#see-why-a-build-regenerated-pages)
to see why preparation ran, or [inspect the output](#inspect-the-output-of-a-normal-build)
to trace one view.

| Symptom | First check |
| --- | --- |
| A view seems stale | Compare the authored and prepared paths. Verify the selected project, configuration and target framework before cleaning. |
| `TX0306` reports an input change | Finish the save or generator update, then rebuild. The previous committed files remain available. |
| `TX0315` reports a conflict | Let the competing build or Clean finish. Give each project and target framework a separate intermediate directory. [Check ownership](#ownership-and-cleanup) before retrying. |
| A diagnostic points into generated code | Check [source-map requirements](#diagnostic-provenance) and look for a `TX0311` mapping warning. |
| A build stopped unexpectedly | Retry the build. If you need to remove generated output, restore first after a project rename and use `dotnet clean`. |

## Storage and authority

~~~text
<Intermediate>/wxsg/
  native/publication_<16 hexadecimal ordinal>.xml
  native-content/objects/<content identity>/<original generated relative path>
  native-content/contexts/<context identity>/wxsg/native.inputs.xml
  native-content/contexts/<context identity>/wxsg/native.context.g.cs
  native-staging/<request GUID>/...
~~~

MSBuild owns the preparation decision, page metadata and cancellation.
The compiler prepares a private candidate under `native-staging`. A
standalone invocation of the [Native compiler](#cli-request-and-no-op-contract)
uses the same publication store.

A complete `NativeOutputs` record has `SchemaVersion="2"` and an input
signature. It records `ProjectDirectory`, `ProjectName`, `AssemblyName` and
`IntermediateDirectory`, original `Page` metadata, generated `Source`
entries and both context paths. Each dependency has a path, SHA-256,
length and UTC write ticks. The XML is UTF-8 without a BOM. The final
line contains a checksum of the preceding XML bytes.

~~~text
LF<!-- WXSG-COMMIT:<SHA256 of the preceding XML bytes> -->LF
~~~

Readers work backward from the highest ordinal to find a complete record
whose checksum, metadata, context and dependencies validate. A damaged
new record cannot supersede an older valid one. Every reuse reconstructs
`FileWrites` from the dependencies and the record itself. Loose files or
directory names alone cannot establish ownership.

Prepared and binding objects retain their logical storage IDs and basenames.
In 3.11 the first 24 hexadecimal digits of the SHA-256 digest determine
the directory. This keeps paths in WPF's generated C# consistent across
edit histories. Reuse requires the full digest to match. If the same path
contains different bytes, the publisher writes to a unique recovery
directory and leaves the existing file intact. Older records remain readable.

The context directory links `native.context.g.cs` to `native.inputs.xml`.
The C# file contains only an auto-generated comment. Its path lets the WPF
temporary project locate the manifest. The publisher reuses the pair
when the request metadata still matches.

With no selected pages and no resource-key audit, the task publishes
only the parent context without launching the compiler. A source-content
edit can then keep the same publication while WPF compiles the changed
source. Changing forwarded settings or deselecting the last typed page
updates the publication.

### Reuse after editing a view

For a compilation request, the task hashes local XAML and C# sources,
additional files, analyzer configurations and reference assemblies. The
compiler verifies the expected text-input hashes against the bytes it
actually reads. If an input changes or disappears before the read,
`TX0306` identifies the affected file. A change after that read belongs
to the next build. WPF and Csc read their own inputs.

Saving identical project source text can keep a cache hit. Changing
bytes without changing file length or timestamp still invalidates it.
References, tools and some additional inputs also carry file stamps.
The task checks generator dependencies for eligible worker requests.
It combines parallel reads in input order. The file helper can process
up to four files concurrently for batches of at least 128, or eight for
batches of at least 256 on machines with 16 or more logical processors.

| Change | What the task and compiler can reuse |
| --- | --- |
| No input change | The task checks the committed files, replays diagnostics under the current warning policy and skips the compiler. |
| One standard `Window`, `Page` or `UserControl` | The compiler reads the current XAML and runs peer generators. When the shared context is unchanged it can keep untouched pages, binding factories, source maps and event checks. |
| Existing C# source text | Native reruns generators and rechecks every selected page. An eligible [worker](NativeDevelopment.md#optional-compiler-process-reuse) can retain verified syntax trees and references. |
| Changed generated members, base classes, application resources, dictionaries or shared inputs | Expect fresh validation. Byte-identical regenerated files can still reuse their installed copies. |
| A previous warning | On a page edit, `TX0210`, `TX0246` and `TX0247` require rechecking affected pages. Other warnings can force a full pass. Informational `TX0241` reports follow their verified page and source locations. |

The compiler can share one verified XAML text snapshot between Native and
peer generators in the same invocation. Each role retains its own item
metadata. Parsing can run in parallel, with results consumed in project
order. If a regenerated file has the same relative path and digest as
an eligible verified object, the compiler can omit the temporary copy.
MSBuild resolves it from the previous record and validates the installed
bytes again. Standalone exports include every generated file.

Reusing a prepared page and [reusing compiled WPF markup](NativeDevelopment.md#reuse-compiled-markup-in-a-retained-msbuild-host)
are separate decisions. A C# edit can require fresh preparation of every
page while leaving the temporary assembly unchanged. An eligible MSBuild
node can then keep the compiled pages.

### Inspect the output of a normal build

To list the files that Native prepared, run the following in the WPF project.

~~~powershell
dotnet build -p:TypedXamlEmitGeneratedFiles=true
~~~

The build output lists each selected XAML page beside its prepared file, followed
by the generated C# paths. These paths also work when the build reuses its
previous output. In a multi-target project, the framework appears on each line.

The setting also enables Roslyn's `EmitCompilerGeneratedFiles` and defaults
an unset `CompilerGeneratedFilesOutputPath` to
`$(IntermediateOutputPath)generated` when the intermediate path is
available. Native writes its prepared XAML and binding sources either way.

For a Debug `net8.0-windows` project, the usual publication directory is
`obj/Debug/net8.0-windows/wxsg/`. Find the `Page` with your `OriginalPath`.
Its `Path` points to `native-content/objects/<identity>/prepared/view_<id>.xaml`.
`Source` entries point to `bindings/` inside the object store. A selected
page may have no binding source. Classless dictionaries with bindings use
a generated owner name.

The repository includes a reader that validates the commit and its dependencies.
From the repository root, point it at the consumer's `wxsg` directory.

~~~powershell
. ./eng/NativePublication.Helpers.ps1
$publication = Read-WxsgPublication 'C:\src\OrdersApp\obj\Debug\net8.0-windows\wxsg'
$publication.Document.SelectNodes('/NativeOutputs/Page') | ForEach-Object {
    [pscustomobject]@{ Original = $_.GetAttribute('OriginalPath'); Prepared = $_.GetAttribute('Path') }
}
$publication.Document.SelectNodes('/NativeOutputs/Source') | ForEach-Object {
    $_.GetAttribute('Path')
}
~~~

WPF compiles the prepared XAML to BAML and emits its usual initialization
and event hookup code. For a generated markup extension with an `Id`,
look up the matching initializer case in the generated binding source.
The names and IDs are implementation details.

### Read a generated binding

Set the view's WPF `DataContext` to an `OrdersViewModel` that implements
`INotifyPropertyChanged` and raises `PropertyChanged` for `Query`, `ItemCount`,
and `IsBusy`. The editable `Query` property is a string. `tx:Scope.DataType`
supplies the type for compilation.

~~~xml
<UserControl x:Class="MyApp.Views.OrdersView"
             xmlns="http://schemas.microsoft.com/winfx/2006/xaml/presentation"
             xmlns:x="http://schemas.microsoft.com/winfx/2006/xaml"
             xmlns:vm="clr-namespace:MyApp.ViewModels"
             xmlns:tx="urn:typed-xaml"
             tx:Scope.DataType="vm:OrdersViewModel">
    <StackPanel>
        <TextBox Text="{tx:Bind Query, Mode=TwoWay, UpdateSourceTrigger=PropertyChanged}" />
        <TextBlock Text='{tx:Expression ItemCount is > 0 ? "Items ready" : "No items"}' />
        <TextBlock Text="Loading" Visibility="{tx:Visible IsBusy, FallbackValue=Collapsed}" />
    </StackPanel>
</UserControl>
~~~

This example shows a WPF-backed binding from an earlier SDK 8.0.100
build. Current optimizations, including direct bindings, can produce
different code. `__wxsg` is the view's CLR namespace. The `Id` selects
an initializer in `MyApp_Views_OrdersView.native-bindings.g.cs`.

~~~xml
<TextBox Text="{__wxsg:__WXSG_Binding_C28CC4D3888424158356BA3AExtension Id=0}" />
<TextBlock Text='{__wxsg:__WXSG_Binding_C28CC4D3888424158356BA3AMultiExtension Id=1}' />
<TextBlock Text="Loading" Visibility="{__wxsg:__WXSG_Binding_C28CC4D3888424158356BA3AExtension Id=2}" />
~~~

The C# excerpts below omit the authored location arguments and `#line`
directives. In the generated file, those directives point to the original
XAML attribute.

**Bind, ID 0** creates a WPF `Binding`. Its path uses a descriptor with
a typed getter and setter. WPF applies the mode and update trigger.

~~~csharp
__wxsgBinding.Mode = global::System.Windows.Data.BindingMode.TwoWay;
__wxsgBinding.Path = new global::System.Windows.PropertyPath("(0)",
    new global::__TypedXamlNativeDescriptors_73AF1CC0EC27642EF8464EA6.__WXSG_WritableProperty<global::MyApp.ViewModels.OrdersViewModel, string>(
        "Query", __source => __source.@Query, (__source, __value) => __source.@Query = __value));
__wxsgBinding.UpdateSourceTrigger = global::System.Windows.Data.UpdateSourceTrigger.PropertyChanged;
~~~

**Expression, ID 1** creates a one-way `MultiBinding`. Its child bindings
observe the model and `ItemCount`.

~~~csharp
__wxsgBinding.Bindings.Add(new global::System.Windows.Data.Binding("."));
__wxsgBinding.Bindings.Add(new global::System.Windows.Data.Binding
{
    Path = new global::System.Windows.PropertyPath("(0)",
        new global::__TypedXamlNativeDescriptors_73AF1CC0EC27642EF8464EA6.__WXSG_ObservedProperty<global::MyApp.ViewModels.OrdersViewModel, int>(
            "ItemCount", __source => __source.@ItemCount))
});
~~~

When the count changes, WPF calls the generated converter. After checking the
model's type, the converter returns the computed text.

~~~csharp
return (object)((__context.@ItemCount is > 0 ? "Items ready" : "No items"));
~~~

**Visible, ID 2** uses a one-way `Binding` for this simple Boolean
property. Its descriptor reads `IsBusy`, and WPF's converter maps the
result to `Visible` or `Collapsed`. A computed test such as
`IsBusy && ItemCount > 0` uses the expression converter instead.
Coalesce a nullable Boolean explicitly, for example `IsBusy ?? false`.

~~~csharp
__wxsgBinding.Mode = global::System.Windows.Data.BindingMode.OneWay;
__wxsgBinding.Path = new global::System.Windows.PropertyPath("(0)",
    new global::__TypedXamlNativeDescriptors_73AF1CC0EC27642EF8464EA6.__WXSG_ObservedProperty<global::MyApp.ViewModels.OrdersViewModel, bool>(
        "IsBusy", __source => __source.@IsBusy));
__wxsgBinding.Converter = new global::System.Windows.Controls.BooleanToVisibilityConverter();
__wxsgBinding.FallbackValue = "Collapsed";
~~~

Native can collect the descriptors, validation and async helpers used by
the consuming assembly in `typed-xaml.binding-support.g.cs`. Both C#
passes receive the support source. A binding still owns its descriptor or
observer, authored location and runtime state.

### Binding lifetime and threads

For the WPF-backed example above, WPF follows changes to `DataContext`
and intermediate objects. It detaches observers when a source is replaced
or a binding is cleared. Notify for each mutable property, including
computed properties when their inputs change. Expression observers can
also use supported dependency properties and public `<Property>Changed`
events.

The descriptor holds the getter and setter delegates, which receive the model
as an argument. WPF uses weak-event observation for `INotifyPropertyChanged`.
With a conventional CLR change event, the generated `AddValueChanged`
forwards WPF's handler to the model's add accessor. The event can hold that
handler strongly until WPF calls `RemoveValueChanged`, which forwards to the
remove accessor. These WPF-backed bindings need no `Loaded` or `Unloaded`
handler.

For `Bind`, an unavailable path can use WPF's `FallbackValue`. A valid path
whose final value is `null` can use `TargetNullValue`. The generated expression
converter returns `DependencyProperty.UnsetValue` for unavailable sources,
null dereferences, and unguarded reads of empty nullable values, so WPF can use
`FallbackValue`. A valid `null` expression result stays distinct from an
unavailable source. For unformatted string targets, the converter turns a
null result into empty text by default. An explicit `TargetNullValue`
preserves null so WPF can apply the replacement after formatting. Use `?.` or
`??` to handle null inside the expression.

WPF handles target updates on the UI dispatcher. The package smoke checks
worker-thread property notifications for a compiled binding and expression on
detached controls, including queued notifications after source replacement
or binding removal. For observable collection counts, the generated helper
uses WPF's `CollectionChangedEventManager`, holds a weak reference to the
collection, and increments its change counter atomically. Keep WPF objects
on their owning dispatcher and synchronize collection mutations in the app.

The .NET 8 [binding lifetime probes](../tests/NativeBindingLifetimeSmoke)
compare stock and compiled views. They check collection of a closed
window, a removed view and recycled rows while models remain alive.
They also check old subscription counts after replacing `DataContext`,
independent `Item[]` and `CollectionChanged` notifications, late async
completion and dispatcher shutdown during validation. See
[binding and expression examples](SimpleXaml.md) for supported syntax.

## Commit boundary

1. Compute the request fingerprint and validate the previous record.
   A cache hit writes no new publication.
2. Prepare the candidate privately and check selected membership,
   metadata and reusable page hashes.
3. Install immutable generated objects and the context pair. Generated
   files use the operating system's write cache. The publisher flushes the
   context and pending record to disk.
4. After writing the pending record, recheck the expected length, write
   ticks and digest of every dependency. Build MSBuild return items from
   the verified result.
5. Check cancellation under the commit lock and move the pending record
   to a new ordinal file name. Committing never replaces the prior record.
6. Return the committed items. The SDK can retire obsolete tracked files
   after consuming the new result.

Cancellation observed before the move leaves the previous record
authoritative. A process can terminate after the move but before reporting
success. On retry, validate the record even if the earlier build failed.
The SDK may never have recorded its files in `FileWrites`.

The task stores preparation warnings with their authored locations and
applies the current MSBuild warning policy on reuse. A warning promoted
to an error stops the task before it returns prepared items.

## CLI request and no-op contract

The Native compiler accepts a `NativeCompilation` XML manifest followed
by optional `--timings`. Supply a nonempty `ProjectName` for the default
export. The host checks the resolved project, assembly and intermediate
directory against the manifest. Keep any manual replay isolated from
live project builds.

The CLI normalizes declared paths and the context placeholder and hashes
the request, declared inputs, known tool and analyzer payloads and explicit
configuration. Every valid standalone request prepares a candidate.
It compares the complete result, including generated bytes, signature,
ownership and context. Identical results keep the existing paths and
timestamps. A generator can change the output even when the signature
matches. Undeclared file reads and arbitrary environment state are outside
this fingerprint.

The CLI checks candidate paths for redirects before writing files under
`prepared/` or `bindings/`. Its cancellation handler and final commit check
share a lock. A candidate requested by MSBuild uses the parent's lease.

Native can read selected authored XAML and project configuration while an editor
holds a compatible write handle. Build inputs still need to contain complete,
valid text when read. Generated C# mapping rechecks the original and prepared
bytes before installing line edits. WPF still owns disk access to unselected
pages during its markup pass.

## Ownership and cleanup

Packaged Build, Clean and Rebuild hold an exclusive handle on
`typed-xaml.build.lock` under the evaluated intermediate directory
through the end of the MSBuild invocation. Standalone CLI publications
use a shared lease on the same file. The compiler serializes mutations
separately. A conflicting build fails with `TX0315` before changing
selection or WPF caches. Restore, design-time builds and projects
without the package import are outside this lease.

An empty `typed-xaml.build.lock` can remain between runs. Windows releases
the handle on process exit. An interrupted operation can also leave
`wxsg/native.mutation.lock`. A later build can reclaim that file and
remove it when the exclusive handle closes.

Disabling the package and running CoreClean can recover ownership from a
complete descriptor even when the SDK missed a commit. A checksummed
descriptor can still prove ownership for cleanup after dependencies are
retired. If the only record is damaged, a valid context at its expected
depth can provide independent proof. Cleanup validates the project
identity and fixed private roots, preserves an ownership witness until
the end and leaves unknown siblings alone. Without proof it cannot
safely remove first-build leftovers.

Changing the assembly name or renaming the project file invalidates cached
outputs. After a project file rename, run `dotnet restore` before `dotnet clean`
so MSBuild imports the package cleanup targets under the new file name.
A project copy with its own project-relative intermediate directory
can recover ownership and publish fresh paths when the latest intact descriptor
uses the same project file name and both intermediate paths avoid reparse
points. Retiring copied outputs still requires an intact record. A
live intermediate directory must belong to just one project and target
framework.

The intermediate directory itself may be a junction. The compiler rejects
existing reparse points in the private subtree before reading, writing or
committing. These checks cannot protect against concurrent hostile changes.

Keep `TargetPath`, physical `Link`, `LogicalName`, `SourceItemGroup` and
copied metadata independent of the storage path. WPF resource identities
must survive a change to the content directory.

## Diagnostic provenance

The optional `SourceMap` attribute of a v2 `Page` stores Base64-encoded
UTF-8 XML. It records the version, original path, hashes of the original
and prepared text, and exact UTF-16 spans. Surviving XML objects and known
attribute replacements supply the original positions. The compiler leaves
generated nodes without a proven origin unmapped. The publication checksum
covers the map.

For compact Grid definitions, the compiler can insert the generated property
elements inline. It keeps this layout only when the result parses to the same
XML tree and every surviving authored element retains its line and column.
Generated definitions reuse the Grid's namespace prefix. If a rewrite moves
an authored element, for example a child on the same line as the Grid start
tag, WPF debug locations can refer to the prepared layout.
Compiler diagnostics still use the verified source map.

The markup adapter derives the private store from the reported prepared-file role,
selects only a complete record and exact Page, then validates both current texts
before mapping. Missing, stale or unproven coordinates preserve the original event.
The actual stock task and all non-location event data remain in use.

For generated C# event handlers, Native groups pages by the generated
filename WPF uses. Each mapping depends on the original generated C#,
the compiler and settings, and every matching page in that group. Editing
one view can then leave unrelated views' line directives and timestamps
intact. The helper receives only groups that need mapping. The build task
still verifies all captured inputs before applying the edits.

## Verification and limits

Use the [package verification setup](NativeDevelopment.md#run-regression-tests)
on Windows in PowerShell 7. `$run` is an existing scratch directory and
`$verified` is the successful package test directory. Give each script a
new child directory outside `$verified`. These tests deliberately interrupt
their own isolated workers or build hosts. Run them away from time-sensitive
benchmarks.

~~~powershell
./eng/Test-NativeAtomicPublication.ps1 -VerificationRoot $verified -OutputRoot (Join-Path $run 'atomic')
./eng/Test-NativePublicationFaults.ps1 -PackageVerificationRoot $verified -ScratchRoot $run -OutputRoot (Join-Path $run 'faults')
./eng/Test-NativeBuildLoop.ps1 -VerificationRoot $verified -OutputRoot (Join-Path $run 'build-loop')
./eng/Test-NativeMultiTarget.ps1 -VerificationRoot $verified -OutputRoot (Join-Path $run 'targets')
~~~

| Check | Evidence |
| --- | --- |
| Atomic publication | A blocked commit, retry and unchanged dependency paths, hashes and timestamps. |
| Publication faults | A worker built from the publication source stops after partial installation, before commit and after commit. The C# store and independent PowerShell reader check recovery. |
| [Build loop](../eng/Test-NativeBuildLoop.ps1) | Copying and renaming a retained WPF project, restoring and cleaning it, then loading the rebuilt view without disturbing the donor or an unowned file. |
| Multiple targets | Overlapping .NET 8 and 10 inner builds, isolated cleanup, correct BAML membership and competing Build, Clean, Rebuild and disable operations. |

For the installed compiler, choose a host interruption mode or exercise
standalone publication. Each test checks the previous publication and
retry behavior.

~~~powershell
foreach ($mode in 'Terminate','Boundary','Cancel','Timeout') {
    ./eng/Test-NativeHostInterruption.ps1 -VerificationRoot $verified -Mode $mode -OutputRoot (Join-Path $run "host-$mode")
}
./eng/Test-NativeCliConcurrency.ps1 -VerificationRoot $verified -OutputRoot (Join-Path $run 'cli-concurrency')
./eng/Test-NativeCliCancellation.ps1 -VerificationRoot $verified -OutputRoot (Join-Path $run 'cli-cancellation')
~~~

- `Terminate` stops the compiler child or the isolated build tree while
  a test generator is paused. An abandoned private stage must not replace
  the previous publication.
- `Boundary` stops MSBuild just before or after preparation. It checks
  recovery of a committed record the SDK has yet to consume, including
  Clean and an edited resource loaded from BAML.
- `Cancel` requests scheduler cancellation during generation. It requires
  the generator to acknowledge the Roslyn token. The cooperative worker
  exits with a managed receipt. The fallback worker remains paused until
  the build task closes its Windows job after the two-second grace period.
  The host evidence supports cancellation without directly tracing
  entry to the task's `Cancel` method.
- `Timeout` checks `TX0306`, worker exit, stage cleanup, retained inputs
  and successful retry.
- The standalone tests exercise a blocked Clean while publishers overlap, and Ctrl+Break during generation with a managed exit.

The source-linked worker checks the exact record move. Installed tests
stop the build on either side of the preparation target. Neither proves
power-loss durability or recovery from arbitrary storage damage. See
[build measurements](NativeDevelopment.md#benchmark-wpf-builds) for
separate performance checks.
