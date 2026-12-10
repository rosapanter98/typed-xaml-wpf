using System.Collections.Immutable;
using System.Text;
using Microsoft.CodeAnalysis;
using Microsoft.CodeAnalysis.Diagnostics;
using CSharpSymbolDisplay = Microsoft.CodeAnalysis.CSharp.SymbolDisplay;
using XamlToCSharpGenerator.Compiler;
using XamlToCSharpGenerator.WPF.Framework;

namespace XamlToCSharpGenerator.Generator.WPF;

/// <summary>
/// Roslyn incremental source generator for WPF XAML (WXSG).
///
/// Plugs <see cref="WpfFrameworkProfile"/> into the shared
/// <see cref="XamlSourceGeneratorCompilerHost"/> pipeline from the XSG engine.
/// This mirrors what <c>AvaloniaXamlSourceGenerator</c> does via
/// <c>FrameworkXamlSourceGenerator</c>, but calls the public compiler host API
/// directly so the generator can live outside the XSG submodule.
///
/// Phase 1 output for each <c>&lt;Page /&gt;</c> / <c>&lt;ApplicationDefinition /&gt;</c> file:
/// <list type="bullet">
///   <item>Typed field declarations for all <c>x:Name</c> elements</item>
///   <item><c>InitializeComponent()</c> backed by <c>Application.LoadComponent</c></item>
/// </list>
///
/// Additionally, when classless XAML files (ResourceDictionaries, theme dictionaries such as
/// generic.xaml) are passed as AdditionalFiles with SourceItemGroup=ClasslessPage, this generator
/// emits a <c>__WxsgThemeLoader</c> class with a <c>[ModuleInitializer]</c> that merges those
/// dictionaries into <c>Application.Resources</c> at assembly load time. This replaces WPF's
/// BAML-based theme/template lookup for assemblies using WXSG.
/// </summary>
[Generator(LanguageNames.CSharp)]
public sealed class WpfXamlSourceGenerator : IIncrementalGenerator
{
    private const string ClasslessPageGroup = "ClasslessPage";
    private const string SourceItemGroupMetadataKey = "build_metadata.AdditionalFiles.SourceItemGroup";
    private const string TargetPathMetadataKey = "build_metadata.AdditionalFiles.TargetPath";
    public void Initialize(IncrementalGeneratorInitializationContext context)
    {
        XamlSourceGeneratorCompilerHost.Initialize(context, WpfFrameworkProfile.Instance);
        WpfNativeDesignTimeSupport.Initialize(context);
        InitializeClasslessThemeLoader(context);
        InitializePoweredByAttribution(context);
    }

    private const string AppDefinitionGroup = "ApplicationDefinition";

    private static void InitializeClasslessThemeLoader(IncrementalGeneratorInitializationContext context)
    {
        // Classless dictionaries retain native BAML/explicit Source semantics by default.
        // Auto-merging every library dictionary can activate mutually exclusive palettes.
        var themeInputs = context.AdditionalTextsProvider
            .Combine(context.AnalyzerConfigOptionsProvider)
            .Select(static (pair, token) => ReadThemeInput(pair.Left, pair.Right, token));
        context.RegisterSourceOutput(themeInputs.Where(static input => input.Failure is not null),
            static (production, input) => production.ReportDiagnostic(input.Failure!));

        var classlessPaths = themeInputs.Where(static input => input.TargetPath is not null)
            .Select(static (input, _) => input.TargetPath!).Collect();
        var appXamls = themeInputs.Where(static input => input.AppXaml is not null)
            .Select(static (input, _) => input.AppXaml!).Collect();
        var assemblyName = context.CompilationProvider.Select(static (c, _) => c.AssemblyName ?? string.Empty);

        var combined = classlessPaths.Combine(appXamls).Combine(assemblyName);
        context.RegisterSourceOutput(combined, static (production, inputs) =>
        {
            var asmName = inputs.Right;
            var (paths, appXaml) = inputs.Left;
            if (string.IsNullOrEmpty(asmName) || (paths.IsDefaultOrEmpty && appXaml.IsDefaultOrEmpty)) return;
            WpfCompilerCallback.Run("generating the classless theme loader", production.CancellationToken,
                production.ReportDiagnostic, () =>
                {
                    // Skip theme variants in directories that the application already manages.
                    var appManagedDirs = ExtractAppManagedDirectories(appXaml, asmName);
                    var loader = BuildClasslessXamlLoaderSource(asmName);
                    var themes = BuildThemeLoaderSource(asmName, paths, appManagedDirs);
                    production.AddSource("__WxsgModuleInitializerPolyfill.wpf.g.cs", BuildPolyfillSource());
                    production.AddSource("__WxsgClasslessXamlLoader.wpf.g.cs", loader);
                    production.AddSource("__WxsgThemeLoader.wpf.g.cs", themes);
                });
        });
    }

