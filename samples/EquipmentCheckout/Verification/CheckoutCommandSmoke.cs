using System.Collections.ObjectModel;
using System.Windows;
using System.Windows.Automation;
using System.Windows.Automation.Peers;
using System.Windows.Automation.Provider;
using System.Windows.Controls;
using System.Windows.Data;
using System.Windows.Input;
using System.Windows.Media;
using System.Windows.Navigation;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;

namespace EquipmentCheckout.Verification;

public sealed record CommandProbeSelection(int CheckoutId, int Quantity);

public sealed partial class CommandProbeDraft : ObservableObject
{
    [ObservableProperty]
    [NotifyCanExecuteChangedFor(nameof(SubmitCommand))]
    public partial bool CanSubmitDraft { get; set; }

    [ObservableProperty]
    public partial Color StatusColor { get; set; }

    [ObservableProperty]
    public partial Color AlternateStatusColor { get; set; }

    internal List<CommandProbeSelection> Submitted { get; } = [];

    private bool CanSubmit(CommandProbeSelection? selection)
        => CanSubmitDraft && selection is { Quantity: > 0 };

    [RelayCommand(CanExecute = nameof(CanSubmit))]
    private void Submit(CommandProbeSelection? selection)
    {
        if (selection is null)
            throw new InvalidOperationException("A checkout command requires a selection.");
        Submitted.Add(selection);
    }
}

public enum CheckoutFilter { All, Returned }

public sealed partial class CommandProbeModel : ObservableObject
{
    [ObservableProperty]
    public partial CommandProbeDraft? Draft { get; set; }

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(SelectedCheckoutId))]
    public partial CommandProbeSelection? Selection { get; set; }

    public int SelectedCheckoutId => Selection?.CheckoutId ?? 0;
    internal int OpenedCheckoutId { get; private set; }

    [RelayCommand]
    private void OpenCheckout(int id) => OpenedCheckoutId = id;

    internal CheckoutFilter Filter { get; private set; }

    [RelayCommand]
    private void SetFilter(CheckoutFilter filter) => Filter = filter;

    public ObservableCollection<CommandProbeDraft?> RecentDrafts { get; } = [null];
    public ObservableCollection<CommandProbeSelection?> RecentSelections { get; } = [null];
}

public partial class StockCommandProbe : UserControl
{
    public StockCommandProbe() => InitializeComponent();
}

public partial class CompiledCommandProbe : UserControl
{
    public CompiledCommandProbe() => InitializeComponent();
}

public sealed class CheckoutShortcutInput : TextBox
{
    public CommandProbeDraft ShortcutDraft { get; } = new() { CanSubmitDraft = true };
}

public sealed class CheckoutActionHost : ContentControl { }

internal static class CheckoutCommandSmoke
{
    internal static void Run()
    {
        Exercise(new StockCommandProbe(), "stock", compiled: false);
        Exercise(new CompiledCommandProbe(), "compiled", compiled: true);
        ExerciseShortcut(new StockCommandProbe(), "stock", compiled: false);
        ExerciseShortcut(new CompiledCommandProbe(), "compiled", compiled: true);
        ExerciseDraftBrushes(new StockCommandProbe(), "stock", compiled: false);
        ExerciseDraftBrushes(new CompiledCommandProbe(), "compiled", compiled: true);
        ExerciseDraftBrushes(new StockCommandProbe(), "stock merged dictionary", compiled: false, namePrefix: "Merged");
        ExerciseDraftBrushes(new CompiledCommandProbe(), "compiled merged dictionary", compiled: true, namePrefix: "Merged");
        ExerciseDraftBrushes(new StockCommandProbe(), "stock inline dictionary", compiled: false, namePrefix: "Inline");
        ExerciseDraftBrushes(new CompiledCommandProbe(), "compiled inline dictionary", compiled: true, namePrefix: "Inline");
        var stockDynamic = ExerciseDynamicDraftBrushes(new StockCommandProbe(), "stock", compiled: false);
        var compiledDynamic = ExerciseDynamicDraftBrushes(new CompiledCommandProbe(), "compiled", compiled: true);
        Require(stockDynamic.SequenceEqual(compiledDynamic),
            "Dynamic brush binding colors and consumer contexts must match stock WPF through dictionary changes.");
        ExerciseDynamicDraftTemplate(new StockCommandProbe(), "stock", compiled: false);
        ExerciseDynamicDraftTemplate(new CompiledCommandProbe(), "compiled", compiled: true);
        ExerciseTemplateOwner(new StockCommandProbe(), typed: false);
        ExerciseTemplateOwner(new CompiledCommandProbe(), typed: true);
        ExerciseTemplateOwner(new StockCommandProbe(), typed: false, merged: true);
        ExerciseTemplateOwner(new CompiledCommandProbe(), typed: true, merged: true);
        Console.WriteLine("PASS  stock and compiled template commands followed their own row and owner in local and shared templates.");
        Console.WriteLine("PASS  stock and compiled controls follow their current checkout draft");
    }

