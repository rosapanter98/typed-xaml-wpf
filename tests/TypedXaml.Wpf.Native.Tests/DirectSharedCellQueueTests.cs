using System;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using System.Windows.Controls;
using System.Windows.Interop;
using System.Windows.Threading;
using Microsoft.CodeAnalysis;
using Microsoft.CodeAnalysis.CSharp;
using TypedXaml.Wpf.Core.Emission;
using TypedXaml.Wpf.Core.Native;
using Xunit;

namespace TypedXaml.Wpf.Native.Tests;

public sealed partial class DirectBindingTests
{
    internal static NativeFixture PrepareQueuedTargets(NativeFixture fixture, bool shared, params string[] symbols)
    {
        Assert.True(fixture.Result.Success, string.Join(Environment.NewLine, fixture.Result.Diagnostics));
        if (symbols.Length == 0) symbols = [WpfNativeDirectBindingEmitter.SharedDispatcherQueueSymbol];
        var parseOptions = CSharpParseOptions.Default.WithPreprocessorSymbols(symbols);
        var comp = fixture.Compilation.RemoveAllSyntaxTrees().AddSyntaxTrees(
            fixture.Compilation.SyntaxTrees.Select(tree => CSharpSyntaxTree.ParseText(tree.GetText(), parseOptions)));
        var compiler = shared ? SharedCompiler() :
            new WpfNativeBindingCompiler(useBatchedValidation: true, implicitProperties: true, implicitExtensions: true)
            { DirectBindings = true, DirectTwoWayBindings = true };
        var result = compiler.Prepare(fixture.Input, comp, fixture.Options, TestContext.Current.CancellationToken);
        Assert.True(result.Success, string.Join(Environment.NewLine, result.Diagnostics));
        var support = WpfNativeBindingCompiler.EmitSharedBindingSupport(SharedOwner, result.BindingSupport);
        var temporary = parseOptions.WithPreprocessorSymbols(symbols.Append(WpfNativeDirectBindingEmitter.TemporarySymbol));
        NativeFixture.AssertCompiles(comp.AddSyntaxTrees(CSharpSyntaxTree.ParseText(result.GeneratedSource, temporary),
            CSharpSyntaxTree.ParseText(support, temporary)));
        var combined = comp.AddSyntaxTrees(CSharpSyntaxTree.ParseText(support, parseOptions));
        NativeFixture.AssertCompiles(combined.AddSyntaxTrees(CSharpSyntaxTree.ParseText(result.GeneratedSource, parseOptions))
            .WithOptions(comp.Options.WithGeneralDiagnosticOption(ReportDiagnostic.Error)));
        return fixture with { Compilation = combined,
            Result = result with { GeneratedSource = string.Concat(symbols.Select(s => "#define " + s + "\n")) + result.GeneratedSource } };
    }

    [Theory]
    [InlineData(false, false)]
    [InlineData(false, true)]
    [InlineData(true, false)]
    [InlineData(true, true)]
    public void Shared_dispatcher_queue_direct_cells_burst_recycle_abort_and_retry(bool shared, bool label)
    {
        var fixture = NativeTestSchema.Prepare($$"""
            <StackPanel>
                {{(label ? """<TextBlock x:Name="Label" Text="{Bind FirstName}" />""" : "")}}
                <DataGrid x:Name="Grid" wx:RowType="local:ExprOrderRow" CanUserAddRows="False" Language="en-US">
                    <Column Bind="FirstName" />
                    <Column Bind="Quantity" />
                    <Column Header="Total" Bind="{= Price * Quantity}" Format="N2" />
                    <Column Header="Discounted" Bind="{= Customer.Discount * Price}" Format="N2" />
                </DataGrid>
            </StackPanel>
            """, dataType: label ? "local:ExprOrderRow" : null, extraSource: ExpressionColumnModel,
            implicitProperties: true, implicitExtensions: true, directBindings: true);
        Assert.DoesNotContain("class CellDispatch", fixture.Result.GeneratedSource);
        fixture = PrepareQueuedTargets(fixture, shared);
        Assert.Contains("class CellDispatch", fixture.Result.GeneratedSource);
        var (asm, _) = EmitAssembly(fixture);
        Assert.Single(asm.GetTypes(), t => t.Name == "SharedQueue");
        RunOnSta(() =>
        {
            var view = ParseLiveView(asm, fixture.Result.PreparedXaml);
            var grid = (DataGrid)view.FindName("Grid");
            var dispatcher = view.Dispatcher;
            dynamic model = Activator.CreateInstance(asm.GetType("NativePrepareFixture.ExprOrderVm", true)!)!;
            dynamic first = model.Rows[0], second = model.Rows[1];
            view.DataContext = first;
            grid.ItemsSource = model.Rows;
            using var host = new HwndSource(new HwndSourceParameters("QueueCells") { WindowStyle = 0, Width = 600, Height = 280 });
            host.RootVisual = view;
            void Pump() => dispatcher.Invoke(() => { }, DispatcherPriority.ApplicationIdle);
            Pump();
            var row = (DataGridRow)grid.ItemContainerGenerator.ContainerFromIndex(0);
            TextBlock Cell(int i) => (TextBlock)grid.Columns[i].GetCellContent(row);
            var name = Cell(0);
            Assert.Equal("Ada", name.Text);
            int posts = 0;
            bool abort = false;
            void Posted(object? sender, DispatcherHookEventArgs e)
            {
                if (dispatcher.CheckAccess() || e.Operation.Priority != DispatcherPriority.Normal) return;
                Interlocked.Increment(ref posts);
                if (abort) e.Operation.Abort();
            }
            dispatcher.Hooks.OperationPosted += Posted;
            try
            {
                Task.Run(() =>
                {
                    for (int i = 1; i <= 40; i++)
                    {
                        first.FirstName = "row-" + i;
                        first.Quantity = i;
                        first.Customer.Discount = 0.5m;
                        second.Quantity = i;
                    }
                }).GetAwaiter().GetResult();
                Assert.Equal(1, posts);
                Pump();
                Assert.Equal("row-40", name.Text);
                Assert.Equal("40", Cell(1).Text);
                Assert.Equal("5,020.00", Cell(2).Text);
                Assert.Equal("62.75", Cell(3).Text);
                if (label) Assert.Equal("row-40", ((TextBlock)view.FindName("Label")).Text);

                abort = true;
                Task.Run(() => first.FirstName = "cancelled").GetAwaiter().GetResult();
                Pump();
                Assert.Equal("row-40", name.Text);
                abort = false;
                Task.Run(() => first.FirstName = "resumed").GetAwaiter().GetResult();
                Pump();
                Assert.Equal("resumed", name.Text);

                Task.Run(() => first.FirstName = "stale").GetAwaiter().GetResult();
                name.DataContext = second;
                Assert.Equal("Grace", name.Text);
                Task.Run(() => second.FirstName = "replacement").GetAwaiter().GetResult();
                Pump();
                Assert.Equal("replacement", name.Text);
                if (label) Assert.Equal("stale", ((TextBlock)view.FindName("Label")).Text);
            }
            finally { dispatcher.Hooks.OperationPosted -= Posted; }
        });
    }
}
