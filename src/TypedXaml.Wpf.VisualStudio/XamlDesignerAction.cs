using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Security.Cryptography;
using System.Text;
using System.Threading;
using System.Threading.Tasks;
using System.Xml;
using System.Xml.Linq;
using Microsoft.CodeAnalysis;
using Microsoft.VisualStudio;
using Microsoft.VisualStudio.Imaging.Interop;
using Microsoft.VisualStudio.Language.Intellisense;
using Microsoft.VisualStudio.LanguageServices;
using Microsoft.VisualStudio.Shell;
using Microsoft.VisualStudio.Shell.Interop;
using Microsoft.VisualStudio.Text;
using XamlToCSharpGenerator.Generator.WPF;
using XamlToCSharpGenerator.WPF.Native;

namespace TypedXaml.Wpf.VisualStudio;

internal sealed class XamlDesignerAction(VisualStudioWorkspace workspace, Solution solution, IServiceProvider services,
    ITextSnapshot snapshot, string path, string markup) : ISuggestedAction
{
    private bool IsCurrent => snapshot.TextBuffer.CurrentSnapshot == snapshot && workspace.CurrentSolution == solution;

    internal static bool IsCandidate(SnapshotSpan selection)
    {
        var line = selection.Start.GetContainingLine().GetText();
        return line.IndexOf('<') >= 0 &&
            (line.Contains("Style") || line.Contains("Template") || line.Contains("When") || line.Contains("Set"));
    }

    internal static async Task<XamlDesignerAction?> CreateAsync(VisualStudioWorkspace workspace,
        IServiceProvider services, string path, IReadOnlyCollection<string> owners, SnapshotSpan selection, CancellationToken token)
    {
        // A generated view belongs to exactly one WPF project. Never guess between linked owners.
        if (owners.Count != 1) return null;
        var solution = workspace.CurrentSolution;
        var line = selection.Start.GetContainingLine().LineNumber + 1;
        return await Task.Run(async () =>
        {
            var projects = XamlProjectOwnership.Contexts(solution, owners, token);
            if (!XamlBindingQuickFixProvider.HasCompleteFrameworkCoverage(projects, owners)) return null;

            var text = selection.Snapshot.GetText();
            string? markup = null;
            string? outputPath = null;
            foreach (var project in projects)
            {
                var global = project.AnalyzerOptions.AnalyzerConfigOptionsProvider.GlobalOptions;
                if (!global.TryGetValue("build_property.BaseIntermediateOutputPath", out var output) ||
                    string.IsNullOrWhiteSpace(output)) return null;
                var owner = owners.Single();
                var target = Path.GetFullPath(Path.Combine(Path.GetDirectoryName(owner)!, output!, "wxsg", "designer",
                    Path.GetFileNameWithoutExtension(owner) + ".preview.xaml"));
                var preview = await PrepareAsync(project, path, text, line, token).ConfigureAwait(false);
                if (preview is null || XamlEditorDiagnostics.PathsEqual(target, path) ||
                    markup is not null && (markup != preview || !XamlEditorDiagnostics.PathsEqual(outputPath, target)))
                    return null;
                markup = preview;
                outputPath = target;
            }
            if (markup is null || outputPath is null) return null;
            var action = new XamlDesignerAction(workspace, solution, services, selection.Snapshot, outputPath, markup);
            return action.IsCurrent ? action : null;
        }, token).ConfigureAwait(false);
    }

    internal static async Task<string?> PrepareAsync(Project project, string source, string text, int line, CancellationToken token)
    {
        var selected = await XamlBindingQuickFixProvider.GetEditorInputAsync(project, source, text, token).ConfigureAwait(false);
        if (selected is not { } scope || scope.Input.SourceItemGroup != "Page") return null;
        var global = project.AnalyzerOptions.AnalyzerConfigOptionsProvider.GlobalOptions;
        var compiler = new WpfNativeBindingCompiler(useBatchedValidation: false,
            implicitProperties: WpfNativeDesignTimeOptions.IsTrue(global, "TypedXamlImplicitProperties"),
            implicitExtensions: XamlBindingQuickFixProvider.UsesImplicitExtensions(project)) { CompactPreviewLine = line };
        var result = compiler.PrepareForEditor(scope.Input, scope.Compilation, scope.Options, scope.Dictionary, token);
        if (!result.Success || result.GeneratedSource.Length != 0) return null;

        using var reader = XmlReader.Create(new StringReader(result.PreparedXaml),
            new XmlReaderSettings { DtdProcessing = DtdProcessing.Prohibit, XmlResolver = null });
        var root = XElement.Load(reader, LoadOptions.PreserveWhitespace);
        if (scope.Dictionary) return PreviewDictionary(root)?.ToString(SaveOptions.DisableFormatting);
        root.Attribute(XName.Get("Class", "http://schemas.microsoft.com/winfx/2006/xaml"))?.Remove();
        return root.ToString(SaveOptions.DisableFormatting);
    }

    // A ResourceDictionary has no visual tree. Put stock samples in its scope so implicit styles,
    // BasedOn, dynamic resources and named trigger targets are resolved by WPF in the Designer.
    internal static XElement? PreviewDictionary(XElement dictionary)
    {
        XNamespace wpf = "http://schemas.microsoft.com/winfx/2006/xaml/presentation";
        XNamespace xaml = "http://schemas.microsoft.com/winfx/2006/xaml";
        var samples = new XElement(wpf + "StackPanel", new XAttribute("Margin", 16));
        foreach (var item in dictionary.Elements().Where(e => e.Name == wpf + "Style" || e.Name == wpf + "ControlTemplate"))
        {
            var target = (string?)item.Attribute("TargetType");
            if (target is null || item.GetDefaultNamespace() != wpf) continue;
            if (target.StartsWith("{x:Type ", StringComparison.Ordinal) && target.EndsWith("}", StringComparison.Ordinal) &&
                item.GetNamespaceOfPrefix("x") == xaml)
                target = target.Substring(8, target.Length - 9).Trim();
            var key = (string?)item.Attribute(xaml + "Key");
            var template = item.Name == wpf + "ControlTemplate";
            if (key is null && template || key is not null && (key.Length == 0 ||
                !key.All(c => char.IsLetterOrDigit(c) || c is '.' or '_' or '-'))) continue;

            var label = key ?? target;
            var content = target switch
            {
                "Button" or "ToggleButton" or "RadioButton" or "CheckBox" or "ListBoxItem" or "Label" or
                    "ContentControl" or "GroupBox" or "ComboBoxItem" or "ListViewItem" => "Content",
                "TextBlock" or "TextBox" => "Text",
                "Border" or "ComboBox" or "ListBox" or "ProgressBar" or "Slider" => null,
                _ => ""
            };
            if (content == "") continue;
            var sample = new XElement(wpf + target);
            if (content is not null && !item.Elements(wpf + "Setter").Any(s => (string?)s.Attribute("Property") == content))
                sample.SetAttributeValue(content, label);
            if (key is not null) sample.SetAttributeValue(template ? "Template" : "Style", "{StaticResource " + key + "}");
            var states = new XElement(wpf + "StackPanel", new XAttribute("Margin", "0,0,0,12"));
            void AddState(string name, XAttribute? state = null)
            {
                states.Add(new XElement(wpf + "DockPanel", new XAttribute("Margin", "0,2"),
                    new XElement(wpf + "TextBlock", new XAttribute("Style", "{x:Null}"),
                        new XAttribute("VerticalAlignment", "Center"), new XAttribute("Width", 72),
                        new XAttribute("Opacity", 0.7), new XAttribute("Text", name)),
                    new XElement(sample.Name, sample.Attributes(), state)));
            }
            AddState("Default");
            if (target is "ListBoxItem" or "ListViewItem" or "ComboBoxItem")
                AddState("Selected", new XAttribute("IsSelected", true));
            if (target is "ToggleButton" or "CheckBox" or "RadioButton")
                AddState("Checked", new XAttribute("IsChecked", true));
            if (target == "TextBox") AddState("Read only", new XAttribute("IsReadOnly", true));
            if (target is "Button" or "ListBoxItem" or "ToggleButton" or "CheckBox" or "RadioButton" or
                "ComboBoxItem" or "ListViewItem" or "TextBox")
                AddState("Disabled", new XAttribute("IsEnabled", false));
            samples.Add(states);
        }
        return samples.HasElements ? new XElement(wpf + "UserControl", new XAttribute("Width", 360),
            new XAttribute(XNamespace.Xmlns + "x", xaml.NamespaceName),
            new XAttribute("Background", "{DynamicResource {x:Static SystemColors.WindowBrushKey}}"),
            new XElement(wpf + "UserControl.Resources", dictionary), samples) : null;
    }

    public void Invoke(CancellationToken cancellationToken) =>
        ThreadHelper.JoinableTaskFactory.Run(async () =>
        {
            await ThreadHelper.JoinableTaskFactory.SwitchToMainThreadAsync(cancellationToken);
            if (!IsCurrent) return;
            try
            {
                var document = new RunningDocumentTable(services).FindDocument(path);
                if (!RefreshSnapshot(path, markup, document))
                {
                    Notify("The Typed XAML preview is edited or cannot be refreshed safely. Close it before retrying.");
                    return;
                }
                VsShellUtilities.OpenDocument(services, path, VSConstants.LOGVIEWID_Designer,
                    out _, out _, out var frame);
                if (frame is null) Notify("Open the generated preview in the XAML Designer at " + path);
                else ErrorHandler.ThrowOnFailure(frame.Show());
            }
            catch (Exception error) when (XamlEditorDiagnostics.IsRecoverable(error))
            {
                Notify("Could not open the Typed XAML preview. " + error.Message);
            }
        });

    private void Notify(string message)
    {
        ThreadHelper.ThrowIfNotOnUIThread();
        if (services.GetService(typeof(SVsStatusbar)) is IVsStatusbar bar) bar.SetText(message);
    }

    // A clean editor can still point to an externally modified file. Verify both the
    // in-memory dirty state and the existing generated signature before replacing it.
    private static bool RefreshSnapshot(string target, string content, object? document)
    {
        ThreadHelper.ThrowIfNotOnUIThread();
        if (document is null)
        {
            WriteSnapshot(target, content);
            return true;
        }
        if (document is not IVsPersistDocData data || data.IsDocDataReloadable(out var reloadable) != VSConstants.S_OK ||
            reloadable == 0 || data.IsDocDataDirty(out var dirty) != VSConstants.S_OK || dirty != 0) return false;
        if (!WriteSnapshot(target, content)) return true;
        // Let the Designer consume the replacement now and suppress the duplicate file change prompt.
        return data.ReloadDocData((uint)(_VSRELOADDOCDATA.RDD_IgnoreNextFileChange |
            _VSRELOADDOCDATA.RDD_RemoveUndoStack)) == VSConstants.S_OK;
    }

    internal static bool WriteSnapshot(string target, string content)
    {
        static string Sign(string body)
        {
            using var hash = SHA256.Create();
            var checksum = Convert.ToBase64String(hash.ComputeHash(Encoding.UTF8.GetBytes(body)));
            return "<!-- Generated by Typed XAML. Edit the original view. " + checksum + " -->\n" + body;
        }

        Directory.CreateDirectory(Path.GetDirectoryName(target)!);
        var exists = File.Exists(target);
        using var file = new FileStream(target, exists ? FileMode.Open : FileMode.CreateNew, FileAccess.ReadWrite, FileShare.None);
        using var reader = new StreamReader(file, Encoding.UTF8, true, 1024, leaveOpen: true);
        var previous = reader.ReadToEnd();
        if (exists && previous != Sign(previous.Substring(previous.IndexOf('\n') + 1)))
            throw new IOException("The preview file has been edited. Move it before retrying. " + target);
        var signed = Sign(content);
        if (previous == signed) return false;
        file.Position = 0;
        file.SetLength(0);
        using var writer = new StreamWriter(file, new UTF8Encoding(false));
        writer.Write(signed);
        return true;
    }

    public string DisplayText => "Preview compact styles and templates in Designer";
    public string? InputGestureText => null;
    public string? IconAutomationText => null;
    public ImageMoniker IconMoniker => default;
    public bool HasActionSets => false;
    public bool HasPreview => false;
    public Task<object?> GetPreviewAsync(CancellationToken token) => Task.FromResult<object?>(null);
    public Task<IEnumerable<SuggestedActionSet>?> GetActionSetsAsync(CancellationToken token) =>
        Task.FromResult<IEnumerable<SuggestedActionSet>?>(null);
    public bool TryGetTelemetryId(out Guid telemetryId) { telemetryId = Guid.Empty; return false; }
    public void Dispose() { }
}