    private static (string? TargetPath, string? AppXaml, Diagnostic? Failure) ReadThemeInput(AdditionalText text,
        AnalyzerConfigOptionsProvider provider, CancellationToken cancellationToken)
    {
        string? path = null;
        try
        {
            if (!provider.GlobalOptions.TryGetValue("build_property.TypedXamlAutoMergeClasslessResources", out var enabled) ||
                !string.Equals(enabled, "true", StringComparison.OrdinalIgnoreCase)) return default;
            path = text.Path;
            if (!path.EndsWith(".xaml", StringComparison.OrdinalIgnoreCase)) return default;
            var metadata = provider.GetOptions(text);
            metadata.TryGetValue(SourceItemGroupMetadataKey, out var group);
            if (string.Equals(group, ClasslessPageGroup, StringComparison.OrdinalIgnoreCase))
            {
                metadata.TryGetValue(TargetPathMetadataKey, out var targetPath);
                if (string.IsNullOrWhiteSpace(targetPath)) targetPath = Path.GetFileName(path);
                return (targetPath!.Replace('\\', '/'), null, null);
            }
            if (string.Equals(group, AppDefinitionGroup, StringComparison.OrdinalIgnoreCase))
            {
                Diagnostic? failure = null;
                var source = WpfNativeDesignTimeSupport.ReadXamlText(text, cancellationToken, diagnostic => failure = diagnostic);
                return (null, source?.ToString(), failure);
            }
            return default;
        }
        catch (Exception error) when (WpfCompilerCallback.IsRecoverable(error))
        {
            return (null, null, WpfCompilerCallback.CreateFailure("collecting classless theme inputs", error, cancellationToken, path));
        }
    }

    /// <summary>
    /// Parses one or more App.xaml texts and returns the set of component-relative directories
    /// (forward-slash separated, no leading slash) that the application explicitly loads via
    /// its own <c>MergedDictionaries</c>. For example, if App.xaml contains
    /// <c>Source="pack://application:,,,/MyApp;component/Themes/DarkTheme.xaml"</c>, the
    /// returned set will include <c>"Themes"</c>.
    ///
    /// ClasslessPages that live in one of these directories are assumed to be theme variants
    /// managed by the application at runtime (e.g. switched by a ThemeManager) and must NOT
    /// be auto-merged by the WXSG module initializer.
    /// </summary>
    private static System.Collections.Generic.HashSet<string> ExtractAppManagedDirectories(
        ImmutableArray<string> appXamls, string assemblyName)
    {
        var dirs = new System.Collections.Generic.HashSet<string>(System.StringComparer.OrdinalIgnoreCase);
        // Match both the full pack URI form and the bare component-relative form:
        //   pack://application:,,,/AssemblyName;component/Themes/Foo.xaml
        //   /AssemblyName;component/Themes/Foo.xaml
        var componentPrefix1 = $"pack://application:,,,/{assemblyName};component/";
        var componentPrefix2 = $"/{assemblyName};component/";

        foreach (var xaml in appXamls)
        {
            if (string.IsNullOrWhiteSpace(xaml))
                continue;

            foreach (var prefix in new[] { componentPrefix1, componentPrefix2 })
            {
                int pos = 0;
                while (true)
                {
                    int idx = xaml.IndexOf(prefix, pos, System.StringComparison.OrdinalIgnoreCase);
                    if (idx < 0) break;

                    int pathStart = idx + prefix.Length;
                    // Find the closing quote/apostrophe that bounds the URI value.
                    int end = xaml.Length;
                    for (int i = pathStart; i < xaml.Length; i++)
                    {
                        char ch = xaml[i];
                        if (ch == '"' || ch == '\'' || ch == '<' || ch == '>')
                        {
                            end = i;
                            break;
                        }
                    }

                    var componentPath = xaml.Substring(pathStart, end - pathStart).Trim();
                    // Normalize backslashes and strip query/fragment
                    componentPath = componentPath.Replace('\\', '/');
                    int qmark = componentPath.IndexOf('?');
                    if (qmark >= 0) componentPath = componentPath.Substring(0, qmark);
                    int hash = componentPath.IndexOf('#');
                    if (hash >= 0) componentPath = componentPath.Substring(0, hash);

                    int lastSlash = componentPath.LastIndexOf('/');
                    if (lastSlash > 0)
                        dirs.Add(componentPath.Substring(0, lastSlash));

                    pos = end;
                }
            }
        }

        return dirs;
    }

    private static void InitializePoweredByAttribution(IncrementalGeneratorInitializationContext context)
    {
        // Attribution is opt-in; ordinary WPF window titles are preserved by default.
        var assemblyName = context.CompilationProvider.Select(static (c, _) => c.AssemblyName ?? string.Empty);
        var combined = assemblyName.Combine(context.AnalyzerConfigOptionsProvider);
        context.RegisterSourceOutput(combined, static (production, inputs) =>
            WpfCompilerCallback.Run("generating the attribution initializer", production.CancellationToken,
                production.ReportDiagnostic, () =>
                {
                    if (string.IsNullOrEmpty(inputs.Left) ||
                        !inputs.Right.GlobalOptions.TryGetValue("build_property.TypedXamlAppendPoweredBy", out var enabled) ||
                        !string.Equals(enabled, "true", StringComparison.OrdinalIgnoreCase)) return;
                    production.AddSource("__WxsgPoweredBy.wpf.g.cs", BuildPoweredByModuleInitializerSource());
                }));
    }

