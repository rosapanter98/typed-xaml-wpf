namespace TypedXaml.Wpf.Core.Native;

internal static partial class WpfNativeControlBehaviorEmitter
{
    private static string EmitImagePhase(string owner) => $$"""
            public static readonly global::System.Windows.DependencyProperty ImagePhaseProperty =
                global::System.Windows.DependencyProperty.RegisterAttached("ImagePhase", typeof(string), typeof({{owner}}),
                    new global::System.Windows.PropertyMetadata(null, StartImagePhase));

            public static string GetImagePhase(global::System.Windows.Controls.Image image) =>
                (string)image.GetValue(ImagePhaseProperty);
            public static void SetImagePhase(global::System.Windows.Controls.Image image, string path) =>
                image.SetValue(ImagePhaseProperty, path);

            private static readonly global::System.Runtime.CompilerServices.ConditionalWeakTable<global::System.Windows.Controls.Image, global::System.Action> ImagePhaseCleanups =
                new global::System.Runtime.CompilerServices.ConditionalWeakTable<global::System.Windows.Controls.Image, global::System.Action>();

            private static void StartImagePhase(global::System.Windows.DependencyObject target,
                global::System.Windows.DependencyPropertyChangedEventArgs args)
            {
                // The compiler emits a single literal path. Event handlers and the queued
                // operation belong to this image alone, even inside a shared template.
                var image = (global::System.Windows.Controls.Image)target;
                if (ImagePhaseCleanups.TryGetValue(image, out var existing))
                {
                    ImagePhaseCleanups.Remove(image);
                    existing();
                }
                if (args.NewValue is not string path || path.Length == 0) return;

                global::System.Windows.Threading.DispatcherOperation pending = null;
                global::System.Windows.Data.Binding installed = null;

                void Clear()
                {
                    pending?.Abort();
                    pending = null;
                    if (installed != null && global::System.Object.ReferenceEquals(installed,
                        global::System.Windows.Data.BindingOperations.GetBinding(image, global::System.Windows.Controls.Image.SourceProperty)))
                        global::System.Windows.Data.BindingOperations.ClearBinding(image, global::System.Windows.Controls.Image.SourceProperty);
                    installed = null;
                }

                void Queue()
                {
                    Clear();
                    var row = image.DataContext;
                    if (row == null || global::System.Object.ReferenceEquals(row, global::System.Windows.Data.BindingOperations.DisconnectedSource))
                        return;
                    pending = image.Dispatcher.BeginInvoke(global::System.Windows.Threading.DispatcherPriority.Background,
                        new global::System.Action(() =>
                        {
                            pending = null;
                            if (!image.IsLoaded || !global::System.Object.ReferenceEquals(row, image.DataContext)) return;
                            // Pin the source so WPF cannot synchronously fetch the next row's image
                            // before DataContextChanged has a chance to retire this binding.
                            installed = new global::System.Windows.Data.Binding(path)
                            {
                                Source = row, Mode = global::System.Windows.Data.BindingMode.OneWay
                            };
                            image.SetBinding(global::System.Windows.Controls.Image.SourceProperty, installed);
                        }));
                }

                // WPF suppresses DataContextChanged for the recycling sentinel.
                // Observe the DP itself and release the descriptor subscription on unload.
                var context = global::System.ComponentModel.DependencyPropertyDescriptor.FromProperty(
                    global::System.Windows.FrameworkElement.DataContextProperty, typeof(global::System.Windows.Controls.Image));
                void Changed(object sender, global::System.EventArgs change) => Queue();
                void OnLoaded(object sender, global::System.Windows.RoutedEventArgs e)
                {
                    context.RemoveValueChanged(image, Changed);
                    context.AddValueChanged(image, Changed);
                    Queue();
                }
                void OnUnloaded(object sender, global::System.Windows.RoutedEventArgs e)
                {
                    context.RemoveValueChanged(image, Changed);
                    Clear();
                }
                ImagePhaseCleanups.Add(image, () =>
                {
                    image.Loaded -= OnLoaded;
                    image.Unloaded -= OnUnloaded;
                    context.RemoveValueChanged(image, Changed);
                    Clear();
                });
                image.Loaded += OnLoaded;
                image.Unloaded += OnUnloaded;
                if (image.IsLoaded)
                {
                    context.AddValueChanged(image, Changed);
                    Queue();
                }
            }
        """;
}
