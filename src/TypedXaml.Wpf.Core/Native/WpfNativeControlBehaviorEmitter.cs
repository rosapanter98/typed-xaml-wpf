using TypedXaml.Wpf.Core.Emission;

namespace TypedXaml.Wpf.Core.Native;

[System.Flags]
internal enum WpfControlBehavior
{
    None = 0, Placeholder = 1, SelectAllOnFocus = 2, EmptyTemplate = 4, FormReadOnly = 8,
    Submit = 16, SelectedItems = 32, ClearButton = 64, ScrollToSelection = 128, AutoToolTip = 256,
    DoubleClick = 512, RowDoubleClick = 1024, TreeSelection = 2048, AutoScroll = 4096,
    Searchable = 8192, Selectable = 16384, RememberPlacement = 32768,
    EmptyText = 65536, ShowBusy = 131072, StackBelow = 262144, Shortcut = 524288,
    MinColumnWidth = 1048576, ValidationSummary = 2097152, FocusFirstError = 4194304,
    CollectionQuery = 8388608, Loading = 16777216, LoadingText = 33554432, ImagePhase = 67108864,
    ControlsFormFocus = 1 << 27, RememberLayout = 1 << 28, FormDirty = 1 << 29, CoalesceWheel = 1 << 30
}

internal static partial class WpfNativeControlBehaviorEmitter
{
    internal static string Emit(string classNamespace, string attachedOwner, WpfControlBehavior features,
        System.Collections.Generic.IReadOnlyList<WpfNativeCollectionPlan>? plans = null)
    {
        var placeholder = (features & WpfControlBehavior.Placeholder) != 0;
        var selectAllOnFocus = (features & WpfControlBehavior.SelectAllOnFocus) != 0;
        var loading = (features & WpfControlBehavior.Loading) != 0;
        var loadingText = (features & WpfControlBehavior.LoadingText) != 0;
        var emptyText = (features & WpfControlBehavior.EmptyText) != 0;
        var showBusy = (features & WpfControlBehavior.ShowBusy) != 0;
        var emptyTemplate = (features & WpfControlBehavior.EmptyTemplate) != 0;

        var listAction = (features & WpfControlBehavior.DoubleClick) != 0;
        var gridAction = (features & WpfControlBehavior.RowDoubleClick) != 0;
        const string command = "global::System.Windows.Input.ICommand";

        string Property(string name, string target, string type, string initial, string changed) => $$"""
                public static readonly global::System.Windows.DependencyProperty {{name}}Property =
                    global::System.Windows.DependencyProperty.RegisterAttached("{{name}}", typeof({{type}}), typeof({{attachedOwner}}),
                        new global::System.Windows.PropertyMetadata({{initial}}, {{changed}}));

                public static {{type}} Get{{name}}(global::System.Windows.{{(target == "Window" ? target : "Controls." + target)}} element) =>
                    ({{type}})element.GetValue({{name}}Property);

                public static void Set{{name}}(global::System.Windows.{{(target == "Window" ? target : "Controls." + target)}} element, {{type}} value) =>
                    element.SetValue({{name}}Property, value);
            """;

        var rowAction = !listAction && !gridAction ? "" :
            "    private static " + command + " GetRowAction(global::System.Windows.Controls.ItemsControl control) =>\n" +
            (listAction ? "        control is global::System.Windows.Controls.ListBox list ? GetDoubleClick(list) :\n" : "") +
            (gridAction ? "        control is global::System.Windows.Controls.DataGrid grid ? GetRowDoubleClick(grid) :\n" : "") +
            "        null;\n" + RowActions;

        var source = $$"""
            public static class {{attachedOwner}}
            {
            {{((features & WpfControlBehavior.CollectionQuery) != 0 ? EmitCollections(attachedOwner, plans) : "")}}
            {{(loading ? Property("Loading", "ItemsControl", "bool", "false", "OnOverlayChanged") : "")}}
            {{(loadingText ? Property("LoadingText", "ItemsControl", "string", "null", "OnOverlayChanged") : "")}}
            {{((features & WpfControlBehavior.ImagePhase) != 0 ? EmitImagePhase(attachedOwner) : "")}}
            {{EmitFormNavigation(features, attachedOwner)}}
            {{((features & WpfControlBehavior.MinColumnWidth) != 0 ? Property("MinColumnWidth", "Grid", "string", "null", "OnMinColumnWidthChanged") + AutoFitGrid : "")}}
            {{((features & WpfControlBehavior.StackBelow) != 0 ? Property("StackBelow", "Grid", "string", "null", "OnStackBelowChanged") + ResponsiveGrid : "")}}
            {{((features & WpfControlBehavior.Shortcut) != 0 ? Property("Shortcut", "Control", "string", "null", "OnShortcutChanged") + Shortcut : "")}}
            {{(placeholder ? Property("Placeholder", "TextBox", "string", "null", "OnOverlayChanged") : "")}}
            {{(emptyText ? Property("EmptyText", "ItemsControl", "string", "null", "OnOverlayChanged") : "")}}
            {{(showBusy ? Property("ShowBusy", "Button", "bool", "false", "OnOverlayChanged") : "")}}
            {{(emptyTemplate ? Property("EmptyTemplate", "ItemsControl", "global::System.Windows.DataTemplate", "null", "OnOverlayChanged") : "")}}
            {{(selectAllOnFocus ? Property("SelectAllOnFocus", "TextBox", "bool", "false", "OnSelectionChanged") : "")}}
            {{((features & WpfControlBehavior.FormReadOnly) != 0 ? EmitReadOnly(attachedOwner) : "")}}
            {{((features & WpfControlBehavior.FormDirty) != 0 ? EmitFormDirty(attachedOwner) : "")}}
            {{((features & WpfControlBehavior.Submit) != 0 ? EmitSubmit(attachedOwner) : "")}}
            {{((features & WpfControlBehavior.SelectedItems) != 0 ? EmitSelectedItems(attachedOwner) : "")}}
            {{((features & WpfControlBehavior.ClearButton) != 0 ? EmitClearButton(attachedOwner) : "")}}
            {{((features & WpfControlBehavior.ScrollToSelection) != 0 ? EmitScrollToSelection(attachedOwner) : "")}}
            {{((features & WpfControlBehavior.TreeSelection) != 0 ? EmitTreeSelection(attachedOwner) : "")}}
            {{((features & WpfControlBehavior.AutoScroll) != 0 ? Property("AutoScroll", "ScrollViewer", "bool", "false", "OnAutoScrollChanged") + AutoScroll : "")}}
            {{((features & WpfControlBehavior.CoalesceWheel) != 0 ? Property("CoalesceWheel", "DataGrid", "bool", "false", "OnCoalesceWheelChanged") + CoalesceWheel : "")}}
            {{((features & WpfControlBehavior.Searchable) != 0 ? Property("Searchable", "ComboBox", "bool", "false", "OnSearchableChanged") + Searchable : "")}}
            {{((features & WpfControlBehavior.Selectable) != 0 ? Property("Selectable", "TextBlock", "bool", "false", "OnSelectableChanged") + Selectable : "")}}
            {{((features & WpfControlBehavior.RememberPlacement) != 0 ? Property("RememberPlacement", "Window", "bool", "false", "OnRememberPlacementChanged") + RememberPlacement : "")}}
            {{((features & WpfControlBehavior.RememberLayout) != 0 ? Property("RememberLayout", "DataGrid", "string", "null", "OnRememberLayoutChanged") + RememberLayout : "")}}
            {{((features & WpfControlBehavior.AutoToolTip) != 0 ? EmitAutoToolTip(attachedOwner) : "")}}
            {{(listAction ? Property("DoubleClick", "ListBox", command, "null", "OnRowActionChanged") : "")}}
            {{(gridAction ? Property("RowDoubleClick", "DataGrid", command, "null", "OnRowActionChanged") : "")}}
            {{rowAction}}
            {{(selectAllOnFocus ? Selection : "")}}
            {{(placeholder || emptyTemplate || emptyText || showBusy || loading ? EmitOverlay(placeholder, emptyTemplate, emptyText, showBusy, loading, loadingText) : "")}}
            }
            """;

        var escapedNamespace = string.Join(".", classNamespace.Split('.').Select(CodeGenUtilities.EscapeIdentifier));
        return string.IsNullOrEmpty(classNamespace)
            ? "#nullable disable\n" + source + "\n"
            : "#nullable disable\nnamespace " + escapedNamespace + "\n{\n" + source + "\n}\n";
    }

