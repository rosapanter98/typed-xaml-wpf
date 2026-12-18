using System.Linq;
using Xunit;

namespace TypedXaml.Wpf.Native.Tests;

public sealed class NativeBindingTypoTests
{
    [Theory]
    [InlineData("Nmae", "Name")]
    [InlineData("name", "Name")]
    [InlineData("Child.Nme", "Name")]
    [InlineData("Chlid.Name", "Child")]
    [InlineData("Chilx.Name", "Child")]
    [InlineData("Child.Namxe", "Name")]
    public void SuggestsTheUniqueClosePropertyOnTheFailingReceiver(string path, string suggestedName)
    {
        var fixture = NativeTestSchema.Prepare("<TextBlock Text=\"{wx:Bind " + path + "}\" />");
        fixture.AssertFailure("TX0215");
        var diagnostic = Assert.Single(fixture.Result.Diagnostics.Where(item => item.Id == "TX0215"));
        Assert.Contains("Path '" + path + "'", diagnostic.Message);
        Assert.EndsWith("Did you mean '" + suggestedName + "'?", diagnostic.Message);
    }

    [Theory]
    [InlineData("Cest")]
    [InlineData("Sttaus")]
    [InlineData("Secre")]
    [InlineData("Calculat")]
    [InlineData("Unrelated")]
    public void OmitsSuggestionsForTiesAndNonBindableMembers(string path)
    {
        var fixture = NativeTestSchema.Prepare("<TextBlock Text=\"{wx:Bind " + path + "}\" />",
            dataType: "local:CandidateModel", extraSource: CandidateSource);
        fixture.AssertFailure("TX0215");
        var diagnostic = Assert.Single(fixture.Result.Diagnostics.Where(item => item.Id == "TX0215"));
        Assert.DoesNotContain("Did you mean", diagnostic.Message);
    }

    [Theory]
    [InlineData("Capton")]
    [InlineData("Caption")]
    public void OmitsSuggestionsForNonWritableTwoWayEndpoints(string path)
    {
        var fixture = NativeTestSchema.Prepare("<TextBox Text=\"{wx:Bind " + path + ", Mode=TwoWay}\" />",
            dataType: "local:CandidateModel", extraSource: CandidateSource);
        fixture.AssertFailure("TX0215");
        var diagnostic = Assert.Single(fixture.Result.Diagnostics.Where(item => item.Id == "TX0215"));
        Assert.DoesNotContain("Did you mean", diagnostic.Message);
    }

    private const string CandidateSource = """
        namespace NativePrepareFixture;
        public class CandidateModel : Model
        {
            public string Cast => "";
            public string Cost => "";
            public static string Status => "";
            private string Secret => "";
            public string Calculate() => "";
            public string Caption => "";
        }
        """;
}
