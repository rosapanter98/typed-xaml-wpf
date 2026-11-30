using System.ComponentModel;
using System.Runtime.CompilerServices;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Data;
using System.Windows.Input;
using System.Windows.Media.Animation;
using Wxsg.NativePackageSmoke.Models;

namespace Wxsg.NativePackageSmoke
{
internal static partial class Program
{
    private static void RunEnumExpressions()
    {
        var focus = Keyboard.FocusedElement;
        var selected = new SelectedView();
        var targets = new List<Border>();
        Border Target(string key)
        {
            var target = new Border { Style = (Style)selected.FindResource(key) };
            targets.Add(target); return target;
        }
        static DataTrigger Trigger(Border target) => (DataTrigger)target.Style.Triggers[0];
        static MultiBinding Binding(Border target) => (MultiBinding)Trigger(target).Binding;
        static bool Match(Border target, bool expected) => Equals(target.Tag, expected ? "match" : "idle");
        static void Context(object? model, params Border[] group)
        {
            foreach (var target in group) target.DataContext = model;
            Pump();
        }
        try
        {
            var native = Target("EnumSourceNative"); var compiled = Target("EnumSourceCompiled");
            var notEqual = Target("EnumSourceNotEqual"); var raw = Target("EnumRawCompiled");
            var sourceGroup = new[] { native, compiled, notEqual, raw };
            var model = new EnumExpressionModel { State = TriggerReadState.Active };
            Context(model, sourceGroup);
            var descriptors = Binding(compiled).Bindings.OfType<Binding>()
                .SelectMany(item => item.Path?.PathParameters.Cast<object>().OfType<PropertyDescriptor>() ?? []);
            var rawValue = Binding(raw).Converter.Convert(new object[] { model }, typeof(object), null!, System.Globalization.CultureInfo.InvariantCulture);
            Check(HasBaml("selectedview.baml", "nativeview.baml", "resources.baml")
                    && Trigger(native).Binding is Binding { Path.Path: "State" }
                    && Binding(compiled).Mode == BindingMode.OneWay
                    && descriptors.Single() is { Name: "State", IsReadOnly: true } source
                    && source.ComponentType == typeof(EnumExpressionModel) && source.PropertyType == typeof(TriggerReadState)
                    && rawValue is TriggerReadState.Active
                    && Trigger(native).Value is TriggerReadState.Active && Trigger(raw).Value is TriggerReadState.Active
                    && Trigger(compiled).Value is string text && text == "True"
                    && sourceGroup.All(target => Match(target, true)),
                "Three BAML pages must preserve typed source observations and raw source-enum objects/native x:Static Value; Models enum names must resolve outside the generated owner's namespace.");

            var sourceMatrix = true;
            foreach (var state in new[] { TriggerReadState.Idle, TriggerReadState.Active, (TriggerReadState)17 })
            {
                model.State = state; Pump();
                sourceMatrix &= sourceGroup.All(target => Match(target, state == TriggerReadState.Active));
            }
            Check(sourceMatrix,
                "Fully qualified source enum equality, inequality and enum-valued conditionals must observe INPC, including an unnamed underlying value, against native comparison.");

            var referenceNative = Target("EnumReferenceNative"); var referenceCompiled = Target("EnumReferenceCompiled");
            Context(model, referenceNative, referenceCompiled);
            var referenceMatrix = true;
            foreach (var visibility in new[] { Visibility.Visible, Visibility.Hidden, Visibility.Collapsed })
            {
                model.Display = visibility; Pump();
                referenceMatrix &= Match(referenceNative, visibility == Visibility.Visible) && Match(referenceCompiled, visibility == Visibility.Visible);
            }
            Check(referenceMatrix && Trigger(referenceNative).Value is Visibility.Visible,
                "Reference assembly enum constants must preserve actual native Visibility enum comparison and notifications.");

            var flagsNative = Target("EnumFlagsNative"); var flagsCompiled = Target("EnumFlagsCompiled");
            var combinedNative = Target("EnumCombinedNative"); var combinedCompiled = Target("EnumCombinedCompiled");
            Context(model, flagsNative, flagsCompiled, combinedNative, combinedCompiled);
            var flagsMatrix = true;
            foreach (var flags in new[] { EnumExpressionFlags.None, EnumExpressionFlags.Read, EnumExpressionFlags.Write, EnumExpressionFlags.ReadWrite, (EnumExpressionFlags)4 })
            {
                model.Permissions = flags; Pump();
                var hasRead = (flags & EnumExpressionFlags.Read) == EnumExpressionFlags.Read;
                var combined = flags == EnumExpressionFlags.ReadWrite;
                flagsMatrix &= Match(flagsNative, hasRead) && Match(flagsCompiled, hasRead)
                    && Match(combinedNative, combined) && Match(combinedCompiled, combined);
            }
            Check(flagsMatrix,
                "Enum bitwise AND and OR constants must match a native flag converter and native exact combined-enum comparison without string or numeric coercion.");

            var nullableNative = Target("EnumNullableNative"); var nullableCompiled = Target("EnumNullableCompiled");
            var nullNative = Target("EnumNullNative"); var nullCompiled = Target("EnumNullCompiled");
            Context(model, nullableNative, nullableCompiled, nullNative, nullCompiled);
            var nullableMatrix = true;
            foreach (var state in new TriggerReadState?[] { null, TriggerReadState.Idle, TriggerReadState.Active, null })
            {
                model.OptionalState = state; Pump();
                nullableMatrix &= Match(nullableNative, state == TriggerReadState.Active) && Match(nullableCompiled, state == TriggerReadState.Active)
                    && Match(nullNative, state is null) && Match(nullCompiled, state is null);
            }
            Check(nullableMatrix,
                "Nullable enum comparisons must keep lifted equality and actual null distinct, matching native enum and x:Null DataTrigger Values.");

            var secondNative = Target("EnumSourceNative"); var secondCompiled = Target("EnumSourceCompiled");
            var replacement = new EnumExpressionModel { State = TriggerReadState.Idle };
            model.State = TriggerReadState.Active; Context(replacement, secondNative, secondCompiled);
            var independent = Match(native, true) && Match(compiled, true) && Match(secondNative, false) && Match(secondCompiled, false);
            Context(replacement, native, compiled); model.State = TriggerReadState.Idle; model.State = TriggerReadState.Active; Pump();
            var retiredIgnored = Match(native, false) && Match(compiled, false);
            replacement.State = TriggerReadState.Active; Pump();
            Check(independent && retiredIgnored && new[] { native, compiled, secondNative, secondCompiled }.All(target => Match(target, true))
                    && ReferenceEquals(native.Style, secondNative.Style) && ReferenceEquals(compiled.Style, secondCompiled.Style),
                "Shared enum-expression Styles must isolate independent roots, observe replacement and detach retired-model notifications.");

            native.Tag = "local"; compiled.Tag = "local";
            replacement.State = TriggerReadState.Idle; Pump();
            var localHeld = Equals(native.Tag, "local") && Equals(compiled.Tag, "local");
            replacement.State = TriggerReadState.Active;
            native.ClearValue(FrameworkElement.TagProperty); compiled.ClearValue(FrameworkElement.TagProperty); Pump();
            Check(localHeld && Match(native, true) && Match(compiled, true),
                "Local values and ClearValue must retain native Style trigger precedence for enum comparisons.");
        }
        finally
        {
            foreach (var target in targets)
            {
                target.Style = null; target.DataContext = null;
                BindingOperations.ClearAllBindings(target);
            }
            selected.Content = null; selected.Resources.Clear(); Pump();
        }
        Check(Application.Current is null && Keyboard.FocusedElement == focus
                && targets.All(target => target.Style is null && target.DataContext is null
                    && PresentationSource.FromVisual(target) is null && !target.IsKeyboardFocusWithin)
                && PresentationSource.FromVisual(selected) is null
                && !AppDomain.CurrentDomain.GetAssemblies().Any(assembly => IsCompiler(assembly.GetName().Name ?? "")),
            "Enum-expression cleanup must stay detached without an Application, visible Window or visual presentation host, focus/input/clipboard operation or runtime compiler.");
    }

