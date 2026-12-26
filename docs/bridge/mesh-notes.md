# Connecting Mesh Notes to the bridge

A task brief for Claude (or anyone) working in `https://github.com/kusl/mesh-notes`. Give it together with [`client.md`](../../src/MyBlazorPlayground.Web/wwwroot/bridge/client.md), which is the contract; this file only says how Mesh Notes maps onto it. Class names were checked against mesh-notes commit `34bc43d` (2026-12-26). Read the code before relying on them.

## Goal

Add an optional online bridge, so phones that never meet on one Wi-Fi network still exchange notes. It is off until the user turns it on and accepts a notice. Writing, weather, link previews, Wi-Fi sharing, QR codes and files must behave exactly as before when the bridge is off, unreachable or broken.

The bridge does not speak `/meshnotes/v1`. It stores opaque bytes and is shared with other apps, so `SyncClient`, `MeshServer`, `MiniHttp` and the wire format stay as they are.

## Channels

| Channel | A record is | Limit |
| --- | --- | --- |
| `mesh-notes/records` | One signed envelope exactly as `Cbor.encode(signedRecord.toCbor())` writes it, any record type | 128 KiB |
| `mesh-notes/previews` | The bytes of one WebP thumbnail | 256 KiB |

- The envelope encoding is canonical, so every phone produces the same bytes and the same id for a record.
- A thumbnail's bridge id is its SHA-256, which is the `imageSha256` a link preview already carries. Fetch a wanted one directly with `GET /bridge/v1/mesh-notes/previews/records/{imageSha256}`. Do not pull the whole `previews` channel.

## Pieces

1. **Pure logic in `core`** (JVM tests, no Android): the JSON models with `kotlinx.serialization` (`ignoreUnknownKeys`), the pull and push loops against a small `BridgeTransport` interface, the URL rules, the backoff schedule, and parsing of `homepage` from the GitHub answer.
2. **Transport** with `HttpsURLConnection`, modelled on `UrlConnectionTransport`: no redirects on `POST`, `Accept-Encoding: identity`, 10 s connect and 60 s read timeouts, and a hard cap on bytes read. A pull page can be about 11 MiB of JSON, so ask for `limit=100` and cap at 16 MiB. `MiniHttp` cannot be used: it has no TLS and refuses chunked answers.
3. **Storage** in `NoteStore`, as database version 3: `bridge_channel (name, epoch, cursor)` and `bridge_sent (epoch, record_type, author, uuid_hi, uuid_lo)`, plus the same idea for thumbnail hashes. `onUpgrade` must keep every existing row.
4. **Controller** beside `mesh` in `AppContainer`, with a `StateFlow` for the screen and a `Mutex` so only one sync runs.
5. **Settings**, all with defaults so old files keep loading: `bridgeEnabled = false`, `bridgeConsent = false`, `bridgeCustomUrl = ""`, and the discovery state (last address, `ETag`, last check).
6. **Screen**: a card on `MeshScreen` with the switch, the notice, the address in use and where it came from, the last sync, the last problem in calm words, "Sync now", "Look for the server again", and a field for a custom address.

## Sync

Follow the loops in `client.md`. For Mesh Notes that means:

- **Pull**: decode base64, check the id, parse with `Cbor.decode` and `SignedRecord.fromCbor`, then hand the page to `RecordIngest.ingest`. It checks signatures and authorship and keeps unknown types within their budget. Use a new `Origin` (`BRIDGE`, next free code) so the note detail can say how it arrived. Parse each record on its own: `SyncProtocol.decodeRecords` rejects a whole list for one bad envelope, which must not happen here.
- **Cursor**: save it after `ingest` returns, also when some records were rejected.
- **Push**: records without a `bridge_sent` row for the current epoch, at most 200 at a time. Everything the phone holds is offered, including other people's records and unknown types, as on Wi-Fi.
- **Thumbnails**, only when `syncPreviewImages` is on and after the records: fetch `store.wantedBlobHashes()` one by one through `BlobStore.put`, which checks the hash; push cached ones at most 16 at a time. A failure here must not fail the sync.

Sync when the app opens, when the network returns (`watchNetwork`), a few seconds after a note is posted, every 5 minutes while visible, and on request. Skip if the last one was under a minute ago or a backoff is running.

## Traps

- **`ACCESS_LOCAL_NETWORK` is not needed.** `MeshController` stops without it. The bridge only needs `INTERNET` and must not go through that check.
- **Two kinds of address.** For a discovered address use `UrlPolicy`, `PublicAddressPolicy` and `GuardedSslSocketFactory`. A custom address may point to a private host or another port, but still needs `https`.
- **State belongs to the epoch, not the address.** The tunnel address changes often. Do not start over when it does.
- **Do not ship a GitHub token.** Discovery works without one.
- **Consent is separate from Wi-Fi sharing.** The notice must say that notes carry location, exact times, sensor readings and the public key, that they are sent to a server on the internet where anyone can read them, that they cannot be taken back, and that notes received from others are passed on too.
- **No sound or vibration for bridge failures.**

## Tests

- The loops against a fake transport: several pages; a corrupt record in the middle; a forged signature; `reset`; an epoch that changes between pull and push; 404, 413, 429 with `Retry-After`, 503, HTML instead of JSON, a cut-off answer.
- Stopping between "records stored" and "cursor saved" loses nothing and duplicates nothing.
- The bare note in `RecordsTest` round-trips through base64 with its id unchanged. `vectors.json` holds.
- Discovery: `homepage` missing, `null`, empty, `http`, with user info, private address; `304`; `403`; the daily limit; a new address accepted only after `GET /bridge/v1` identified itself.
- A version 2 database upgrades with all rows. Old settings files load with the bridge off.
- `ScreensTest`: the notice comes before anything is sent.

Then try it against a local bridge (`scripts/instance.sh up` in this repository) with two emulators.

## Also noticed

- `README.md` says Gradle 9.9.3; the wrapper is 9.9.4.
- Of the updates Gemini listed, `androidx.core` 1.20.0 and ZXing 3.6.0 are already in. `androidx.activity` is still 1.13.0 and 1.13.1 is out.
- Update `docs/wire-format.md` and `docs/architecture.md` with the bridge.
