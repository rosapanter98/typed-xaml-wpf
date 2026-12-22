using System;
using System.ComponentModel;
using System.Runtime.CompilerServices;
using Xunit;

namespace TypedXaml.Wpf.Native.Tests;

public sealed partial class ReactiveComponentTests
{
    [Fact]
    public void Shared_collection_does_not_retain_a_discarded_view_model_watching_its_rows()
    {
        var assembly = Build("""
            using System.Collections.ObjectModel;
            using TypedXaml.Wpf;
            public sealed partial class Entry { [State] private bool enabled; }
            public sealed partial class Screen
            {
                [State] private ObservableCollection<Entry> rows = new();
                [DependsOn("Rows[].Enabled")] public bool Active => Rows.Count > 0 && Rows[0].Enabled;
                public void AddRow() => Rows.Add(new Entry());
            }
            """, warningsAsErrors: true);
        OnSta(() =>
        {
            var weak = WatchRows(assembly.GetType("Screen")!, out var rows);
            GC.Collect();
            GC.WaitForPendingFinalizers();
            GC.Collect();
            Assert.False(weak.IsAlive);
            GC.KeepAlive(rows);
        });

        [MethodImpl(MethodImplOptions.NoInlining)]
        static WeakReference WatchRows(Type type, out object rows)
        {
            dynamic screen = Activator.CreateInstance(type)!;
            rows = screen.Rows;
            int changes = 0;
            ((INotifyPropertyChanged)screen).PropertyChanged += (_, e) =>
            {
                if (e.PropertyName == "Active") changes++;
            };
            screen.AddRow();
            screen.Rows[0].Enabled = true;
            Assert.Equal(2, changes);
            return new WeakReference((object)screen);
        }
    }

    [Fact]
    public void Mixed_conditional_and_ordinary_access_follows_replaced_intermediate_properties()
    {
        var assembly = Build("""
            using TypedXaml.Wpf;
            public sealed partial class Country { [State] private string code = ""; }
            public sealed partial class Address { [State] private Country? country = new(); }
            public sealed partial class Customer { [State] private Address address = new(); }
            public sealed partial class Editor
            {
                [State] private Customer? customer = new();
                public string? Region => Customer?.Address.Country?.Code;
            }
            """, warningsAsErrors: true);
        OnSta(() =>
        {
            dynamic editor = Activator.CreateInstance(assembly.GetType("Editor")!)!;
            int changes = 0;
            ((INotifyPropertyChanged)editor).PropertyChanged += (_, e) =>
            {
                if (e.PropertyName == "Region") changes++;
            };
            var address = editor.Customer.Address;
            var original = address.Country;
            original.Code = "NO";
            Assert.Equal(1, changes);
            address.Country = (dynamic)Activator.CreateInstance(assembly.GetType("Country")!)!;
            original.Code = "SE";
            Assert.Equal(2, changes);
            address.Country.Code = "DK";
            Assert.Equal(3, changes);
            Assert.Equal("DK", (string)editor.Region);
        });
    }

    [Fact]
    public void Escaped_progress_reporter_does_not_keep_a_pending_cancellation_callback_alive()
    {
        var assembly = Build("""
            using System;
            using System.Threading;
            using System.Threading.Tasks;
            using TypedXaml.Wpf;
            public sealed partial class Editor
            {
                public IProgress<double>? Reporter { get; private set; }
                public bool Canceled { get; private set; }
                [Command(Progress = true, Cancelable = true)]
                private Task SendAsync(IProgress<double> progress, CancellationToken token)
                {
                    Reporter = progress;
                    token.Register(() => Canceled = true);
                    return new TaskCompletionSource().Task;
                }
            }
            """, warningsAsErrors: true);
        var weak = Start(assembly.GetType("Editor")!, out var reporter);
        GC.Collect();
        GC.WaitForPendingFinalizers();
        GC.Collect();
        Assert.False(weak.IsAlive);
        reporter.Report(50);
        GC.KeepAlive(reporter);

        [MethodImpl(MethodImplOptions.NoInlining)]
        static WeakReference Start(Type type, out IProgress<double> reporter)
        {
            dynamic editor = Activator.CreateInstance(type)!;
            Assert.False((bool)editor.SendCommand.ExecuteAsync().IsCompleted);
            reporter = editor.Reporter;
            return new WeakReference((object)editor);
        }
    }
}
