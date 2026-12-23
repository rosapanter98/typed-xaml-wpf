using System.IO;
using System.Windows;
using System.Windows.Threading;
using EquipmentCheckout.Data;
#if CHECKOUT_INCLUDE_VERIFICATION
using EquipmentCheckout.Verification;
#endif
using EquipmentCheckout.Views;

namespace EquipmentCheckout;

internal static class Program
{
    private const string VerificationCommand =
        "dotnet run -p:CheckoutIncludeVerification=true -- --verify artifacts/checkout-check";

    [STAThread]
    private static int Main(string[] args)
    {
#if CHECKOUT_INCLUDE_CALL
        if (args is ["--call-demo"])
            return CheckoutLookup.Run(null);
        if (args is ["--verify-call", var callOutput] && !string.IsNullOrWhiteSpace(callOutput) && !callOutput.StartsWith("--", StringComparison.Ordinal))
            return CheckoutLookup.Run(Path.GetFullPath(callOutput));
#endif
#if !CHECKOUT_INCLUDE_VERIFICATION
        if (args is [var probe, ..] && probe.StartsWith("--verify", StringComparison.Ordinal))
        {
            Console.Error.WriteLine("Verification probes require an opt-in build. From the sample directory, run");
            Console.Error.WriteLine(VerificationCommand);
            return 2;
        }
#elif CHECKOUT_TYPED_XAML_0_1
        if (args is [var probe, ..] && probe.StartsWith("--verify-", StringComparison.Ordinal) && probe != "--verify-workflow")
        {
            Console.Error.WriteLine("This probe requires a local TypedXaml.Wpf 0.2 build. See the sample README.");
            return 2;
        }
#else
        if (args is ["--verify-popups" or "--verify-keyboard-focus" or "--verify-window-lifetime"]
            or ["--verify-composition", "stock" or "compiled" or "stock-delayed" or "compiled-delayed"])
        {
            if (!CheckoutProbeDesktop.IsPrivate())
            {
                Console.Error.WriteLine("Use Test-CheckoutPopups.ps1 to run this probe on a private desktop.");
                return 2;
            }

            return args[0] switch
            {
                "--verify-popups" => PopupLifecycleSmoke.Run(),
                "--verify-keyboard-focus" => KeyboardFocusSmoke.Run(),
                "--verify-window-lifetime" => BindingLifetimeSmoke.RunWindowProbe(),
                _ => TsfCheckoutSmoke.Run(args[1].StartsWith("stock", StringComparison.Ordinal), args[1].EndsWith("-delayed", StringComparison.Ordinal))
            };
        }

#if CHECKOUT_VERIFY_COMPONENTS
#if CHECKOUT_VERIFY_REACTIVE
        if (args is ["--benchmark-reactive-progress"])
        {
            ReactiveProgressBenchmark.Run();
            return 0;
        }
        if (args is ["--benchmark-reactive-items"])
        {
            ReactiveItemsBenchmark.Run();
            return 0;
        }
        if (args is ["--benchmark-reactive-work"])
        {
            ReactiveWorkBenchmark.Run();
            return 0;
        }
#endif
#if CHECKOUT_CONTROLS_25
        if (args is ["--benchmark-controls"])
        {
            CreateApplication();
            ControlWorkProbe.Run();
            ControlWorkProbe.MeasureFiltering();
            return 0;
        }
#endif
#if CHECKOUT_COLLECTIONS_24
        if (args is ["--benchmark-browser"] or ["--benchmark-browser", "scroll"])
        {
            CreateApplication();
            if (args.Length == 2) LoanBrowserSmoke.MeasureScrolling();
            else LoanBrowserSmoke.Measure();
            return 0;
        }
#endif
        if (args is ["--benchmark-virtualization"] or ["--benchmark-virtualization", "scroll"])
        {
            VirtualizationProbe.Run(scrollOnly: args.Length == 2);
            return 0;
        }
        if (args is ["--benchmark-selection"])
        {
            Selection32Probe.Measure();
            return 0;
        }
        if (args is ["--benchmark-validation"])
        {
            Validation32Probe.Measure();
            return 0;
        }
        if (args is ["--benchmark-layout"])
        {
            LayoutProbe.Run();
            return 0;
        }
        if (args is ["--benchmark-worker-paths"])
        {
            SharedPathProbe.MeasureWorker();
            return 0;
        }
        if (args is ["--benchmark-template-paths"])
        {
            TemplatePathProbe.Run();
            return 0;
        }
        if (args is ["--benchmark-shared-paths"])
        {
            SharedPathProbe.Measure();
            return 0;
        }
        if (args is ["--benchmark-reactive"])
        {
            ReactiveBenchmark.Run();
            return 0;
        }
#endif
#if CHECKOUT_VERIFY_SYNTAX_210
        if (args is ["--verify-stress", var stressCase])
        {
            if (!CheckoutProbeDesktop.IsPrivate())
            {
                Console.Error.WriteLine("Run Test-CheckoutPopups.ps1 -Probe Stress on a private desktop.");
                return 2;
            }

            var stressApp = CreateApplication();
            stressApp.Dispatcher.InvokeAsync(async () =>
            {
                try
                {
                    await (stressCase switch
                    {
                        "grid" => GridStress.RunAsync(),
                        "grid-live" => GridStress.RunLiveAsync(),
#if CHECKOUT_VERIFY_COMPONENTS
                        "swap" => SwapStress.RunAsync(),
                        "memory" => MemoryStress.RunAsync(),
                        "mixed" => MixedStress.RunAsync(),
#endif
                        _ => throw new ArgumentException($"Unsupported stress case for this build: {stressCase}")
                    });
                    stressApp.Shutdown(0);
                }
                catch (Exception error)
                {
                    Console.Error.WriteLine(error);
                    stressApp.Shutdown(1);
                }
            });
            return stressApp.Run();
        }
#endif

        if (args is ["--verify-supplier-columns"] or ["--verify-supplier-columns", "stock"])
        {
            _ = new Application { ShutdownMode = ShutdownMode.OnExplicitShutdown };
            SupplierColumnSmoke.Run(stockOnly: args.Length == 2);
            return 0;
        }

        if (args is ["--verify-default-binding"] or ["--verify-default-binding", "stock"])
        {
            _ = new Application { ShutdownMode = ShutdownMode.OnExplicitShutdown };
            CheckoutDefaultSmoke.Run(stockOnly: args.Length == 2);
            return 0;
        }

        if (args is ["--verify-capture"] or ["--verify-capture", "stock"])
        {
            _ = new Application { ShutdownMode = ShutdownMode.OnExplicitShutdown };
            CheckoutCaptureSmoke.Run(stockOnly: args.Length == 2);
            return 0;
        }

        if (args is ["--verify-allocation"])
        {
            _ = new Application { ShutdownMode = ShutdownMode.OnExplicitShutdown };
            CheckoutAllocationSmoke.Run();
            return 0;
        }

        if (args is ["--verify-grid" or "--verify-async-supplier" or "--verify-templates"]
            or ["--verify-grid" or "--verify-async-supplier" or "--verify-templates", "stock"])
        {
            var verificationApp = new Application { ShutdownMode = ShutdownMode.OnExplicitShutdown };
            verificationApp.Dispatcher.InvokeAsync(async () =>
            {
                try
                {
                    if (args[0] == "--verify-grid")
                        await GridEditSmoke.RunAsync(stockOnly: args.Length == 2);
                    else if (args[0] == "--verify-templates")
                        await TemplateLifecycleSmoke.RunAsync(stockOnly: args.Length == 2);
                    else
                        await CheckoutAsyncSupplierSmoke.RunAsync(stockOnly: args.Length == 2);
                    verificationApp.Shutdown(0);
                }
                catch (Exception error)
                {
                    Console.Error.WriteLine(error);
                    verificationApp.Shutdown(1);
                }
            });
            return verificationApp.Run();
        }

#endif

        const string usage = "EquipmentCheckout [--stock] | --verify <output-folder> | --verify-workflow <output-folder> | --help. See the sample README for individual verification probes.";
        string? verificationOutput = null;
        switch (args)
        {
            case []:
#if CHECKOUT_CONTROLS_25
            case ["--controls"]:
#endif
#if CHECKOUT_COLLECTIONS_24
            case ["--collections"]:
#endif
            case ["--stock"]:
                break;
#if CHECKOUT_INCLUDE_VERIFICATION
            case ["--verify" or "--verify-workflow", var output] when !string.IsNullOrWhiteSpace(output) && !output.StartsWith("--", StringComparison.Ordinal):
                verificationOutput = Path.GetFullPath(output);
                break;
#endif
            case ["--help"]:
                Console.WriteLine(usage);
#if CHECKOUT_CONTROLS_25
                Console.WriteLine("EquipmentCheckout --controls");
#endif
#if CHECKOUT_COLLECTIONS_24
                Console.WriteLine("EquipmentCheckout --collections");
#endif
                Console.WriteLine(VerificationCommand);
#if CHECKOUT_INCLUDE_CALL
                Console.WriteLine("EquipmentCheckout --call-demo | --verify-call <output-folder>");
#endif
                return 0;
            default:
                Console.Error.WriteLine(usage);
                return 2;
        }

        string? mySql = Environment.GetEnvironmentVariable("CHECKOUT_MYSQL");
        var app = CreateApplication();
        app.Dispatcher.InvokeAsync(async () =>
        {
            try
            {
                var repository = string.IsNullOrWhiteSpace(mySql)
                    ? CheckoutRepository.ForSqlite(Path.Combine(verificationOutput ?? LocalDataDirectory(), "checkout.sqlite"))
                    : CheckoutRepository.ForMySql(mySql);
#if CHECKOUT_CONTROLS_27
                if (args is ["--controls"])
                {
                    ShowWindow(await LoanWorkspace.OpenAsync(repository));
                    return;
                }
#endif
                await repository.InitializeAsync();
#if CHECKOUT_INCLUDE_VERIFICATION
                if (verificationOutput is not null)
                {
                    await AppSmoke.RunAsync(repository, verificationOutput);
                    if (!string.IsNullOrWhiteSpace(mySql))
                        await BusyWriteSmoke.RunAsync(repository, mySql, verificationOutput);
                    if (args[0] == "--verify-workflow")
                    {
                        app.Shutdown(0);
                        return;
                    }
#if !CHECKOUT_TYPED_XAML_0_1
                    await BindingSmoke.RunAsync();
                    CheckoutCaptureSmoke.Run();
                    CheckoutDefaultSmoke.Run();
                    await BindingLifetimeSmoke.RunAsync();
                    await GridEditSmoke.RunAsync();
                    RowDetailsSmoke.Run();
                    CheckoutGridViewSmoke.Run();
                    SupplierColumnSmoke.Run();
                    await TemplateLifecycleSmoke.RunAsync();
                    TriggerLifecycleSmoke.Run();
                    StyleBindingCollectionSmoke.Run();
                    DataTemplateTriggerSmoke.Run();
                    ControlTemplateTriggerSmoke.Run();
                    QuantityRangeSmoke.Run();
                    await NavigationJournalSmoke.RunAsync();
                    await DraftTabsSmoke.RunAsync();
                    CheckoutTreeSmoke.Run();
#if CHECKOUT_VERIFY_TREE_NAVIGATION
                    await CheckoutTreeNavigationSmoke.RunAsync();
#endif
#if CHECKOUT_VERIFY_CONTROLS_14
                    await CheckoutSearchSmoke.RunAsync();
                    CheckoutReceiptSmoke.Run(verificationOutput);
#endif
#if CHECKOUT_VERIFY_SHARED_ROW
                    await CheckoutRowSmoke.RunAsync(repository, verificationOutput);
#endif
                    CheckoutDesignerProbe.VerifyRuntime();
                    CheckoutCommandSmoke.Run();
#if CHECKOUT_VERIFY_BUTTON_CALL
                    CheckoutButtonCallSmoke.Run();
#endif
#if CHECKOUT_VERIFY_LOAN_SEARCH
                    CheckoutLoanSearchSmoke.Run();
                    await CheckoutLoanActionsSmoke.RunAsync(verificationOutput);
#endif
                    CheckoutCollectionViewSmoke.Run();
                    CheckoutAllocationSmoke.Run();
                    CheckoutDistanceSmoke.Run();
                    CheckoutMultiSmoke.Run();
                    await CheckoutAsyncSupplierSmoke.RunAsync();
                    Console.WriteLine("Checkout extended binding probes passed.");
#endif
                    app.Shutdown(0);
                    return;
                }
#endif

                var model = new CheckoutViewModel(repository);
                await model.LoadAsync();
                ShowWindow(
#if CHECKOUT_CONTROLS_25 && !CHECKOUT_CONTROLS_27
                    args is ["--controls"] ? new LoanWorkspace(model) :
#endif
#if CHECKOUT_COLLECTIONS_24
                    args is ["--collections"] ? new LoanBrowser(model.Checkouts) :
#endif
                    new Dashboard(args is ["--stock"]) { DataContext = model });
            }
            catch (Exception error)
            {
                Console.Error.WriteLine(error);
                app.Shutdown(1);
            }
        });
        return app.Run();

        void ShowWindow(FrameworkElement content)
        {
            var window = new Window
            {
                Title = "Equipment checkout",
                Width = 1180,
                Height = 750,
                MinWidth = 900,
                MinHeight = 610,
                WindowStartupLocation = WindowStartupLocation.CenterScreen,
                Content = content
            };
            app.MainWindow = window;
            app.ShutdownMode = ShutdownMode.OnMainWindowClose;
            window.Show();
        }
    }

    internal static Application CreateApplication()
    {
        var app = new Application { ShutdownMode = ShutdownMode.OnExplicitShutdown };
        app.Resources.MergedDictionaries.Add(new ResourceDictionary
        {
            Source = new Uri("/EquipmentCheckout;component/Views/Theme.xaml", UriKind.Relative)
        });
        return app;
    }

    internal static string LocalDataDirectory() =>
        Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "TypedXaml", "EquipmentCheckout");
}
