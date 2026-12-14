namespace XamlToCSharpGenerator.WPF.Native;

internal static partial class WpfNativeControlBehaviorEmitter
{
    private const string RememberPlacement = """

            private static void OnRememberPlacementChanged(global::System.Windows.DependencyObject target, global::System.Windows.DependencyPropertyChangedEventArgs args)
            {
                if (!(target is global::System.Windows.Window window) || global::System.ComponentModel.DesignerProperties.GetIsInDesignMode(window)) return;
                window.SourceInitialized -= RestorePlacement;
                window.Closing -= CapturePlacement;
                window.Closed -= SavePlacement;
                PendingPlacement.Remove(window);
                if (!(bool)args.NewValue) return;
                window.SourceInitialized += RestorePlacement;
                window.Closing += CapturePlacement;
                window.Closed += SavePlacement;
            }

            private static string PlacementFile(global::System.Windows.Window window)
            {
                var root = global::System.AppContext.GetData("TypedXaml.WindowPlacementDirectory") as string;
                if (root == null)
                {
                    var local = global::System.Environment.GetFolderPath(global::System.Environment.SpecialFolder.LocalApplicationData);
                    if (string.IsNullOrEmpty(local)) return null;
                    root = global::System.IO.Path.Combine(local, "TypedXaml",
                        global::System.Reflection.Assembly.GetEntryAssembly()?.GetName().Name ?? "Application");
                }
                return global::System.IO.Path.Combine(root, window.GetType().FullName + ".placement");
            }

            private static bool PlacementUnavailable(global::System.Exception error) =>
                error is global::System.IO.IOException || error is global::System.UnauthorizedAccessException ||
                error is global::System.Security.SecurityException || error is global::System.ArgumentException ||
                error is global::System.NotSupportedException;

            // WPF discards RestoreBounds before Closed. A cancelled close must not persist anything.
            private static readonly global::System.Runtime.CompilerServices.ConditionalWeakTable<
                global::System.Windows.Window, string[]> PendingPlacement = new();

            private static void CapturePlacement(object sender, global::System.ComponentModel.CancelEventArgs args)
            {
                var window = (global::System.Windows.Window)sender;
                PendingPlacement.Remove(window);
                var bounds = window.RestoreBounds;
                if (UsableBounds(bounds)) PendingPlacement.Add(window, new[] {
                    bounds.ToString(global::System.Globalization.CultureInfo.InvariantCulture),
                    window.WindowState == global::System.Windows.WindowState.Maximized ? "Maximized" : "Normal" });
            }

            private static void SavePlacement(object sender, global::System.EventArgs args)
            {
                var window = (global::System.Windows.Window)sender;
                if (!PendingPlacement.TryGetValue(window, out var placement)) return;
                PendingPlacement.Remove(window);
                try
                {
                    var path = PlacementFile(window);
                    if (path == null) return;
                    global::System.IO.Directory.CreateDirectory(global::System.IO.Path.GetDirectoryName(path));
                    global::System.IO.File.WriteAllLines(path, placement);
                }
                catch (global::System.Exception error) when (PlacementUnavailable(error)) { }
            }

            private static bool UsableBounds(global::System.Windows.Rect bounds) =>
                !bounds.IsEmpty && bounds.Width > 0 && bounds.Height > 0 &&
                bounds.Width < 1000000 && bounds.Height < 1000000 &&
                global::System.Math.Abs(bounds.X) < 1000000 && global::System.Math.Abs(bounds.Y) < 1000000;

            private static void RestorePlacement(object sender, global::System.EventArgs args)
            {
                var window = (global::System.Windows.Window)sender;
                global::System.Windows.Rect bounds;
                bool maximized;
                try
                {
                    var path = PlacementFile(window);
                    if (!global::System.IO.File.Exists(path) || new global::System.IO.FileInfo(path).Length > 512) return;
                    var lines = global::System.IO.File.ReadAllLines(path);
                    if (lines.Length != 2 || (lines[1] != "Normal" && lines[1] != "Maximized")) return;
                    bounds = global::System.Windows.Rect.Parse(lines[0]);
                    if (!UsableBounds(bounds)) return;
                    maximized = lines[1] == "Maximized";
                }
                catch (global::System.Exception error) when (PlacementUnavailable(error) || error is global::System.FormatException ||
                    error is global::System.OverflowException || error is global::System.InvalidOperationException) { return; }

                // WPF coordinates are DIPs. Choose a connected monitor, then keep the title bar in its work area.
                var work = PlacementMonitor.WorkArea(window, bounds);
                // Width, position and state may be controlled by the view model.
                void Restore(global::System.Windows.DependencyProperty property, object value)
                {
                    if (!global::System.Windows.Data.BindingOperations.IsDataBound(window, property))
                        window.SetCurrentValue(property, value);
                }
                var width = global::System.Math.Min(bounds.Width, work.Width);
                var height = global::System.Math.Min(bounds.Height, work.Height);
                Restore(global::System.Windows.FrameworkElement.WidthProperty, width);
                Restore(global::System.Windows.FrameworkElement.HeightProperty, height);
                Restore(global::System.Windows.Window.LeftProperty, global::System.Math.Max(work.Left, global::System.Math.Min(bounds.X, work.Right - width)));
                Restore(global::System.Windows.Window.TopProperty, global::System.Math.Max(work.Top, global::System.Math.Min(bounds.Y, work.Bottom - height)));
                Restore(global::System.Windows.Window.WindowStateProperty,
                    maximized && window.ResizeMode != global::System.Windows.ResizeMode.NoResize && window.ResizeMode != global::System.Windows.ResizeMode.CanMinimize
                        ? global::System.Windows.WindowState.Maximized : global::System.Windows.WindowState.Normal);
            }

            private static class PlacementMonitor
            {
                [global::System.Runtime.InteropServices.StructLayout(global::System.Runtime.InteropServices.LayoutKind.Sequential)]
                private struct Info
                {
                    internal int Size, Left, Top, Right, Bottom, WorkLeft, WorkTop, WorkRight, WorkBottom, Flags;
                }

                [global::System.Runtime.InteropServices.DllImport("user32.dll")]
                private static extern global::System.IntPtr MonitorFromPoint(long point, uint flags);

                [global::System.Runtime.InteropServices.DllImport("user32.dll", EntryPoint = "GetMonitorInfoW")]
                private static extern bool GetMonitorInfo(global::System.IntPtr monitor, ref Info info);

                internal static global::System.Windows.Rect WorkArea(global::System.Windows.Window window, global::System.Windows.Rect bounds)
                {
                    var target = global::System.Windows.PresentationSource.FromVisual(window)?.CompositionTarget;
                    if (target == null) return global::System.Windows.SystemParameters.WorkArea;
                    var center = target.TransformToDevice.Transform(new global::System.Windows.Point(bounds.X + bounds.Width / 2, bounds.Y + bounds.Height / 2));
                    var monitor = MonitorFromPoint(((long)(int)center.Y << 32) | unchecked((uint)(int)center.X), 2);
                    var info = new Info { Size = global::System.Runtime.InteropServices.Marshal.SizeOf<Info>() };
                    if (!GetMonitorInfo(monitor, ref info)) return global::System.Windows.SystemParameters.WorkArea;
                    return new global::System.Windows.Rect(
                        target.TransformFromDevice.Transform(new global::System.Windows.Point(info.WorkLeft, info.WorkTop)),
                        target.TransformFromDevice.Transform(new global::System.Windows.Point(info.WorkRight, info.WorkBottom)));
                }
            }
        """;
}
