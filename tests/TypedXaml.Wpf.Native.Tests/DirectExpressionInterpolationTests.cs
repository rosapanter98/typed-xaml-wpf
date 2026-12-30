using System;
using System.Collections.Immutable;
using System.ComponentModel;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Reflection;
using System.Runtime.ExceptionServices;
using System.Text.RegularExpressions;
using System.Threading;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Data;
using System.Windows.Interop;
using System.Windows.Markup;
using System.Windows.Threading;
using Microsoft.CodeAnalysis;
using Microsoft.CodeAnalysis.CSharp;
using TypedXaml.Wpf.Core.Native;
using XamlToCSharpGenerator.Core.Models;
using Xunit;
using static TypedXaml.Wpf.Native.Tests.NativeDirectView;

namespace TypedXaml.Wpf.Native.Tests;

public sealed class DirectExpressionInterpolationTests
{
    private const string ModelSource = """
        using System.ComponentModel;
        namespace NativePrepareFixture;

        public sealed class ChildBusyVm : INotifyPropertyChanged
        {
            private bool isBusy;
            public bool IsBusy { get => isBusy; set { isBusy = value; PropertyChanged?.Invoke(this, new(nameof(IsBusy))); } }
            public event PropertyChangedEventHandler? PropertyChanged;
        }

        public sealed class InterpolationVm : INotifyPropertyChanged
        {
            private string? firstName = "Ada";
            private string? lastName = "Lovelace";
            private int count = 3;
            private decimal price = 1234.5m;
            private bool isDiscounted = true;
            private bool isBusy;
            private ChildBusyVm? child = new();

            public string? FirstName { get => firstName; set { firstName = value; Raise(nameof(FirstName)); } }
            public string? LastName { get => lastName; set { lastName = value; Raise(nameof(LastName)); } }
            public int Count { get => count; set { count = value; Raise(nameof(Count)); } }
            public decimal Price { get => price; set { price = value; Raise(nameof(Price)); } }
            public bool IsDiscounted { get => isDiscounted; set { isDiscounted = value; Raise(nameof(IsDiscounted)); } }
            public bool IsBusy { get => isBusy; set { isBusy = value; Raise(nameof(IsBusy)); } }
            public ChildBusyVm? Child { get => child; set { child = value; Raise(nameof(Child)); } }

            public void RaiseAll() => PropertyChanged?.Invoke(this, new(""));
            public event PropertyChangedEventHandler? PropertyChanged;
            private void Raise(string name) => PropertyChanged?.Invoke(this, new(name));
        }
        """;

    [Fact]
    public void Direct_multi_property_interpolated_strings_update_live_without_MultiBinding()
    {
        var fixture = PrepareDirect("""
            <StackPanel>
                <TextBlock x:Name="Full" Text='{= $"{FirstName} {LastName} ({Count})"}' />
                <TextBlock x:Name="SingleQuoted" Text="{= $'{FirstName} {LastName}'}" />
                <TextBlock x:Name="ExplicitExpr" Text="{tx:Expression $'{FirstName} {LastName} ({Count})'}" />
                <TextBlock x:Name="FormatExt" Text="{tx:Format '{FirstName} {LastName} ({Count})'}" />
            </StackPanel>
            """);

        fixture.AssertSuccess(4);
        Assert.Contains("__TxDirectBinder_", fixture.Result.PreparedXaml);
        Assert.DoesNotContain("__WXSG_Binding_", fixture.Result.PreparedXaml);
        Assert.DoesNotContain("MultiBinding", fixture.Result.GeneratedSource);
        Assert.Contains("case \"FirstName\":", fixture.Result.GeneratedSource);
        Assert.Contains("case \"LastName\":", fixture.Result.GeneratedSource);
        Assert.Contains("case \"Count\":", fixture.Result.GeneratedSource);

        RunOnSta(() =>
        {
            var (asm, view) = LoadLiveView(fixture);
            dynamic vm = Activator.CreateInstance(asm.GetType("NativePrepareFixture.InterpolationVm", true)!)!;
            view.DataContext = vm;

            var full = (TextBlock)view.FindName("Full")!;
            var singleQuoted = (TextBlock)view.FindName("SingleQuoted")!;
            var explicitExpr = (TextBlock)view.FindName("ExplicitExpr")!;
            var formatExt = (TextBlock)view.FindName("FormatExt")!;

            Assert.Equal("Ada Lovelace (3)", full.Text);
            Assert.Equal("Ada Lovelace", singleQuoted.Text);
            Assert.Equal("Ada Lovelace (3)", explicitExpr.Text);
            Assert.Equal("Ada Lovelace (3)", formatExt.Text);

            vm.FirstName = "Grace";
            Assert.Equal("Grace Lovelace (3)", full.Text);
            Assert.Equal("Grace Lovelace", singleQuoted.Text);
            Assert.Equal("Grace Lovelace (3)", explicitExpr.Text);
            Assert.Equal("Grace Lovelace (3)", formatExt.Text);

            vm.LastName = "Hopper";
            Assert.Equal("Grace Hopper (3)", full.Text);
            Assert.Equal("Grace Hopper", singleQuoted.Text);
            Assert.Equal("Grace Hopper (3)", explicitExpr.Text);
            Assert.Equal("Grace Hopper (3)", formatExt.Text);

            vm.Count = 42;
            Assert.Equal("Grace Hopper (42)", full.Text);
            Assert.Equal("Grace Hopper", singleQuoted.Text);
            Assert.Equal("Grace Hopper (42)", explicitExpr.Text);
            Assert.Equal("Grace Hopper (42)", formatExt.Text);

            vm.FirstName = null;
            Assert.Equal(" Hopper (42)", full.Text);
            Assert.Equal(" Hopper", singleQuoted.Text);
        });
    }

