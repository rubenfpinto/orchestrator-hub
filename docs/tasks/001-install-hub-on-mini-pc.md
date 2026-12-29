---
id: 001
title: Install the hub on the mini PC
status: bloqueada
priority: alta
type: feature
area: Hub
created: 2026-12-29
updated: 2026-12-29
---

## Objectivo
The hub runs permanently on a dedicated mini PC and opens over HTTPS from the PCs and the phone of the user.

## Porquê
The hub has to be on even when the work PCs are off. The PWA, the notifications and the runner pairing all require HTTPS.

## Âmbito
- Inclui: publishing the hub, automatic start, HTTPS through Tailscale, backup of the data folder, installation guide.
- Não inclui: the runner installer (task 004); public access from the internet.

## Onde mexer
- `server/Orchestrator.Hub/appsettings.json` (`Urls`, section `Hub`).
- `server/Orchestrator.Hub/HubApp.cs`: `ContentRootPath` is the application folder and `DataDir` is relative to it.
- New folder for the installation scripts, for example `deploy/hub/`.

## Abordagem sugerida
1. Build the interface first (`npm install` and `npm run build` in `web/`), then `dotnet publish server/Orchestrator.Hub -c Release`. Without the first step the hub has no pages.
2. Set `Hub:DataDir` to an absolute folder outside the application folder, so that an update never replaces it.
3. Run it as a service with a dedicated low-privilege account: systemd on Linux; on Windows add `Microsoft.Extensions.Hosting.WindowsServices`.
4. Install Tailscale on the mini PC, the work PCs and the phone. Publish the hub inside the private network with `tailscale serve`, pointing to `http://127.0.0.1:4320`. Do not use Funnel. Check the current Tailscale documentation for the exact command and for enabling HTTPS certificates.
5. Set `Hub:PushSubject` to a `mailto:` or `https:` contact chosen by the user (Apple rejects invalid values). It must not be committed.
6. Create the account with the setup code from the service log. A new code is generated at every start until the account exists.
7. Write an install script and an update script (stop, back up the data folder, replace the files, start). Migrations run at start.

## Critérios de aceitação
- [ ] The hub starts by itself after the mini PC restarts.
- [ ] The page opens over HTTPS on a PC and on a phone inside the private network, and not outside it.
- [ ] After an update the account, teams and notification subscriptions are still there.
- [ ] The guide allows a repeat installation without other help.

## Como verificar
- `GET /api/health` answers `{"status":"ok"}`.
- Restart the mini PC and open the page.
- Run the update script twice and confirm that the login still works.

## Dependências / riscos / perguntas em aberto
- **Blocked:** the operating system of the mini PC is unknown. Ask the user. The code is meant to run on Linux and Windows, but the hub has only been run on Windows.
- Ask the user to confirm Tailscale; it was recommended but not explicitly confirmed. The home connection uses CGNAT, which is not a problem because every connection is outbound.
- On Linux the data protection keys in `data/keys` are not encrypted at rest: restrict the folder permissions.