    private static void RunDataTriggerExpressions()
    {
        var focus = Keyboard.FocusedElement;
        var selected = new SelectedView();
        var targets = new List<Border>();
        Style Resource(string key) => (Style)selected.FindResource(key);
        Border Target(string key)
        {
            var target = new Border { Style = Resource(key) }; targets.Add(target); return target;
        }
        static DataTrigger Trigger(Border target) => (DataTrigger)target.Style.Triggers[0];
        static MultiBinding Binding(Border target) => (MultiBinding)Trigger(target).Binding;
        static bool Tag(Border target, string value) => Equals(target.Tag, value);
        static void Context(object? value, params Border[] items)
        {
            foreach (var item in items) item.DataContext = value; Pump();
        }
        static string[] Events(string[] source, string prefix)
            => source.Where(token => token.StartsWith(prefix, StringComparison.Ordinal)).Select(token => token[prefix.Length..]).ToArray();
        static bool OrderedPairs(string[] events, string phase)
            => events.Length >= 2 && events.Length % 2 == 0
                && Enumerable.Range(0, events.Length / 2).All(i => events[2 * i] == phase + "-1" && events[2 * i + 1] == phase + "-2");
        try
        {
            var native = Target("NativeExpressionAnd");
            var compact = Target("CompactExpressionAnd");
            var explicitForm = Target("ExplicitExpressionAnd");
            var group = new[] { native, compact, explicitForm };
            var model = new TriggerReadModel { Count = 2 };
            Context(model, group);
            var descriptors = Binding(compact).Bindings.OfType<Binding>()
                .SelectMany(item => item.Path?.PathParameters.Cast<object>().OfType<PropertyDescriptor>() ?? []);
            Check(HasBaml("selectedview.baml", "nativeview.baml", "resources.baml")
                    && group.All(target => Trigger(target).GetType() == typeof(DataTrigger))
                    && Binding(native).Converter is NativeTriggerAndConverter
                    && Binding(compact).Mode == BindingMode.OneWay && Binding(explicitForm).Mode == BindingMode.OneWay
                    && descriptors.Select(item => item.Name).OrderBy(name => name).SequenceEqual(new[] { "IsBusy", "Ready" })
                    && descriptors.All(item => item.ComponentType == typeof(TriggerReadModel) && item.IsReadOnly)
                    && Equals(Trigger(native).Value, Trigger(compact).Value) && Equals(Trigger(native).Value, Trigger(explicitForm).Value),
                "BAML must transport native DataTrigger/MultiBinding and both expression forms with the Style's typed observations and unchanged Value.");

            bool allCombinations = true;
            foreach (var busy in new[] { false, true }) foreach (var ready in new[] { false, true })
            {
                model.IsBusy = busy; model.Ready = ready; Pump();
                allCombinations &= group.All(target => Tag(target, busy && ready ? "match" : "idle"));
            }
            Check(allCombinations, "Both INPC inputs must cover all four conjunction combinations against the native converter.");

            var secondGroup = new[] { Target("NativeExpressionAnd"), Target("CompactExpressionAnd"), Target("ExplicitExpressionAnd") };
            var second = new TriggerReadModel { IsBusy = false, Ready = true };
            Context(second, secondGroup);
            var separate = group.All(target => Tag(target, "match")) && secondGroup.All(target => Tag(target, "idle"));
            Context(second, group); model.IsBusy = false; model.Ready = false; Pump();
            var retiredIgnored = group.All(target => Tag(target, "idle"));
            second.IsBusy = true; Pump();
            Check(separate && retiredIgnored && group.Concat(secondGroup).All(target => Tag(target, "match"))
                    && Enumerable.Range(0, 3).All(i => ReferenceEquals(group[i].Style, secondGroup[i].Style)),
                "Shared Styles must keep independent instances, replacement and retired-root notifications isolated.");

            foreach (var target in group) target.Tag = "local";
            second.Ready = false; Pump(); var localHeld = group.All(target => Tag(target, "local"));
            second.Ready = true;
            foreach (var target in group) target.ClearValue(FrameworkElement.TagProperty);
            Pump();
            Check(localHeld && group.All(target => Tag(target, "match")),
                "Local values must override expression triggers and ClearValue restore current native trigger precedence.");

            var nativeNumber = Target("NativeExpressionNumber"); var compiledNumber = Target("CompiledExpressionNumber");
            second.Count = 2; Context(second, nativeNumber, compiledNumber);
            var numberMatched = Tag(nativeNumber, "three") && Tag(compiledNumber, "three");
            var numberBinding = Binding(compiledNumber);
            var rawNumber = numberBinding.Converter.Convert(new object[] { second }, typeof(object), null!, System.Globalization.CultureInfo.InvariantCulture);
            second.Count = 3; Pump();
            Check(numberMatched && Tag(nativeNumber, "idle") && Tag(compiledNumber, "idle")
                    && rawNumber is int number && number == 3
                    && numberBinding.StringFormat == "{0:D2}" && Equals(numberBinding.FallbackValue, "missing")
                    && Equals(Trigger(nativeNumber).Value, "3") && Equals(Trigger(compiledNumber).Value, "3"),
                "Untargeted expressions must return raw numeric objects for native string-Value comparison; StringFormat remains ineffective metadata for object targets.");

            var nativeNull = Target("NativeExpressionNull"); var compiledNull = Target("CompiledExpressionNull");
            second.Missing = null; Context(second, nativeNull, compiledNull);
            var nullLeaf = Tag(nativeNull, "null") && Tag(compiledNull, "null");
            second.Missing = "present"; Pump(); var nonNullLeaf = Tag(nativeNull, "idle") && Tag(compiledNull, "idle");
            Context(null, nativeNull, compiledNull);
            var unsetDefaultNull = Tag(nativeNull, "null") && Tag(compiledNull, "null");
            var duck = new TriggerExpressionWrongRoot(); Context(duck, nativeNull, compiledNull);
            var typedNullBoundary = Tag(nativeNull, "idle") && Tag(compiledNull, "null");
            var reads = duck.Reads;
            var rejected = Binding(compiledNull).Converter.Convert(new object[] { duck }, typeof(object), null!, System.Globalization.CultureInfo.InvariantCulture);
            var nativeFallback = Target("NativeExpressionFallback"); var compiledFallback = Target("CompiledExpressionFallback");
            Context(null, nativeFallback, compiledFallback);
            var fallbackMatched = Tag(nativeFallback, "fallback") && Tag(compiledFallback, "fallback");
            second.Text = "normal"; Context(second, nativeFallback, compiledFallback);
            Check(nullLeaf && nonNullLeaf && unsetDefaultNull && typedNullBoundary
                    && ReferenceEquals(rejected, DependencyProperty.UnsetValue) && duck.Reads == reads
                    && fallbackMatched && Tag(nativeFallback, "idle") && Tag(compiledFallback, "idle")
                    && Equals(Binding(compiledFallback).FallbackValue, "sentinel"),
                "Null/Unset must keep native untargeted default-null matching and literal fallback; a duck root is an explicit typed-contract difference, never an assumed automatic nonmatch.");

            var nativeAction = new Border(); var compiledAction = new Border(); targets.Add(nativeAction); targets.Add(compiledAction);
            var actionModel = new TriggerReadModel { IsBusy = true, Ready = true };
            nativeAction.DataContext = actionModel; compiledAction.DataContext = actionModel;
            TriggerReadActionLog.Start();
            nativeAction.Style = Resource("NativeExpressionAction"); compiledAction.Style = Resource("CompiledExpressionAction"); Pump();
            var initialEvents = TriggerReadActionLog.Stop();
            var initialNative = Events(initialEvents, "expr-native-"); var initialCompiled = Events(initialEvents, "expr-compiled-");
            var initialMatched = Tag(nativeAction, "match") && Tag(compiledAction, "match");
            TriggerReadActionLog.Start(); actionModel.Ready = false; Pump();
            var exitEvents = TriggerReadActionLog.Stop(); var exitNative = Events(exitEvents, "expr-native-"); var exitCompiled = Events(exitEvents, "expr-compiled-");
            var exited = Tag(nativeAction, "idle") && Tag(compiledAction, "idle");
            TriggerReadActionLog.Start(); actionModel.Ready = true; Pump();
            var enterEvents = TriggerReadActionLog.Stop(); var enterNative = Events(enterEvents, "expr-native-"); var enterCompiled = Events(enterEvents, "expr-compiled-");
            Check(initialMatched && exited && Tag(nativeAction, "match") && Tag(compiledAction, "match")
                    && initialNative.SequenceEqual(initialCompiled) && OrderedPairs(initialNative, "enter")
                    && exitNative.SequenceEqual(exitCompiled) && OrderedPairs(exitNative, "exit")
                    && enterNative.SequenceEqual(enterCompiled) && OrderedPairs(enterNative, "enter"),
                "Native DataTrigger/MultiBinding and compiled expressions must preserve action invocation sequence per phase, without a universal initial count or animation timing claim. "
                    + $"initialN=[{string.Join(",", initialNative)}],initialC=[{string.Join(",", initialCompiled)}]; "
                    + $"exitN=[{string.Join(",", exitNative)}],exitC=[{string.Join(",", exitCompiled)}]; "
                    + $"enterN=[{string.Join(",", enterNative)}],enterC=[{string.Join(",", enterCompiled)}].");
        }
        finally
        {
            TriggerReadActionLog.Stop();
            foreach (var target in targets)
            {
                target.Style = null; target.BeginAnimation(UIElement.OpacityProperty, null);
                target.DataContext = null; BindingOperations.ClearAllBindings(target);
            }
            selected.Content = null; selected.Resources.Clear(); Pump();
        }
        Check(Application.Current is null && Keyboard.FocusedElement == focus
                && targets.All(target => target.Style is null && target.DataContext is null
                    && PresentationSource.FromVisual(target) is null && !target.IsKeyboardFocusWithin)
                && PresentationSource.FromVisual(selected) is null
                && !AppDomain.CurrentDomain.GetAssemblies().Any(assembly => IsCompiler(assembly.GetName().Name ?? "")),
            "Expression-trigger cleanup must remain detached with no Application, visible Window or visual presentation host, focus/input/clipboard operation or runtime compiler.");
    }