    [Fact]
    public void String_and_unsigned_integer_interpolation_does_not_watch_language()
    {
        var fixture = PrepareDirect("""
            <TextBlock Text='{= $"{FirstName} {LastName} ({(uint)Count})"}' />
            """);
        fixture.AssertSuccess(1);
        Assert.Contains("__TxDirectBinder_", fixture.Result.PreparedXaml);
        Assert.DoesNotContain("LanguageObserver", fixture.Result.GeneratedSource);
    }

    [Fact]
    public void Signed_integer_text_and_interpolation_refresh_the_negative_sign_when_language_changes()
    {
        var fixture = PrepareDirect("""
            <StackPanel Language="en-US">
                <TextBlock x:Name="Plain" Text="{Bind Count}" />
                <TextBlock x:Name="Expression" Text="{= Count}" />
                <TextBlock x:Name="Label" Text='{= $"Count {Count}"}' />
            </StackPanel>
            """);
        fixture.AssertSuccess(3);
        RunOnSta(() =>
        {
            var (asm, view) = LoadLiveView(fixture);
            dynamic vm = Activator.CreateInstance(asm.GetType("NativePrepareFixture.InterpolationVm", true)!)!;
            vm.Count = -3;
            view.DataContext = vm;
            var plain = (TextBlock)view.FindName("Plain");
            var expression = (TextBlock)view.FindName("Expression");
            var label = (TextBlock)view.FindName("Label");
            Assert.False(BindingOperations.IsDataBound(label, TextBlock.TextProperty));
            void Check(int value)
            {
                var expected = value.ToString(label.Language.GetSpecificCulture());
                Assert.Equal((expected, expected, "Count " + expected), (plain.Text, expression.Text, label.Text));
            }

            Check(-3);
            ((FrameworkElement)view.Content).Language = XmlLanguage.GetLanguage("nb-NO");
            Dispatcher.CurrentDispatcher.Invoke(() => { }, DispatcherPriority.ApplicationIdle);
            Check(-3);
            vm.Count = -12;
            Check(-12);
        });
    }