    private static string BuildPoweredByModuleInitializerSource()
    {
        var sb = new StringBuilder();
        sb.AppendLine("// <auto-generated/>");
        sb.AppendLine("// ReSharper disable All");
        sb.AppendLine("#nullable enable");
        sb.AppendLine();
        sb.AppendLine("namespace __WxsgGenerated");
        sb.AppendLine("{");
        sb.AppendLine("    internal static class __WxsgPoweredBy");
        sb.AppendLine("    {");
        sb.AppendLine("        [global::System.Runtime.CompilerServices.ModuleInitializer]");
        sb.AppendLine("        internal static void Initialize()");
        sb.AppendLine("        {");
        sb.AppendLine("            try");
        sb.AppendLine("            {");
        sb.AppendLine("                var app = global::System.Windows.Application.Current;");
        sb.AppendLine("                if (app is null)");
        sb.AppendLine("                {");
        sb.AppendLine("                    global::System.Windows.Threading.Dispatcher.CurrentDispatcher.BeginInvoke(");
        sb.AppendLine("                        new global::System.Action(() => HookApp(global::System.Windows.Application.Current)));");
        sb.AppendLine("                    return;");
        sb.AppendLine("                }");
        sb.AppendLine("                HookApp(app);");
        sb.AppendLine("            }");
        sb.AppendLine("            catch (global::System.Exception) { }");
        sb.AppendLine("        }");
        sb.AppendLine();
        sb.AppendLine("        private static void HookApp(global::System.Windows.Application? app)");
        sb.AppendLine("        {");
        sb.AppendLine("            if (app is null) return;");
        sb.AppendLine("            app.Startup  += (s, _) => AttachToMainWindow(app);");
        sb.AppendLine("            app.Activated += (s, _) => AttachToMainWindow(app);");
        sb.AppendLine("            AttachToMainWindow(app);");
        sb.AppendLine("        }");
        sb.AppendLine();
        sb.AppendLine("        private static global::System.Windows.Window? _hookedWindow;");
        sb.AppendLine();
        sb.AppendLine("        private static void AttachToMainWindow(global::System.Windows.Application app)");
        sb.AppendLine("        {");
        sb.AppendLine("            var win = app.MainWindow;");
        sb.AppendLine("            if (win is null || win == _hookedWindow) return;");
        sb.AppendLine("            if (win.GetType().Assembly != typeof(__WxsgPoweredBy).Assembly) return;");
        sb.AppendLine("            _hookedWindow = win;");
        sb.AppendLine("            var applying = false;");
        sb.AppendLine("            var desc = global::System.ComponentModel.DependencyPropertyDescriptor.FromProperty(");
        sb.AppendLine("                global::System.Windows.Window.TitleProperty,");
        sb.AppendLine("                typeof(global::System.Windows.Window));");
        sb.AppendLine("            desc?.AddValueChanged(win, (s, _) =>");
        sb.AppendLine("            {");
        sb.AppendLine("                if (applying) return;");
        sb.AppendLine("                if (s is global::System.Windows.Window w)");
        sb.AppendLine("                {");
        sb.AppendLine("                    if (!w.Title.EndsWith(\" (powered by WXSG)\", global::System.StringComparison.Ordinal))");
        sb.AppendLine("                    {");
        sb.AppendLine("                        applying = true;");
        sb.AppendLine("                        try { w.Title += \" (powered by WXSG)\"; }");
        sb.AppendLine("                        finally { applying = false; }");
        sb.AppendLine("                    }");
        sb.AppendLine("                }");
        sb.AppendLine("            });");
        sb.AppendLine("        }");
        sb.AppendLine("    }");
        sb.AppendLine("}");
        return sb.ToString();
    }

    private static string BuildPolyfillSource()
    {
        return
            """
            // <auto-generated/>
            // ReSharper disable All
            #nullable enable
            #if !NET5_0_OR_GREATER
            namespace System.Runtime.CompilerServices
            {
                [global::System.AttributeUsage(global::System.AttributeTargets.Method, AllowMultiple = false)]
                internal sealed class ModuleInitializerAttribute : global::System.Attribute { }
            }
            #endif

            """;
    }

