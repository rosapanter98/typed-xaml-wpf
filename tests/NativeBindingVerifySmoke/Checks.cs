#if TYPEDXAML_WPF_VERIFY
using System.IO;
using System.Windows.Controls;
using System.Windows.Data;
using System.Windows.Interop;
using TypedXaml.Wpf.Diagnostics;

namespace VerifyProbe;

internal static class Checks
{
    private static HwndSource Attach(LoanView view) => new(new HwndSourceParameters("Verify bindings")
    {
        WindowStyle = 0, ExtendedWindowStyle = 0x08000000, Width = 320, Height = 200
    }) { RootVisual = view };

    internal static async Task Run(BindingCheck check)
    {
        ClaimProcess();
        var loan = new Loan();
        var view = new LoanView { DataContext = loan };
        using var host = Attach(view);
        check.Drain();
        check.Equal("initial", loan.Equipment, view.Caption.Text);
        check.Equal("initial borrower", loan.Borrower.Name, view.Contact.Text);
        Console.WriteLine("private-progress");
        Console.Error.WriteLine("private-diagnostic");

        await Task.Yield();
        check.True("STA continuation", view.Dispatcher.CheckAccess() &&
            Thread.CurrentThread.GetApartmentState() == ApartmentState.STA);
        var previous = loan.Borrower;
        loan.Transfer("private-next");
        loan.Equipment = "private-tripod";
        check.Drain();
        check.Equal("borrower replaced", "private-next", view.Contact.Text);
        check.Equal("model to editor", "private-tripod", view.Editor.Text);

        loan.Borrower.Rename("private-renamed");
        previous.Rename("private-stale");
        view.Editor.Text = "";
        check.Drain();
        check.Equal("new borrower renamed", "private-renamed", view.Contact.Text);
        check.Equal("editor to model", "", loan.Equipment);
        check.Equal("validation", "private-error", view.Problem.Text);
        check.True("invalid save", !view.Save.IsEnabled);
        if (Environment.GetEnvironmentVariable("VERIFY_PROBE_CAPTURE") is { Length: > 0 } capture)
            BindingProfiler.SaveExplanation(view.Save, System.Windows.UIElement.IsEnabledProperty, capture);

        view.Editor.Text = "private-light";
        check.Drain();
        check.Equal("validation cleared", "", view.Problem.Text);
        check.Equal("editor to caption", "private-light", view.Caption.Text);
        check.True("valid save", view.Save.IsEnabled);
        view.Save.Command.Execute(null);
        check.Equal("saved", "private-light", loan.Saved);
        check.Observe("final contact", view.Contact.Text);
    }

    private static bool used;
    private static void ClaimProcess()
    {
        if (Environment.GetEnvironmentVariable("VERIFY_PROBE_ISOLATION") != "1") return;
        if (used) throw new InvalidOperationException("private-process");
        used = true;
        using var work = new FileStream("probe.started", FileMode.CreateNew, FileAccess.Write);
        using var temp = new FileStream(Path.Combine(Path.GetTempPath(), "probe.tmp"), FileMode.CreateNew, FileAccess.Write);
    }

    private static void Recover(BindingCheck check)
    {
        ClaimProcess();
        var loan = new Loan();
        var view = new LoanView { DataContext = loan };
        using var host = Attach(view);
        check.Drain();
        loan.Borrower.FailRead(true);
        check.Drain();
        loan.Borrower.FailRead(false);
        loan.SetLiveLabel("private-changed");
        check.Drain();
        check.Equal("recovered", "private-ok", view.Optional.Text);
        check.Equal("saved label", "private-saved", view.Mode.Text);
        check.Equal("opted-in saved label", "private-saved", view.Status.Mode.Text);
        var badge = (TextBlock)System.Windows.Media.VisualTreeHelper.GetChild(view.Badge, 0);
        check.True("saved badge", badge.FontWeight != System.Windows.FontWeights.Bold);
        loan.ShowLive();
        check.Drain();
        check.Equal("live label", "private-changed", view.Mode.Text);
        check.Equal("opted-in live label", "private-changed", view.Status.Mode.Text);
        check.True("live badge", badge.FontWeight == System.Windows.FontWeights.Bold);
#if VERIFY_PROBE_CAUSE
        view.Editor.Text = "";
        check.Drain();
        check.Cause("rejected guard", view.Save, System.Windows.UIElement.IsEnabledProperty, "method-rejected");
#endif
    }

    private static void Mismatch(BindingCheck check)
    {
        var view = new LoanView { DataContext = new Loan() };
        using var host = Attach(view);
        check.Drain();
        check.Equal("loaded", "private-name", view.Contact.Text);
        // The borrower display is direct-eligible. Equipment also has validation.
        var bound = BindingOperations.IsDataBound(view.Contact, TextBlock.TextProperty);
        check.Observe("route", bound ? "private-wpf" : "private-direct");
    }

    private static void Wrong(BindingCheck check)
    {
        var view = new LoanView { DataContext = new Loan() };
        using var host = Attach(view);
        check.Drain();
        check.Equal("wrong caption", "private-expected", view.Caption.Text);
    }

    private static void Skipped(BindingCheck check) => check.True("unrelated assertion", true);
}
#endif