    [Fact]
    public void Direct_culture_sensitive_interpolated_strings_respect_Language_and_update_live()
    {
        var fixture = PrepareDirect("""
            <StackPanel Language="en-US">
                <TextBlock x:Name="PriceDouble" Text='{= $"{Price:N2} kr"}' />
                <TextBlock x:Name="PriceSingle" Text="{= $'{Price:N2} kr'}" />
                <TextBlock x:Name="PriceFormat" Text="{tx:Format '{Price:N2} kr'}" />
                <TextBlock x:Name="ConditionalPrice" Text='{= IsDiscounted ? $"{Price:N2} kr" : "Free"}' />
                <Label x:Name="PriceLabel" Content='{= $"{Price:N2} kr"}' />
                <Label x:Name="MixedLabel" Content='{= IsDiscounted ? $"{Price:N2} kr" : (object)Count}' />
            </StackPanel>
            """);

        fixture.AssertSuccess(6);
        Assert.Contains("__TxDirectBinder_", fixture.Result.PreparedXaml);
        Assert.DoesNotContain("__WXSG_Binding_", fixture.Result.PreparedXaml);
        Assert.DoesNotContain("MultiBinding", fixture.Result.GeneratedSource);
        Assert.Contains("string.Create(__culture,", fixture.Result.GeneratedSource);
        Assert.Contains("LanguageObserver", fixture.Result.GeneratedSource);

        RunOnSta(() =>
        {
            var previousCulture = Thread.CurrentThread.CurrentCulture;
            try
            {
                // Contrast thread culture against XAML Language to prove Target Language governs formatting.
                Thread.CurrentThread.CurrentCulture = CultureInfo.GetCultureInfo("fr-FR");

                var (asm, view) = LoadLiveView(fixture);
                dynamic vm = Activator.CreateInstance(asm.GetType("NativePrepareFixture.InterpolationVm", true)!)!;
                view.DataContext = vm;

                using var host = new HwndSource(
                    new HwndSourceParameters("DirectInterpolationCultureHost") { WindowStyle = 0, Width = 100, Height = 100 });
                host.RootVisual = view;
                Dispatcher.CurrentDispatcher.Invoke(() => { }, DispatcherPriority.Loaded);

                var priceDouble = (TextBlock)view.FindName("PriceDouble")!;
                var priceSingle = (TextBlock)view.FindName("PriceSingle")!;
                var priceFormat = (TextBlock)view.FindName("PriceFormat")!;
                var conditionalPrice = (TextBlock)view.FindName("ConditionalPrice")!;
                var priceLabel = (Label)view.FindName("PriceLabel")!;
                var mixedLabel = (Label)view.FindName("MixedLabel")!;

                Assert.Equal("1,234.50 kr", priceDouble.Text);
                Assert.Equal("1,234.50 kr", priceSingle.Text);
                Assert.Equal("1,234.50 kr", priceFormat.Text);
                Assert.Equal("1,234.50 kr", conditionalPrice.Text);
                Assert.Equal("1,234.50 kr", priceLabel.Content);
                Assert.Equal("1,234.50 kr", mixedLabel.Content);

                vm.Price = 9876.54m;
                Assert.Equal("9,876.54 kr", priceDouble.Text);
                Assert.Equal("9,876.54 kr", priceSingle.Text);
                Assert.Equal("9,876.54 kr", priceFormat.Text);
                Assert.Equal("9,876.54 kr", conditionalPrice.Text);
                Assert.Equal("9,876.54 kr", priceLabel.Content);

                // Runtime Language change: en-US -> de-DE
                ((FrameworkElement)view.Content).Language = XmlLanguage.GetLanguage("de-DE");
                Assert.Equal("9.876,54 kr", priceDouble.Text);
                Assert.Equal("9.876,54 kr", priceSingle.Text);
                Assert.Equal("9.876,54 kr", priceFormat.Text);
                Assert.Equal("9.876,54 kr", conditionalPrice.Text);
                Assert.Equal("9.876,54 kr", priceLabel.Content);
                Assert.Equal("9.876,54 kr", mixedLabel.Content);

                vm.IsDiscounted = false;
                Assert.Equal("Free", conditionalPrice.Text);
                Assert.Equal(3, Assert.IsType<int>(mixedLabel.Content));

                vm.IsDiscounted = true;
                vm.Price = 1000.25m;
                Assert.Equal("1.000,25 kr", priceDouble.Text);
                Assert.Equal("1.000,25 kr", conditionalPrice.Text);
                Assert.Equal("1.000,25 kr", priceLabel.Content);
            }
            finally
            {
                Thread.CurrentThread.CurrentCulture = previousCulture;
            }
        });
    }

