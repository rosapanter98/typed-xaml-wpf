# Native publication protocol

Native MSBuild publishes immutable generated files with a single checksummed
record of ownership and reusable outputs. The compiler CLI uses the same
publisher. Its `manifest [--timings]` invocation exports v2 records.
Provide an explicit `ProjectName` for publication. The compiler checks
project ownership before writing files.

## Storage and authority

~~~text
<Intermediate>/wxsg/
  native/publication_<16 hexadecimal ordinal>.xml
  native-content/objects/<content identity>/<original generated relative path>
  native-content/contexts/<context identity>/wxsg/native.inputs.xml
  native-content/contexts/<context identity>/wxsg/native.context.g.cs
  native-staging/<request GUID>/...
~~~

The task owns publication because it knows the input signature, current Page
metadata, zero-selection case and cancellation state. The compiler host prepares
only a private candidate under native-staging.

Generated XAML and C# files close before the publisher checks the recorded
hashes. In 1.3 these rebuildable files use the operating system's write cache.
The publisher still flushes the context and publication record to disk.
Recovery checks each dependency and can reuse an older valid record or
rebuild if a file is missing or damaged.

For a nonempty MSBuild preparation request, its signature supplies the expected
SHA-256 of each local XAML, C# source, additional file and analyzer config.
The compiler verifies the exact bytes it reads for preparation against those
digests. If an input is missing or changes before the compiler reads it, TX0306
identifies the affected file and the preceding publication stays available.
Retry uses the new snapshot. A save after the compiler reads its input follows
normal incremental invalidation on the next build. These checks cover the
compiler request's text inputs. WPF and Csc still read their own inputs.

Each complete record contains NativeOutputs schema2, the input signature, four
project ownership fields, original Page metadata, generated Source identities,
the immutable context pair, and every dependency's path, SHA256, length and UTC
write ticks. Its UTF-8 XML has no BOM and ends with:

~~~text
LF<!-- WXSG-COMMIT:<SHA256 of the preceding XML bytes> -->LF
~~~

Readers select the newest complete record whose checksum, metadata, context and
referenced dependencies validate. Incomplete/corrupt records cannot supersede a
valid earlier record. FileWrites is reconstructed from current dependencies and
the record itself on every reuse. The record has no self-referential file hash.

Prepared and binding objects retain their logical storage IDs and basenames.
The first hex digit of the SHA-256 digest selects one of sixteen shared directories.
A file is reused only when its full digest matches. If the same logical name is
already occupied by different bytes, the publisher tries the original 24-digit
directory layout, then a unique recovery directory. Older publication records
remain readable and keep their files intact.
The carrier's empty contents are constant; its containing context identity binds
it to its adjacent inputs manifest. Unchanged request metadata reuses that pair.

When the selection is empty and there is no resource-key audit to run, the
MSBuild task keys the empty publication to its parent context manifest.
WPF uses that context to restore settings and additional files for its
temporary C# compile. Ordinary source-content edits keep the same validated
publication and WPF compiles the edited inputs. Changing the forwarded
settings or deselecting the last typed page updates the publication.

### Reuse after editing a view

Saving identical XAML, C# or analyzer configuration text can reuse the
last verified preparation. The build task compares paths, item metadata
and SHA-256 hashes. A timestamp change alone does not invalidate these
inputs. A same-length edit with the original timestamp still counts as a
change. Tools and assembly references keep their file stamp checks.

For a project with several selected pages, a local edit to a standard WPF
`Window`, `Page` or `UserControl` can reuse the prepared markup, binding
factory, source map and event checks for untouched pages. The compiler still
reads the current XAML and runs the project's generators. Changes to generated
members, XAML base classes, application resources, dictionaries or other
shared inputs trigger fresh preparation. Starting in 3.10, an edit also
rechecks pages with `TX0210`, `TX0246` or `TX0247` in the previous build.
Clean pages can still be reused. Other warnings require a full pass. This
keeps warnings in page order and applies the current warning policy before
replacing the previous publication.

The build task takes the reusable files from the last verified record. It
checks their hashes again before committing the new publication. A diagnostic
build log reports how many pages were reused.

After a C# edit, Native still runs the generators and checks all selected
pages. If a regenerated file has the same relative path and SHA-256 digest
as a verified output, the compiler can skip writing a temporary copy.
MSBuild resolves that path from the previous record and checks the stored
bytes again before committing. Standalone CLI exports still include every
generated file.

For large projects the build task checks up to four files at once. It combines
input hashes in the same order on every build. It also checks the contents of
each generated file before reuse, even when the length and timestamp match.
The compiler shares a verified XAML snapshot between peer generators and
Native when the path and content hash match. Each role keeps its own item
metadata. This cache lasts for one invocation. The compiler parses captured
XAML text in parallel and processes the results in project order. WPF still decides which pages need its own markup passes.

