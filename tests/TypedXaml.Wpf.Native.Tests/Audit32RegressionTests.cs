using System;
using System.Collections.Generic;
using System.ComponentModel;
using Xunit;

namespace TypedXaml.Wpf.Native.Tests;

public sealed class Audit32RegressionTests
{
    private const string VmSource = """
        namespace NativePrepareFixture;
        using System.ComponentModel;
        using System.Threading.Tasks;

        public sealed class AwaitResult : INotifyPropertyChanged
        {
            public event PropertyChangedEventHandler? PropertyChanged;
            public string Text { get; set; } = "ok";
        }

        public sealed class Audit32Vm : INotifyPropertyChanged
        {
            public event PropertyChangedEventHandler? PropertyChanged;
            public Task<AwaitResult> FirstTask { get; } = Task.FromResult(new AwaitResult());
            public Task<AwaitResult> SecondTask { get; } = Task.FromResult(new AwaitResult());
            public string Name { get; set; } = "ok";
        }
        """;

    [Fact]
    public void Multiple_await_elements_with_binding_typo_do_not_crash_migration_edits()
    {
        var fixture = NativeTestSchema.Prepare("""
            <StackPanel>
                <wx:Await Task="{wx:Bind FirstTask}">
                    <wx:Loaded><TextBlock Text="{wx:Bind Text}" /></wx:Loaded>
                </wx:Await>
                <wx:Await Task="{wx:Bind SecondTask}">
                    <wx:Loaded><TextBlock Text="{wx:Bind Text}" /></wx:Loaded>
                </wx:Await>
                <TextBlock Text="{wx:Bind Nmae}" />
            </StackPanel>
            """, dataType: "local:Audit32Vm", extraSource: VmSource,
            implicitProperties: true, implicitExtensions: true);

        Assert.False(fixture.Result.Success);
        Assert.Contains(fixture.Result.Diagnostics, d => d.Id == "TX0215");
    }
}

public sealed partial class ReactiveComponentTests
{
    [Fact]
    public void Conditional_access_with_null_forgiving_operator_tracks_nested_dependencies()
    {
        var assembly = Build("""
            using TypedXaml.Wpf;
            public partial class Address { [State] private string city = "Oslo"; }
            public partial class Customer { [State] private Address? address = new Address(); }
            public partial class OrderVm
            {
                [State] private Customer? customer = new Customer();
                public string City => Customer?.Address!.City ?? "";
            }
            """);
        dynamic vm = Activator.CreateInstance(assembly.GetType("OrderVm")!)!;
        var changed = new List<string?>();
        ((INotifyPropertyChanged)vm).PropertyChanged += (_, e) => changed.Add(e.PropertyName);
        Assert.Equal("Oslo", (string)vm.City);
        vm.Customer.Address.City = "Bergen";
        Assert.Contains("City", changed);
    }

    [Fact]
    public void Derived_reactive_class_works_over_base_with_args_only_OnPropertyChanged()
    {
        var assembly = Build("""
            using System.ComponentModel;
            using TypedXaml.Wpf;
            public class ArgsOnlyBase : INotifyPropertyChanged
            {
                public event PropertyChangedEventHandler? PropertyChanged;
                protected virtual void OnPropertyChanged(PropertyChangedEventArgs e) => PropertyChanged?.Invoke(this, e);
            }
            public partial class DerivedVm : ArgsOnlyBase
            {
                [State] private string title = "init";
            }
            """);
        dynamic vm = Activator.CreateInstance(assembly.GetType("DerivedVm")!)!;
        var changed = new List<string?>();
        ((INotifyPropertyChanged)vm).PropertyChanged += (_, e) => changed.Add(e.PropertyName);
        vm.Title = "updated";
        Assert.Equal(new[] { "Title" }, changed);
    }

    [Fact]
    public void Component_and_templated_control_on_record_report_diagnostics()
    {
        var (_, result) = WpfComponentGeneratorTests.Compile("""
            using TypedXaml.Wpf;
            [Component] public partial record BadComponent;
            [TemplatedControl] public partial record BadControl;
            """);
        Assert.Contains(result.Diagnostics, d => d.Id == "TX2507");
        Assert.Contains(result.Diagnostics, d => d.Id == "TX2505");
    }