    [Fact]
    public void Direct_interpolated_string_falls_back_to_FormattableString_under_CSharp9()
    {
        var parseOptions = new CSharpParseOptions(LanguageVersion.CSharp9);
        var references = ((string)AppContext.GetData("TRUSTED_PLATFORM_ASSEMBLIES")!).Split(Path.PathSeparator)
            .Select(path => (MetadataReference)MetadataReference.CreateFromFile(path)).ToImmutableArray();
        const string source = """
            [assembly: System.Windows.Markup.XmlnsPrefix("clr-namespace:NativePrepareFixture", "local")]
            [assembly: System.Windows.Markup.XmlnsPrefix("urn:typed-xaml", "tx")]
            namespace NativePrepareFixture
            {
                public partial class View : System.Windows.Controls.UserControl { }
                public sealed class LegacyVm : System.ComponentModel.INotifyPropertyChanged
                {
                    private decimal price = 1234.5m;
                    public decimal Price { get => price; set { price = value; PropertyChanged?.Invoke(this, new System.ComponentModel.PropertyChangedEventArgs(nameof(Price))); } }
                    public event System.ComponentModel.PropertyChangedEventHandler? PropertyChanged;
                }
            }
            """;
        var compilation = CSharpCompilation.Create("NativeCSharp9_" + Guid.NewGuid().ToString("N"),
            [CSharpSyntaxTree.ParseText(source, parseOptions)], references,
            new CSharpCompilationOptions(OutputKind.DynamicallyLinkedLibrary).WithNullableContextOptions(NullableContextOptions.Enable));
        var xaml = """
            <UserControl xmlns="http://schemas.microsoft.com/winfx/2006/xaml/presentation"
                         xmlns:x="http://schemas.microsoft.com/winfx/2006/xaml"
                         xmlns:local="clr-namespace:NativePrepareFixture"
                         xmlns:tx="urn:typed-xaml"
                         x:Class="NativePrepareFixture.View"
                         x:DataType="local:LegacyVm">
                <StackPanel Language="en-US">
                    <TextBlock x:Name="PriceText" Text='{= $"{Price:N2} kr"}' />
                </StackPanel>
            </UserControl>
            """;
        var input = new XamlFileInput(NativeTestSchema.FilePath, NativeTestSchema.FilePath, "Page", xaml);
        var baseFixture = PrepareDirect("<TextBlock Text=\"{Bind FirstName}\" />");
        var compiler = new WpfNativeBindingCompiler(useBatchedValidation: true, implicitProperties: true, implicitExtensions: true)
        {
            DirectBindings = true,
            DirectTwoWayBindings = true
        };
        var result = compiler.Prepare(input, compilation, baseFixture.Options, TestContext.Current.CancellationToken);
        var fixture = new NativeFixture(compilation, input, baseFixture.Options, result);

        Assert.True(result.Success, string.Join(Environment.NewLine, result.Diagnostics));
        Assert.Contains("__TxDirectBinder_", result.PreparedXaml);
        Assert.DoesNotContain("MultiBinding", result.GeneratedSource);
        Assert.DoesNotContain("string.Create(", result.GeneratedSource);
        Assert.Contains("((global::System.FormattableString)", result.GeneratedSource);
        Assert.Contains(").ToString(__culture)", result.GeneratedSource);

        // Generated code must compile under C# 9 as well.
        var generatedCompilation = compilation.AddSyntaxTrees(
            CSharpSyntaxTree.ParseText(result.GeneratedSource, parseOptions, cancellationToken: TestContext.Current.CancellationToken));
        using var pe = new MemoryStream();
        var emit = generatedCompilation.Emit(pe, cancellationToken: TestContext.Current.CancellationToken);
        Assert.True(emit.Success, string.Join(Environment.NewLine, emit.Diagnostics));

        RunOnSta(() =>
        {
            pe.Position = 0;
            var asm = System.Runtime.Loader.AssemblyLoadContext.Default.LoadFromStream(pe);
            var view = ParseLiveView(asm, result.PreparedXaml);
            dynamic vm = Activator.CreateInstance(asm.GetType("NativePrepareFixture.LegacyVm", true)!)!;
            view.DataContext = vm;

            using var host = new HwndSource(
                new HwndSourceParameters("LegacyCultureHost") { WindowStyle = 0, Width = 100, Height = 100 });
            host.RootVisual = view;
            Dispatcher.CurrentDispatcher.Invoke(() => { }, DispatcherPriority.Loaded);

            var priceText = (TextBlock)view.FindName("PriceText")!;
            Assert.Equal("1,234.50 kr", priceText.Text);
            ((FrameworkElement)view.Content).Language = XmlLanguage.GetLanguage("de-DE");
            Assert.Equal("1.234,50 kr", priceText.Text);
        });
    }

