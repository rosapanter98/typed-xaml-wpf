# Equipment Checkout

A .NET 11 WPF app that tracks equipment loans with EF Core and MySQL. Both editors share the same ViewModel, database, and theme.

| Stock WPF | Typed XAML |
| --- | --- |
| [Stock editor](Views/StockEditor.xaml) | [Compiled editor](Views/CompiledEditor.xaml) |
| `Text="{Binding EditorTitle}"` | `Text="{tx:Bind EditorTitle}"` |

The app opens the Typed XAML editor by default. Use `--stock` to open the stock editor. Both use the same commands and checkout records.

![Equipment Checkout showing the loan list and the selected checkout editor](checkout.png)

The demo uses the same `tx` prefix as the library README. It maps to
`urn:wxsg` in [XamlNamespaces.cs](XamlNamespaces.cs), so selected views can omit
the repeated declaration.

## Build with the NuGet preview

Install the .NET 11 SDK on Windows. From this sample directory:

~~~powershell
dotnet build
dotnet run --no-build -- --verify-grid
~~~

The grid check runs without MySQL.

## Build the package from a clone

Install the .NET 10 and .NET 11 SDKs on Windows and use PowerShell 7. The repository builds the library with .NET 10 and the sample uses .NET 11. From the repository root:

~~~powershell
git submodule update --init
dotnet pack src/XamlToCSharpGenerator.Generator.WPF/XamlToCSharpGenerator.Generator.WPF.csproj -c Release -o artifacts/local-packages
$packages = Join-Path (Get-Location).Path 'artifacts/checkout-packages'

Set-Location samples/EquipmentCheckout
dotnet restore --packages $packages
dotnet build --no-restore
~~~

For a database-free comparison, run `dotnet run --no-build -- --verify-grid`. The sample also has `--verify-templates`, `--verify-supplier-columns`, and `--verify-async-supplier`.

## Run the app with MySQL

Unpack the Windows ZIP distribution of MySQL 8.4 and point `$mysql` at it. From this sample directory:

~~~powershell
$mysql = 'C:\tools\mysql-8.4-winx64'
$db = Join-Path (Get-Location).Path 'artifacts/mysql'

.\eng\Start-CheckoutDb.ps1 -MySqlHome $mysql -RunDirectory $db
$env:CHECKOUT_MYSQL = (Get-Content -Raw -LiteralPath "$db\checkout.connection").Trim()
dotnet run --no-build
# Use the same database with the stock view.
dotnet run --no-build -- --stock
~~~

The database starts on loopback with generated credentials. The app creates its schema and four fictional checkout records on first use. The `artifacts` directory holds the local database, credentials, and smoke output.

After closing the app, stop the demo server from the same PowerShell session:

~~~powershell
& "$mysql\bin\mysqladmin.exe" "--defaults-file=$db\admin-client.cnf" shutdown
Remove-Item Env:CHECKOUT_MYSQL
~~~

## Compare both editors

With the demo database running, run the [paired WPF and MySQL smoke tests](Verification/AppSmoke.cs):

~~~powershell
$render = Join-Path (Get-Location).Path 'artifacts/renders'
dotnet run --no-build -- --verify $render
~~~

The test exercises the checkout workflow in both editors and writes `stock.png` and `compiled.png`. The [binding probes](Verification/BindingSmoke.cs) cover typed paths, templates, converters, and validation.

To run popup, keyboard-focus, or text-composition probes on a private Windows desktop, build the sample and use [Test-CheckoutPopups.ps1](eng/Test-CheckoutPopups.ps1). These probes run without MySQL.

~~~powershell
$appDll = (Resolve-Path bin/Debug/net11.0-windows/EquipmentCheckout.dll).Path
.\eng\Test-CheckoutPopups.ps1 -AppDll $appDll -OutputDirectory (Join-Path (Get-Location).Path 'artifacts/popup-check') -Probe KeyboardFocus
~~~
