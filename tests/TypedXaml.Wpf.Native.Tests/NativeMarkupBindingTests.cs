using System;
using System.IO;
using System.Linq;
using System.Reflection;
using System.Windows.Data;
using Microsoft.CodeAnalysis.CSharp;
using Xunit;

namespace TypedXaml.Wpf.Native.Tests;

public sealed class NativeMarkupBindingTests
{
    [Fact]
    public void PreparedMarkupCreatesWpfBindingTypesForJournaledProperties()
    {
        var fixture = NativeTestSchema.Prepare("""
            <StackPanel>
              <TextBox Text="{wx:Bind Name, Mode=TwoWay, UpdateSourceTrigger=PropertyChanged, Delay=100}" />
              <TextBox Text="{wx:Expression 'Name + Name'}" />
            </StackPanel>
            """, dataType: "local:Draft", extraSource: """
            namespace NativePrepareFixture
            {
                public sealed class Draft : System.ComponentModel.INotifyPropertyChanged
                {
                    public string Name { get; set; } = "";
                    public event System.ComponentModel.PropertyChangedEventHandler? PropertyChanged { add { } remove { } }
                }
            }
            """);
        fixture.AssertSuccess(2);

        using var image = new MemoryStream();
        var result = fixture.Compilation.AddSyntaxTrees(CSharpSyntaxTree.ParseText(fixture.Result.GeneratedSource))
            .Emit(image, cancellationToken: TestContext.Current.CancellationToken);
        Assert.True(result.Success, string.Join(Environment.NewLine, result.Diagnostics));
        var types = Assembly.Load(image.ToArray()).GetTypes();

        var single = CreateMarkupBinding<Binding>(0);
        Assert.Equal(BindingMode.TwoWay, single.Mode);
        Assert.Equal(UpdateSourceTrigger.PropertyChanged, single.UpdateSourceTrigger);
        Assert.Equal(100, single.Delay);
        Assert.Single(single.Path.PathParameters);

        var multi = CreateMarkupBinding<MultiBinding>(1);
        Assert.Equal(BindingMode.OneWay, multi.Mode);
        Assert.NotNull(multi.Converter);
        Assert.Equal(2, multi.Bindings.Count);

        T CreateMarkupBinding<T>(int id) where T : BindingBase
        {
            var type = Assert.Single(types.Where(candidate => candidate.BaseType == typeof(T)));
            Assert.Contains($":{type.Name} Id={id}}}", fixture.Result.PreparedXaml, StringComparison.Ordinal);
            var binding = Assert.IsAssignableFrom<T>(Activator.CreateInstance(type));
            type.GetProperty("Id")!.SetValue(binding, id);
            return binding;
        }
    }
}
