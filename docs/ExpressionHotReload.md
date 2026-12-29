# Compiled expression Hot Reload

Use the 3.9 CLI to update saved expressions in an already running WPF view.
For example, start with a typed view that has `Quantity` and `Price` properties
and a string `Caption` on its data context.

~~~xml
<TextBlock Text="{= Quantity * Price}" />
<TextBlock Text='{tx:Expression Caption + "!"}' />
~~~

On Windows, use the .NET 10 SDK, a single-target `net10.0-windows` C# WPF
executable and matching 3.9 packages. **Use a trusted app.** The command
builds and runs it, including any custom MSBuild tasks. Choose a project
with standard build paths. The driver checks output and intermediate paths
against the session directory, including in project references.

~~~powershell
dotnet tool install --global TypedXaml.Wpf.Tool --version 3.9.0
dotnet typed-xaml watch .\Loans.csproj
~~~

Use `dotnet tool update` if the CLI is already installed. The default session
uses a new temporary folder. Add `--session E:\TestSpace\Loans\watch1` to
keep the sources and build outputs for inspection. This must be a fresh
absolute path outside the project. The session contains copies of app code.

Wait for `Watching expressions.` and the Debug app to start. Save the
following changes in the same view.

~~~xml
<TextBlock Text="{= Quantity * Price * 1.25m}" />
<TextBlock Text='{tx:Expression Caption + "?"}' />
~~~

The CLI groups rapid saves, skips identical content and compiles the candidate
in a separate directory. `Expression update submitted.` means the generated
methods reached `dotnet watch`. Wait for `Expression update applied.` to
confirm that the running app received that revision. With quantity 2 and price
4 the displayed amount changes from 8 to 10 without a model notification.
The next change to quantity still goes through the original binding.
Stop the watcher with Ctrl+C.

## Which edits work?

- Use one-way `TextBlock.Text` expressions in a class-backed view that compile
  to a WPF `MultiBinding`. Use `{= …}` or `{tx:Expression …}` with no options.
- Keep the same top-level model property reads in the same order. Change
  numeric or string literals, parentheses or the operators `+`, `-`, `*`, `/`, `%`.
- Rebuild for changed paths, new inputs, templates, styles, method calls, other
  targets, direct bindings and structural edits. The driver checks prepared
  XAML and generated source outside the methods. Even source location changes
  can require a rebuild. When the candidate fails to compile or this check
  fails, the watched file stays unchanged. Correct the edit and save again
  or stop the watcher and start a fresh session.
- Keep C# and project edits out of the session. The CLI compiles the running
  app from session copies of C# sources and blocks expression updates when
  other inputs change. Restore those files or restart with a fresh build.
  Edits during startup can require a fresh session.

The driver adds a Debug-only observer that reacts to .NET metadata updates.
WPF reevaluates the existing bindings and manages their subscriptions. Ordinary
builds keep their original generated code and runtime dependencies. The
[Visual Studio Hot Reload options](NativeDevelopment.md#editor-and-hot-reload-coverage)
are separate. This experiment makes no claim about unsaved IDE edits.

## Using the repository driver

The previous two-terminal workflow remains available with PowerShell 7.2+
from the matching repository checkout. Start the driver in a fresh session.

~~~powershell
pwsh ./eng/Watch-TypedXamlExpression.ps1 -Project C:\src\Loans\Loans.csproj -Session E:\TestSpace\Loans\watch1
~~~

After each save, submit the edit from a second terminal and check the first
terminal for the SDK's result. The manual driver leaves unrelated code edits
to `dotnet watch`, which can restart the app.

~~~powershell
pwsh ./eng/Watch-TypedXamlExpression.ps1 -Project C:\src\Loans\Loans.csproj -Session E:\TestSpace\Loans\watch1 -Apply
~~~

## Reproduce the check

The [installed tool probe](../eng/Test-WpfWatch.ps1) installs local packages,
launches a detached WPF view and checks the runtime acknowledgements, rapid
saves, invalid edits and cancellation during a candidate build.

Use a local package receipt from `eng/Test-Native.ps1`. The
[detached probe](../eng/Test-NativeExpressionHotReload.ps1) edits a copy of
`ProbeView.xaml`. It checks both expressions, a regular binding, a zero-width
character in a literal, the next model notification and a successful revert.
It verifies that the driver rejects unsupported edits, including changes to
an ordinary resource dictionary's content or path, and blocks build outputs
and generated sources outside the session.
It checks the original process, view, binding instances and on-disk app DLL
throughout. It runs with Windows Forms implicit usings and also compiles the
generated evaluators and refresh helper with C# 9.

~~~powershell
pwsh ./eng/Test-NativeExpressionHotReload.ps1 -VerificationRoot E:\TestSpace\Loans\package -OutputRoot E:\TestSpace\Loans\probe1
~~~
