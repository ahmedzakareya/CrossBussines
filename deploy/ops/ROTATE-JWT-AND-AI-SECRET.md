# Rotate the mobile signing key and the AI shared secret (GAPS §21 0.12)

For: the TARGET tab, acting on the live server only on the owner's own word typed there.
Prepared 2026-12-20 by the Primary tab. Nothing here has been run.

## Why

`CrossBuy/appsettings.Production.json` has been tracked in the public repository since 5b60f4f2 (2026-07-30). It holds two
real values (not placeholders):

| Key | Length | SHA-256 prefix | Used by |
|---|---|---|---|
| `Jwt:Key` | 63 | `ff8771ec44` | signs and checks the mobile app's sign-in tokens (`TokenService`, `Program.cs` AddJwtBearer) |
| `AiService:Secret` | 44 | `9767da9fa6` | the `X-AI-Secret` header the app sends to the AI service; the service compares it with `AI_SHARED_SECRET` |

If live reads either value from that file, anyone who reads the repository can mint a mobile token for any user id. Removing
the values from the file does not help: they stay in git history. They must be replaced on the server.

Effects of the change:
- every mobile app user is signed out once and signs in again (web sign-in uses a cookie and is not affected);
- the AI assistant stops answering until both sides carry the same new secret.

Never print a secret value in a log, a report or a chat. Compare by SHA-256 prefix only.

## Step 0 — read only: where does live get each value?

On the live server:
1. Find the site's folder and its app pool (IIS Manager, or `%windir%\system32\inetsrv\appcmd list app`).
2. Look for each value in this order, the same order ASP.NET Core reads them (a later source wins):
   - `appsettings.json`, then `appsettings.Production.json` in the site folder;
   - environment variables `Jwt__Key` and `AiService__Secret`: the machine level (`[Environment]::GetEnvironmentVariable('Jwt__Key','Machine')`),
     the app pool (`appcmd list apppool "<pool>" /config` → `environmentVariables`) and `<environmentVariables>` in the site's `web.config`.
3. For the value that wins, print only its SHA-256 prefix:
   `$v='<value>'; ([BitConverter]::ToString([Security.Cryptography.SHA256]::Create().ComputeHash([Text.Encoding]::UTF8.GetBytes($v))) -replace '-','').Substring(0,10).ToLower()`
4. Report to the owner: for each key, the source that wins and whether its prefix equals the one in the table above.
   - Equal → live uses the leaked value: do steps 1-4.
   - Different → live is not exposed through this file; still do steps 1-4 at a quiet hour (the owner decides when), so the
     repository can lose the values for good.
5. Is the AI service (crossbuy_ai, `AI_SHARED_SECRET`) running on live? Note where its environment is set (service
   definition, `.env`, NSSM, scheduled task). If it does not run on live, step 2 sets only the app side.

## Step 1 — make two new values (on the server, never in the chat)

```powershell
$b = New-Object byte[] 64; [Security.Cryptography.RandomNumberGenerator]::Create().GetBytes($b); $jwt = [Convert]::ToBase64String($b)
$c = New-Object byte[] 48; [Security.Cryptography.RandomNumberGenerator]::Create().GetBytes($c); $ai  = [Convert]::ToBase64String($c)
```

## Step 2 — set them on the app pool (survives a redeploy; web.config may be overwritten by a publish)

```powershell
$pool = '<pool>'
& "$env:windir\system32\inetsrv\appcmd.exe" set config -section:system.applicationHost/applicationPools /+"[name='$pool'].environmentVariables.[name='Jwt__Key',value='$jwt']" /commit:apphost
& "$env:windir\system32\inetsrv\appcmd.exe" set config -section:system.applicationHost/applicationPools /+"[name='$pool'].environmentVariables.[name='AiService__Secret',value='$ai']" /commit:apphost
```
If an entry with that name already exists, replace it (`/-` then `/+`) rather than adding a second one.
If the AI service runs on live, set its `AI_SHARED_SECRET` to the same `$ai` in the place found in step 0.5.

## Step 3 — restart and check

1. Recycle the app pool (`appcmd recycle apppool "<pool>"`); restart the AI service if it was changed.
2. Checks:
   - `/Account/Login` answers 200, and a web sign-in works;
   - a mobile sign-in (`POST /api/auth/login` or the app) returns a new token, and that token reads data;
   - a token issued BEFORE the change now answers 401;
   - the AI assistant answers a question (if the AI service runs on live);
   - the winning source of each key is now the app pool, and its SHA-256 prefix differs from the table.
3. Report the results to the owner (prefixes only).

## Rollback

Remove the two app-pool entries (`/-"[name='$pool'].environmentVariables.[name='Jwt__Key']"` and the same for
`AiService__Secret`) and recycle: the app falls back to the file values. Use only if sign-in breaks; the old values stay exposed.

## Step 4 — after TARGET confirms (Primary tab, in code; not before)

- Replace both values in `appsettings.Production.json` with placeholders.
- Add a Production start-up guard: refuse to start when `Jwt:Key` is missing, shorter than 32 bytes, or a placeholder (the AI
  side already fails closed on an unusable secret, `AiEgressPolicy.IsUsableSecret`).
- This code must not reach live before step 2 is done, or the app will refuse to start there.
