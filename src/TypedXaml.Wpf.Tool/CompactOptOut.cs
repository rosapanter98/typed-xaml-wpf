using TypedXaml.Wpf.Shared;

namespace TypedXaml.Wpf.Tool;

internal static partial class Program
{
    private static async Task OptOutAsync(string project, string scratch, ScanMode mode, bool apply, CancellationToken token)
    {
        var option = mode switch
        {
            ScanMode.DisableProperties => CompactOptOut.Properties,
            ScanMode.DisableExtensions => CompactOptOut.Extensions,
            _ => CompactOptOut.Compact
        };
        var setting = CompactProjectEdit.PropertyName(option);
        var original = ReadSourceDocument(project);
        if (!CompactProjectEdit.TryPlan(original.Text, option, out var updated, out var reason))
            throw new InvalidDataException(reason);

        Console.WriteLine(project);
        Console.WriteLine($"  <{setting}>false</{setting}>");
        if (!apply)
        {
            Console.WriteLine("Use opt-out with --apply to write the setting and verify the build.");
            return;
        }

        var hooks = new ProjectHookChecks(project);
        await hooks.CheckGraphAsync(token);
        await ApplyMigrationsAsync([new PreparedMigration(project, original.Bytes, original.Encode(updated))],
            token, async (_, verificationToken) =>
            {
                using var run = new ToolRun(scratch);
                var verified = await run.BuildAndReadAsync(project, verificationToken, verifyOptOut: setting);
                if (!verified.Reports.Any(scan => string.Equals(scan.Project, project, StringComparison.OrdinalIgnoreCase) &&
                    scan.NativePages is not null))
                    throw new InvalidDataException("The project did not report an active Typed XAML package. Reverting the edit.");
            });
        Console.WriteLine($"Verified {setting}=false.");
    }
}