    private static string BuildThemeLoaderSource(string assemblyName, ImmutableArray<string> targetPaths,
        System.Collections.Generic.HashSet<string> appManagedDirs)
    {
        var sb = new StringBuilder();
        sb.AppendLine("// <auto-generated/>");
        sb.AppendLine("// ReSharper disable All");
        sb.AppendLine("#nullable enable");
        sb.AppendLine();
        sb.AppendLine("namespace __WxsgGenerated");
        sb.AppendLine("{");
        sb.AppendLine("    /// <summary>");
        sb.AppendLine("    /// WXSG-generated module initializer that merges classless ResourceDictionaries");
        sb.AppendLine("    /// (theme dictionaries, generic.xaml, etc.) into Application.Resources at");
        sb.AppendLine("    /// assembly load time. This replaces WPF's BAML-based theme/template lookup.");
        sb.AppendLine("    /// </summary>");
        sb.AppendLine("    internal static class __WxsgThemeLoader");
        sb.AppendLine("    {");
        sb.AppendLine("        private static bool __wxsg_startup_hooked = false;");
        sb.AppendLine("        private static readonly global::System.Reflection.Assembly __wxsg_targetAssembly = typeof(__WxsgThemeLoader).Assembly;");
        sb.AppendLine("        private static readonly global::System.Reflection.FieldInfo? __wxsg_defaultStyleKeyField =");
        sb.AppendLine("            typeof(global::System.Windows.FrameworkElement).GetField(\"DefaultStyleKeyProperty\",");
        sb.AppendLine("                global::System.Reflection.BindingFlags.Static | global::System.Reflection.BindingFlags.Public | global::System.Reflection.BindingFlags.NonPublic);");
        sb.AppendLine("        [global::System.Runtime.CompilerServices.ModuleInitializer]");
        sb.AppendLine("        internal static void Initialize()");
        sb.AppendLine("        {");
        sb.AppendLine("            var app = global::System.Windows.Application.Current;");
        sb.AppendLine("            if (app is null)");
        sb.AppendLine("            {");
        sb.AppendLine("                // Assembly loaded before Application was created (e.g. during static init).");
        sb.AppendLine("                // Hook the Startup event to merge themes early, before any windows are created.");
        sb.AppendLine("                try");
        sb.AppendLine("                {");
        sb.AppendLine("                    if (!__wxsg_startup_hooked)");
        sb.AppendLine("                    {");
        sb.AppendLine("                        __wxsg_startup_hooked = true;");
        sb.AppendLine("                        // Attempt to access the current dispatcher; if it fails, defer to later check");
        sb.AppendLine("                        try");
        sb.AppendLine("                        {");
        sb.AppendLine("                            global::System.Windows.Threading.Dispatcher.CurrentDispatcher.BeginInvoke(");
        sb.AppendLine("                                global::System.Windows.Threading.DispatcherPriority.Send,");
        sb.AppendLine("                                new global::System.Action(() =>");
        sb.AppendLine("                                {");
        sb.AppendLine("                                    var startupApp = global::System.Windows.Application.Current;");
        sb.AppendLine("                                    if (startupApp is not null)");
        sb.AppendLine("                                    {");
        sb.AppendLine("                                        startupApp.Startup += (s, e) =>");
        sb.AppendLine("                                        {");
        sb.AppendLine("                                            MergeResources((global::System.Windows.Application)s);");
        sb.AppendLine("                                        };");
        sb.AppendLine("                                    }");
        sb.AppendLine("                                }));");
        sb.AppendLine("                        }");
        sb.AppendLine("                        catch (global::System.Exception) { }");
        sb.AppendLine("                    }");
        sb.AppendLine("                }");
        sb.AppendLine("                catch (global::System.Exception) { }");
        sb.AppendLine("                return;");
        sb.AppendLine("            }");
        sb.AppendLine("            // Normal case: assembly loaded lazily during the app's lifetime (e.g. inside");
        sb.AppendLine("            // InitializeComponent of a window). Startup has already fired, so merge now.");
        sb.AppendLine("            try");
        sb.AppendLine("            {");
        sb.AppendLine("                MergeResources(app);");
        sb.AppendLine("            }");
        sb.AppendLine("            catch (global::System.Exception) { }");
        sb.AppendLine("        }");
        sb.AppendLine();
        sb.AppendLine("        internal static void RegisterForAppResources()");
        sb.AppendLine("        {");
        sb.AppendLine("            var app = global::System.Windows.Application.Current;");
        sb.AppendLine("            if (app is null) return;");
        sb.AppendLine("            try { MergeResources(app); } catch (global::System.Exception) { }");
        sb.AppendLine("        }");
        sb.AppendLine();
        sb.AppendLine("        private static void MergeResources(global::System.Windows.Application app)");
        sb.AppendLine("        {");
        sb.AppendLine("            var __wxsg_mergedAny = false;");
        foreach (var path in targetPaths)
        {
            if (ShouldSkipAutoMergingThemeVariant(path, appManagedDirs))
            {
                continue;
            }

            var packUri = $"pack://application:,,,/{assemblyName};component/{path}";
            sb.AppendLine($"            MergeDict(app, {CSharpSymbolDisplay.FormatLiteral(packUri, quote: true)}, ref __wxsg_mergedAny);");
        }
        sb.AppendLine("            if (__wxsg_mergedAny)");
        sb.AppendLine("            {");
        sb.AppendLine("                RefreshImplicitStylesForOpenWindows(app);");
        sb.AppendLine("            }");
        sb.AppendLine("        }");
        sb.AppendLine();
        sb.AppendLine("        private static void MergeDict(global::System.Windows.Application app, string uri, ref bool mergedAny)");
        sb.AppendLine("        {");
        sb.AppendLine("            try");
        sb.AppendLine("            {");
        sb.AppendLine("                var __wxsg_rd = __WxsgClasslessXamlLoader.LoadResourceDictionary(");
        sb.AppendLine("                    new global::System.Uri(uri, global::System.UriKind.Absolute));");
        sb.AppendLine("                if (__wxsg_rd == null) return;");
        sb.AppendLine("                var __wxsg_src = __wxsg_rd.Source;");
        sb.AppendLine("                if (__wxsg_src != null)");
        sb.AppendLine("                {");
        sb.AppendLine("                    foreach (var __wxsg_existing in app.Resources.MergedDictionaries)");
        sb.AppendLine("                    {");
        sb.AppendLine("                        try { if (__wxsg_existing?.Source != null && __wxsg_existing.Source.Equals(__wxsg_src)) return; } catch { }");
        sb.AppendLine("                    }");
        sb.AppendLine("                }");
        sb.AppendLine("                app.Resources.MergedDictionaries.Add(__wxsg_rd);");
        sb.AppendLine("                mergedAny = true;");
        sb.AppendLine("            }");
        sb.AppendLine("            catch (global::System.Exception) { }");
        sb.AppendLine("        }");
        sb.AppendLine();
        sb.AppendLine("        private static void RefreshImplicitStylesForOpenWindows(global::System.Windows.Application app)");
        sb.AppendLine("        {");
        sb.AppendLine("            try");
        sb.AppendLine("            {");
        sb.AppendLine("                for (int i = 0; i < app.Windows.Count; i++)");
        sb.AppendLine("                {");
        sb.AppendLine("                    if (app.Windows[i] is global::System.Windows.Window win)");
        sb.AppendLine("                    {");
        sb.AppendLine("                        RefreshImplicitStylesInTree(win);");
        sb.AppendLine("                    }");
        sb.AppendLine("                }");
        sb.AppendLine("                if (app.Dispatcher != null)");
        sb.AppendLine("                {");
        sb.AppendLine("                    app.Dispatcher.BeginInvoke(");
        sb.AppendLine("                        global::System.Windows.Threading.DispatcherPriority.Loaded,");
        sb.AppendLine("                        new global::System.Action(() =>");
        sb.AppendLine("                        {");
        sb.AppendLine("                            try");
        sb.AppendLine("                            {");
        sb.AppendLine("                                for (int j = 0; j < app.Windows.Count; j++)");
        sb.AppendLine("                                {");
        sb.AppendLine("                                    if (app.Windows[j] is global::System.Windows.Window loadedWin)");
        sb.AppendLine("                                    {");
        sb.AppendLine("                                        RefreshImplicitStylesInTree(loadedWin);");
        sb.AppendLine("                                    }");
        sb.AppendLine("                                }");
        sb.AppendLine("                            }");
        sb.AppendLine("                            catch (global::System.Exception) { }");
        sb.AppendLine("                        }));");
        sb.AppendLine("                }");
        sb.AppendLine("            }");
        sb.AppendLine("            catch (global::System.Exception) { }");
        sb.AppendLine("        }");
        sb.AppendLine();
        sb.AppendLine("        private static void RefreshImplicitStylesInTree(global::System.Windows.DependencyObject root)");
        sb.AppendLine("        {");
        sb.AppendLine("            if (root is global::System.Windows.FrameworkElement fe)");
        sb.AppendLine("            {");
        sb.AppendLine("                TryApplyImplicitStyle(fe);");
        sb.AppendLine("            }");
        sb.AppendLine("            int childCount;");
        sb.AppendLine("            try { childCount = global::System.Windows.Media.VisualTreeHelper.GetChildrenCount(root); }");
        sb.AppendLine("            catch { return; }");
        sb.AppendLine("            for (int i = 0; i < childCount; i++)");
        sb.AppendLine("            {");
        sb.AppendLine("                var child = global::System.Windows.Media.VisualTreeHelper.GetChild(root, i);");
        sb.AppendLine("                if (child != null)");
        sb.AppendLine("                {");
        sb.AppendLine("                    RefreshImplicitStylesInTree(child);");
        sb.AppendLine("                }");
        sb.AppendLine("            }");
        sb.AppendLine("        }");
        sb.AppendLine();
        sb.AppendLine("        private static void TryApplyImplicitStyle(global::System.Windows.FrameworkElement fe)");
        sb.AppendLine("        {");
        sb.AppendLine("            if (fe.Style != null)");
        sb.AppendLine("                return;");
        sb.AppendLine("            if (fe is global::System.Windows.Controls.Control existingControl && existingControl.Template != null)");
        sb.AppendLine("                return;");
        sb.AppendLine("            var styleKeyProperty = __wxsg_defaultStyleKeyField?.GetValue(null) as global::System.Windows.DependencyProperty;");
        sb.AppendLine("            if (styleKeyProperty is null)");
        sb.AppendLine("                return;");
        sb.AppendLine("            var styleKey = fe.GetValue(styleKeyProperty) as global::System.Type;");
        sb.AppendLine("            if (styleKey is null)");
        sb.AppendLine("                return;");
        sb.AppendLine("            if (!styleKey.IsAssignableFrom(fe.GetType()))");
        sb.AppendLine("                return;");
        sb.AppendLine("            if (!global::System.Object.ReferenceEquals(styleKey.Assembly, __wxsg_targetAssembly))");
        sb.AppendLine("                return;");
        sb.AppendLine("            var style = fe.TryFindResource(styleKey) as global::System.Windows.Style;");
        sb.AppendLine("            if (style is null)");
        sb.AppendLine("                return;");
        sb.AppendLine("            fe.Style = style;");
        sb.AppendLine("            if (fe is global::System.Windows.Controls.Control control)");
        sb.AppendLine("            {");
        sb.AppendLine("                control.ApplyTemplate();");
        sb.AppendLine("            }");
        sb.AppendLine("        }");
        sb.AppendLine("    }");
        sb.AppendLine("}");
        return sb.ToString();
    }

