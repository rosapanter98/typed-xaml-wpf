using System;
using System.Collections.Generic;
using System.ComponentModel;
using System.IO;
using System.Linq;
using System.Reflection;
using System.Runtime.ExceptionServices;
using System.Text.RegularExpressions;
using System.Threading;
using System.Threading.Tasks;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Markup;
using System.Windows.Threading;
using System.Xml.Linq;
using Microsoft.CodeAnalysis;
using Microsoft.CodeAnalysis.CSharp;
using Xunit;

namespace TypedXaml.Wpf.Native.Tests;

public sealed class NativeParameterizedCallTests
{
    private const string ModelSource = """
        using System;
        using System.Collections.Generic;
        using System.ComponentModel;
        using System.Threading.Tasks;

        namespace ExternalDomain
        {
            public enum WorkStatus
            {
                Open = 1,
                Closed = 2
            }

            public enum OtherStatus
            {
                Closed = 9
            }
        }

        namespace NativePrepareFixture
        {
            public enum LocalStatus
            {
                Draft,
                Published
            }

            public sealed class OrderItem
            {
                public OrderItem(int id, string title)
                {
                    Id = id;
                    Title = title;
                }

                public int Id { get; }
                public string Title { get; }
            }

            public sealed class CustomerInfo
            {
                public CustomerInfo(int id, AddressInfo? address)
                {
                    Id = id;
                    Address = address;
                }

                public int Id { get; }
                public AddressInfo? Address { get; }
            }

            public sealed class AddressInfo
            {
                public AddressInfo(string city) => City = city;
                public string City { get; }
            }

            public readonly struct GeoPoint
            {
                public GeoPoint(int zone) => Zone = zone;
                public int Zone { get; }
            }

            public sealed class PendingSave
            {
                public PendingSave(OrderItem? item, bool force, TaskCompletionSource gate)
                {
                    Item = item;
                    Force = force;
                    Gate = gate;
                }

                public OrderItem? Item { get; }
                public bool Force { get; }
                public TaskCompletionSource Gate { get; }
            }

            public sealed class ParameterizedVm : INotifyPropertyChanged
            {
                public enum ExportMode
                {
                    Standard,
                    Fast
                }

                private bool canSave = true;
                private OrderItem? selectedItem;
                private CustomerInfo? customer;

                public event PropertyChangedEventHandler? PropertyChanged;

                public bool CanSave
                {
                    get => canSave;
                    set
                    {
                        canSave = value;
                        PropertyChanged?.Invoke(this, new PropertyChangedEventArgs(nameof(CanSave)));
                    }
                }

                public OrderItem? SelectedItem
                {
                    get => selectedItem;
                    set
                    {
                        selectedItem = value;
                        PropertyChanged?.Invoke(this, new PropertyChangedEventArgs(nameof(SelectedItem)));
                    }
                }

                public CustomerInfo? Customer
                {
                    get => customer;
                    set
                    {
                        customer = value;
                        PropertyChanged?.Invoke(this, new PropertyChangedEventArgs(nameof(Customer)));
                    }
                }

                public GeoPoint Location { get; set; } = new GeoPoint(42);
                public int PageNumber { get; set; } = 1;
                public ExternalDomain.WorkStatus Status { get; set; } = ExternalDomain.WorkStatus.Open;

                public List<OrderItem?> DeletedItems { get; } = new();
                public List<(string Format, bool IncludeHeaders)> Exports { get; } = new();
                public List<int> Pages { get; } = new();
                public List<double> Scales { get; } = new();
                public List<ExternalDomain.WorkStatus?> StatusChanges { get; } = new();
                public List<LocalStatus> LocalStatuses { get; } = new();
                public List<ExportMode> ExportModes { get; } = new();
                public List<string> Cities { get; } = new();
                public List<string> OverloadLog { get; } = new();
                public List<PendingSave> PendingSaves { get; } = new();

                public void Delete(OrderItem? item) => DeletedItems.Add(item);
                public void DeleteByCustomerId(int id) => Pages.Add(id);
                public void RecordCity(string city) => Cities.Add(city);
                public void RecordZone(int zone) => Pages.Add(zone);
                public void Export(string format, bool includeHeaders) => Exports.Add((format, includeHeaders));
                public void SetPage(int page) => Pages.Add(page);
                public void SetScale(double scale) => Scales.Add(scale);
                public void SetStatus(ExternalDomain.WorkStatus status) => StatusChanges.Add(status);
                public void SetOptionalStatus(ExternalDomain.WorkStatus? status) => StatusChanges.Add(status);
                public void SetLocalStatus(LocalStatus status) => LocalStatuses.Add(status);
                public void SetExportMode(ExportMode mode) => ExportModes.Add(mode);

                public void Apply(int value) => OverloadLog.Add("int:" + value);
                public void Apply(string value) => OverloadLog.Add("string:" + value);
                public void Apply(ExternalDomain.WorkStatus value) => OverloadLog.Add("status:" + value);

                public Task SaveAsync(OrderItem? item, bool force)
                {
                    var gate = new TaskCompletionSource();
                    PendingSaves.Add(new PendingSave(item, force, gate));
                    return gate.Task;
                }

                public ValueTask SaveValueAsync(OrderItem? item, bool force) => new(SaveAsync(item, force));

                public int ComputePage(int page) => page + 1;
                private void Secret(int value) { }
                public static void StaticOp(int value) { }
            }
        }
        """;