### Inspect the output of a normal build

To list the files that Native prepared, run the following in the WPF project.

~~~powershell
dotnet build -p:TypedXamlEmitGeneratedFiles=true
~~~

The build output lists each selected XAML page beside its prepared file, followed
by the generated C# paths. These paths also work when the build reuses its
previous output. In a multi-target project, the framework appears on each line.

For an earlier package, open the publication under the consuming project's `IntermediateOutputPath`.
For example, a Debug `net8.0-windows` build normally uses
`obj/Debug/net8.0-windows/wxsg/`. In the newest complete publication, find
the `Page` whose `OriginalPath` names your XAML file. Its `Path` points to
the prepared `native-content/objects/<identity>/prepared/view_<id>.xaml`.
The `Source` paths point to the generated C# under
`native-content/objects/<identity>/bindings/`. A view such as
`MyApp.Views.OrdersView` produces `MyApp_Views_OrdersView.native-bindings.g.cs`
when it owns compiled bindings. A selected page can have prepared XAML without
a `Source` entry. Classless resource dictionaries with bindings use a generated
owner name.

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

Each rewritten marker names a generated markup type and passes an `Id`. Find
the matching `case` in the generated initializer to see its binding options and
typed accessors or expression converter. WPF compiles the prepared XAML into BAML
and generates its usual component initialization and event hookups. The temporary
compilation uses the `native.context.g.cs` path to locate the adjacent
`native.inputs.xml`. The carrier itself contains an auto-generated comment.

Set `TypedXamlEmitGeneratedFiles=true` to list the prepared XAML and generated
C# paths during the build. This also enables Roslyn's `EmitCompilerGeneratedFiles`
and defaults `CompilerGeneratedFilesOutputPath` to
`$(IntermediateOutputPath)generated` when no path is configured. Native
writes its prepared XAML and binding C# regardless of that setting.
Design-time declarations support IntelliSense outside the normal publication.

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

A Native build on SDK 8.0.100 produced these elements from that view. The
generated names depend on the project and view. `__wxsg` maps to the view's
CLR namespace, and `Id` selects the initializer in
`MyApp_Views_OrdersView.native-bindings.g.cs`.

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

Native emits the property descriptor, validation, and async helpers the
consuming assembly uses into one `typed-xaml.binding-support.g.cs` file.
Both WPF C# passes use the same support source. Each binding owns its
descriptor or observer, including its authored location and runtime state.

### Binding lifetime and threads

WPF follows `DataContext` and intermediate changes, detaches old observers
as the path changes, and removes them when the binding is cleared. Raise
notifications for each mutable property the binding reads, including a
computed property when its inputs change. Expression observers can also use
supported WPF dependency properties and public `<Property>Changed` events.

The descriptor holds the getter and setter delegates, which receive the model
as an argument. WPF uses weak-event observation for `INotifyPropertyChanged`.
With a conventional CLR change event, the generated `AddValueChanged`
forwards WPF's handler to the model's add accessor. The event can hold that
handler strongly until WPF calls `RemoveValueChanged`, which forwards to the
remove accessor. The generated bindings add no `Loaded` or `Unloaded` handler.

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

The candidate package tests run [binding lifetime probes](../tests/NativeBindingLifetimeSmoke)
against stock WPF and Native on .NET 8. They force collection after closing a
hidden Window and after removing a UserControl while their models remain
alive. After swapping `DataContext`, the old property and collection-view
handler counts return to baseline and the replacement still updates the view.
The indexer and count probes raise `Item[]` and `CollectionChanged` independently.
They check that the replacement updates and that the old model and collection
can be collected while the view stays alive.
Virtualized ListView and DataGrid probes verify that WPF reuses the retired
item's row container. The DataGrid exercises both a text column and a cell
template. The retired row loses its property-change subscriptions and is
collected while the control and source collection stay alive.

The async probe checks background completion for two tasks bound to the same
element. Completion refreshes async bindings on that element. The probe also
keeps a different task pending and verifies that an abandoned view,
its bound element, the binding converter, and a marker from the observation
context can all be collected while the model still owns that task.

The validation probe measures error reads when controls share a binding and
when one control hosts distinct validation bindings. It also checks explicit
`UpdateTarget()`, reentrant error notifications, and a dispatcher shutdown
while another dispatcher still has an active binding.

Expressions use readable property chains, supported operators, and composite
formatting with `string.Format`. Other calls, assignments, and indexing report
TX0201. Explicit binding sources, styles, templates, and DataGrid columns have
their own supported forms. [Binding and expression examples](SimpleXaml.md)

## Commit boundary

