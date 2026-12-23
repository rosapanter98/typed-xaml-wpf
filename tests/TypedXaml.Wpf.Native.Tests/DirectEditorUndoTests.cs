using System;
using System.Threading.Tasks;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Data;
using System.Windows.Interop;
using System.Windows.Threading;
using Xunit;

namespace TypedXaml.Wpf.Native.Tests;

public sealed partial class DirectBindingTests
{
    [Fact]
    public void Live_edits_support_undo_and_redo_until_a_worker_replaces_the_text()
    {
        var fixture = PrepareDirect("""
            <TextBox x:Name="Editor" Text="{Bind Title, Mode=TwoWay, UpdateSourceTrigger=PropertyChanged}" />
            """);
        fixture.AssertSuccess(1);
        RunOnSta(() =>
        {
            var (asm, view) = LoadLiveView(fixture);
            using var host = new HwndSource(new HwndSourceParameters("Undo") { WindowStyle = 0 }) { RootVisual = view };
            PumpDispatcher(20);
            dynamic draft = Activator.CreateInstance(asm.GetType("NativePrepareFixture.DirectVm", true)!)!;
            view.DataContext = draft;
            var editor = (TextBox)view.FindName("Editor");
            Assert.Null(editor.GetBindingExpression(TextBox.TextProperty));
            Assert.Equal("Hello", editor.Text);

            editor.SelectAll();
            editor.SelectedText = "Local edit";
            Assert.Equal("Local edit", (string)draft.Title);
            Assert.True(editor.Undo());
            Assert.Equal("Hello", (string)draft.Title);
            Assert.True(editor.Redo());
            Assert.Equal("Local edit", (string)draft.Title);

            editor.Language = System.Windows.Markup.XmlLanguage.GetLanguage("nb-NO");
            const string incoming = "Å 1,20 {0}";
            Task.Run(() => { draft.Title = incoming; }).GetAwaiter().GetResult();
            view.Dispatcher.Invoke(() => { }, DispatcherPriority.ApplicationIdle);
            Assert.Equal(incoming, editor.Text);
            Assert.False(editor.Undo());
            Assert.False(editor.Redo());
            Assert.Equal(incoming, (string)draft.Title);
            Assert.Null(editor.GetBindingExpression(TextBox.TextProperty));

            using (editor.DeclareChangeBlock())
            {
                editor.SelectedText = "nested";
                draft.Title = "New value";
            }
            Assert.Equal("New value", editor.Text);
            Assert.False(editor.CanUndo);
            view.DataContext = null;
            Assert.Equal("", editor.Text);
            Assert.False(editor.CanUndo);
        });
    }

    [Fact]
    public void An_incoming_transfer_respects_a_reentrant_replacement_binding()
    {
        var fixture = PrepareDirect("""
            <TextBox x:Name="Editor" Text="{Bind Title, Mode=TwoWay, UpdateSourceTrigger=PropertyChanged}" />
            """);
        fixture.AssertSuccess(1);
        RunOnSta(() =>
        {
            var (asm, view) = LoadLiveView(fixture);
            dynamic draft = Activator.CreateInstance(asm.GetType("NativePrepareFixture.DirectVm", true)!)!;
            view.DataContext = draft;
            var editor = (TextBox)view.FindName("Editor");
            var replacement = new Binding { Source = "Override", Mode = BindingMode.OneWay };
            editor.TextChanged += (_, _) =>
            {
                if (editor.Text == "Incoming")
                    editor.SetBinding(TextBox.TextProperty, replacement);
            };
            draft.Title = "Incoming";
            Assert.Same(replacement, BindingOperations.GetBinding(editor, TextBox.TextProperty));
            Assert.Equal("Override", editor.Text);
            Assert.Equal("Incoming", (string)draft.Title);
        });
    }

    [Fact]
    public void Derived_editor_keeps_its_custom_text_setter()
    {
        var fixture = NativeTestSchema.Prepare("""
            <local:SpecialEditor x:Name="Editor" Text="{Bind Title, Mode=TwoWay, UpdateSourceTrigger=PropertyChanged}" />
            """, dataType: "local:DirectVm", extraSource: ModelSource + """
            public sealed class SpecialEditor : System.Windows.Controls.TextBox
            {
                public new string Text { get => base.Text; set => base.Text = "Custom " + value; }
            }
            """, implicitProperties: true, implicitExtensions: true, directBindings: true);
        fixture.AssertSuccess(1);
        RunOnSta(() =>
        {
            var (asm, view) = LoadLiveView(fixture);
            var editor = (TextBox)view.FindName("Editor");
            view.DataContext = Activator.CreateInstance(asm.GetType("NativePrepareFixture.DirectVm", true)!)!;
            Assert.Null(editor.GetBindingExpression(TextBox.TextProperty));
            Assert.Equal("Custom Hello", editor.Text);
        });
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void Reusing_an_editor_discards_the_previous_rows_history_and_preserves_undo_settings(bool live)
    {
        var trigger = live ? ", UpdateSourceTrigger=PropertyChanged" : "";
        var fixture = PrepareDirect($$"""
            <TextBox x:Name="Editor" Text="{Bind Title, Mode=TwoWay{{trigger}}}" />
            """);
        fixture.AssertSuccess(1);
        RunOnSta(() =>
        {
            var (asm, view) = LoadLiveView(fixture);
            using var host = new HwndSource(new HwndSourceParameters("Undo") { WindowStyle = 0 }) { RootVisual = view };
            PumpDispatcher(20);
            var type = asm.GetType("NativePrepareFixture.DirectVm", true)!;
            dynamic first = Activator.CreateInstance(type)!;
            dynamic next = Activator.CreateInstance(type)!;
            next.Title = "Incoming row";
            var editor = (TextBox)view.FindName("Editor");
            Assert.Null(editor.GetBindingExpression(TextBox.TextProperty));

            // Keep undo settings independent of the row. Changing UndoLimit itself clears history.
            var settings = new TextBox { UndoLimit = 7 };
            editor.SetBinding(TextBox.UndoLimitProperty, new Binding(nameof(TextBox.UndoLimit)) { Source = settings, Mode = BindingMode.TwoWay });
            editor.SetBinding(TextBox.IsUndoEnabledProperty, new Binding(nameof(TextBox.IsUndoEnabled)) { Source = settings, Mode = BindingMode.TwoWay });
            view.DataContext = first;
            editor.SelectAll();
            editor.SelectedText = "Old edit";
            Assert.True(editor.CanUndo);
            Assert.Equal(live ? "Old edit" : "Hello", (string)first.Title);

            view.DataContext = next;
            Assert.Equal("Incoming row", editor.Text);
            Assert.False(editor.Undo());
            editor.RaiseEvent(new RoutedEventArgs(UIElement.LostFocusEvent));
            Assert.Equal("Incoming row", (string)next.Title);

            Assert.Equal(7, settings.UndoLimit);
            Assert.True(settings.IsUndoEnabled);
            Assert.Equal(7, editor.UndoLimit);
            Assert.True(editor.IsUndoEnabled);
            settings.UndoLimit = 2;
            settings.IsUndoEnabled = false;
            next.Title = "Updated row";
            Assert.Equal("Updated row", editor.Text);
            Assert.Equal(2, editor.UndoLimit);
            Assert.False(editor.IsUndoEnabled);
            settings.IsUndoEnabled = true;
            editor.SelectAll();
            editor.SelectedText = "New edit";
            Assert.True(editor.Undo());
            Assert.Equal("Updated row", editor.Text);
        });
    }
}
