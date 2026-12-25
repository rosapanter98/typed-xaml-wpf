using System.Collections.ObjectModel;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Data;
using System.Windows.Threading;
using TypedXaml.Wpf.Controls;

namespace ControlsSmoke;

internal static class ExtrasChecks
{
    internal static async Task Run()
    {
        var tags = new ObservableCollection<string> { "wpf" };
        var added = new List<string>();
        var removed = new List<string>();

        var skeleton = new Skeleton { Width = 180, Height = 20, IsCircular = true };
        var drawer = new Drawer { Header = "Inspector", IsOpen = true, PaneWidth = 280, Content = new TextBlock { Text = "Details" } };
        var tagInput = new TagInput { MaxTags = 3 };
        tagInput.SetBinding(TagInput.TagsProperty, new Binding("Tags") { Source = new { Tags = tags } });
        tagInput.TagAdded += (_, value) => added.Add(value);
        tagInput.TagRemoved += (_, value) => removed.Add(value);

        var panel = new StackPanel();
        panel.Children.Add(skeleton);
        panel.Children.Add(drawer);
        panel.Children.Add(tagInput);

        var window = new Window { Content = panel, Width = 420, Height = 360, ShowInTaskbar = false };
        window.Resources.MergedDictionaries.Add(new Theme());
        window.Show();
        await Dispatcher.Yield(DispatcherPriority.ApplicationIdle);

        var surface = (Border)skeleton.Template.FindName("PART_Surface", skeleton);
        Require(surface.CornerRadius == new CornerRadius(9999), "Circular skeleton corner radius");
        skeleton.IsAnimating = false;
        Require(Math.Abs(surface.Opacity - 1.0) < 0.001, "Stopping skeleton animation restores opacity");

        var pane = (Border)drawer.Template.FindName("PART_Pane", drawer);
        var closeButton = (Button)drawer.Template.FindName("PART_CloseButton", drawer);
        Require(pane.Visibility == Visibility.Visible && Math.Abs(pane.Width - 280) < 0.01, "Open drawer pane visible");
        closeButton.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
        await Dispatcher.Yield(DispatcherPriority.ApplicationIdle);
        Require(!drawer.IsOpen && pane.Visibility == Visibility.Collapsed, "Close button collapses drawer");

        Require(tagInput.TryAddTag("xaml"), "TagInput adds unique tag");
        Require(!tagInput.TryAddTag("XAML"), "TagInput blocks case-insensitive duplicate");
        Require(tagInput.TryAddTag("mvvm"), "TagInput adds up to MaxTags");
        Require(!tagInput.TryAddTag("overflow"), "TagInput respects MaxTags");
        Require(tags.SequenceEqual(["wpf", "xaml", "mvvm"]) && added.SequenceEqual(["xaml", "mvvm"]), "TagInput collection and TagAdded event");
        Require(tagInput.RemoveTag("xaml") && tags.SequenceEqual(["wpf", "mvvm"]) && removed.SequenceEqual(["xaml"]), "TagInput removes tag and raises TagRemoved");

        var source = new TagInput();
        var bound = new TagInput();
        bound.SetBinding(TagInput.TagsProperty, new Binding(nameof(TagInput.Tags)) { Source = source, Mode = BindingMode.TwoWay });
        Require(bound.TryAddTag("first") && source.Tags is ["first"], "Two-way Tags writes the first collection back to a null source");

        var ring = new ProgressRing { IsActive = true, Width = 24, Height = 24 };
        var copy = new CopyButton { Value = "Server=localhost;Database=dodbms", ResetDelayMilliseconds = 50 };
        var picker = new FilePathBox { Path = @"C:\temp\report.csv", Mode = FilePathMode.SaveFile };
        var grid = new DataGrid { AutoGenerateColumns = false };
        grid.Columns.Add(new DataGridTextColumn { Header = "Name" });
        grid.Columns.Add(new DataGridTextColumn { Header = "Status" });
        DataGridBehaviors.SetColumnChooser(grid, true);

        panel.Children.Add(ring);
        panel.Children.Add(copy);
        panel.Children.Add(picker);
        panel.Children.Add(grid);
        await Dispatcher.Yield(DispatcherPriority.ApplicationIdle);

        var ringRoot = (Grid)ring.Template.FindName("Root", ring);
        Require(ringRoot.Visibility == Visibility.Visible, "Active ProgressRing visible");
        ring.IsActive = false;
        Require(ringRoot.Visibility == Visibility.Collapsed, "Inactive ProgressRing collapses");

        var pathBox = (TextBox)picker.Template.FindName("PART_PathBox", picker);
        Require(pathBox.Text == @"C:\temp\report.csv", "FilePathBox syncs Path to inner TextBox");
        pathBox.Text = @"C:\temp\updated.csv";
        Require(picker.Path == @"C:\temp\updated.csv", "FilePathBox writes back edited path");

        Require(DataGridBehaviors.GetColumnChooser(grid), "DataGridBehaviors.ColumnChooser attached");

        var segmented = new SegmentedControl { ItemsSource = new[] { "Day", "Week", "Month" }, SelectedIndex = 1 };
        var badge = new Badge { Count = 120, MaxCount = 99, Content = new Button { Content = "Inbox" } };
        var pager = new Pagination { TotalPages = 5, Page = 1 };
        var pageEvents = new List<int>();
        pager.PageChanged += (_, p) => pageEvents.Add(p);
        var steps = new StepBar { ItemsSource = new[] { "Connect", "Select", "Import" }, StepIndex = 1 };
        var avatar = new Avatar { DisplayName = "Tore Andre Vinsrygg" };
        var rating = new Rating { Maximum = 5, Value = 3 };

        panel.Children.Add(segmented);
        panel.Children.Add(badge);
        panel.Children.Add(pager);
        panel.Children.Add(steps);
        panel.Children.Add(avatar);
        panel.Children.Add(rating);
        await Dispatcher.Yield(DispatcherPriority.ApplicationIdle);

        Require(Equals(segmented.SelectedItem, "Week"), "SegmentedControl selects bound item");
        Require(badge.IsBadgeVisible && badge.DisplayText == "99+", "Badge formats Count above MaxCount");
        var badgePill = (Border)badge.Template.FindName("Pill", badge);
        Require(badgePill.Background is System.Windows.Media.SolidColorBrush, "Badge Error severity resolves a valid Theme brush");
        badge.Count = 0;
        Require(!badge.IsBadgeVisible, "Badge hides when Count is 0 and ShowZero is false");
        badge.IsDot = true;
        Require(badge.IsBadgeVisible && badge.DisplayText == string.Empty, "Badge shows dot mode");

        var nextButton = (Button)pager.Template.FindName("PART_NextButton", pager);
        nextButton.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
        Require(pager.Page == 2 && pager.PageSummary == "Page 2 of 5" && pager.CanGoPrevious && pager.CanGoNext && pageEvents.SequenceEqual([2]),
            "Pagination advances page and raises PageChanged");
        pager.PageSize = 20;
        pager.TotalItems = 105;
        Require(pager.TotalPages == 6 && pager.PageSummary == "Page 2 of 6", "Pagination computes TotalPages from TotalItems and PageSize");

        var step0 = steps.ItemContainerGenerator.ContainerFromIndex(0);
        var step1 = steps.ItemContainerGenerator.ContainerFromIndex(1);
        var step2 = steps.ItemContainerGenerator.ContainerFromIndex(2);
        Require(StepBar.GetState(step0) == StepState.Completed && StepBar.GetState(step1) == StepState.Active && StepBar.GetState(step2) == StepState.Pending,
            "StepBar tracks Completed, Active, and Pending step states");
        steps.IsInteractive = true;
        var clickedStep = -1;
        steps.StepClicked += (_, i) => clickedStep = i;
        StepBar.SelectStepCommand.Execute(3, steps);
        Require(steps.StepIndex == 2 && clickedStep == 2, "Interactive StepBar selects clicked step and raises StepClicked");

        Require(avatar.Initials == "TV", "Avatar computes first and last initials");
        avatar.DisplayName = "Alice";
        Require(avatar.Initials == "A", "Avatar computes single-word initial");

        Require(rating.Stars is { Count: 5 } && rating.Stars.Count(s => s.IsFilled) == 3 && rating.Stars[2].Label == "3 of 5",
            "Rating fills stars matching Value and builds accessible labels");
        rating.Value = 5;
        Require(rating.Stars!.Count(s => s.IsFilled) == 5, "Rating updates filled stars when Value changes");
        Rating.SelectStarCommand.Execute(5, rating);
        Require(rating.Value == 0, "Rating AllowClear resets Value to 0 when clicking the current star");

        var highlighted = new TextBlock();
        TextHighlight.SetText(highlighted, "Thermal camera and Laser level");
        TextHighlight.SetQuery(highlighted, "laser");
        Require(highlighted.Inlines.Count == 3 &&
                highlighted.Inlines.OfType<System.Windows.Documents.Run>().ElementAt(1).Text == "Laser" &&
                highlighted.Inlines.OfType<System.Windows.Documents.Run>().ElementAt(1).FontWeight == FontWeights.SemiBold,
            "TextHighlight splits matching substring into bold highlighted Run");

        var dropZone = new FileDropZone { Accept = ".png, .jpg", AllowMultiple = true };
        IReadOnlyList<string>? droppedEvent = null;
        dropZone.FilesDropped += (_, files) => droppedEvent = files;
        dropZone.AcceptFiles(["a.png", "b.txt", "c.JPG"]);
        Require(dropZone.SelectedFiles is { Count: 2 } && droppedEvent is { Count: 2 } &&
                dropZone.SelectedFiles[0] == "a.png" && dropZone.SelectedFiles[1] == "c.JPG",
            "FileDropZone filters accepted extensions case-insensitively and raises FilesDropped");
        dropZone.AllowMultiple = false;
        dropZone.AcceptFiles(["first.png", "second.png"]);
        Require(dropZone.SelectedFiles is { Count: 1 } && dropZone.SelectedFiles[0] == "first.png",
            "FileDropZone enforces AllowMultiple=false");

        dropZone.Accept = "*.tar.gz;txt";
        dropZone.AcceptFiles(["single.gz", "bundle.TAR.GZ"]);
        Require(dropZone.SelectedFiles is ["bundle.TAR.GZ"], "Drop and browse agree on multi-part extensions");
        var data = new DataObject(DataFormats.FileDrop, new[] { "bundle.tar.gz" });
        DragEventArgs Drag(RoutedEvent routedEvent, DragDropEffects allowed)
        {
            // WPF exposes no public drag event constructor. Raise the real routed event without desktop input.
            var args = (DragEventArgs)Activator.CreateInstance(typeof(DragEventArgs),
                System.Reflection.BindingFlags.Instance | System.Reflection.BindingFlags.NonPublic,
                null, [data, DragDropKeyStates.None, allowed, dropZone, new Point()], null)!;
            args.RoutedEvent = routedEvent;
            dropZone.RaiseEvent(args);
            return args;
        }
        var previous = dropZone.SelectedFiles;
        Require(Drag(DragDrop.DragEnterEvent, DragDropEffects.Move).Effects == DragDropEffects.None && !dropZone.IsDragOver,
            "A copy-only zone declines a move");
        Require(Drag(DragDrop.DropEvent, DragDropEffects.Move).Effects == DragDropEffects.None &&
            ReferenceEquals(previous, dropZone.SelectedFiles), "Declined drops leave the selection alone");
        Require(Drag(DragDrop.DropEvent, DragDropEffects.Copy | DragDropEffects.Move).Effects == DragDropEffects.Copy &&
            dropZone.SelectedFiles is ["bundle.tar.gz"], "A drop reports copy to the source");

        var hotkey = new HotkeyBox();
        hotkey.Gesture = new System.Windows.Input.KeyGesture(
            System.Windows.Input.Key.K,
            System.Windows.Input.ModifierKeys.Control | System.Windows.Input.ModifierKeys.Shift);
        Require(hotkey.DisplayText == "Ctrl + Shift + K", "HotkeyBox formats KeyGesture into DisplayText");
        panel.Children.Add(hotkey);
        Pump(window);
        var clear = (Button)hotkey.Template.FindName("PART_ClearButton", hotkey);
        Require(clear.IsVisible && System.Windows.Automation.AutomationProperties.GetName(clear) == "Clear shortcut",
            "Configured hotkeys can be cleared with an accessible label");
        clear.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
        Require(hotkey.Gesture == null && hotkey.DisplayText == "" && !clear.IsVisible, "Clearing a hotkey restores the placeholder");
        hotkey.DisplayText = null!;
        Pump(window);
        Require(!clear.IsVisible && ((FrameworkElement)hotkey.Template.FindName("PlaceholderText", hotkey)).IsVisible,
            "Null DisplayText shows placeholder and hides clear button");

        var freshPin = new PinCodeBox { Length = 4 };
        Require(freshPin.Code is null, "Setting PinCodeBox.Length does not coerce null Code to empty string");

        var pin = new PinCodeBox { Length = 4 };
        string? completedPin = null;
        pin.Completed += (_, code) => completedPin = code;
        pin.PasteCode("12ab34");
        Require(pin.Code == "1234" && completedPin == "1234", "PinCodeBox filters non-digits on paste and raises Completed");

        completedPin = null;
        pin.Length = 3;
        Require(pin.Code == "123" && completedPin == null, "Length changes update the PIN even before a template is applied");
        pin.DigitsOnly = false;
        pin.PasteCode("A\uD83D\uDE00B");
        Require(pin.Code == "AB", "PinCodeBox rejects UTF-16 surrogates when DigitsOnly is false");
        pin.PasteCode("1B2");
        completedPin = null;
        pin.DigitsOnly = true;
        Require(pin.Code == "12" && completedPin == null, "Changing PIN input policy removes invalid cells without submitting");
        panel.Children.Add(pin);
        Pump(window);
        var cells = (Panel)pin.Template.FindName("PART_CellsHost", pin);
        pin.IsMasked = true;
        Require(cells.Children.Count == 3 && cells.Children[0] is TextBox { Text: "●", IsUndoEnabled: false },
            "Masking leaves no undo history containing visible digits");
        pin.Length = 2;
        Require(cells.Children.Count == 2 && pin.Code == "12", "Shrinking PinCodeBox.Length detaches stale cells safely");
        Require(System.Windows.Automation.AutomationProperties.GetName(cells.Children[0]) == "Digit 1 of 2",
            "DigitsOnly=true labels cells as digits");
        pin.DigitsOnly = false;
        Require(System.Windows.Automation.AutomationProperties.GetName(cells.Children[0]) == "Character 1 of 2",
            "Toggling DigitsOnly updates cell automation names");

        var transition = new TransitionContentControl { Transition = ContentTransition.SlideUp, Content = "First", ContentStringFormat = "Item: {0}" };
        transition.Content = "Second";
        Require(Equals(transition.Content, "Second"), "TransitionContentControl updates Content cleanly");

        panel.Children.Add(transition);
        Pump(window);
        var host = (ContentPresenter)transition.Template.FindName("PART_ContentHost", transition);
        Require(host.ContentStringFormat == "Item: {0}", "TransitionContentControl forwards ContentStringFormat to PART_ContentHost");
        var transform = new System.Windows.Media.TranslateTransform(5, 6);
        transform.Freeze();
        host.RenderTransform = transform;
        transition.Content = "Third";
        transition.Transition = ContentTransition.None;
        Require(ReferenceEquals(host.RenderTransform, transform), "A transition preserves the template's frozen transform");

        var clipped = new Border { Width = 60, Height = 40 };
        Clip.SetRadius(clipped, 10);
        clipped.Measure(new Size(60, 40));
        clipped.Arrange(new Rect(0, 0, 60, 40));
        clipped.UpdateLayout();
        Require(clipped.Clip is System.Windows.Media.RectangleGeometry { RadiusX: 10, RadiusY: 10, IsFrozen: true },
            "Clip.Radius applies a frozen rounded RectangleGeometry matching element size");
        Clip.SetRadius(clipped, 0);
        Require(clipped.Clip is null, "Clip.Radius=0 clears Clip geometry");

        var original = new System.Windows.Media.EllipseGeometry();
        clipped.SetBinding(UIElement.ClipProperty, new System.Windows.Data.Binding { Source = original });
        Clip.SetRadius(clipped, 8);
        Require(clipped.Clip is System.Windows.Media.RectangleGeometry && clipped.GetBindingExpression(UIElement.ClipProperty) != null,
            "Clip.Radius keeps a template's binding alive");
        Clip.SetRadius(clipped, 0);
        Require(ReferenceEquals(original, clipped.Clip), "Removing Clip.Radius restores the original geometry");
        Clip.SetRadius(clipped, 8);
        var replacement = new System.Windows.Media.LineGeometry();
        clipped.Clip = replacement;
        Clip.SetRadius(clipped, 0);
        Require(ReferenceEquals(replacement, clipped.Clip), "Removing Clip.Radius preserves an external replacement");

        var empty = new EmptyState { Title = "No items", Description = "Try another filter.", ActionText = "Reset" };
        empty.ActionCommand = System.Windows.Input.ApplicationCommands.CancelPrint;
        empty.ActionCommandParameter = "reset";
        panel.Children.Add(empty);
        Pump(window);
        var action = (Button)empty.Template.FindName("ActionButton", empty);
        Require(action.Style is not null && action.IsVisible && action.Command == empty.ActionCommand && Equals(action.CommandParameter, "reset"),
            "EmptyState resolves its themed button style and forwards action and command parameter");
        empty.ActionText = null;
        Require(!action.IsVisible, "EmptyState collapses the action when the label is removed");

        var split = new SplitContainer { Orientation = Orientation.Horizontal, Pane1 = "Left", Pane2 = "Right" };
        split.IsPane1Collapsed = true;
        panel.Children.Add(split);
        Pump(window);
        var splitter = (GridSplitter)split.Template.FindName("PART_Splitter", split);
        var layoutGrid = (Grid)split.Template.FindName("PART_LayoutGrid", split);
        Require(splitter.Visibility == Visibility.Collapsed, "Collapsing a pane hides the splitter");
        split.Orientation = Orientation.Vertical;
        split.IsPane1Collapsed = false;
        Require(splitter.Visibility == Visibility.Visible && splitter.ResizeDirection == GridResizeDirection.Rows,
            "Reopening after an orientation change enables vertical resizing");
        layoutGrid.RowDefinitions[0].Height = new GridLength(140, GridUnitType.Pixel);
        split.MinPane1Length = 60;
        Require(layoutGrid.RowDefinitions[0].Height == new GridLength(140, GridUnitType.Pixel),
            "Updating MinPane1Length preserves the user-dragged split position");
        split.IsPane2Collapsed = true;
        split.IsPane2Collapsed = false;
        Require(layoutGrid.RowDefinitions[0].Height == new GridLength(140, GridUnitType.Pixel),
            "Collapsing and restoring a pane preserves the user-dragged split position");
        Require(!SplitContainer.SplitterThicknessProperty.IsValidValue(double.NaN) &&
            !SplitContainer.MinPane2LengthProperty.IsValidValue(double.PositiveInfinity),
            "Invalid dimensions are rejected before the layout is torn down");

        Require(!Drawer.PaneWidthProperty.IsValidValue(-10.0) &&
            !Drawer.PaneWidthProperty.IsValidValue(double.PositiveInfinity),
            "Drawer.PaneWidth rejects negative and non-finite values");

        var firstStar = rating.Stars![0];
        rating.Value = 2;
        Require(ReferenceEquals(firstStar, rating.Stars![0]) && rating.Stars[0].IsFilled && !rating.Stars[2].IsFilled,
            "Rating reuses RatingStar instances when Value changes so focused buttons are preserved");

        TextHighlight.SetText(highlighted, null);
        Require(highlighted.Inlines.Count == 0, "TextHighlight clears inlines when Text becomes null");

        avatar.DisplayName = "\uD83D\uDE00 User";
        Require(avatar.Initials == "\uD83D\uDE00U", "Avatar preserves surrogate pairs when computing initials");
        avatar.DisplayName = "Ada\tLovelace";
        Require(avatar.Initials == "AL", "Avatar splits DisplayName on any whitespace");

        var nullDropRejected = false;
        try { dropZone.AcceptFiles(null!); }
        catch (ArgumentNullException) { nullDropRejected = true; }
        Require(nullDropRejected, "FileDropZone.AcceptFiles rejects null");

        var themedTabs = new TabControl { Style = (Style)window.FindResource(Theme.Key("TabControl")) };
        themedTabs.Items.Add(new TabItem { Header = "One", Content = "Body" });
        panel.Children.Add(themedTabs);
        var themedScroll = new System.Windows.Controls.Primitives.ScrollBar { Style = (Style)window.FindResource(Theme.Key("ScrollBar")) };
        panel.Children.Add(themedScroll);
        Pump(window);
        Require(themedTabs.Template.FindName("PART_SelectedContentHost", themedTabs) is ContentPresenter,
            "Tx.TabControl defines PART_SelectedContentHost");
        var scrollTrack = (System.Windows.Controls.Primitives.Track)themedScroll.Template.FindName("PART_Track", themedScroll);
        Require(scrollTrack.DecreaseRepeatButton is not null && scrollTrack.IncreaseRepeatButton is not null,
            "Tx.ScrollBar defines track paging repeat buttons");

        var masked = new MaskedTextBox { Mask = "00-00", Text = "12-34" };
        masked.Text = "1-34";
        Require(masked.Text == "13-4", "MaskedTextBox accepts deletions before a literal character");

        var shadowed = new ShadowDerived { Value = 42 };
        var pg = new PropertyGrid { SelectedObject = shadowed };
        Require(pg.Fields.Count(f => f.Bind == nameof(ShadowDerived.Value)) == 1,
            "PropertyGrid deduplicates shadowed new properties without throwing AmbiguousMatchException");

        var tsBox = new TimeSpanBox();
        Input.SetHint(tsBox, "hh:mm:ss");
        Require(tsBox.ReadLocalValue(FrameworkElement.StyleProperty) == DependencyProperty.UnsetValue,
            "Input attached properties preserve TimeSpanBox implicit default style");

        var range = new RangeSlider { Minimum = 0, Maximum = 100, LowerValue = 80, UpperValue = 80 };
        panel.Children.Add(range);
        Pump(window);
        var lowerPart = (Slider)range.Template.FindName("PART_Lower", range);
        var upperPart = (Slider)range.Template.FindName("PART_Upper", range);
        Require(Panel.GetZIndex(lowerPart) > Panel.GetZIndex(upperPart),
            "RangeSlider raises PART_Lower above PART_Upper when thumbs meet above the midpoint");

        window.Close();

        VerifyGalleryZeroBindingErrors();
    }

