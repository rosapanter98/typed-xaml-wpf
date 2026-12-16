# Loading and error states on a Grid

Install the optional `TypedXaml.Wpf.Controls` package. On the view, declare
`xmlns:ui="clr-namespace:TypedXaml.Wpf.Controls;assembly=TypedXaml.Wpf.Controls"`.

In compact views that import this namespace, a stock Grid accepts `Loading`, `LoadingText`, `Error` and `RetryCommand` directly. Below are the explicit attached property names.

```xml
<Grid ui:State.Loading="{Bind IsLoading}"
      ui:State.LoadingText="Reading loans…"
      ui:State.Error="{Bind ErrorMessage}"
      ui:State.RetryCommand="{Bind Reload}">
    <ListBox ItemsSource="{Bind Loans}" />
</Grid>
```

The view model owns the asynchronous operation. Set `IsLoading` while the
request is pending. On failure, supply a message in `ErrorMessage` and
clear `IsLoading`. Clear the message on success.

| Current state | What the user sees |
| --- | --- |
| Loading is true | An indeterminate progress bar and the loading message, even if an old error remains during retry. |
| Loading is false and Error has text | The error message and a Retry button if a command was provided. WPF uses the command's CanExecute result. |
| Loading is false and Error is blank | The original content. |

The overlay spans all rows and columns. It keeps the original controls
in the grid and temporarily disables them. Values set by bindings while
the content is covered take effect when the overlay closes. Use a
dedicated grid for the part of the page that should be unavailable.
Keep cancel or navigation controls outside it.

If keyboard focus was inside the grid, it moves to Retry when available,
or to the message surface. On dismissal it returns to the original
editor if it is still eligible and focus has remained on the overlay.
An update leaves focus elsewhere on the page alone.
