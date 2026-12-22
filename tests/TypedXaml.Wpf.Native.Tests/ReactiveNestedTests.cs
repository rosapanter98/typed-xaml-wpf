using System;
using System.Collections.Generic;
using System.ComponentModel;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Interop;
using System.Windows.Threading;
using Xunit;

namespace TypedXaml.Wpf.Native.Tests;

public sealed partial class ReactiveComponentTests
{
    [Fact]
    public void Nested_properties_and_guards_follow_replacements_and_ignore_unrelated_notifications()
    {
        var assembly = Build("""
            using TypedXaml.Wpf;

            public sealed partial class Address
            {
                [Observable] private string city = "";
                [Observable] private string other = "";
            }
            public sealed partial class Customer
            {
                [State] private Address? address = new();
            }
            public sealed partial class Editor
            {
                [State] private Customer? customer = new();
                [State] private bool active;

                public string City => Customer?.Address?.City ?? "";
                public bool CanSave => City.Length != 0;
                [Command(CanExecute = nameof(CanSave))] private void Save() { }
                [Command(CanExecute = nameof(CanPrint))] private void Print() { }
                private bool CanPrint() => this.Customer?.Address?.City != null;

                [DependsOn("Customer.Address.City"), DependsOn(nameof(Active))]
                public string Caption => Format();
                private string Format() => Active ? City : "Inactive";
            }
            """, warningsAsErrors: true);
        OnSta(() =>
        {
            dynamic editor = Activator.CreateInstance(assembly.GetType("Editor")!)!;
            var changes = new List<string?>();
            ((INotifyPropertyChanged)editor).PropertyChanged += (_, e) => changes.Add(e.PropertyName);
            int saves = 0, prints = 0;
            ICommand save = editor.SaveCommand, print = editor.PrintCommand;
            save.CanExecuteChanged += (_, _) => saves++;
            print.CanExecuteChanged += (_, _) => prints++;
            Assert.False(save.CanExecute(null));
            var original = editor.Customer;
            var oldAddress = original.Address;
            oldAddress.Other = "unrelated";
            Assert.Empty(changes);
            oldAddress.City = "Oslo";
            Assert.True(save.CanExecute(null));
            Assert.Equal(1, saves);
            Assert.Equal(1, prints);
            Assert.Equal(3, changes.Count);
            Assert.Contains("Caption", changes);
            Assert.Contains("City", changes);
            Assert.Contains("CanSave", changes);

            original.Address = null;
            Assert.False(save.CanExecute(null));
            Assert.False(print.CanExecute(null));
            original.Address = (dynamic)Activator.CreateInstance(assembly.GetType("Address")!)!;
            original.Address.City = "Bergen";
            Assert.Equal(4, saves);
            Assert.Equal(4, prints);
            editor.Customer = null;
            changes.Clear();
            oldAddress.City = "discarded";
            original.Address.City = "obsolete";
            original.Address = null;
            Assert.Empty(changes);
            Assert.Equal(5, saves);
            Assert.Equal(5, prints);
            editor.Active = true;
            Assert.Equal(new[] { "Active", "Caption" }, changes);
        });
    }

    [Fact]
    public void Nested_prop_follows_attachment_and_refreshes_hidden_command_dependencies()
    {
        var assembly = Build("""
            using TypedXaml.Wpf;
            using System.ComponentModel;

            public sealed class Customer : INotifyPropertyChanged
            {
                public event PropertyChangedEventHandler? PropertyChanged;
                public string Name { get; set; } = "";
                public string Last { get; set; } = "";
                public void Refresh() => PropertyChanged?.Invoke(this, new PropertyChangedEventArgs(null));
            }

            [Component] public partial class Editor : System.Windows.Controls.UserControl
            {
                [Prop] public partial Customer? Selected { get; set; }
                public string Title => Selected?.Name + Selected?.Last;
                [Command(CanExecute = nameof(CanEdit))] private void Edit() { }
                [DependsOn("Selected.Name")]
                private bool CanEdit() => Check();
                private bool Check() => Selected?.Name.Length > 0;
            }
            """, warningsAsErrors: true);
        OnSta(() =>
        {
            using var host = new HwndSource(new HwndSourceParameters("Nested component test")
            {
                WindowStyle = unchecked((int)0x80000000), ExtendedWindowStyle = 0x08000080, Width = 100, Height = 100
            });
            dynamic editor = Activator.CreateInstance(assembly.GetType("Editor")!)!;
            editor.Selected = (dynamic)Activator.CreateInstance(assembly.GetType("Customer")!)!;
            int titles = 0, commands = 0;
            ((INotifyPropertyChanged)editor).PropertyChanged += (_, e) => { if (e.PropertyName == "Title") titles++; };
            ICommand command = editor.EditCommand;
            command.CanExecuteChanged += (_, _) => commands++;
            void Attach(bool show)
            {
                host.RootVisual = show ? (UserControl)editor : null;
                Dispatcher.CurrentDispatcher.Invoke(() => {}, DispatcherPriority.ContextIdle);
                titles = commands = 0;
            }
            editor.Selected.Refresh();
            Assert.Equal((1, 1), (titles, commands));
            Attach(true);
            editor.Selected.Refresh();
            Assert.Equal((1, 1), (titles, commands));
            Attach(false);
            editor.Selected.Refresh();
            Assert.Equal((0, 0), (titles, commands));
            Attach(true);
            editor.Selected.Refresh();
            Assert.Equal((1, 1), (titles, commands));
            Attach(false);
        });
    }

    [Fact]
    public void A_shared_nested_model_does_not_root_an_abandoned_view_model()
    {
        var assembly = Build("""
            using TypedXaml.Wpf;
            public sealed partial class Customer { [State] private string name = ""; }
            public sealed partial class Editor
            {
                [State] private Customer? selected;
                public string? Caption => Selected?.Name;
            }
            """);
        OnSta(() =>
        {
            object shared = Activator.CreateInstance(assembly.GetType("Customer")!)!;
            var weak = CreateEditor(assembly.GetType("Editor")!, shared);
            GC.Collect();
            GC.WaitForPendingFinalizers();
            GC.Collect();
            Assert.False(weak.IsAlive);
            GC.KeepAlive(shared);
        });

        [System.Runtime.CompilerServices.MethodImpl(System.Runtime.CompilerServices.MethodImplOptions.NoInlining)]
        static WeakReference CreateEditor(Type type, object shared)
        {
            var editor = Activator.CreateInstance(type)!;
            type.GetProperty("Selected")!.SetValue(editor, shared);
            return new WeakReference(editor);
        }
    }

    [Fact]
    public void Invalid_explicit_dependency_is_diagnosed()
    {
        var (_, result) = WpfComponentGeneratorTests.Compile("""
            using TypedXaml.Wpf;
            public partial class Editor
            {
                [State] private string query = "";
                [DependsOn("Queyr")]
                public bool Ready => true;
            }
            """);
        Assert.Contains(result.Diagnostics, d => d.Id == "TX2507" && d.GetMessage().Contains("Queyr"));
    }
}
