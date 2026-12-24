# How to upgrade Flare and roll back

Move a Flare instance to a newer version, with a backup that lets you go back. The commands are for a Docker Compose instance made by [`install.sh`](run-standalone.md#zero-prerequisite-quick-install) or the [`flare` CLI](run-with-cli.md). For Kubernetes and cluster mode, see [Other deployments](#other-deployments).

An upgrade changes the database schema by itself, and there is no command that changes it back. **To roll back completely, you need a backup from before the upgrade.** Older versions often run on upgraded data too, but not without loss: check the [version notes](#version-notes).

## Before you upgrade

1. Read the [release notes](https://github.com/aminparsa18/Flare.Net/releases) and the [version notes](#version-notes) for every version you pass.
2. Note the version you run now. You need it to roll back:

   ```sh
   docker ps --format '{{.Image}}' | grep flare-api
   ```

   If that prints `latest`, the dashboard and `GET /api/version` show the actual version.
3. Note the ClickHouse version you run now:

   ```sh
   cd ~/.flare
   docker compose exec clickhouse clickhouse-server --version
   ```

   If it's **newer than 26.8**, [keep that version](#keep-your-clickhouse-version) before you upgrade.

## Back up

All three data volumes belong together, so stop Flare and copy them all:

| Volume | Holds |
|---|---|
| `clickhouse-data` | Telemetry, dashboards, alert rules, notification channels |
| `identity-data` | Accounts, projects, ingest keys, sign-in settings |
| `redis-data` | Telemetry not yet written to ClickHouse, and **the keys that decrypt stored credentials** |

Without `redis-data`, a restored instance can't read its webhook URLs, bot tokens or SSO client secrets.

```sh
cd ~/.flare
docker compose stop
mkdir -p ~/flare-backup
for v in clickhouse-data redis-data identity-data; do
  docker run --rm -v "flare_$v:/data:ro" -v ~/flare-backup:/backup alpine \
    tar -czf "/backup/$v.tar.gz" -C /data .
done
cp -R ~/.flare ~/flare-backup/stack
```

`flare_` is the Compose project name. A named CLI instance has its files in `~/.flare/instances/<name>` and uses `flare-<name>_`. `docker volume ls` shows the names on your machine.

Flare receives nothing while it's stopped. Exporters that retry deliver what they still hold once it's back; the rest is lost. The backup contains passwords and credentials, so store it like a secret.

## Upgrade

**With `install.sh`**, run it again with the version you want:

```sh
curl -fsSL https://raw.githubusercontent.com/aminparsa18/Flare.Net/main/scripts/install.sh | FLARE_IMAGE_TAG=0.7.0 bash
```

It replaces `docker-compose.yml` and the `db` folder, and keeps `.env`, `docker-compose.override.yml` and your data.

**With the CLI:**

```sh
flare update --tag 0.7.0
```

This also starts the stack again.

The CLI never replaces an existing instance's `docker-compose.yml`, so changes to that file in newer CLI versions don't reach it.

Schema changes run during startup. On a large instance the first start can take longer than usual.

## Check the upgrade

1. `docker compose ps` shows `ingest` and `api` as healthy. `clickhouse-migrate` isn't listed: it runs once and exits. If it failed, `docker compose logs clickhouse-migrate` says why.
2. You can sign in, and logs from before the upgrade are there.
3. New telemetry arrives.
4. A test notification sent from a notification channel arrives. This proves that stored credentials can be read.

Keep the backup until you're sure you won't go back.

## Roll back by restoring the backup

This returns everything to the moment of the backup. **Telemetry and changes from after it are lost.**

```sh
cd ~/.flare
docker compose down --remove-orphans
for v in clickhouse-data redis-data identity-data; do
  docker run --rm -v "flare_$v:/data" -v ~/flare-backup:/backup:ro alpine \
    sh -c "find /data -mindepth 1 -delete && tar -xzf /backup/$v.tar.gz -C /data"
done
cp ~/flare-backup/stack/docker-compose.yml ~/flare-backup/stack/.env .
rm -rf db && cp -R ~/flare-backup/stack/db .
FLARE_IMAGE_TAG=0.6.0 docker compose up -d
```

Use the version you noted before the upgrade. Give it on every later `docker compose up` too, or add `FLARE_IMAGE_TAG=0.6.0` to `.env`: `install.sh` doesn't store it, and without it Compose uses `latest`. Don't use `docker compose down -v`, which deletes the volumes.

## Roll back in place

This runs the old version on the upgraded data, so you keep telemetry from after the upgrade. It works only as far as the [version notes](#version-notes) say. Make a second backup first.

- **`install.sh`:** run it with the old version, for example `FLARE_IMAGE_TAG=0.7.0`. For a version older than 0.7.0 it also fetches that version's own Compose file.
- **CLI:** `flare update --tag 0.7.0`. An instance created by CLI 0.1.12 or later can't go below 0.7.0.

The schema stays at the newer version. The next upgrade continues from there.

## Version notes

Each row was tested by upgrading a running instance and rolling it back both ways.

| Upgrade | What changes | Rolling back in place |
|---|---|---|
| 0.6.0 to 0.7.0 | Everyone is signed out once. Stored credentials get encrypted. The Compose file pins ClickHouse to 26.8, where 0.6.0 used `latest`. | **Loses stored credentials.** Telemetry, accounts and projects are kept, but 0.6.0 can't read encrypted webhook URLs, tokens and SSO secrets, so notifications and SSO fail until you enter them again. Restore the backup instead. |
| 0.7.0 to the next release (tested before its release) | Adds SSO group mappings. Entra App Roles and an OpenID Connect `roles` claim now set the role of new accounts, as documented; before, new accounts always got the default role. | Works. 0.7.0 ignores the mappings, and project memberships they created stay until you remove them. |

## Keep your ClickHouse version

Flare's files up to 0.6.0 used `clickhouse/clickhouse-server:latest`; later ones pin the 26.8 LTS line. If you already run a newer version, upgrading Flare would move ClickHouse **back** to 26.8. ClickHouse doesn't support that, and it may fail to open data that a newer version wrote.

Create `~/.flare/docker-compose.override.yml` with the version you run, first two numbers only:

```yaml
services:
  clickhouse:
    image: clickhouse/clickhouse-server:26.11
```

Compose reads this file automatically with `install.sh`'s stack. The CLI doesn't, but it never changes an existing instance's `docker-compose.yml` either; edit the image there if it says `latest`.

## Other deployments

The rules are the same: back up all the stores together while Flare is stopped, and restore them together. The tests behind the version notes cover the Compose stack only, so try the upgrade and the rollback on a copy first.

- **Helm:** back up the volumes of the ClickHouse, Redis and (if used) Postgres StatefulSets and the identity volume, for example with volume snapshots, plus the release's Secret, which holds the generated passwords. Upgrade as in [Deploy with Helm](deploy-with-helm.md#upgrade). `helm rollback` is a rollback in place: it restores the old images and settings, not the data.
- **Cluster mode:** back up every ClickHouse and Keeper volume, Redis and Postgres.
- **Identity in Postgres:** back up that database with `pg_dump` at the same time as the volumes.
