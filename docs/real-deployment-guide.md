# AKILI v.1.0 real deployment runbook

This runbook is for installing AKILI v.1.0 at the shop: one always-on server
computer, one central database on that computer, and the five cashier
computers. It is not the one-computer VM demo. Follow the sections in order
and complete the go-live checklist before accepting real sales.

## What this deployment does and does not provide

- The POS server and SQLite database run on the server computer. Cashier
  computers connect to the server over the private shop network; they do not
  keep separate sales databases.
- The server uses HTTPS on port 5443. Cashier PINs and sales are not sent over
  plain HTTP in the shop deployment.
- The first production database starts without sample products. Managers must
  import or enter the real catalogue and verify opening stock before sales.
- This release does not submit KRA/eTIMS invoices, integrate with M-Pesa, or
  sync with the online store. Confirm your tax invoicing and payment
  requirements with your accountant/IT support before going live. Do not treat
  AKILI commercial invoices as eTIMS invoices.
- Run all acceptance tests on a separate test database or test installation
  first. Sales and correction entries are permanent audit records.

## 1. Assign the computers and network

1. Select the server computer. It must remain powered on and connected to the
   shop network throughout opening hours. Do not use a normal cashier PC as
   the server.
2. Ask the network administrator to reserve a stable network address for the
   server, preferably by DHCP reservation, and confirm the server's Windows
   computer name. Cashier computers must be able to resolve that name.
3. Connect the server and all five cashier computers to the same trusted,
   private shop LAN. Do not expose the POS service to the public internet.
4. A Windows VM is suitable for testing. For live trading, prefer a physical
   server. If using a VM as the live server, its network must be bridged to the
   shop LAN, it must not be suspended when the host sleeps, and all tills must
   pass the network tests in this guide.
5. Arrange a second backup destination that is not the server's internal
   disk, such as a rotated external drive kept securely. The built-in daily
   backup is on the folder you configure; it is not an off-site backup.

## 2. Prepare and validate the release

Do this on a Windows 10/11 64-bit build computer with the .NET 10 SDK and the
updated project source repository. The server and tills do not need the .NET SDK
because the published applications are self-contained.

From PowerShell in the repository folder (the folder containing
`JamiiPos.sln`):

```powershell
dotnet --version
dotnet test .\tests\JamiiPos.Tests\JamiiPos.Tests.csproj
dotnet build .\JamiiPos.sln -c Release
```

Only continue if tests pass and the build has no errors. Publish the server and
desktop app into separate folders:

```powershell
dotnet publish .\src\JamiiPos.Server\JamiiPos.Server.csproj `
    -c Release -r win-x64 --self-contained true `
    -o C:\JamiiBooksellers-Release\ServerApp

dotnet publish .\src\JamiiPos.App\JamiiPos.App.csproj `
    -c Release -r win-x64 --self-contained true `
    -o C:\JamiiBooksellers-Release\TillApp
```

Copy the **entire contents** of `C:\JamiiBooksellers-Release\ServerApp` to the
server at `C:\JamiiBooksellers\ServerApp`. Copy the **entire contents** of
`C:\JamiiBooksellers-Release\TillApp` to the server and every cashier computer
at `C:\JamiiBooksellers\TillApp`. Do not copy just the executable.

Keep a record of the release date and source revision. Do not include the
database, PINs, certificates with private keys, or live customer data in a
release folder copied to cashier computers.

## 3. Back up existing shop data

If the current system already contains products or transactions:

1. Sign in as manager on the computer that currently has the correct data.
2. Open **Backups**, create a manual backup, and confirm the file exists and
   has a non-zero size.
3. Copy the backup to the server using a trusted removable drive or secure
   transfer.
4. Close AKILI on every computer before copying or replacing any database.

Do not copy an open database file. Do not overwrite an existing server
database without first making a separate backup.

For a genuinely new shop database, do not copy a demo database. The production
server creates an empty catalogue; no test items are inserted. You will import
the real catalogue in section 8.

## 4. Set up the database on the server

