# ColonyCast ops (Oracle micro instance)

Two instances of the same binary:

| Instance | Path | Bind | DB | Dev mode |
|---|---|---|---|---|
| Production (`colonyserver` + `caddy-colony`) | `/opt/colonyserver` | Caddy TLS `:8443` → `127.0.0.1:18080` | `/opt/colonyserver/colonycast.db` | off |
| Dev harness (`colonyserver-dev`) | `/opt/colonyserver-dev` | `127.0.0.1:18081` only | `/opt/colonyserver-dev/colonycast.db` | **on** |

The dev instance is reachable only through an SSH tunnel from the developer PC:

```powershell
ssh -i D:\AI\Oracle\slava\id_rsa -N -L 18443:127.0.0.1:18081 ubuntu@<server-ip>
# then open http://localhost:18443/test.html
```

Never set `COLONYCAST_DEV_MODE=true` on the production instance: it enables
public JWT minting (`/dev/twitch-token`).

## Deploy/update

```powershell
# publish linux-x64 self-contained, tar it, scp to server, extract over the
target dir (keeps existing .env and *.db), restart the unit.
dotnet publish Server\ColonyCast.Server\ColonyCast.Server.csproj -c Release -r linux-x64 --self-contained true -o <stage>
# copy Extension/ into <stage>, tar, scp, on server:
sudo systemctl stop colonyserver-dev
sudo tar xzf <tar> -C /opt/colonyserver-dev
sudo systemctl start colonyserver-dev
```

Firewall requirements:

- OCI Security List: ingress TCP 8443 (Caddy TLS) and 80 (ACME HTTP-01) — done via `../Oracle/slava/add_port_oci.py`.
- Host iptables: ACCEPT 8443 + 80 inserted before the default REJECT, saved with `netfilter-persistent save`.

Production hostname currently: `92-5-239-0.sslip.io:8443` (sslip.io name encoding the
public IP, Let's Encrypt via Caddy). A bought domain later only changes DNS + Caddyfile.
