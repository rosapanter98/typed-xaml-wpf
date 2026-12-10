[CmdletBinding()]
param(
    [Parameter(Mandatory)][string]$MySqlHome,
    [Parameter(Mandatory)][string]$RunDirectory,
    [switch]$PassThru
)

$ErrorActionPreference = 'Stop'
$PSNativeCommandUseErrorActionPreference = $false
$base = (Resolve-Path -LiteralPath $MySqlHome).Path
$root = [IO.Path]::GetFullPath($RunDirectory)
[void](New-Item -ItemType Directory -Path $root -Force)
$server = Join-Path $base 'bin\mysqld.exe'
$client = Join-Path $base 'bin\mysql.exe'
$admin = Join-Path $base 'bin\mysqladmin.exe'
foreach ($program in @($server, $client, $admin)) {
    if (-not (Test-Path -LiteralPath $program -PathType Leaf)) {
        throw "The portable MySQL package is missing $program."
    }
}

$data = Join-Path $root 'data'
$config = Join-Path $root 'server.cnf'
$clientConfig = Join-Path $root 'checkout-client.cnf'
$adminConfig = Join-Path $root 'admin-client.cnf'
$connection = Join-Path $root 'checkout.connection'
$errorLog = Join-Path $root 'server.log'
$bootstrap = Join-Path $root 'first-start.sql'

if (Test-Path -LiteralPath $config) {
    if (-not (Test-Path -LiteralPath $connection)) { throw 'The test directory contains an incomplete database setup.' }
    $existingPort = (Select-String -LiteralPath $clientConfig -Pattern '^port=([0-9]+)$').Matches.Groups[1].Value
    if (Get-NetTCPConnection -LocalAddress '127.0.0.1' -LocalPort $existingPort -State Listen -ErrorAction SilentlyContinue) {
        throw "Loopback port $existingPort is already in use."
    }
}
else {
    if (Test-Path -LiteralPath $data) { throw 'Choose an empty test directory for a new database.' }
    $listener = [Net.Sockets.TcpListener]::new([Net.IPAddress]::Loopback, 0)
    $listener.Start()
    $port = $listener.LocalEndpoint.Port
    $listener.Stop()

    $rootPassword = [Convert]::ToHexString([Security.Cryptography.RandomNumberGenerator]::GetBytes(20))
    $shutdownPassword = [Convert]::ToHexString([Security.Cryptography.RandomNumberGenerator]::GetBytes(20))
    $checkoutPassword = [Convert]::ToHexString([Security.Cryptography.RandomNumberGenerator]::GetBytes(20))
    & $server --no-defaults --initialize-insecure "--basedir=$base" "--datadir=$data" --console *> (Join-Path $root 'initialize.log')
    if ($LASTEXITCODE -ne 0) { throw 'MySQL initialization failed. See initialize.log.' }
    @"
ALTER USER 'root'@'localhost' IDENTIFIED BY '$rootPassword';
CREATE DATABASE checkout_demo CHARACTER SET utf8mb4;
CREATE USER 'checkout_app'@'127.0.0.1' IDENTIFIED BY '$checkoutPassword';
GRANT ALL ON checkout_demo.* TO 'checkout_app'@'127.0.0.1';
CREATE USER 'checkout_admin'@'127.0.0.1' IDENTIFIED BY '$shutdownPassword';
GRANT SHUTDOWN ON *.* TO 'checkout_admin'@'127.0.0.1';
"@ | Set-Content -LiteralPath $bootstrap -Encoding ascii

    $forwardBase = $base.Replace('\', '/')
    $forwardData = $data.Replace('\', '/')
    $forwardLog = $errorLog.Replace('\', '/')
    $forwardBootstrap = $bootstrap.Replace('\', '/')
    @"
[mysqld]
basedir="$forwardBase"
datadir="$forwardData"
log-error="$forwardLog"
init-file="$forwardBootstrap"
bind-address=127.0.0.1
port=$port
mysqlx=OFF
skip-log-bin
skip-name-resolve
"@ | Set-Content -LiteralPath $config -Encoding ascii

    @"
[client]
protocol=TCP
host=127.0.0.1
port=$port
user=checkout_app
password=$checkoutPassword
database=checkout_demo
"@ | Set-Content -LiteralPath $clientConfig -Encoding ascii

    @"
[client]
protocol=TCP
host=127.0.0.1
port=$port
user=checkout_admin
password=$shutdownPassword
"@ | Set-Content -LiteralPath $adminConfig -Encoding ascii

    "Server=127.0.0.1;Port=$port;Database=checkout_demo;Uid=checkout_app;Pwd=$checkoutPassword;SslMode=Disabled;AllowPublicKeyRetrieval=True;Connection Timeout=5" |
        Set-Content -LiteralPath $connection -Encoding ascii -NoNewline
}

# Keep the process handle tied to the listening server on Windows.
$serverPidFile = Join-Path $root 'mysql-server.pid'
$serverArguments = @(
    ('--defaults-file="' + $config + '"')
    '--no-monitor'
    ('--pid-file="' + $serverPidFile.Replace('\', '/') + '"')
)
$process = Start-Process -FilePath $server -ArgumentList $serverArguments -WindowStyle Hidden -PassThru
$retainProcess = $false
try {
    $process.Id | Set-Content -LiteralPath (Join-Path $root 'mysql.pid')
    for ($attempt = 0; $attempt -lt 40; $attempt++) {
        $version = & $client "--defaults-file=$clientConfig" --no-login-paths --connect-timeout=2 --batch --skip-column-names '--execute=SELECT VERSION()' 2>$null
        if ($LASTEXITCODE -eq 0 -and !$process.HasExited -and
            (Get-Content -LiteralPath $serverPidFile -ErrorAction SilentlyContinue) -eq [string]$process.Id) {
            if (Test-Path -LiteralPath $bootstrap) {
                (Get-Content -LiteralPath $config | Where-Object { $_ -notlike 'init-file=*' }) |
                    Set-Content -LiteralPath $config -Encoding ascii
                Remove-Item -LiteralPath $bootstrap
            }
            Write-Host "MySQL $version is ready on loopback. Connection settings: $connection"
            if ($PassThru) {
                $retainProcess = $true
                return $process
            }
            return
        }
        if ($process.HasExited) { break }
        Start-Sleep -Milliseconds 500
    }

    throw "The local MySQL instance did not become ready. See $errorLog."
} catch {
    if (!$process.HasExited) {
        try { $process.Kill($true) }
        catch [InvalidOperationException] { if (!$process.HasExited) { throw } }
    }
    if (!$process.WaitForExit(5000)) {
        throw "The MySQL process started for $root did not exit after startup failed."
    }
    throw
} finally {
    if (!$retainProcess) { $process.Dispose() }
}
