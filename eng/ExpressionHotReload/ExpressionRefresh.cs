#if DEBUG && TYPED_XAML_EXTERNAL_EXPRESSIONS
#nullable enable
using System;
using System.ComponentModel;
using System.IO;
using System.Runtime.CompilerServices;
using System.Reflection.Metadata;
using System.Threading;

[assembly: MetadataUpdateHandler(typeof(TypedXaml.Wpf.HotReload.ExpressionRefresh))]

namespace TypedXaml.Wpf.HotReload
{
    // An additional one-way observer on each participating MultiBinding. WPF owns
    // the subscriptions and dispatches the update. No static list of views or timer.
    internal sealed partial class ExpressionRefresh : INotifyPropertyChanged
    {
        private static readonly ExpressionRefresh Instance = new();
        private int revision;

        public int Revision => Volatile.Read(ref revision);
        public event PropertyChangedEventHandler? PropertyChanged;

        internal static global::System.Windows.Data.Binding Observe() =>
            new(nameof(Revision)) { Source = Instance, Mode = global::System.Windows.Data.BindingMode.OneWay };

        // Only the installed watch command supplies this method. Read the revision
        // from the same metadata update as the evaluator, never from disk.
        [MethodImpl(MethodImplOptions.NoInlining)]
        static partial void ReadRevision(ref string revision);

        [ModuleInitializer]
        internal static void Ready() => Acknowledge("ready.txt");

        public static void UpdateApplication(Type[]? updatedTypes)
        {
            Interlocked.Increment(ref Instance.revision);
            Instance.PropertyChanged?.Invoke(Instance, new PropertyChangedEventArgs(nameof(Revision)));
            Acknowledge("applied.txt");
        }

        private static void Acknowledge(string name)
        {
            string marker = string.Empty;
            ReadRevision(ref marker);
            if (marker.Length != 64 || Environment.GetEnvironmentVariable("TypedXamlWatchAck") != "true") return;
            var root = Environment.GetEnvironmentVariable("TypedXamlWatchRoot");
            if (string.IsNullOrEmpty(root) || !Path.IsPathFullyQualified(root)) return;

            // Publish complete markers only. A closed or inaccessible watch
            // session should time out in the tool without crashing the app.
            var target = Path.Combine(root, name);
            var temporary = target + "." + Guid.NewGuid().ToString("N");
            try
            {
                try
                {
                    File.WriteAllText(temporary, marker);
                    File.Move(temporary, target, overwrite: true);
                }
                finally { File.Delete(temporary); }
            }
            catch (IOException) { }
            catch (UnauthorizedAccessException) { }
        }
    }
}
#endif
