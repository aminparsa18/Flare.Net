# ADR-0289: The Resources page proxy allows only Flare.Api's two requests

Status: Accepted

Date: 2026-12-24

Supersedes: the proxy choice and its `CONTAINERS=1`/`POST=0` scoping in
[ADR-0005](0005-docker-socket-proxy-for-resources-page.md). The rest of ADR-0005 stands: Flare.Api never
mounts the Docker socket, and the page stays off unless the operator turns it on twice.

## Context

ADR-0005 put [`tecnativa/docker-socket-proxy`](https://github.com/Tecnativa/docker-socket-proxy)
between Flare.Api and `/var/run/docker.sock`, with `CONTAINERS=1` and `POST=0`. That scoping is
coarser than ADR-0005 says. `CONTAINERS=1` allows every GET under `/containers`, so through the proxy
anyone can read:

- `GET /containers/{id}/logs`: the output of every container on the host, Flare's or not.
- `GET /containers/{id}/archive`: any file in any container's filesystem.
- `GET /containers/{id}/export`: a container's whole filesystem as a tarball.
- `GET /containers/{id}/json`: every container's environment, secrets included. Flare.Api needs this
  one, but only for its own containers.

And the proxy answered anything that could reach it on the default Compose network, which every
service in the stack shares.

Flare.Api's `DockerEngineClient` makes exactly two requests: `GET /containers/json` and
`GET /containers/{id}/json`.

[`wollomatic/socket-proxy`](https://github.com/wollomatic/socket-proxy) takes an allowlist of
regular expressions per HTTP method, matched against the whole path, and a list of client hosts it
answers. CommunityToolkit/Aspire#2610 (`WithResourceGraph` in
`CommunityToolkit.Aspire.Hosting.Flare`) already uses it, so this repo's install paths would
otherwise lock the proxy down less than the Aspire integration does.

## Decision

Every `docker-proxy` service (`docker-compose.yml`, `docker-compose.install.yml`,
`src/Flare.Cli/Templates/docker-compose.flare.yml`) and the deprecated `Flare.Hosting.Aspire`'s
`enableResourceGraph` sidecar run `wollomatic/socket-proxy:1.14.0`, with the same settings as
CommunityToolkit/Aspire#2610:

- `SP_ALLOW_GET=(/v[0-9.]+)?/containers/(json|[a-f0-9]{12,64}/json)`: the two requests above, with
  or without an API version prefix. Every other path and every other method gets `403`/`405`.
- `SP_ALLOWFROM=<api service name>`: only Flare.Api may connect. The proxy resolves the name on every
  request, so start order doesn't matter.
- `SP_LISTENIP=0.0.0.0`: the image listens on loopback by default.
- `user: "0:0"`: the image runs as `nobody`, but the socket admits only root and the host's
  `docker` group, whose id differs between hosts.
- The socket is mounted read-only, and no host port is published.
- In Compose, the proxy's only network is an `internal: true` network that only `api` also joins.
  No other container can reach it even before `SP_ALLOWFROM` applies, and it has no route out.

In the Compose files the image is pinned by tag and digest
(`sha256:fead157c…`, the multi-arch index); bumping it is a deliberate edit. `Flare.Hosting.Aspire`
pins the tag only, as CommunityToolkit/Aspire#2610 does. That package gets no new releases (ADR-0281),
so this change there only reaches `examples/ExampleApp.AppHost`, and under `aspire run` the proxy sits
on Aspire's shared container network: `SP_ALLOWFROM` is what keeps other containers out there.

## Alternatives considered

- **Keep tecnativa and narrow it.** Its switches are per endpoint group (`CONTAINERS`, `IMAGES`, …),
  so the narrowest setting that still allows `/containers/json` also allows `/logs`, `/archive` and
  `/export`. Narrowing it needs a custom HAProxy config, which means maintaining our own image.
- **An internal network alone, with tecnativa.** It stops other containers reaching the proxy, but
  Flare.Api, the network-facing service, could still read every container's logs and files if it
  were compromised.
- **Have Flare.Api read the Docker socket itself, filtering in code.** Rejected in ADR-0005: the
  socket is root on the host, and a network-facing service must not hold it.

## Consequences

- A compromised Flare.Api can list containers and read their inspect output (environment
  included), and nothing else. That is still every container on the host, not just Flare's:
  Docker's API has no per-container filtering a proxy can apply to `/containers/{id}/json`.
- The proxy process itself still holds the full socket; a malicious image is the remaining risk,
  hence the digest pin.
- A new Docker call in `DockerEngineClient` gets `403` until its path is added to `SP_ALLOW_GET`
  in all four places, and in CommunityToolkit.Aspire.Hosting.Flare.
- `api` is on the internal `docker-proxy` network even when the `resource-graph` profile is off.
  The network is internal and has nothing else on it, so that gives `api` no new route.
- `docker-compose.cluster.yml` and `docker-compose.cluster.flare.yml` pass
  `FLARE_DOCKER_PROXY_URL` through but define no proxy service, as before.

## Related documentation

- `docs/how-to/deploy/run-standalone.md`: turning the page on with Docker Compose
- `docs/reference/aspire-hosting.md`: `enableResourceGraph`
- `docs-internal/threat-model.md`: boundary B7 and threat S10
- ADR-0006: the Kubernetes equivalent
