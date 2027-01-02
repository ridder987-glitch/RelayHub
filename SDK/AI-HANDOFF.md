# Game integration handoff

Read START-HERE.md and Direct-v1.md. Keep local, LAN and direct-IP modes available even without the server. Ask the project owner which game, slug, version, player cap and gameplay authority are intended. Never infer an endpoint from the developer machine. Use the explicit SDK export. Do not call administration APIs or place phone logins, private keys or member tokens in assets, crash reports or URLs.

## Public C interface

1. On the network worker initialize libcurl globally once, open one rh_https with rh_open(RH_SERVER_URL,RH_SERVER_PIN,RH_CA_FILE), then rh_init(client,rh_curl,transport,RH_GAME,RH_VERSION). Check every result. Allocate rh_client (~33 KiB) statically or on the heap. Give it one owner. Keep TLS work off the 3DS game thread. The adapter checks the certificate chain, hostname, key pin and expiry through libcurl, with TLS 1.2 minimum. Use a backend supporting those options. Never weaken verification after an error.
2. Browse via rh_list, supplying rh_room rooms[RH_LIMIT] and a size_t count output. Refresh only on demand or at low frequency. Call rh_create(client,name,capacity,private_flag) for a 2..8 player room, or rh_join(client,id,code) with an empty code or NULL for public. Share the returned session.id and session.code privately. The session.token is never an invite. Names must be 1..32 printable ASCII characters with some non-space content and no double quote or backslash.
3. After success read client->session.slot (host 0), capacity and id. Run rh_sync every 100–200 ms while active, including while waiting. Supply NULL and 0 to poll. The server sends each nonempty packet to **every other player**. The receive callback borrows the payload only during the call. Copy it before enqueuing. Do not reenter the client from that callback. An empty receive callback intentionally discards incoming frames. The current membership bit mask is client->members. Discard departed players and reset per-slot history. Slot numbers may be reused.
4. Only slot 0 should advance authoritative simulation. For a real game encode revision, packet kind, fresh connection generation, tick and sequence with explicit integer widths and endianness. Reject malformed data, stale sequence numbers, impossible movement, unknown packet types and guest state snapshots. Never trust a sender identifier inside the payload. Suppress duplicate inputs. Interpolate snapshots on clients. Repeat current input or latest authoritative state rather than relying on delivery of every delta. Provide periodic full snapshots for late joiners. The cursor demo illustrates only bounded, peer-reported positions.
5. Use rh_leave to disconnect. Host departure closes the room. The SDK forgets local state even after a failed leave. rh_forget clears only local state. Close transport via rh_close and clean up curl globally after all clients have stopped. After 60 seconds without syncing or after an IP change, expect to rejoin with a fresh membership.
6. Results are zero for success, RH_INVALID for invalid input, RH_IO for transport failure, RH_PROTOCOL for malformed data, or positive HTTP errors. Do not repeat an uncertain create, join or input automatically. A timeout may have occurred after the server committed it. 403 means blocked or expired, 404 unavailable/wrong game or code, 409 full, 429 back off with jitter, 503 hosting paused. Drop the local session on invalidation and let the player decide whether to reconnect.

## RelayHub 1.2.0 room data and recovery

For a public room, agree on at most four integer fields such as map, difficulty and round. Keys start with a lowercase ASCII letter, followed by lowercase letters, digits or underscores, up to 12 characters total. Use unique keys and signed 32-bit values. Validate them against game limits and ignore unfamiliar keys. Anyone browsing the matching game version can read them. Keep credentials, user information and hidden game state out of these fields.

Call rh_create_with_fields to publish a public room with fields or rh_create for a room without them. Only the public host can replace the entire snapshot with rh_set_fields. Passing NULL and zero clears it. Use rh_list_details for a public browser that also shows full rooms. Each result has field_count and fields[i].key/value. Match by key, regardless of order. Disable Join when players >= capacity. Handle a declined join even if the previous refresh showed space. Keep private games on rh_create with the private flag set.

To enable automatic recovery, call rh_auto_resume(client,1) after rh_init. On a transport failure during rh_sync, the SDK tries one authenticated resume in the same call. Later sync calls attempt only resume while pending. On RH_IO, back off before trying again and keep rendering. Respect HTTP 429 with a longer delay. Never weaken TLS checks. On RH_RESUMED, discard the uncertain input and old interpolation state and get a fresh authoritative snapshot. The next sync refreshes the membership mask. The SDK never resends a game packet on its own. A failed sync may have delivered that packet already.

