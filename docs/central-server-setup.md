# Central POS server setup

The five cashier computers must use the POS server; they do not create or open a local database. The server computer stores the SQLite database on its own disk and runs the API as a Windows service. Manager and administration screens remain available by opening the WPF app on the server computer with `--server-local`.

The first setup should be done with a Windows administrator or IT support person. Do not copy the live SQLite database into a shared network folder.

## 1. Back up the current till

1. On the computer that currently has the correct product and sales data, sign in as manager and create a manual database backup.
2. Confirm the backup file exists and is not empty.
3. Close Jamii POS on every computer before installing the central server.
4. Choose the computer that will host the database and keep it powered on during shop hours.

The existing local database is not deleted by the new client app. The backup is copied to the server's data folder in the next step.

## 2. Prepare the server database folder

Open **PowerShell as Administrator** on the server computer. Create the local data folder and grant access to the Windows service and the manager account that will run the desktop app:

```powershell
$dataFolder = 'C:\ProgramData\JamiiBooksellers'
New-Item -ItemType Directory -Force $dataFolder | Out-Null
icacls $dataFolder /grant 'SYSTEM:(OI)(CI)F' 'Administrators:(OI)(CI)F' "$($env:USERDOMAIN)\$($env:USERNAME):(OI)(CI)F"
```

Copy the verified backup file to `C:\ProgramData\JamiiBooksellers\JamiiPos.db`. Do not overwrite an existing file without first making another backup. The database is opened only by processes running on this server computer.

Set the database path for the service and server desktop app:

```powershell
[Environment]::SetEnvironmentVariable('JAMII_POS_DATABASE_PATH', 'C:\ProgramData\JamiiBooksellers\JamiiPos.db', 'Machine')
```

## 3. Set up HTTPS for the shop network

Cashier PINs and sales travel over the network, so client connections must use HTTPS. Still in elevated PowerShell on the server:

```powershell
$serverName = $env:COMPUTERNAME
$certificate = New-SelfSignedCertificate `
    -DnsName $serverName `
    -CertStoreLocation 'Cert:\LocalMachine\My' `
    -Type SSLServerAuthentication `
    -FriendlyName 'Jamii POS Central Server'
Export-Certificate `
    -Cert $certificate `
    -FilePath 'C:\ProgramData\JamiiBooksellers\JamiiPosServer.cer' | Out-Null
[Environment]::SetEnvironmentVariable('JAMII_POS_TLS_CERTIFICATE_THUMBPRINT', $certificate.Thumbprint, 'Machine')
[Environment]::SetEnvironmentVariable('JAMII_POS_HTTPS_PORT', '5443', 'Machine')
[Environment]::SetEnvironmentVariable('ASPNETCORE_ENVIRONMENT', 'Production', 'Machine')
```

Copy the public file `JamiiPosServer.cer` to each cashier computer. On each one, open elevated PowerShell in the folder containing that file and run:

```powershell
Import-Certificate `
    -FilePath '.\JamiiPosServer.cer' `
    -CertStoreLocation 'Cert:\LocalMachine\Root'
```

Clients must connect using the same server computer name used in the certificate, for example `https://JAMII-SERVER:5443`. If the service cannot access its certificate's private key, grant read access to that key for the `SYSTEM` service account using the certificate's **Manage Private Keys** dialog in `certlm.msc`.

Allow the API through Windows Firewall only on the shop's private network:

```powershell
New-NetFirewallRule `
    -DisplayName 'Jamii POS Central Server' `
    -Direction Inbound `
    -Protocol TCP `
    -LocalPort 5443 `
    -RemoteAddress LocalSubnet `
    -Profile Private `
    -Action Allow
```

## 4. Publish and start the central service

From the repository folder on the server computer, publish the service:

```powershell
dotnet publish .\src\JamiiPos.Server\JamiiPos.Server.csproj -c Release -r win-x64 --self-contained true
```

Register the published executable as an automatic Windows service. Replace the path below if the repository is in a different folder:

```powershell
$serverExe = 'C:\JamiiPos\src\JamiiPos.Server\bin\Release\net10.0\win-x64\publish\JamiiPos.Server.exe'
New-Service `
    -Name 'JamiiPosCentral' `
    -DisplayName 'Jamii POS Central Server' `
    -BinaryPathName "`"$serverExe`"" `
    -StartupType Automatic
Start-Service -Name 'JamiiPosCentral'
```

The service applies any pending database migrations, verifies database access through its health endpoint, and runs the automatic daily backup when a backup folder has been configured. In the manager app, set the backup folder to a location writable by the `SYSTEM` service account (for example `C:\ProgramData\JamiiBooksellers\Backups`).

Check that the server is ready:

```powershell
Invoke-RestMethod 'https://localhost:5443/health'
```

The response should show `"status": "ok"`.

## 5. Prepare the server desktop app and cashier computers

Publish the WPF app for Windows and install the published app on the server and each cashier computer:

```powershell
dotnet publish .\src\JamiiPos.App\JamiiPos.App.csproj -c Release -r win-x64 --self-contained true
```

- On the server computer, start the manager/admin app with:

  ```powershell
  .\JamiiPos.App.exe --server-local
  ```

- On first use, create the manager account there, then create cashier users. Do not set up users independently on the cashier computers.
- On each cashier computer, start Jamii POS normally. At the connection screen, enter the server address such as `https://JAMII-SERVER:5443`.
- The address is saved for that Windows user. Sign in using the cashier account created on the server.

Cashier computers only connect to the API. If the server or shop network is unavailable, the till is blocked until the connection returns; no sale can be saved on a cashier computer. After a server restart, cashiers sign in again.

## 6. Important checks before live use

1. Back up the server database and verify the backup before the first live sale.
2. Sign in on two cashier computers and complete a small test sale on one. Confirm the stock and receipt are visible from the other and from the manager app on the server.
3. Disconnect a cashier computer from the shop network. Confirm the unavailable-server screen blocks the till, then reconnect and sign in again.
4. Turn the server service off briefly and confirm cashier terminals stop operating; restart it and sign in again.
5. Test receipt printing on each cashier computer; printers are local to the workstations.

If existing data is not present after setup, stop the service and desktop app. Do not make test sales into an empty database. Recheck that the verified backup was copied to the configured server database path, restore it, then start the service again.

Before using the manager app's restore option on the server, stop the `JamiiPosCentral` service and close the app. Start the service again only after restore has completed.
