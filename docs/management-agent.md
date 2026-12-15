# Management agent

Hanys can restart a few of its own containers from the admin area. This document explains how that's done without giving the public-facing web app any power over Docker.

## The rule

**The web app never gets the Docker socket.** Access to `/var/run/docker.sock` is root on the host: whoever holds it can start a privileged container and read or change anything. The web app is internet-facing, so if it had the socket, any bug in it would be a full host compromise.

Instead, a separate, small service, **`Hanys.Agent`**, holds Docker access. It can do only what its own configuration lists, and it only listens to the web app.

```
 Internet ──► Cloudflare Tunnel ──► Hanys.Web ──(signed HTTP, private network)──► Hanys.Agent ──► Docker socket proxy ──► Docker
                                    (no Docker)                                   (allowlist)      (container API only)
```

## What the agent can do

| Endpoint | What it does |
| --- | --- |
| `GET /healthz` | Liveness for Docker's health check. Unauthenticated; answers `ok` and nothing else. |
| `GET /v1/containers` | Lists the **allowlisted** containers: state, health, start time and permitted operations. Containers that aren't on the list are never shown, even if they exist. |
| `POST /v1/containers/{name}/restart` | Restarts an allowlisted container that has the `Restart` operation. |

Everything else is `404`. There is no endpoint to start, stop, create, exec, pull images or read logs, and adding one means changing the agent's code.

### The allowlist

The agent's configuration is the security boundary. The web app can ask for anything; the agent decides.

```json
"Agent": {
  "Containers": {
    "hanys-prometheus":    { "Operations": [ "Inspect", "Restart" ] },
    "hanys-grafana":       { "Operations": [ "Inspect", "Restart" ] },
    "hanys-node-exporter": { "Operations": [ "Inspect", "Restart" ] },
    "hanys-postgres":      { "Operations": [ "Inspect" ] }
  }
}
```

- **Exact names only.** No wildcards, no ids, case-sensitive.
- Docker also resolves id prefixes. After asking Docker, the agent checks that the container it found really has that exact name, so an allowlisted string can't reach a different container.
- **Suggested policy:** allow `Restart` for things that are safe to bounce (monitoring). Keep the database at `Inspect`: restarting Postgres under load is a decision for a terminal, not a button. Don't list the agent itself.

### Guard rails on restarts

- **One at a time.** A second restart while one is running is refused (`409 busy`).
- **Cooldown per container** (default 2 minutes, `429` with `Retry-After`). A stuck button or a script can't turn into a restart loop.
- **Graceful stop:** Docker gets `RestartStopTimeoutSeconds` (default 10) before it kills the process.
- **Rate limit:** 30 requests a minute per client address, counted before the signature check, so guessing signatures is slow too.

## Authentication

Every request except `/healthz` is signed with **HMAC-SHA256** using a shared secret. The code is in `Hanys.Contracts/Agent/AgentProtocol.cs`, and both sides use it.

```
METHOD \n PATH \n QUERY \n UNIX-TIMESTAMP \n NONCE \n hex(SHA-256(BODY))
```

Sent as headers: `X-Hanys-Key` (key id), `X-Hanys-Timestamp`, `X-Hanys-Nonce` (128 random bits) and `X-Hanys-Signature` (base64).

| Attack | Why it fails |
| --- | --- |
| No or wrong secret | The signature doesn't verify; the comparison is constant-time. |
| Change the container, method, query or body of a captured request | Each is part of the signed text. |
| Replay a captured request | Its nonce has been seen. Nonces are kept for twice the allowed clock skew; older requests fail the timestamp check anyway. |
| Replay it later | The timestamp must be within ±60 s of the agent's clock. |
| Probe for other endpoints | Unsigned requests get the same `401` everywhere, so nothing is revealed. |

Every failure looks the same to the caller (`401 unauthorized`). The real reason (unknown key, bad signature, stale timestamp, replayed nonce) is only in the agent's log.

The path is signed exactly as sent (the raw request target), not as the server decodes it, so names with escaped characters verify correctly.

**Not covered by the signature:** responses aren't signed, and plain HTTP is not encrypted. Both are acceptable *only* because the traffic never leaves a private Docker network on one host, and no secret ever crosses it. If the agent is ever on another machine, put TLS in front of it.

### Keys

Generate one:

```bash
openssl rand -base64 32
```

- Agent: `Agent__Keys__hanys-web=<key>` (environment variable).
- Web app: `Management__Agent__KeyId=hanys-web`, `Management__Agent__Secret=<same key>`, `Management__Agent__BaseUrl=http://hanys-agent:8080`.

Keep keys out of the repo and out of `appsettings.json`. Use an `.env` file that isn't committed, or Docker secrets.

**Rotation without downtime:** add a second key to the agent, switch the web app to it, then remove the old one.

Both sides refuse to start with a key shorter than 32 bytes. The web app also refuses to start if the agent settings are only partly filled in. With none filled in, the feature is simply off.

## Logging

There are two records of every operation:

- **Agent log** (JSON to stdout): operation, container, key id, client address, outcome and duration, plus every rejected request with its reason.
- **Hanys audit log** (database, `/admin/audit`): `infra.container_restarted` or `infra.container_restart_failed`, with who clicked, which container and the outcome.

## Deployment (for the deployment phase)

Recommended Compose layout. Values are placeholders.

```yaml
services:
  docker-socket-proxy:
    image: tecnativa/docker-socket-proxy:<pinned version>
    environment:
      CONTAINERS: 1   # container endpoints only
      POST: 1         # allow POSTs (restart); images, exec, volumes, networks... stay off
    volumes:
      - /var/run/docker.sock:/var/run/docker.sock:ro
    networks: [agent-docker]

  hanys-agent:
    image: <registry>/hanys-agent:<version>
    environment:
      Agent__Keys__hanys-web: ${AGENT_KEY}
      Agent__Docker__Endpoint: http://docker-socket-proxy:2375
    networks: [agent-docker, agent-web]
    # No published ports. Read-only filesystem, no capabilities.
    read_only: true
    cap_drop: [ALL]
    security_opt: [no-new-privileges:true]

  hanys-web:
    environment:
      Management__Agent__BaseUrl: http://hanys-agent:8080
      Management__Agent__KeyId: hanys-web
      Management__Agent__Secret: ${AGENT_KEY}
    networks: [agent-web, default]

networks:
  agent-docker: { internal: true }
  agent-web: { internal: true }
```

- **The socket proxy** limits even a compromised agent to the container API. Note that with `POST: 1` the proxy still allows other container POSTs (create, kill...). The agent's allowlist is what narrows it to "restart these names".
- **Two internal networks:** the web app can reach the agent but not the proxy, and nothing in the agent setup is reachable from outside.
- **No published ports** on the agent or the proxy.

Built: `src/Hanys.Agent/Dockerfile`, and the `agent` and `docker-socket-proxy` services in `deploy/docker-compose.yml` (profile `management`, `tecnativa/docker-socket-proxy:v0.5.0`). That file is the source of truth; the layout above is the outline. The networks are named `agent` (web ↔ agent) and `docker-api` (agent ↔ proxy). The web app uses the key id `web`, and both sides read the secret from `HANYS_AGENT_KEY` in `deploy/.env`. With that variable empty, the web app leaves the feature off. The allowlist is set as `Agent__Containers__<name>__Operations__<n>` variables in the Compose file: the monitoring containers may be inspected and restarted, and `hanys-postgres` and `hanys-web` may only be inspected.

The proxy's `POST: 1` lets every POST under `/containers` through, including creating containers and exec sessions. The agent never calls those, but the proxy alone wouldn't stop them.