    private static void RunDataTriggerReads()
    {
        var focus = Keyboard.FocusedElement;
        var selected = new SelectedView();
        var nativeA = Find<Border>(selected, "NativeTriggerRead");
        var compiledA = Find<Border>(selected, "CompiledTriggerRead");
        var targets = new List<Border> { nativeA, compiledA };
        Style Style(string name) => (Style)selected.FindResource(name);
        Border Target(string name)
        {
            var target = new Border { Style = Style(name) };
            targets.Add(target);
            return target;
        }
        static DataTrigger Trigger(Style style, int index = 0) => (DataTrigger)style.Triggers[index];
        static PropertyDescriptor Source(DataTrigger trigger)
            => ((Binding)trigger.Binding).Path.PathParameters[0] as PropertyDescriptor
                ?? throw new InvalidOperationException("Compiled trigger lost its typed property descriptor.");
        static bool Tag(Border target, string expected) => Equals(target.Tag, expected);
        static bool Pair(Border native, Border compiled, string expected)
            => Tag(native, expected) && Tag(compiled, expected);
        static void Context(Border native, Border compiled, object? value)
        {
            native.DataContext = value;
            compiled.DataContext = value;
            Pump();
        }
        try
        {
            var nativeBusy = nativeA.Style;
            var compiledBusy = compiledA.Style;
            var nativeTrigger = Trigger(nativeBusy);
            var compiledTrigger = Trigger(compiledBusy);
            var busySource = Source(compiledTrigger);
            Check(HasBaml("selectedview.baml", "nativeview.baml", "resources.baml")
                    && nativeTrigger.GetType() == typeof(DataTrigger) && compiledTrigger.GetType() == typeof(DataTrigger)
                    && nativeTrigger.Binding is Binding { Path.Path: "IsBusy" }
                    && compiledTrigger.Binding is Binding { Mode: BindingMode.OneWay }
                    && Equals(nativeTrigger.Value, compiledTrigger.Value)
                    && busySource.ComponentType == typeof(SmokeModel) && busySource.PropertyType == typeof(bool)
                    && busySource.IsReadOnly
                    && Source(Trigger(Style("CompiledComparisonRead"))).ComponentType == typeof(TriggerReadModel)
                    && Source(Trigger(Style("CompiledOneTimeRead"))).ComponentType == typeof(PlainTriggerReadModel),
                "Actual BAML triggers must preserve native Value/BindingBase and each Style's own typed source contract.");

            var nativeComparison = Target("NativeComparisonRead");
            var compiledComparison = Target("CompiledComparisonRead");
            var comparison = new TriggerReadModel();
            Context(nativeComparison, compiledComparison, comparison);
            bool Compare(string tag, string tip, double width, double height)
                => Pair(nativeComparison, compiledComparison, tag)
                    && Equals(nativeComparison.ToolTip, tip) && Equals(compiledComparison.ToolTip, tip)
                    && nativeComparison.Width == width && compiledComparison.Width == width
                    && nativeComparison.Height == height && compiledComparison.Height == height;
            var initialComparison = Compare("off", "off", 10, 10);
            comparison.IsBusy = true; comparison.Text = "ready";
            comparison.State = TriggerReadState.Active; comparison.Missing = null;
            Pump();
            var allMatched = Compare("bool", "string", 20, 30);
            comparison.IsBusy = false; comparison.Text = "READY";
            comparison.State = TriggerReadState.Idle; comparison.Missing = string.Empty;
            Pump();
            Check(initialComparison && allMatched && Compare("off", "off", 10, 10),
                "Native DataTrigger comparison must retain bool, case-sensitive string, enum and null semantics without generated coercion.");

            var nativeB = Target("NativeBusyRead");
            var compiledB = Target("CompiledBusyRead");
            var first = new SmokeModel { IsBusy = true };
            var second = new SmokeModel { IsBusy = false };
            Context(nativeA, compiledA, first);
            Context(nativeB, compiledB, second);
            var independent = Pair(nativeA, compiledA, "busy") && Pair(nativeB, compiledB, "idle");
            first.IsBusy = false; second.IsBusy = true; Pump();
            Check(independent && Pair(nativeA, compiledA, "idle") && Pair(nativeB, compiledB, "busy")
                    && ReferenceEquals(nativeA.Style, nativeB.Style) && ReferenceEquals(compiledA.Style, compiledB.Style),
                "Two independent targets sharing each sealed Style must observe only their own model notifications.");

            var replacement = new SmokeModel { IsBusy = true };
            Context(nativeA, compiledA, replacement);
            first.IsBusy = true; first.IsBusy = false; Pump();
            var replacementHeld = Pair(nativeA, compiledA, "busy");
            replacement.IsBusy = false; Pump();
            Check(replacementHeld && Pair(nativeA, compiledA, "idle") && Pair(nativeB, compiledB, "busy"),
                "Root replacement must detach retired notifications and keep the other shared-Style target independent.");

            nativeA.Tag = "local"; compiledA.Tag = "local";
            replacement.IsBusy = true; Pump();
            var localHeld = Pair(nativeA, compiledA, "local");
            nativeA.ClearValue(FrameworkElement.TagProperty); compiledA.ClearValue(FrameworkElement.TagProperty);
            Pump();
            Check(localHeld && Pair(nativeA, compiledA, "busy"),
                "A local value must override the trigger and ClearValue must restore its current native precedence.");

            var nativeAction = new Border(); var compiledAction = new Border();
            targets.Add(nativeAction); targets.Add(compiledAction);
            var actionModel = new SmokeModel { IsBusy = true };
            nativeAction.DataContext = actionModel; compiledAction.DataContext = actionModel;
            TriggerReadActionLog.Start();
            nativeAction.Style = Style("NativeActionRead"); compiledAction.Style = Style("CompiledActionRead");
            Pump();
            var initialActionMatch = Pair(nativeAction, compiledAction, "busy");
            actionModel.IsBusy = false; Pump();
            var exitMatch = Pair(nativeAction, compiledAction, "idle");
            actionModel.IsBusy = true; Pump();
            var events = TriggerReadActionLog.Stop();
            // Native behavior for this fixture's style application, not a universal event-count guarantee.
            var expected = new[] { "enter-1", "enter-2", "enter-1", "enter-2", "exit-1", "exit-2", "enter-1", "enter-2" };
            var nativeEvents = events.Where(token => token.StartsWith("native-", StringComparison.Ordinal)).Select(token => token[7..]);
            var compiledEvents = events.Where(token => token.StartsWith("compiled-", StringComparison.Ordinal)).Select(token => token[9..]);
            Check(initialActionMatch && exitMatch && Pair(nativeAction, compiledAction, "busy")
                    && nativeEvents.SequenceEqual(expected) && compiledEvents.SequenceEqual(expected)
                    && nativeEvents.SequenceEqual(compiledEvents),
                "Native BeginStoryboard clock allocation must preserve action invocation order for initial match and true/false transitions; no animation-timing claim. "
                    + $"initial={initialActionMatch}; exit={exitMatch}; final={Pair(nativeAction, compiledAction, "busy")}; "
                    + $"native=[{string.Join(",", nativeEvents)}]; compiled=[{string.Join(",", compiledEvents)}].");

            var nativeOnce = Target("NativeOneTimeRead");
            var compiledOnce = Target("CompiledOneTimeRead");
            var plain = new PlainTriggerReadModel { IsBusy = true };
            Context(nativeOnce, compiledOnce, plain);
            var initialOnce = Pair(nativeOnce, compiledOnce, "busy");
            plain.IsBusy = false; Pump();
            var snapshotHeld = Pair(nativeOnce, compiledOnce, "busy");
            Context(nativeOnce, compiledOnce, new PlainTriggerReadModel { IsBusy = false });
            var newContextObserved = Pair(nativeOnce, compiledOnce, "idle");
            Context(nativeOnce, compiledOnce, null);
            var nullFallback = Pair(nativeOnce, compiledOnce, "idle");
            Context(nativeOnce, compiledOnce, new object());
            var wrongRootFallback = Pair(nativeOnce, compiledOnce, "idle");
            Context(nativeOnce, compiledOnce, new PlainTriggerReadModel { IsBusy = true });
            Check(initialOnce && snapshotHeld && newContextObserved && nullFallback && wrongRootFallback
                    && Pair(nativeOnce, compiledOnce, "busy")
                    && Trigger(compiledOnce.Style).Binding is Binding { Mode: BindingMode.OneTime, FallbackValue: "False" },
                "OneTime POCO snapshots, context replacement and explicit null/wrong-root fallback must match native DataTrigger behavior.");
        }
        finally
        {
            TriggerReadActionLog.Stop();
            foreach (var target in targets)
            {
                target.Style = null;
                target.BeginAnimation(UIElement.OpacityProperty, null);
                target.DataContext = null;
                BindingOperations.ClearAllBindings(target);
            }
            selected.Content = null;
            selected.Resources.Clear();
            Pump();
        }
        Check(Application.Current is null && Keyboard.FocusedElement == focus
                && targets.All(target => target.Style is null && target.DataContext is null
                    && PresentationSource.FromVisual(target) is null && !target.IsKeyboardFocusWithin)
                && PresentationSource.FromVisual(selected) is null
                && !AppDomain.CurrentDomain.GetAssemblies().Any(assembly => IsCompiler(assembly.GetName().Name ?? "")),
            "Cleanup must stay detached with no Application, visible Window or visual presentation host, focus/input/clipboard operation or loaded runtime compiler.");
    }
}
}

