# The bridge

A public relay for immutable, opaque records, shared by any number of apps. Why it is built this way: [ADR 0017](../adr/0017-bridge.md).

| For | Read |
| --- | --- |
| Writing a client, by hand or with Claude | [`client.md`](../../src/MyBlazorPlayground.Web/wwwroot/bridge/client.md), served at `/bridge/client.md` |
| Generating a client | [`openapi.json`](../../src/MyBlazorPlayground.Web/wwwroot/bridge/openapi.json), served at `/bridge/openapi.json` |
| Testing a client | [`vectors.json`](../../src/MyBlazorPlayground.Web/wwwroot/bridge/vectors.json), served at `/bridge/vectors.json` |
| The Mesh Notes app | [`mesh-notes.md`](mesh-notes.md) |
| Everyone | the `/bridge` page |

## Connect an app

1. Sign in as an administrator, open `/admin/bridge` and open a channel: app, channel, largest record, capacity.
2. In the app's repository, give Claude `client.md` and a short brief that says what a record is, which channel it goes to, when to sync and what the notice to the user says. `mesh-notes.md` is an example.

## Run it

- **Address.** Apps find this site through the `homepage` field of a GitHub repository. Set `GITHUB_HOMEPAGE_REPO` in `.env` on the server and `up` checks that field; with `GITHUB_HOMEPAGE_TOKEN` it also updates it. Without a token, copy the address by hand when `up` says so. `scripts/instance.sh homepage` does it at any time. Set this on one machine only, or a test instance takes over the address.
- **Token.** Optional. A fine-grained token for that one repository with "Administration: write". It stays in `.env`, is read only by `instance.sh` and is never passed to a container.
- **Unwanted records.** `/admin/bridge/{app}/{channel}` lists the newest records. Remove deletes one and refuses it from then on. Empty clears a flood without making apps send everything again. Everything is in the audit log.
- **Space.** Each channel has a capacity and drops its oldest records beyond it, so the bridge cannot fill the disk.
- **Restoring a backup** gives every channel a new epoch, so clients notice and send what the backup lacks.
