# my blazor playground

A project tracker for small self-organizing teams, a shared house hunting notebook, and a handful of shared toys, in one Blazor app over PostgreSQL. It lives behind a Cloudflare quick tunnel on the same box as MyRestaurant.

- **Work** (`/work`, needs an account): projects with members and editors, a ranked backlog, sprints, a board, stories, tasks, bugs and epics, Markdown descriptions and comments with pasted screenshots and attachments stored in PostgreSQL, and a change history per item. Mobile first.
- **Homes** (`/homes`, no account): paste links from Zillow, Redfin, Realtor.com or anywhere, fill in details together (amounts per month, as Redfin shows them), comment, and see every earlier value in each home's history. Everything is stored in PostgreSQL and in each browser, which sync with each other (from nest).
- **Toys** (no account): board, postcard, canvas, slots, latency test and reader, shared live (from chaos). Everything they produce is stored in PostgreSQL and survives restarts.
- **Bridge** (`/bridge`, no account): a public relay where copies of an app that are never online together leave records for each other. It works for any app and does not look inside the records; Mesh Notes is the first. App developers and their coding assistants start at [docs/bridge](docs/bridge/README.md).
- **Accounts**: user name and password, with optional two-step sign in through any authenticator app (TOTP) and one-time recovery codes. No passkeys, because quick tunnel addresses change.
- **Roles**: the first administrator is created at `/setup` with a one-time code from the server log. Anyone can edit; only project editors (or home editors) and administrators can delete, deletions go to a trash, only administrators delete for good, and all of it is in the audit log.

## Run it on a server (no .NET SDK needed)

```
scripts/instance.sh up          # pull newer images, build, start, open a quick tunnel, print the URL and the setup code
scripts/instance.sh setup-code  # the code for /setup, until setup is done
scripts/instance.sh url         # the current tunnel URL
scripts/instance.sh homepage    # put that URL in the website field of the GitHub repository (optional, see below)
scripts/instance.sh schedule    # run 'up' after every boot and at 04:30 daily; 'unschedule' removes it
scripts/instance.sh status | logs [web|postgres|tunnel] [-f] | backup | restore <file> | down | reset --yes
```

Needs podman with podman-compose (or docker with compose). It uses `127.0.0.1:8090` and `127.0.0.1:5433`, compose project `myblazorplayground` and container `myblazorplayground-tunnel`, so it runs next to MyRestaurant. The first run writes `.env` with a random database password; keep it.

`up` checks the registries for newer `sdk:11.0`, `aspnet:11.0`, `postgres:19-alpine` and `cloudflared:latest` images. Unchanged images cost a manifest request each and keep the build cache. PostgreSQL and the site are recreated when an image, `compose.yaml` or `.env` changed, or when the site is running but `127.0.0.1:8090` does not answer for a minute; otherwise stopped containers are just started. The tunnel, and so the public URL, restarts only when cloudflared changed, it is not running, Cloudflare answers 530 or 502 for its URL, cloudflared reports no connection on `127.0.0.1:20290/ready`, or `--new-url` is given. `--no-pull` skips the check; a registry that cannot be reached is a warning, not a failure.

When `compose.yaml` names a newer PostgreSQL major version than the data, `up` moves the data first: it dumps to `backups/`, restores next to the old data, compares both completely and only then switches. If anything goes wrong the site keeps running on the old version and `up` exits 1. The site is offline while the data is copied, and it needs about twice the database's size in free space. The old data stays in the volume until `scripts/postgres-upgrade.sh drop-old --yes`. Details in [ADR 0010](docs/adr/0010-hosting.md).

Apps can find the site through the website field of a GitHub repository. This is optional: set `GITHUB_HOMEPAGE_REPO=owner/repo` in `.env`, on one machine only, and `up` tells you when that field is out of date. Add `GITHUB_HOMEPAGE_TOKEN` (fine-grained, that repository only, "Administration: write") and it updates the field itself. Without a token, or when GitHub is away, everything else works the same.

`status` checks the site locally and through the tunnel, and exits 1 when either fails; `up --no-build --no-pull` repairs it.

`schedule` keeps this going without you: a systemd user timer that brings the site back after a reboot and picks up image updates nightly. It deploys the checkout as it is and never runs `git pull`. It needs lingering (`sudo loginctl enable-linger $USER`) to run while you are logged out. Its units are user units, so inspect them with `systemctl --user` and `journalctl --user`. After pulling a change to `instance.sh`, `up` and `status` warn when the installed units are out of date; run `schedule` again to replace them.

## Develop

```
scripts/dev.sh                  # postgres in a container, dotnet watch on http://127.0.0.1:5090
scripts/test.sh [--no-db] [--no-js]
scripts/export.sh               # docs/llm/dump.txt
```

Everything persists to PostgreSQL: accounts, work, homes and the toys. `/read` serves `src/MyBlazorPlayground.Web/wwwroot/nytimes.txt`, which is part of the repository.

Requires the .NET 11 SDK, Node.js 22 or later for the JavaScript tests, and podman or docker for the database. The containers use stable .NET 11 and PostgreSQL 19.

## Layout

| Path | What |
| --- | --- |
| `src/MyBlazorPlayground.Domain` | Rules without I/O: rich text, passwords, access policy |
| `src/MyBlazorPlayground.Data` | PostgreSQL stores (Npgsql and Dapper) and SQL migrations |
| `src/MyBlazorPlayground.Web` | The site: `Work`, `Nest`, `Chaos`, `Bridge`, `Identity`, `Administration` |
| `tests/` | xUnit v3 (domain, data against PostgreSQL, web) and Vitest |
| `scripts/` | Instance, development, test and export scripts |
| `docs/adr/` | Architecture decision records |
| `docs/bridge/` | How to connect an app to the bridge |

## Configuration

Environment variables, or `.env` for the containers:

| Variable | Default |
| --- | --- |
| `ConnectionStrings__Playground` | set by compose from `POSTGRES_*` |
| `Site__Name`, `Site__TimeZone`, `Site__SourceUrl` | `my blazor playground`, `America/New_York`, this repository |
| `Site__AllowedOrigins__0` | none; the request host is always allowed |
| `Site__MaxConnectionsPerClient`, `Site__MaxConnections` | 64 live connections per client address (IPv4, or IPv6 /64), 400 in total |
| `Site__RequestsPerSecond`, `Site__RequestBurst` | 20 requests a second per client address, bursts of 240 |
| `Work__MaxAttachmentBytes` | 99614720 (95 MiB, under Cloudflare's 100 MB request limit) |
| `Bridge__MaxRequestBytes`, `Bridge__MaxPushRecords`, `Bridge__MaxPullRecords`, `Bridge__DefaultPullRecords`, `Bridge__MaxPullBytes` | 16 MiB, 500, 500, 200, 8 MiB per bridge request |
| `Bridge__UploadBytesPerClient`, `Bridge__UploadBytesPerClientPerHour` | 64 MiB at once per client address, refilled at 64 MiB an hour |
| `Chaos__*`, `Nest__*` | limits of the toys and homes (live window sizes; the database keeps everything) |

## License

AGPL-3.0-or-later. See `LICENSE` and `REUSE.toml`. The footer links to the source, as section 13 requires.