    // Reuse the inheritable WPF dependency property. WPF owns local overrides,
    // dynamic descendants and nested scopes without walking the visual tree.
    private static string EmitReadOnly(string owner) => $$"""
            public static readonly global::System.Windows.DependencyProperty IsReadOnlyProperty =
                global::System.Windows.Controls.Primitives.TextBoxBase.IsReadOnlyProperty.AddOwner(typeof({{owner}}));

            public static bool GetIsReadOnly(global::System.Windows.FrameworkElement element) =>
                (bool)element.GetValue(IsReadOnlyProperty);

            public static void SetIsReadOnly(global::System.Windows.FrameworkElement element, bool value) =>
                element.SetValue(IsReadOnlyProperty, value);
        """;

    private const string Selection = """
            private static void OnSelectionChanged(global::System.Windows.DependencyObject target,
                global::System.Windows.DependencyPropertyChangedEventArgs args)
            {
                if (!(target is global::System.Windows.Controls.TextBox box)) return;
                box.GotKeyboardFocus -= SelectText;
                if ((bool)args.NewValue && !global::System.ComponentModel.DesignerProperties.GetIsInDesignMode(box))
                    box.GotKeyboardFocus += SelectText;
            }

            private static void SelectText(object sender, global::System.Windows.Input.KeyboardFocusChangedEventArgs args)
            {
                var box = (global::System.Windows.Controls.TextBox)sender;
                if (!global::System.Object.ReferenceEquals(args.NewFocus, box)) return;
                if (box.IsMouseOver && global::System.Windows.Input.Mouse.LeftButton == global::System.Windows.Input.MouseButtonState.Pressed)
                {
                    // Wait for the first click to position the caret. Leave subsequent clicks and drags alone.
                    box.Dispatcher.BeginInvoke(global::System.Windows.Threading.DispatcherPriority.Input, new global::System.Action(() =>
                    {
                        if (box.IsKeyboardFocused && GetSelectAllOnFocus(box) && box.SelectionLength == 0)
                            box.SelectAll();
                    }));
                }
                else box.SelectAll();
            }
        """;

