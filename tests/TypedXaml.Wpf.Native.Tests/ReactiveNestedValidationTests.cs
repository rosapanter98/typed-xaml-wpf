using System;
using System.Collections.Generic;
using System.ComponentModel;
using System.Windows.Input;
using Xunit;

namespace TypedXaml.Wpf.Native.Tests;

public sealed partial class ReactiveComponentTests
{
    [Theory]
    [InlineData("Order?.Draft?.HasErrors == false")]
    [InlineData("(Order?.Draft)?.HasErrors == false")]
    [InlineData("Order?.Draft is { HasErrors: false }")]
    public void Nested_validation_refreshes_parent_property_and_command(string guard)
    {
        var assembly = Build($$"""
            using System.ComponentModel.DataAnnotations;
            using TypedXaml.Wpf;
            public sealed partial class Draft
            {
                [State, Required] public partial string? Name { get; set; }
            }
            public sealed partial class Order { [State] private Draft? draft = new(); }
            public sealed partial class Editor
            {
                [State] private Order? order = new();
                public bool CanSave => {{guard}};
                [Command(CanExecute = nameof(CanSave))] private void Save() { }
            }
            """, warningsAsErrors: true);
        OnSta(() =>
        {
            dynamic editor = Activator.CreateInstance(assembly.GetType("Editor")!)!;
            var changes = new List<string?>();
            ((INotifyPropertyChanged)editor).PropertyChanged += (_, e) => changes.Add(e.PropertyName);
            ICommand save = editor.SaveCommand;
            int refreshes = 0;
            save.CanExecuteChanged += (_, _) => refreshes++;
            Assert.False(save.CanExecute(null));

            var draft = editor.Order.Draft;
            draft.Name = "Ada";
            Assert.True(save.CanExecute(null));
            Assert.Equal(1, refreshes);
            draft.Name = "Eve";
            editor.Order.Draft = null;
            draft.Name = "";
            Assert.False(save.CanExecute(null));
            Assert.Equal(2, refreshes);
            Assert.Equal(new[] { "CanSave", "CanSave" }, changes);
        });
    }
}