    [Fact]
    public void Call_accepts_an_enum_qualified_by_a_nested_type_on_the_model()
    {
        var fixture = NativeTestSchema.Prepare("""
            <Button x:Name="RunExport" Command="{wx:Call Export(Options.Mode.Fast)}" />
            """, dataType: "local:ExportVm", extraSource: """
            namespace NativePrepareFixture
            {
                public sealed class ExportVm
                {
                    public static class Options { public enum Mode { Slow, Fast } }
                    public Options.Mode SelectedMode { get; private set; }
                    public void Export(Options.Mode mode) => SelectedMode = mode;
                }
            }
            """);
        fixture.AssertSuccess(1);
        RunOnSta(() =>
        {
            var (assembly, view, _) = LoadLiveView(fixture);
            dynamic model = Activator.CreateInstance(assembly.GetType("NativePrepareFixture.ExportVm", throwOnError: true)!)!;
            view.DataContext = model;
            FlushDispatcher();
            ExecuteCommand(view, "RunExport");
            Assert.Equal("Fast", (string)model.SelectedMode.ToString());
        });
    }

    [Fact]
    public void Named_argument_filters_overloads_before_short_enum_resolution()
    {
        const string model = """
            namespace One { public enum State { Pending } }
            namespace Two { public enum State { Pending } }
            namespace NativePrepareFixture
            {
                public sealed class ExportVm
                {
                    public int Result { get; private set; }
                    public void Export(One.State state, bool notify = false) => Result = notify ? 1 : -1;
                    public void Export(Two.State state, int attempts = 0) => Result = attempts;
                    public void Export(Two.State state, string path, bool notify = false) => Result = -2;
                }
            }
            """;
        var fixture = NativeTestSchema.Prepare("""
            <StackPanel>
                <Button x:Name="Notify" Command="{wx:Call Export(State.Pending, notify: true)}" />
                <Button x:Name="Retry" Command="{wx:Call Export(attempts: 42, state: State.Pending)}" />
            </StackPanel>
            """, dataType: "local:ExportVm", extraSource: model);
        fixture.AssertSuccess(2);
        RunOnSta(() =>
        {
            var (assembly, view, _) = LoadLiveView(fixture);
            dynamic vm = Activator.CreateInstance(assembly.GetType("NativePrepareFixture.ExportVm", throwOnError: true)!)!;
            view.DataContext = vm;
            FlushDispatcher();
            ExecuteCommand(view, "Notify");
            Assert.Equal(1, (int)vm.Result);
            ExecuteCommand(view, "Retry");
            Assert.Equal(42, (int)vm.Result);
        });

        NativeTestSchema.Prepare("""<Button Command="{wx:Call Export(State.Pending)}" />""",
            dataType: "local:ExportVm", extraSource: model).AssertFailure("TX0233");
    }

    [Fact]
    public void Duplicate_non_params_named_arguments_are_rejected_at_compile_time()
    {
        const string model = """
            namespace NativePrepareFixture
            {
                public enum ExportMode
                {
                    Standard,
                    Fast
                }

                public sealed class ExportVm
                {
                    public void Export(ExportMode mode, int a, int b) { }
                }
            }
            """;

        var duplicateShortEnum = NativeTestSchema.Prepare("""
            <Button Command="{Call Export(mode: Fast, a: 1, a: 2)}" />
            """, dataType: "local:ExportVm", extraSource: model, implicitExtensions: true);
        duplicateShortEnum.AssertFailure("TX0233");

        var duplicateQualifiedEnum = NativeTestSchema.Prepare("""
            <Button Command="{Call Export(mode: ExportMode.Fast, a: 1, a: 2)}" />
            """, dataType: "local:ExportVm", extraSource: model, implicitExtensions: true);
        duplicateQualifiedEnum.AssertFailure("TX0233");

        var duplicateClick = NativeTestSchema.Prepare("""
            <Button Click="{Call Export(mode: Fast, a: 1, a: 2)}" />
            """, dataType: "local:ExportVm", extraSource: model, implicitExtensions: true);
        duplicateClick.AssertFailure("TX0233");

        var valid = NativeTestSchema.Prepare("""
            <Button Command="{Call Export(mode: ExportMode.Fast, a: 1, b: 2)}" />
            """, dataType: "local:ExportVm", extraSource: model, implicitExtensions: true);
        valid.AssertSuccess(1);
    }