Sign in to Windows on the server with an administrator account. Open
**PowerShell as Administrator** and create the data directory:

```powershell
$dataFolder = 'C:\ProgramData\JamiiBooksellers'
New-Item -ItemType Directory -Force $dataFolder | Out-Null
icacls $dataFolder /grant `
    'SYSTEM:(OI)(CI)F' `
    'Administrators:(OI)(CI)F' `
    "$($env:USERDOMAIN)\$($env:USERNAME):(OI)(CI)F"

[Environment]::SetEnvironmentVariable(
    'JAMII_POS_DATABASE_PATH',
    'C:\ProgramData\JamiiBooksellers\JamiiPos.db',
    'Machine')
```

If using existing data, copy the verified backup to:

```text
C:\ProgramData\JamiiBooksellers\JamiiPos.db
```

If starting from scratch, leave that file absent. The first production server
launch creates the database and applies migrations without adding sample
products. New production setup must use a release that skips development
sample-data seeding.

## 5. Configure HTTPS and the server firewall

The server certificate uses the server computer name. Cashiers must use that
same name in their server URL.

In elevated PowerShell on the server:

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

Import-Certificate `
    -FilePath 'C:\ProgramData\JamiiBooksellers\JamiiPosServer.cer' `
    -CertStoreLocation 'Cert:\LocalMachine\Root' | Out-Null
```

`JamiiPosServer.cer` is the public certificate. Copy that `.cer` file to each
cashier computer through a trusted method. Never export or distribute the
certificate's private key.

On the server and each cashier computer, import the public certificate into
the **Local Computer → Trusted Root Certification Authorities** store. On
each cashier computer, run the following in elevated PowerShell from the
folder containing the copied certificate:

```powershell
Import-Certificate `
    -FilePath '.\JamiiPosServer.cer' `
    -CertStoreLocation 'Cert:\LocalMachine\Root'
```

Check that the server network is marked **Private** in Windows. In elevated
PowerShell on the server, allow only the local subnet to connect:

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

Do not create a public firewall rule or router port-forward for port 5443.

## 6. Install and start the central server service

In elevated PowerShell on the server:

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

The service's internal name stays `JamiiPosCentral` for compatibility. If
updating an existing installation, change its displayed name with:

```powershell
Set-Service -Name 'JamiiPosCentral' -DisplayName 'AKILI POS Central Server'
```

The service should show `Running`. It creates or migrates the database at the
configured path. Verify the service and HTTPS health endpoint on the server:

```powershell
$serverName = $env:COMPUTERNAME
Test-NetConnection $serverName -Port 5443
Invoke-RestMethod "https://$serverName`:5443/health"
```

The port test should show `TcpTestSucceeded: True`; the health response should
show `status: ok`. If the service cannot access the certificate private key,
open `certlm.msc`, locate the AKILI certificate under **Personal →
Certificates**, right-click it, select **All Tasks → Manage Private Keys**, and
grant `SYSTEM` read permission.

If the service does not start, check **Event Viewer → Windows Logs →
Application** for the startup error. Verify that:

- The database path exists or its parent folder is writable by `SYSTEM`.
- The server certificate exists under **Local Computer → Personal** and its
  thumbprint matches `JAMII_POS_TLS_CERTIFICATE_THUMBPRINT`.
- Machine environment variables were set before the service started.
- The executable path in the service is correct.

## 7. Create the manager and cashier accounts

Sign in to Windows on the server as the manager/admin who will use the
administration app. Start the till app in manager/server-local mode:

```powershell
& 'C:\JamiiBooksellers\TillApp\JamiiPos.App.exe' --server-local
```

On first use, create a manager name and PIN. There are no default POS
credentials. In the manager app, choose **Add user** and create one cashier
account for each sales agent. Give each person their own PIN; do not share
manager credentials with cashiers.

Manager, stock, user and backup administration must be done in the
server-local app. The normal cashier app rejects manager sign-in by design.

## 8. Load and verify real shop data

Before trading, a manager on the server should:

1. Open **Products → Import** and import the approved real product
   spreadsheet. Use the template and preview it first. Check categories,
   barcodes/ISBNs, buying and selling prices, suppliers, stock quantities and
   reorder levels.
2. Confirm that the product list contains only products intended for sale.
   The production first-run database must not contain the demo catalogue.
3. Check sample/old data carefully if you restored a database from another
   version. Do not assume the restore is ready for trading until counts and
   prices have been checked.
4. Set shop name, address, phone and the manager discount-approval threshold
   in **Settings**.
5. Add and verify supplier records. Record opening supplier bills and notes if
   suppliers have existing balances; supplier accounts otherwise start at
   zero.
6. Add the banks/accounts the shop uses in **Daily report → Bankings**.
7. Check opening stock physically. Use stock receiving or reasoned stock
   adjustments to correct differences; do not silently change stock quantities.
8. Configure receipt printers and paper sizes on each computer that will print.

## 9. Configure and verify backups

Backups require both the manager app and the server service to access the
chosen folder. For example, create a folder on the server and grant access:

```powershell
$backupFolder = 'C:\ProgramData\JamiiBooksellers\Backups'
New-Item -ItemType Directory -Force $backupFolder | Out-Null
icacls $backupFolder /grant `
    'SYSTEM:(OI)(CI)M' `
    'Administrators:(OI)(CI)F' `
    "$($env:USERDOMAIN)\$($env:USERNAME):(OI)(CI)M"
```