    private static void Exercise(UserControl view, string variant, bool compiled)
    {
        var old = new CommandProbeDraft();
        var initial = new CommandProbeSelection(14, 3);
        var model = new CommandProbeModel();
        model.RecentDrafts[0] = old;
        model.RecentSelections[0] = initial;
        view.DataContext = model;
        using var window = new HeadlessWindow(view, 320, 160);
        var accent = AppSmoke.Named<Border>(view, "StringAccent");
        var componentKey = new ComponentResourceKey(typeof(CheckoutActionHost), "CheckoutTestAccent");
        Require(accent.Background is SolidColorBrush literal && literal.Color == Colors.SeaGreen &&
                accent.TryFindResource(componentKey) is SolidColorBrush component && component.Color == Colors.OrangeRed,
            "The component key must coexist with the earlier literal accent under WPF merge precedence.");
        Console.WriteLine($"{variant}: string and component accent keys resolved independently.");
        var submit = AppSmoke.Named<Button>(view, "SubmitDraft");
        var invoke = (IInvokeProvider)new ButtonAutomationPeer(submit).GetPattern(PatternInterface.Invoke);

        CheckTarget(old, initial, enabled: false);
        CheckDisabled();
        old.CanSubmitDraft = true;
        Refresh();
        CheckTarget(old, initial, enabled: true);
        Click();
        Require(old.Submitted.Count == 1 && ReferenceEquals(old.Submitted[0], initial),
            "The actual WPF button invokes the generated Toolkit command with the original parameter.");

        var invalid = new CommandProbeSelection(14, 0);
        model.RecentSelections[0] = invalid;
        Refresh();
        CheckTarget(old, invalid, enabled: false);
        CheckDisabled();
        model.RecentSelections[0] = null;
        Refresh();
        CheckTarget(old, null, enabled: false);
        CheckDisabled();

        var replacement = new CommandProbeDraft();
        var current = new CommandProbeSelection(31, 2);
        model.RecentDrafts[0] = replacement;
        model.RecentSelections[0] = current;
        Refresh();
        CheckTarget(replacement, current, enabled: false);
        old.CanSubmitDraft = false;
        old.CanSubmitDraft = true;
        Refresh();
        CheckDisabled();

        replacement.CanSubmitDraft = true;
        Refresh();
        CheckTarget(replacement, current, enabled: true);
        invoke.Invoke();
        replacement.CanSubmitDraft = false;
        Refresh();
        Require(replacement.Submitted.Count == 0 && old.Submitted.Count == 1,
            "A command disabled before the queued click executes receives no submission.");

        replacement.CanSubmitDraft = true;
        Refresh();
        Click();
        Require(replacement.Submitted.Count == 1 && ReferenceEquals(replacement.Submitted[0], current) &&
            old.Submitted.Count == 1, "The button reaches the replacement, with no write to the retired draft.");

        model.RecentDrafts[0] = null;
        Refresh();
        Require(submit.Command is null, "Removing the draft detaches its command from the button.");
        model.RecentDrafts[0] = replacement;
        Refresh();
        CheckTarget(replacement, current, enabled: true);
        Click();
        Require(replacement.Submitted.Count == 2 && ReferenceEquals(replacement.Submitted[1], current),
            "The button binds to the same command correctly after detaching and reattaching.");
        Console.WriteLine($"{variant}: indexed command identity and parameters, can-execute notifications, and queued click passed.");

        void CheckTarget(CommandProbeDraft draft, CommandProbeSelection? selection, bool enabled)
        {
            var command = submit.GetBindingExpression(Button.CommandProperty);
            var parameter = submit.GetBindingExpression(Button.CommandParameterProperty);
            Require(ReferenceEquals(submit.Command, draft.SubmitCommand) &&
                ReferenceEquals(submit.CommandParameter, selection) && submit.IsEnabled == enabled &&
                command is { Status: BindingStatus.Active } && parameter is { Status: BindingStatus.Active },
                "The button must use the active command and parameter to determine whether it is enabled.");
            Require((command!.ParentBinding.Path.PathParameters.Count > 0) == compiled &&
                (parameter!.ParentBinding.Path.PathParameters.Count > 0) == compiled,
                "The expected stock or typed path owns each native WPF binding expression.");
        }

        void CheckDisabled()
        {
            Require(!submit.IsEnabled, "The command should disable the native WPF button.");
            try
            {
                invoke.Invoke();
                throw new InvalidOperationException("The disabled WPF button accepted an invoke request.");
            }
            catch (ElementNotEnabledException) { }
        }

        void Click()
        {
            invoke.Invoke();
            Refresh();
        }
    }