    [Fact]
    public void Escaped_enum_identifiers_work_with_nullable_and_variadic_parameters()
    {
        var fixture = NativeTestSchema.Prepare("""
            <Button x:Name="Apply" Command="{wx:Call @switch(@event.@class, @out.@in.@default)}" />
            """, dataType: "local:ExportVm", extraSource: """
            namespace External
            {
                public enum @event { @class }
                public class @out { public enum @in { @default } }
            }
            namespace NativePrepareFixture
            {
                public sealed class ExportVm
                {
                    public string Result { get; private set; } = "";
                    public void @switch(External.@event? first, params External.@out.@in[] rest) => Result = first + "/" + rest[0];
                }
            }
            """);
        fixture.AssertSuccess(1);
        RunOnSta(() =>
        {
            var (assembly, view, _) = LoadLiveView(fixture);
            dynamic vm = Activator.CreateInstance(assembly.GetType("NativePrepareFixture.ExportVm", throwOnError: true)!)!;
            view.DataContext = vm;
            FlushDispatcher();
            ExecuteCommand(view, "Apply");
            Assert.Equal("class/default", (string)vm.Result);
        });
    }

    [Fact]
    public void Parenthesized_member_chains_skip_null_receivers_for_commands_and_events()
    {
        var fixture = Prepare("""
            <StackPanel>
                <Button x:Name="Delete" Command="{Call DeleteByCustomerId((Customer.Id))}" />
                <Button x:Name="Click" Click="{Call DeleteByCustomerId((Customer).Id)}" />
            </StackPanel>
            """);
        fixture.AssertSuccess(1);
        RunOnSta(() =>
        {
            var (asm, view, prepared) = LoadLiveView(fixture);
            dynamic vm = Activator.CreateInstance(asm.GetType("NativePrepareFixture.ParameterizedVm", throwOnError: true)!)!;
            var instance = Activator.CreateInstance(asm.GetType("NativePrepareFixture.View", throwOnError: true)!)!;
            view.DataContext = vm;
            FlushDispatcher();
            WireClick(view, prepared, instance, "Click");
            ExecuteCommand(view, "Delete");
            ClickButton(view, "Click");
            Assert.Equal(0, (int)vm.Pages.Count);
            vm.Customer = (dynamic)Activator.CreateInstance(asm.GetType("NativePrepareFixture.CustomerInfo", throwOnError: true)!, 77, null)!;
            ExecuteCommand(view, "Delete");
            ClickButton(view, "Click");
            Assert.Equal(2, (int)vm.Pages.Count);
        });
    }