    [Fact]
    public void Three_level_hierarchy_over_nullable_args_only_base_compiles_and_notifies()
    {
        var assembly = Build("""
            #nullable enable
            using System.ComponentModel;
            using TypedXaml.Wpf;
            public class ExternalBase : INotifyPropertyChanged
            {
                public event PropertyChangedEventHandler? PropertyChanged;
                protected virtual void OnPropertyChanged(PropertyChangedEventArgs? e) => PropertyChanged?.Invoke(this, e ?? new PropertyChangedEventArgs(""));
                private string _title = "base";
                public string Title { get => _title; set { _title = value; OnPropertyChanged(new PropertyChangedEventArgs(nameof(Title))); } }
            }
            [Component] public partial class Middle : ExternalBase { [State] private int _count; }
            [Component] public partial class Derived : Middle { public string Summary => $"{Title}:{Count}"; }
            """);
        dynamic vm = Activator.CreateInstance(assembly.GetType("Derived")!)!;
        var changed = new List<string?>();
        ((INotifyPropertyChanged)vm).PropertyChanged += (_, e) => changed.Add(e.PropertyName);
        vm.Count = 7;
        Assert.Contains("Count", changed);
        Assert.Contains("Summary", changed);
        changed.Clear();
        vm.Title = "updated";
        Assert.Contains("Summary", changed);
    }

    [Fact]
    public void Derived_component_with_private_OnPropertyChanged_does_not_collide()
    {
        var assembly = Build("""
            #nullable enable
            using System.ComponentModel;
            using TypedXaml.Wpf;
            public class ProtectedBase : INotifyPropertyChanged
            {
                public event PropertyChangedEventHandler? PropertyChanged;
                protected virtual void OnPropertyChanged(string? name) => PropertyChanged?.Invoke(this, new PropertyChangedEventArgs(name));
                private string _baseTitle = "ok";
                public string BaseTitle { get => _baseTitle; set { _baseTitle = value; OnPropertyChanged(nameof(BaseTitle)); } }
            }
            [Component]
            public partial class DerivedWithPrivate : ProtectedBase
            {
                private void OnPropertyChanged(string? propertyName) => base.OnPropertyChanged(propertyName);
                public string Full => BaseTitle + "!";
            }
            """, expected: "TX2509");
        Assert.NotNull(assembly.GetType("DerivedWithPrivate"));
    }

    [Fact]
    public void Dynamic_command_parameter_accepts_null()
    {
        var assembly = Build("""
            using TypedXaml.Wpf;
            public partial class DynVm
            {
                public bool Called;
                [Command] private void Run(dynamic value) => Called = true;
            }
            """);
        dynamic vm = Activator.CreateInstance(assembly.GetType("DynVm")!)!;
        var cmd = (System.Windows.Input.ICommand)vm.RunCommand;
        Assert.True(cmd.CanExecute(null));
        cmd.Execute(null);
        Assert.True((bool)vm.Called);
    }

    [Fact]
    public void Async_command_does_not_brick_when_PropertyChanged_listener_throws()
    {
        var assembly = Build("""
            using System.Threading.Tasks;
            using TypedXaml.Wpf;
            public partial class AsyncThrowVm
            {
                [Command] private Task RunAsync() => Task.CompletedTask;
            }
            """);
        dynamic vm = Activator.CreateInstance(assembly.GetType("AsyncThrowVm")!)!;
        var cmd = (System.Windows.Input.ICommand)vm.RunCommand;
        ((INotifyPropertyChanged)cmd).PropertyChanged += (_, e) =>
        {
            if (e.PropertyName == "IsRunning") throw new InvalidOperationException("listener boom");
        };
        Assert.Throws<InvalidOperationException>(() => cmd.Execute(null));
        Assert.True(cmd.CanExecute(null));
    }

    [Fact]
    public void Private_getter_CanExecute_and_duplicate_State_Prop_report_TX2507()
    {
        var (_, result) = WpfComponentGeneratorTests.Compile("""
            using TypedXaml.Wpf;
            public class BaseWithPrivateGet { public bool CanRun { private get; set; } }
            public partial class BadCmdVm : BaseWithPrivateGet
            {
                [Command(CanExecute = nameof(CanRun))] private void Run() { }
            }
            public partial class DupVm : System.Windows.Controls.UserControl
            {
                [State] public partial string Name { get; set; }
                [Prop] public partial string Name { get; set; }
            }
            """);
        Assert.Contains(result.Diagnostics, d => d.Id == "TX2507" && d.GetMessage().Contains("CanRun"));
        Assert.Contains(result.Diagnostics, d => d.Id == "TX2507" && d.GetMessage().Contains("Name"));
    }

    [Fact]
    public void Root_property_named_Hop1_does_not_collide_with_nested_tracker()
    {
        var assembly = Build("""
            using TypedXaml.Wpf;
            public partial class Addr { [State] private string _city = "Oslo"; }
            public partial class Cust { [State] private Addr? _address = new Addr(); }
            public partial class HopVm
            {
                [State] private Cust? _a = new Cust();
                [State] private Cust? _hop1 = new Cust();
                public string P1 => A?.Address?.City ?? "";
                public string P2 => Hop1?.Address?.City ?? "";
            }
            """);
        Assert.NotNull(assembly.GetType("HopVm"));
    }
}
