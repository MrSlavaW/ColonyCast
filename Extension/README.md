# ColonyCast — Twitch extension front-end

Static pages served by the EBS during local development (same origin):
- `panel.html` — viewer panel (poll display / store land here)
- `config.html` — broadcaster setup shown during installation (mod pairing secret lands here)
- `live.html` — broadcaster live config (poll creation lands here)
- `assets/extension.js` — Extension Helper auth + EBS calls (`/twitch/whoami`)

## Local test on your own channel

Prereqs: extension draft in the Twitch Developer Console (status "Local test"),
.NET 10 SDK. The dev HTTPS certificate for `localhost` must be trusted once:

```powershell
& "$env:LOCALAPPDATA\Microsoft\dotnet\dotnet.exe" dev-certs https --trust
```

1. In the dev console, open the extension version → **Asset Hosting** tab:
   - Testing Base URI: `https://localhost:8443/` (8080 is taken by Steam on this machine)
   - Panel path: `panel.html`, Configuration path: `config.html`, Live Config path: `live.html`
2. Get the shared secret: open the extension's **Settings** page in the dev console
   (not a version page) → left panel **Secret Keys** → copy the active **Key**
   (or **Create New Secret** and copy the generated base64 key; note its activation
   timestamp — JWTs are signed with it only after it becomes active).
   The 30-char id in the console URL is the Client ID, not the secret.
   Never commit the secret; set it only in your shell:
   ```powershell
   $env:COLONYCAST_TWITCH_EXT_SECRET = '<paste secret here>'
   ```
3. Run the EBS (serves this folder + API):
   ```powershell
   & "$env:LOCALAPPDATA\Microsoft\dotnet\dotnet.exe" run --project Server\ColonyCast.Server --urls https://localhost:8443
   ```
4. On the extension **Status** page click "Install and use on Twitch"
   (Install Extension on your channel). The panel appears under the player even offline.
5. Expected: panel shows "Connected to ColonyCast backend (role: broadcaster)" and the
   `/twitch/whoami` claims JSON. If it shows a 401/503, check the secret env var and server log.

Config in the mod: Server URL `https://localhost:8443/`, secret `dev-secret-change-me`
(env `COLONYCAST_MOD_SECRET` on the server side).