    [Fact]
    public void Live_command_and_click_calls_pass_exact_typed_literals_enums_and_property_paths()
    {
        const string markup = """
            <StackPanel>
              <Button x:Name="DeleteClick" Click="{Call Delete(SelectedItem)}" />
              <Button x:Name="DeleteCmd" Command="{Call Delete(SelectedItem)}" />
              <Button x:Name="DeleteNullCmd" Command="{Call Delete(null)}" />
              <Button x:Name="ExportCmd" Command="{Call Export('csv', true)}" />
              <Button x:Name="ExportSingleCharCmd" Command="{Call Export('x', false)}" />
              <Button x:Name="SetPageCmd" Command="{Call SetPage(2)}" />
              <Button x:Name="SetPageClick" Click="{Call SetPage(-5)}" />
              <Button x:Name="SetScaleCmd" Command="{Call SetScale(3.14)}" />
              <Button x:Name="SetCrossNsEnumCmd" Command="{Call SetStatus(WorkStatus.Closed)}" />
              <Button x:Name="SetNullableEnumCmd" Command="{Call SetOptionalStatus(WorkStatus.Closed)}" />
              <Button x:Name="SetNullableEnumNullCmd" Command="{Call SetOptionalStatus(null)}" />
              <Button x:Name="SetLocalEnumCmd" Command="{Call SetLocalStatus(LocalStatus.Published)}" />
              <Button x:Name="SetNestedEnumCmd" Command="{Call SetExportMode(ExportMode.Fast)}" />
              <Button x:Name="CustomerIdCmd" Command="{Call DeleteByCustomerId(Customer.Id)}" />
              <Button x:Name="CustomerIdClick" Click="{Call DeleteByCustomerId(Customer.Id)}" />
              <Button x:Name="CustomerCityCmd" Command="{Call RecordCity(Customer.Address.City)}" />
              <Button x:Name="StructZoneCmd" Command="{Call RecordZone(Location.Zone)}" />
              <Button x:Name="OverloadIntCmd" Command="{Call Apply(7)}" />
              <Button x:Name="OverloadStrCmd" Command="{Call Apply('beta')}" />
              <Button x:Name="OverloadEnumCmd" Command="{Call Apply(WorkStatus.Open)}" />
            </StackPanel>
            """;

        var fixture = Prepare(markup);
        fixture.AssertSuccess(17);

        // Verify zero CommandParameter / RelayCommand boxing in generated code.
        Assert.DoesNotContain("CommandParameter", fixture.Result.GeneratedSource, StringComparison.Ordinal);
        Assert.DoesNotContain("RelayCommand", fixture.Result.GeneratedSource, StringComparison.Ordinal);
        Assert.Contains("__context.Export(\"csv\", true)", fixture.Result.GeneratedSource, StringComparison.Ordinal);
        Assert.Contains("__context.SetPage(2)", fixture.Result.GeneratedSource, StringComparison.Ordinal);
        Assert.Contains("__context.SetStatus(global::ExternalDomain.WorkStatus.@Closed)", fixture.Result.GeneratedSource, StringComparison.Ordinal);

        RunOnSta(() =>
        {
            var (asm, view, prepared) = LoadLiveView(fixture);
            var vmType = asm.GetType("NativePrepareFixture.ParameterizedVm", throwOnError: true)!;
            var itemType = asm.GetType("NativePrepareFixture.OrderItem", throwOnError: true)!;
            var customerType = asm.GetType("NativePrepareFixture.CustomerInfo", throwOnError: true)!;
            var addressType = asm.GetType("NativePrepareFixture.AddressInfo", throwOnError: true)!;
            var statusType = asm.GetType("ExternalDomain.WorkStatus", throwOnError: true)!;
            var localStatusType = asm.GetType("NativePrepareFixture.LocalStatus", throwOnError: true)!;
            var exportModeType = asm.GetType("NativePrepareFixture.ParameterizedVm+ExportMode", throwOnError: true)!;

            dynamic vm = Activator.CreateInstance(vmType)!;
            var firstItem = Activator.CreateInstance(itemType, 10, "Alpha")!;
            var secondItem = Activator.CreateInstance(itemType, 20, "Beta")!;
            vm.SelectedItem = (dynamic)firstItem;
            vm.Customer = (dynamic)Activator.CreateInstance(customerType, 77, Activator.CreateInstance(addressType, "Oslo"))!;

            view.DataContext = (object)vm;
            FlushDispatcher();

            var viewInstance = Activator.CreateInstance(asm.GetType("NativePrepareFixture.View", throwOnError: true)!)!;
            WireClick(view, prepared, viewInstance, "DeleteClick");
            WireClick(view, prepared, viewInstance, "SetPageClick");
            WireClick(view, prepared, viewInstance, "CustomerIdClick");

            // Click="{Call Delete(SelectedItem)}" receives live SelectedItem, tracks updates, and handles null.
            ClickButton(view, "DeleteClick");
            vm.SelectedItem = (dynamic)secondItem;
            ClickButton(view, "DeleteClick");
            vm.SelectedItem = null;
            ClickButton(view, "DeleteClick");
            Assert.Equal(3, (int)vm.DeletedItems.Count);
            Assert.Same(firstItem, (object)vm.DeletedItems[0]);
            Assert.Same(secondItem, (object)vm.DeletedItems[1]);
            Assert.Null((object?)vm.DeletedItems[2]);

            // Command="{Call Delete(SelectedItem)}" & Command="{Call Delete(null)}"
            vm.SelectedItem = (dynamic)firstItem;
            ExecuteCommand(view, "DeleteCmd");
            ExecuteCommand(view, "DeleteNullCmd");
            Assert.Equal(5, (int)vm.DeletedItems.Count);
            Assert.Same(firstItem, (object)vm.DeletedItems[3]);
            Assert.Null((object?)vm.DeletedItems[4]);

            // Command="{Call Export('csv', true)}" and single-char string literal
            ExecuteCommand(view, "ExportCmd");
            ExecuteCommand(view, "ExportSingleCharCmd");
            var exports = Assert.IsType<List<(string Format, bool IncludeHeaders)>>((object)vm.Exports);
            Assert.Equal(new[] { ("csv", true), ("x", false) }, exports);

            // Command="{Call SetPage(2)}", Click="{Call SetPage(-5)}", Command="{Call SetScale(3.14)}"
            ExecuteCommand(view, "SetPageCmd");
            ClickButton(view, "SetPageClick");
            ExecuteCommand(view, "SetScaleCmd");
            var pages = Assert.IsType<List<int>>((object)vm.Pages);
            Assert.Equal(new[] { 2, -5 }, pages);
            var scales = Assert.IsType<List<double>>((object)vm.Scales);
            Assert.Equal(new[] { 3.14 }, scales);

            // Enum literals: cross-namespace, nullable, local, and nested
            ExecuteCommand(view, "SetCrossNsEnumCmd");
            ExecuteCommand(view, "SetNullableEnumCmd");
            ExecuteCommand(view, "SetNullableEnumNullCmd");
            ExecuteCommand(view, "SetLocalEnumCmd");
            ExecuteCommand(view, "SetNestedEnumCmd");
            Assert.Equal(3, (int)vm.StatusChanges.Count);
            Assert.Equal(Enum.Parse(statusType, "Closed"), (object)vm.StatusChanges[0]);
            Assert.Equal(Enum.Parse(statusType, "Closed"), (object)vm.StatusChanges[1]);
            Assert.Null((object?)vm.StatusChanges[2]);
            Assert.Equal(Enum.Parse(localStatusType, "Published"), (object)vm.LocalStatuses[0]);
            Assert.Equal(Enum.Parse(exportModeType, "Fast"), (object)vm.ExportModes[0]);

            // Nested property paths with live evaluation and null-safe intermediate receiver checks
            ExecuteCommand(view, "CustomerIdCmd");
            ClickButton(view, "CustomerIdClick");
            ExecuteCommand(view, "CustomerCityCmd");
            ExecuteCommand(view, "StructZoneCmd");
            Assert.Equal(new[] { 2, -5, 77, 77, 42 }, pages);
            Assert.Equal(new[] { "Oslo" }, Assert.IsType<List<string>>((object)vm.Cities));

            // Null intermediate receiver must safely no-op without throwing NullReferenceException
            vm.Customer = (dynamic)Activator.CreateInstance(customerType, 88, null)!;
            ExecuteCommand(view, "CustomerCityCmd");
            Assert.Single(Assert.IsType<List<string>>((object)vm.Cities));

            vm.Customer = null;
            ExecuteCommand(view, "CustomerIdCmd");
            ClickButton(view, "CustomerIdClick");
            ExecuteCommand(view, "CustomerCityCmd");
            Assert.Equal(new[] { 2, -5, 77, 77, 42 }, pages);

            // Null DataContext on Click handler must safely no-op
            var deleteButton = FindButton(view, "DeleteClick");
            deleteButton.DataContext = null;
            deleteButton.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
            Assert.Equal(5, (int)vm.DeletedItems.Count);

            // Overload resolution picks exact strongly-typed overloads
            ExecuteCommand(view, "OverloadIntCmd");
            ExecuteCommand(view, "OverloadStrCmd");
            ExecuteCommand(view, "OverloadEnumCmd");
            Assert.Equal(new[] { "int:7", "string:beta", "status:Open" },
                Assert.IsType<List<string>>((object)vm.OverloadLog));
        });
    }

