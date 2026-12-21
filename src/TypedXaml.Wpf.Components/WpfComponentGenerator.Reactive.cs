using System;
using System.Collections.Generic;
using System.Linq;
using System.Text;
using Microsoft.CodeAnalysis;
using Microsoft.CodeAnalysis.CSharp;
using Microsoft.CodeAnalysis.CSharp.Syntax;
using Microsoft.CodeAnalysis.Text;

namespace TypedXaml.Wpf.Components;

public sealed partial class WpfComponentGenerator
{
    private static void EmitReactiveComponent(SourceProductionContext output, Compilation compilation, INamedTypeSymbol owner,
        HashSet<INamedTypeSymbol> reactiveOwners, Dictionary<INamedTypeSymbol, HashSet<string>> generatedMembers)
    {
        var token = output.CancellationToken;
        if (owner.ContainingType is not null || owner.IsFileLocal)
        {
            output.ReportDiagnostic(Diagnostic.Create(ReactiveRule, owner.Locations.FirstOrDefault() ?? Location.None,
                $"Nested or file-local class '{owner.Name}' is not supported for [Component], [Observable], [State], [Prop], or [Command]; declare it at namespace scope."));
            return;
        }
        if (!IsPartialClass(owner))
        {
            output.ReportDiagnostic(Diagnostic.Create(ReactiveRule, owner.Locations.FirstOrDefault() ?? Location.None,
                $"'{owner.Name}' must be declared partial to use [Component], [Observable], [State], or [Prop]."));
            return;
        }

        var isComponent = owner.GetAttributes().Any(a => a.AttributeClass?.ToDisplayString() == "TypedXaml.Wpf.ComponentAttribute");
        var inpcSymbol = compilation.GetTypeByMetadataName("System.ComponentModel.INotifyPropertyChanged");
        var feSymbol = compilation.GetTypeByMetadataName("System.Windows.FrameworkElement");
        var dpObjectSymbol = compilation.GetTypeByMetadataName("System.Windows.DependencyObject");

        // Members generated for another source class are not in this compilation yet.
        // Reuse its event and notification method, including through generic base classes.
        var reactiveBase = owner.BaseType;
        while (reactiveBase is not null && !reactiveOwners.Contains(reactiveBase.OriginalDefinition))
            reactiveBase = reactiveBase.BaseType;
        var baseWillEmitInpc = reactiveBase is not null && reactiveBase.ContainingType is null &&
            !reactiveBase.OriginalDefinition.IsFileLocal &&
            IsPartialClass(reactiveBase.OriginalDefinition) &&
            !HasMemberInHierarchy(reactiveBase.OriginalDefinition, "PropertyChanged");
        var baseWillEmitOnPropertyChanged = baseWillEmitInpc &&
            !HasAccessibleOnPropertyChanged(reactiveBase!.OriginalDefinition, compilation);
        var implementsInpc = baseWillEmitInpc || inpcSymbol is not null && (
            SymbolEqualityComparer.Default.Equals(owner, inpcSymbol) ||
            owner.AllInterfaces.Any(i => SymbolEqualityComparer.Default.Equals(i, inpcSymbol)));
        var hasPropertyChangedEvent = baseWillEmitInpc || HasMemberInHierarchy(owner, "PropertyChanged");
        var hasOwnPropertyChangedEvent = owner.GetMembers("PropertyChanged").Length > 0;
        var hasOnPropertyChanged = baseWillEmitOnPropertyChanged || HasAccessibleOnPropertyChanged(owner, compilation);
        if (hasPropertyChangedEvent && !hasOwnPropertyChangedEvent && !hasOnPropertyChanged)
        {
            output.ReportDiagnostic(Diagnostic.Create(ReactiveRule, owner.Locations.FirstOrDefault() ?? Location.None,
                $"Base type of '{owner.Name}' declares 'PropertyChanged' without an accessible 'OnPropertyChanged(string?)' method."));
            return;
        }

        if (!generatedMembers.TryGetValue(owner, out var ownerGenerated))
            generatedMembers.Add(owner, ownerGenerated = new HashSet<string>(StringComparer.OrdinalIgnoreCase));

        // Collect [Observable] / [State] fields
        var stateFields = new List<(IFieldSymbol Field, string PropertyName)>();
        var seenStateProps = new HashSet<string>(StringComparer.Ordinal);
        foreach (var field in owner.GetMembers().OfType<IFieldSymbol>())
        {
            if (field.IsStatic || field.IsConst) continue;
            var isReactiveField = field.GetAttributes().Any(a =>
                a.AttributeClass?.ToDisplayString() is "TypedXaml.Wpf.ObservableAttribute" or "TypedXaml.Wpf.StateAttribute");
            if (!isReactiveField) continue;

            if (field.IsReadOnly)
            {
                output.ReportDiagnostic(Diagnostic.Create(ReactiveRule, field.Locations.FirstOrDefault() ?? Location.None,
                    $"Field '{field.Name}' cannot be readonly when annotated with [Observable] or [State]."));
                continue;
            }
            var propName = DerivePropertyName(field.Name);
            if (string.IsNullOrEmpty(propName) || propName == field.Name)
            {
                output.ReportDiagnostic(Diagnostic.Create(ReactiveRule, field.Locations.FirstOrDefault() ?? Location.None,
                    $"Field '{field.Name}' must be lowercase or underscore-prefixed so a distinct PascalCase property can be generated."));
                continue;
            }
            if (propName == owner.Name || !owner.GetMembers(propName).IsEmpty ||
                ownerGenerated.Contains(propName) || !seenStateProps.Add(propName))
            {
                output.ReportDiagnostic(Diagnostic.Create(ReactiveRule, field.Locations.FirstOrDefault() ?? Location.None,
                    $"Generated reactive property '{propName}' from field '{field.Name}' collides with an existing member or type name."));
                continue;
            }
            ownerGenerated.Add(propName);
            stateFields.Add((field, propName));
        }

        // Collect [Prop] partial properties
        var propSymbols = new List<(IPropertySymbol Property, AttributeData Attr)>();
        foreach (var prop in owner.GetMembers().OfType<IPropertySymbol>())
        {
            var attr = prop.GetAttributes().FirstOrDefault(a =>
                a.AttributeClass?.ToDisplayString() == "TypedXaml.Wpf.PropAttribute");
            if (attr is null) continue;
            if (prop.IsStatic)
            {
                output.ReportDiagnostic(Diagnostic.Create(ReactiveRule, prop.Locations.FirstOrDefault() ?? Location.None,
                    $"[Prop] on '{prop.Name}' cannot be static."));
                continue;
            }
            if (!IsPartialProperty(prop, token) || prop.IsIndexer ||
                prop.IsVirtual || prop.IsOverride || prop.IsAbstract || prop.IsRequired || prop.ReturnsByRef ||
                prop.DeclaredAccessibility != Accessibility.Public ||
                prop.GetMethod?.DeclaredAccessibility != Accessibility.Public ||
                prop.SetMethod is not { DeclaredAccessibility: Accessibility.Public, IsInitOnly: false } ||
                !ValidType(prop.Type) ||
                prop.DeclaringSyntaxReferences.Any(r => r.GetSyntax(token) is PropertyDeclarationSyntax ps &&
                    (ps.Initializer is not null || ps.AccessorList is null ||
                     ps.AccessorList.Accessors.Any(a => a.Body is not null || a.ExpressionBody is not null))))
            {
                output.ReportDiagnostic(Diagnostic.Create(ReactiveRule, prop.Locations.FirstOrDefault() ?? Location.None,
                    $"[Prop] on '{prop.Name}' must be a public partial instance property with get; set; and a valid WPF type."));
                continue;
            }
            if (!Inherits(owner, dpObjectSymbol))
            {
                output.ReportDiagnostic(Diagnostic.Create(ReactiveRule, prop.Locations.FirstOrDefault() ?? Location.None,
                    $"[Prop] on '{prop.Name}' requires a DependencyObject owner."));
                continue;
            }
            var dpFieldName = prop.Name + "Property";
            if (!owner.GetMembers(dpFieldName).IsEmpty || ownerGenerated.Contains(dpFieldName))
            {
                output.ReportDiagnostic(Diagnostic.Create(ReactiveRule, prop.Locations.FirstOrDefault() ?? Location.None,
                    $"'{owner.Name}' already declares '{dpFieldName}'."));
                continue;
            }
            ownerGenerated.Add(dpFieldName);
            propSymbols.Add((prop, attr));
        }

        // Collect [Command] methods
        var taskSymbol = compilation.GetTypeByMetadataName("System.Threading.Tasks.Task");
        var commands = new List<CommandInfo>();
        var seenCommandProps = new HashSet<string>(StringComparer.Ordinal);
        foreach (var method in owner.GetMembers().OfType<IMethodSymbol>())
        {
            if (method.MethodKind != MethodKind.Ordinary) continue;
            var attr = method.GetAttributes().FirstOrDefault(a =>
                a.AttributeClass?.ToDisplayString() == "TypedXaml.Wpf.CommandAttribute");
            if (attr is null) continue;
            var isAsync = taskSymbol is not null && Inherits(method.ReturnType as INamedTypeSymbol, taskSymbol);
            if (!method.ReturnsVoid && !isAsync)
            {
                output.ReportDiagnostic(Diagnostic.Create(ReactiveRule, method.Locations.FirstOrDefault() ?? Location.None,
                    $"[Command] method '{method.Name}' must return void or Task."));
                continue;
            }
            if (method.IsStatic || method.IsGenericMethod || method.Parameters.Length > 1 ||
                method.Parameters.Any(p => p.RefKind != RefKind.None || p.Type.IsRefLikeType || p.Type.TypeKind is TypeKind.Pointer or TypeKind.FunctionPointer))
            {
                output.ReportDiagnostic(Diagnostic.Create(ReactiveRule, method.Locations.FirstOrDefault() ?? Location.None,
                    $"[Command] method '{method.Name}' must be a non-generic instance method with at most one by-value parameter."));
                continue;
            }
            var baseName = method.Name.EndsWith("Async", StringComparison.Ordinal) && method.Name.Length > 5
                ? method.Name.Substring(0, method.Name.Length - 5)
                : method.Name;
            var cmdPropName = baseName + "Command";
            if (cmdPropName == owner.Name || !owner.GetMembers(cmdPropName).IsEmpty ||
                ownerGenerated.Contains(cmdPropName) || seenCommandProps.Contains(cmdPropName))
            {
                output.ReportDiagnostic(Diagnostic.Create(ReactiveRule, method.Locations.FirstOrDefault() ?? Location.None,
                    $"Generated command property '{cmdPropName}' from method '{method.Name}' collides with an existing member or type name."));
                continue;
            }
            string? canExecuteName = attr.NamedArguments.FirstOrDefault(kv => kv.Key == "CanExecute").Value.Value as string;
            var allowConcurrent = attr.NamedArguments.Any(kv => kv.Key == "AllowConcurrentExecutions" && kv.Value.Value is true);
            IMethodSymbol? guard = null;
            if (!string.IsNullOrEmpty(canExecuteName))
            {
                var candidates = owner.GetMembers(canExecuteName!).OfType<IMethodSymbol>()
                    .Where(m => !m.IsStatic && !m.IsGenericMethod && m.ReturnType.SpecialType == SpecialType.System_Boolean);
                guard = candidates.FirstOrDefault(m => m.Parameters.Length == 0);
                if (guard is null && method.Parameters.Length == 1)
                {
                    var parameter = method.Parameters[0].Type;
                    var compatible = candidates.Where(m => m.Parameters.Length == 1 && m.Parameters[0].RefKind == RefKind.None &&
                        compilation.ClassifyConversion(parameter, m.Parameters[0].Type) is { IsImplicit: true, IsUserDefined: false }).ToArray();
                    guard = compatible.Length == 1 ? compatible[0] : compatible.FirstOrDefault(m =>
                        SymbolEqualityComparer.Default.Equals(parameter, m.Parameters[0].Type));
                }
                if (guard is null)
                {
                    var ceProp = owner.GetMembers(canExecuteName!).OfType<IPropertySymbol>()
                        .FirstOrDefault(p => !p.IsStatic && p.GetMethod is not null && p.Type.SpecialType == SpecialType.System_Boolean);
                    var ceGenerated = stateFields.Any(s => s.PropertyName == canExecuteName && s.Field.Type.SpecialType == SpecialType.System_Boolean);
                    if (ceProp is null && !ceGenerated)
                    {
                        output.ReportDiagnostic(Diagnostic.Create(ReactiveRule, method.Locations.FirstOrDefault() ?? Location.None,
                            $"CanExecute member '{canExecuteName}' on [Command] '{method.Name}' must be a boolean property, parameterless method or method matching the command parameter on '{owner.Name}'."));
                        continue;
                    }
                }
            }
            seenCommandProps.Add(cmdPropName);
            ownerGenerated.Add(cmdPropName);
            commands.Add(new CommandInfo(method, cmdPropName, isAsync, canExecuteName, guard, allowConcurrent));
        }

        // Build static dependency graph for get-only / expression-bodied computed properties
        static void CollectReferences(SyntaxNode body, HashSet<string> references)
        {
            foreach (var id in body.DescendantNodesAndSelf().OfType<IdentifierNameSyntax>())
            {
                // Rows.Count and Other?.Count depend on Rows and Other, not on a local Count property.
                if (id.Parent is MemberBindingExpressionSyntax ||
                    id.Parent is MemberAccessExpressionSyntax access && access.Name == id && access.Expression is not ThisExpressionSyntax)
                    continue;
                references.Add(id.Identifier.ValueText);
            }
        }

        var computedDeps = new Dictionary<string, HashSet<string>>(StringComparer.Ordinal);
        foreach (var prop in owner.GetMembers().OfType<IPropertySymbol>())
        {
            if (prop.IsStatic || prop.IsIndexer || prop.SetMethod is not null || prop.GetMethod is null) continue;
            if (propSymbols.Any(p => p.Property.Name == prop.Name)) continue;

            var refs = new HashSet<string>(StringComparer.Ordinal);
            foreach (var syntaxRef in prop.DeclaringSyntaxReferences)
            {
                if (syntaxRef.GetSyntax(token) is not PropertyDeclarationSyntax pds) continue;
                SyntaxNode? body = pds.ExpressionBody is not null
                    ? pds.ExpressionBody.Expression
                    : pds.AccessorList?.Accessors.FirstOrDefault(a => a.IsKind(SyntaxKind.GetAccessorDeclaration));
                if (body is null) continue;
                CollectReferences(body, refs);
            }
            if (refs.Count > 0)
                computedDeps[prop.Name] = refs;
        }

        // Also walk CanExecute method bodies so [Command(CanExecute = nameof(CanSaveMethod))] auto-tracks dependencies
        var canExecuteMethodDeps = new Dictionary<string, HashSet<string>>(StringComparer.Ordinal);
        foreach (var cmd in commands)
        {
            if (cmd.Guard is not { } ceMethod) continue;
            var refs = new HashSet<string>(StringComparer.Ordinal);
            foreach (var syntaxRef in ceMethod.DeclaringSyntaxReferences)
            {
                if (syntaxRef.GetSyntax(token) is not MethodDeclarationSyntax mds) continue;
                SyntaxNode? body = (SyntaxNode?)mds.ExpressionBody?.Expression ?? mds.Body;
                if (body is null) continue;
                CollectReferences(body, refs);
            }
            if (refs.Count > 0)
                canExecuteMethodDeps[cmd.PropertyName] = refs;
        }

        // Compute transitive reverse dependencies: sourceProp -> ordered list of computed properties to notify
        Dictionary<string, List<string>> dependents = new(StringComparer.Ordinal);
        foreach (var sourceName in stateFields.Select(s => s.PropertyName).Concat(propSymbols.Select(p => p.Property.Name)))
        {
            var seedNames = new HashSet<string>(StringComparer.Ordinal) { sourceName };
            foreach (var (f, p) in stateFields)
                if (p == sourceName) seedNames.Add(f.Name);

            var visited = new HashSet<string>(StringComparer.Ordinal);
            var ordered = new List<string>();
            var queue = new Queue<string>(seedNames);
            while (queue.Count > 0)
            {
                var current = queue.Dequeue();
                foreach (var kv in computedDeps)
                {
                    if (kv.Value.Contains(current) && visited.Add(kv.Key))
                    {
                        ordered.Add(kv.Key);
                        queue.Enqueue(kv.Key);
                    }
                }
            }
            dependents[sourceName] = ordered;
        }

        // Map each source property -> commands whose CanExecute depends on it (directly, via computed props, or via CanExecute method body)
        Dictionary<string, List<CommandInfo>> dependentCommands = new(StringComparer.Ordinal);
        foreach (var sourceName in dependents.Keys)
        {
            var affected = new HashSet<string>(dependents[sourceName], StringComparer.Ordinal) { sourceName };
            foreach (var (f, p) in stateFields)
                if (p == sourceName) affected.Add(f.Name);
            var cmds = commands.Where(c =>
            {
                if (string.IsNullOrEmpty(c.CanExecuteName)) return false;
                if (affected.Contains(c.CanExecuteName!)) return true;
                if (c.Guard is not null && canExecuteMethodDeps.TryGetValue(c.PropertyName, out var mRefs))
                    return mRefs.Any(r => affected.Contains(r));
                return false;
            }).ToList();
            dependentCommands[sourceName] = cmds;
        }

        var enumerableSymbol = compilation.GetTypeByMetadataName("System.Collections.IEnumerable");
        var notifyCollectionSymbol = compilation.GetTypeByMetadataName("System.Collections.Specialized.INotifyCollectionChanged");
        bool MayNotifyCollection(ITypeSymbol t) =>
            !t.IsValueType && enumerableSymbol is not null &&
            (!t.IsSealed || t.AllInterfaces.Any(i => SymbolEqualityComparer.Default.Equals(i, notifyCollectionSymbol))) &&
            (SymbolEqualityComparer.Default.Equals(t, enumerableSymbol) ||
             t.AllInterfaces.Any(i => SymbolEqualityComparer.Default.Equals(i, enumerableSymbol)));

        var sb = new StringBuilder(1024);
        sb.Append(Header);
        var ns = owner.ContainingNamespace.IsGlobalNamespace
            ? ""
            : owner.ContainingNamespace.ToDisplayString(SymbolDisplayFormat.FullyQualifiedFormat).Substring("global::".Length);
        if (ns.Length != 0) sb.Append("namespace ").Append(ns).Append("\n{\n");

        var typeParams = owner.TypeParameters.Length > 0
            ? "<" + string.Join(", ", owner.TypeParameters.Select(tp => "@" + tp.Name)) + ">"
            : string.Empty;
        var baseClause = !implementsInpc ? " : global::System.ComponentModel.INotifyPropertyChanged" : "";
        sb.Append("partial class @").Append(owner.Name).Append(typeParams).Append(baseClause).Append("\n{\n");

        if (!hasPropertyChangedEvent)
            sb.AppendLine("    public event global::System.ComponentModel.PropertyChangedEventHandler? PropertyChanged;");
        if (!hasOnPropertyChanged)
        {
            sb.Append(owner.IsSealed ? "    private" : "    protected").AppendLine(" void OnPropertyChanged(string? propertyName) =>");
            sb.AppendLine("        PropertyChanged?.Invoke(this, new global::System.ComponentModel.PropertyChangedEventArgs(propertyName));");
        }

        var isFrameworkElement = Inherits(owner, feSymbol);
        var windowSymbol = compilation.GetTypeByMetadataName("System.Windows.Window");
        var contentControlSymbol = compilation.GetTypeByMetadataName("System.Windows.Controls.ContentControl");
        var pageSymbol = compilation.GetTypeByMetadataName("System.Windows.Controls.Page");
        var isWindow = Inherits(owner, windowSymbol);
        var isContentHost = Inherits(owner, contentControlSymbol) || Inherits(owner, pageSymbol);
        var trackedCollections = new List<(string MemberName, string PropKey, string HandlerName, bool IsField)>();
        foreach (var (field, propName) in stateFields)
            if (MayNotifyCollection(field.Type) && (dependents[propName].Count > 0 || dependentCommands[propName].Count > 0))
                trackedCollections.Add((field.Name, propName, "__On" + propName + "CollectionChanged", true));
        foreach (var (prop, _) in propSymbols)
            if (MayNotifyCollection(prop.Type) && (dependents[prop.Name].Count > 0 || dependentCommands[prop.Name].Count > 0))
                trackedCollections.Add((prop.Name, prop.Name, "__On" + prop.Name + "CollectionChanged", false));

        // Auto-wire DataContext on [Component] FrameworkElements without breaking parent [Prop] bindings:
        // - Window: set Window.DataContext = this when unset.
        // - UserControl/ContentControl: set Content.DataContext = this so outer <local:MyControl Prop="{Bind ...}"/>
        //   still evaluates against the parent's inherited DataContext!
        var eventArgsSymbol = compilation.GetTypeByMetadataName("System.EventArgs");
        if (isComponent && isFrameworkElement &&
            !owner.GetMembers("OnInitialized").OfType<IMethodSymbol>().Any(m =>
                !m.IsStatic && m.MethodKind == MethodKind.Ordinary && !m.IsGenericMethod &&
                m.Parameters.Length == 1 && m.Parameters[0].RefKind == RefKind.None &&
                SymbolEqualityComparer.Default.Equals(m.Parameters[0].Type, eventArgsSymbol)))
        {
            sb.AppendLine("    protected override void OnInitialized(global::System.EventArgs e)");
            sb.AppendLine("    {");
            sb.AppendLine("        base.OnInitialized(e);");
            if (isWindow)
            {
                sb.AppendLine("        if (ReadLocalValue(global::System.Windows.FrameworkElement.DataContextProperty) == global::System.Windows.DependencyProperty.UnsetValue) DataContext = this;");
            }
            else if (isContentHost)
            {
                sb.AppendLine("        if (Content is global::System.Windows.FrameworkElement __rc && __rc.ReadLocalValue(global::System.Windows.FrameworkElement.DataContextProperty) == global::System.Windows.DependencyProperty.UnsetValue) __rc.DataContext = this;");
            }
            else
            {
                sb.AppendLine("        if (DataContext is null) DataContext = this;");
            }
            if (trackedCollections.Count > 0)
                sb.AppendLine("        __EnsureReactiveSourceHook();");
            sb.AppendLine("    }");
        }
        if (isFrameworkElement && trackedCollections.Count > 0)
        {
            sb.AppendLine("    private bool __reactiveSourceHooked;");
            sb.AppendLine("    private bool __reactiveDetached;");
            sb.AppendLine("    private void __EnsureReactiveSourceHook()");
            sb.AppendLine("    {");
            sb.AppendLine("        if (__reactiveSourceHooked) return;");
            sb.AppendLine("        __reactiveSourceHooked = true;");
            sb.AppendLine("        global::System.Windows.PresentationSource.AddSourceChangedHandler(this, __OnReactiveSourceChanged);");
            sb.AppendLine("    }");
            sb.AppendLine("    private void __OnReactiveSourceChanged(object? sender, global::System.Windows.SourceChangedEventArgs e)");
            sb.AppendLine("    {");
            sb.AppendLine("        __reactiveDetached = e.NewSource is null;");
            sb.AppendLine("        if (__reactiveDetached)");
            sb.AppendLine("        {");
            foreach (var tc in trackedCollections)
                sb.Append("            if (this.@").Append(tc.MemberName).Append(" is global::System.Collections.Specialized.INotifyCollectionChanged __dc_").Append(tc.MemberName)
                    .Append(") __dc_").Append(tc.MemberName).Append(".CollectionChanged -= ").Append(tc.HandlerName).AppendLine(";");
            sb.AppendLine("        }");
            sb.AppendLine("        else");
            sb.AppendLine("        {");
            var reattachNotifiedProps = new HashSet<string>(StringComparer.Ordinal);
            var reattachNotifiedCmds = new HashSet<string>(StringComparer.Ordinal);
            foreach (var tc in trackedCollections)
            {
                // A first getter after attachment must not subscribe for a second time.
                if (tc.IsField)
                    sb.Append("            __colInit_").Append(tc.PropKey).AppendLine(" = true;");
                sb.Append("            if (this.@").Append(tc.MemberName).Append(" is global::System.Collections.Specialized.INotifyCollectionChanged __rc_").Append(tc.MemberName)
                    .Append(") { __rc_").Append(tc.MemberName).Append(".CollectionChanged -= ").Append(tc.HandlerName)
                    .Append("; __rc_").Append(tc.MemberName).Append(".CollectionChanged += ").Append(tc.HandlerName).AppendLine("; }");
                foreach (var dep in dependents[tc.PropKey])
                    if (reattachNotifiedProps.Add(dep))
                        sb.Append("            OnPropertyChanged(nameof(@").Append(dep).AppendLine("));");
                foreach (var cmd in dependentCommands[tc.PropKey])
                    if (reattachNotifiedCmds.Add(cmd.PropertyName))
                        sb.Append("            __cmd_").Append(cmd.PropertyName).AppendLine("?.RaiseCanExecuteChanged();");
            }
            sb.AppendLine("        }");
            sb.AppendLine("    }");
        }

        // Emit [Observable] / [State] properties
        foreach (var (field, propName) in stateFields)
        {
            var typeName = field.Type.ToDisplayString(Signature);
            var deps = dependents[propName];
            var cmds = dependentCommands[propName];
            var trackCollection = MayNotifyCollection(field.Type) && (deps.Count > 0 || cmds.Count > 0);
            if (trackCollection)
                sb.Append("    private bool __colInit_").Append(propName).AppendLine(";");
            sb.Append("    public ").Append(typeName).Append(" @").Append(propName).AppendLine();
            sb.AppendLine("    {");
            if (trackCollection)
            {
                sb.AppendLine("        get");
                sb.AppendLine("        {");
                sb.Append("            if (!__colInit_").Append(propName).AppendLine(")");
                sb.AppendLine("            {");
                sb.Append("                __colInit_").Append(propName).AppendLine(" = true;");
                sb.Append("                if (").Append(isFrameworkElement ? "!__reactiveDetached && " : "").Append("this.@").Append(field.Name).Append(" is global::System.Collections.Specialized.INotifyCollectionChanged __initCol) __initCol.CollectionChanged += __On").Append(propName).AppendLine("CollectionChanged;");
                if (isFrameworkElement)
                    sb.AppendLine("                __EnsureReactiveSourceHook();");
                sb.AppendLine("            }");
                sb.Append("            return this.@").Append(field.Name).AppendLine(";");
                sb.AppendLine("        }");
            }
            else
            {
                sb.Append("        get => this.@").Append(field.Name).AppendLine(";");
            }
            sb.AppendLine("        set");
            sb.AppendLine("        {");
            sb.Append("            if (global::System.Collections.Generic.EqualityComparer<").Append(typeName)
                .Append(">.Default.Equals(this.@").Append(field.Name).AppendLine(", value)) return;");
            if (trackCollection)
            {
                sb.Append("            if (__colInit_").Append(propName).Append(" && this.@").Append(field.Name).Append(" is global::System.Collections.Specialized.INotifyCollectionChanged __oldCol) __oldCol.CollectionChanged -= __On").Append(propName).AppendLine("CollectionChanged;");
                sb.Append("            __colInit_").Append(propName).AppendLine(" = true;");
            }
            sb.Append("            On").Append(propName).AppendLine("Changing(value);");
            sb.Append("            this.@").Append(field.Name).AppendLine(" = value;");
            if (trackCollection)
            {
                sb.Append("            if (").Append(isFrameworkElement ? "!__reactiveDetached && " : "").Append("value is global::System.Collections.Specialized.INotifyCollectionChanged __newCol) __newCol.CollectionChanged += __On").Append(propName).AppendLine("CollectionChanged;");
                if (isFrameworkElement)
                    sb.AppendLine("            __EnsureReactiveSourceHook();");
            }
            sb.Append("            On").Append(propName).AppendLine("Changed(value);");
            sb.Append("            OnPropertyChanged(nameof(@").Append(propName).AppendLine("));");
            foreach (var dep in deps)
                sb.Append("            OnPropertyChanged(nameof(@").Append(dep).AppendLine("));");
            foreach (var cmd in cmds)
                sb.Append("            __cmd_").Append(cmd.PropertyName).AppendLine("?.RaiseCanExecuteChanged();");
            sb.AppendLine("        }");
            sb.AppendLine("    }");
            sb.Append("    partial void On").Append(propName).Append("Changing(").Append(typeName).AppendLine(" value);");
            sb.Append("    partial void On").Append(propName).Append("Changed(").Append(typeName).AppendLine(" value);");
            if (trackCollection)
            {
                sb.Append("    private void __On").Append(propName).AppendLine("CollectionChanged(object? sender, global::System.Collections.Specialized.NotifyCollectionChangedEventArgs e)");
                sb.AppendLine("    {");
                foreach (var dep in deps)
                    sb.Append("        OnPropertyChanged(nameof(@").Append(dep).AppendLine("));");
                foreach (var cmd in cmds)
                    sb.Append("        __cmd_").Append(cmd.PropertyName).AppendLine("?.RaiseCanExecuteChanged();");
                sb.AppendLine("    }");
            }
        }

        // Emit [Prop] DependencyProperties that also notify computed properties
        foreach (var (prop, attr) in propSymbols)
        {
            var typeName = prop.Type.ToDisplayString(Signature);
            var deps = dependents[prop.Name];
            var cmds = dependentCommands[prop.Name];
            var trackCollection = MayNotifyCollection(prop.Type) && (deps.Count > 0 || cmds.Count > 0);
            var defaultExpr = $"default({typeName})";
            var positional = attr.ConstructorArguments.Length == 1;
            var named = attr.NamedArguments.FirstOrDefault(kv => kv.Key == "Default");
            if (positional || named.Key is not null)
            {
                var value = positional ? attr.ConstructorArguments[0] : named.Value;
                // Use the same typed conversion as [DependencyProperty]. WPF checks the boxed type.
                var expression = DefaultConstant(compilation, prop.Type, value);
                if (positional && named.Key is not null || expression is null)
                    output.ReportDiagnostic(Diagnostic.Create(ReactiveRule, prop.Locations.FirstOrDefault() ?? Location.None,
                        $"[Prop] on '{prop.Name}' requires a single default compatible with {typeName}."));
                else
                    defaultExpr = expression;
            }
            var twoWay = attr.NamedArguments.Any(kv => kv.Key == "TwoWay" && kv.Value.Value is true);

            var metadataExpr = twoWay
                ? $"new global::System.Windows.FrameworkPropertyMetadata({defaultExpr}, global::System.Windows.FrameworkPropertyMetadataOptions.BindsTwoWayByDefault, __On{prop.Name}PropChanged)"
                : $"new global::System.Windows.PropertyMetadata({defaultExpr}, __On{prop.Name}PropChanged)";

            var dpTypeName = TypeName(prop.Type);
            sb.Append("    public static readonly global::System.Windows.DependencyProperty @").Append(prop.Name).AppendLine("Property =");
            sb.Append("        global::System.Windows.DependencyProperty.Register(nameof(@").Append(prop.Name).Append("), typeof(")
                .Append(dpTypeName).Append("), typeof(@").Append(owner.Name).Append(typeParams).Append("), ").Append(metadataExpr).AppendLine(");");
            sb.Append("    public partial ").Append(typeName).Append(" @").Append(prop.Name).AppendLine();
            sb.AppendLine("    {");
            sb.Append("        get => (").Append(typeName).Append(")GetValue(@").Append(prop.Name).AppendLine("Property);");
            sb.Append("        set => SetValue(@").Append(prop.Name).AppendLine("Property, value);");
            sb.AppendLine("    }");
            sb.Append("    private static void __On").Append(prop.Name)
                .AppendLine("PropChanged(global::System.Windows.DependencyObject d, global::System.Windows.DependencyPropertyChangedEventArgs e)");
            sb.AppendLine("    {");
            sb.Append("        if (d is not @").Append(owner.Name).Append(typeParams).AppendLine(" owner) return;");
            if (trackCollection)
            {
                sb.Append("        if (e.OldValue is global::System.Collections.Specialized.INotifyCollectionChanged __oldCol) __oldCol.CollectionChanged -= owner.__On").Append(prop.Name).AppendLine("CollectionChanged;");
                sb.Append("        if (").Append(isFrameworkElement ? "!owner.__reactiveDetached && " : "").Append("e.NewValue is global::System.Collections.Specialized.INotifyCollectionChanged __newCol) __newCol.CollectionChanged += owner.__On").Append(prop.Name).AppendLine("CollectionChanged;");
                if (isFrameworkElement)
                    sb.AppendLine("        owner.__EnsureReactiveSourceHook();");
            }
            sb.Append("        owner.On").Append(prop.Name).Append("Changed((").Append(typeName).AppendLine(")e.NewValue);");
            sb.Append("        owner.OnPropertyChanged(nameof(@").Append(prop.Name).AppendLine("));");
            foreach (var dep in deps)
                sb.Append("        owner.OnPropertyChanged(nameof(@").Append(dep).AppendLine("));");
            foreach (var cmd in cmds)
                sb.Append("        owner.__cmd_").Append(cmd.PropertyName).AppendLine("?.RaiseCanExecuteChanged();");
            sb.AppendLine("    }");
            sb.Append("    partial void On").Append(prop.Name).Append("Changed(").Append(typeName).AppendLine(" value);");
            if (trackCollection)
            {
                sb.Append("    private void __On").Append(prop.Name).AppendLine("CollectionChanged(object? sender, global::System.Collections.Specialized.NotifyCollectionChangedEventArgs e)");
                sb.AppendLine("    {");
                foreach (var dep in deps)
                    sb.Append("        OnPropertyChanged(nameof(@").Append(dep).AppendLine("));");
                foreach (var cmd in cmds)
                    sb.Append("        __cmd_").Append(cmd.PropertyName).AppendLine("?.RaiseCanExecuteChanged();");
                sb.AppendLine("    }");
            }
        }

        // Emit [Command] properties and lightweight zero-dependency ICommand implementation
        if (commands.Count > 0)
        {
            foreach (var cmd in commands)
            {
                var fieldName = "__cmd_" + cmd.PropertyName;
                sb.Append("    private __TxCommand? ").Append(fieldName).AppendLine(";");
                sb.Append("    public global::System.Windows.Input.ICommand @").Append(cmd.PropertyName).Append(" => ").Append(fieldName).Append(" ??= new __TxCommand(");
                // Reject incompatible WPF parameters in CanExecute rather than calling the
                // command with a fabricated default. Execute checks the same predicate.
                var argument = "";
                string? condition = null;
                if (cmd.Method.Parameters.Length == 1)
                {
                    var type = cmd.Method.Parameters[0].Type;
                    var pattern = type.TypeKind == TypeKind.Dynamic ? "object" : TypeName(UnderlyingType(type));
                    argument = $"({type.ToDisplayString(Signature)})__p!";
                    condition = type switch
                    {
                        ITypeParameterSymbol { IsValueType: false, NullableAnnotation: not NullableAnnotation.NotAnnotated } =>
                            $"(__p is {pattern} || (__p is null && default({pattern}) is null))",
                        _ when type.IsReferenceType && type.NullableAnnotation != NullableAnnotation.NotAnnotated ||
                            type.OriginalDefinition.SpecialType == SpecialType.System_Nullable_T =>
                            $"(__p is null || __p is {pattern})",
                        _ => $"__p is {pattern}"
                    };
                }
                if (cmd.IsAsync) sb.Append("null, ");
                sb.Append("__p => this.@").Append(cmd.Method.Name).Append('(').Append(argument).Append(')');
                if (!cmd.IsAsync) sb.Append(", null");
                if (!string.IsNullOrEmpty(cmd.CanExecuteName))
                {
                    var check = "this.@" + cmd.CanExecuteName;
                    if (cmd.Guard is not null)
                        check += "(" + (cmd.Guard.Parameters.Length == 1 ? argument : "") + ")";
                    condition = condition is null ? check : condition + " && " + check;
                }
                sb.Append(condition is null ? ", null" : ", __p => " + condition);
                sb.Append(", ").Append(cmd.AllowConcurrent ? "true" : "false").AppendLine(");");
            }

            sb.AppendLine("""
    private sealed class __TxCommand : global::System.Windows.Input.ICommand
    {
        private readonly global::System.Action<object?>? _sync;
        private readonly global::System.Func<object?, global::System.Threading.Tasks.Task>? _async;
        private readonly global::System.Func<object?, bool>? _canExecute;
        private readonly bool _allowConcurrent;
        private bool _isRunning;

        public __TxCommand(global::System.Action<object?>? sync, global::System.Func<object?, global::System.Threading.Tasks.Task>? asyncExec,
            global::System.Func<object?, bool>? canExecute, bool allowConcurrent)
        {
            _sync = sync;
            _async = asyncExec;
            _canExecute = canExecute;
            _allowConcurrent = allowConcurrent;
        }

        public event global::System.EventHandler? CanExecuteChanged;
        public void RaiseCanExecuteChanged() => CanExecuteChanged?.Invoke(this, global::System.EventArgs.Empty);

        public bool CanExecute(object? parameter) =>
            (_allowConcurrent || !_isRunning) && (_canExecute is null || _canExecute(parameter));

        public void Execute(object? parameter)
        {
            if (!CanExecute(parameter)) return;
            if (_sync is not null)
            {
                _sync(parameter);
                return;
            }
            if (_async is not null) ExecuteAsync(parameter, _async);
        }

        private async void ExecuteAsync(object? parameter, global::System.Func<object?, global::System.Threading.Tasks.Task> execute)
        {
            _isRunning = true;
            RaiseCanExecuteChanged();
            try { await execute(parameter); }
            finally
            {
                _isRunning = false;
                RaiseCanExecuteChanged();
            }
        }
    }
""");
        }

        sb.AppendLine("}");
        if (ns.Length != 0) sb.AppendLine("}");

        var safeHint = owner.ToDisplayString()
            .Replace('<', '_').Replace('>', '_').Replace(',', '_').Replace(" ", string.Empty);
        output.AddSource("TypedXaml.Reactive." + safeHint + ".g.cs", SourceText.From(sb.ToString(), Encoding.UTF8));
    }

