using System;
using System.Windows.Controls;
using System.Windows.Data;
using Xunit;

namespace TypedXaml.Wpf.Native.Tests;

public sealed partial class DirectBindingTests
{
    private const string ValidatedDraft = """
        using System.ComponentModel;
        namespace NativePrepareFixture;
        public sealed class Draft : INotifyPropertyChanged, INotifyDataErrorInfo
        {
            public event PropertyChangedEventHandler? PropertyChanged;
            public event System.EventHandler<DataErrorsChangedEventArgs>? ErrorsChanged;
            public bool HasErrors { get; private set; }
            public System.Collections.IEnumerable GetErrors(string? name) =>
                HasErrors && name == nameof(Name) ? new[] { "Rejected" } : System.Array.Empty<string>();

            public System.Action? DuringWrite;
            public int Reads;
            public string Saved = "Initial";
            public string Name
            {
                get { Reads++; return Saved; }
                set
                {
                    HasErrors = value == "reject";
                    if (!HasErrors) Saved = value.Trim();
                    ErrorsChanged?.Invoke(this, new(nameof(Name)));
                    PropertyChanged?.Invoke(this, new(nameof(Name)));
                    DuringWrite?.Invoke();
                    if (HasErrors) throw new System.ArgumentException();
                }
            }
        }
        """;

    [Fact]
    public void Queued_validation_follows_each_target_across_source_swaps_and_error_collection_changes()
    {
        var fixture = NativeTestSchema.Prepare("""
            <TextBlock x:Name="Caption" Text="{wx:Error Name}" IsEnabled="{wx:Not HasError(Name)}" />
            """, dataType: "local:Draft", extraSource: """
            using System.ComponentModel;
            namespace NativePrepareFixture;
            public sealed class Draft : INotifyDataErrorInfo
            {
                public string Name => "";
                public bool HasErrors => Errors.Count != 0;
                private System.Collections.ICollection Errors = System.Array.Empty<string>();
                public int Reads;
                public event System.EventHandler<DataErrorsChangedEventArgs>? ErrorsChanged;
                public System.Collections.IEnumerable GetErrors(string? name) { Reads++; return Errors; }
                public void Report(System.Collections.ICollection errors)
                {
                    Errors = errors;
                    ErrorsChanged?.Invoke(this, new(nameof(Name)));
                }
            }
            """);
        fixture.AssertSuccess(2);

        RunOnSta(() =>
        {
            var (assembly, view) = LoadLiveView(fixture);
            var type = assembly.GetType("NativePrepareFixture.Draft", true)!;
            dynamic first = Activator.CreateInstance(type)!;
            dynamic next = Activator.CreateInstance(type)!;
            view.DataContext = (object)first;
            var caption = (TextBlock)view.FindName("Caption");
            var sibling = new TextBlock { DataContext = (object)first };
            var shared = BindingOperations.GetMultiBindingExpression(caption, TextBlock.TextProperty)!.ParentMultiBinding;
            BindingOperations.SetBinding(sibling, TextBlock.TextProperty, shared);
            PumpDispatcher(20);

            first.Report(new string?[] { null, "First", "Ignored" });
            view.DataContext = (object)next;
            next.Report(new System.Collections.ArrayList { null, "Replacement" });
            PumpDispatcher(20);
            Assert.Equal("First", sibling.Text);
            Assert.Equal("Replacement", caption.Text);
            Assert.False(caption.IsEnabled);

            int reads = first.Reads;
            next.Report(new object[] { "Pending" });
            next.Report(Array.Empty<string>());
            PumpDispatcher(20);
            Assert.Equal("", caption.Text);
            Assert.True(caption.IsEnabled);
            Assert.Equal(reads, (int)first.Reads);
            Assert.Equal("First", sibling.Text);
        });
    }

