using System;
using System.ComponentModel;
using System.Threading.Tasks;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Threading;
using Xunit;

namespace TypedXaml.Wpf.Native.Tests;

public sealed partial class DirectBindingTests
{
    [Theory]
    [InlineData("name", false)]
    [InlineData("getter", false)]
    [InlineData("failure", false)]
    [InlineData("getter", true)]
    [InlineData("failure", true)]
    public void Worker_delivery_discards_a_stale_read_after_rebinding(string rebindAt, bool expression)
    {
        var fixture = PrepareParity(expression
            ? """<TextBlock x:Name="Label" Text="{= Count + 1}" />"""
            : """<TextBlock x:Name="Label" Text="{Bind Count}" />""", """
            public sealed class TransferVm(int value) : INotifyPropertyChanged
            {
                private sealed class CustomArgs(System.Action rebind) : PropertyChangedEventArgs("Count")
                {
                    public override string PropertyName { get { rebind(); return "Count"; } }
                }
                public event PropertyChangedEventHandler? PropertyChanged;
                public int Reads { get; private set; }
                public System.Action? OnRead;
                public int Count
                {
                    get { Reads++; OnRead?.Invoke(); return value; }
                }
                public void Send(System.Action? onName) =>
                    PropertyChanged?.Invoke(this, onName is null ? new PropertyChangedEventArgs("Count") : new CustomArgs(onName));
            }
            """);
        fixture.AssertSuccess(1);
        RunOnSta(() =>
        {
            var (asm, view) = LoadLiveView(fixture);
            dynamic Vm(int value) => Activator.CreateInstance(asm.GetType("NativePrepareFixture.TransferVm", true)!, value)!;
            dynamic old = Vm(5), next = Vm(9);
            view.DataContext = old;
            var label = (TextBlock)view.FindName("Label");
            Assert.Null(label.GetBindingExpression(TextBlock.TextProperty));
            Assert.Equal(expression ? "6" : "5", label.Text);
            Action swap = () =>
            {
                view.DataContext = next;
                if (rebindAt == "failure") throw new FormatException();
            };
            if (rebindAt != "name") old.OnRead = swap;
            Task.Run(() => { old.Send(rebindAt == "name" ? swap : null); }).GetAwaiter().GetResult();
            Assert.Same((object)old, view.DataContext);
            view.Dispatcher.Invoke(() => { }, DispatcherPriority.Background);
            Assert.Equal(expression ? "10" : "9", label.Text);
            Assert.Equal(1, (int)next.Reads);
        });
    }

    [Theory]
    [InlineData("named")]
    [InlineData("wildcard")]
    [InlineData("clear")]
    public void Refresh_stops_when_the_first_target_rebinds_the_entire_view(string trigger)
    {
        var fixture = PrepareDirect("""
            <StackPanel>
                <TextBlock x:Name="Label" Text="{Bind Title}" />
                <TextBox x:Name="Editor" Text="{Bind Title, Mode=TwoWay, UpdateSourceTrigger=LostFocus}" />
            </StackPanel>
            """);
        fixture.AssertSuccess(2);
        RunOnSta(() =>
        {
            var (asm, view) = LoadLiveView(fixture);
            dynamic Vm() => Activator.CreateInstance(asm.GetType("NativePrepareFixture.DirectVm", true)!)!;
            dynamic old = Vm(), next = Vm();
            next.Title = "next";
            view.DataContext = old;
            var label = (TextBlock)view.FindName("Label");
            var editor = (TextBox)view.FindName("Editor");
            if (trigger == "wildcard") label.Text = "change on wildcard";
            var text = DependencyPropertyDescriptor.FromProperty(TextBlock.TextProperty, typeof(TextBlock));
            void Rebind(object? sender, EventArgs e)
            {
                text.RemoveValueChanged(label, Rebind);
                view.DataContext = next;
                editor.Text = "draft";
            }
            text.AddValueChanged(label, Rebind);
            if (trigger == "clear")
                view.DataContext = null;
            else
                Task.Run(() =>
                {
                    if (trigger == "wildcard") old.RaiseAll();
                    else old.Title = "old";
                }).GetAwaiter().GetResult();
            view.Dispatcher.Invoke(() => { }, DispatcherPriority.Background);
            Assert.Equal("next", label.Text);
            Assert.Equal("draft", editor.Text);
            editor.RaiseEvent(new RoutedEventArgs(UIElement.LostFocusEvent));
            Assert.Equal("draft", (string)next.Title);
            Assert.Equal(trigger == "named" ? "old" : "Hello", (string)old.Title);
        });
    }
}
