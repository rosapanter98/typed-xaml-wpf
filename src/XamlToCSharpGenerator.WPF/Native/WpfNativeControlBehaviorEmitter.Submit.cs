namespace XamlToCSharpGenerator.WPF.Native;

internal static partial class WpfNativeControlBehaviorEmitter
{
    private static string EmitSubmit(string owner) => $$"""
            public static readonly global::System.Windows.DependencyProperty SubmitProperty =
                global::System.Windows.DependencyProperty.RegisterAttached("Submit", typeof(global::System.Windows.Input.ICommand),
                    typeof({{owner}}), new global::System.Windows.PropertyMetadata(null, OnSubmitChanged));

            public static global::System.Windows.Input.ICommand GetSubmit(global::System.Windows.Controls.TextBox box) =>
                (global::System.Windows.Input.ICommand)box.GetValue(SubmitProperty);

            public static void SetSubmit(global::System.Windows.Controls.TextBox box, global::System.Windows.Input.ICommand value) =>
                box.SetValue(SubmitProperty, value);

            private static readonly global::System.Runtime.CompilerServices.ConditionalWeakTable<
                global::System.Windows.Controls.TextBox, SubmitHandler> SubmitHandlers = new();

            private static void OnSubmitChanged(global::System.Windows.DependencyObject target,
                global::System.Windows.DependencyPropertyChangedEventArgs args)
            {
                if (!(target is global::System.Windows.Controls.TextBox box) ||
                    global::System.ComponentModel.DesignerProperties.GetIsInDesignMode(box)) return;
                if (args.OldValue == null)
                    SubmitHandlers.Add(box, new SubmitHandler(box));
                else if (args.NewValue == null && SubmitHandlers.TryGetValue(box, out var handler))
                {
                    handler.Detach(box);
                    SubmitHandlers.Remove(box);
                }
            }

            private sealed class SubmitHandler
            {
                private bool composing;

                internal SubmitHandler(global::System.Windows.Controls.TextBox box)
                {
                    box.KeyDown += OnKeyDown;
                    box.LostKeyboardFocus += OnLostFocus;
                    // TextBox can handle the composition events before instance handlers run.
                    box.AddHandler(global::System.Windows.Input.TextCompositionManager.PreviewTextInputStartEvent,
                        new global::System.Windows.Input.TextCompositionEventHandler(OnComposition), true);
                    box.AddHandler(global::System.Windows.Input.TextCompositionManager.PreviewTextInputEvent,
                        new global::System.Windows.Input.TextCompositionEventHandler(OnComposition), true);
                }

                internal void Detach(global::System.Windows.Controls.TextBox box)
                {
                    box.KeyDown -= OnKeyDown;
                    box.LostKeyboardFocus -= OnLostFocus;
                    box.RemoveHandler(global::System.Windows.Input.TextCompositionManager.PreviewTextInputStartEvent,
                        new global::System.Windows.Input.TextCompositionEventHandler(OnComposition));
                    box.RemoveHandler(global::System.Windows.Input.TextCompositionManager.PreviewTextInputEvent,
                        new global::System.Windows.Input.TextCompositionEventHandler(OnComposition));
                }

                private void OnLostFocus(object sender, global::System.Windows.Input.KeyboardFocusChangedEventArgs args) =>
                    composing = false;

                private void OnComposition(object sender, global::System.Windows.Input.TextCompositionEventArgs args) =>
                    composing = args.RoutedEvent == global::System.Windows.Input.TextCompositionManager.PreviewTextInputStartEvent;

                private void OnKeyDown(object sender, global::System.Windows.Input.KeyEventArgs args)
                {
                    var box = (global::System.Windows.Controls.TextBox)sender;
                    if (args.Handled || args.Key != global::System.Windows.Input.Key.Enter || composing || box.AcceptsReturn ||
                        args.KeyboardDevice.Modifiers != global::System.Windows.Input.ModifierKeys.None) return;

                    // Keep repeat keys and rejected submissions away from the window's default button.
                    args.Handled = true;
                    if (args.IsRepeat || !box.IsEnabled) return;

                    var text = global::System.Windows.Data.BindingOperations.GetBindingExpressionBase(
                        box, global::System.Windows.Controls.TextBox.TextProperty);
                    if (text != null && text.IsDirty) text.UpdateSource();
                    if (global::System.Windows.Controls.Validation.GetHasError(box) ||
                        (text != null && (text.Status != global::System.Windows.Data.BindingStatus.Active || text.HasError || text.IsDirty))) return;

                    // Updating the edit may have replaced the command or changed its guard.
                    var command = GetSubmit(box);
                    if (command is global::System.Windows.Input.RoutedCommand routed)
                    {
                        if (routed.CanExecute(null, box)) routed.Execute(null, box);
                    }
                    else if (command != null && command.CanExecute(null))
                        command.Execute(null);
                }
            }
        """;
}