    [Fact]
    public void Direct_bool_to_Visibility_forms_emit_zero_converter_and_update_live()
    {
        var fixture = PrepareDirect("""
            <StackPanel>
                <Border x:Name="ImplicitVisible" Visibility="{Visible IsBusy}" />
                <Border x:Name="PrefixedVisible" Visibility="{tx:Visible IsBusy}" />
                <Border x:Name="NegatedVisible" Visibility="{Visible !IsBusy}" />
                <Border x:Name="HiddenVisible" Visibility="{Visible IsBusy, Hidden=True}" />
                <Border x:Name="TernaryVisible" Visibility="{= IsBusy ? Visibility.Visible : Visibility.Collapsed}" />
                <Border x:Name="DirectBindVisible" Visibility="{Bind IsBusy}" />
                <Border x:Name="DirectBindFallback" Visibility="{Bind IsBusy, FallbackValue=Hidden}" />
                <Border x:Name="MultiHopBindVisible" Visibility="{Bind Child.IsBusy}" />
            </StackPanel>
            """);

        fixture.AssertSuccess(8);
        Assert.Contains("__TxDirectBinder_", fixture.Result.PreparedXaml);
        Assert.DoesNotContain("__WXSG_Binding_", fixture.Result.PreparedXaml);
        Assert.DoesNotContain("MultiBinding", fixture.Result.GeneratedSource);
        Assert.DoesNotContain("BooleanToVisibilityConverter", fixture.Result.GeneratedSource);
        Assert.Contains("IsPlainLocalValue(__target, global::System.Windows.UIElement.VisibilityProperty)", fixture.Result.GeneratedSource);
        Assert.Contains("global::System.Windows.Visibility.Hidden", fixture.Result.GeneratedSource);

        RunOnSta(() =>
        {
            var (asm, view) = LoadLiveView(fixture);
            dynamic vm = Activator.CreateInstance(asm.GetType("NativePrepareFixture.InterpolationVm", true)!)!;
            view.DataContext = vm;

            var implicitVisible = (Border)view.FindName("ImplicitVisible")!;
            var prefixedVisible = (Border)view.FindName("PrefixedVisible")!;
            var negatedVisible = (Border)view.FindName("NegatedVisible")!;
            var hiddenVisible = (Border)view.FindName("HiddenVisible")!;
            var ternaryVisible = (Border)view.FindName("TernaryVisible")!;
            var directBindVisible = (Border)view.FindName("DirectBindVisible")!;
            var directBindFallback = (Border)view.FindName("DirectBindFallback")!;
            var multiHopBindVisible = (Border)view.FindName("MultiHopBindVisible")!;

            // Initial: IsBusy = false, Child.IsBusy = false
            Assert.Equal(Visibility.Collapsed, implicitVisible.Visibility);
            Assert.Equal(Visibility.Collapsed, prefixedVisible.Visibility);
            Assert.Equal(Visibility.Visible, negatedVisible.Visibility);
            Assert.Equal(Visibility.Hidden, hiddenVisible.Visibility);
            Assert.Equal(Visibility.Collapsed, ternaryVisible.Visibility);
            Assert.Equal(Visibility.Collapsed, directBindVisible.Visibility);
            Assert.Equal(Visibility.Collapsed, directBindFallback.Visibility);
            Assert.Equal(Visibility.Collapsed, multiHopBindVisible.Visibility);

            // Layout guard avoids redundant writes when Visibility is unchanged
            object marker = Visibility.Collapsed;
            implicitVisible.SetValue(UIElement.VisibilityProperty, marker);
            object bindMarker = Visibility.Collapsed;
            directBindVisible.SetValue(UIElement.VisibilityProperty, bindMarker);
            vm.RaiseAll();
            Assert.Same(marker, implicitVisible.ReadLocalValue(UIElement.VisibilityProperty));
            Assert.Same(bindMarker, directBindVisible.ReadLocalValue(UIElement.VisibilityProperty));

            // Flip IsBusy = true
            vm.IsBusy = true;
            Assert.Equal(Visibility.Visible, implicitVisible.Visibility);
            Assert.Equal(Visibility.Visible, prefixedVisible.Visibility);
            Assert.Equal(Visibility.Collapsed, negatedVisible.Visibility);
            Assert.Equal(Visibility.Visible, hiddenVisible.Visibility);
            Assert.Equal(Visibility.Visible, ternaryVisible.Visibility);
            Assert.Equal(Visibility.Visible, directBindVisible.Visibility);
            Assert.Equal(Visibility.Visible, directBindFallback.Visibility);

            // Multi-hop bool -> Visibility
            vm.Child.IsBusy = true;
            Assert.Equal(Visibility.Visible, multiHopBindVisible.Visibility);
            vm.Child.IsBusy = false;
            Assert.Equal(Visibility.Collapsed, multiHopBindVisible.Visibility);

            // Flip IsBusy = false
            vm.IsBusy = false;
            Assert.Equal(Visibility.Collapsed, implicitVisible.Visibility);
            Assert.Equal(Visibility.Collapsed, prefixedVisible.Visibility);
            Assert.Equal(Visibility.Visible, negatedVisible.Visibility);
            Assert.Equal(Visibility.Hidden, hiddenVisible.Visibility);
            Assert.Equal(Visibility.Collapsed, ternaryVisible.Visibility);
            Assert.Equal(Visibility.Collapsed, directBindVisible.Visibility);
            Assert.Equal(Visibility.Collapsed, directBindFallback.Visibility);

            // Missing DataContext restores defaults and applies FallbackValue
            view.DataContext = null;
            Assert.Equal(Visibility.Visible, implicitVisible.Visibility);
            Assert.Equal(Visibility.Hidden, directBindFallback.Visibility);
        });
    }

