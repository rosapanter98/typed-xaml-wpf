using System;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Interop;
using System.Windows.Markup;
using System.Windows.Threading;
using Microsoft.CodeAnalysis.Text;
using TypedXaml.Wpf.Core.Binding;
using TypedXaml.Wpf.Core.Native;
using Xunit;

namespace TypedXaml.Wpf.Native.Tests;

public sealed partial class DirectBindingTests
{
    private static NativeFixture DisplayFixture(string body) =>
        NativeTestSchema.Prepare(body, dataType: "local:DisplayModel", extraSource: """
            using System;
            using System.ComponentModel;
            namespace NativePrepareFixture;
            public sealed class BooleanToVisibilityConverter : System.Windows.Data.IValueConverter
            {
                public object Convert(object value, Type target, object parameter, System.Globalization.CultureInfo culture)
                    => value is true ? System.Windows.Visibility.Hidden : System.Windows.Visibility.Visible;
                public object ConvertBack(object value, Type target, object parameter, System.Globalization.CultureInfo culture)
                    => throw new NotSupportedException();
            }
            public sealed class DisplayModel : INotifyPropertyChanged
            {
                public decimal Amount { get; private set; } = 1234.5m;
                public decimal? OptionalAmount => Amount;
                public DateTime Due => new DateTime(2028, 2, 29);
                public bool Ready { get; private set; }
                public bool? Optional { get; private set; }
                public event PropertyChangedEventHandler? PropertyChanged;
                public void Update(decimal amount, bool ready, bool? optional)
                {
                    Amount = amount;
                    Ready = ready;
                    Optional = optional;
                    PropertyChanged?.Invoke(this, new(null));
                }
            }
            """);

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void DisplayMigration_view_preserves_live_WPF_formatting_and_visibility(bool direct)
    {
        var fixture = DisplayFixture("""
            <StackPanel>
              <StackPanel.Resources>
                <BooleanToVisibilityConverter x:Key="Show" />
              </StackPanel.Resources>
              <TextBlock Text="{Binding Amount, StringFormat=N2}" />
              <TextBlock Text="{Binding Path=Amount, Mode=Default, StringFormat='Total: {0:N2} &amp; VAT'}" />
              <TextBlock Text="{Binding Due, StringFormat='{}{0:yyyy-MM-dd}'}" />
              <Button Visibility="{Binding Ready, Mode=OneWay, Converter={StaticResource Show}}" />
              <Border Visibility="{Binding Optional, Converter={StaticResource ResourceKey=Show}}" />
            </StackPanel>
            """);
        var token = TestContext.Current.CancellationToken;
        var plan = WpfViewMigration.Create(fixture.Input, fixture.Compilation, new TextSpan(1, 0),
            fixture.Options, false, direct, token, directBindings: direct);
        Assert.NotNull(plan);
        Assert.Empty(plan.Kept);
        Assert.Equal(5, plan.Changes);
        Assert.True(plan.Fix.TryApply(fixture.Input.Text, out var updated));
        var head = direct ? "{" : "{wx:";
        Assert.Contains(head + "Bind Amount, Mode=OneWay, StringFormat=N2}", updated);
        Assert.Contains(head + "Bind Amount, Mode=OneWay, StringFormat='Total: {0:N2} &amp; VAT'}", updated);
        Assert.Contains(head + "Bind Due, Mode=OneWay, StringFormat='{}{0:yyyy-MM-dd}'}", updated);
        Assert.Contains(head + "Visible Ready}", updated);
        Assert.Contains(head + "Bind Optional, Mode=OneWay, Converter={StaticResource ResourceKey=Show}}", updated);

        var input = fixture.Input with { Text = updated };
        var compiler = new WpfNativeBindingCompiler(false, false, direct) { DirectBindings = direct };
        var result = compiler.Prepare(input, fixture.Compilation, fixture.Options, token);
        var migrated = fixture with { Input = input, Result = result };
        migrated.AssertSuccess(5);
        RunOnSta(() =>
        {
            var (assembly, view) = LoadLiveView(migrated);
            var stock = ParseLiveView(assembly, fixture.Result.PreparedXaml);
            var panel = new StackPanel { Children = { stock, view } };
            using var host = new HwndSource(new HwndSourceParameters("MigrationHost")
                { WindowStyle = 0, Width = 100, Height = 100 });
            host.RootVisual = panel;
            var type = assembly.GetType("NativePrepareFixture.DisplayModel", true)!;
            dynamic model = Activator.CreateInstance(type)!;
            panel.DataContext = model;
            Check(Visibility.Collapsed, Visibility.Collapsed);
            Assert.Equal("1,234.50", ((TextBlock)((StackPanel)view.Content).Children[0]).Text);
            model.Update(4200.25m, true, true);
            Check(Visibility.Visible, Visibility.Visible);
            panel.Language = XmlLanguage.GetLanguage("de-DE");
            Check(Visibility.Visible, Visibility.Visible);
            model.Update(-0.125m, false, false);
            Check(Visibility.Collapsed, Visibility.Collapsed);
            model.Update(0m, true, null);
            Check(Visibility.Visible, Visibility.Collapsed);
            panel.DataContext = null;
            Check(Visibility.Visible, Visibility.Visible);
            panel.DataContext = Activator.CreateInstance(type);
            Check(Visibility.Collapsed, Visibility.Collapsed);

            void Check(Visibility ready, Visibility optional)
            {
                Dispatcher.CurrentDispatcher.Invoke(() => { }, DispatcherPriority.Loaded);
                var expected = ((StackPanel)stock.Content).Children;
                var actual = ((StackPanel)view.Content).Children;
                for (var i = 0; i < 3; i++)
                    Assert.Equal(((TextBlock)expected[i]).Text, ((TextBlock)actual[i]).Text);
                Assert.Equal(ready, expected[3].Visibility);
                Assert.Equal(optional, expected[4].Visibility);
                Assert.Equal(ready, actual[3].Visibility);
                Assert.Equal(optional, actual[4].Visibility);
            }
        });
    }

