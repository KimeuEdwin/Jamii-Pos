# AKILI v.1.0 Windows setup guide

This guide covers a one-computer Windows test, then the live shop setup with
one central server and cashier computers. The live system keeps the SQLite
database on the server computer; cashier computers connect to it over the
shop's private network.

For the production-only runbook, see the [real deployment
guide](./real-deployment-guide.md), which covers release validation, data
preparation, installation, cashier rollout, operations and go-live checks.

## Before starting

- For the live installation, choose one reliable server computer that stays
  powered on while the shop is open. The server and tills must be on the same
  private shop network.
- Use an administrator or IT support person for the server, firewall and
  certificate steps.
- Keep a verified database backup before installing or upgrading. Do not copy
  an open SQLite database, and do not put the live database in a shared network
  folder.
- When publishing from source, use a Windows computer with the .NET 10 SDK and
  the project source repository. Published builds below are self-contained, so the
  server and tills do not need the .NET runtime installed.
- Do not expose port 5443 to the public internet.
- AKILI v.1.0 is the product release name. Existing executable, database, backup, and
  Windows service identifiers retain their `JamiiPos` names for compatibility.

## A. Try the app on one Windows testing computer

Use this only for a demo or test. It uses a local development connection and is
not the live multi-computer setup.

1. Open PowerShell in the repository folder (the folder containing
   `JamiiPos.sln`).
2. Start the manager/admin app using the local database:

   ```powershell
   dotnet run --project .\src\JamiiPos.App\JamiiPos.App.csproj -- --server-local
   ```

3. If this is the first run, create a manager name and a 4–8 digit PIN. There
   are no default sign-in credentials. Choose **Add user** and create a cashier
   name and PIN. Then close the manager app.
4. Open a second PowerShell window in the repository folder and start the API:

   ```powershell
   $env:ASPNETCORE_ENVIRONMENT = 'Development'
   dotnet run --project .\src\JamiiPos.Server\JamiiPos.Server.csproj
   ```

   Leave this window running. It is the POS server for this test.
5. In another PowerShell window, confirm it is ready:

   ```powershell
   Invoke-RestMethod http://localhost:5080/health
   ```

   The result should show `status: ok`.
6. Start the app normally:

   ```powershell
   dotnet run --project .\src\JamiiPos.App\JamiiPos.App.csproj
   ```

   At **Connect to the shop server**, enter `http://localhost:5080`.
   `localhost` is allowed over HTTP only for this one-computer development
   test. Sign in with the cashier account created in step 3.

All three commands must run as the same Windows user so the server and
server-local app use the same local database. To restart the test later, start
the API again and use the same server address.

## B. Prepare the live server computer

### 1. Back up or prepare the database

If you already have product or sales data, create a backup from the current
manager app, confirm that it exists and is not empty, and close AKILI on
every computer. Copy that backup to the server only after the server database
folder is ready. Do not overwrite an existing server database without making
another backup.

On the server, open **PowerShell as Administrator**:

```powershell
$dataFolder = 'C:\ProgramData\JamiiBooksellers'
New-Item -ItemType Directory -Force $dataFolder | Out-Null
icacls $dataFolder /grant 'SYSTEM:(OI)(CI)F' 'Administrators:(OI)(CI)F' "$($env:USERDOMAIN)\$($env:USERNAME):(OI)(CI)F"
[Environment]::SetEnvironmentVariable(
    'JAMII_POS_DATABASE_PATH',
    'C:\ProgramData\JamiiBooksellers\JamiiPos.db',
    'Machine')
```

If migrating existing data, copy the verified backup to
`C:\ProgramData\JamiiBooksellers\JamiiPos.db`. If starting fresh, leave that
file absent; the first Production server launch creates the database and
applies migrations without inserting demo products. Use a release that skips
development sample-data seeding. Import and verify the real product list
before live trading.

### 2. Publish the server and till app

On a Windows computer with the repository and .NET 10 SDK, open PowerShell in
the repository folder and publish both apps:

```powershell
dotnet publish .\src\JamiiPos.Server\JamiiPos.Server.csproj `
    -c Release -r win-x64 --self-contained true `
    -o C:\JamiiBooksellers\ServerApp

dotnet publish .\src\JamiiPos.App\JamiiPos.App.csproj `
    -c Release -r win-x64 --self-contained true `
    -o C:\JamiiBooksellers\TillApp
```

Copy the **entire** `ServerApp` folder to the server computer at
`C:\JamiiBooksellers\ServerApp`. Copy the **entire** `TillApp` folder to the
server computer and each cashier computer at
`C:\JamiiBooksellers\TillApp`. Do not copy only the `.exe`; the other published
files are required. You can publish directly on the server instead, using the
same commands and output paths.

