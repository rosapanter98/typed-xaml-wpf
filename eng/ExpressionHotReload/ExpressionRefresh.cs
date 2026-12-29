#if DEBUG && TYPED_XAML_EXTERNAL_EXPRESSIONS
#nullable enable
using System;
using System.ComponentModel;
using System.Reflection.Metadata;
using System.Threading;

[assembly: MetadataUpdateHandler(typeof(TypedXaml.Wpf.HotReload.ExpressionRefresh))]

namespace TypedXaml.Wpf.HotReload
{
    // An additional one-way observer on each participating MultiBinding. WPF owns
    // the subscriptions and dispatches the update. No static list of views or timer.
    internal sealed class ExpressionRefresh : INotifyPropertyChanged
    {
        private static readonly ExpressionRefresh Instance = new();
        private int revision;

        public int Revision => Volatile.Read(ref revision);
        public event PropertyChangedEventHandler? PropertyChanged;

        internal static global::System.Windows.Data.Binding Observe() =>
            new(nameof(Revision)) { Source = Instance, Mode = global::System.Windows.Data.BindingMode.OneWay };

        public static void UpdateApplication(Type[]? updatedTypes)
        {
            Interlocked.Increment(ref Instance.revision);
            Instance.PropertyChanged?.Invoke(Instance, new PropertyChangedEventArgs(nameof(Revision)));
        }
    }
}
#endif
