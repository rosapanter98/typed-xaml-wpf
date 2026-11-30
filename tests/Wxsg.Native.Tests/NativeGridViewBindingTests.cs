using System;
using Xunit;

namespace Wxsg.Native.Tests;

public sealed class NativeGridViewBindingTests
{
    private const string Source = """
        namespace NativePrepareFixture
        {
            public sealed class CheckoutRow : Model
            {
                public string Equipment { get; set; } = "";
            }

            public sealed class InheritedColumn : System.Windows.Controls.GridViewColumn { }

            public sealed class HiddenColumn : System.Windows.Controls.GridViewColumn
            {
                public new System.Windows.Data.BindingBase? DisplayMemberBinding { get; set; }
            }
        }
        """;

    [Theory]
    [InlineData("GridViewColumn", "DisplayMemberBinding", "Equipment")]
    [InlineData("local:InheritedColumn", "DisplayMemberBinding", "Equipment")]
    [InlineData("GridViewColumn", "p:GridViewColumn.DisplayMemberBinding", "Path=Equipment, Mode=OneTime")]
    public void ColumnEmitsNativeBindingFromItsDeclaredRow(string columnType, string property, string binding)
    {
        var fixture = Prepare($"<{columnType} x:DataType=\"local:CheckoutRow\" {property}=\"{{wx:Bind {binding}}}\" />");
        fixture.AssertSuccess(1);
        Assert.Contains("NativePrepareFixture.CheckoutRow", fixture.Result.GeneratedSource, StringComparison.Ordinal);
        Assert.Contains("__source.@Equipment", fixture.Result.GeneratedSource, StringComparison.Ordinal);
        Assert.DoesNotContain("wx:Bind", fixture.Result.PreparedXaml, StringComparison.Ordinal);
    }

    [Theory]
    [InlineData("<GridViewColumn DisplayMemberBinding=\"{wx:Bind Name}\" />", "explicit, resolvable x:DataType")]
    [InlineData("<GridViewColumn x:DataType=\"local:CheckoutRow\" DisplayMemberBinding=\"{wx:Bind Missing}\" />", "Missing")]
    [InlineData("<GridViewColumn x:DataType=\"local:CheckoutRow\" DisplayMemberBinding=\"{wx:Bind Equipment, Mode=TwoWay}\" />", "Mode=TwoWay")]
    [InlineData("<GridViewColumn x:DataType=\"local:CheckoutRow\" other:GridViewColumn.DisplayMemberBinding=\"{wx:Bind Equipment}\" />", "dependency property")]
    [InlineData("<local:HiddenColumn x:DataType=\"local:CheckoutRow\" DisplayMemberBinding=\"{wx:Bind Equipment}\" />", "dependency property")]
    public void InvalidColumnBindingsFailAtPreparation(string column, string reason)
    {
        var fixture = Prepare(column);
        fixture.AssertFailure("WXSG0215");
        Assert.Contains(fixture.Result.Diagnostics, diagnostic => diagnostic.Message.Contains(reason, StringComparison.Ordinal));
    }

    private static NativeFixture Prepare(string column) => NativeTestSchema.Prepare($"""
        <ListView>
          <ListView.View>
            <GridView>{column}</GridView>
          </ListView.View>
        </ListView>
        """, dataType: "local:Model", extraSource: Source,
        declarations: $"xmlns:p=\"{NativeTestSchema.Presentation}\" xmlns:other=\"urn:other\"");
}