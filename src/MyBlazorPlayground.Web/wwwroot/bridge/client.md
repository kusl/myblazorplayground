# Bridge client guide

This is the complete contract between an app and a bridge server. It is written for people and for coding assistants: an app can be connected with this file alone. `openapi.json` next to it describes the same endpoints for machines and `vectors.json` holds test vectors. If they disagree with a running server, `GET /bridge/v1` on that server wins for channels and limits.

"Must" marks what breaks correctness if ignored. "Should" marks what makes a client a good guest.

## What the bridge is

An opportunistic relay. Copies of an app that are never online together leave records on the server and collect each other's. The server stores bytes. It does not parse, verify, order by meaning, or edit them, so any app can use it and new record types need no server change.

It is not an archive, not private and not trusted:

- **Public.** Anyone can read every record and anyone can add records, with no account or key.
- **Lossy.** When a channel is full, the oldest records are dropped. An administrator can remove records. The server can disappear.
- **Untrusted.** The server or anybody else can add garbage or withhold records. Authenticity is the app's job.

## Terms

| Term | Meaning |
| --- | --- |
| Record | 1 byte up to the channel's `maxRecordBytes` of opaque data. Immutable. |
| Id | SHA-256 of the record's bytes, 64 lowercase hex digits. The client can always compute it. |
| Channel | `{app}/{channel}`, for example `mesh-notes/records`. Opened by the server's administrator. Has its own limits and its own order. |
| Epoch | A UUID that identifies one life of one channel. It changes when the channel is recreated or its server restored a backup. |
| Cursor | An opaque string marking a position in a channel. Store it and send it back; never parse or build one. |

## Endpoints

The base is the server's origin, for example `https://example.trycloudflare.com`. All bodies are JSON in UTF-8 except a single raw record. No authentication, no cookies. Cross-origin browser requests are allowed.

### `GET /bridge/v1`

Describes the server. Use it to check that an address really is a bridge: `protocol` must be `opaque-record-bridge` and `version` must be `1`.

```json
{
  "protocol": "opaque-record-bridge",
  "version": 1,
  "server": "my blazor playground",
  "source": "https://github.com/kusl/myblazorplayground",
  "guide": "/bridge/client.md",
  "openApi": "/bridge/openapi.json",
  "limits": {
    "maxRequestBytes": 16777216,
    "maxPushRecords": 500,
    "maxPullRecords": 500,
    "defaultPullRecords": 200,
    "maxPullBytes": 8388608,
    "uploadBytesPerClient": 67108864,
    "uploadBytesPerClientPerHour": 67108864
  },
  "channels": [
    {
      "app": "mesh-notes",
      "channel": "records",
      "description": "Signed Mesh Notes envelopes.",
      "epoch": "0b0e7c1e-6f0c-4a53-9d55-0a4c1b1f2d3e",
      "cursor": "0b0e7c1e6f0c4a539d550a4c1b1f2d3e.42",
      "records": 42,
      "usedBytes": 53124,
      "capacityBytes": 268435456,
      "maxRecordBytes": 131072
    }
  ]
}
```

### `GET /bridge/v1/{app}/{channel}`

One entry of `channels`. If its `cursor` equals the one you stored, there is nothing to pull.

### `GET /bridge/v1/{app}/{channel}/records?after={cursor}&limit={n}`

Records in the order the server received them, starting after `cursor`, or from the oldest without one.

```json
{
  "epoch": "0b0e7c1e-6f0c-4a53-9d55-0a4c1b1f2d3e",
  "reset": false,
  "records": [
    { "id": "8f434346648f6b96df89dda901c5176b10a6d83961dd3c1ac88b59b2dc327aa4", "data": "aGk=" }
  ],
  "cursor": "0b0e7c1e6f0c4a539d550a4c1b1f2d3e.1",
  "more": true
}
```

- `data` is standard base64 with padding.
- `more` is true when there are further records now. Ask again with the new `cursor`.
- `reset` is true when the server could not use your cursor (new epoch, restored backup, damaged value). The page then starts from the oldest record. It is not an error.
- A page may hold fewer records than `limit`, because it is also capped by `maxPullBytes`. Only `more` says whether to continue.

### `POST /bridge/v1/{app}/{channel}/records`

```json
{ "records": ["aGk=", "aGVsbG8="] }
```

```json
{
  "epoch": "0b0e7c1e-6f0c-4a53-9d55-0a4c1b1f2d3e",
  "results": [
    { "id": "8f434346648f6b96df89dda901c5176b10a6d83961dd3c1ac88b59b2dc327aa4", "status": "stored" },
    { "id": "2cf24dba5fb0a30e26e83b2ac5b9e29e1b161e5c1fa7425e73043362938b9824", "status": "known" }
  ]
}
```

`results` matches the request by position. Sending a record twice is harmless.

| Status | Meaning | Send again? |
| --- | --- | --- |
| `stored` | New here | No |
| `known` | Already here | No |
| `removed` | An administrator removed it | No |
| `too_large` | Over `maxRecordBytes` | No |
| `empty` | Zero bytes | No |

### `GET` or `HEAD /bridge/v1/{app}/{channel}/records/{id}`

One record as raw bytes (`application/octet-stream`), or 404. Use it when another record names this one by its SHA-256, for example an image. `HEAD` tells whether the server has it.

### Errors

Errors from the bridge are `{"error": "<code>", "message": "<for people>"}`. Act on the HTTP status: a proxy, the tunnel or the general rate limit may answer with HTML or plain text instead.