    [Theory]
    [InlineData("N2")]
    [InlineData("{}{0:N2}")]
    [InlineData("'{}{0:#,##0.00}'")]
    [InlineData("&quot;Total, {0:N2} &amp; VAT&quot;")]
    public void DisplayMigration_selection_preserves_the_authored_token_and_checks_for_stale_edits(string format)
    {
        var fixture = DisplayFixture($$"""<TextBlock Text="{Binding StringFormat = {{format}}, Path=Amount}"/>""");
        var source = fixture.Input.Text;
        var selection = new TextSpan(source.IndexOf("Path=Amount", StringComparison.Ordinal), 0);
        var fix = WpfBindingMigrationService.FindQuickFix(fixture.Input, fixture.Compilation, selection,
            fixture.Options, false, TestContext.Current.CancellationToken);
        Assert.NotNull(fix);
        Assert.True(fix.TryApply(source, out var updated));
        Assert.Equal(source.Replace("{Binding StringFormat = " + format + ", Path=Amount}",
            "{wx:Bind Amount, Mode=OneWay, StringFormat=" + format + "}"), updated);
        Assert.False(fix.TryApply(source.Replace("Amount", "Due"), out _));
    }

    [Fact]
    public void DisplayMigration_rejects_ambiguous_resources_modes_targets_and_unproven_formats()
    {
        var fixture = DisplayFixture("""
            <StackPanel>
              <StackPanel.Resources><BooleanToVisibilityConverter x:Key="Flag"/></StackPanel.Resources>
              <TextBlock Text="{Binding Ready, Converter={StaticResource Flag}}" />
              <Button Visibility="{Binding Ready, Converter={StaticResource Missing}}" />
              <Button Visibility="{Binding Ready, Converter={StaticResource Flag}, ConverterParameter=True}" />
              <Button Visibility="{Binding Ready, Mode=TwoWay, Converter={StaticResource Flag}}" />
              <Button Visibility="{Binding Amount, Converter={StaticResource Flag}}" />
              <StackPanel>
                <StackPanel.Resources><local:BooleanToVisibilityConverter x:Key="Flag"/></StackPanel.Resources>
                <Button Visibility="{Binding Ready, Converter={StaticResource Flag}}" />
              </StackPanel>
              <TextBox Text="{Binding Amount, StringFormat=N2}" />
              <TextBlock Text="{Binding Amount, Mode=OneTime, StringFormat=N2}" />
              <TextBlock Text="{Binding Amount, StringFormat=N2, FallbackValue=0}" />
              <TextBlock Text="{Binding OptionalAmount, StringFormat=N2}" />
              <TextBlock Text="{Binding Amount, StringFormat='{}{1:N2}'}" />
              <TextBlock Text="{Binding Amount, StringFormat='{0:#,##0.00}'}" />
              <TextBlock Text="{Binding Amount, StringFormat='{}{0:N2} {0:N3}'}" />
              <TextBlock Text="{Binding Amount, StringFormat=D2}" />
              <TextBlock Text="{Binding Due, StringFormat=Q}" />
              <TextBlock Text="{Binding Due, StringFormat=HH:mm:ss.ffffffff}" />
            </StackPanel>
            """);
        var findings = WpfSemanticBinder.ClassifyMigrationBindings(
            fixture.ParseOriginal(), fixture.Input.Text, fixture.Compilation, TestContext.Current.CancellationToken);
        Assert.Equal(16, findings.Length);
        Assert.All(findings, finding => Assert.Empty(finding.Edits));
    }
}
