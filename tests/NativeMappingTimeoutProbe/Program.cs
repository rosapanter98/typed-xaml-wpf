using System.Security.Cryptography;
using System.Text;
using System.Xml.Linq;

if (args is not ["--map-csharp-lines", var input, _])
    throw new ArgumentException("This probe stands in for the optional C# line mapper only.");

var request = XDocument.Load(input).Root ?? throw new InvalidDataException("Missing mapping request.");
var source = request.Element("Sources")?.Elements("Source").Single()
    ?? throw new InvalidDataException("Missing mapping request source.");
var hash = (string?)source.Attribute("SHA256")
    ?? throw new InvalidDataException("Missing generated source hash.");
var project = (string?)request.Attribute("ProjectDirectory")
    ?? throw new InvalidDataException("Missing mapping project directory.");
var view = Path.Combine(project, "View.xaml");
var page = request.Element("Pages")?.Elements("Page").Single(item =>
    string.Equals((string?)item.Attribute("OriginalPath"), view, StringComparison.OrdinalIgnoreCase))
    ?? throw new InvalidDataException("Missing captured authored View.xaml.");
if (Convert.ToHexString(SHA256.HashData(File.ReadAllBytes(view))) != (string?)page.Attribute("OriginalByteSHA256"))
    throw new InvalidDataException("The mapping request did not capture the original authored bytes.");

var original = File.ReadAllText(view);
var updated = original.Replace("design anchor", "design update", StringComparison.Ordinal);
if (original == updated) throw new InvalidDataException("Missing design-only fixture anchor.");
File.WriteAllText(view, updated, new UTF8Encoding(encoderShouldEmitUTF8Identifier: true));
File.WriteAllText(Path.Combine(AppContext.BaseDirectory, "mapping-helper.started"), hash);

// A bounded wait keeps this negative test finite even if the build stops enforcing its timeout.
Thread.Sleep(TimeSpan.FromSeconds(30));
return 1;