    /// <summary>
    /// Decides whether a ClasslessPage should be excluded from the auto-merge performed by
    /// the WXSG module initializer.  The rule has two layers, from most to least specific:
    ///
    /// 1. <b>App-managed directories</b> (primary, structural): if the application's
    ///    App.xaml declares at least one resource from a given directory (e.g.
    ///    <c>Themes/DarkBrushsExtended.xaml</c> → directory <c>Themes</c>), then ALL
    ///    ClasslessPages in that same directory are considered runtime-managed theme
    ///    variants and are skipped.  The application itself is responsible for loading
    ///    the correct variant at the right time (e.g. via a ThemeManager).
    ///
    /// 2. <b>WPF naming convention</b> (fallback): files inside a <c>Themes/</c> folder
    ///    whose name starts with <c>Theme.</c> or <c>Base.</c> follow the standard WPF
    ///    resource-dictionary naming scheme (<c>Theme.Dark.xaml</c>, <c>Base.xaml</c>…).
    ///    These are always runtime-selected and are skipped unconditionally, even when
    ///    App.xaml does not reference them (e.g. the ThemeManager adds them dynamically).
    /// </summary>
    private static bool ShouldSkipAutoMergingThemeVariant(
        string path,
        System.Collections.Generic.HashSet<string> appManagedDirs)
    {
        if (string.IsNullOrWhiteSpace(path))
            return false;

        var normalized = path.Replace('\\', '/');

        // Layer 1: structural — skip anything in a directory the app already manages.
        var lastSlash = normalized.LastIndexOf('/');
        if (lastSlash > 0)
        {
            var dir = normalized.Substring(0, lastSlash);
            if (appManagedDirs.Contains(dir))
                return true;
        }

        // Layer 2: WPF naming convention — Theme.* / Base.* inside Themes/.
        if (!normalized.StartsWith("Themes/", System.StringComparison.OrdinalIgnoreCase))
            return false;

        var fileName = System.IO.Path.GetFileName(normalized);
        return fileName.StartsWith("Theme.", System.StringComparison.OrdinalIgnoreCase)
            || fileName.StartsWith("Base.", System.StringComparison.OrdinalIgnoreCase);
    }

