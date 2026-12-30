using System.Text;
using System.Text.Json;

namespace TypedXaml.Wpf.Tool;

internal static class ExplainReport
{
    internal static int Run(string[] args, CancellationToken cancellationToken)
    {
        if (args is not ([_, _] or [_, _, "--json"]) || string.IsNullOrWhiteSpace(args[1]) || args[1].StartsWith('-'))
        {
            Console.Error.WriteLine("Usage: dotnet typed-xaml explain <capture.json> [--json]");
            return 2;
        }
        cancellationToken.ThrowIfCancellationRequested();
        byte[] bytes;
        using (var file = File.OpenRead(args[1]))
        {
            if (!file.CanSeek)
                throw new InvalidDataException("The control capture must be a regular file.");
            var length = file.Length;
            if (length > ControlExplanationCapture.MaxBytes)
                throw new InvalidDataException("The control capture exceeds the 4 MiB size limit.");
            bytes = new byte[(int)length];
            file.ReadExactly(bytes);
            if (file.ReadByte() != -1) throw new InvalidDataException("The control capture changed while reading.");
        }
        using var document = ControlExplanationCapture.Read(bytes, cancellationToken)
            ?? throw new InvalidDataException("Invalid or unsupported Typed XAML control capture. Save a fresh capture with BindingProfiler.SaveExplanation.");
        var report = args.Length == 3 ? JsonSerializer.Serialize(document.RootElement) : Describe(document.RootElement);
        cancellationToken.ThrowIfCancellationRequested();
        if (Console.IsOutputRedirected)
        {
            using var output = new StreamWriter(Console.OpenStandardOutput(), new UTF8Encoding(false), leaveOpen: true);
            output.WriteLine(report);
        }
        else Console.WriteLine(report);
        return 0;
    }

    private static string Describe(JsonElement root)
    {
        var text = new StringBuilder();
        string Label(string key) => root.GetProperty(key).GetString()!;
        bool Flag(string key) => root.GetProperty(key).GetBoolean();
        var name = Label("name");
        text.Append(Label("control")).Append('.').Append(Label("property"));
        if (name.Length != 0) text.Append(" (").Append(name).Append(')');
        text.Append(Flag("enabled") ? " is on an enabled control" : " is on a disabled control")
            .AppendLine(Flag("visible") ? "." : " that is not visible.");
        text.Append("Value source ").Append(Label("valueSource"));
        if (Flag("expression")) text.Append(", expression");
        if (Flag("animated")) text.Append(", animated");
        if (Flag("coerced")) text.Append(", coerced");
        if (Flag("hasError")) text.Append(", validation error");
        text.AppendLine(".");
        string? action = null;
        string? fallback = null;
        foreach (var cause in root.GetProperty("causes").EnumerateArray())
        {
            text.Append("- ").AppendLine(cause.GetProperty("detail").GetString());
            var next = cause.GetProperty("code").GetString() switch
            {
                "ancestor-disabled" => "Check IsEnabled on the nearest disabled parent.",
                "disabled-value" => "Check the binding, style or local value that sets IsEnabled.",
                "form-no-edit" => "Check the form's Edit binding.",
                "form-no-save" => "Set SaveCommand or SaveHandler on the form.",
                "form-save-command-rejected" => "Inspect SaveCommand.CanExecute(null) and its CanExecuteChanged notifications.",
                "form-saving" or "form-switching" or "form-validating" or "guard-busy" or "guard-pending" =>
                    "Capture the property again when the pending operation finishes.",
                "form-errors" or "validation-error" => "Inspect validation on the affected fields.",
                "guard-no-form" or "guard-unavailable" => "Check the guarded command's Form binding and draft state.",
                "guard-no-command" or "guard-recursive" => "Bind the guarded command to the underlying application command.",
                _ => null
            };
            action ??= next;
            fallback ??= cause.GetProperty("code").GetString() switch
            {
                "command-unknown" => "Inspect CanExecute and CanExecuteChanged on the application command.",
                "animated" => "Check active animations on the property.",
                "coerced" => "Check the property's coercion rules.",
                _ => null
            };
        }
        var bindings = root.GetProperty("bindings");
        if (bindings.GetArrayLength() == 0)
            text.AppendLine("No binding site was recorded for this property.");
        foreach (var entry in bindings.EnumerateArray())
        {
            string Get(string key) => entry.GetProperty(key).GetString()!;
            text.Append(Get("file")).Append('(').Append(entry.GetProperty("line").GetInt32()).Append(',')
                .Append(entry.GetProperty("column").GetInt32()).Append(")  ").Append(Get("member")).Append(" → ")
                .Append(Get("target")).Append(" (").Append(Get("engine")).Append(", ").Append(Get("state"));
            if (entry.GetProperty("branch").GetString() is { } branch) text.Append(", branch ").Append(branch);
            text.AppendLine(")");
            if (Get("state") == "failed") action ??= "Check the failed binding's source path and target type.";
            if (Get("state") == "attached") fallback ??= "Use WPF binding diagnostics to check the attached expression.";
        }
        if ((action ?? fallback) is { } step) text.Append("→ ").AppendLine(step);
        return text.ToString().TrimEnd();
    }
}
