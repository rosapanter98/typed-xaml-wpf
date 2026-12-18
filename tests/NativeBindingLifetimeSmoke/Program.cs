using System.Windows.Threading;

namespace Wxsg.NativeBindingLifetimeSmoke;

internal static class Program
{
    [STAThread]
    private static int Main(string[] args)
    {
        try
        {
            switch (args)
            {
                case ["views"]:
                    ViewLifetimeProbe.Run();
                    TypedCollectionView.Verify();
                    TypedImagePhaseView.Verify();
                    TypedControlFlowView.Verify();
                    Console.WriteLine("WPF view binding lifetime checks passed.");
                    return 0;
                case ["recycling"]:
                    RecycleLifetimeProbe.Run();
                    Console.WriteLine("WPF recycled row binding lifetime checks passed.");
                    return 0;
                case ["async"]:
                    AsyncLifetimeProbe.Run();
                    Console.WriteLine("WPF async binding lifetime checks passed.");
                    return 0;
                case ["validation"]:
                    ValidationLifetimeProbe.Run();
                    Console.WriteLine("WPF validation binding lifetime checks passed.");
                    return 0;
                default:
                    Console.Error.WriteLine("Specify views, recycling, async, or validation.");
                    return 1;
            }
        }
        catch (Exception error)
        {
            Console.Error.WriteLine(error);
            return 1;
        }
        finally
        {
            var dispatcher = Dispatcher.CurrentDispatcher;
            if (!dispatcher.HasShutdownStarted)
                dispatcher.InvokeShutdown();
        }
    }
}