    private static void ExerciseShortcut(UserControl view, string variant, bool compiled)
    {
        var first = new CommandProbeDraft { CanSubmitDraft = true };
        var selection = new CommandProbeSelection(17, 1);
        var model = new CommandProbeModel { Draft = first, Selection = selection };
        view.DataContext = model;
        using var window = new HeadlessWindow(view, 320, 160);
        var target = AppSmoke.Named<CheckoutShortcutInput>(view, "ShortcutInput");
        var shortcut = FindShortcut(Key.F9);
        var namedShortcut = FindShortcut(Key.F8);
        var source = PresentationSource.FromVisual(target)
            ?? throw new InvalidOperationException("The shortcut input requires a presentation source.");

        CheckTarget(first, selection);
        var openShortcut = FindShortcut(Key.F6);
        OpenSelectedCheckout(selection.CheckoutId);
        var filterShortcut = FindShortcut(Key.F7);
        Require(filterShortcut.CommandParameter is CheckoutFilter.Returned && PressShortcut(filterShortcut) &&
                model.Filter == CheckoutFilter.Returned,
            "The WPF shortcut must pass the boxed x:Static enum to the generated Toolkit command.");

        Require(PressShortcut(shortcut) && first.Submitted is [var submitted] && ReferenceEquals(selection, submitted),
            "The WPF key binding invokes the active draft with the exact selection.");

        model.Selection = new CommandProbeSelection(17, 0);
        Refresh();
        Require(PressShortcut(shortcut) && first.Submitted.Count == 1,
            "WPF must match the shortcut and refuse to submit an invalid selection.");
        first.CanSubmitDraft = false;
        model.Selection = selection;
        Refresh();
        Require(PressShortcut(shortcut) && first.Submitted.Count == 1,
            "WPF must match the shortcut and respect CanExecute after it changes.");

        var replacement = new CommandProbeDraft { CanSubmitDraft = true };
        var current = new CommandProbeSelection(22, 3);
        model.Draft = replacement;
        model.Selection = current;
        first.CanSubmitDraft = true;
        Refresh();
        CheckTarget(replacement, current);
        OpenSelectedCheckout(current.CheckoutId);
        Require(PressShortcut(shortcut) && replacement.Submitted is [var firstReplacement] &&
            ReferenceEquals(current, firstReplacement) && first.Submitted.Count == 1,
            "The shortcut follows draft replacement and never returns to the previous draft.");

        view.DataContext = null;
        Refresh();
        Require(shortcut.Command is null && shortcut.CommandParameter is null,
            "Clearing the owner's data context clears both key binding targets.");
        PressShortcut(shortcut);
        Require(replacement.Submitted.Count == 1 && first.Submitted.Count == 1,
            "A detached owner cannot invoke its former draft.");

        var final = new CommandProbeDraft { CanSubmitDraft = true };
        view.DataContext = new CommandProbeModel { Draft = final, Selection = selection };
        Refresh();
        CheckTarget(final, selection);
        Require(PressShortcut(shortcut) && final.Submitted is [var last] && ReferenceEquals(selection, last) &&
            replacement.Submitted.Count == 1 && first.Submitted.Count == 1,
            "The shortcut uses the new data context after the old one is detached.");
        var namedCommand = BindingOperations.GetBindingExpression(namedShortcut, InputBinding.CommandProperty);
        Require(namedCommand is { Status: BindingStatus.Active, ParentBinding.ElementName: "ShortcutInput" } &&
            ReferenceEquals(namedShortcut.Command, target.ShortcutDraft.SubmitCommand) &&
            ReferenceEquals(namedShortcut.CommandParameter, selection),
            "F8 resolves its command on the named input and its parameter on the active checkout.");
        Require(PressShortcut(namedShortcut) && target.ShortcutDraft.Submitted is [var namedSelection] &&
            ReferenceEquals(namedSelection, selection) && final.Submitted.Count == 1,
            "The named F8 command receives the exact selection and does not invoke the F9 draft.");
        Console.WriteLine($"{variant}: routed F8 and F9, named command, CanExecute, and data context changes passed.");

        void OpenSelectedCheckout(int expectedId)
        {
            Require(openShortcut.CommandParameter is int id && id == expectedId && PressShortcut(openShortcut) &&
                model.OpenedCheckoutId == expectedId, "F6 must open the selected checkout using its current integer ID.");
        }

        KeyBinding FindShortcut(Key key) => view.InputBindings.OfType<KeyBinding>().Single(binding =>
            binding.Gesture is KeyGesture { Modifiers: ModifierKeys.None } gesture && gesture.Key == key);

        void CheckTarget(CommandProbeDraft draft, CommandProbeSelection parameter)
        {
            var command = BindingOperations.GetBindingExpression(shortcut, InputBinding.CommandProperty);
            var argument = BindingOperations.GetBindingExpression(shortcut, InputBinding.CommandParameterProperty);
            Require(ReferenceEquals(shortcut.Command, draft.SubmitCommand) &&
                ReferenceEquals(shortcut.CommandParameter, parameter) &&
                command is { Status: BindingStatus.Active } && argument is { Status: BindingStatus.Active },
                "The key binding receives its command and parameter from its owner.");
            Require(command?.ParentBinding.Path.PathParameters.Count == (compiled ? 2 : 0) &&
                argument?.ParentBinding.Path.PathParameters.Count == (compiled ? 1 : 0),
                "The original stock or typed binding remains active on the key binding.");
        }

        bool PressShortcut(KeyBinding binding)
        {
            var authoredGesture = (KeyGesture)binding.Gesture;
            var keyDown = new KeyEventArgs(Keyboard.PrimaryDevice, source, Environment.TickCount, authoredGesture.Key)
            {
                RoutedEvent = Keyboard.KeyDownEvent
            };
            // KeyGesture.Matches reads the host keyboard modifiers even for a synthetic
            // event. Use an event-specific matcher and keep WPF's command routing.
            binding.Gesture = new ShortcutProbeGesture(authoredGesture, keyDown);
            try
            {
                target.RaiseEvent(keyDown);
            }
            finally
            {
                binding.Gesture = authoredGesture;
            }
            Refresh();
            return keyDown.Handled;
        }
    }