    private sealed class CommandInfo(
        IMethodSymbol method,
        string propertyName,
        bool isAsync,
        string? canExecuteName,
        IMethodSymbol? guard,
        bool allowConcurrent)
    {
        public IMethodSymbol Method { get; } = method;
        public string PropertyName { get; } = propertyName;
        public bool IsAsync { get; } = isAsync;
        public string? CanExecuteName { get; } = canExecuteName;
        public IMethodSymbol? Guard { get; } = guard;
        public bool AllowConcurrent { get; } = allowConcurrent;
    }

    private static bool IsPartialClass(INamedTypeSymbol owner) =>
        owner.DeclaringSyntaxReferences.Any(r => r.GetSyntax() is ClassDeclarationSyntax c &&
            c.Modifiers.Any(m => m.IsKind(SyntaxKind.PartialKeyword)));

    private static bool IsPartialProperty(IPropertySymbol prop, System.Threading.CancellationToken token) =>
        prop.DeclaringSyntaxReferences.Any(r => r.GetSyntax(token) is PropertyDeclarationSyntax p &&
            p.Modifiers.Any(m => m.IsKind(SyntaxKind.PartialKeyword)));

    private static bool HasMemberInHierarchy(INamedTypeSymbol type, string name)
    {
        for (var cur = type; cur is not null; cur = cur.BaseType)
            if (cur.GetMembers(name).Length > 0) return true;
        return false;
    }

