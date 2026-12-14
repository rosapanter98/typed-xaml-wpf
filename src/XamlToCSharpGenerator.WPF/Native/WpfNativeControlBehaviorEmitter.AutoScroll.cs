namespace XamlToCSharpGenerator.WPF.Native;

internal static partial class WpfNativeControlBehaviorEmitter
{
    private const string AutoScroll = """

            private static void OnAutoScrollChanged(global::System.Windows.DependencyObject target,
                global::System.Windows.DependencyPropertyChangedEventArgs args)
            {
                if (!(target is global::System.Windows.Controls.ScrollViewer viewer) ||
                    global::System.ComponentModel.DesignerProperties.GetIsInDesignMode(viewer)) return;
                if ((bool)args.NewValue) viewer.ScrollChanged += FollowEnd;
                else viewer.ScrollChanged -= FollowEnd;
            }

            private static void FollowEnd(object sender, global::System.Windows.Controls.ScrollChangedEventArgs args)
            {
                if (args.OriginalSource != sender || args.ExtentHeightChange <= 0 || args.VerticalChange < 0) return;
                // Compare the offset and end before layout added the new rows, in the viewer's own units.
                var previousEnd = (args.ExtentHeight - args.ExtentHeightChange) -
                    (args.ViewportHeight - args.ViewportHeightChange);
                if (args.VerticalOffset - args.VerticalChange >= previousEnd - 0.001)
                    ((global::System.Windows.Controls.ScrollViewer)sender).ScrollToBottom();
            }
        """;
}