With automatic recovery disabled (the default), call rh_resume explicitly after a short interruption. Explicit recovery returns RH_OK on success. Both paths reuse the original room ID, slot, bearer and source IP. The server drops queued inbound frames for the returning member and keeps other members active. Keep the host lease alive too. If either lease expires at 60 seconds since the last accepted activity, ownership changes, or the server restarts, return to the lobby. HTTP 403, 404 and 410 on sync or resume clear the session. A slot is a transport identity. Game state reconstruction, reward deduplication, sequence tracking and simulation pauses belong to the game.

## v2 contract

All endpoints use HTTPS without Origin or redirects. POST with an explicit byte length even for empty bodies.

| Endpoint | Payload or response |
|---|---|
| GET /v2/rooms?game=sample&version=1 | JSON rooms array. Up to 30 public entries with id, name, players, capacity. |
| GET /v2/rooms?game=sample&version=1&details=1 | Public listings including full rooms, plus fields object per room. |
| POST /v2/rooms | JSON game, version, name, capacity and private flag. Optional fields object for public hosts. |
| POST /v2/rooms/{id}/join | JSON game, version and code. |
| POST /v2/rooms/{id}/sync | Bearer token and 0..1024 bytes. Raw binary reply. |
| POST /v2/rooms/{id}/fields | Public host bearer, JSON `{"fields":{"map":2}}` or `{"fields":{}}` to clear. Returns `{"ok":true}`. |
| POST /v2/rooms/{id}/resume | Original bearer and zero bytes. Returns ok, slot, original capacity and current player count in players. |
| POST /v2/rooms/{id}/leave | Bearer token and zero bytes. |

Create and join return id (12 lowercase hex), token (64 hex), slot, capacity and code (empty or 8 hex). The reply to sync starts with one byte of active slots, bit n marking slot n. Each queued frame follows as one sender byte, a 16-bit **little-endian** payload length and 1..1024 bytes of data. No frame count. Total maximum 32865 bytes. The server keeps only the latest 32 queued frames and limits each member to 30 syncs per second. This is a polling relay for compact messages. It is not a lockstep delivery guarantee or a general-purpose streaming service.

Acceptance checks should include two and eight players, a full room, wrong game/version/code, TLS failures, stalled host, guest reconnects, malformed packets, identical slot reuse, dropped bursts and a full match with 3DS sleep/resume.
# Optional ChatGPT integration prompt

RelayHub 1.3.0  |  Bring your own ChatGPT

Prepare the files

1. Open Game Manager / Pair phone and export the 3DS integration ZIP.
2. Give ChatGPT the exported kit and access to a development copy of the game you can share. For an upload-only chat, include the Makefile, main loop, multiplayer menu, networking code and state definitions. If a ZIP is unreadable, extract and attach the relevant text files.
3. Review what you share. The export includes server addresses and public trust data. Use the generic template if you prefer to keep addresses private. Apply the exported settings and public CA locally before testing.
4. Exclude private server keys, phone credentials, signing keys, tokens, player logs, personal files and Windows data folders. ChatGPT does not need access to the live server.
5. Replace bracketed details below. Copy the prompt into your own chat.

------------------------ COPY FROM HERE ------------------------

I want to add RelayHub multiplayer to my editable 3DS homebrew game.

Game name and project location = [name and project]
Game ID and protocol version = [same values as the configured export]
Maximum players including host = [2 through 8]
Game mode and rules = [what the players do together]
Existing online or local features to keep = [details]
Build environment = [tools, build command, expected output]

Read START-HERE.md and AI-HANDOFF.md in the attached SDK. Inspect my game and identify the build system, main loop, current networking and gameplay state. Work on a separate copy or branch. Preserve the original and existing modes. If you cannot edit directly, give me a patch and exact build steps.

Use the configured RelayHub v2 SDK. Keep the HTTPS checks, public CA, key pin, game ID and version. If given only the template, leave address placeholders and tell me exactly where to apply the configured export. Keep secrets out of the game. Do not change my server, router, admin settings or signing keys.

Implement Host, Browse, Join, private invites, occupancy and Leave. Use rh_list_details for the room browser and agree on safe public fields with me. Enable automatic recovery on RelayHub 1.2.0. On RH_RESUMED refresh from an authoritative snapshot without replaying old input. Keep network calls off the rendering thread. Handle errors, disconnects, sleep and slot reuse. Define a compact packet format for this specific game. Validate inputs on the host, synchronize state, support late joins where appropriate and preserve existing local play.

Build what you can and run available tests. Check compatible and incompatible versions, two players, a full room, private codes, guest departure, host exit and reconnect. Tell me what changed, what passed, what was not tested and how to test on physical consoles. Do not claim success for anything you could not run.

------------------------- END PROMPT ---------------------------

A compatible coding workspace can edit and compile a project when it has access to the files and tools. An upload-only chat may instead return proposed changes. Review and test those changes before releasing them.

