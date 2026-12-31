using System.Windows;
using System.Windows.Controls;
using System.Windows.Data;
using System.Windows.Input;

namespace EquipmentCheckout.Views;

public partial class LoanWorkspace : UserControl
{
#if CHECKOUT_CONTROLS_27
    internal static async Task<LoanWorkspace> OpenAsync(Data.CheckoutRepository repository)
    {
        // SQLite performs synchronous work even through its async API. Build the
        // visual tree on the dispatcher while the worker returns plain rows.
        var loading = Task.Run(async () =>
        {
            await repository.InitializeAsync();
            return await repository.ListAsync();
        });
        LoanWorkspace view;
        List<Data.Checkout> rows;
        try { view = new LoanWorkspace(); }
        finally { rows = await loading; }

        var model = new CheckoutViewModel(repository);
        model.ApplyRows(rows);
        view.Attach(model);
        return view;
    }
#endif

    private LoanWorkspace() => InitializeComponent();

    public LoanWorkspace(CheckoutViewModel model) : this() => Attach(model);

    private void Attach(CheckoutViewModel model)
    {
        DataContext = model;
#if CHECKOUT_CONTROLS_311
        // The same workspace also builds against 3.9 and 3.10, which lack the retry API.
        RetryRefresh.Command = LoanForm.RetryRefreshCommand;
        RefreshMessage.SetBinding(TextBlock.TextProperty, new Binding(nameof(LoanForm.RefreshMessage)) { Source = LoanForm });
        RefreshNotice.SetBinding(VisibilityProperty, new Binding(nameof(LoanForm.IsRefreshPending))
        {
            Source = LoanForm, Converter = new BooleanToVisibilityConverter()
        });
#endif
#if CHECKOUT_CONTROLS_27 && !CHECKOUT_CONTROLS_37
        InputBindings.Add(new KeyBinding(model.CopyLoanIdCommand, Key.C, ModifierKeys.Control | ModifierKeys.Shift));
#endif
#if CHECKOUT_FORMS_26 && !CHECKOUT_CONTROLS_39
        // Older packages accept only untyped delegates assigned in code.
        LoanForm.Validator = (value, token) => model.ValidateLoanAsync((CheckoutDraft)value, token);
#if CHECKOUT_CONTROLS_38
        LoanForm.SaveHandler = (value, token) => model.SaveLoanAsync((CheckoutDraft)value, token);
        TypedXaml.Wpf.Controls.Form.SetSelectionKeyPath(Loans, nameof(Data.Checkout.Id));
        Unsaved.AllowRevert = true;
#endif
#if !CHECKOUT_CONTROLS_37
        Loans.SelectionChanged += (_, e) =>
        {
            if (e.OriginalSource != Loans || model.IsBusy || ReferenceEquals(Loans.SelectedItem, model.Selection))
                return;

            // Keep Selection one-way until the user has agreed to leave this draft.
            if (LoanForm.TryDiscard())
                model.Selection = Loans.SelectedItem as Data.Checkout;
            else
                Loans.GetBindingExpression(DataGrid.SelectedItemProperty)?.UpdateTarget();
        };
#endif
#endif
    }

#if CHECKOUT_CONTROLS_27
    private void OpenCommands(object sender, RoutedEventArgs e) => Palette.Open();

    protected override void OnPreviewKeyDown(KeyEventArgs e)
    {
        base.OnPreviewKeyDown(e);
        if (e.Handled || Palette.IsOpen || Keyboard.Modifiers != ModifierKeys.Control) return;
#if !CHECKOUT_CONTROLS_37
        if (e.Key == Key.K) { Palette.Open(); e.Handled = true; }
#endif
        if (e.Key == Key.F && Query.IsEnabled)
        {
            Query.Focus();
            Query.SelectAll();
            e.Handled = true;
        }
    }
#endif
}
