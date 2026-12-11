# Deploying Control Tower (Vallam) to production

These steps follow the last release package (`Publish/ControlTowerVallam_20261203.zip`):
- **Self-contained, 64-bit Windows:** the .NET runtime ships inside the package, so the server does not need .NET installed to run it.
- **Hosted in IIS:** the package contains a `web.config` for running the app inside IIS ("in-process").

> To confirm: the production server runs the app in IIS. If it runs another way (e.g. as a Windows service), section B changes.

Open security items that affect production are in `SECURITY-REVIEW.md` (passwords in `appsettings.json`, no server-side login, Kepware connection without encryption). Read it before enabling writes on a server.

---

## A. Build the release package (developer PC)

1. **Get the exact code to ship.**
   - Commit or pull the branch you are releasing.
   - Write down the commit id for the release notes.
2. **Set the version** in `appsettings.json` → `App:Version` (shown in the sidebar).
3. **Build and smoke-test locally.**
   ```bash
   dotnet build ControlTower.csproj
   dotnet run --launch-profile http
   ```
   Open http://localhost:5059 and check:
   - the header shows **Kepware OK**;
   - every sidebar item opens;
   - the browser console has no errors;
   - light and dark themes both work.
4. **Publish to a folder outside the project folder.**
   ```bash
   dotnet publish ControlTower.csproj -c Release -r win-x64 --self-contained true -o D:\RE\Release\ControlTowerVallam_<yyyyMMdd>
   ```
   Keep it outside `D:\RE\ControlTowerVallam`. Web projects copy every `.json` file under the project folder into the package, so an output folder inside the project can leak old config files into the next publish.
5. **Clean the package.**
   - Delete `appsettings.Development.json`; production does not use it.
   - Check that `appsettings.json` has the production values.
   - Remove the passwords from the package's `appsettings.json` (section F, step 2). Only in the package: the repo copy keeps them for local development.
6. **Zip it and copy it to the server.** Do not commit the zip to git.

## B. One-time server setup

1. **Install the ASP.NET Core 10 Hosting Bundle.**
   - IIS needs its ASP.NET Core module, even for a self-contained app.
   - Restart IIS afterwards (`iisreset`).
2. **Check the network from the server.**

   | Target | Address | Port |
   |---|---|---|
   | SQL Server | `10.130.1.73` | 1433 |
   | Kepware OPC UA | `REVLMQAKPX.Eichergroup.com` (the server must be able to resolve this name) | 49320 |

   The Kepware MQTT broker (`10.117.1.115:1883`) is no longer used.
3. **Create the IIS application pool.** Set .NET CLR version = **No Managed Code**.
4. **Create the IIS site.** Use a physical path such as `D:\Sites\ControlTower`, a port binding, and the new application pool.
5. **Set folder permissions for the application pool identity.**
   - **Read** on the site folder.
   - **Modify** on the `pki` subfolder. Create this folder yourself: the app writes its OPC UA certificate there on first start and cannot connect to Kepware without it.
6. **Set environment variables** on the application pool or as system variables. Do not set them in `web.config`, which is overwritten on every deploy.

   | Variable | Value | Note |
   |---|---|---|
   | `ASPNETCORE_ENVIRONMENT` | `Production` | Also keeps Swagger switched off |
   | `App__WritesEnabled` | `true` | **Only on the one server that keeps the logs and alert records.** Leave it unset everywhere else (= view only) |
   | Kepware login, database connection strings | see section F | The passwords live only in environment variables |

   Restart the application pool after changing a variable; the app reads them only at startup.

## C. Deploy or update

1. **Stop the application pool**, or put an `app_offline.htm` file in the site folder.
2. **Back up the current site folder**, including `appsettings.json` and `pki/`.
3. **Copy the new files over the old ones.**
   - **Keep the server's `pki` folder.** A new certificate would have to be trusted again in Kepware once encryption is switched on.
   - Re-apply any edits that were made to `appsettings.json` on the server itself.
4. **Start the application pool.**

## D. Check after deploying

- The site opens and the sidebar shows the new version.
- The header shows **Kepware OK**, and **Logging ON** or **View only** as intended for this server.
- Each dashboard and one report from each menu open, with no errors in the browser console.
- `/swagger` does not open.
- If the site does not start:
  - Look in Windows Event Viewer → Windows Logs → Application.
  - For more detail, set `stdoutLogEnabled="true"` in `web.config` temporarily and create a `logs` folder in the site folder.
  - Switch the log off again afterwards.

## E. Roll back

1. Stop the application pool.
2. Restore the backed-up folder.
3. Start the application pool.

## F. Passwords and settings in environment variables

The server keeps every password in system environment variables, not in `appsettings.json`. An environment variable overrides the setting of the same name in `appsettings.json` (`Section__Key`, with a **double** underscore).

### 1. Set the variables on the server

Open **cmd as Administrator** and run the commands below.
- Replace `<factreread password>` (the same in all 12 connection strings) and `<kepware password>` (the Kepware `OPCUser` login).
- Leave out the `App__WritesEnabled` line on every server except the one that keeps the DB records.
- If a password contains `"` or `%`, `setx` mangles it. Set that variable in **System Properties → Environment Variables** instead.
- Don't save these commands with the real passwords in a file.

