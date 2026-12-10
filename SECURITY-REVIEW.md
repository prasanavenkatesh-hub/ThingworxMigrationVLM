# Security review - open items (parked)

Status: **parked**. Written 2026-12-07 after all live dashboards moved from Kepware MQTT to Kepware OPC UA.
Nothing here is implemented yet. Work through it when the developer asks; confirm each step with them first.
Rule from the developer: no part of the code may leave the application vulnerable.

## Current state (what is already safe)

- **No request text reaches Kepware.** OPC UA node ids are built only from `appsettings.json` (`<Module>:Tags`, `GasLeak:ValveCommands`). The valve endpoint accepts only `lot1` / `lot2`. The written value comes from config and is converted to the tag's data type (`KepwareOpcUaConnection.WriteAsync`).
- **Kepware is read-only apart from one feature.** The only OPC UA write is the Gas Leak Lot 1 / Lot 2 valve button; its tag ids are empty today, so it answers 503 "not configured".
- **View-only mode.** `App:WritesEnabled` (false in the repo) blocks every database write (19 guarded write methods) and every POST / PUT / PATCH / DELETE to `/api` with 403 (`AppWriteModeMiddleware`).
- **SQL.** Report and module queries use parameters; column names come from whitelists.
- **OPC UA certificate.** The app's own certificate and private key are created in `pki/`, which is git-ignored.
- **No Kepware password stored.** The Kepware login is anonymous today, so no Kepware credential is stored.

## Open items

### A. Kepware OPC UA connection (new 2026-12-07; `Modules/Shared/KepwareOpcUaConnection.cs`, `KepwareOpcUa` section)

| # | Issue | Risk | Fix |
|---|---|---|---|
| A1 | The connection to Kepware is unencrypted: `UseSecurity: false`, the "None" endpoint | Anyone on the network can read the values or inject fake ones; the data's origin can't be proven | `UseSecurity: true` (Basic256Sha256 Sign & Encrypt, which Kepware already offers); Kepware trusts the app certificate in `pki/own`, and we put Kepware's certificate in `pki/trusted` |
| A2 | Anonymous login to Kepware | Kepware can't tell our app from any other client; if anonymous users can write, anyone can write | A dedicated Kepware user: read-only on every tag, write only on the 2 valve command tags. The password comes from an environment variable (`KepwareOpcUa__Password`), not `appsettings.json` |
| A3 | `AutoAcceptServerCertificate: true` | Once A1 is on, this would trust any server certificate (man-in-the-middle) | Set it to `false` and trust only Kepware's own certificate. Test the connection before leaving it on |
| A4 | The OPC UA package pulls in `System.Security.Cryptography.Pkcs` 9.0.13 (build warnings NU1902 moderate / NU1903 high) | A known-vulnerable dependency | Pin a patched version in `ControlTower.csproj` (check with `dotnet list package --vulnerable --include-transitive`), then build and retest the OPC UA connection |
| A5 | Valve errors send internal details to the browser: tag id, Kepware status, exception text (`GasLeakOpcUaFeed.SendValveCommandAsync` → `GasLeakController` 503) | Minor information leak | Send a generic message to the browser and keep the details in the server log |
| A6 | Port 49320 is reachable from the whole network | A wider attack surface | Optional: a firewall rule so only the app server can reach Kepware OPC UA. The Kepware admin could also disable the None endpoint if no other client needs it |

**Needed from the Kepware administrator:**
1. The app user and its permissions (A2).
2. Certificate trust in both directions (A1, A3).
3. The valve command tag ids and their data type (text `OPEN` / `CLOSE`, or a boolean).
4. Whether the None endpoint and anonymous access can be disabled (A6).

### B. Application (older issues, not from the OPC UA change; outside the Kepware module, so change them only with the developer's go-ahead)

| # | Issue | Risk | Fix (proposal) |
|---|---|---|---|
| B1 | **The API has no authentication.** The login is checked only in the browser: `wwwroot/login.html` holds the username / password (`1234`) in its JavaScript and sets `sessionStorage.isLoggedIn`; the server never checks it | Anyone who can reach the server can call every API. Once writes are on and the valve tags are set, one HTTP request could open or close an LPG valve, snooze alerts or edit Part Parameter Config | Server-side login (e.g. cookie authentication against AD / a user table), at least `[Authorize]` on every write endpoint, ideally on every `/api` endpoint; take the password out of the page. **Must be done before any machine runs with writes on and valve tags set** |
| B2 | CORS `AllowAll` (`Program.cs`: any origin, any method, any header) | Any web page a plant user opens can send requests to the app | Allow only the app's own address(es), from config |
| B3 | Database passwords (`factreread`, `Test`) are plain text in `appsettings.json` and in git | Anyone with the config file or the repo has the database logins | Environment variables / user-secrets / a protected config on the server; remove `Test` from the repo (new work never uses it) |
| B4 | The `http` profile is used (port 5059); HTTPS is not enforced | Logins and data travel unencrypted | Use HTTPS in production (`UseHttpsRedirection`, a certificate on the server) |
| B5 | Swagger UI | It lists every endpoint | Already shown only in Development. Make sure production runs with `ASPNETCORE_ENVIRONMENT=Production` |
| B6 | A release package is committed to git: `Publish/ControlTowerVallam_20261203.zip` (130 MB, 621 files). Its `appsettings.json` contains the database passwords in 11 connection strings. It predates the OPC UA change (it still contains `MQTTnet.dll`) | Anyone with repo access gets the passwords; it also bloats the repo | Add `Publish/` to `.gitignore`; keep release packages outside the repo (see `DEPLOYMENT.md`); remove the zip from git (`git rm --cached`; earlier commits still contain it, so change the passwords as in B3) |

## Suggested order
1. A4 and A5 (code only, no plant input).
2. A1–A3 once the Kepware admin has given us the user and the certificates.
3. B1 and B2 before writes are enabled on the logging machine or valve tags are configured.
4. B3, B4 and B6 before production.
5. A6 when convenient.
