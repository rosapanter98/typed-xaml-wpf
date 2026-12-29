# Compiled expression Hot Reload

This 3.8 experiment updates saved expressions in an already running WPF view.
For example, start with a typed view that has `Quantity` and `Price` properties
and a string `Caption` on its data context.

~~~xml
<TextBlock Text="{= Quantity * Price}" />
<TextBlock Text='{tx:Expression Caption + "!"}' />
~~~

Use a single-target `net10.0-windows` C# WPF executable with TypedXaml.Wpf
3.8, Windows, PowerShell 7.2+ and the .NET 10 SDK. Run these commands from the
matching Typed XAML repository checkout. The watch driver lives in `eng`.
Choose a **fresh absolute session folder outside the app**.
Use a trusted SDK project with standard build paths. The driver rejects output
and intermediate paths that escape the session, including in project references.
Custom build tasks still run with the same permissions as a regular build.

~~~powershell
pwsh ./eng/Watch-TypedXamlExpression.ps1 -Project C:\src\Loans\Loans.csproj -Session E:\TestSpace\Loans\watch1
~~~

Wait for the Debug app to start. Save the following changes in the same view.

~~~xml
<TextBlock Text="{= Quantity * Price * 1.25m}" />
<TextBlock Text='{tx:Expression Caption + "?"}' />
~~~

In a second terminal, run the same command with `-Apply` after each save.

~~~powershell
pwsh ./eng/Watch-TypedXamlExpression.ps1 -Project C:\src\Loans\Loans.csproj -Session E:\TestSpace\Loans\watch1 -Apply
~~~

`-Apply` builds the candidate in a separate directory and submits the generated
C# method bodies to `dotnet watch`. Check the **first terminal** for confirmation
that the runtime applied the update. With quantity 2 and price 4, the displayed
amount changes from 8 to 10 without a model notification. The next change to
quantity still goes through the original binding. Stop the watcher with Ctrl+C.

## Which edits work?

- Use one-way `TextBlock.Text` expressions in a class-backed view that compile
  to a WPF `MultiBinding`. Use `{= …}` or `{tx:Expression …}` with no options.
- Keep the same top-level model property reads in the same order. Change
  numeric or string literals, parentheses or the operators `+`, `-`, `*`, `/`, `%`.
- Rebuild for changed paths, new inputs, templates, styles, method calls, other
  targets, direct bindings and structural edits. The driver checks prepared
  XAML and generated source outside the methods. Even source location changes
  can require a rebuild. When the candidate fails to compile or this check
  fails, the watched file stays unchanged. Correct the edit and retry `-Apply`,
  or stop the watcher and start a fresh session.
- Keep unrelated C# and project edits out of the session. `dotnet watch`
  handles those independently and may restart the app.

The driver adds a Debug-only observer that reacts to .NET metadata updates.
WPF reevaluates the existing bindings and manages their subscriptions. Ordinary
builds keep their original generated code and runtime dependencies. The
[Visual Studio Hot Reload options](NativeDevelopment.md#editor-and-hot-reload-coverage)
are separate. This experiment makes no claim about unsaved IDE edits.

## Reproduce the check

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