    private class ShadowBase { public string Value { get; set; } = "base"; }
    private sealed class ShadowDerived : ShadowBase { public new int Value { get; set; } }

    private static void VerifyGalleryZeroBindingErrors()
    {
        var bindingErrors = new List<string>();
        var listener = new BindingErrorTrap(bindingErrors);
        System.Diagnostics.PresentationTraceSources.DataBindingSource.Listeners.Add(listener);
        var previousLevel = System.Diagnostics.PresentationTraceSources.DataBindingSource.Switch.Level;
        System.Diagnostics.PresentationTraceSources.DataBindingSource.Switch.Level = System.Diagnostics.SourceLevels.Error;
        try
        {
            var theme = new Theme { Mode = PaletteMode.Light, ApplyToStockControls = true };
            var gallery = new ExtrasGallery();
            var host = new Window { Content = gallery, Width = 900, Height = 700, ShowInTaskbar = false };
            host.Resources.MergedDictionaries.Add(theme);
            host.Show();
            Pump(host);

            theme.Mode = PaletteMode.Dark;
            Pump(host);
            theme.Density = ThemeDensity.Compact;
            Pump(host);
            theme.Mode = PaletteMode.HighContrast;
            Pump(host);

            host.Close();
        }
        finally
        {
            System.Diagnostics.PresentationTraceSources.DataBindingSource.Listeners.Remove(listener);
            System.Diagnostics.PresentationTraceSources.DataBindingSource.Switch.Level = previousLevel;
        }
        Require(bindingErrors.Count == 0,
            "Silent WPF DataBinding errors detected in ExtrasGallery:" + Environment.NewLine + string.Join(Environment.NewLine, bindingErrors));
    }

    private static void Pump(Window window)
    {
        window.UpdateLayout();
        window.Dispatcher.Invoke(static () => { }, System.Windows.Threading.DispatcherPriority.ApplicationIdle);
    }

    private sealed class BindingErrorTrap(List<string> errors) : System.Diagnostics.TraceListener
    {
        public override void Write(string? message) { }
        public override void WriteLine(string? message)
        {
            if (!string.IsNullOrWhiteSpace(message))
                errors.Add(message);
        }
    }

    private static void Require(bool valid, string message)
    {
        if (!valid) throw new InvalidOperationException(message);
    }
}
