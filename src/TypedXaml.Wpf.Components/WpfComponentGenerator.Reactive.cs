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
    private static void EmitReactiveComponent(SourceProductionContext output, Compilation compilation, INamedTypeSymbol owner)
    {
        var token = output.CancellationToken;
        if (owner.ContainingType is not null)
        {
            output.ReportDiagnostic(Diagnostic.Create(ReactiveRule, owner.Locations.FirstOrDefault() ?? Location.None,
                $"Nested class '{owner.Name}' is not supported for [Component], [Observable], [State], [Prop], or [Command]; declare it at namespace scope."));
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

        var implementsInpc = inpcSymbol is not null && (
            SymbolEqualityComparer.Default.Equals(owner, inpcSymbol) ||
            owner.AllInterfaces.Any(i => SymbolEqualityComparer.Default.Equals(i, inpcSymbol)));
        var hasPropertyChangedEvent = HasMemberInHierarchy(owner, "PropertyChanged");
        var hasOwnPropertyChangedEvent = owner.GetMembers("PropertyChanged").Length > 0;
        var hasOnPropertyChanged = HasAccessibleOnPropertyChanged(owner, compilation);
        if (hasPropertyChangedEvent && !hasOwnPropertyChangedEvent && !hasOnPropertyChanged)
        {
            output.ReportDiagnostic(Diagnostic.Create(ReactiveRule, owner.Locations.FirstOrDefault() ?? Location.None,
                $"Base type of '{owner.Name}' declares 'PropertyChanged' without an accessible 'OnPropertyChanged(string?)' method."));
            return;
        }

        // Collect [Observable] / [State] fields
        var stateFields = new List<(IFieldSymbol Field, string PropertyName)>();
        var fieldToProp = new Dictionary<string, string>(StringComparer.Ordinal);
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
            if (!seenStateProps.Add(propName))
            {
                output.ReportDiagnostic(Diagnostic.Create(ReactiveRule, field.Locations.FirstOrDefault() ?? Location.None,
                    $"Duplicate generated reactive property '{propName}' from field '{field.Name}'."));
                continue;
            }
            stateFields.Add((field, propName));
            fieldToProp[field.Name] = propName;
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
            if (!IsPartialProperty(prop, token))
            {
                output.ReportDiagnostic(Diagnostic.Create(ReactiveRule, prop.Locations.FirstOrDefault() ?? Location.None,
                    $"[Prop] on '{prop.Name}' must be declared as a partial property."));
                continue;
            }
            if (!Inherits(owner, dpObjectSymbol))
            {
                output.ReportDiagnostic(Diagnostic.Create(ReactiveRule, prop.Locations.FirstOrDefault() ?? Location.None,
                    $"[Prop] on '{prop.Name}' requires a DependencyObject owner."));
                continue;
            }
            propSymbols.Add((prop, attr));
        }

        // Collect [Command] methods
        var taskSymbol = compilation.GetTypeByMetadataName("System.Threading.Tasks.Task");
        var commands = new List<CommandInfo>();
        var seenCommandProps = new HashSet<string>(StringComparer.Ordinal);
        foreach (var method in owner.GetMembers().OfType<IMethodSymbol>())
        {
            if (method.IsStatic || method.MethodKind != MethodKind.Ordinary) continue;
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
            if (method.Parameters.Length > 1)
            {
                output.ReportDiagnostic(Diagnostic.Create(ReactiveRule, method.Locations.FirstOrDefault() ?? Location.None,
                    $"[Command] method '{method.Name}' can accept at most one parameter."));
                continue;
            }
            var baseName = method.Name.EndsWith("Async", StringComparison.Ordinal) && method.Name.Length > 5
                ? method.Name.Substring(0, method.Name.Length - 5)
                : method.Name;
            var cmdPropName = baseName + "Command";
            if (!seenCommandProps.Add(cmdPropName))
            {
                output.ReportDiagnostic(Diagnostic.Create(ReactiveRule, method.Locations.FirstOrDefault() ?? Location.None,
                    $"Duplicate generated command property '{cmdPropName}' from method '{method.Name}'."));
                continue;
            }
            string? canExecuteName = attr.NamedArguments.FirstOrDefault(kv => kv.Key == "CanExecute").Value.Value as string;
            var allowConcurrent = attr.NamedArguments.Any(kv => kv.Key == "AllowConcurrentExecutions" && kv.Value.Value is true);
            var canExecuteIsMethod = false;
            var canExecuteTakesParam = false;
            if (!string.IsNullOrEmpty(canExecuteName))
            {
                var ceMethod = owner.GetMembers(canExecuteName!).OfType<IMethodSymbol>()
                    .FirstOrDefault(m => !m.IsStatic && m.ReturnType.SpecialType == SpecialType.System_Boolean && m.Parameters.Length <= 1);
                if (ceMethod is not null)
                {
                    canExecuteIsMethod = true;
                    canExecuteTakesParam = ceMethod.Parameters.Length == 1;
                }
                else
                {
                    var ceProp = owner.GetMembers(canExecuteName!).OfType<IPropertySymbol>()
                        .FirstOrDefault(p => !p.IsStatic && p.GetMethod is not null && p.Type.SpecialType == SpecialType.System_Boolean);
                    var ceGenerated = stateFields.Any(s => s.PropertyName == canExecuteName && s.Field.Type.SpecialType == SpecialType.System_Boolean);
                    if (ceProp is null && !ceGenerated)
                    {
                        output.ReportDiagnostic(Diagnostic.Create(ReactiveRule, method.Locations.FirstOrDefault() ?? Location.None,
                            $"CanExecute member '{canExecuteName}' on [Command] '{method.Name}' must be a boolean property or method on '{owner.Name}'."));
                        continue;
                    }
                }
            }
            commands.Add(new CommandInfo(method, cmdPropName, isAsync, canExecuteName, canExecuteIsMethod, canExecuteTakesParam, allowConcurrent));
        }

        // Build static dependency graph for get-only / expression-bodied computed properties
        var knownSources = new HashSet<string>(StringComparer.Ordinal);
        foreach (var (f, p) in stateFields) { knownSources.Add(f.Name); knownSources.Add(p); }
        foreach (var (p, _) in propSymbols) knownSources.Add(p.Name);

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
                foreach (var id in body.DescendantNodesAndSelf().OfType<IdentifierNameSyntax>())
                    refs.Add(id.Identifier.ValueText);
            }
            if (refs.Count > 0)
                computedDeps[prop.Name] = refs;
        }

        // Also walk CanExecute method bodies so [Command(CanExecute = nameof(CanSaveMethod))] auto-tracks dependencies
        var canExecuteMethodDeps = new Dictionary<string, HashSet<string>>(StringComparer.Ordinal);
        foreach (var cmd in commands)
        {
            if (!cmd.CanExecuteIsMethod || string.IsNullOrEmpty(cmd.CanExecuteName)) continue;
            if (canExecuteMethodDeps.ContainsKey(cmd.CanExecuteName!)) continue;
            var ceMethod = owner.GetMembers(cmd.CanExecuteName!).OfType<IMethodSymbol>()
                .FirstOrDefault(m => !m.IsStatic && m.ReturnType.SpecialType == SpecialType.System_Boolean && m.Parameters.Length <= 1);
            if (ceMethod is null) continue;
            var refs = new HashSet<string>(StringComparer.Ordinal);
            foreach (var syntaxRef in ceMethod.DeclaringSyntaxReferences)
            {
                if (syntaxRef.GetSyntax(token) is not MethodDeclarationSyntax mds) continue;
                SyntaxNode? body = (SyntaxNode?)mds.ExpressionBody?.Expression ?? mds.Body;
                if (body is null) continue;
                foreach (var id in body.DescendantNodesAndSelf().OfType<IdentifierNameSyntax>())
                    refs.Add(id.Identifier.ValueText);
            }
            if (refs.Count > 0)
                canExecuteMethodDeps[cmd.CanExecuteName!] = refs;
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
                if (c.CanExecuteIsMethod && canExecuteMethodDeps.TryGetValue(c.CanExecuteName!, out var mRefs))
                    return mRefs.Any(r => affected.Contains(r));
                return false;
            }).ToList();
            dependentCommands[sourceName] = cmds;
        }

        var enumerableSymbol = compilation.GetTypeByMetadataName("System.Collections.IEnumerable");
        bool MayNotifyCollection(ITypeSymbol t) =>
            t.SpecialType != SpecialType.System_String && !t.IsValueType && enumerableSymbol is not null &&
            (SymbolEqualityComparer.Default.Equals(t, enumerableSymbol) ||
             t.AllInterfaces.Any(i => SymbolEqualityComparer.Default.Equals(i, enumerableSymbol)));

        var sb = new StringBuilder(1024);
        sb.Append(Header);
        var ns = owner.ContainingNamespace.IsGlobalNamespace ? "" : owner.ContainingNamespace.ToDisplayString();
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
            sb.AppendLine("    protected void OnPropertyChanged(string? propertyName) =>");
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
        if (isComponent && isFrameworkElement &&
            !owner.GetMembers("OnInitialized").OfType<IMethodSymbol>().Any(m => !m.IsStatic && m.Parameters.Length == 1))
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
            sb.AppendLine("    private void __EnsureReactiveSourceHook()");
            sb.AppendLine("    {");
            sb.AppendLine("        if (__reactiveSourceHooked) return;");
            sb.AppendLine("        __reactiveSourceHooked = true;");
            sb.AppendLine("        global::System.Windows.PresentationSource.AddSourceChangedHandler(this, __OnReactiveSourceChanged);");
            sb.AppendLine("    }");
            sb.AppendLine("    private void __OnReactiveSourceChanged(object? sender, global::System.Windows.SourceChangedEventArgs e)");
            sb.AppendLine("    {");
            sb.AppendLine("        if (e.NewSource is null)");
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
            var typeName = TypeName(field.Type);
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
                sb.Append("                if (this.@").Append(field.Name).Append(" is global::System.Collections.Specialized.INotifyCollectionChanged __initCol) __initCol.CollectionChanged += __On").Append(propName).AppendLine("CollectionChanged;");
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
                sb.Append("            if (value is global::System.Collections.Specialized.INotifyCollectionChanged __newCol) __newCol.CollectionChanged += __On").Append(propName).AppendLine("CollectionChanged;");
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
            var typeName = TypeName(prop.Type);
            var deps = dependents[prop.Name];
            var cmds = dependentCommands[prop.Name];
            var trackCollection = MayNotifyCollection(prop.Type) && (deps.Count > 0 || cmds.Count > 0);
            var defaultExpr = $"default({typeName})";
            if (attr.ConstructorArguments.Length == 1 && !attr.ConstructorArguments[0].IsNull)
                defaultExpr = FormatTypedConstant(attr.ConstructorArguments[0]);
            else if (attr.NamedArguments.FirstOrDefault(kv => kv.Key == "Default") is { Key: "Default", Value.IsNull: false } namedDefault)
                defaultExpr = FormatTypedConstant(namedDefault.Value);
            var twoWay = attr.NamedArguments.Any(kv => kv.Key == "TwoWay" && kv.Value.Value is true);

            var metadataExpr = twoWay
                ? $"new global::System.Windows.FrameworkPropertyMetadata({defaultExpr}, global::System.Windows.FrameworkPropertyMetadataOptions.BindsTwoWayByDefault, __On{prop.Name}PropChanged)"
                : $"new global::System.Windows.PropertyMetadata({defaultExpr}, __On{prop.Name}PropChanged)";

            var dpTypeName = prop.Type.IsValueType ? typeName : typeName.TrimEnd('?');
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
                sb.Append("        if (e.NewValue is global::System.Collections.Specialized.INotifyCollectionChanged __newCol) __newCol.CollectionChanged += owner.__On").Append(prop.Name).AppendLine("CollectionChanged;");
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
                if (cmd.IsAsync)
                {
                    if (cmd.Method.Parameters.Length == 0)
                        sb.Append("null, _ => this.@").Append(cmd.Method.Name).Append("()");
                    else
                    {
                        var pType = TypeName(cmd.Method.Parameters[0].Type);
                        sb.Append("null, __p => this.@").Append(cmd.Method.Name).Append("(__p is ").Append(pType.TrimEnd('?')).Append(" __v ? (").Append(pType).Append(")__v : default(").Append(pType).Append(")!)");
                    }
                }
                else
                {
                    if (cmd.Method.Parameters.Length == 0)
                        sb.Append("_ => this.@").Append(cmd.Method.Name).Append("(), null");
                    else
                    {
                        var pType = TypeName(cmd.Method.Parameters[0].Type);
                        sb.Append("__p => this.@").Append(cmd.Method.Name).Append("(__p is ").Append(pType.TrimEnd('?')).Append(" __v ? (").Append(pType).Append(")__v : default(").Append(pType).Append(")!), null");
                    }
                }
                if (string.IsNullOrEmpty(cmd.CanExecuteName))
                {
                    sb.Append(", null");
                }
                else if (cmd.CanExecuteIsMethod)
                {
                    if (cmd.CanExecuteTakesParam && cmd.Method.Parameters.Length == 1)
                    {
                        var pType = TypeName(cmd.Method.Parameters[0].Type);
                        sb.Append(", __p => this.@").Append(cmd.CanExecuteName).Append("(__p is ").Append(pType.TrimEnd('?')).Append(" __v ? (").Append(pType).Append(")__v : default(").Append(pType).Append(")!)");
                    }
                    else
                    {
                        sb.Append(", _ => this.@").Append(cmd.CanExecuteName).Append("()");
                    }
                }
                else
                {
                    sb.Append(", _ => this.@").Append(cmd.CanExecuteName);
                }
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

        public async void Execute(object? parameter)
        {
            if (!CanExecute(parameter)) return;
            if (_sync is not null)
            {
                _sync(parameter);
                return;
            }
            if (_async is null) return;
            _isRunning = true;
            RaiseCanExecuteChanged();
            try { await _async(parameter); }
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
        bool canExecuteIsMethod,
        bool canExecuteTakesParam,
        bool allowConcurrent)
    {
        public IMethodSymbol Method { get; } = method;
        public string PropertyName { get; } = propertyName;
        public bool IsAsync { get; } = isAsync;
        public string? CanExecuteName { get; } = canExecuteName;
        public bool CanExecuteIsMethod { get; } = canExecuteIsMethod;
        public bool CanExecuteTakesParam { get; } = canExecuteTakesParam;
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
                if (m.IsStatic || m.Parameters.Length != 1 || m.Parameters[0].Type.SpecialType != SpecialType.System_String)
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

    private static string FormatTypedConstant(TypedConstant constant) => constant.Kind switch
    {
        TypedConstantKind.Primitive when constant.Value is string text => SymbolDisplay.FormatLiteral(text, true),
        TypedConstantKind.Primitive when constant.Value is bool b => b ? "true" : "false",
        TypedConstantKind.Primitive when constant.Value is char c => SymbolDisplay.FormatLiteral(c, true),
        TypedConstantKind.Primitive when constant.Value is float f => float.IsNaN(f) ? "float.NaN"
            : float.IsPositiveInfinity(f) ? "float.PositiveInfinity"
            : float.IsNegativeInfinity(f) ? "float.NegativeInfinity"
            : f.ToString("R", System.Globalization.CultureInfo.InvariantCulture) + "f",
        TypedConstantKind.Primitive when constant.Value is double d => double.IsNaN(d) ? "double.NaN"
            : double.IsPositiveInfinity(d) ? "double.PositiveInfinity"
            : double.IsNegativeInfinity(d) ? "double.NegativeInfinity"
            : d.ToString("R", System.Globalization.CultureInfo.InvariantCulture) + "d",
        TypedConstantKind.Primitive when constant.Value is decimal m => m.ToString(System.Globalization.CultureInfo.InvariantCulture) + "m",
        TypedConstantKind.Primitive when constant.Value is long l => l.ToString(System.Globalization.CultureInfo.InvariantCulture) + "L",
        TypedConstantKind.Primitive when constant.Value is ulong ul => ul.ToString(System.Globalization.CultureInfo.InvariantCulture) + "UL",
        TypedConstantKind.Primitive when constant.Value is uint ui => ui.ToString(System.Globalization.CultureInfo.InvariantCulture) + "U",
        TypedConstantKind.Primitive when constant.Value is byte by => "(byte)" + by.ToString(System.Globalization.CultureInfo.InvariantCulture),
        TypedConstantKind.Primitive when constant.Value is sbyte sb => "(sbyte)" + sb.ToString(System.Globalization.CultureInfo.InvariantCulture),
        TypedConstantKind.Primitive when constant.Value is short sh => "(short)" + sh.ToString(System.Globalization.CultureInfo.InvariantCulture),
        TypedConstantKind.Primitive when constant.Value is ushort ush => "(ushort)" + ush.ToString(System.Globalization.CultureInfo.InvariantCulture),
        TypedConstantKind.Primitive when constant.Value is not null => Convert.ToString(constant.Value, System.Globalization.CultureInfo.InvariantCulture)!,
        TypedConstantKind.Enum when constant.Type is not null => $"({TypeName(constant.Type)}){Convert.ToString(constant.Value, System.Globalization.CultureInfo.InvariantCulture)}",
        _ => "default!"
    };
}