    private const string Placeholder = """
                if (target is global::System.Windows.Controls.TextBox box)
                {
                    var padding = box.Padding;
                    var border = box.BorderThickness;
                    var hint = new global::System.Windows.Controls.TextBlock
                    {
                        Style = null, Text = GetPlaceholder(box), TextAlignment = box.TextAlignment,
                        FontFamily = box.FontFamily, FontSize = box.FontSize, FontStyle = box.FontStyle, FontWeight = box.FontWeight,
                        VerticalAlignment = box.VerticalContentAlignment,
                        TextTrimming = global::System.Windows.TextTrimming.CharacterEllipsis,
                        Margin = new global::System.Windows.Thickness(padding.Left + border.Left, padding.Top + border.Top,
                            padding.Right + border.Right, padding.Bottom + border.Bottom)
                    };
                    hint.SetResourceReference(global::System.Windows.Controls.TextBlock.ForegroundProperty,
                        global::System.Windows.SystemColors.GrayTextBrushKey);
                    return new Overlay(box, hint, Read(box, global::System.Windows.Controls.TextBox.TextProperty), string.Empty);
                }
        """;

    // Respect icons, prefixes and suffixes in the active TextBox template. The
    // existing hint margin already includes the text box border and padding.
    private const string PlaceholderBounds = """
                    if (AdornedElement is global::System.Windows.Controls.TextBox box &&
                        box.Template?.FindName("PART_ContentHost", box) is global::System.Windows.FrameworkElement host &&
                        host.RenderSize.Width > 0 && box.IsAncestorOf(host))
                    {
                        var origin = host.TranslatePoint(new global::System.Windows.Point(), box);
                        var edge = box.BorderThickness;
                        bounds = new global::System.Windows.Rect(origin.X - edge.Left, origin.Y - edge.Top,
                            host.ActualWidth + edge.Left + edge.Right, host.ActualHeight + edge.Top + edge.Bottom);
                        bounds.Intersect(new global::System.Windows.Rect(size));
                        if (bounds.IsEmpty) bounds = new global::System.Windows.Rect(size);
                    }
        """;

    private const string EmptyText = """
                if (target is global::System.Windows.Controls.ItemsControl emptyList && GetEmptyText(emptyList) is string message && message.Length != 0)
                {
                    var text = new global::System.Windows.Controls.TextBlock
                    {
                        Style = null, Text = message, TextAlignment = global::System.Windows.TextAlignment.Center,
                        TextWrapping = global::System.Windows.TextWrapping.Wrap,
                        VerticalAlignment = global::System.Windows.VerticalAlignment.Center
                    };
                    text.SetResourceReference(global::System.Windows.Controls.TextBlock.ForegroundProperty,
                        global::System.Windows.SystemColors.GrayTextBrushKey);
                    return new Overlay(emptyList, text, Read(emptyList, global::System.Windows.Controls.ItemsControl.HasItemsProperty), false);
                }
        """;