    private static string BuildClasslessXamlLoaderSource(string assemblyName)
    {
        var assemblyNameLiteral = CSharpSymbolDisplay.FormatLiteral(assemblyName, quote: true);
        return
            $$""""
            // <auto-generated/>
            // ReSharper disable All
            #nullable enable

            namespace __WxsgGenerated
            {
                internal static class __WxsgClasslessXamlLoader
                {
                    private const string CurrentAssemblyName = {{assemblyNameLiteral}};
                    internal static global::System.Windows.ResourceDictionary LoadResourceDictionary(global::System.Uri uri)
                    {
                        var effectiveUri = NormalizeResourceUri(uri);
                        var resourceInfo = global::System.Windows.Application.GetResourceStream(effectiveUri);
                        if (resourceInfo?.Stream is null)
                        {
                            return new global::System.Windows.ResourceDictionary
                            {
                                Source = effectiveUri
                            };
                        }

                        using var stream = resourceInfo.Stream;
                        using var streamReader = new global::System.IO.StreamReader(
                            stream,
                            global::System.Text.Encoding.UTF8,
                            detectEncodingFromByteOrderMarks: true);
                        var xaml = streamReader.ReadToEnd();

                        // Remove invalid XML control characters (except tab/newline/carriage)
                        xaml = RemoveInvalidXmlChars(xaml);

                        // Strip x:Shared attributes — valid only in compiled BAML, rejected
                        // by the raw-XAML parser with "Shared attribute can be used only in
                        // compiled resource dictionaries."
                        xaml = StripXSharedAttributes(xaml);

                        // If the content doesn't start with '<' it's BAML or other binary
                        // (e.g. stale BAML from a pre-WXSG build that WPF redirected to via
                        // its .xaml→.baml fallback).  Fall back to Source= so WPF handles
                        // BAML loading natively; it also resolves component-assembly xmlns.
                        var trimmed = xaml.TrimStart();
                        if (trimmed.Length == 0 || trimmed[0] != '<')
                        {
                            return new global::System.Windows.ResourceDictionary
                            {
                                Source = effectiveUri
                            };
                        }

                        // Raw XAML detected. Always let WPF load it natively via Source= so that
                        // deferred ControlTemplate content (lazy XAML nodes) is stored with WPF's
                        // own XamlSchemaContext. If we parse with a custom ParserContext here,
                        // the deferred nodes end up with a foreign schema context that is
                        // incompatible with WPF's XamlObjectWriter at template-apply time,
                        // causing "Cannot create unknown type" for internal types like LinesRenderer.
                // The embedded raw XAML was preprocessed by WxsgStripXSharedFromXaml
                // (x:Shared stripped), so WPF's native loader can
                        // parse it directly without a custom XamlTypeMapper.
                        try
                        {
                            return new global::System.Windows.ResourceDictionary { Source = effectiveUri };
                        }
                        catch (global::System.Exception)
                        {
                            // Some deferred dictionaries contain same-assembly clr-namespace mappings
                            // that WPF's Source= path cannot resolve from raw XAML. Fall back to the
                            // parser-context path so those mappings behave like local BAML mappings.
                            var parserContext = CreateParserContext(effectiveUri, xaml);
                            var bytes = global::System.Text.Encoding.UTF8.GetBytes(xaml);
                            using var fallbackStream = new global::System.IO.MemoryStream(bytes);
                            return (global::System.Windows.ResourceDictionary)
                                global::System.Windows.Markup.XamlReader.Load(fallbackStream, parserContext);
                        }
                    }

                    private static string RemoveInvalidXmlChars(string s)
                    {
                        if (string.IsNullOrEmpty(s)) return s;
                        var sb = new global::System.Text.StringBuilder(s.Length);
                        foreach (var ch in s)
                        {
                            if (ch == '\t' || ch == '\n' || ch == '\r' || ch >= ' ')
                                sb.Append(ch);
                        }
                        return sb.ToString();
                    }

                    private static string StripXSharedAttributes(string s)
                    {
                        // x:Shared is only valid in BAML; strip it so raw-XAML parsing succeeds.
                        if (string.IsNullOrEmpty(s)) return s;
                        return global::System.Text.RegularExpressions.Regex.Replace(
                            s,
                            @"\s*x:Shared\s*=\s*""[^""]*""",
                            "",
                            global::System.Text.RegularExpressions.RegexOptions.IgnoreCase);
                    }

                    private static global::System.Uri NormalizeResourceUri(global::System.Uri uri)
                    {
                        if (uri.IsAbsoluteUri)
                        {
                            return uri;
                        }

                        var original = uri.OriginalString;
                        if (!original.StartsWith("/", global::System.StringComparison.Ordinal))
                        {
                            original = "/" + original;
                        }

                        return new global::System.Uri(
                            "pack://application:,,," + original,
                            global::System.UriKind.Absolute);
                    }

                    private static global::System.Windows.Markup.ParserContext CreateParserContext(
                        global::System.Uri baseUri,
                        string xaml)
                    {
                        var context = new global::System.Windows.Markup.ParserContext
                        {
                            BaseUri = baseUri,
                            XamlTypeMapper = new global::System.Windows.Markup.XamlTypeMapper(global::System.Array.Empty<string>())
                        };

                        ApplyXmlnsMappings(context, xaml, baseUri);
                        return context;
                    }

                    private static void ApplyXmlnsMappings(
                        global::System.Windows.Markup.ParserContext context,
                        string xaml,
                        global::System.Uri baseUri)
                    {
                        // Determine the assembly that the resource belongs to from the pack:// URI,
                        // falling back to the generated assembly name when unavailable.
                        var assemblyNameForMappings = CurrentAssemblyName;
                        try
                        {
                            if (baseUri is not null && baseUri.IsAbsoluteUri)
                            {
                                var s = baseUri.OriginalString;
                                const string marker = "pack://application:,,,/";
                                var markerIndex = s.IndexOf(marker, global::System.StringComparison.OrdinalIgnoreCase);
                                if (markerIndex >= 0)
                                {
                                    var start = markerIndex + marker.Length;
                                    var idx = s.IndexOf(";component", start, global::System.StringComparison.OrdinalIgnoreCase);
                                    if (idx > start)
                                    {
                                        assemblyNameForMappings = s.Substring(start, idx - start);
                                    }
                                }
                            }
                        }
                        catch
                        {
                            // ignore and fall back to CurrentAssemblyName
                        }
                        // Try XML reader first; on XmlException fall back to a tolerant string scan.
                        try
                        {
                            using var stringReader = new global::System.IO.StringReader(xaml);
                            using var xmlReader = global::System.Xml.XmlReader.Create(
                                stringReader,
                                new global::System.Xml.XmlReaderSettings
                                {
                                    DtdProcessing = global::System.Xml.DtdProcessing.Prohibit
                                });

                            if (xmlReader.MoveToContent() == global::System.Xml.XmlNodeType.Element &&
                                xmlReader.HasAttributes)
                            {
                                while (xmlReader.MoveToNextAttribute())
                                {
                                    string prefix;
                                    if (xmlReader.Prefix == "xmlns")
                                    {
                                        prefix = xmlReader.LocalName;
                                    }
                                    else if (xmlReader.Name == "xmlns")
                                    {
                                        prefix = string.Empty;
                                    }
                                    else
                                    {
                                        continue;
                                    }

                                    var xmlnsValue = xmlReader.Value;
                                    context.XmlnsDictionary[prefix] = xmlnsValue;

                                    if (!xmlnsValue.StartsWith("clr-namespace:", global::System.StringComparison.OrdinalIgnoreCase))
                                    {
                                        continue;
                                    }

                                    var clrNamespace = ExtractClrNamespace(xmlnsValue);
                                    if (string.IsNullOrWhiteSpace(clrNamespace))
                                    {
                                        continue;
                                    }

                                    // If xmlns contains an explicit assembly= part, only map it here
                                    // when it refers to the same assembly we determined from the
                                    // pack:// URI (or the generated assembly name). This lets
                                    // WXSG support both bare "clr-namespace:Foo" and the
                                    // common compiled form "clr-namespace:Foo;assembly=Foo".
                                    var asmIdx = xmlnsValue.IndexOf(";assembly=", global::System.StringComparison.OrdinalIgnoreCase);
                                    if (asmIdx >= 0)
                                    {
                                        var asmPart = xmlnsValue.Substring(asmIdx + ";assembly=".Length);
                                        var semicolon = asmPart.IndexOf(';');
                                        if (semicolon >= 0) asmPart = asmPart.Substring(0, semicolon);
                                        asmPart = asmPart.Trim();
                                        if (!string.Equals(asmPart, assemblyNameForMappings, global::System.StringComparison.OrdinalIgnoreCase))
                                        {
                                            continue;
                                        }
                                    }

                                    context.XamlTypeMapper.AddMappingProcessingInstruction(
                                        xmlnsValue,
                                        clrNamespace,
                                        assemblyNameForMappings);
                                }

                                xmlReader.MoveToElement();
                                return;
                            }
                        }
                        catch (global::System.Xml.XmlException)
                        {
                            // fall through to fallback parser
                        }

                        // Fallback: perform a best-effort scan of the root element header for xmlns attributes.
                        try
                        {
                            var rootStart = xaml.IndexOf('<');
                            if (rootStart >= 0)
                            {
                                var rootEnd = xaml.IndexOf('>', rootStart);
                                if (rootEnd > rootStart)
                                {
                                    var header = xaml.Substring(rootStart, rootEnd - rootStart + 1);
                                    int pos = 0;
                                    while (true)
                                    {
                                        var idx = header.IndexOf("xmlns", pos, global::System.StringComparison.OrdinalIgnoreCase);
                                        if (idx < 0) break;
                                        int after = idx + 5;
                                        var prefix = string.Empty;
                                        if (after < header.Length && header[after] == ':')
                                        {
                                            int pstart = after + 1;
                                            int pend = pstart;
                                            while (pend < header.Length && (char.IsLetterOrDigit(header[pend]) || header[pend] == '_' || header[pend] == '.' || header[pend] == '-')) pend++;
                                            prefix = header.Substring(pstart, pend - pstart);
                                            after = pend;
                                        }

                                        var eq = header.IndexOf('=', after);
                                        if (eq < 0) break;
                                        int qpos = eq + 1;
                                        while (qpos < header.Length && char.IsWhiteSpace(header[qpos])) qpos++;
                                        if (qpos >= header.Length) break;
                                        var quote = header[qpos];
                                        if (quote != '"' && quote != '\'') { pos = qpos + 1; continue; }
                                        int valStart = qpos + 1;
                                        int valEnd = header.IndexOf(quote, valStart);
                                        if (valEnd < 0) break;
                                        var xmlnsValue = header.Substring(valStart, valEnd - valStart);
                                        context.XmlnsDictionary[prefix] = xmlnsValue;

                                        if (!xmlnsValue.StartsWith("clr-namespace:", global::System.StringComparison.OrdinalIgnoreCase))
                                        {
                                            pos = valEnd + 1;
                                            continue;
                                        }

                                        var clrNamespace = ExtractClrNamespace(xmlnsValue);
                                        if (string.IsNullOrWhiteSpace(clrNamespace))
                                        {
                                            pos = valEnd + 1;
                                            continue;
                                        }

                                        var asmIdx2 = xmlnsValue.IndexOf(";assembly=", global::System.StringComparison.OrdinalIgnoreCase);
                                        if (asmIdx2 >= 0)
                                        {
                                            var asmPart = xmlnsValue.Substring(asmIdx2 + ";assembly=".Length);
                                            var semicolon = asmPart.IndexOf(';');
                                            if (semicolon >= 0) asmPart = asmPart.Substring(0, semicolon);
                                            asmPart = asmPart.Trim();
                                            if (!string.Equals(asmPart, assemblyNameForMappings, global::System.StringComparison.OrdinalIgnoreCase))
                                            {
                                                pos = valEnd + 1;
                                                continue;
                                            }
                                        }

                                        context.XamlTypeMapper.AddMappingProcessingInstruction(
                                            xmlnsValue,
                                            clrNamespace,
                                            assemblyNameForMappings);

                                        pos = valEnd + 1;
                                    }
                                }
                            }
                        }
                        catch
                        {
                            // best-effort; do not crash the loader
                        }
                    }

                    private static string ExtractClrNamespace(string xmlnsValue)
                    {
                        const string prefix = "clr-namespace:";
                        if (!xmlnsValue.StartsWith(prefix, global::System.StringComparison.OrdinalIgnoreCase))
                        {
                            return string.Empty;
                        }

                        var namespaceValue = xmlnsValue.Substring(prefix.Length);
                        var separatorIndex = namespaceValue.IndexOf(';');
                        return separatorIndex >= 0
                            ? namespaceValue.Substring(0, separatorIndex)
                            : namespaceValue;
                    }
                }
            }

            """";
    }
}

[Generator(LanguageNames.VisualBasic)]
public sealed class WpfXamlVisualBasicSourceGenerator : IIncrementalGenerator
{
    public void Initialize(IncrementalGeneratorInitializationContext context)
    {
        XamlSourceGeneratorCompilerHost.Initialize(context, WpfFrameworkProfile.VisualBasicInstance);
    }
}