1. Compute the canonical request fingerprint. A true reuse hit writes nothing.
2. Prepare all candidate outputs privately; validate selected membership and metadata.
3. Install complete immutable objects and the inputs/carrier pair.
4. Build all return items and the checksummed record in private staging.
5. Observe cancellation under the task's commit lock.
6. Move the complete record to a new ordinal filename. Never replace or remove the
   prior record as part of committing.
7. Return the committed items. No mutable publication/context/reuse writes follow.

Zero selected pages use the same publisher and context pair without invoking the
compiler host. Legacy files remain intact until a new-format publication succeeds
and the SDK retires their previous FileWrites.

The publication stores preparation warnings with their authored locations.
Reuse reports those warnings under the current MSBuild command-line warning
policy. Promotion to an error stops the task before it returns prepared items.

Cancellation observed before commit leaves the old publication authoritative.
Termination after commit may leave the complete new publication even when the
build never returned success. A missing acknowledgement cannot imply no commit.

## CLI request and no-op contract

The CLI canonicalizes declared paths and the context placeholder and hashes request
bytes, all declared inputs, known tool/analyzer payloads and explicit configuration.
Standalone publication holds a shared intermediate-directory lease throughout
preparation and commit. The packaged MSBuild targets hold an exclusive lease on
the same file. Either host rejects a conflicting lease with TX0315 before
changing publication state. Explicit CLI candidate exports use their caller's
lease when invoked by the packaged targets.

Each valid request prepares. It compares the complete descriptor against
the validated current descriptor, including generated bytes, input signature,
ownership and context. An identical request/output keeps the prior record and every
dependency path/timestamp; a changed generator result is not discarded solely
because the input signature matches.

The CLI cancellation handler and final commit check share a lock. Candidate targets
are checked for private redirects before any candidate write, including prepared/
and bindings/ descendants. Input manifest parsing used by design-time helpers still
accepts omitted ownership fields; only default export requires explicit ownership.

This fingerprint is distinct from the task's tested incrementality contract and
does not claim to capture arbitrary generator environment or undeclared file reads.

Native can read selected authored XAML and project configuration while an editor
holds a compatible write handle. Build inputs still need to contain complete,
valid text when read. Generated C# mapping rechecks the original and prepared
bytes before installing line edits. WPF still owns disk access to unselected
pages during its markup pass.

## Ownership and cleanup

Successful SDK consumption retires obsolete tracked dependencies. Unreachable
objects/staging left by an interrupted operation are not a published generation.
Readers do not treat directory inventories as committed ownership.

Disable and CoreClean also recover ownership from complete descriptors, even if
the SDK never recorded the committed files. A checksum-complete descriptor remains
usable as cleanup ownership proof after its dependencies have been retired. When
the sole record is damaged, fixed-depth immutable context inputs can prove ownership
without deriving deletion paths from that damaged record.

Retirement validates the actual project identity and fixed private deletion roots
before deleting anything. It keeps an ownership witness until other private data
and the four known sibling housekeeping files are retired. Unknown siblings are
untouched. Malformed/no-proof first-publication leftovers are not blindly swept.

Changing the assembly name or renaming the project file invalidates cached
outputs. After a project file rename, run `dotnet restore` before `dotnet clean`
so MSBuild imports the package cleanup targets under the new file name.
A project copy with its own project-relative intermediate directory
can recover ownership and publish fresh paths when the latest intact descriptor
uses the same project file name and both intermediate paths avoid reparse
points. Copied outputs still need that intact record for retirement. Projects
sharing a live intermediate directory are rejected. If an interrupted build
leaves an empty `wxsg/native.mutation.lock`, a later build can
reclaim it. Closing the exclusive handle removes the file, including after
recovery, so earlier package versions can acquire the same lock.

The caller's intermediate pivot may be a junction. Existing reparse points in the
compiler's private subtree are rejected before reads, creation, installation or
commit. These checks do not provide a sandbox against concurrently hostile changes.

Preserve TargetPath, physical Link, LogicalName, SourceItemGroup and copied metadata.
Content-store paths must not become WPF resource identities.

## Diagnostic provenance

Local94 adds an optional SourceMap attribute to each Page in the existing v2 record.
It is Base64 UTF8 XML with a version, original path, full original/prepared text
hashes and exact UTF16 lexical spans. Original positions come from surviving XML
objects, including explicit provenance when a known attribute is replaced.
Generated nodes have no guessed origin. The record checksum covers the map.
There is no mutable sidecar or extra dependency.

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

The maintained atomic-publication runner verifies a real blocked record commit,
retry/reuse, and unchanged dependency paths/hashes/timestamps under changed source
metadata. The source-linked worker tests process termination after partial object
installation, before commit and after commit; the reader is independently implemented
in PowerShell and also checked through the actual C# store.