    [Theory]
    [InlineData("SaveAsync")]
    [InlineData("SaveValueAsync")]
    public void Live_async_parameterized_command_passes_typed_arguments_and_blocks_reentrancy(string method)
    {
        var markup = $$"""
            <StackPanel>
              <Button x:Name="SaveCmd" Command="{Call {{method}}(SelectedItem, true)}" />
              <Button x:Name="SaveClick" Click="{tx:Call {{method}}(SelectedItem, false), When='CanSave'}" />
            </StackPanel>
            """;

        var fixture = Prepare(markup, declarations: "xmlns:tx=\"urn:typed-xaml\" ");
        fixture.AssertSuccess(2);

        RunOnSta(() =>
        {
            var (asm, view, prepared) = LoadLiveView(fixture);
            var vmType = asm.GetType("NativePrepareFixture.ParameterizedVm", throwOnError: true)!;
            var itemType = asm.GetType("NativePrepareFixture.OrderItem", throwOnError: true)!;
            dynamic vm = Activator.CreateInstance(vmType)!;
            var itemA = Activator.CreateInstance(itemType, 101, "OrderA")!;
            var itemB = Activator.CreateInstance(itemType, 202, "OrderB")!;
            vm.SelectedItem = (dynamic)itemA;

            view.DataContext = (object)vm;
            FlushDispatcher();

            var saveButton = FindButton(view, "SaveCmd");
            var command = Assert.IsAssignableFrom<ICommand>(saveButton.Command);
            var canExecuteChanges = 0;
            command.CanExecuteChanged += (_, _) => canExecuteChanges++;

            Assert.True(command.CanExecute(null));
            command.Execute(null);
            Assert.Equal(1, (int)vm.PendingSaves.Count);
            Assert.Same(itemA, (object)vm.PendingSaves[0].Item);
            Assert.True((bool)vm.PendingSaves[0].Force);

            // Re-entrancy protection: while running, CanExecute is false and re-execution is ignored.
            Assert.False(command.CanExecute(null));
            Assert.True(canExecuteChanges >= 1);
            command.Execute(null);
            Assert.Equal(1, (int)vm.PendingSaves.Count);

            // Complete first save and verify command resumes with updated SelectedItem.
            ((TaskCompletionSource)vm.PendingSaves[0].Gate).SetResult();
            FlushDispatcher();
            Assert.True(command.CanExecute(null));

            vm.SelectedItem = (dynamic)itemB;
            command.Execute(null);
            Assert.Equal(2, (int)vm.PendingSaves.Count);
            Assert.Same(itemB, (object)vm.PendingSaves[1].Item);
            Assert.True((bool)vm.PendingSaves[1].Force);
            ((TaskCompletionSource)vm.PendingSaves[1].Gate).SetResult();
            FlushDispatcher();
            Assert.True(command.CanExecute(null));

            // Guarded async Click="{tx:Call SaveAsync(SelectedItem, false), When='CanSave'}"
            var viewInstance = Activator.CreateInstance(asm.GetType("NativePrepareFixture.View", throwOnError: true)!)!;
            WireClick(view, prepared, viewInstance, "SaveClick");
            ClickButton(view, "SaveClick");
            ClickButton(view, "SaveClick"); // Blocked while in flight
            Assert.Equal(3, (int)vm.PendingSaves.Count);
            Assert.Same(itemB, (object)vm.PendingSaves[2].Item);
            Assert.False((bool)vm.PendingSaves[2].Force);
            ((TaskCompletionSource)vm.PendingSaves[2].Gate).SetResult();
            FlushDispatcher();

            // Resumes after completion
            ClickButton(view, "SaveClick");
            Assert.Equal(4, (int)vm.PendingSaves.Count);
            ((TaskCompletionSource)vm.PendingSaves[3].Gate).SetResult();
            FlushDispatcher();
        });
    }