    [Theory]
    [InlineData("", "notify-data-errors")]
    [InlineData(", ValidatesOnNotifyDataErrors=True", "validation")]
    [InlineData(", ValidatesOnNotifyDataErrors=False", "direct-two-way")]
    public void Live_text_retains_rejected_input_and_refreshes_once_on_acceptance(string validationOption, string reason)
    {
        var fixture = NativeTestSchema.Prepare(
            $$"""<TextBox x:Name="Editor" Text="{Bind Name, Mode=TwoWay, UpdateSourceTrigger=PropertyChanged{{validationOption}}}" />""",
            dataType: "local:Draft", extraSource: ValidatedDraft, implicitProperties: true, implicitExtensions: true,
            directBindings: true, directBindingsReport: true, directTwoWay: true);
        fixture.AssertSuccess(1);
        var explanation = Assert.Single(fixture.Result.BindingExplanations);
        Assert.Equal(reason, explanation.ReasonCode);
        bool validated = reason != "direct-two-way";
        if (reason == "notify-data-errors")
            Assert.Contains("Validation.Errors", explanation.Message);

        RunOnSta(() =>
        {
            var (assembly, view) = LoadLiveView(fixture);
            dynamic draft = Activator.CreateInstance(assembly.GetType("NativePrepareFixture.Draft", true)!)!;
            view.DataContext = (object)draft;
            PumpDispatcher(20);
            var editor = (TextBox)view.FindName("Editor");
            var binding = editor.GetBindingExpression(TextBox.TextProperty);
            Assert.Equal(validated, binding != null);
            Assert.Equal("Initial", editor.Text);

            editor.SetCurrentValue(TextBox.TextProperty, "reject");
            Assert.Equal("reject", editor.Text);
            Assert.Equal("Initial", (string)draft.Saved);
            Assert.Equal(validated, Validation.GetHasError(editor));
            if (validated)
                Assert.Same(binding, Assert.Single(Validation.GetErrors(editor)).BindingInError);
            draft.Reads = 0;
            editor.SetCurrentValue(TextBox.TextProperty, " Ada ");
            Assert.Equal("Ada", editor.Text);
            Assert.Equal("Ada", (string)draft.Saved);
            Assert.Equal(1, (int)draft.Reads);
            Assert.False(Validation.GetHasError(editor));
            draft.Name = "External";
            Assert.Equal("External", editor.Text);
        });
    }

    [Fact]
    public void Live_text_refreshes_siblings_and_accepts_a_new_model_during_a_write()
    {
        var fixture = NativeTestSchema.Prepare("""
            <StackPanel>
                <TextBox x:Name="Editor" Text="{Bind Name, UpdateSourceTrigger=PropertyChanged, ValidatesOnNotifyDataErrors=False}" />
                <TextBlock x:Name="Echo" Text="{Bind Name, ValidatesOnNotifyDataErrors=False}" />
            </StackPanel>
            """, dataType: "local:Draft", extraSource: ValidatedDraft, implicitProperties: true, implicitExtensions: true,
            directBindings: true, directTwoWay: true);
        fixture.AssertSuccess(2);
        RunOnSta(() =>
        {
            var (assembly, view) = LoadLiveView(fixture);
            var type = assembly.GetType("NativePrepareFixture.Draft", true)!;
            dynamic first = Activator.CreateInstance(type)!;
            dynamic next = Activator.CreateInstance(type)!;
            next.Saved = "New";
            view.DataContext = (object)first;
            var editor = (TextBox)view.FindName("Editor");
            var echo = (TextBlock)view.FindName("Echo");
            Assert.Null(editor.GetBindingExpression(TextBox.TextProperty));
            string? sibling = null, incoming = null;
            first.DuringWrite = (Action)(() =>
            {
                sibling = echo.Text;
                view.DataContext = (object)next;
                incoming = editor.Text;
            });
            editor.SetCurrentValue(TextBox.TextProperty, " Original ");
            Assert.Equal("Original", sibling);
            Assert.Equal("New", incoming);
            Assert.Equal("New", editor.Text);
            Assert.Equal("New", echo.Text);
            editor.SetCurrentValue(TextBox.TextProperty, " Next ");
            Assert.Equal("Next", (string)next.Saved);
            Assert.Equal("Next", echo.Text);
        });
    }
}
