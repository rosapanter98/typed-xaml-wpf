namespace XamlToCSharpGenerator.WPF.Native;

internal static partial class WpfNativeControlBehaviorEmitter
{
    private const string Selectable = """

            private static readonly global::System.Runtime.CompilerServices.ConditionalWeakTable<
                global::System.Windows.Controls.TextBlock, TextSelectionOverlay> TextSelections = new();

            private static void OnSelectableChanged(global::System.Windows.DependencyObject target, global::System.Windows.DependencyPropertyChangedEventArgs args)
            {
                if (!(target is global::System.Windows.Controls.TextBlock block) || global::System.ComponentModel.DesignerProperties.GetIsInDesignMode(block)) return;
                if (TextSelections.TryGetValue(block, out var old))
                {
                    old.Detach();
                    TextSelections.Remove(block);
                }
                if ((bool)args.NewValue) TextSelections.Add(block, new TextSelectionOverlay(block));
            }

            // Use public TextPointer APIs. Editing Inlines to highlight a range would destroy Text bindings.
            private sealed class TextSelectionOverlay : global::System.Windows.Documents.Adorner
            {
                private readonly global::System.Windows.Controls.TextBlock block;
                private readonly global::System.Windows.Input.CommandBinding selectAll;
                private readonly global::System.Windows.Input.CommandBinding copy;
                private readonly bool madeFocusable;
                private static readonly global::System.ComponentModel.DependencyPropertyDescriptor TextValue =
                    global::System.ComponentModel.DependencyPropertyDescriptor.FromProperty(
                        global::System.Windows.Controls.TextBlock.TextProperty, typeof(global::System.Windows.Controls.TextBlock));
                private global::System.Windows.Documents.AdornerLayer layer;
                private global::System.Windows.Documents.TextPointer anchor;
                private global::System.Windows.Documents.TextPointer active;

                internal TextSelectionOverlay(global::System.Windows.Controls.TextBlock block) : base(block)
                {
                    this.block = block;
                    IsHitTestVisible = false;
                    ClipToBounds = true;
                    madeFocusable = !block.Focusable && !global::System.Windows.Data.BindingOperations.IsDataBound(
                        block, global::System.Windows.UIElement.FocusableProperty);
                    if (madeFocusable) block.SetCurrentValue(global::System.Windows.UIElement.FocusableProperty, true);
                    selectAll = new global::System.Windows.Input.CommandBinding(global::System.Windows.Input.ApplicationCommands.SelectAll, SelectAll);
                    copy = new global::System.Windows.Input.CommandBinding(global::System.Windows.Input.ApplicationCommands.Copy, Copy,
                        (_, e) => e.CanExecute = active != null && anchor.CompareTo(active) != 0);
                    block.CommandBindings.Add(selectAll);
                    block.CommandBindings.Add(copy);
                    block.MouseLeftButtonDown += Start;
                    block.MouseMove += Drag;
                    block.MouseLeftButtonUp += End;
                    block.KeyDown += Key;
                    block.LostKeyboardFocus += Clear;
                    block.Unloaded += Clear;
                }

                internal void Detach()
                {
                    Clear(null, null);
                    block.CommandBindings.Remove(selectAll);
                    block.CommandBindings.Remove(copy);
                    block.MouseLeftButtonDown -= Start;
                    block.MouseMove -= Drag;
                    block.MouseLeftButtonUp -= End;
                    block.KeyDown -= Key;
                    block.LostKeyboardFocus -= Clear;
                    block.Unloaded -= Clear;
                    if (madeFocusable) block.InvalidateProperty(global::System.Windows.UIElement.FocusableProperty);
                }

                private void Clear(object sender, global::System.EventArgs e)
                {
                    if (block.IsMouseCaptured) block.ReleaseMouseCapture();
                    if (active != null) TextValue.RemoveValueChanged(block, Clear);
                    anchor = active = null;
                    layer?.Remove(this);
                    layer = null;
                }

                private void Start(object sender, global::System.Windows.Input.MouseButtonEventArgs e)
                {
                    if (e.OriginalSource is global::System.Windows.Documents.Hyperlink) return;
                    var position = block.GetPositionFromPoint(e.GetPosition(block), true);
                    if (position == null) return;
                    block.Focus();
                    if (e.ClickCount >= 2) SelectAll(null, null);
                    else
                    {
                        Move(position, (global::System.Windows.Input.Keyboard.Modifiers & global::System.Windows.Input.ModifierKeys.Shift) != 0);
                        block.CaptureMouse();
                    }
                    e.Handled = true;
                }

                private void Drag(object sender, global::System.Windows.Input.MouseEventArgs e)
                {
                    if (!block.IsMouseCaptured || e.LeftButton != global::System.Windows.Input.MouseButtonState.Pressed) return;
                    var position = block.GetPositionFromPoint(e.GetPosition(block), true);
                    if (position != null) Move(position, true);
                }

                private void End(object sender, global::System.Windows.Input.MouseButtonEventArgs e)
                {
                    if (block.IsMouseCaptured) block.ReleaseMouseCapture();
                }

                private void Key(object sender, global::System.Windows.Input.KeyEventArgs e)
                {
                    if (!block.IsKeyboardFocused || (global::System.Windows.Input.Keyboard.Modifiers & ~global::System.Windows.Input.ModifierKeys.Shift) != 0) return;
                    var from = active ?? block.ContentStart;
                    global::System.Windows.Documents.TextPointer next;
                    switch (e.Key)
                    {
                        case global::System.Windows.Input.Key.Home: next = block.ContentStart; break;
                        case global::System.Windows.Input.Key.End: next = block.ContentEnd; break;
                        case global::System.Windows.Input.Key.Right: next = from.GetNextInsertionPosition(global::System.Windows.Documents.LogicalDirection.Forward); break;
                        case global::System.Windows.Input.Key.Left: next = from.GetNextInsertionPosition(global::System.Windows.Documents.LogicalDirection.Backward); break;
                        case global::System.Windows.Input.Key.Escape: Clear(null, null); e.Handled = true; return;
                        default: return;
                    }
                    if (next != null) Move(next, global::System.Windows.Input.Keyboard.Modifiers == global::System.Windows.Input.ModifierKeys.Shift);
                    e.Handled = true;
                }

                private void SelectAll(object sender, global::System.Windows.Input.ExecutedRoutedEventArgs e)
                {
                    anchor = block.ContentStart;
                    Move(block.ContentEnd, true);
                }

                private void Copy(object sender, global::System.Windows.Input.ExecutedRoutedEventArgs e)
                {
                    if (active == null) return;
                    var range = new global::System.Windows.Documents.TextRange(anchor, active);
                    if (range.IsEmpty) return;
                    try { global::System.Windows.Clipboard.SetText(range.Text); }
                    catch (global::System.Runtime.InteropServices.ExternalException) { } // Clipboard is busy.
                }

                private void Move(global::System.Windows.Documents.TextPointer position, bool extend)
                {
                    if (active == null) TextValue.AddValueChanged(block, Clear);
                    if (!extend) anchor = position;
                    else anchor ??= block.ContentStart;
                    active = position;
                    if (layer == null)
                    {
                        layer = global::System.Windows.Documents.AdornerLayer.GetAdornerLayer(block);
                        layer?.Add(this);
                    }
                    InvalidateVisual();
                    global::System.Windows.Input.CommandManager.InvalidateRequerySuggested();
                }

                protected override void OnRender(global::System.Windows.Media.DrawingContext drawing)
                {
                    if (active == null || !active.HasValidLayout) return;
                    var range = new global::System.Windows.Documents.TextRange(anchor, active);
                    if (range.IsEmpty)
                    {
                        var caret = active.GetCharacterRect(global::System.Windows.Documents.LogicalDirection.Forward);
                        if (!caret.IsEmpty) drawing.DrawRectangle(block.Foreground, null, new global::System.Windows.Rect(caret.X, caret.Y, 1, caret.Height));
                        return;
                    }
                    drawing.PushOpacity(0.38);
                    for (var start = range.Start; start != null && start.CompareTo(range.End) < 0;)
                    {
                        var next = start.GetLineStartPosition(1);
                        var end = next == null || next.CompareTo(range.End) > 0 ? range.End : next;
                        var left = start.GetCharacterRect(global::System.Windows.Documents.LogicalDirection.Forward);
                        var right = end.GetCharacterRect(global::System.Windows.Documents.LogicalDirection.Backward);
                        if (!left.IsEmpty && !right.IsEmpty)
                            drawing.DrawRectangle(global::System.Windows.SystemColors.HighlightBrush, null,
                                new global::System.Windows.Rect(left.TopLeft, right.BottomRight));
                        if (next == null || next.CompareTo(start) <= 0) break;
                        start = next;
                    }
                    drawing.Pop();
                }
            }
        """;
}