    [Fact]
    public void Generated_parameterized_call_code_compiles_cleanly_under_csharp73_and_csharp9()
    {
        const string markup = """
            <StackPanel>
              <Button Command="{Call Delete(SelectedItem)}" />
              <Button Command="{Call Export('csv', true), When='CanSave'}" />
              <Button Command="{Call DeleteByCustomerId(Customer.Id)}" />
              <Button Command="{Call SetStatus(WorkStatus.Closed)}" />
              <Button Command="{Call SaveAsync(SelectedItem, true)}" />
              <Button Click="{Call DeleteByCustomerId(Customer.Id), When='CanSave'}" />
              <Button Click="{Call SaveAsync(SelectedItem, true), When='CanSave'}" />
            </StackPanel>
            """;

        var fixture = Prepare(markup);
        fixture.AssertSuccess(7);

        // Full generated source compiles cleanly under C# 9.
        var parse9 = new CSharpParseOptions(LanguageVersion.CSharp9);
        var trees9 = fixture.Compilation.SyntaxTrees
            .Select(tree => CSharpSyntaxTree.ParseText(tree.GetText(TestContext.Current.CancellationToken), parse9))
            .Append(CSharpSyntaxTree.ParseText(fixture.Result.GeneratedSource, parse9));
        var comp9 = CSharpCompilation.Create(
            "ParamCall9_" + Guid.NewGuid().ToString("N"),
            trees9,
            fixture.Compilation.References,
            new CSharpCompilationOptions(OutputKind.DynamicallyLinkedLibrary).WithNullableContextOptions(NullableContextOptions.Enable));
        var issues9 = comp9.GetDiagnostics(TestContext.Current.CancellationToken)
            .Where(d => d.Severity is DiagnosticSeverity.Error or DiagnosticSeverity.Warning)
            .ToArray();
        Assert.True(issues9.Length == 0,
            "LanguageVersion.CSharp9 produced diagnostics:\n" + string.Join(Environment.NewLine, issues9));
        NativeFixture.AssertCompiles(comp9);

        // Verify all emitted {Call} runtime helpers (__WXSG_MethodCommandConverter, command binding
        // initializers, and __WXSG_Call_* sync/async/guarded handlers) compile under C# 7.3 (net48)
        // with zero errors and zero warnings.
        var tree9 = CSharpSyntaxTree.ParseText(fixture.Result.GeneratedSource, parse9);
        var callDeclarations = tree9.GetRoot().DescendantNodes()
            .OfType<Microsoft.CodeAnalysis.CSharp.Syntax.MemberDeclarationSyntax>()
            .Where(member =>
                member is Microsoft.CodeAnalysis.CSharp.Syntax.ClassDeclarationSyntax cls &&
                    cls.Identifier.ValueText == "__WXSG_MethodCommandConverter" ||
                member is Microsoft.CodeAnalysis.CSharp.Syntax.MethodDeclarationSyntax method &&
                    method.Identifier.ValueText.StartsWith("__WXSG_Call_", StringComparison.Ordinal) ||
                member is Microsoft.CodeAnalysis.CSharp.Syntax.FieldDeclarationSyntax field &&
                    field.Declaration.Variables.Any(variable =>
                        variable.Identifier.ValueText.StartsWith("__WXSG_Call_", StringComparison.Ordinal) ||
                        variable.Initializer?.Value.ToString().Contains("__WXSG_MethodCommandConverter", StringComparison.Ordinal) == true))
            .Select(member => member.ToFullString())
            .ToArray();
        Assert.NotEmpty(callDeclarations);
        Assert.Contains(callDeclarations, decl => decl.Contains("__WXSG_MethodCommandConverter", StringComparison.Ordinal));
        Assert.Contains(callDeclarations, decl => decl.Contains("_Run(", StringComparison.Ordinal));
        Assert.Contains(callDeclarations, decl => decl.Contains("_InFlight", StringComparison.Ordinal));

        var callOnlySource = "namespace NativePrepareFixture\n{\ninternal sealed class CallHost73\n{\n" +
            string.Concat(callDeclarations) + "\n}\n}\n";
        var comp73 = CSharpCompilation.Create(
            "ParamCall73_" + Guid.NewGuid().ToString("N"),
            [CSharpSyntaxTree.ParseText(callOnlySource, new CSharpParseOptions(LanguageVersion.CSharp7_3))],
            fixture.Compilation.References.Append(fixture.Compilation.ToMetadataReference()),
            new CSharpCompilationOptions(OutputKind.DynamicallyLinkedLibrary));
        var issues73 = comp73.GetDiagnostics(TestContext.Current.CancellationToken)
            .Where(d => d.Severity is DiagnosticSeverity.Error or DiagnosticSeverity.Warning)
            .ToArray();
        Assert.True(issues73.Length == 0,
            "LanguageVersion.CSharp7_3 produced diagnostics:\n" + string.Join(Environment.NewLine, issues73));
        NativeFixture.AssertCompiles(comp73);
    }