Package-backed retirement component tests are separate from the WPF target hooks.
Selection tests exercise those hooks. Source-linked worker termination is not a
claim that a complete MSBuild/WPF process was killed at each same boundary.

The installed [build-loop runner](../eng/Test-NativeBuildLoop.ps1) copies a WPF
project with its SDK intermediates, then also renames the copy's project file.
Each case restores the current project, runs Clean against the retained Native
publication, and rebuilds and launches the detached view. The runner verifies
that Clean retires the private outputs and preserves the donor and an unowned file.

The installed host-interruption runner pauses a test-only peer generator in the
actual Native compiler, verifies its live identity and ancestry, then kills either
that compiler child or its owning isolated build tree. Both cases preserve the
complete prior publication; retry and unchanged reuse pass the detached BAML/runtime
smoke. Child failure exercises task cleanup, while whole-tree termination leaves a
private request stage and recovery tolerates it.

The same installed runner's `Boundary` mode pauses the owning MSBuild process
at targets immediately before and after Native preparation. The first kill
retains the previous publication. The second leaves a complete new record
and the previously built WPF assembly. The retry consumes that record without
republishing, updates SDK FileWrites, retires the old generation, and loads
the edited resource from BAML in a detached view. An unchanged build retains
the recovered publication. A separate interrupted build leaves a new record
and generated files absent from the SDK file list. The runner uses `dotnet clean`
to retire both generations, checks that an unowned sibling survives, and
rebuilds and runs the detached view. The source-linked worker covers the record rename
itself. Both Windows verification workflows run the installed boundary check.

The same installed runner's Cancel mode qualifies actual scheduler cancellation
during peer generation: a test logger sharing the host engine assembly requests
cancellation only after process/input approval. Engine and matching task lifecycle
events, bounded native/build exit, no runner kill/release, retained publication and
stage cleanup are required. Retry/reuse pass the detached smoke. Exact Cancel
callback entry is inferred from the SDK/task implementation and runtime evidence.
In both cases the peer generator records that its Roslyn token was signaled.
The cooperative case requires a matching managed process-exit receipt and exit
code 1 from the retained compiler process handle. In the fallback case the peer
stays paused after acknowledging cancellation. The runner requires process exit
with no managed-exit receipt or release signal. The build task gives the compiler
up to two seconds to exit, then closes the Windows job to stop any remaining
processes. The runner records the fallback child's exit code for diagnosis.

Timeout mode leaves the installed compiler paused in the test peer generator
until the build task's configured deadline. It requires TX0306 from the owning
task, worker exit, private stage cleanup, and unchanged publication and inputs.
Retry publishes the edited view, and a no-op rebuild reuses that publication.
Both Windows verification workflows run this check.

The standalone CLI cancellation runner sends Ctrl+Break during peer generation
and checks the peer cancellation and managed-exit receipts. It also verifies that
the prior publication and inputs remain intact, private staging is removed, and
a retry can publish and subsequently reuse the changed result. Both Windows
verification workflows run this check alongside standalone concurrency.
Each report must match the verified package version and hash and confirm
that its protected inputs remained unchanged.

The retained legacy91 failure receipt is not a passing release gate. Its native/**
snapshot omits sibling inputs/context and cannot serve unchanged as acceptance for
the new format.

The packaged multitarget gate overlaps .NET 8 and .NET 10 WPF inner builds with
separate SDK intermediate directories. It checks exact BAML membership at runtime,
unchanged publication reuse, and sibling output integrity when a target is
cleaned and rebuilt. With a Native Build paused after preparation, the gate
checks rejection of competing Build, Clean, Rebuild and disable operations
in the same directory. With Clean paused after obtaining its lease, it
checks that competing builds preserve the selection manifests, WPF cache, and
publication until Clean resumes, including rejection of a standalone CLI that
targets the same directory. The installed CLI concurrency gate also pauses two
standalone preparations, verifies that Clean leaves their staging and the prior
publication intact, then lets both CLI processes finish. The packaged ReactiveUI
gate exercises generated properties and commands through WPF's temporary-project
build and the final application.

Package-backed WPF Build, Clean, and Rebuild reserve the evaluated
`IntermediateOutputPath` through the end of the MSBuild invocation. The
exclusive handle remains open while stock WPF and Csc consume the publication.
Competing operations and projects pointing at another project's Native
publication fail with TX0315 before modifying the selection or WPF build cache.
The empty `typed-xaml.build.lock` file stays in place between runs. The
operating system releases the handle if the build host exits.

Keep separate intermediate directories per project and target framework.
NuGet restore, design-time builds, and projects that do not import the
package remain outside the build lease. Host termination at the commit
boundary, power-loss durability, and damaged storage require separate
qualification. See [Native development](NativeDevelopment.md#benchmark-wpf-builds)
for the measured build scenarios.