| HTTP | `error` | What to do |
| --- | --- | --- |
| 400 | `invalid_request` | A client bug. Do not retry the same request. |
| 404 | `unknown_channel` | The channel is closed or was never opened. Stop using it until the next scheduled sync. |
| 404 | `unknown_record` | The record is not here, or not any more. |
| 413 | `request_too_large`, `too_many_records` | Send smaller batches. |
| 429 | `upload_budget` or plain text | Wait for `Retry-After` seconds. |
| 503 | `unavailable` | Wait for `Retry-After` seconds. |
| 5xx, 530, timeout, TLS or DNS failure | | The server is away. Back off. |

## Finding a server

In this order:

1. An address the user typed. It wins, and nothing else is looked up.
2. The last address that worked.
3. Discovery: `GET https://api.github.com/repos/{owner}/{repo}` and read `homepage`. The default repository is `kusl/myblazorplayground`.

Rules for discovery:

- No token is needed and none may be shipped in an app. Send a `User-Agent`, `Accept: application/vnd.github+json`, and `If-None-Match` with the stored `ETag`.
- Look at most once a day, plus when the user asks, plus once when the stored address stops answering, and then not again for an hour. Without a token GitHub allows 60 requests an hour per network address, shared with everyone on that network.
- If GitHub refuses, is unreachable, or `homepage` is empty, keep the last address and try again another day.
- `homepage` can be stale: a quick tunnel gets a new address whenever it restarts. Accept a new address only after `GET /bridge/v1` on it answers with the expected `protocol` and `version`.
- Require `https`. Refuse user info, and for discovered addresses refuse private, loopback and link-local hosts.

## State to keep

Per channel, in the same database as the app's own records:

| Value | Meaning |
| --- | --- |
| `epoch` | From the last answer |
| `cursor` | From the last page whose records are all stored |
| `sent` | For each local record, whether this epoch is known to have it |

Key this state by `epoch`, not by the server's address. The address changes all the time; the epoch does not.

## Sync

Run one sync at a time per channel.

```
pull:
  loop
    page = GET records?after=cursor
    if page.reset or page.epoch != epoch:
      epoch = page.epoch; clear every sent mark
    for each record in page.records:
      if sha256(data) != id: skip it
      if the app's own checks fail: skip it
      else store it unless already present
    in one transaction with the stores: cursor = page.cursor, mark every id in the page as sent
    if not page.more: stop

push:
  for each batch of local records without a sent mark:
    answer = POST records
    if answer.epoch != epoch: go back to pull
    mark every record in the batch as sent, whatever its status
```

- **Must** pull before pushing. After a reset the pull shows what the server has, which keeps the push small.
- **Must** save `cursor` only together with, or after, the records of that page. Saving it first loses records if the app is killed.
- **Must** move the cursor past records that fail the app's checks. Otherwise one bad record stops sync for good.
- **Must** store a record byte for byte as received if it will ever be sent on. Encoding it again can change its id.
- **Should** treat a record type it does not know as valid data from a newer version: keep it and pass it on, within a storage budget.
- **Should** make batches of at most `maxPushRecords` records and well under `maxRequestBytes`. Base64 adds a third.
- **Should** forget the cursor and start over about once a month. That heals anything missed.

## Resilience

The app must work the same whether or not a bridge exists.

- Never block or delay the user on the bridge. Saving, local sharing and everything else come first.
- Stop on any failure and keep what is done; the next sync continues from the cursor.
- Back off after failures: 1 minute, 5 minutes, 30 minutes, then 2 hours, with some randomness. `Retry-After` wins when it is longer. A manual sync may skip the wait, except for 429.
- Use timeouts: about 10 seconds to connect and 60 seconds to read. Do not follow redirects on `POST`.
- Cap what you read: a page is at most about `maxPullBytes` times 4/3, plus 200 bytes per record.
- A failed bridge is a quiet status line, not an alert.

## Privacy and trust

- Sending to a bridge publishes. Ask before the first sync, say what a record contains (location, times, device details) and where it goes, and leave it off until the user agrees.
- There is no delete. Say so.
- Sign records and check signatures on arrival if authorship matters. The id only proves that the bytes are intact, not who wrote them.
- Encrypt records before sending if only some people should read them. The server cannot tell the difference.
- Treat every byte as hostile input: bounded parsing, no code or markup from records.

## Getting a channel

Ask the server's administrator to open one at `/admin/bridge`: an app name, a channel name, the largest record and the capacity. Names are 1 to 40 lowercase letters, digits and dashes. Use one channel per kind of traffic a user might want to turn off, for example records and images, because each channel has its own cursor and its own space.

## Checklist for a client

- [ ] Ids and base64 match `vectors.json`.
- [ ] A record sent from one device arrives byte for byte on another.
- [ ] Killing the app between two pages loses nothing.
- [ ] A changed epoch leads to a full pull and then a push of only what is missing.
- [ ] A changed server address with the same epoch does not start over.
- [ ] A page with a corrupt record is passed, and the good ones are kept.
- [ ] With the server off, answering HTML, or answering 429, the app behaves normally and backs off.
- [ ] Nothing is sent before the user agreed.

## Try it

```
BRIDGE=https://example.trycloudflare.com
curl -s "$BRIDGE/bridge/v1"
curl -s "$BRIDGE/bridge/v1/{app}/{channel}/records?limit=2"
curl -s -H 'Content-Type: application/json' -d '{"records":["aGk="]}' "$BRIDGE/bridge/v1/{app}/{channel}/records"
```

Test pushes against your own server (`scripts/instance.sh up` or `scripts/dev.sh` in the source repository), not a public one.