    private sealed class ShortcutProbeGesture(KeyGesture authored, KeyEventArgs expected)
        : KeyGesture(authored.Key, authored.Modifiers)
    {
        public override bool Matches(object targetElement, InputEventArgs inputEventArgs) =>
            ReferenceEquals(inputEventArgs, expected);
    }

    private static void ExerciseDraftBrushes(UserControl view, string variant, bool compiled, string namePrefix = "")
    {
        using var window = new HeadlessWindow(view, 320, 160);
        view.DataContext = new CommandProbeModel { Draft = new CommandProbeDraft { StatusColor = Colors.Purple } };
        var first = AppSmoke.Named<Border>(view, namePrefix + "FirstDraft");
        var second = AppSmoke.Named<Border>(view, namePrefix + "SecondDraft");
        var firstBrush = (SolidColorBrush)first.Background;
        var secondBrush = (SolidColorBrush)second.Background;
        Require(!ReferenceEquals(firstBrush, secondBrush), "Each draft receives its own non-shared brush.");

        var previous = new CommandProbeDraft { StatusColor = Colors.Red };
        var other = new CommandProbeDraft { StatusColor = Colors.Green };
        first.DataContext = new CommandProbeModel { Draft = previous };
        second.DataContext = new CommandProbeModel { Draft = other };
        Refresh();
        CheckBrush(firstBrush, Colors.Red, variant, compiled);
        CheckBrush(secondBrush, Colors.Green, variant, compiled);

        var replacement = new CommandProbeDraft { StatusColor = Colors.Blue };
        first.DataContext = new CommandProbeModel { Draft = replacement };
        previous.StatusColor = Colors.Yellow;
        other.StatusColor = Colors.Orange;
        Refresh();
        CheckBrush(firstBrush, Colors.Blue, variant, compiled);
        CheckBrush(secondBrush, Colors.Orange, variant, compiled);
        Console.WriteLine($"{variant}: unshared status brushes retained independent draft data contexts.");


    }