namespace Wxsg.NativePackageSmoke.Models
{
    [Flags]
    public enum EnumExpressionFlags : uint { None = 0, Read = 1, Write = 2, ReadWrite = Read | Write }

    public sealed class EnumExpressionModel : INotifyPropertyChanged
    {
        private TriggerReadState state;
        private EnumExpressionFlags permissions;
        private TriggerReadState? optionalState;
        private Visibility display;
        public TriggerReadState State { get => state; set { state = value; Changed(); } }
        public EnumExpressionFlags Permissions { get => permissions; set { permissions = value; Changed(); } }
        public TriggerReadState? OptionalState { get => optionalState; set { optionalState = value; Changed(); } }
        public Visibility Display { get => display; set { display = value; Changed(); } }
        public event PropertyChangedEventHandler? PropertyChanged;
        private void Changed([CallerMemberName] string? name = null)
            => PropertyChanged?.Invoke(this, new PropertyChangedEventArgs(name));
    }

    public sealed class NativeEnumFlagConverter : IValueConverter
    {
        public object Convert(object value, Type targetType, object parameter, System.Globalization.CultureInfo culture)
            => value is EnumExpressionFlags flags ? (flags & EnumExpressionFlags.Read) == EnumExpressionFlags.Read : DependencyProperty.UnsetValue;
        public object ConvertBack(object value, Type targetType, object parameter, System.Globalization.CultureInfo culture)
            => throw new NotSupportedException();
    }