    [Theory]
    [InlineData("""<Button Command="{Call DoesNotExist(SelectedItem)}" />""")]
    [InlineData("""<Button Click="{Call DoesNotExist(SelectedItem)}" />""")]
    [InlineData("""<Button Command="{Call Export('csv')}" />""")]
    [InlineData("""<Button Command="{Call Export('csv', true, 1)}" />""")]
    [InlineData("""<Button Command="{Call SetPage(1, 2)}" />""")]
    [InlineData("""<Button Click="{Call SetPage(1, 2)}" />""")]
    [InlineData("""<Button Command="{Call SetPage('two')}" />""")]
    [InlineData("""<Button Command="{Call Export(42, true)}" />""")]
    [InlineData("""<Button Command="{Call Delete(PageNumber)}" />""")]
    [InlineData("""<Button Command="{Call SetPage(null)}" />""")]
    [InlineData("""<Button Command="{Call SetStatus(OtherStatus.Closed)}" />""")]
    [InlineData("""<Button Command="{Call SetStatus(WorkStatus.DoesNotExist)}" />""")]
    [InlineData("""<Button Command="{Call Delete(UnknownProperty)}" />""")]
    [InlineData("""<Button Click="{Call Delete(UnknownProperty)}" />""")]
    [InlineData("""<Button Command="{Call DeleteByCustomerId(Customer.UnknownProp)}" />""")]
    [InlineData("""<Button Command="{Call ComputePage(2)}" />""")]
    [InlineData("""<Button Command="{Call Secret(1)}" />""")]
    [InlineData("""<Button Command="{Call StaticOp(1)}" />""")]
    public void Rejects_invalid_method_argument_count_argument_type_and_unknown_property_path(string markup)
    {
        var fixture = Prepare(markup);
        fixture.AssertFailure("TX0233");
        Assert.Contains(fixture.Result.Diagnostics, d => d.Id == "TX0233" && d.IsError);
    }