### 3. Create and trust the server HTTPS certificate

The certificate's computer name must be the name that cashier computers use
when connecting. On the server, in elevated PowerShell:

```powershell
$serverName = $env:COMPUTERNAME
$certificate = New-SelfSignedCertificate `
    -DnsName $serverName `
    -CertStoreLocation 'Cert:\LocalMachine\My' `
    -Type SSLServerAuthentication `
    -FriendlyName 'AKILI POS Central Server'

Export-Certificate `
    -Cert $certificate `
    -FilePath 'C:\ProgramData\JamiiBooksellers\JamiiPosServer.cer' | Out-Null

[Environment]::SetEnvironmentVariable(
    'JAMII_POS_TLS_CERTIFICATE_THUMBPRINT',
    $certificate.Thumbprint,
    'Machine')
[Environment]::SetEnvironmentVariable('JAMII_POS_HTTPS_PORT', '5443', 'Machine')
[Environment]::SetEnvironmentVariable('ASPNETCORE_ENVIRONMENT', 'Production', 'Machine')
```

For certificate validation on the server computer, trust the public
certificate there too:

```powershell
Import-Certificate `
    -FilePath 'C:\ProgramData\JamiiBooksellers\JamiiPosServer.cer' `
    -CertStoreLocation 'Cert:\LocalMachine\Root' | Out-Null
```

Copy only the public `JamiiPosServer.cer` file to each cashier computer using
a USB drive or another trusted method. Do not export or copy the certificate's
private key. On **each** cashier computer, open elevated PowerShell in the
folder containing the certificate and run:

```powershell
Import-Certificate `
    -FilePath '.\JamiiPosServer.cer' `
    -CertStoreLocation 'Cert:\LocalMachine\Root'
```

Always connect by the server's computer name, for example
`https://AKILI-SERVER:5443`. The name must match the certificate. Connecting by
IP address or by a different alias will usually fail certificate validation.

### 4. Allow the server through the private Windows firewall

Check that the server's shop network is marked **Private** in Windows network
settings. Then, in elevated PowerShell on the server:

```powershell
New-NetFirewallRule `
    -DisplayName 'AKILI POS Central Server' `
    -Direction Inbound `
    -Protocol TCP `
    -LocalPort 5443 `
    -RemoteAddress LocalSubnet `
    -Profile Private `
    -Action Allow
```

This allows cashier computers on the local network to reach the POS service.
Do not open this port on a public network or router.

### 5. Install and start the central Windows service

On the server, in elevated PowerShell:

```powershell
$serverExe = 'C:\JamiiBooksellers\ServerApp\JamiiPos.Server.exe'
if (-not (Test-Path $serverExe)) {
    throw "Server executable not found: $serverExe"
}

New-Service `
    -Name 'JamiiPosCentral' `
    -DisplayName 'AKILI POS Central Server' `
    -BinaryPathName "`"$serverExe`"" `
    -StartupType Automatic

Start-Service -Name 'JamiiPosCentral'
Get-Service -Name 'JamiiPosCentral'
```

For an already installed service, keep its internal name and update only the
display name in elevated PowerShell:

```powershell
Set-Service -Name 'JamiiPosCentral' -DisplayName 'AKILI POS Central Server'
```

If the service cannot read the certificate's private key, open `certlm.msc`,
find the AKILI certificate under **Personal → Certificates**, right-click
it, choose **All Tasks → Manage Private Keys**, and give `SYSTEM` read access.

Verify the server locally using the same computer name that is on the
certificate:

```powershell
$serverName = $env:COMPUTERNAME
Test-NetConnection $serverName -Port 5443
Invoke-RestMethod "https://$serverName`:5443/health"
```

The port test should show `TcpTestSucceeded: True`; the health result should
show `status: ok`. If the health request fails because the certificate is not
trusted or its name does not match, correct the certificate/trust steps before
connecting tills.

### 6. Open the manager app on the server and create users

Sign in to Windows as the manager/admin account that will use AKILI, then
open PowerShell and run:

```powershell
& 'C:\JamiiBooksellers\TillApp\JamiiPos.App.exe' --server-local
```

On the first run, create the manager account and choose its PIN. No default
manager username or PIN is supplied. Then choose **Add user** and create a
separate cashier account for each sales agent. Manager accounts are for
server-local administration; cashiers sign in on the sales computers.

In the manager app, confirm the expected products and stock are present. Set
up the backup folder in **Backups**; use a folder on the server that the
`SYSTEM` service account can write to, such as
`C:\ProgramData\JamiiBooksellers\Backups`. Create and verify a manual backup.

## C. Set up each cashier / sales computer

Repeat these steps on every cashier computer:

1. Connect the computer to the shop's private network.
2. Copy the complete `TillApp` publish folder to
   `C:\JamiiBooksellers\TillApp`.
3. Import `JamiiPosServer.cer` into the computer's Local Machine Trusted Root
   store using the elevated PowerShell command in section B.3.
4. Run `C:\JamiiBooksellers\TillApp\JamiiPos.App.exe` normally (without
   `--server-local`).
5. At **Connect to the shop server**, enter the actual server computer name,
   for example `https://AKILI-SERVER:5443`, and click **Connect**. The address
   is remembered for that Windows user.