```cmd
setx /M ASPNETCORE_ENVIRONMENT "Production"
setx /M App__WritesEnabled "true"

setx /M KepwareOpcUa__UseSecurity "true"
setx /M KepwareOpcUa__UserName "OPCUser"
setx /M KepwareOpcUa__Password "<kepware password>"

setx /M ConnectionStrings__MainlineConnection "Server=10.130.1.73;Database=RE_Vallam_J1EA2_Mainline_DB;User Id=factreread;Password=<factreread password>;MultipleActiveResultSets=true;Encrypt=False;TrustServerCertificate=True"
setx /M ConnectionStrings__PokeYokeFilterConnection "Server=10.130.1.73;Database=HISTORYCARDLINE02;User Id=factreread;Password=<factreread password>;MultipleActiveResultSets=true;Encrypt=False;TrustServerCertificate=True"
setx /M ConnectionStrings__SharedDataConnection "Server=10.130.1.73;Database=master;User Id=factreread;Password=<factreread password>;MultipleActiveResultSets=true;Encrypt=False;TrustServerCertificate=True"
setx /M ConnectionStrings__QHoldConnection "Server=10.130.1.73;Database=RE_Vallam_J1EA2_QHold_PDI_DB;User Id=factreread;Password=<factreread password>;MultipleActiveResultSets=true;Encrypt=False;TrustServerCertificate=True"
setx /M ConnectionStrings__CylinderHeadLeakConnection "Server=10.130.1.73;Database=RE_Vallam_J1EA2_SA_PTL_IPV_NR_DB;User Id=factreread;Password=<factreread password>;MultipleActiveResultSets=true;Encrypt=False;TrustServerCertificate=True"
setx /M ConnectionStrings__ReworkEA01Connection "Server=10.130.1.73;Database=RE_Vallam_J1EA1_Rework_DB;User Id=factreread;Password=<factreread password>;MultipleActiveResultSets=true;Encrypt=False;TrustServerCertificate=True"
setx /M ConnectionStrings__ReworkEA02Connection "Server=10.130.1.73;Database=RE_Vallam_J1EA2_Rework_DB;User Id=factreread;Password=<factreread password>;MultipleActiveResultSets=true;Encrypt=False;TrustServerCertificate=True"
setx /M ConnectionStrings__SummaryEA01Connection "Server=10.130.1.73;Database=REJILINE;User Id=factreread;Password=<factreread password>;MultipleActiveResultSets=true;Encrypt=False;TrustServerCertificate=True"
setx /M ConnectionStrings__SummaryEA02Connection "Server=10.130.1.73;Database=RE_Vallam_J1EA2_Mainline_DB;User Id=factreread;Password=<factreread password>;MultipleActiveResultSets=true;Encrypt=False;TrustServerCertificate=True"
setx /M ConnectionStrings__RejectionSummaryEA02Connection "Server=10.130.1.73;Database=RE_Vallam_J1EA2_Mainline_DB;User Id=factreread;Password=<factreread password>;MultipleActiveResultSets=true;Encrypt=False;TrustServerCertificate=True"
setx /M ConnectionStrings__SubAssemblyReportConnection "Server=10.130.1.73;Database=RE_Vallam_J1EA2_SA_PTL_IPV_DB;User Id=factreread;Password=<factreread password>;MultipleActiveResultSets=true;Encrypt=False;TrustServerCertificate=True"
setx /M ConnectionStrings__EngineStationConnection "Server=10.130.1.73;Database=FACTREPRDETL;User Id=factreread;Password=<factreread password>;MultipleActiveResultSets=true;Encrypt=False;TrustServerCertificate=True"

iisreset
```

IIS picks up new system variables only after `iisreset` (or a reboot). Run it again after changing any variable.

If a connection string is added to `appsettings.json` later, add a matching `ConnectionStrings__<Name>` line here and set it on the server.

### 2. Remove the passwords from the server's `appsettings.json`

Keep every key and remove only the passwords:
- **Connection strings:** delete just the `Password=...;` part of each string, e.g.
  `"SharedDataConnection": "Server=10.130.1.73;Database=master;User Id=factreread;MultipleActiveResultSets=true;Encrypt=False;TrustServerCertificate=True"`
- **Kepware:** `"Password": ""`. Keep `"UserName": "OPCUser"` and `"UseSecurity": true`.
- **`App:WritesEnabled`:** `false`. The environment variable switches it on, on the logging server only.

The environment variables replace these values, so the file is never used for logins. If a variable is missing, the app fails with a clear "Login failed for user 'factreread'" error instead of quietly using a password from the file.

### 3. Trust the server in Kepware (first start only)

1. Start the site. The first Kepware connection is refused.
2. In Kepware's **OPC UA Configuration Manager → Trusted Clients**, the certificate `ControlTower` (`DC=<server name>`) appears. Trust it.
3. Click **Reinitialize** in the Kepware tray menu, then recycle the application pool.
4. Check the header: it shows **Kepware OK**, and **Logging ON** on the logging server.

Keep the server's `pki` folder on every redeploy (section C), or the new certificate has to be trusted again.

