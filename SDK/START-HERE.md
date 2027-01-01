# RelayHub C SDK

Integrate a 2–8 player game with a self-hosted RelayHub v2 server. This package supplies a C11 client, pinned HTTPS adapter, cursor demo and PC tests. It contains no personal endpoint in the source template. A configured export contains public server information. Keep that export with the intended development team.

## Set up

1. Take a trusted export from your server owner. Check `include/relayhub_config.h` for RH_SERVER_URL (an HTTPS origin, normally port 41648, no trailing slash), RH_SERVER_PIN (`sha256//` plus the standard base64 SHA-256 digest of DER SubjectPublicKeyInfo), RH_CA_FILE, RH_GAME and RH_VERSION. Replace template values before use. Keep the pin unchanged across ordinary leaf renewals with the same key and CA. Redistribute trusted configuration before rotating keys or CA.
2. Supply the public CA PEM as `relayhub.pem` for PC and `romfs/relayhub.pem` for 3DS. On PC the path is relative to the working directory, on 3DS it is `romfs:/relayhub.pem`. Use the server's certified hostname or IP. Set the console clock correctly. Never package private keys or phone credentials.
3. Pick a game slug (1–32 lowercase ASCII letters, digits, underscore or dash) and positive integer version shared by compatible clients. Use a separate slug for the cursor demo. Do not use a production game slug to run the demo.

## Link an existing homebrew game

1. Make a separate development build. Copy include/relayhub.h, include/relayhub_config.h, source/relayhub.c, source/https.c and romfs/relayhub.pem into the corresponding folders in your project. Keep your existing main function. Use sample/main.c as a reference.
2. Add the two C files to your source list, add include to the compiler search path and merge the libcurl, TLS, zlib and libctru options from Makefile. Include the certificate in your RomFS build. If the game already initializes RomFS, SOC or libcurl, reuse those initializations.
3. Add Host, Browse and Leave to the multiplayer menu. Connect Host to rh_create and Browse to rh_list. Pass the selected room ID to rh_join. For a private invitation, use the ID and invite code together. Display session.slot and session.capacity after a successful join.
4. Start with the three-byte movement packet in sample/motion.h. Send the local position with rh_sync and draw each remote position using its sender slot. Once that works, replace the packet with your game's inputs and host snapshots. AI-HANDOFF.md describes the wire format and error handling.
5. Test two copies with the same game ID and version before enabling more players. Increment RH_VERSION whenever incompatible packet formats or rules change. Export a new kit if the server address changes. The relay carries messages. Your game implements gameplay, permissions and synchronization.

## Add public room details and recovery in 1.2.0

Rebuild your game with the new headers and source together. The new SDK expands rh_client and rh_room. Existing calls remain available. Use RelayHub 1.2.0 or newer for these optional features.

```c
/* On the network worker, after rh_init succeeds. */
rh_auto_resume(&client, 1);
rh_field fields[] = {{"map", 2}, {"difficulty", 1}};
int rc = rh_create_with_fields(&client, "Open lobby", 4, fields, 2);
if (rc == RH_OK) {
    /* Later, when the host changes the map, replace both fields. */
    fields[0].value = 3;
    rc = rh_set_fields(&client, fields, 2);
}
```

On the browse screen call rh_list_details and read rooms[i].fields up to field_count. Use players and capacity to label full rooms. Keep each key unique, starting with a lowercase letter and using up to 12 lowercase letters, digits or underscores. Publish only game data safe for strangers to read. The server accepts up to four signed 32-bit integers. Use rh_set_fields(&client, NULL, 0) to clear them.

Both the host and guests can enable recovery. Check rh_sync for RH_RESUMED before handling errors. After recovery send fresh game state and reset old prediction buffers. Never replay an uncertain action. On RH_IO back off before the next call. The original token and IP must still match within the 60-second inactivity lease. Existing games that leave automatic recovery off can call rh_resume explicitly. See AI-HANDOFF.md for the return codes and wire format.

## 3DS

Use devkitPro's devkitARM, libctru, make and 3DS portlibs for libcurl with HTTPS, its TLS dependencies and zlib. A desktop curl library cannot be linked into an ARM executable. Use a current libcurl backend supporting CURLOPT_PINNEDPUBLICKEY and CA file verification. In the devkitPro shell run `make` from this folder. The Makefile defaults to mbedTLS. Override CURL_LIBS with your port's static link dependencies if required. Put cursor.3dsx under /3ds/RelayHub/ on the SD card and open it in Homebrew Launcher.

Press A on the first device to host or B on another to join the first compatible public room. D-pad moves the simulated player. START leaves. The demo displays coordinates of all participants. Its calls block for network I/O. For a game, move the entire client loop to a dedicated worker with bounded queues and keep both screens rendering independently. Keep the 1 MiB aligned SOC allocation alive through socExit. Initialize networking and curl once per process.

## PC

With CMake, C11 compiler and libcurl development libraries installed:

```sh
cmake -S . -B build
cmake --build build --config Release
ctest --test-dir build -C Release --output-on-failure
```

From the SDK root run the built cursor executable with `host` or `join`. An optional room ID and private code may follow join. Do not put real private codes into shared terminal history. Launch a second client before the host demo exits after 300 ticks. Use `-DRH_WITH_CURL=OFF` for core tests without a TLS toolchain.

For a Windows-only smoke test, start an isolated development server on **127.0.0.1:41938** with HTTP loopback enabled. Run the built rh_local.exe. It creates and removes test rooms and checks private and public joins, a ninth player rejection, 1024-byte broadcasts, custom fields and recovery for every slot. It cannot test certificate handling. It is excluded from the sample and library. Never link tests/local.c into a game.

## Files

- include/relayhub.h and source/relayhub.c implement v2 requests, parsing and bounds checks.
- source/https.c implements pinned HTTPS through libcurl. It disables redirects and proxies and reuses the same easy handle for each client.
- sample/main.c and sample/motion.h implement the cursor game and packet codec.
- include/relayhub_v1.h builds optional legacy route paths and request bodies. See [Direct play](Direct-v1.md).
- [AI handoff](AI-HANDOFF.md) documents state transitions, packet encoding, integration constraints and tests.

The Windows core and loopback tests are independent of a device. Test the correct CA and hostname, wrong CA, wrong pin, renewal, sleep and reconnection on real hardware before release.
