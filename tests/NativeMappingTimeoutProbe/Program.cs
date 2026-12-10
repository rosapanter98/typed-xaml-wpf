using System.Xml.Linq;

if (args is not ["--map-csharp-lines", var input, _])
    throw new ArgumentException("This probe stands in for the optional C# line mapper only.");

var sources = XDocument.Load(input).Root?.Element("Sources")
    ?? throw new InvalidDataException("Missing mapping request sources.");
var source = sources.Elements("Source").Single();
var hash = (string?)source.Attribute("SHA256")
    ?? throw new InvalidDataException("Missing generated source hash.");
File.WriteAllText(Path.Combine(AppContext.BaseDirectory, "mapping-helper.started"), hash);

// A bounded wait keeps this negative test finite even if the build stops enforcing its timeout.
Thread.Sleep(TimeSpan.FromSeconds(30));
return 1;