In the server-local manager app:

1. Open **Backups**, browse to `C:\ProgramData\JamiiBooksellers\Backups`, and
   choose **Save folder**.
2. Choose **Back up now**. Confirm that a timestamped `.db` file appears and
   the app reports its file size.
3. Copy a backup to a separate protected drive as part of the shop's daily
   closing routine. Check that the copied file is non-empty.

The server service writes a daily backup named `JamiiPos-YYYY-MM-DD.db` when a
backup folder is configured. It checks every 15 minutes; the first daily copy
may therefore take up to about 15 minutes after the service starts or the
folder is configured. Automatic backups stay on the selected folder; monitor
disk space and keep separate copies off the server.

Test a restore only on a test installation or verified copy before go-live.
For a restore on the live server, make an extra safety copy, stop the
`JamiiPosCentral` service, close the manager app, restore, then restart the
service and manager app. The restore replaces current data.

## 10. Install each cashier computer

Repeat this section on all five sales computers:

1. Connect the computer to the same private shop network as the server.
2. Copy the whole `TillApp` publish folder to
   `C:\JamiiBooksellers\TillApp`.
3. Import `JamiiPosServer.cer` into the Local Computer Trusted Root store (see
   section 5).
4. From Windows, start
   `C:\JamiiBooksellers\TillApp\JamiiPos.App.exe` normally. Do **not** add the
   `--server-local` argument on a cashier computer.
5. At the connection screen, enter the server name from the certificate, for
   example `https://AKILI-SERVER:5443`. The server address is saved per
   Windows user.

The app's suggested address is `https://akili-pos-server:5443`. Change the
hostname if the server uses a different Windows computer name; it must match
the name on the server certificate.
6. Sign in with the cashier account created by the manager.
7. Repeat printer setup and print a test receipt on each till.

From each cashier computer, an administrator or IT support person can test
network access with:

```powershell
Test-NetConnection AKILI-SERVER -Port 5443
Invoke-RestMethod 'https://AKILI-SERVER:5443/health'
```

Replace `AKILI-SERVER` with the actual server computer name. Do not substitute
an IP address or a different alias unless that name is also included in the
server certificate and DNS.

## 11. Go-live acceptance checklist

Do not start live trading until a manager and the person responsible for the
network have verified each item:

- [ ] The server is a stable shop computer, is set not to sleep during opening
      hours, and is connected to the private shop network.
- [ ] `JamiiPosCentral` starts automatically after a Windows restart and shows
      `Running`.
- [ ] The server health endpoint returns `status: ok`.
- [ ] All five tills can resolve the server name, pass the TCP 5443 test, trust
      the certificate and reach the health endpoint.
