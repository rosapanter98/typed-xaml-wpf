# WPF support

The Native backend keeps standard WPF compilation and loading. Development
focuses on typed bindings, diagnostics at the original XAML location, and
matching stock WPF behavior in the supported binding and template scopes.

Coverage is exercised by the Native regression suite and the package smoke
consumer. Prefer ordinary WPF bindings for dynamic targets or sources without
a stable type contract. Rebuild after changes to compiled binding paths.
Visual Studio can use preview bindings before that rebuild.

See [Native development](NativeDevelopment.md) for the verification commands
and [Simple XAML](SimpleXaml.md) for the opt-in settings.
