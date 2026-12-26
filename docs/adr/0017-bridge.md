# 0017 A bridge of opaque records for any app

Status: accepted

The first app to use it is Mesh Notes, whose phones can only exchange notes on the same Wi-Fi. A design drafted with Gemini put the Mesh Notes protocol into this site: its CBOR, its four record types, Ed25519 checks, seven endpoints, five tables and a public note browser. We built something smaller that is not about Mesh Notes at all.

- **Opaque records.** The server stores bytes under their SHA-256 and never parses them. A second app needs a channel, not code, and an app can add record types without a release here.
- **No signature checks on the server.** Anyone can make a key, so a valid signature does not keep spam out, and clients cannot trust the server's word and check anyway. Leaving it out also avoids a cryptography package (0013).
- **A cursor instead of a manifest.** Comparing full key lists costs every client the size of the whole history on every sync. Here each channel numbers its records and a client asks for what came after its cursor.
- **Numbers follow commits.** A push locks its channel row, so a lower number can never appear after a reader has passed it. A sequence or identity column does not give that guarantee.
- **Epochs.** A channel has a random epoch inside the cursor. When the channel is recreated or a backup is restored it changes, and the server answers an old cursor from the start with `reset: true` instead of an error. Clients key their state by epoch, because the tunnel address changes and the epoch does not.
- **JSON with base64.** A third more bytes than CBOR before compression, but every language can read it without a library. Single records are also served raw by id, which is how thumbnails are fetched.
- **Channels are opened by an administrator.** Letting clients create them would leave their number and size to strangers. `mesh-notes/records` and `mesh-notes/previews` are open from the migration on.
- **Bounded.** Each record counts its size plus 256 bytes, so many tiny records cannot outgrow the capacity. A full channel drops its oldest records: refusing new ones would let one flood block an app for good. Uploads have a budget per client address (64 MiB, refilled over an hour) on top of the request limit.
- **Removal is final, unlike 0006.** An administrator's removal deletes the bytes and remembers the id so it is refused later. A trash would keep serving the reason it was removed. Only administrators can do it and it is audited.
- **No page shows the contents.** Notes carry locations and times. Relaying them to other copies of the app is what their authors agreed to; putting them on a searchable web page is not.
- **Never HTML.** The endpoints skip the status code pages and answer unknown addresses as JSON. A database that is away is a 503 with `Retry-After`.
- Cross-origin requests are allowed on `/bridge/v1` only, without credentials, so web apps can be clients.
- The contract lives next to the site it describes, in `wwwroot/bridge`: a guide for people and coding assistants, an OpenAPI description and test vectors. Tests compare the description with the mapped endpoints and run the vectors.

Discovery through GitHub's `homepage` field is described in 0010. The bridge works the same without it for anyone who knows the address.