    private const string ShowBusy = """
                if (target is global::System.Windows.Controls.Button button && GetShowBusy(button))
                {
                    var progress = new global::System.Windows.Controls.ProgressBar
                    {
                        Style = null, Focusable = false, IsIndeterminate = true, Height = 4, BorderThickness = new global::System.Windows.Thickness(0),
                        VerticalAlignment = global::System.Windows.VerticalAlignment.Bottom
                    };
                    progress.SetResourceReference(global::System.Windows.Controls.Control.BackgroundProperty,
                        global::System.Windows.SystemColors.HighlightBrushKey);
                    progress.SetResourceReference(global::System.Windows.Controls.Control.ForegroundProperty,
                        global::System.Windows.SystemColors.HighlightTextBrushKey);
                    global::System.Windows.Automation.AutomationProperties.SetName(progress,
                        global::System.Windows.Automation.AutomationProperties.GetName(button));
                    return new Overlay(button, progress, new global::System.Windows.Data.Binding("Command.IsRunning")
                    {
                        Source = button, Mode = global::System.Windows.Data.BindingMode.OneWay,
                        ValidatesOnNotifyDataErrors = false, FallbackValue = false
                    }, true);
                }
        """;

    private const string EmptyTemplate = """
                if (target is global::System.Windows.Controls.ItemsControl items && GetEmptyTemplate(items) is { } template)
                {
                    var presenter = new global::System.Windows.Controls.ContentPresenter
                    {
                        ContentTemplate = template,
                        HorizontalAlignment = global::System.Windows.HorizontalAlignment.Center,
                        VerticalAlignment = global::System.Windows.VerticalAlignment.Center
                    };
                    presenter.SetBinding(global::System.Windows.Controls.ContentPresenter.ContentProperty,
                        Read(items, global::System.Windows.FrameworkElement.DataContextProperty));
                    return new Overlay(items, presenter, Read(items, global::System.Windows.Controls.ItemsControl.HasItemsProperty), false);
                }
        """;

    private static string LoadingOverlay(bool loadingText) => $$"""
                if (target is global::System.Windows.Controls.ItemsControl list && GetLoading(list))
                {
                    var text = new global::System.Windows.Controls.TextBlock
                    {
                        Style = null, Text = {{(loadingText ? "GetLoadingText(list) ?? " : "")}}"Loading…",
                        TextAlignment = global::System.Windows.TextAlignment.Center,
                        TextWrapping = global::System.Windows.TextWrapping.Wrap,
                        Padding = new global::System.Windows.Thickness(4),
                        VerticalAlignment = global::System.Windows.VerticalAlignment.Top
                    };
                    text.SetResourceReference(global::System.Windows.Controls.TextBlock.BackgroundProperty,
                        global::System.Windows.SystemColors.WindowBrushKey);
                    text.SetResourceReference(global::System.Windows.Controls.TextBlock.ForegroundProperty,
                        global::System.Windows.SystemColors.WindowTextBrushKey);
                    global::System.Windows.Automation.AutomationProperties.SetLiveSetting(text,
                        global::System.Windows.Automation.AutomationLiveSetting.Polite);
                    return new Overlay(list, text, Read(list, LoadingProperty), true);
                }
        """;