The app's suggested address is `https://akili-pos-server:5443`. Change the
hostname if the server uses a different Windows computer name; it must match
the name on the server certificate.
6. Sign in with the cashier name and PIN created by the manager on the server.

Cashier computers do not create or use their own product/sales database. If the
server or shop network is unavailable, sales are paused until the connection
returns. After a server restart, cashiers sign in again.

## D. Test before live sales

1. On the server, confirm `Get-Service JamiiPosCentral` reports **Running** and
   the health endpoint reports `status: ok`.
2. On each cashier computer, confirm it connects and the cashier can sign in.
3. Make one small test sale. Confirm the receipt prints or can be reprinted.
4. Confirm the stock change and sale are visible from the server manager app
   and another cashier terminal.
5. Test a backup and confirm the backup file exists and is not empty.
6. Test receipt printers locally on every cashier computer.
7. Test what happens when the server service or shop network is unavailable.
   The till should block sales; restore the service/network and sign in again.
8. Before live trading, confirm the catalogue, prices, opening stock, users,
   shop address/phone and backup destination are correct.

## E. Upgrading the app

1. Back up the server database and verify the backup.
2. Publish the new `ServerApp` and `TillApp` folders as described in B.2.
3. On the server, close the manager app and stop the service:

   ```powershell
   Stop-Service -Name 'JamiiPosCentral'
   ```

4. Replace the server app files and each cashier's till app files with the new
   published versions. Keep the database at
   `C:\ProgramData\JamiiBooksellers\JamiiPos.db`; do not replace it with an
   empty database.
5. Start the service:

   ```powershell
   Start-Service -Name 'JamiiPosCentral'
   ```

   On startup, the server applies pending database migrations. Then start the
   manager app and each cashier app and verify the health check and sign-in.

## F. Common connection and sign-in problems

### “Cannot reach the POS server” during a one-computer VM test

The development API listens on local port 5080. Keep it running and enter
`http://localhost:5080` at the till connection screen. Do not use
`https://akili-pos-server:5443` for this local test. In the VM,
`localhost` means the Windows VM itself.

### “Cannot reach the POS server” on a shop cashier computer

On the cashier computer, test the network path:

```powershell
Test-NetConnection AKILI-SERVER -Port 5443
```

Replace `AKILI-SERVER` with the actual Windows server name. If the name does
not resolve, check that both computers are on the same shop network and use
the right server computer name. If `TcpTestSucceeded` is false, check that the
server service is running and the private firewall rule is enabled.

### Certificate or secure-connection error

Confirm the public certificate was imported into
`Cert:\LocalMachine\Root` on that cashier computer, and that the connection
URL uses exactly the computer name in the certificate. Do not work around
certificate validation by using HTTP or an untrusted certificate on shop
terminals.

### “Manager sign-in and administration are available on the server computer”

This is expected on a cashier terminal. Open the app on the server with
`--server-local` to create manager accounts and cashier users. Sign in to sales
computers using a cashier account, not a manager account.

### The app opens with no expected products or sales

Stop and do not make test sales. Confirm the service and server-local manager
app point to `C:\ProgramData\JamiiBooksellers\JamiiPos.db`, and confirm the
verified database backup was copied to that exact location before first
startup. Restore only after backing up the current server file and stopping the
service and manager app.

### Lost address or an address that needs changing

At the connection screen, edit the address and connect again. The selected
address is saved per Windows user. For a live cashier computer, use the
server's HTTPS computer name and port 5443; for a one-computer development
test, use `http://localhost:5080`.

## Database restore warning

Before using the manager app's restore option on the server, stop the
`JamiiPosCentral` service and close the manager app. Make a safety copy of the
current database first. Start the service again only after restore has
completed. Never restore or test against the only copy of the live database.
