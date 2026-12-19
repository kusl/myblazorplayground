# 0010 Quick tunnels, side by side with MyRestaurant

Status: accepted

- The site lives behind a Cloudflare quick tunnel permanently. The URL can change and the site can be down; nothing in the site depends on its public URL. All links are relative.
- It runs on the same host as MyRestaurant without clashing: compose project `myblazorplayground`, web on `127.0.0.1:8090`, PostgreSQL on `127.0.0.1:5433` (MyRestaurant uses 8080, 8443 and 5432), its own volume, image name and tunnel container (`myblazorplayground-tunnel`).
- `scripts/instance.sh up` builds, starts PostgreSQL and the site, waits for `/health/ready`, starts cloudflared with host networking and prints the URL and, before setup, the setup code. `url`, `status`, `logs`, `backup`, `restore`, `down` and `reset` cover the rest.
- Image updates: tags are floating (`sdk:11.0`, `aspnet:11.0`, `postgres:18-alpine`, `cloudflared:latest`), and engines only pull a tag that is missing, so security rebuilds under the same tag never arrived. `up` now pulls every one of them first. An unchanged image is one manifest request and no download, so checking on every run is cheaper than tracking when we last checked. A new base image invalidates the Containerfile layers after it, including `apt-get`, so the rebuilt runtime gets the patched packages without an `apt-get upgrade`. A registry that cannot be reached leaves the local copy in use.
- podman-compose recreates containers only when the compose file's hash changes, so a newer image under the same tag would be ignored. `up` compares each container's image with the tag's current image and passes `--force-recreate` when they differ. The tunnel is replaced only when cloudflared's image changed, it is not running, or `--new-url` is given, because every replacement changes the public URL.
- The postgres tag pins the major version, so a pulled image is a minor release on the same data directory. Moving majors stays a deliberate change with a dump and restore.
- `schedule` installs a systemd user timer that runs `up` two minutes after boot (podman does not restart containers after a reboot by itself) and at 04:30 daily. It never runs `git pull`: code reaches the server only when someone pulls it. `up`, `down`, `reset` and `restore` hold a lock on the script, so the timer and a manual run do not overlap. `down` and `reset` warn while the timer exists.
- `SOURCE_REVISION` is declared just before `dotnet publish`, so a new commit no longer invalidates the `dotnet restore` layer.
- `.env` is created from `.env.example` on first use with a random database password. Every variable is assigned there because some podman-compose versions ignore `${VAR:-default}`.
- No `depends_on` waits for health: the migration runner retries the database for two minutes instead.
- The web project sets `RequiresAspNetWebAssets`. The SDK normally infers it from `.razor` files, which the Containerfile's restore layer (project files only) does not have, so `blazor.web.js` was silently left out of the image and every interactive page broke. The publish step now fails if `blazor.web*.js` is missing from `wwwroot/_framework`.
- Inside containers everything is stable: `sdk:11.0` and `aspnet:11.0`, PostgreSQL 18. PostgreSQL 19 reaches general availability on 2026-11-19; moving to it is the image tag in `compose.yaml`, `scripts/test.sh` and the workflow, plus a dump and restore of existing data.
- Locally, `global.json` accepts the 11.0 RC 3 SDK and anything newer in the band.
- The web container runs as the image's non-root `app` user and writes nothing to disk.
- Backups are one `pg_dump`, because keys live in the database too.