    public enum TriggerReadState { Idle, Active }

    public sealed class TriggerReadModel : INotifyPropertyChanged
    {
        private bool busy;
        private bool ready;
        private int count;
        private string? text = "not ready";
        private TriggerReadState state;
        private string? missing = "present";
        public bool IsBusy { get => busy; set { busy = value; Changed(); } }
        public bool Ready { get => ready; set { ready = value; Changed(); } }
        public int Count { get => count; set { count = value; Changed(); } }
        public string? Text { get => text; set { text = value; Changed(); } }
        public TriggerReadState State { get => state; set { state = value; Changed(); } }
        public string? Missing { get => missing; set { missing = value; Changed(); } }
        public event PropertyChangedEventHandler? PropertyChanged;
        private void Changed([CallerMemberName] string? name = null)
            => PropertyChanged?.Invoke(this, new PropertyChangedEventArgs(name));
    }

    public sealed class NativeTriggerAndConverter : IMultiValueConverter
    {
        public object Convert(object[] values, Type targetType, object parameter, System.Globalization.CultureInfo culture)
            => values.Length == 2 && values[0] is bool a && values[1] is bool b ? a && b : DependencyProperty.UnsetValue;
        public object[] ConvertBack(object value, Type[] targetTypes, object parameter, System.Globalization.CultureInfo culture)
            => throw new NotSupportedException();
    }
    public sealed class NativeTriggerNumberConverter : IMultiValueConverter
    {
        public object Convert(object[] values, Type targetType, object parameter, System.Globalization.CultureInfo culture)
            => values.Length == 1 && values[0] is int count ? count + 1 : DependencyProperty.UnsetValue;
        public object[] ConvertBack(object value, Type[] targetTypes, object parameter, System.Globalization.CultureInfo culture)
            => throw new NotSupportedException();
    }
    public sealed class NativeTriggerIdentityConverter : IMultiValueConverter
    {
        public object Convert(object[] values, Type targetType, object parameter, System.Globalization.CultureInfo culture)
            => values.Length == 1 ? values[0] : DependencyProperty.UnsetValue;
        public object[] ConvertBack(object value, Type[] targetTypes, object parameter, System.Globalization.CultureInfo culture)
            => throw new NotSupportedException();
    }
    public sealed class TriggerExpressionWrongRoot
    {
        public int Reads;
        public string Missing { get { Reads++; return "duck"; } }
    }

    public sealed class PlainTriggerReadModel { public bool IsBusy { get; set; } }

    // Explicit test recorder: AllocateClock observes native BeginStoryboard invocation only.
    public static class TriggerReadActionLog
    {
        private static readonly List<string> entries = [];
        private static bool recording;
        public static void Start() { entries.Clear(); recording = true; }
        public static void Record(string token) { if (recording) entries.Add(token); }
        public static string[] Stop() { recording = false; return entries.ToArray(); }
    }

    public sealed class TriggerReadAnimation : AnimationTimeline
    {
        public static readonly DependencyProperty TokenProperty = DependencyProperty.Register(
            nameof(Token), typeof(string), typeof(TriggerReadAnimation), new PropertyMetadata(string.Empty));
        public string Token { get => (string)GetValue(TokenProperty); set => SetValue(TokenProperty, value); }
        public override Type TargetPropertyType => typeof(double);
        public override object GetCurrentValue(object defaultOriginValue, object defaultDestinationValue, AnimationClock animationClock)
            => defaultOriginValue;
        protected override Clock AllocateClock()
        {
            TriggerReadActionLog.Record(Token);
            return base.AllocateClock();
        }
        protected override Freezable CreateInstanceCore() => new TriggerReadAnimation();
    }
}
