using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Threading;
using Microsoft.CodeAnalysis;
using Microsoft.CodeAnalysis.Text;
using TypedXaml.Wpf.VisualStudio;

internal static partial class Program
{
    private static void VerifyProfileNavigation()
    {
        // Independent v2 fixture, with UTF-8 multibyte characters before the
        // caret and a logical name different from the physical XAML filename.
        const string markup = "<UserControl xmlns:tx='urn:typed-xaml'>\n  <TextBlock Text=\"{tx:Bind Name}\" />\n</UserControl>";
        const string header = """{"schemaVersion":2,"timestampFrequency":1000,"truncated":false,"bindings":[""";
        const string row = """
            {"file":"Views/Lån.xaml","line":2,"column":14,"member":"Name","target":"TextBlock.Text","engine":"direct","documentHash":"39ae55034d0098283ff363a73f6a76f796c7fcc517fbf58d6f33cd701dfab169","siteId":"4198384b3cb8966bf86a749d4b2b52bc3b25bbbabd3a40301619112c82cfe3e6","notifications":5,"evaluations":6,"writes":6,"failures":0,"elapsedTicks":300,"transitions":null}
            """;
        const string footer = """
            ],"dispatcher":{"arrivals":0,"merged":0,"deliveries":0,"canceled":0,"posts":0,"waitTicks":0,"waitBuckets":[0,0,0,0,0]}}
            """;
        var token = CancellationToken.None;
        var prefix = header + row.Replace("Lån", "Første") + ",";
        var capture = prefix + row + footer;
        var (site, diagnostic) = XamlProfileNavigation.Read(capture, prefix.Length, token);
        Require(XamlProfileCommand.SupportsHost("18.0.0+123") && !XamlProfileCommand.SupportsHost("17.14") &&
            !XamlProfileCommand.SupportsHost(null), "Profile navigation requires Visual Studio 2026.");
        Require(XamlProfileNavigation.LocalFile(@"E:\Measure\profile.json", ".json") &&
            !XamlProfileNavigation.LocalFile(@"\\host\share\profile.json", ".json") &&
            !XamlProfileNavigation.LocalFile("file:///mounted/profile.json", ".json") &&
            !XamlProfileNavigation.LooksLikeCapture(header.Replace("\"bindings\"", "\"summary\":{},\"bindings\"")),
            "Leave unrelated JSON and CLI reports to the regular editor.");
        Require(XamlProfileNavigation.LooksLikeCapture(header) && !XamlProfileNavigation.LooksLikeCapture("{\"bindings\":[]}") &&
            diagnostic is null && site is { File: "Views/Lån.xaml", Line: 2, Column: 14 } &&
            XamlProfileNavigation.Read(capture, capture.IndexOf("elapsedTicks", StringComparison.Ordinal), token).Entry?.File == "Views/Første.xaml" &&
            XamlProfileNavigation.Read(capture, capture.Length - footer.Length, token) == default,
            "Go to Definition should only run inside the selected raw binding, including at its opening brace.");
        var v1 = header.Replace("Version\":2", "Version\":1") + """{"file":"Views/Lån.xaml","line":2,"column":14}]}""";
        Require(XamlProfileNavigation.Read(v1, header.Length, token) is { Entry: null, Error: not null },
            "Legacy snapshots cannot verify source identity.");
        foreach (var invalid in new[] { "C:/Private.xaml", "//server/View.xaml", "../View.xaml", "Views/../Lån.xaml",
            "View.xaml:secret", "file:///View.xaml", "Views/Lån.cs", @"Views\\Lån.xaml", "Views//Lån.xaml" })
            Require(XamlProfileNavigation.Read(header + row.Replace("Views/Lån.xaml", invalid) + footer, header.Length, token).Entry is null,
                "A profile cannot supply a physical path: " + invalid);
        foreach (var invalid in new[] { row.Replace("\"line\":2", "\"line\":0"), row.Replace("\"column\":14", "\"column\":2147483648"),
            row.Replace("\"column\":14", "\"column\":4,\"column\":14"), row.Replace("419838", "ZZZ838"),
            row.Replace("documentHash", "otherHash"), row.Replace("\"direct\"", "\"custom\""), row + ",{" })
            Require(XamlProfileNavigation.Read(header + invalid + footer, header.Length, token).Entry is null,
                "Malformed, duplicate or unverified source metadata must suppress navigation.");
        Require(XamlProfileNavigation.Read(header + string.Join(",", Enumerable.Repeat(row, 4097)) + footer,
            header.Length, token).Entry is null, "The profile site cap must hold even for F12 on the first binding.");
        var trigger = header + row.Replace("direct", "direct-trigger").Replace("null", "3").Replace("Name", "🟢") + footer;
        Require(XamlProfileNavigation.Read(trigger, trigger.IndexOf("🟢", StringComparison.Ordinal) + 1, token).Entry is not null,
            "A UTF-16 caret can fall inside a surrogate pair in a trigger entry.");

        using var workspace = new AdhocWorkspace();
        var basePath = AppContext.BaseDirectory;
        var path = Path.Combine(basePath, "Shared", "Editor.xaml");
        var secondPath = Path.Combine(basePath, "Other", "Editor.xaml");
        Solution WithPage(Solution current, string name, string xaml, string text, bool enabled = true,
            string logical = @"Views\Lån.xaml", bool control = false)
        {
            var config = CreateConfig(xaml, itemGroup: "WxsgNativePage")
                .Replace("is_global = true", "is_global = true\nbuild_property._TypedXamlSupportsEditor39 = " + enabled +
                    "\nbuild_property._TypedXamlSupportsEditor310 = " + control)
                .Replace("TargetPath = Editor.xaml", "TargetPath = " + logical);
            return AddProject(current, Path.Combine(basePath, name + ".csproj"), xaml, text, config).Solution;
        }
        var open = new Dictionary<string, SourceText?>(StringComparer.OrdinalIgnoreCase);
        XamlBindingNavigation.Target? Resolve(Solution solution, XamlProfileNavigation.Site? entry = null)
        {
            var current = entry ?? site!;
            var pages = XamlProfileNavigation.Pages(solution, current, token).ToArray();
            return XamlProfileNavigation.Resolve(current, pages, open, token).Target;
        }
        var crlf = markup.Replace("\n", "\r\n");
        var selected = WithPage(workspace.CurrentSolution, "Loans", path, crlf);
        var linked = WithPage(selected, "OtherOwner", path, crlf);
        var stale = markup.Replace("UserControl", "Grid");
        Require(Resolve(linked) is { } hit && hit.Path == path && hit.Text.ToString(hit.Span) == "Text" &&
            hit.Matches(crlf) && !hit.Matches(stale), "Linked owners of the same page should navigate once at the authored attribute.");
        XamlProfileNavigation.Site Element(int column) => new(site!.File, 2, column, site.DocumentHash,
            "af069094184552e4f4196a9368ba475257bf936299dca59dde7de86044d969a2");
        Require(Resolve(selected, Element(4)) is { } element && element.Text.ToString(element.Span) == "TextBlock" &&
            Resolve(selected, Element(3)) is null, "A shared element identity must not permit a caret on the '<' delimiter.");
        var unicode = markup.Replace(">\n  ", "><!-- row \u2028 separator -->\n  ");
        var measured = new XamlProfileNavigation.Site(site!.File, 2, 14,
            "3c15aaa0502a3057177c71640052ecff7d15ea49fe3726b05c57d9a2f328fcf5", site.SiteId);
        Require(Resolve(WithPage(workspace.CurrentSolution, "Unicode", path, unicode), measured) is { } exact &&
            exact.Text.ToString(exact.Span) == "Text", "The editor must use XML line numbering for profiler coordinates.");
        Require(Resolve(WithPage(workspace.CurrentSolution, "Legacy", path, crlf, enabled: false)) is null &&
            Resolve(WithPage(workspace.CurrentSolution, "WrongFolder", path, crlf, logical: "Other/Lån.xaml")) is null,
            "Older projects and unrelated files with the same leaf name must not be candidates.");
        Require(Resolve(WithPage(selected, "Duplicate", secondPath, markup)) is null &&
            Resolve(WithPage(selected, "Outdated", secondPath, stale))?.Path == path &&
            Resolve(WithPage(selected, "Inconsistent", path, stale)) is null,
            "Require a unique matching physical file, including across linked project contexts.");
        open[path] = SourceText.From(stale);
        Require(Resolve(linked) is null, "Unsaved changes override the saved document even if the measured tag is unchanged.");
        open[path] = null;
        Require(Resolve(linked) is null, "An unreadable open editor must never fall back to the saved document.");
        open[path] = SourceText.From(markup.Replace('\n', '\r'));
        Require(Resolve(WithPage(workspace.CurrentSolution, "Behind", path, stale))?.Path == path,
            "The current editor may match even when the saved page is behind.");
        foreach (var modified in new[] { row.Replace("\"line\":2", "\"line\":5000"),
            row.Replace("\"column\":14", "\"column\":5000"), row.Replace("\"column\":14", "\"column\":15"),
            row.Replace("419838", "119838"), row.Replace("39ae55", "a9ae55") })
        {
            var changed = XamlProfileNavigation.Read(header + modified + footer, header.Length, token).Entry;
            Require(changed is not null && Resolve(selected, changed) is null,
                "Changed coordinates or either changed source identity must block F12.");
        }

        var binding = row.Substring(0, row.IndexOf("\"notifications\"", StringComparison.Ordinal)) +
            "\"state\":\"success\",\"branch\":\"false\"}";
        const string cause = """{"code":"ancestor-disabled","detail":"A parent element is disabled."}""";
        var explanation = $$"""
            {"schemaVersion":1,"kind":"control","control":"TextBlock","name":"Status","property":"Text",
             "valueSource":"Local","expression":false,"coerced":false,"animated":false,"enabled":false,
             "visible":true,"hasError":false,"causes":[{{cause}}],"bindings":[{{binding}}]}
            """;
        var at = explanation.IndexOf("\"state\"", StringComparison.Ordinal);
        var measuredControl = XamlProfileNavigation.Read(explanation, at, token).Entry;
        Require(XamlProfileNavigation.LooksLikeCapture(explanation) &&
            measuredControl is { Control: true, File: "Views/Lån.xaml", Line: 2, Column: 14 } &&
            XamlControlQuickInfoProvider.Read(explanation, at, token) is { } hover &&
            explanation.Substring(hover.Span.Start, hover.Span.Length) == binding &&
            hover.Detail.Contains("branch false") && hover.Detail.Contains("F12"),
            "Quick Info and F12 must agree about the captured binding at a UTF-16 caret.");
        var reasonAt = explanation.IndexOf("ancestor-disabled", StringComparison.Ordinal);
        Require(XamlControlQuickInfoProvider.Read(explanation, reasonAt, token) is { Site: null } reason &&
            reason.Detail.Contains("parent element is disabled") &&
            XamlProfileNavigation.Read(explanation, reasonAt, token).Entry is null,
            "A control cause has a description, never a source destination.");
        open.Clear();
        var supported = WithPage(workspace.CurrentSolution, "Editor310", path, crlf, control: true);
        Require(Resolve(selected, measuredControl) is null &&
            Resolve(supported, measuredControl) is { } sourceHit && sourceHit.Text.ToString(sourceHit.Span) == "Text" &&
            Resolve(WithPage(supported, "Duplicate310", secondPath, markup, control: true), measuredControl) is null,
            "Control captures require one current source file in a 3.10 project.");
        open[path] = SourceText.From(stale);
        Require(Resolve(supported, measuredControl) is null, "A stale open view blocks control navigation.");
        open.Clear();
        foreach (var modified in new[] { explanation.Replace("419838", "119838"), explanation.Replace("39ae55", "a9ae55") })
        {
            var changed = XamlProfileNavigation.Read(modified, at, token).Entry;
            Require(changed is not null && Resolve(supported, changed) is null, "Verify both control source identities.");
        }
        foreach (var invalid in new[] { explanation.Replace(binding, binding + "," + binding),
            explanation.Replace("Views/Lån.xaml", "../Other.xaml"),
            explanation.Replace("A parent element is disabled.", "PRIVATE"),
            explanation.Replace("\"kind\":\"control\"", "\"kind\":\"control\",\"value\":\"PRIVATE\"") })
        {
            var position = invalid.IndexOf("\"state\"", StringComparison.Ordinal);
            Require(XamlProfileNavigation.Read(invalid, position, token).Entry is null &&
                XamlControlQuickInfoProvider.Read(invalid, position, token) is null,
                "Malformed control JSON must never produce navigation or Quick Info.");
        }
    }
}
