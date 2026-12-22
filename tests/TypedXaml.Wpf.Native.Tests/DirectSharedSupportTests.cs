using System;
using System.Windows.Controls;
using Microsoft.CodeAnalysis.CSharp;
using TypedXaml.Wpf.Core.Emission;
using TypedXaml.Wpf.Core.Native;
using XamlToCSharpGenerator.Core.Models;
using Xunit;

namespace TypedXaml.Wpf.Native.Tests;

public sealed partial class DirectBindingTests
{
    private const string SharedOwner = "global::__SharedBindingSupport";

    private static WpfNativeBindingCompiler SharedCompiler() =>
        new(true, [], [], false, SharedOwner, null, implicitProperties: true, implicitExtensions: true)
        {
            DirectBindings = true,
            DirectTwoWayBindings = true
        };

    [Fact]
    public void Shared_direct_helpers_cover_live_templates_and_independent_view_subscriptions()
    {
        var fixture = PrepareDirect("""
            <StackPanel>
                <TextBox x:Name="Editor" Text="{Bind Title, UpdateSourceTrigger=PropertyChanged}" />
                <ListBox ItemsSource="{Bind Customers}" SelectedIndex="{Bind SelectedIndex}" />
            </StackPanel>
            """);
        fixture.AssertSuccess(3);
        var compilation = fixture.Compilation.AddSyntaxTrees(CSharpSyntaxTree.ParseText("""
            namespace NativePrepareFixture;
            public partial class Rows : System.Windows.Controls.UserControl { }
            """));
        var rowsInput = new XamlFileInput("Rows.xaml", "Rows.xaml", "Page", """
            <UserControl xmlns="http://schemas.microsoft.com/winfx/2006/xaml/presentation"
                         xmlns:x="http://schemas.microsoft.com/winfx/2006/xaml"
                         xmlns:local="clr-namespace:NativePrepareFixture" x:Class="NativePrepareFixture.Rows">
                <ItemsControl>
                    <ItemsControl.ItemTemplate>
                        <DataTemplate DataType="{x:Type local:DirectVm}">
                            <TextBlock Language="en-US" Text="{Bind Progress, StringFormat=N2}" />
                        </DataTemplate>
                    </ItemsControl.ItemTemplate>
                </ItemsControl>
            </UserControl>
            """);
        var compiler = SharedCompiler();
        var token = TestContext.Current.CancellationToken;
        var view = compiler.Prepare(fixture.Input, compilation, fixture.Options, token);
        var rows = compiler.Prepare(rowsInput, compilation, fixture.Options, token);
        Assert.True(view.Success, string.Join(Environment.NewLine, view.Diagnostics));
        Assert.True(rows.Success, string.Join(Environment.NewLine, rows.Diagnostics));
        Assert.Equal(fixture.Result.PreparedXaml, view.PreparedXaml);
        Assert.Contains("__TxDirectTemplate_", rows.PreparedXaml);
        Assert.DoesNotContain("__TxDirectBinder_", rows.PreparedXaml);
        Assert.True(view.BindingSupport.HasFlag(WpfNativeBindingSupport.DirectObservation));
        Assert.False(view.BindingSupport.HasFlag(WpfNativeBindingSupport.DirectLanguage));
        Assert.True(rows.BindingSupport.HasFlag(WpfNativeBindingSupport.DirectObservation | WpfNativeBindingSupport.DirectLanguage));

        // An unchanged template contributes its stored page flags during a partial rebuild.
        var previous = Enum.Parse<WpfNativeBindingSupport>(rows.BindingSupport.ToString());
        var support = WpfNativeBindingCompiler.EmitSharedBindingSupport(SharedOwner, view.BindingSupport | previous);
        // Compile exactly the same sources as WPF's temporary assembly. Both the
        // root and the item template must still expose their attached property.
        var markupOptions = CSharpParseOptions.Default.WithPreprocessorSymbols(WpfNativeDirectBindingEmitter.TemporarySymbol);
        var temporary = compilation.AddSyntaxTrees(
            CSharpSyntaxTree.ParseText(view.GeneratedSource, markupOptions),
            CSharpSyntaxTree.ParseText(rows.GeneratedSource, markupOptions),
            CSharpSyntaxTree.ParseText(support, markupOptions));
        NativeFixture.AssertCompiles(temporary);
        Assert.Null(temporary.GetTypeByMetadataName("__SharedBindingSupport+DirectSession"));
        var ns = Assert.Single(temporary.Assembly.GlobalNamespace.GetNamespaceMembers(), item => item.Name == "NativePrepareFixture");
        foreach (var prefix in new[] { "__TxDirectBinder_", "__TxDirectTemplate_" })
        {
            var binder = Assert.Single(ns.GetTypeMembers(),
                type => type.Name.StartsWith(prefix, StringComparison.Ordinal));
            Assert.Empty(binder.GetTypeMembers("Session"));
            foreach (var name in new[] { "AttachProperty", "GetAttach", "SetAttach" })
            {
                var member = Assert.Single(binder.GetMembers(name));
                Assert.True(member.IsStatic);
                Assert.Equal(Microsoft.CodeAnalysis.Accessibility.Public, member.DeclaredAccessibility);
            }
        }

        var combined = compilation.AddSyntaxTrees(
            CSharpSyntaxTree.ParseText(rows.GeneratedSource, path: "Rows.g.cs"),
            CSharpSyntaxTree.ParseText(support, path: "typed-xaml.binding-support.g.cs"));
        var (assembly, _) = EmitAssembly(fixture with { Compilation = combined, Result = view });
        var owner = assembly.GetType("__SharedBindingSupport+DirectSession", throwOnError: true);
        Assert.Equal(owner, Assert.Single(assembly.GetTypes(), t => t.Name.StartsWith("__TxObservation", StringComparison.Ordinal)).DeclaringType);
        Assert.Equal(owner, Assert.Single(assembly.GetTypes(), t => t.Name == "LanguageObserver").DeclaringType);

        RunOnSta(() =>
        {
            var form = ParseLiveView(assembly, view.PreparedXaml);
            var list = (ItemsControl)ParseLiveView(assembly, rows.PreparedXaml).Content;
            var row = (TextBlock)list.ItemTemplate.LoadContent();
            dynamic model = Activator.CreateInstance(assembly.GetType("NativePrepareFixture.DirectVm", true)!)!;
            form.DataContext = row.DataContext = model;
            Assert.Equal("42.50", row.Text);
            ((TextBox)form.FindName("Editor")).Text = "Updated";
            Assert.Equal("Updated", (string)model.Title);
            form.DataContext = null;
            model.Progress = 7.25;
            Assert.Equal("7.25", row.Text);
        });
    }

    [Fact]
    public void One_time_only_view_compiles_without_shared_observation()
    {
        var fixture = PrepareDirect("""<TextBlock Text="{Bind Title, Mode=OneTime}" />""");
        var view = SharedCompiler().Prepare(fixture.Input, fixture.Compilation, fixture.Options, TestContext.Current.CancellationToken);
        Assert.True(view.Success, string.Join(Environment.NewLine, view.Diagnostics));
        Assert.Contains("__TxDirectBinder_", view.PreparedXaml);
        Assert.False(view.BindingSupport.HasFlag(WpfNativeBindingSupport.DirectObservation));
        var support = WpfNativeBindingCompiler.EmitSharedBindingSupport(SharedOwner, view.BindingSupport);
        NativeFixture.AssertCompiles(fixture.Compilation.AddSyntaxTrees(
            CSharpSyntaxTree.ParseText(view.GeneratedSource), CSharpSyntaxTree.ParseText(support)));
    }
}