    private static IReadOnlyList<DynamicBrushState> ExerciseDynamicDraftBrushes(UserControl view, string variant, bool compiled)
    {
        using var window = new HeadlessWindow(view, 320, 160);
        var resourcesHost = AppSmoke.Named<StackPanel>(view, "MergedResourcesHost");
        var first = AppSmoke.Named<Border>(view, "DynamicFirstDraft");
        var second = AppSmoke.Named<Border>(view, "DynamicSecondDraft");
        var staticBorder = AppSmoke.Named<Border>(view, "MergedFirstDraft");
        var originalStatic = staticBorder.Background;

        var left = new CommandProbeModel { Draft = new CommandProbeDraft { StatusColor = Colors.Red } };
        var right = new CommandProbeModel { Draft = new CommandProbeDraft { StatusColor = Colors.Green } };
        first.DataContext = left;
        second.DataContext = right;
        Refresh();

        var originalFirst = (SolidColorBrush)first.Background;
        var originalSecond = (SolidColorBrush)second.Background;
        Require(!ReferenceEquals(originalFirst, originalSecond), "DynamicResource gives each row its own brush.");
        var observed = new List<DynamicBrushState> { Capture(originalFirst, left), Capture(originalSecond, right) };

        var dictionaries = resourcesHost.Resources.MergedDictionaries;
        var source = new Uri(BaseUriHelper.GetBaseUri(resourcesHost), dictionaries[0].Source);
        dictionaries[0] = new ResourceDictionary { Source = source };
        Refresh();

        var reloadedFirst = (SolidColorBrush)first.Background;
        var reloadedSecond = (SolidColorBrush)second.Background;
        Require(!ReferenceEquals(reloadedFirst, originalFirst) && !ReferenceEquals(reloadedSecond, originalSecond) &&
            !ReferenceEquals(reloadedFirst, reloadedSecond),
            "Replacing the dictionary gives each dynamic reference a fresh brush.");
        Require(ReferenceEquals(originalStatic, staticBorder.Background),
            "The original static resource reference keeps its brush.");
        observed.Add(Capture(reloadedFirst, left));
        observed.Add(Capture(reloadedSecond, right));

        var retired = left.Draft!;
        left.Draft = new CommandProbeDraft { StatusColor = Colors.Blue };
        retired.StatusColor = Colors.Yellow;
        right.Draft!.StatusColor = Colors.Orange;
        Refresh();
        observed.Add(Capture(reloadedFirst, left));
        observed.Add(Capture(reloadedSecond, right));
        observed.Add(Capture(originalFirst, left));
        observed.Add(Capture(originalSecond, right));

        dictionaries.Clear();
        Refresh();
        Require(first.Background is null && second.Background is null && ReferenceEquals(originalStatic, staticBorder.Background),
            "Removing the merged dictionary clears only the dynamic references.");

        dictionaries.Add(new ResourceDictionary { Source = source });
        Refresh();
        var restoredFirst = first.Background as SolidColorBrush;
        var restoredSecond = second.Background as SolidColorBrush;
        Require(!ReferenceEquals(restoredFirst, reloadedFirst) && !ReferenceEquals(restoredSecond, reloadedSecond) &&
            !ReferenceEquals(restoredFirst, restoredSecond),
            "Restoring the dictionary recreates both independently instantiated brushes.");
        observed.Add(Capture(restoredFirst, left));
        observed.Add(Capture(restoredSecond, right));
        Console.WriteLine($"{variant}: dynamic resource brushes were recreated; initial binding state was {observed[0].Status} " +
            $"with color {observed[0].Color} and consumer data context {observed[0].UsesConsumer}.");
        return observed;

        DynamicBrushState Capture(SolidColorBrush? brush, CommandProbeModel consumer)
        {
            if (brush is null || BindingOperations.GetBindingExpression(brush, SolidColorBrush.ColorProperty) is not { } binding)
                throw new InvalidOperationException($"The {variant} dynamic brush must retain its WPF binding expression.");
            Require(binding.ParentBinding.Path.PathParameters.Count == (compiled ? 2 : 0),
                "The authored stock or typed path must survive dynamic resource materialization.");
            return new DynamicBrushState(binding.Status, brush.Color, ReferenceEquals(binding.DataItem, consumer));
        }
    }