    private static NativeFixture Prepare(string body, string declarations = "") =>
        NativeTestSchema.Prepare(body, dataType: "local:ParameterizedVm", declarations: declarations,
            extraSource: ModelSource, implicitExtensions: true);

    private static (Assembly Assembly, UserControl View, XDocument Prepared) LoadLiveView(NativeFixture fixture)
    {
        var compilation = fixture.Compilation.AddSyntaxTrees(
            CSharpSyntaxTree.ParseText(fixture.Result.GeneratedSource, cancellationToken: TestContext.Current.CancellationToken));
        using var pe = new MemoryStream();
        var emit = compilation.Emit(pe, cancellationToken: TestContext.Current.CancellationToken);
        Assert.True(emit.Success, string.Join(Environment.NewLine, emit.Diagnostics));
        pe.Position = 0;
        var asm = System.Runtime.Loader.AssemblyLoadContext.Default.LoadFromStream(pe);
        var asmName = asm.GetName().Name!;
        var preparedDoc = XDocument.Parse(fixture.Result.PreparedXaml);
        var loadableDoc = new XDocument(preparedDoc);
        foreach (var button in loadableDoc.Descendants(XName.Get("Button", NativeTestSchema.Presentation)))
            button.Attribute("Click")?.Remove();

        var xaml = Regex.Replace(loadableDoc.ToString(), "\\s+x:Class=\"[^\"]+\"", string.Empty);
        xaml = xaml.Replace("clr-namespace:NativePrepareFixture\"", $"clr-namespace:NativePrepareFixture;assembly={asmName}\"");
        using var sr = new StringReader(xaml);
        using var xr = System.Xml.XmlReader.Create(sr);
        var schema = XamlReader.GetWpfSchemaContext();
        using var xamlReader = new System.Xaml.XamlXmlReader(xr, schema, new System.Xaml.XamlXmlReaderSettings { LocalAssembly = asm });
        return (asm, (UserControl)XamlReader.Load(xamlReader), preparedDoc);
    }

    private static Button FindButton(UserControl view, string name) =>
        Assert.IsType<Button>(view.FindName(name));

    private static void ExecuteCommand(UserControl view, string buttonName)
    {
        var button = FindButton(view, buttonName);
        var command = Assert.IsAssignableFrom<ICommand>(button.Command);
        Assert.True(command.CanExecute(null), $"Expected Command on '{buttonName}' to be executable.");
        command.Execute(null);
    }

    private static void WireClick(UserControl view, XDocument prepared, object viewInstance, string buttonName)
    {
        XNamespace wpf = NativeTestSchema.Presentation;
        XNamespace xaml = NativeTestSchema.Xaml;
        var element = Assert.Single(prepared.Descendants(wpf + "Button"),
            item => (string?)item.Attribute(xaml + "Name") == buttonName);
        var handlerName = Assert.IsType<XAttribute>(element.Attribute("Click")).Value;
        var method = viewInstance.GetType().GetMethod(handlerName, BindingFlags.NonPublic | BindingFlags.Instance);
        Assert.NotNull(method);
        FindButton(view, buttonName).Click += method.CreateDelegate<RoutedEventHandler>(viewInstance);
    }

    private static void ClickButton(UserControl view, string buttonName) =>
        FindButton(view, buttonName).RaiseEvent(new RoutedEventArgs(Button.ClickEvent));

    private static void FlushDispatcher()
    {
        var frame = new DispatcherFrame();
        Dispatcher.CurrentDispatcher.BeginInvoke(DispatcherPriority.ApplicationIdle, new Action(() => frame.Continue = false));
        Dispatcher.PushFrame(frame);
    }

    private static void RunOnSta(Action action)
    {
        ExceptionDispatchInfo? error = null;
        var thread = new Thread(() =>
        {
            var dispatcher = Dispatcher.CurrentDispatcher;
            try { dispatcher.Invoke(action, DispatcherPriority.Normal); }
            catch (Exception failure) { error = ExceptionDispatchInfo.Capture(failure); }
            finally { dispatcher.InvokeShutdown(); }
        }) { IsBackground = true };
        thread.SetApartmentState(ApartmentState.STA);
        thread.Start();
        Assert.True(thread.Join(TimeSpan.FromSeconds(20)), "STA parameterized call test timed out.");
        error?.Throw();
    }
}