- [ ] Each cashier can sign in; manager credentials are not used on tills.
- [ ] Product list, prices, barcodes, suppliers and physical opening stock are
      verified. There are no demo products in the live catalogue.
- [ ] Each receipt printer prints a readable receipt with correct shop details
      and paper size.
- [ ] One controlled sale, payment, stock change and receipt reprint have been
      verified in the test installation or approved acceptance test.
- [ ] Cash expected, counted cash, a close, and the daily report have been
      checked by the manager.
- [ ] A manual backup was created, checked, and copied to a separate protected
      destination.
- [ ] The shop understands that eTIMS, M-Pesa processing and website sync are
      not part of this release.

Record who approved the checklist, the date, the server name, database path,
release version and location of the protected backup.

## 12. Daily operation and shutdown

- Keep the server computer and `JamiiPosCentral` service running while tills
  are in use. Cashiers must sign in again after a service/server restart.
- At closing, reconcile the drawer using **Daily report** and complete the
  cash close. Record bank deposits separately in **Bankings**; they do not
  reduce expected drawer cash automatically.
- Confirm the daily backup exists, then copy it to the separate protected
  backup destination.
- Shut down a cashier computer normally after the cashier has finished. Avoid
  turning off the server during sales or while backups/restores are in
  progress.

## 13. Updating the deployment

1. Schedule an update outside trading hours. Ask cashiers to finish sales and
   sign out.
2. Create and verify a database backup and copy it to a separate destination.
3. Publish and test the new release using section 2.
4. On the server, close the manager app and stop the service:

   ```powershell
   Stop-Service -Name 'JamiiPosCentral'
   ```

5. Replace the server app files and the till app files on the server and all
   cashier computers. Keep the database at
   `C:\ProgramData\JamiiBooksellers\JamiiPos.db`; do not replace it with an
   empty database or a development database.
6. Start the service:

   ```powershell
   Start-Service -Name 'JamiiPosCentral'
   Get-Service -Name 'JamiiPosCentral'
   ```

7. Verify the health endpoint, have the manager check the data, and have one
   cashier connect before the other tills resume trading. The server applies
   pending database migrations on startup.

## 14. Troubleshooting

### Connection screen says it cannot reach the server

On a live cashier computer, use the actual server certificate name and port:
`https://AKILI-SERVER:5443`. Confirm the service is running, both computers
are on the shop LAN, and `Test-NetConnection AKILI-SERVER -Port 5443` succeeds.

For the one-computer VM development test only, start the API in Development
and use `http://localhost:5080`; `localhost` means the same Windows computer.
Do not use the development address on shop cashier computers.

### Certificate or secure-connection error

Import `JamiiPosServer.cer` into the cashier computer's Local Computer Trusted
Root store. Re-enter the exact server computer name that the certificate was
created for. Do not disable HTTPS or ignore certificate errors.

### Manager cannot log in on a cashier computer

That is expected. Start the app on the server with `--server-local` for
manager/admin work. Use a cashier account on each sales computer.

### Service will not start

Check Event Viewer **Windows Logs → Application**. Verify the executable path,
database file permissions, certificate thumbprint, certificate private-key
access for `SYSTEM`, port settings and machine environment variables.

### Expected sales/products are missing

Stop trading. Verify `JAMII_POS_DATABASE_PATH` points to the correct server
database and confirm that the verified backup was copied before the service
first created a new database. Do not create sales in an empty or incorrect
database. Restore only with the service stopped and after making a safety
copy.

### Automatic backups do not appear

Confirm the backup folder is saved in **Backups**, `SYSTEM` can write to the
folder, the service is running, and the server disk has free space. The daily
service checks on a 15-minute interval. Create a manual backup and verify it
before resuming live operation if the automatic copy is missing.

## Release readiness note

This guide describes installation, not a certification of the live system.
Before trading, complete the checklist on the actual Windows server, network,
cashier computers and receipt printers. Consult the shop's accountant or tax
adviser about eTIMS obligations; this release does not submit tax invoices.