    private static bool HasAccessibleOnPropertyChanged(INamedTypeSymbol type, Compilation compilation)
    {
        for (var cur = type; cur is not null; cur = cur.BaseType)
        {
            var isSelf = SymbolEqualityComparer.Default.Equals(cur, type);
            var sameAssembly = SymbolEqualityComparer.Default.Equals(cur.ContainingAssembly, compilation.Assembly);
            foreach (var m in cur.GetMembers("OnPropertyChanged").OfType<IMethodSymbol>())
            {
                if (m.IsStatic || m.MethodKind != MethodKind.Ordinary || m.IsGenericMethod ||
                    m.Parameters.Length != 1 || m.Parameters[0].RefKind != RefKind.None ||
                    m.Parameters[0].Type.SpecialType != SpecialType.System_String)
                    continue;
                if (isSelf) return true;
                if (m.DeclaredAccessibility is Accessibility.Public or Accessibility.Protected or Accessibility.ProtectedOrInternal)
                    return true;
                if (sameAssembly && m.DeclaredAccessibility is Accessibility.Internal or Accessibility.ProtectedAndInternal)
                    return true;
            }
        }
        return false;
    }

    private static string DerivePropertyName(string fieldName)
    {
        var s = fieldName;
        if (s.StartsWith("m_", StringComparison.Ordinal)) s = s.Substring(2);
        else if (s.StartsWith("s_", StringComparison.Ordinal)) s = s.Substring(2);
        else s = s.TrimStart('_');
        if (s.Length == 0) return string.Empty;
        return char.ToUpperInvariant(s[0]) + s.Substring(1);
    }
}