    private static void ExerciseDynamicDraftTemplate(UserControl view, string variant, bool compiled)
    {
        using var window = new HeadlessWindow(view, 320, 220);
        var resourcesHost = AppSmoke.Named<StackPanel>(view, "MergedResourcesHost");
        var left = new CommandProbeModel { Draft = new CommandProbeDraft { StatusColor = Colors.Red, AlternateStatusColor = Colors.Gold } };
        var right = new CommandProbeModel { Draft = new CommandProbeDraft { StatusColor = Colors.Green, AlternateStatusColor = Colors.Purple } };
        var first = AddPresenter(left);
        var second = AddPresenter(right);
        Refresh();
        var initialTemplate = first.ContentTemplate;
        var initialFirst = GetBrush(first);
        var initialSecond = GetBrush(second);
        Require(ReferenceEquals(initialTemplate, second.ContentTemplate) && !ReferenceEquals(initialFirst, initialSecond),
            "Rows share the template definition and each gets a separate status brush.");
        CheckBrush(initialFirst, Colors.Red, variant, compiled);
        CheckBrush(initialSecond, Colors.Green, variant, compiled);

        var dictionaries = resourcesHost.Resources.MergedDictionaries;
        var baseUri = BaseUriHelper.GetBaseUri(resourcesHost);
        var originalDictionary = dictionaries[0];
        var baseSource = new Uri(baseUri, originalDictionary.Source);
        var alternateSource = new Uri(baseUri, "AlternateTheme/" +
            (compiled ? "CompiledDraftStatusResources.xaml" : "StockDraftStatusResources.xaml"));
        Require(baseSource != alternateSource, "The two themes must load from different URIs.");
        var alternate = new ResourceDictionary { Source = alternateSource };
        dictionaries.Add(alternate);
        Refresh();
        var alternateTemplate = first.ContentTemplate;
        var alternateFirst = GetBrush(first);
        var alternateSecond = GetBrush(second);
        Require(!ReferenceEquals(initialTemplate, alternateTemplate) && ReferenceEquals(alternateTemplate, second.ContentTemplate) &&
            !ReferenceEquals(initialFirst, alternateFirst) && !ReferenceEquals(initialSecond, alternateSecond) &&
            !ReferenceEquals(alternateFirst, alternateSecond),
            "The later dictionary supplies a new shared template and independent brush instances.");
        CheckBrush(alternateFirst, Colors.Gold, variant, compiled);
        CheckBrush(alternateSecond, Colors.Purple, variant, compiled);

        var retired = left.Draft!;
        left.Draft = new CommandProbeDraft { StatusColor = Colors.Blue, AlternateStatusColor = Colors.Teal };
        retired.StatusColor = Colors.Yellow;
        retired.AlternateStatusColor = Colors.Black;
        right.Draft!.StatusColor = Colors.Orange;
        right.Draft.AlternateStatusColor = Colors.Brown;
        Refresh();
        CheckBrush(alternateFirst, Colors.Teal, variant, compiled);
        CheckBrush(alternateSecond, Colors.Brown, variant, compiled);

        const string templateKey = "DynamicDraftStatusTemplate";
        resourcesHost.Resources[templateKey] = initialTemplate;
        CheckCurrentTheme(initialTemplate, Colors.Blue, Colors.Orange);
        resourcesHost.Resources.Remove(templateKey);
        CheckCurrentTheme(alternateTemplate, Colors.Teal, Colors.Brown);

        dictionaries.Remove(alternate);
        CheckCurrentTheme(initialTemplate, Colors.Blue, Colors.Orange);
        dictionaries.Insert(0, alternate);
        CheckCurrentTheme(initialTemplate, Colors.Blue, Colors.Orange);
        dictionaries.Remove(originalDictionary);
        CheckCurrentTheme(alternateTemplate, Colors.Teal, Colors.Brown);

        dictionaries.Clear();
        Refresh();
        Require(first.ContentTemplate is null && second.ContentTemplate is null,
            "Removing both dictionaries clears the dynamic template from both presenters.");

        dictionaries.Add(new ResourceDictionary { Source = baseSource });
        Refresh();
        var restoredTemplate = first.ContentTemplate
            ?? throw new InvalidOperationException("Reloading the base URI should restore the base template.");
        Require(!ReferenceEquals(initialTemplate, restoredTemplate), "Reloading the base URI creates a new template.");
        CheckCurrentTheme(restoredTemplate, Colors.Blue, Colors.Orange);
        Console.WriteLine($"{variant}: live template brush bindings followed different theme URIs, precedence, and restoration.");

        void CheckCurrentTheme(DataTemplate expected, Color leftColor, Color rightColor)
        {
            Refresh();
            Require(ReferenceEquals(expected, first.ContentTemplate) && ReferenceEquals(expected, second.ContentTemplate),
                "Both presenters must use the winning template definition.");
            var firstBrush = GetBrush(first);
            var secondBrush = GetBrush(second);
            Require(!ReferenceEquals(firstBrush, secondBrush), "The winning template preserves independent brushes.");
            CheckBrush(firstBrush, leftColor, variant, compiled);
            CheckBrush(secondBrush, rightColor, variant, compiled);
        }
        ContentPresenter AddPresenter(CommandProbeModel model)
        {
            var presenter = new ContentPresenter { Content = model };
            presenter.SetResourceReference(ContentPresenter.ContentTemplateProperty, "DynamicDraftStatusTemplate");
            resourcesHost.Children.Add(presenter);
            return presenter;
        }

        static SolidColorBrush GetBrush(ContentPresenter presenter)
        {
            presenter.ApplyTemplate();
            var template = presenter.ContentTemplate
                ?? throw new InvalidOperationException("The draft presenter requires the loaded status template.");
            var status = (Border)template.FindName("DraftStatus", presenter);
            return (SolidColorBrush)status.Background;
        }
    }

