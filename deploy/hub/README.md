# Hub installation

Runs the hub on a Linux machine with Docker, reachable only inside a private Tailscale network.

## Before installing

- Linux with Git, Docker Engine and Docker Compose, and a user that can run `docker` without `sudo`. Docker Desktop is not suitable: the hub uses the network of the machine.
- A Tailscale account, and Tailscale on this machine, on the PCs and on the phone.
- An authenticator application on the phone.

## Install

```bash
git clone https://github.com/rubenfpinto/orchestrator-hub.git
cd orchestrator-hub
./deploy/hub/deploy.sh
```

At the end it shows the **setup code**, needed to create the account. The code changes each time the hub starts, until the account exists; to see the current one, use the last line of:

```bash
docker logs orchestrator-hub-hub-1 2>&1 | grep "Setup code"
```

The hub listens on `127.0.0.1:4320` and starts with the machine. Nothing else can reach it before the next step.

### HTTPS with Tailscale

```bash
sudo tailscale serve --bg --https=443 http://127.0.0.1:4320
tailscale serve status
```

- If another web server already uses port 443, choose another port, for example `--https=8443`. The address then ends in `:8443`.
- The first time, Tailscale asks to enable HTTPS certificates, with a link to open in the browser. The name of the machine is then recorded in a public list of certificates (Certificate Transparency).
- Do **not** use `tailscale funnel`: it would open the hub to the internet.

Open the address shown by `tailscale serve status` on a device with Tailscale, create the account and choose **Add PC**. Each PC uses the [runner installer](../runner/README.md).

### Options

Optional file `deploy/hub/.env`, which is not in git. Run `deploy.sh` again after changing it.

```
# Contact sent to the push services. Set it for notifications on iPhone.
HUB_PUSH_SUBJECT=mailto:<your e-mail>
# Another port, if 4320 is in use.
HUB_PORT=4320
```

## Update

```bash
git pull
./deploy/hub/deploy.sh
```

It builds the new version, stops the hub, backs up the data to `deploy/hub/backups` (the last 5 are kept) and starts the hub. The account and the PCs are kept, and the PCs reconnect by themselves. Agents keep working meanwhile.

## Restore a backup

```bash
./deploy/hub/restore.sh deploy/hub/backups/<file>
```

The current data is replaced. The backups contain the account, the keys of the sessions and the notifications: keep them private.

## Uninstall

```bash
sudo tailscale serve --https=443 off
docker compose -f deploy/hub/compose.yaml down
```

The data stays in the Docker volume `orchestrator-hub-data`. `docker volume rm orchestrator-hub-data` deletes it for good.