    private static string EmitOverlay(bool placeholder, bool emptyTemplate, bool emptyText, bool showBusy,
        bool loading, bool loadingText) => $$"""
            private static readonly global::System.Runtime.CompilerServices.ConditionalWeakTable<
                global::System.Windows.FrameworkElement, Overlay> Overlays = new();

            private static void OnOverlayChanged(global::System.Windows.DependencyObject owner,
                global::System.Windows.DependencyPropertyChangedEventArgs args)
            {
                if (!(owner is global::System.Windows.FrameworkElement target)) return;
                target.Loaded -= OnLoaded;
                target.Unloaded -= OnUnloaded;
                Detach(target);
                if (global::System.ComponentModel.DesignerProperties.GetIsInDesignMode(target)) return;
                // Re-evaluate the empty state when loading finishes, even if the new value is false.
                if ({{(loading ? "!(target is global::System.Windows.Controls.ItemsControl) && " : "")}}(args.NewValue == null || args.NewValue is false || args.NewValue is string text && text.Length == 0)) return;
                target.Loaded += OnLoaded;
                target.Unloaded += OnUnloaded;
                if (target.IsLoaded) Attach(target);
            }

            private static void OnLoaded(object sender, global::System.Windows.RoutedEventArgs args) =>
                Attach((global::System.Windows.FrameworkElement)sender);

            private static void OnUnloaded(object sender, global::System.Windows.RoutedEventArgs args) =>
                Detach((global::System.Windows.FrameworkElement)sender);

            private static void Attach(global::System.Windows.FrameworkElement target)
            {
                var layer = global::System.Windows.Documents.AdornerLayer.GetAdornerLayer(target);
                if (layer == null || Overlays.TryGetValue(target, out _)) return;
                var overlay = CreateOverlay(target);
                if (overlay == null) return;
                Overlays.Add(target, overlay);
                layer.Add(overlay);
            }

            private static void Detach(global::System.Windows.FrameworkElement target)
            {
                if (!Overlays.TryGetValue(target, out var overlay)) return;
                Overlays.Remove(target);
                // The target may have left the old layer by the time Unloaded is raised.
                if (global::System.Windows.Media.VisualTreeHelper.GetParent(overlay) is global::System.Windows.Documents.AdornerLayer layer)
                    layer.Remove(overlay);
            }

            private static Overlay CreateOverlay(global::System.Windows.FrameworkElement target)
            {
        {{(placeholder ? Placeholder : "")}}
        {{(loading ? LoadingOverlay(loadingText) : "")}}
        {{(emptyText ? EmptyText : "")}}
        {{(emptyTemplate ? EmptyTemplate : "")}}
        {{(showBusy ? ShowBusy : "")}}
                return null;
            }

            private static global::System.Windows.Data.Binding Read(global::System.Windows.FrameworkElement target,
                global::System.Windows.DependencyProperty property) => new global::System.Windows.Data.Binding
            {
                Source = target, Path = new global::System.Windows.PropertyPath(property),
                Mode = global::System.Windows.Data.BindingMode.OneWay, ValidatesOnNotifyDataErrors = false
            };

            private sealed class Overlay : global::System.Windows.Documents.Adorner
            {
                private readonly global::System.Windows.FrameworkElement content;

                public Overlay(global::System.Windows.FrameworkElement target, global::System.Windows.FrameworkElement content,
                    global::System.Windows.Data.Binding binding, object expected) : base(target)
                {
                    this.content = content;
                    IsHitTestVisible = false;
                    ClipToBounds = true;
                    IsClipEnabled = true;
                    global::System.Windows.Input.KeyboardNavigation.SetTabNavigation(this,
                        global::System.Windows.Input.KeyboardNavigationMode.None);
                    AddVisualChild(content);
                    // An adorner lives outside the target's visual parent, which may itself be hidden.
                    var show = new global::System.Windows.MultiDataTrigger();
                    show.Conditions.Add(new global::System.Windows.Condition(Read(target, IsVisibleProperty), true));
                    show.Conditions.Add(new global::System.Windows.Condition(binding, expected));
                    show.Setters.Add(new global::System.Windows.Setter(VisibilityProperty, global::System.Windows.Visibility.Visible));
                    Style = new global::System.Windows.Style(typeof(Overlay))
                    {
                        Setters = { new global::System.Windows.Setter(VisibilityProperty, global::System.Windows.Visibility.Collapsed) },
                        Triggers = { show }
                    };
                }

                protected override int VisualChildrenCount => 1;

                protected override global::System.Windows.Media.Visual GetVisualChild(int index) =>
                    index == 0 ? content : throw new global::System.ArgumentOutOfRangeException(nameof(index));

                protected override global::System.Windows.Size MeasureOverride(global::System.Windows.Size constraint)
                {
                    var size = AdornedElement.RenderSize;
                    content.Measure(size);
                    return size;
                }

                protected override global::System.Windows.Size ArrangeOverride(global::System.Windows.Size size)
                {
                    var bounds = new global::System.Windows.Rect(size);
        {{(placeholder ? PlaceholderBounds : "")}}
                    content.Arrange(bounds);
                    return size;
                }
            }
        """;
}