    private static NativeFixture PrepareDirect(string body) =>
        NativeTestSchema.Prepare(body, dataType: "local:InterpolationVm",
            declarations: "xmlns:tx=\"urn:typed-xaml\" ", extraSource: ModelSource,
            implicitProperties: true, implicitExtensions: true, directBindings: true);

}

internal static class NativeDirectView
{
    internal static (Assembly Assembly, UserControl View) LoadLiveView(NativeFixture fixture)
    {
        var compilation = fixture.Compilation.AddSyntaxTrees(
            CSharpSyntaxTree.ParseText(fixture.Result.GeneratedSource, (CSharpParseOptions)fixture.Compilation.SyntaxTrees.First().Options,
                cancellationToken: TestContext.Current.CancellationToken));
        using var pe = new MemoryStream();
        var emit = compilation.Emit(pe, cancellationToken: TestContext.Current.CancellationToken);
        Assert.True(emit.Success, string.Join(Environment.NewLine, emit.Diagnostics));
        pe.Position = 0;
        var asm = System.Runtime.Loader.AssemblyLoadContext.Default.LoadFromStream(pe);
        return (asm, ParseLiveView(asm, fixture.Result.PreparedXaml));
    }

    internal static UserControl ParseLiveView(Assembly asm, string preparedXaml)
    {
        var asmName = asm.GetName().Name!;
        var xaml = Regex.Replace(preparedXaml, "\\s+x:Class=\"[^\"]+\"", string.Empty);
        xaml = xaml.Replace("clr-namespace:NativePrepareFixture\"", $"clr-namespace:NativePrepareFixture;assembly={asmName}\"");
        using var sr = new StringReader(xaml);
        using var xr = System.Xml.XmlReader.Create(sr);
        var schema = XamlReader.GetWpfSchemaContext();
        using var xamlReader = new System.Xaml.XamlXmlReader(xr, schema, new System.Xaml.XamlXmlReaderSettings { LocalAssembly = asm });
        return (UserControl)XamlReader.Load(xamlReader);
    }

    internal static void RunOnSta(Action action)
    {
        Exception? failure = null;
        var thread = new Thread(() =>
        {
            try
            {
                action();
            }
            catch (Exception ex)
            {
                failure = ex;
            }
            finally
            {
                var dispatcher = Dispatcher.CurrentDispatcher;
                if (!dispatcher.HasShutdownStarted)
                    dispatcher.InvokeShutdown();
            }
        });
        thread.SetApartmentState(ApartmentState.STA);
        thread.Start();
        thread.Join();
        if (failure is not null)
            ExceptionDispatchInfo.Capture(failure).Throw();
    }
}