    private readonly record struct DynamicBrushState(BindingStatus Status, Color Color, bool UsesConsumer);
    private static void CheckBrush(SolidColorBrush? brush, Color expected, string variant, bool compiled)
    {
        var binding = brush is null ? null : BindingOperations.GetBindingExpression(brush, SolidColorBrush.ColorProperty);
        Require(brush?.Color == expected && binding is { Status: BindingStatus.Active } &&
            binding.ParentBinding.Path.PathParameters.Count == (compiled ? 2 : 0),
            $"The {variant} brush must display {expected} for its owner with the original binding. " +
            $"Actual color is {brush?.Color} with binding status {binding?.Status}.");
    }

    private static void Refresh() => HeadlessWindow.Pump();

    private static void ExerciseTemplateOwner(UserControl view, bool typed, bool merged = false)
    {
        var resources = merged ? AppSmoke.Named<FrameworkElement>(view, "MergedResourcesHost").Resources : view.Resources;
        var action = new CheckoutActionHost
        {
            Template = (ControlTemplate)resources[merged ? "MergedCheckoutAction" : "CheckoutAction"]
        };
        var left = new CheckoutActionHost { Content = action };
        var right = new CheckoutActionHost();
        var layout = new StackPanel();
        layout.Children.Add(left);
        layout.Children.Add(right);
        var outerLeft = new CommandProbeDraft { CanSubmitDraft = true };
        var outerRight = new CommandProbeDraft { CanSubmitDraft = true };
        var first = new CommandProbeDraft();
        var second = new CommandProbeDraft();
        var initialSelection = new CommandProbeSelection(41, 2);
        var newSelection = new CommandProbeSelection(47, 5);
        left.DataContext = outerLeft;
        right.DataContext = outerRight;
        action.DataContext = first;
        action.Content = new CommandProbeModel { Selection = initialSelection };
        using var window = new HeadlessWindow(layout, 330, 180);
        var original = Check(first, initialSelection, Visibility.Collapsed);
        first.CanSubmitDraft = true;
        InvokeTemplateAction(Check(first, initialSelection, Visibility.Visible));
        Require(first.Submitted.SequenceEqual([initialSelection]) && outerLeft.Submitted.Count == 0,
            "The nested row must execute the command on its nearest templated owner.");

        action.Content = new CommandProbeModel { Selection = newSelection };
        InvokeTemplateAction(Check(first, newSelection, Visibility.Visible));
        Require(first.Submitted.SequenceEqual([initialSelection, newSelection]),
            "The templated command did not receive the replacement content's parameter.");

        action.DataContext = second;
        first.CanSubmitDraft = false;
        Check(second, newSelection, Visibility.Collapsed);
        second.CanSubmitDraft = true;
        Require(ReferenceEquals(original, Check(second, newSelection, Visibility.Visible)),
            "Replacing the owner model should preserve the existing template instance.");
        InvokeTemplateAction(original);
        Require(second.Submitted.SequenceEqual([newSelection]) && first.Submitted.Count == 2,
            "The replaced owner must receive the next command.");

        action.DataContext = null;
        var unresolved = CurrentButton();
        Require(unresolved.Visibility == Visibility.Collapsed && unresolved.Command is null &&
              ReferenceEquals(unresolved.CommandParameter, newSelection),
            "A missing owner must collapse the action while preserving its independent content parameter.");

        left.Content = null;
        right.Content = action;
        action.ClearValue(FrameworkElement.DataContextProperty);
        var moved = Check(outerRight, newSelection, Visibility.Visible);
        InvokeTemplateAction(moved);
        Require(outerRight.Submitted.SequenceEqual([newSelection]) && outerLeft.Submitted.Count == 0 &&
            second.Submitted.Count == 1, "The moved template must dispatch to the new inherited owner.");

        var template = action.Template;
        action.Template = null;
        action.ApplyTemplate();
        HeadlessWindow.Pump();
        action.Template = template;
        var rebuilt = Check(outerRight, newSelection, Visibility.Visible);
        Require(!ReferenceEquals(rebuilt, moved), "Resetting the template must create a different command target.");
        outerRight.CanSubmitDraft = false;
        Check(outerRight, newSelection, Visibility.Collapsed);

        var otherSelection = new CommandProbeSelection(67, 4);
        var sibling = new CheckoutActionHost
        {
            Template = template, DataContext = outerLeft,
            Content = new CommandProbeModel { Selection = otherSelection }
        };
        left.Content = sibling;
        layout.UpdateLayout();
        sibling.ApplyTemplate();
        HeadlessWindow.Pump();
        var siblingButton = sibling.Template.FindName("Approve", sibling) as Button
            ?? throw new InvalidOperationException("The shared template did not create a second button.");
        Require(!ReferenceEquals(rebuilt, siblingButton) && ReferenceEquals(action.Template, sibling.Template) &&
                ReferenceEquals(siblingButton.Command, outerLeft.SubmitCommand) &&
                ReferenceEquals(siblingButton.CommandParameter, otherSelection) &&
                BindingOperations.GetBinding(siblingButton, Button.CommandParameterProperty)?.Path.PathParameters.Count == (typed ? 1 : 0),
            "Each control using the shared template must get its own command visual and typed row parameter.");
        InvokeTemplateAction(siblingButton);
        Require(outerLeft.Submitted.SequenceEqual([otherSelection]) && outerRight.Submitted.SequenceEqual([newSelection]),
            "Invoking the second template instance must leave the first owner's dispatch history alone.");

        Button CurrentButton()
        {
            layout.UpdateLayout();
            action.ApplyTemplate();
            HeadlessWindow.Pump();
            return action.Template.FindName("Approve", action) as Button
                ?? throw new InvalidOperationException("The owner template did not create the button.");
        }

        Button Check(CommandProbeDraft owner, CommandProbeSelection selection, Visibility expectedVisibility)
        {
            var button = CurrentButton();
            Require(ReferenceEquals(button.Command, owner.SubmitCommand) &&
                ReferenceEquals(button.CommandParameter, selection) &&
                button.Visibility == expectedVisibility, "The command, content parameter or nearest-ancestor visibility is wrong.");
            var command = BindingOperations.GetBinding(button, Button.CommandProperty);
            var parameter = BindingOperations.GetBinding(button, Button.CommandParameterProperty);
            var visibility = BindingOperations.GetBinding(button, UIElement.VisibilityProperty);
            Require(command?.RelativeSource?.Mode == RelativeSourceMode.TemplatedParent &&
                parameter?.Path.PathParameters.Count == (typed ? 1 : 0) &&
                visibility?.RelativeSource?.Mode == RelativeSourceMode.FindAncestor &&
                visibility.RelativeSource.AncestorType == typeof(CheckoutActionHost) &&
                visibility.Path.Path == "DataContext.CanSubmitDraft",
                $"WPF did not retain the expected command, content and visibility binding shape: {visibility?.Path.PathParameters.Count}.");
            return button;
        }
    }

    private static void InvokeTemplateAction(Button button)
    {
        Require(button.IsEnabled && button.Visibility == Visibility.Visible, "The action must be enabled before invoking it.");
        var invoke = (IInvokeProvider)new ButtonAutomationPeer(button).GetPattern(PatternInterface.Invoke);
        invoke.Invoke();
        HeadlessWindow.Pump();
    }

    private static void Require(bool condition, string message)
    {
        if (!condition)
            throw new InvalidOperationException(message);
    }
}
