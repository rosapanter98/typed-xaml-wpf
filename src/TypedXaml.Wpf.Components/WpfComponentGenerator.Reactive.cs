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
    // One helper per compilation. Let WPF purge abandoned subscriptions, but forward
    // each notification directly since an individual link has only one recipient.
    private const string WeakCollectionSource = Header + """
        namespace TypedXaml.Wpf
        {
            using global::System;
            using global::System.Collections.Specialized;
            using global::System.Windows;

            internal sealed class __TxWeakCollection
            {
                private readonly Relay relay;
                private readonly EventHandler<NotifyCollectionChangedEventArgs> handler;

                internal __TxWeakCollection(EventHandler<NotifyCollectionChangedEventArgs> handler)
                {
                    this.handler = handler;
                    relay = new Relay(this);
                    Cleanup.Current.Add(relay, handler);
                }

                internal void SetSource(INotifyCollectionChanged? source) => relay.SetSource(source);

                private sealed class Relay
                {
                    private INotifyCollectionChanged? source;
                    private readonly NotifyCollectionChangedEventHandler forward;
                    private readonly WeakReference<__TxWeakCollection> target;

                    internal Relay(__TxWeakCollection owner)
                    {
                        target = new WeakReference<__TxWeakCollection>(owner);
                        forward = Forward;
                    }

                    internal void SetSource(INotifyCollectionChanged? next)
                    {
                        if (source != null) source.CollectionChanged -= forward;
                        source = next;
                        if (next != null) next.CollectionChanged += forward;
                    }

                    private void Forward(object? sender, NotifyCollectionChangedEventArgs args)
                    {
                        if (source == null) return;
                        if (target.TryGetTarget(out var recipient)) recipient.handler(sender, args);
                        else SetSource(null);
                    }
                }

                private sealed class Cleanup : WeakEventManager
                {
                    internal static Cleanup Current
                    {
                        get
                        {
                            if (GetCurrentManager(typeof(Cleanup)) is Cleanup existing) return existing;
                            var manager = new Cleanup();
                            SetCurrentManager(typeof(Cleanup), manager);
                            return manager;
                        }
                    }
                    internal void Add(Relay source, Delegate handler) => ProtectedAddHandler(source, handler);
                    // SetSource handles live swaps. WPF purges abandoned listeners
                    // even if the old collection never raises another notification.
                    protected override void StartListening(object source) { }
                    protected override void StopListening(object source) => ((Relay)source).SetSource(null);
                }
            }
        }
        """;

    private static void EmitReactiveComponent(SourceProductionContext output, Compilation compilation, INamedTypeSymbol owner,
        HashSet<INamedTypeSymbol> reactiveOwners, Dictionary<INamedTypeSymbol, HashSet<string>> generatedMembers, ref bool emitWeakCollection, ref bool emitLocalValidation,
        CollectionFeatures collections, bool report)
    {
        var token = output.CancellationToken;
        if (owner.ContainingType is not null || owner.IsFileLocal)
        {
            output.ReportDiagnostic(Diagnostic.Create(ReactiveRule, owner.Locations.FirstOrDefault() ?? Location.None,
                $"Nested or file-local class '{owner.Name}' is not supported for [Component], [Observable], [State], [Prop], or [Command]; declare it at namespace scope."));
            return;
        }
        if (owner.IsRecord)
        {
            output.ReportDiagnostic(Diagnostic.Create(ReactiveRule, owner.Locations.FirstOrDefault() ?? Location.None,
                $"Record '{owner.Name}' cannot use [Component], [Observable], [State], [Prop], or [Command]. Declare it as a partial class."));
            return;
        }
        if (owner.TypeKind != TypeKind.Class)
        {
            output.ReportDiagnostic(Diagnostic.Create(ReactiveRule, owner.Locations.FirstOrDefault() ?? Location.None,
                $"'{owner.Name}' cannot use [Component], [Observable], [State], [Prop], or [Command] because it is not a class. Declare it as a partial class."));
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
        var baseWillEmitInpc = false;
        var baseWillEmitOnPropertyChanged = false;
        for (var cur = owner.BaseType; cur is not null; cur = cur.BaseType)
        {
            var def = cur.OriginalDefinition;
            if (!reactiveOwners.Contains(def) || cur.ContainingType is not null || def.IsFileLocal || !IsPartialClass(def))
                continue;
            var curEmitsInpc = !HasMemberInHierarchy(def, "PropertyChanged");
            var curOwnsInpc = def.GetMembers("PropertyChanged").Length > 0;
            if (curEmitsInpc)
                baseWillEmitInpc = true;
            if (!cur.IsSealed && (curEmitsInpc || curOwnsInpc || HasAccessibleOnPropertyChangedArgs(def, compilation)) &&
                !HasAccessibleOnPropertyChanged(def, compilation))
                baseWillEmitOnPropertyChanged = true;
        }
        var implementsInpc = baseWillEmitInpc || inpcSymbol is not null && (
            SymbolEqualityComparer.Default.Equals(owner, inpcSymbol) ||
            owner.AllInterfaces.Any(i => SymbolEqualityComparer.Default.Equals(i, inpcSymbol)));
        var hasPropertyChangedEvent = baseWillEmitInpc || HasMemberInHierarchy(owner, "PropertyChanged");
        var hasOwnPropertyChangedEvent = owner.GetMembers("PropertyChanged").Length > 0;
        var hasOnPropertyChanged = baseWillEmitOnPropertyChanged || HasAccessibleOnPropertyChanged(owner, compilation);
        var hasOnPropertyChangedArgs = !hasOnPropertyChanged && HasAccessibleOnPropertyChangedArgs(owner, compilation);
        if (hasPropertyChangedEvent && !hasOwnPropertyChangedEvent && !hasOnPropertyChanged && !hasOnPropertyChangedArgs)
        {
            output.ReportDiagnostic(Diagnostic.Create(ReactiveRule, owner.Locations.FirstOrDefault() ?? Location.None,
                $"Base type of '{owner.Name}' declares 'PropertyChanged' without an accessible 'OnPropertyChanged(string?)' or 'OnPropertyChanged(PropertyChangedEventArgs)' method."));
            return;
        }

        if (!generatedMembers.TryGetValue(owner, out var ownerGenerated))
            generatedMembers.Add(owner, ownerGenerated = new HashSet<string>(StringComparer.Ordinal));
        if (!hasPropertyChangedEvent)
            ownerGenerated.Add("PropertyChanged");
        if (!hasOnPropertyChanged)
            ownerGenerated.Add("OnPropertyChanged");

        // Collect [Observable] / [State] fields
        var stateFields = new List<(StateStorage Field, string PropertyName)>();
        var seenStateProps = new HashSet<string>(StringComparer.Ordinal);
        foreach (var field in owner.GetMembers().OfType<IFieldSymbol>())
        {
            if (!IsState(field)) continue;
            if (field.IsStatic || field.IsConst)
            {
                output.ReportDiagnostic(Diagnostic.Create(ReactiveRule, field.Locations.FirstOrDefault() ?? Location.None,
                    $"Field '{field.Name}' cannot be static when annotated with [Observable] or [State]."));
                continue;
            }
            if (IsLessAccessible(field.Type, owner))
            {
                output.ReportDiagnostic(Diagnostic.Create(ReactiveRule, field.Locations.FirstOrDefault() ?? Location.None,
                    $"Field '{field.Name}' generates a public property, but its type is less accessible than '{owner.Name}'. Make the type public or the class internal."));
                continue;
            }
            if (field.IsReadOnly)
            {
                output.ReportDiagnostic(Diagnostic.Create(ReactiveRule, field.Locations.FirstOrDefault() ?? Location.None,
                    $"Field '{field.Name}' cannot be readonly when annotated with [Observable] or [State]."));
                continue;
            }
            if (!ValidType(field.Type))
            {
                output.ReportDiagnostic(Diagnostic.Create(ReactiveRule, field.Locations.FirstOrDefault() ?? Location.None,
                    $"Field '{field.Name}' has an unsupported type for [Observable] or [State]."));
                continue;
            }
            var propName = DerivePropertyName(field.Name);
            if (string.IsNullOrEmpty(propName) || propName == field.Name || !SyntaxFacts.IsValidIdentifier(propName))
            {
                output.ReportDiagnostic(Diagnostic.Create(ReactiveRule, field.Locations.FirstOrDefault() ?? Location.None,
                    $"Field '{field.Name}' must be lowercase or underscore-prefixed so a distinct PascalCase property can be generated."));
                continue;
            }
            if (propName == owner.Name || owner.TypeParameters.Any(p => p.Name == propName) || !owner.GetMembers(propName).IsEmpty ||
                ownerGenerated.Contains(propName) || !seenStateProps.Add(propName))
            {
                output.ReportDiagnostic(Diagnostic.Create(ReactiveRule, field.Locations.FirstOrDefault() ?? Location.None,
                    $"Generated reactive property '{propName}' from field '{field.Name}' collides with an existing member or type name."));
                continue;
            }
            ownerGenerated.Add(propName);
            stateFields.Add((new StateStorage(field, field.Type, field.Name), propName));
        }

        // Partial state properties keep their attributes on the public member.
        foreach (var prop in owner.GetMembers().OfType<IPropertySymbol>())
        {
            if (!prop.GetAttributes().Any(a =>
                a.AttributeClass?.ToDisplayString() is "TypedXaml.Wpf.ObservableAttribute" or "TypedXaml.Wpf.StateAttribute"))
                continue;
            if (prop.IsStatic || !IsPartialProperty(prop, token) || prop.IsIndexer || prop.IsVirtual || prop.IsOverride ||
                prop.IsAbstract || prop.IsRequired || prop.ReturnsByRef || prop.ReturnsByRefReadonly ||
                prop.DeclaredAccessibility != Accessibility.Public ||
                prop.GetMethod?.DeclaredAccessibility != Accessibility.Public ||
                prop.SetMethod is not { DeclaredAccessibility: Accessibility.Public or Accessibility.Private, IsInitOnly: false } ||
                !ValidType(prop.Type) || prop.GetAttributes().Any(a =>
                    a.AttributeClass?.ToDisplayString() is "TypedXaml.Wpf.PropAttribute" or "TypedXaml.Wpf.DependencyPropertyAttribute") ||
                prop.DeclaringSyntaxReferences.Any(r => r.GetSyntax(token) is PropertyDeclarationSyntax ps &&
                    (ps.Initializer is not null || ps.AccessorList is null ||
                     ps.AccessorList.Accessors.Any(a => a.Body is not null || a.ExpressionBody is not null))))
            {
                output.ReportDiagnostic(Diagnostic.Create(ReactiveRule, prop.Locations.FirstOrDefault() ?? Location.None,
                    $"[State] or [Observable] on '{prop.Name}' requires a public partial instance property with get; set; or get; private set; and no initializer or dependency property attribute."));
                continue;
            }

            var storage = "__state_" + prop.Name;
            if (!owner.GetMembers(storage).IsEmpty || !ownerGenerated.Add(storage))
            {
                output.ReportDiagnostic(Diagnostic.Create(ReactiveRule, prop.Locations.FirstOrDefault() ?? Location.None,
                    $"Generated backing field '{storage}' for '{prop.Name}' collides with an existing member."));
                continue;
            }
            stateFields.Add((new StateStorage(prop, prop.Type, storage), prop.Name));
        }

        var validationAttribute = compilation.GetTypeByMetadataName("System.ComponentModel.DataAnnotations.ValidationAttribute");
        var validated = stateFields.Where(s => HasValidationRule(s.Field.Source, validationAttribute)).ToList();
        var inherited = new InheritedState(owner, reactiveOwners, inpcSymbol, validationAttribute, compilation);
        if (validated.Count > 0 && inherited.HasGeneratedValidation)
        {
            output.ReportDiagnostic(Diagnostic.Create(ReactiveRule, validated[0].Field.Source.Locations.FirstOrDefault() ?? Location.None,
                $"A base class of '{owner.Name}' already generates validation. Move the validated state to one class or implement INotifyDataErrorInfo."));
            return;
        }
        var hasValidation = validated.Count > 0 && !ImplementsDataErrorInfo(owner);
        if (hasValidation)
        {
            foreach (var name in new[] { "HasErrors", "GetErrors", "ErrorsChanged", "ValidateAllProperties" })
            {
                if (!HasMemberInHierarchy(owner, name) && ownerGenerated.Add(name)) continue;
                output.ReportDiagnostic(Diagnostic.Create(ReactiveRule, owner.Locations.FirstOrDefault() ?? Location.None,
                    $"Generated validation member '{name}' collides with an existing member. Implement INotifyDataErrorInfo to supply custom validation."));
                return;
            }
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
        var cancellationSymbol = compilation.GetTypeByMetadataName("System.Threading.CancellationToken");
        var commands = new List<CommandInfo>();
        foreach (var method in owner.GetMembers().OfType<IMethodSymbol>())
        {
            if (method.MethodKind != MethodKind.Ordinary) continue;
            var attr = method.GetAttributes().FirstOrDefault(a =>
                a.AttributeClass?.ToDisplayString() == "TypedXaml.Wpf.CommandAttribute");
            if (attr is null) continue;
            // Keep async void on the ordinary ICommand path. Only Task results are observable.
            var isAsync = taskSymbol is not null && Inherits(method.ReturnType as INamedTypeSymbol, taskSymbol);
            if (!method.ReturnsVoid && !isAsync)
            {
                output.ReportDiagnostic(Diagnostic.Create(ReactiveRule, method.Locations.FirstOrDefault() ?? Location.None,
                    $"[Command] method '{method.Name}' must return void or Task."));
                continue;
            }
            var injectToken = isAsync && cancellationSymbol is not null && method.Parameters.Length != 0 &&
                SymbolEqualityComparer.Default.Equals(method.Parameters.Last().Type, cancellationSymbol);
            var payloadCount = method.Parameters.Length - (injectToken ? 1 : 0);
            var progress = attr.NamedArguments.Any(kv => kv.Key == "Progress" && kv.Value.Value is true);
            if (progress)
            {
                if (!isAsync || payloadCount == 0 ||
                    method.Parameters[payloadCount - 1].Type is not INamedTypeSymbol reporter ||
                    !SymbolEqualityComparer.Default.Equals(reporter.OriginalDefinition, compilation.GetTypeByMetadataName("System.IProgress`1")) ||
                    reporter.TypeArguments[0].SpecialType != SpecialType.System_Double ||
                    attr.NamedArguments.Any(kv => kv.Key == "AllowConcurrentExecutions" && kv.Value.Value is true))
                {
                    output.ReportDiagnostic(Diagnostic.Create(ReactiveRule, method.Locations.FirstOrDefault() ?? Location.None,
                        $"[Command(Progress = true)] on '{method.Name}' requires a non-concurrent Task method with IProgress<double> before the optional trailing CancellationToken."));
                    continue;
                }
                payloadCount--;
            }
            if (method.IsStatic || method.IsGenericMethod || payloadCount > 1 ||
                injectToken && payloadCount == 1 && SymbolEqualityComparer.Default.Equals(method.Parameters[0].Type, cancellationSymbol) ||
                method.Parameters.Any(p => p.RefKind != RefKind.None || p.Type.IsRefLikeType || p.Type.TypeKind is TypeKind.Pointer or TypeKind.FunctionPointer))
            {
                output.ReportDiagnostic(Diagnostic.Create(ReactiveRule, method.Locations.FirstOrDefault() ?? Location.None,
                    $"[Command] method '{method.Name}' must be a non-generic instance method with at most one by-value parameter and an optional trailing CancellationToken for Task methods."));
                continue;
            }
            var cancelable = attr.NamedArguments.Any(kv => kv.Key == "Cancelable" && kv.Value.Value is true);
            var flowExceptions = attr.NamedArguments.Any(kv => kv.Key == "FlowExceptionsToTaskScheduler" && kv.Value.Value is true);
            if ((cancelable && !injectToken) || (flowExceptions && !isAsync))
            {
                output.ReportDiagnostic(Diagnostic.Create(ReactiveRule, method.Locations.FirstOrDefault() ?? Location.None,
                    cancelable && !injectToken
                        ? $"[Command] method '{method.Name}' needs a Task return type and trailing CancellationToken for Cancelable."
                        : $"[Command] method '{method.Name}' needs a Task return type for FlowExceptionsToTaskScheduler."));
                continue;
            }
            var baseName = CommandBaseName(method.Name);
            var cmdPropName = baseName + "Command";
            var cancelName = cancelable ? baseName + "CancelCommand" : null;
            bool Conflicts(string name) => name == owner.Name || !owner.GetMembers(name).IsEmpty || ownerGenerated.Contains(name);
            if (Conflicts(cmdPropName) || (cancelName is not null && Conflicts(cancelName)))
            {
                output.ReportDiagnostic(Diagnostic.Create(ReactiveRule, method.Locations.FirstOrDefault() ?? Location.None,
                    $"Generated command property '{(Conflicts(cmdPropName) ? cmdPropName : cancelName)}' from method '{method.Name}' collides with an existing member or type name."));
                continue;
            }
            string? canExecuteName = attr.NamedArguments.FirstOrDefault(kv => kv.Key == "CanExecute").Value.Value as string;
            var allowConcurrent = attr.NamedArguments.Any(kv => kv.Key == "AllowConcurrentExecutions" && kv.Value.Value is true);
            IMethodSymbol? guard = null;
            if (!string.IsNullOrEmpty(canExecuteName))
            {
                var candidates = GetAccessibleHierarchyMembers(owner, canExecuteName!, compilation).OfType<IMethodSymbol>()
                    .Where(m => !m.IsStatic && !m.IsGenericMethod && m.ReturnType.SpecialType == SpecialType.System_Boolean)
                    .ToArray();
                guard = candidates.FirstOrDefault(m => m.Parameters.Length == 0);
                if (guard is null && payloadCount == 1)
                {
                    var parameter = method.Parameters[0].Type;
                    var compatible = candidates.Where(m => m.Parameters.Length == 1 && m.Parameters[0].RefKind == RefKind.None &&
                        (parameter.TypeKind == TypeKind.Dynamic
                            ? m.Parameters[0].Type.SpecialType == SpecialType.System_Object || m.Parameters[0].Type.TypeKind == TypeKind.Dynamic
                            : compilation.ClassifyConversion(parameter, m.Parameters[0].Type) is { IsImplicit: true, IsUserDefined: false })).ToArray();
                    guard = compatible.Length == 1 ? compatible[0] : compatible.FirstOrDefault(m =>
                        SymbolEqualityComparer.Default.Equals(parameter, m.Parameters[0].Type));
                }
                if (guard is null)
                {
                    var ceProp = GetAccessibleHierarchyMembers(owner, canExecuteName!, compilation).OfType<IPropertySymbol>()
                        .FirstOrDefault(p => !p.IsStatic && p.GetMethod is { } get &&
                            compilation.IsSymbolAccessibleWithin(get, owner) && p.Type.SpecialType == SpecialType.System_Boolean);
                    var ceGenerated = hasValidation && canExecuteName == "HasErrors" || stateFields.Any(s => s.PropertyName == canExecuteName && s.Field.Type.SpecialType == SpecialType.System_Boolean) ||
                        canExecuteName == "HasErrors" && inherited.HasGeneratedValidation ||
                        HasInheritedReactiveBoolProperty(owner, canExecuteName!, reactiveOwners);
                    if (ceProp is null && !ceGenerated)
                    {
                        output.ReportDiagnostic(Diagnostic.Create(ReactiveRule, method.Locations.FirstOrDefault() ?? Location.None,
                            $"CanExecute member '{canExecuteName}' on [Command] '{method.Name}' must be a boolean property, parameterless method or method matching the command parameter on '{owner.Name}'."));
                        continue;
                    }
                }
            }
            ownerGenerated.Add(cmdPropName);
            if (cancelName is not null) ownerGenerated.Add(cancelName);
            commands.Add(new CommandInfo(method, cmdPropName, isAsync, canExecuteName, guard, allowConcurrent,
                injectToken, cancelName, flowExceptions, progress));
        }

        var roots = stateFields.ToDictionary(s => s.PropertyName, s => s.Field.Type, StringComparer.Ordinal);
        foreach (var (property, _) in propSymbols)
        {
            if (!roots.ContainsKey(property.Name)) roots.Add(property.Name, property.Type);
            else output.ReportDiagnostic(Diagnostic.Create(ReactiveRule, property.Locations.FirstOrDefault() ?? Location.None,
                $"Property '{property.Name}' cannot be declared as both [State]/[Observable] and [Prop]."));
        }
        if (hasValidation) roots.Add("HasErrors", compilation.GetSpecialType(SpecialType.System_Boolean));
        inherited.Names.ExceptWith(roots.Keys);
        var notifyCollectionSymbol = compilation.GetTypeByMetadataName("System.Collections.Specialized.INotifyCollectionChanged");
        var nested = new NestedDependencies(owner, inherited, roots,
            stateFields.ToDictionary(s => s.Field.Name, s => s.PropertyName, StringComparer.Ordinal),
            reactiveOwners, new HashSet<string>(commands.Select(c => c.PropertyName), StringComparer.Ordinal),
            inpcSymbol, notifyCollectionSymbol, validationAttribute, compilation.GetSpecialType(SpecialType.System_Boolean));
        var nestedRoots = nested.RootNames;

        var computedDeps = new Dictionary<string, HashSet<string>>(StringComparer.Ordinal);
        foreach (var prop in owner.GetMembers().OfType<IPropertySymbol>())
        {
            if (prop.IsStatic || prop.IsIndexer || prop.GetMethod is null || roots.ContainsKey(prop.Name)) continue;
            // A getter that forwards to state can have a setter. An automatic property has nothing to track.
            if (!NestedDependencies.Bodies(prop, token).Any()) continue;

            var refs = new HashSet<string>(StringComparer.Ordinal);
            var untracked = new HashSet<string>(StringComparer.Ordinal);
            nested.Collect(prop, refs, untracked, output);
            if (prop.SetMethod is null) ReportUntracked(prop, refs, untracked);
            if (refs.Count > 0)
                computedDeps[prop.Name] = refs;
        }

        inherited.AddOverrideReaders(owner, computedDeps, method =>
        {
            var refs = new HashSet<string>(StringComparer.Ordinal);
            nested.Collect(method, refs, new HashSet<string>(StringComparer.Ordinal), output);
            return refs;
        });

        void ReportUntracked(ISymbol member, HashSet<string> refs, HashSet<string> untracked)
        {
            // Without any tracked read, this is an ordinary property that never promised to update.
            if (untracked.Count == 0 || member.GetAttributes().Any(a => a.AttributeClass?.ToDisplayString() == "TypedXaml.Wpf.DependsOnAttribute") ||
                member is IPropertySymbol && !refs.Any(name => roots.ContainsKey(name) || inherited.Names.Contains(name)) &&
                    !commands.Any(c => c.CanExecuteName == member.Name)) return;
            Report(untracked.Where(name => !name.Contains('.')), ", which does not announce changes. Use [State], or add [DependsOn] for the state that changes with it.");
            // An inherited collection or model, or the state of a command.
            Report(untracked.Where(name => name.Contains('.')), " but cannot follow changes inside it. Move the member to the class that declares it, bind to it directly or raise the change yourself.");

            void Report(IEnumerable<string> names, string advice)
            {
                var text = string.Join(", ", names.OrderBy(name => name, StringComparer.Ordinal));
                if (text.Length != 0)
                    output.ReportDiagnostic(Diagnostic.Create(UntrackedRule, member.Locations.FirstOrDefault() ?? Location.None,
                        $"'{member.Name}' reads {text}{advice}"));
            }
        }

        // Also walk CanExecute method bodies so [Command(CanExecute = nameof(CanSaveMethod))] auto-tracks dependencies
        var reportedGuards = new HashSet<ISymbol>(SymbolEqualityComparer.Default);
        var canExecuteMethodDeps = new Dictionary<string, HashSet<string>>(StringComparer.Ordinal);
        foreach (var cmd in commands)
        {
            if (cmd.Guard is not { } ceMethod) continue;
            var refs = new HashSet<string>(StringComparer.Ordinal);
            var untracked = new HashSet<string>(StringComparer.Ordinal);
            nested.Collect(ceMethod, refs, untracked, output);
            if (reportedGuards.Add(ceMethod)) ReportUntracked(ceMethod, refs, untracked);
            if (refs.Count > 0)
                canExecuteMethodDeps[cmd.PropertyName] = refs;
        }

        foreach (var member in owner.GetMembers())
            // A derived class can call an accessible method from its own guard.
            if (!nested.Used.Contains(member) && (member is not IMethodSymbol || owner.IsSealed || member.DeclaredAccessibility == Accessibility.Private) && member.GetAttributes().FirstOrDefault(a =>
                a.AttributeClass?.ToDisplayString() == "TypedXaml.Wpf.DependsOnAttribute") is { } unused)
                output.ReportDiagnostic(Diagnostic.Create(ReactiveWarning, unused.ApplicationSyntaxReference?.GetSyntax(token).GetLocation(),
                    $"[DependsOn] on '{member.Name}' has no effect. Use it on a property with a getter body, a command guard or a method that one of them calls."));

        // Compute transitive reverse dependencies: sourceProp -> ordered list of computed properties to notify
        Dictionary<string, List<string>> dependents = new(StringComparer.Ordinal);
        foreach (var sourceName in roots.Keys.Concat(nested.Sources).Concat(inherited.Names))
        {
            var seedNames = new HashSet<string>(StringComparer.Ordinal) { sourceName };
            foreach (var (f, p) in stateFields)
                if (p == sourceName) seedNames.Add(f.Name);

            var visited = new HashSet<string>(StringComparer.Ordinal) { sourceName };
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

        if (inherited.Blocked && inherited.Names.Where(name => dependents[name].Count + dependentCommands[name].Count != 0)
            .OrderBy(name => name, StringComparer.Ordinal).ToArray() is { Length: > 0 } unheard)
            output.ReportDiagnostic(Diagnostic.Create(UntrackedRule, owner.Locations.FirstOrDefault() ?? Location.None,
                $"'{owner.Name}' cannot follow {string.Join(", ", unheard)} because its base class has no OnPropertyChanged method that it can override."));

        var enumerableSymbol = compilation.GetTypeByMetadataName("System.Collections.IEnumerable");
        bool MayNotifyCollection(ITypeSymbol t) =>
            !t.IsValueType && t is not IArrayTypeSymbol && enumerableSymbol is not null &&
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
        if (hasValidation)
            baseClause += (implementsInpc ? " : " : ", ") + "global::System.ComponentModel.INotifyDataErrorInfo";
        if (report) EmitRefreshDetails(sb, dependents, dependentCommands, inherited);
        sb.Append("partial class @").Append(owner.Name).Append(typeParams).Append(baseClause).Append("\n{\n");
        if (hasValidation)
        {
            emitLocalValidation |= validated.Any(s => CanSpecialize(s.Field));
            EmitValidation(sb, "@" + owner.Name + typeParams, validated, roots, dependents, dependentCommands);
        }

        // A getter that reads a backing field bypasses the property that starts tracking.
        // The first listener or command use starts it instead.
        var fieldReads = stateFields.Where(s => !s.Field.IsPartial &&
            (nested.RootNames.Contains(s.PropertyName) || MayNotifyCollection(s.Field.Type)) &&
            computedDeps.Values.Concat(canExecuteMethodDeps.Values).Any(refs => refs.Contains(s.Field.Name))).ToList();
        // A custom event has no delegate that the class itself could read or invoke.
        var readsEvent = fieldReads.Count != 0 && owner.DeclaringSyntaxReferences.Any(r => r.GetSyntax(token).DescendantNodes()
            .OfType<IdentifierNameSyntax>().Any(id => id.Identifier.ValueText == "PropertyChanged" &&
                !(id.Parent is AssignmentExpressionSyntax assign1 && assign1.Left == id) &&
                !(id.Parent is MemberAccessExpressionSyntax ma && ma.Parent is AssignmentExpressionSyntax assign2 && assign2.Left == ma)));
        if (fieldReads.Count != 0)
        {
            sb.AppendLine("    private void __TrackFieldReads()");
            sb.AppendLine("    {");
            foreach (var (_, property) in fieldReads)
                sb.Append("        _ = this.@").Append(property).AppendLine(";");
            sb.AppendLine("    }");
            if (hasPropertyChangedEvent || readsEvent)
                foreach (var (field, property) in fieldReads)
                    output.ReportDiagnostic(Diagnostic.Create(UntrackedRule, field.Source.Locations.FirstOrDefault() ?? Location.None,
                        $"A getter or guard reads the field '{field.Name}'. Read '{property}' instead so that its own changes are tracked from the first read."));
        }
        var changedEvent = !hasPropertyChangedEvent && !readsEvent && fieldReads.Count != 0 ? "__PropertyChanged" : "PropertyChanged";
        if (changedEvent != "PropertyChanged")
            sb.AppendLine("""
                    private event global::System.ComponentModel.PropertyChangedEventHandler? __PropertyChanged;
                    public event global::System.ComponentModel.PropertyChangedEventHandler? PropertyChanged
                    {
                        add { __TrackFieldReads(); __PropertyChanged += value; }
                        remove => __PropertyChanged -= value;
                    }
                """);
        else if (!hasPropertyChangedEvent)
            sb.AppendLine("    public event global::System.ComponentModel.PropertyChangedEventHandler? PropertyChanged;");
        if (hasOnPropertyChanged || hasOnPropertyChangedArgs) inherited.Emit(sb, dependents, dependentCommands);
        if (!hasOnPropertyChanged)
        {
            // Cache immutable args for the finite set of generated notifications.
            // Preserve the string overload for custom and inherited notifications.
            var notifications = roots.Keys.Concat(dependents.Values.SelectMany(names => names))
                .Distinct(StringComparer.Ordinal).OrderBy(name => name, StringComparer.Ordinal).ToArray();
            const string argsType = "global::System.ComponentModel.PropertyChangedEventArgs";
            for (var index = 0; index < notifications.Length; index++)
                sb.Append("    private static readonly ").Append(argsType).Append(" __txChanged").Append(index)
                    .Append(" = new ").Append(argsType).Append("(\"").Append(notifications[index]).AppendLine("\");");
            sb.Append(owner.IsSealed ? "    private" : "    protected virtual").AppendLine(" void OnPropertyChanged(string? propertyName) =>");
            sb.Append("        ").Append(hasOnPropertyChangedArgs ? "OnPropertyChanged(" : changedEvent + "?.Invoke(this, ").AppendLine("propertyName switch");
            sb.AppendLine("        {");
            for (var index = 0; index < notifications.Length; index++)
                sb.Append("            \"").Append(notifications[index]).Append("\" => __txChanged").Append(index).AppendLine(",");
            sb.AppendLine("            _ => new global::System.ComponentModel.PropertyChangedEventArgs(propertyName)");
            sb.AppendLine("        });");
        }

        var isFrameworkElement = Inherits(owner, feSymbol);
        nested.Emit(sb, isFrameworkElement, dependents, dependentCommands);
        var windowSymbol = compilation.GetTypeByMetadataName("System.Windows.Window");
        var userControlSymbol = compilation.GetTypeByMetadataName("System.Windows.Controls.UserControl");
        var pageSymbol = compilation.GetTypeByMetadataName("System.Windows.Controls.Page");
        var isWindow = Inherits(owner, windowSymbol);
        var isContentHost = Inherits(owner, userControlSymbol) || Inherits(owner, pageSymbol);
        var trackedCollections = new List<(string MemberName, string PropKey, string HandlerName, bool IsField)>();
        foreach (var (field, propName) in stateFields)
            if (MayNotifyCollection(field.Type) && (dependents[propName].Count > 0 || dependentCommands[propName].Count > 0))
                trackedCollections.Add((field.Name, propName, "__On" + propName + "CollectionChanged", true));
        foreach (var (prop, _) in propSymbols)
            if (MayNotifyCollection(prop.Type) && (dependents[prop.Name].Count > 0 || dependentCommands[prop.Name].Count > 0))
                trackedCollections.Add((prop.Name, prop.Name, "__On" + prop.Name + "CollectionChanged", false));

        var batches = new HashSet<string>(StringComparer.Ordinal);
        foreach (var (field, property) in stateFields)
            CheckBatch(field.Source, property);
        foreach (var (property, _) in propSymbols)
            CheckBatch(property, property.Name);
        collections.Batch |= batches.Count != 0;
        collections.Items |= nested.ItemMembers.Count != 0;

        void CheckBatch(ISymbol member, string property)
        {
            var attr = member.GetAttributes().FirstOrDefault(a => a.AttributeClass?.ToDisplayString() is
                "TypedXaml.Wpf.StateAttribute" or "TypedXaml.Wpf.ObservableAttribute" or "TypedXaml.Wpf.PropAttribute");
            if (attr is null || !attr.NamedArguments.Any(k => k.Key == "Batch" && k.Value.Value is true)) return;
            var method = "Defer" + property + "Notifications";
            if (!trackedCollections.Any(tc => tc.PropKey == property) ||
                !roots[property].AllInterfaces.Contains(notifyCollectionSymbol, SymbolEqualityComparer.Default))
                output.ReportDiagnostic(Diagnostic.Create(ReactiveRule, member.Locations.FirstOrDefault() ?? Location.None,
                    $"Batch on '{property}' requires a notifying collection used by a computed property or command guard."));
            else if (method == owner.Name || HasMemberInHierarchy(owner, method) || !ownerGenerated.Add(method))
                output.ReportDiagnostic(Diagnostic.Create(ReactiveRule, member.Locations.FirstOrDefault() ?? Location.None,
                    $"Generated collection method '{method}' collides with an existing member."));
            else batches.Add(property);
        }

        // Models and never-mounted views lack a guaranteed detach event.
        // Only mounted views can safely use a direct subscription.
        emitWeakCollection |= trackedCollections.Count > 0;
        foreach (var tc in trackedCollections)
        {
            sb.AppendLine($"    private global::TypedXaml.Wpf.__TxWeakCollection? __weak{tc.HandlerName};");
            if (isFrameworkElement)
                sb.AppendLine($"    private global::System.Collections.Specialized.NotifyCollectionChangedEventHandler? __cached{tc.HandlerName};");
        }

        string CollectionChange(string source, string handler, bool add, string receiver = "")
        {
            var direct = $"{source}.CollectionChanged {(add ? "+=" : "-=")} ({receiver}__cached{handler} ??= {receiver}{handler});";
            var slot = receiver + "__weak" + handler;
            var weak = add
                ? $"({slot} ??= new global::TypedXaml.Wpf.__TxWeakCollection({receiver}{handler})).SetSource({source});"
                : $"{slot}?.SetSource(null);";
            var subscription = isFrameworkElement ? $"{{ if ({receiver}__reactiveMounted) {direct} else {weak} }}" : weak;
            if (nested.ItemMembers.Count == 0 && batches.Count == 0) return subscription;
            var key = trackedCollections.First(tc => tc.HandlerName == handler).PropKey;
            var update = !add && batches.Contains(key) ? $"{receiver}__batch{key}?.Discard();" : "";
            if (nested.ItemMembers.ContainsKey(key))
                update += add
                    ? $"({receiver}__items{key} ??= new global::TypedXaml.Wpf.__TxItems(item => {receiver}__Publish{key}(item))).Reset((global::System.Collections.IEnumerable){source});"
                    : $"{receiver}__items{key}?.Reset(null);";
            return update.Length == 0 ? subscription : $"{{ {subscription} {update} }}";
        }

        // Auto-wire DataContext on [Component] FrameworkElements without breaking parent [Prop] bindings:
        // - Window: set Window.DataContext = this when unset.
        // - UserControl/Page: set Content.DataContext = this so outer <local:MyControl Prop="{Bind ...}"/>
        //   still evaluates against the parent's inherited DataContext!
        var eventArgsSymbol = compilation.GetTypeByMetadataName("System.EventArgs");
        var hasOwnOnInitialized = owner.GetMembers("OnInitialized").OfType<IMethodSymbol>().Any(m =>
            !m.IsStatic && m.MethodKind == MethodKind.Ordinary && !m.IsGenericMethod &&
            m.Parameters.Length == 1 && m.Parameters[0].RefKind == RefKind.None &&
            SymbolEqualityComparer.Default.Equals(m.Parameters[0].Type, eventArgsSymbol));
        var hasSealedBaseOnInitialized = false;
        for (var cur = owner.BaseType; cur is not null && !hasSealedBaseOnInitialized; cur = cur.BaseType)
            hasSealedBaseOnInitialized = cur.GetMembers("OnInitialized").OfType<IMethodSymbol>().Any(m =>
                !m.IsStatic && m.IsSealed && m.MethodKind == MethodKind.Ordinary && !m.IsGenericMethod &&
                m.Parameters.Length == 1 && m.Parameters[0].RefKind == RefKind.None &&
                SymbolEqualityComparer.Default.Equals(m.Parameters[0].Type, eventArgsSymbol));
        var setsDataContext = isWindow || isContentHost;
        if (isComponent && isFrameworkElement && !AssignsDataContext(owner, token))
        {
            // Replacing the data context of any other control would redirect the bindings its parent sets on it.
            var reason = !setsDataContext ? "sets the data context only for a Window, UserControl or Page"
                : hasOwnOnInitialized || hasSealedBaseOnInitialized ? "cannot set the data context because the class or its base owns OnInitialized" : null;
            if (reason is not null)
                output.ReportDiagnostic(Diagnostic.Create(ReactiveWarning, owner.Locations.FirstOrDefault() ?? Location.None,
                    $"[Component] on '{owner.Name}' {reason}. Set DataContext on the content yourself."));
        }
        if (isComponent && setsDataContext && !hasOwnOnInitialized && !hasSealedBaseOnInitialized)
        {
            sb.AppendLine("    protected override void OnInitialized(global::System.EventArgs e)");
            sb.AppendLine("    {");
            sb.AppendLine("        base.OnInitialized(e);");
            if (isWindow)
            {
                sb.AppendLine("        if (ReadLocalValue(global::System.Windows.FrameworkElement.DataContextProperty) == global::System.Windows.DependencyProperty.UnsetValue) DataContext = this;");
            }
            else
            {
                sb.AppendLine("        if (Content is global::System.Windows.FrameworkElement __rc && __rc.ReadLocalValue(global::System.Windows.FrameworkElement.DataContextProperty) == global::System.Windows.DependencyProperty.UnsetValue) __rc.DataContext = this;");
            }
            if (trackedCollections.Count > 0 || nestedRoots.Count > 0)
                sb.AppendLine("        __EnsureReactiveSourceHook();");
            sb.AppendLine("    }");
        }
        if (isFrameworkElement && (trackedCollections.Count > 0 || nestedRoots.Count > 0))
        {
            sb.AppendLine("    private bool __reactiveSourceHooked;");
            sb.AppendLine("    private bool __reactiveDetached;");
            sb.AppendLine("    private bool __reactiveMounted;");
            sb.AppendLine("    private void __EnsureReactiveSourceHook()");
            sb.AppendLine("    {");
            sb.AppendLine("        if (__reactiveSourceHooked) return;");
            sb.AppendLine("        __reactiveSourceHooked = true;");
            sb.AppendLine("        __reactiveMounted = global::System.Windows.PresentationSource.FromVisual(this) is not null;");
            sb.AppendLine("        global::System.Windows.PresentationSource.AddSourceChangedHandler(this, __OnReactiveSourceChanged);");
            sb.AppendLine("    }");
            sb.AppendLine("    private void __OnReactiveSourceChanged(object? sender, global::System.Windows.SourceChangedEventArgs e)");
            sb.AppendLine("    {");
            sb.AppendLine("        if (!__reactiveDetached)");
            sb.AppendLine("        {");
            foreach (var tc in trackedCollections)
                sb.Append("            if (this.@").Append(tc.MemberName).Append(" is global::System.Collections.Specialized.INotifyCollectionChanged __dc_").Append(tc.MemberName)
                    .Append(") ").AppendLine(CollectionChange("__dc_" + tc.MemberName, tc.HandlerName, add: false));
            sb.AppendLine("        }");
            sb.AppendLine("        __reactiveMounted = e.NewSource is not null;");
            sb.AppendLine("        __reactiveDetached = !__reactiveMounted;");
            foreach (var name in nestedRoots)
                sb.AppendLine($"        __Track{name}(__reactiveMounted ? this.@{name} : null);");
            sb.AppendLine("        if (__reactiveMounted)");
            sb.AppendLine("        {");
            foreach (var tc in trackedCollections)
            {
                // A first getter after attachment must not subscribe for a second time.
                if (tc.IsField)
                    sb.Append("            __colInit_").Append(tc.PropKey).AppendLine(" = true;");
                sb.Append("            if (this.@").Append(tc.MemberName).Append(" is global::System.Collections.Specialized.INotifyCollectionChanged __rc_").Append(tc.MemberName)
                    .Append(") ").AppendLine(CollectionChange("__rc_" + tc.MemberName, tc.HandlerName, add: true));
            }
            // Restore every subscription before user code can read or replace another collection.
            var reattachNotifiedProps = new HashSet<string>(StringComparer.Ordinal);
            var reattachNotifiedCmds = new HashSet<string>(StringComparer.Ordinal);
            foreach (var name in trackedCollections.Select(tc => tc.PropKey).Concat(nestedRoots))
            {
                foreach (var dep in dependents[name])
                    if (reattachNotifiedProps.Add(dep))
                        sb.Append("            OnPropertyChanged(nameof(@").Append(dep).AppendLine("));");
                foreach (var cmd in dependentCommands[name])
                    if (reattachNotifiedCmds.Add(cmd.PropertyName))
                        sb.Append("            __cmd_").Append(cmd.PropertyName).AppendLine("?.RaiseCanExecuteChanged();");
            }
            sb.AppendLine("        }");
            sb.AppendLine("    }");
        }

        bool Hides(string name, ISymbol source)
        {
            if (!HidesInherited(owner, name, reactiveOwners, compilation)) return false;
            output.ReportDiagnostic(Diagnostic.Create(ReactiveWarning, source.Locations.FirstOrDefault() ?? Location.None,
                $"The property '{name}' generated from '{source.Name}' hides an inherited member. The inherited '{name}' does not change with it. Rename '{source.Name}'."));
            return true;
        }

        // Emit [Observable] / [State] properties
        foreach (var (field, propName) in stateFields)
        {
            var typeName = field.Type.ToDisplayString(Signature);
            var deps = dependents[propName];
            var cmds = dependentCommands[propName];
            var trackCollection = MayNotifyCollection(field.Type) && (deps.Count > 0 || cmds.Count > 0);
            var handler = "__On" + propName + "CollectionChanged";
            if (trackCollection)
                sb.Append("    private bool __colInit_").Append(propName).AppendLine(";");
            if (field.IsPartial)
                sb.Append("    private ").Append(typeName).Append(" @").Append(field.Name).AppendLine(" = default!;");
            sb.Append(field.IsPartial ? "    public partial " : Hides(propName, field.Source) ? "    public new " : "    public ").Append(typeName).Append(" @").Append(propName).AppendLine();
            sb.AppendLine("    {");
            if (trackCollection || nestedRoots.Contains(propName))
            {
                sb.AppendLine("        get");
                sb.AppendLine("        {");
                if (trackCollection)
                {
                    sb.Append("            if (!__colInit_").Append(propName).AppendLine(")");
                    sb.AppendLine("            {");
                    sb.Append("                __colInit_").Append(propName).AppendLine(" = true;");
                    if (isFrameworkElement)
                        sb.AppendLine("                __EnsureReactiveSourceHook();");
                    sb.Append("                if (").Append(isFrameworkElement ? "!__reactiveDetached && " : "").Append("this.@").Append(field.Name).Append(" is global::System.Collections.Specialized.INotifyCollectionChanged __initCol) ").AppendLine(CollectionChange("__initCol", handler, add: true));
                    sb.AppendLine("            }");
                }
                if (nestedRoots.Contains(propName))
                    sb.Append("            __Track").Append(propName).Append("(this.@").Append(field.Name).AppendLine(");");
                sb.Append("            return this.@").Append(field.Name).AppendLine(";");
                sb.AppendLine("        }");
            }
            else
            {
                sb.Append("        get => this.@").Append(field.Name).AppendLine(";");
            }
            sb.AppendLine(field.Source is IPropertySymbol { SetMethod.DeclaredAccessibility: Accessibility.Private }
                ? "        private set" : "        set");
            sb.AppendLine("        {");
            sb.Append("            if (global::System.Collections.Generic.EqualityComparer<").Append(typeName)
                .Append(">.Default.Equals(this.@").Append(field.Name).AppendLine(", value)) return;");
            if (hasValidation)
                sb.AppendLine("            __EnsureValidation();");
            sb.Append("            var __oldValue = this.@").Append(field.Name).AppendLine(";");
            sb.Append("            On").Append(propName).AppendLine("Changing(value);");
            sb.Append("            On").Append(propName).AppendLine("Changing(__oldValue, value);");
            if (trackCollection)
            {
                sb.Append("            if (__colInit_").Append(propName).Append(" && this.@").Append(field.Name).Append(" is global::System.Collections.Specialized.INotifyCollectionChanged __oldCol) ").AppendLine(CollectionChange("__oldCol", handler, add: false));
                sb.Append("            __colInit_").Append(propName).AppendLine(" = true;");
            }
            sb.Append("            this.@").Append(field.Name).AppendLine(" = value;");
            if (trackCollection)
            {
                if (isFrameworkElement)
                    sb.AppendLine("            __EnsureReactiveSourceHook();");
                sb.Append("            if (").Append(isFrameworkElement ? "!__reactiveDetached && " : "").Append("value is global::System.Collections.Specialized.INotifyCollectionChanged __newCol) ").AppendLine(CollectionChange("__newCol", handler, add: true));
            }
            if (hasValidation)
                sb.Append("            __ValidateState(nameof(@").Append(propName).AppendLine("), true);");
            if (nestedRoots.Contains(propName)) sb.AppendLine($"            __Track{propName}(value);");
            sb.Append("            On").Append(propName).AppendLine("Changed(value);");
            sb.Append("            On").Append(propName).AppendLine("Changed(__oldValue, value);");
            sb.Append("            OnPropertyChanged(nameof(@").Append(propName).AppendLine("));");
            foreach (var dep in deps)
                sb.Append("            OnPropertyChanged(nameof(@").Append(dep).AppendLine("));");
            foreach (var cmd in cmds)
                sb.Append("            __cmd_").Append(cmd.PropertyName).AppendLine("?.RaiseCanExecuteChanged();");
            sb.AppendLine("        }");
            sb.AppendLine("    }");
            sb.Append("    partial void On").Append(propName).Append("Changing(").Append(typeName).AppendLine(" value);");
            sb.Append("    partial void On").Append(propName).Append("Changed(").Append(typeName).AppendLine(" value);");
            sb.Append("    partial void On").Append(propName).Append("Changing(").Append(typeName).Append(" oldValue, ").Append(typeName).AppendLine(" newValue);");
            sb.Append("    partial void On").Append(propName).Append("Changed(").Append(typeName).Append(" oldValue, ").Append(typeName).AppendLine(" newValue);");
            if (trackCollection)
                EmitCollectionHandler(sb, propName, field.Name, batches.Contains(propName), nested.ItemMembers, dependents, dependentCommands);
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
            sb.Append(HidesInherited(owner, prop.Name + "Property", reactiveOwners, compilation) ? "    public new static" : "    public static")
                .Append(" readonly global::System.Windows.DependencyProperty @").Append(prop.Name).AppendLine("Property =");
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
                var handler = "__On" + prop.Name + "CollectionChanged";
                if (isFrameworkElement)
                    sb.AppendLine("        owner.__EnsureReactiveSourceHook();");
                sb.Append("        if (e.OldValue is global::System.Collections.Specialized.INotifyCollectionChanged __oldCol) ").AppendLine(CollectionChange("__oldCol", handler, add: false, "owner."));
                sb.Append("        if (").Append(isFrameworkElement ? "!owner.__reactiveDetached && " : "").Append("e.NewValue is global::System.Collections.Specialized.INotifyCollectionChanged __newCol) ").AppendLine(CollectionChange("__newCol", handler, add: true, "owner."));
            }
            if (nestedRoots.Contains(prop.Name)) sb.AppendLine($"        owner.__Track{prop.Name}(e.NewValue);");
            sb.Append("        owner.On").Append(prop.Name).Append("Changed((").Append(typeName).AppendLine(")e.NewValue);");
            sb.Append("        owner.OnPropertyChanged(nameof(@").Append(prop.Name).AppendLine("));");
            foreach (var dep in deps)
                sb.Append("        owner.OnPropertyChanged(nameof(@").Append(dep).AppendLine("));");
            foreach (var cmd in cmds)
                sb.Append("        owner.__cmd_").Append(cmd.PropertyName).AppendLine("?.RaiseCanExecuteChanged();");
            sb.AppendLine("    }");
            sb.Append("    partial void On").Append(prop.Name).Append("Changed(").Append(typeName).AppendLine(" value);");
            if (trackCollection)
                EmitCollectionHandler(sb, prop.Name, prop.Name, batches.Contains(prop.Name), nested.ItemMembers, dependents, dependentCommands);
        }

        EmitCommands(sb, owner, ownerGenerated, commands, fieldReads.Count != 0,
            new HashSet<string>(commands.Where(c => Hides(c.PropertyName, c.Method)).Select(c => c.PropertyName), StringComparer.Ordinal),
            compilation.GetTypeByMetadataName("System.Windows.Threading.DispatcherSynchronizationContext") is not null);

        sb.AppendLine("}");
        if (ns.Length != 0) sb.AppendLine("}");

        output.AddSource(HintName("Reactive", owner), SourceText.From(sb.ToString(), Encoding.UTF8));
    }

    private static bool AssignsDataContext(INamedTypeSymbol owner, System.Threading.CancellationToken token) =>
        owner.DeclaringSyntaxReferences.Any(r => r.GetSyntax(token).DescendantNodes().OfType<AssignmentExpressionSyntax>().Any(a =>
            a.Left is IdentifierNameSyntax { Identifier.ValueText: "DataContext" } or
                MemberAccessExpressionSyntax { Name.Identifier.ValueText: "DataContext" }));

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

    private static bool HasAccessibleOnPropertyChanged(INamedTypeSymbol type, Compilation compilation) =>
        HasAccessibleOnPropertyChanged(type, compilation, argsOverload: false);

    private static bool HasAccessibleOnPropertyChangedArgs(INamedTypeSymbol type, Compilation compilation) =>
        HasAccessibleOnPropertyChanged(type, compilation, argsOverload: true);

    private static bool HasAccessibleOnPropertyChanged(INamedTypeSymbol type, Compilation compilation, bool argsOverload)
    {
        for (var cur = type; cur is not null; cur = cur.BaseType)
        {
            var isSelf = SymbolEqualityComparer.Default.Equals(cur, type);
            var sameAssembly = SymbolEqualityComparer.Default.Equals(cur.ContainingAssembly, compilation.Assembly) ||
                cur.ContainingAssembly.GivesAccessTo(compilation.Assembly);
            foreach (var m in cur.GetMembers("OnPropertyChanged").OfType<IMethodSymbol>())
            {
                if (m.IsStatic || m.MethodKind != MethodKind.Ordinary || m.IsGenericMethod ||
                    m.Parameters.Length != 1 || m.Parameters[0].RefKind != RefKind.None)
                    continue;
                var matches = argsOverload
                    ? m.Parameters[0].Type.ToDisplayString().TrimEnd('?') == "System.ComponentModel.PropertyChangedEventArgs"
                    : m.Parameters[0].Type.SpecialType == SpecialType.System_String;
                if (!matches) continue;
                if (isSelf) return true;
                if (m.DeclaredAccessibility is Accessibility.Public or Accessibility.Protected or Accessibility.ProtectedOrInternal)
                    return true;
                if (sameAssembly && m.DeclaredAccessibility is Accessibility.Internal or Accessibility.ProtectedAndInternal)
                    return true;
            }
        }
        return false;
    }

    private static IEnumerable<ISymbol> GetAccessibleHierarchyMembers(INamedTypeSymbol type, string name, Compilation compilation)
    {
        for (var cur = type; cur is not null; cur = cur.BaseType)
        {
            var isSelf = SymbolEqualityComparer.Default.Equals(cur, type);
            var sameAssembly = SymbolEqualityComparer.Default.Equals(cur.ContainingAssembly, compilation.Assembly) ||
                cur.ContainingAssembly.GivesAccessTo(compilation.Assembly);
            foreach (var member in cur.GetMembers(name))
            {
                if (isSelf ||
                    member.DeclaredAccessibility is Accessibility.Public or Accessibility.Protected or Accessibility.ProtectedOrInternal ||
                    (sameAssembly && member.DeclaredAccessibility is Accessibility.Internal or Accessibility.ProtectedAndInternal))
                    yield return member;
            }
        }
    }

    private static bool HasInheritedReactiveBoolProperty(INamedTypeSymbol type, string propName, HashSet<INamedTypeSymbol> reactiveOwners)
    {
        for (var cur = type.BaseType; cur is not null; cur = cur.BaseType)
        {
            var def = cur.OriginalDefinition;
            if (!reactiveOwners.Contains(def) || cur.ContainingType is not null || def.IsFileLocal || !IsPartialClass(def))
                continue;
            foreach (var field in def.GetMembers().OfType<IFieldSymbol>())
            {
                if (field.IsStatic || field.IsConst || field.IsReadOnly) continue;
                if (field.Type.SpecialType != SpecialType.System_Boolean) continue;
                if (!field.GetAttributes().Any(a => a.AttributeClass?.ToDisplayString() is "TypedXaml.Wpf.ObservableAttribute" or "TypedXaml.Wpf.StateAttribute"))
                    continue;
                if (DerivePropertyName(field.Name) == propName)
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
