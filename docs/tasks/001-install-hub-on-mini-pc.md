---
id: 001
title: Install the hub on the mini PC
status: pronta
priority: alta
type: feature
area: Hub
created: 2026-12-29
updated: 2026-12-30
---

## Objectivo
The hub runs permanently on a dedicated mini PC and opens over HTTPS from the PCs and the phone of the user.

## Porquê
The hub has to be on even when the work PCs are off. The PWA, the notifications and the runner pairing all require HTTPS.

## Âmbito
- Inclui: installing with `deploy/hub/`, HTTPS through Tailscale, corrections of what fails.
- Não inclui: the runner installer (`deploy/runner/`); public access from the internet.

## Onde mexer
- `deploy/hub/` (`Dockerfile`, `compose.yaml`, `deploy.sh`, `restore.sh`, `README.md`).

## Abordagem sugerida
1. The user follows `deploy/hub/README.md` on the mini PC, which already has Docker.
2. Another web server uses ports 80 and 443 there: do not touch it, and publish the hub with `tailscale serve --https=8443`.
3. Create the account, pair the first PC and run the checks below.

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
- The hub runs in Docker with the network of the machine, because it trusts only a proxy on `127.0.0.1`. Tested on Ubuntu in WSL 2, without the real Tailscale.
- Installing Tailscale, its login and the account of the hub are done by the user.
- A connection behind CGNAT is not a problem, because every connection is outbound.
- The data protection keys are not encrypted at rest: the data folder and the backups are readable only by their owner.
