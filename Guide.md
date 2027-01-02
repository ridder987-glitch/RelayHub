# RelayHub
Windows hosting and multiplayer integration for 3DS homebrew

## Choose your starting point
One Windows PC hosts rooms. A developer adds the network client to a game they can edit and rebuild. Players install the updated game. The installer alone cannot add online play to unmodified games or cartridges.

- Server owner • Follow sections 02–04 and give your developer the exported kit. Section 09 covers Android administration.
- Developer • Use section 05 for ChatGPT or go straight to sections 06–08 for manual integration and tests.
- Player • Use the same compatible game build as the host. Choose Host on one device and Join on the others. For private games, ask for the room ID and invitation code. Players do not need administrator access.

### Inside this ZIP
- 00-START-HERE.txt gives you the first message to send with this ZIP.
- RelayHubSetup.exe installs the Windows x64 server, a copy of the APK, the developer kit and a text guide.
- Android/RelayHub.apk is the optional administration app for Android 8 or newer. Install it over the prior public version. After signing in, open Server details to see the app version and, on v1.1.1 or newer servers, the server version.
- Developer SDK contains a C client, cursor sample, protocol references and tests. This template has placeholder settings. Use Game Manager to generate a configured copy.
- ChatGPT/START-WITH-CHATGPT.txt contains a reusable prompt and file checklist.
- SHA256SUMS.txt lists file hashes. This Windows test release is unsigned. Only install a trusted copy.

## Install on Windows
1. Choose Extract All on this ZIP. Sign in to the Windows account that will host the server and run RelayHubSetup.exe from the extracted folder. The installer and server include .NET 10 LTS. No separate .NET installation is required.
2. Enter a bare hostname or IPv4 address. Leave out the https prefix, port, path and trailing slash. For Internet play use a DNS name pointing to your public IPv4 or choose Detect public IP. A stable hostname makes future IP changes easier. For LAN-only play enter the PC's local IPv4 from ipconfig.
3. Use TCP 41648 unless you need another available port in the range 1024–65535. Port 41647 is reserved. Use the selected port everywhere below.
4. Choose whether to start at Windows sign-in. The account must sign in after a reboot. The dashboard attempts to recover after a crash. The optional firewall rule applies to Private networks and requires administrator approval.
5. Choose Install, accept the launch prompt and check for Listening and your HTTPS port. Reopen RelayHub from the desktop or Start menu. The installation folder is %LOCALAPPDATA%\Programs\RelayHub.

## Connect across networks
### Local Wi-Fi or LAN
Open Game Manager and choose Check LAN. This read-only check compares the configured address with active adapters, looks for a matching TCP listener and checks the certificate name and dates. It cannot tell whether another device can actually connect. Test on a second device before changing network settings.

1. Open a command prompt and run ipconfig. Find the IPv4 address of the adapter connected to the router. Reserve that address in the router's DHCP settings.
2. Confirm that Wi-Fi clients can reach the PC. Guest networks sometimes isolate devices. Check that the active Windows network profile matches the firewall rule.
3. For a LAN-only setup use the LAN address at installation. For a public server on home Wi-Fi, some routers cannot loop traffic back through their public address. Use local DNS pointing the hostname at the PC, or use the certified LAN URL from SERVER.txt in RH_SERVER_URL for a local build. Retain the original CA and pin.

### Internet play
1. Point the DNS name at your public IPv4 if applicable. In the router's port forwarding page, forward TCP 41648 to the hosting PC's reserved IPv4 on TCP 41648. Substitute your chosen port on both sides. The v2 relay requires no additional UDP port.
2. Check Windows firewall access on the host. Setup leaves router settings to the owner. Never forward traffic to an unrelated PC.
3. Test with a compatible client on another Internet connection. A paired phone on cellular can verify remote administration. Test joining a game separately. An IP lookup or same-network test alone cannot confirm Internet access.
4. If the router's WAN IPv4 is private or differs from the detected public IPv4, check for a second router or carrier-grade NAT. Ask your ISP about inbound public IPv4 if necessary.

## Export a game kit
1. Open Game Manager / Pair phone on the Windows dashboard. Check the host, LAN address and port before exporting.
2. For your first test use Game ID cursor_demo and Version 1. Each ID and version gets its own room list. Choose 1–32 lowercase letters, digits, dashes or underscores. Version is the multiplayer protocol version.
3. Choose Export 3DS integration ZIP and save outside the installation folder. Transfer that ZIP to the developer. It includes SERVER.txt, the server's public certificate, include/relayhub_config.h, sample code and guides. It excludes private keys and phone credentials.
4. Once the sample works, export again with your actual game's unique ID. Increase the protocol version whenever incompatible multiplayer changes would prevent older clients from playing safely.
5. Confirm that RH_SERVER_URL points to the intended host, RH_SERVER_PIN contains the server key pin and the game and version match. If you see example.invalid, you have the unconfigured template.

## Work with your own ChatGPT
ChatGPT can help implement the connection in your game. No ChatGPT account, API key or subscription is required to run the server or play. ChatGPT has no automatic connection to this installation.

1. Open a chat with file support or a coding workspace with access to your game project. Make a backup or a separate development branch.
2. Attach the configured ZIP exported in section 04 and the game source you can share. If the chat cannot read a ZIP, extract it and attach START-HERE.md, AI-HANDOFF.md, the client headers and sources, the sample and your game's build and networking files.
3. Read ChatGPT/START-WITH-CHATGPT.txt. Complete the game details, copy the prompt into the chat and name the game project. If the assistant can only read attached files, ask for a patch and build commands.
4. Review the changes. Test in section 08 before distributing a game build. A chat cannot verify hardware it cannot access.

### Share only what the helper needs
The configured kit contains the server address, LAN address, public CA and key fingerprint. Review the information before uploading it. To keep addresses private, supply the template for initial coding and replace the config header and CA files locally using your export. Never share the server data folders, credentials, private keys, signing keys, live tokens, phone approvals or player logs.

## Build the sample
### 3DS homebrew
1. Install the 3DS development tools from the [devkitPro Windows installer](https://github.com/devkitPro/installer/releases), including devkitARM, libctru and make. Extract the configured kit into a short path without spaces. Open the devkitPro MSYS2 shell in the folder containing Makefile.
2. Install the 3DS curl package and dependencies. See the [devkitPro package recipe](https://github.com/devkitPro/pacman-packages/blob/master/3ds/curl/PKGBUILD). Run these commands.

    pacman -S --needed 3ds-curl 3ds-mbedtls 3ds-zlib
    make

3. If the TLS backend differs, adjust CURL_LIBS in Makefile. Use an ARM build supporting CA validation and [public key pinning](https://curl.se/libcurl/c/CURLOPT_PINNEDPUBLICKEY.html). Desktop libraries cannot be linked into the 3DS program.
4. Copy cursor.3dsx to /3ds/RelayHub/cursor.3dsx on each console's SD card. Connect Wi-Fi and set accurate clocks. Open the sample in Homebrew Launcher.
5. Press A on one device to host. Press B on another to join the first compatible public room. Move with the D-pad and compare coordinates on both screens. Press START to leave. Host exit ends the room.

### Optional PC test
With CMake, a C11 compiler and matching libcurl development libraries, run the following from the exported kit root.

    cmake -S . -B build
    cmake --build build --config Release
    ctest --test-dir build -C Release --output-on-failure

Run one command in each of two terminals from the kit root so relayhub.pem is found. Start the guest promptly. The host runs for 300 ticks. Some generators place cursor directly under build.

    .\build\Release\cursor.exe host
    .\build\Release\cursor.exe join

For core parser tests without curl, add -DRH_WITH_CURL=OFF to the first CMake command. This skips the HTTPS sample.

## Integrate an existing game
### Project files
1. Keep a working copy of the original game. Preserve single-player, LAN and existing Direct IP modes. Keep your own main function.
2. Copy include/relayhub.h, include/relayhub_config.h, source/relayhub.c and source/https.c into the matching folders. Add the two C files to the build and include to your header path. C++ games can use the C interface.
3. Include romfs/relayhub.pem in the game's RomFS. Merge the curl, TLS, zlib and libctru options from Makefile. Initialize RomFS, SOC and libcurl once. Reuse existing initialization. See sample/main.c for the aligned SOC buffer and cleanup.

### Menu and network loop
1. Give a dedicated worker ownership of one rh_client allocated statically or on the heap. Keep rendering independent of network calls. Use rh_open with the exported URL, pin and CA path, then rh_init with the transport, game ID and version. Check every result.
2. Connect Host to rh_create. Choose a name, public or private access, and capacity from 2 through 8 including the host. Display the session ID and invitation code for private rooms. Keep the session token secret.
3. Connect Browse to rh_list. Display name and occupancy. Connect Join to rh_join with the selected ID and private code if needed. Up to 30 compatible open public rooms appear.
4. Record session.slot and session.capacity. Slot 0 is the host. Run rh_sync every 100–200 ms even while waiting. Poll with an empty payload. Copy received bytes inside the callback before returning. Use the membership mask to remove departed players.
5. Connect Leave to rh_leave. Close the transport with rh_close. Clean up curl, SOC and RomFS after all users are finished. After a deliberate leave, server restart or session expiry, start a new session.

### Optional room details and recovery
- On v2, use rh_create_with_fields and rh_set_fields to publish up to four signed 32-bit numbers such as map, difficulty or round. Use unique keys of 1–12 characters starting with a lowercase letter and continuing with lowercase letters, digits or underscores. Keep secrets and player information out of these public fields. Use rh_list_details to include full rooms and disable Join for full entries. Private games stay hidden.
- To enable automatic recovery on v2, call rh_auto_resume(client, 1). If rh_sync returns RH_RESUMED, exchange a fresh game snapshot on the next sync. Never replay an action whose delivery is uncertain. Retry temporary connection errors with a short delay. The same IP and valid bearer are required within 60 seconds of the last accepted request. An expired host ends the room. Other players may continue during a guest outage.
- For two-player v1 WebSocket recovery, both players opt in on their initial relay connections. Follow the handshake and 60-second reconnect flow in Direct-v1.md. The separate direct mode can keep its public listing alive while the game handles peer traffic.
- Re-export your kit and rebuild with matching headers and C sources to use these features. Keep session credentials in memory. Your game handles state restoration, reward deduplication and multiplayer compatibility.

### Game logic and limits
Start with sample/motion.h. Replace the three-byte demo position with your own packet format. Define packet type, revision, tick, sequence and field sizes. Have the host validate input and send authoritative snapshots. Check sender slots and lengths. Ignore impossible actions and stale packets. Reset state when a slot is reused.

V2 broadcasts each message to all other members. Each payload has a 1,024-byte limit. The relay buffers 32 frames per recipient and drops the oldest on overflow. Send regular complete snapshots. Sync, resume and field updates share a limit of 30 requests per second per member. A player expires after 60 seconds without an accepted request. Your game implements rules, accounts and anti-cheat.

For two-player Direct IP handoff, read Direct-v1.md. V1 uses a separate API and optional WebSocket relay. Its C helper prepares requests only. Your game handles sockets and WebSockets. Use v2 for more than two players. AI-HANDOFF.md gives packet layouts, state transitions and error handling.

## Test before sharing
1. Host and join with matching game versions. Move both players and check state in both directions. Verify occupancy in Windows.
2. Check that an incompatible game ID or version cannot join. Confirm that a private room is hidden, rejects a wrong invite and accepts the correct one.
3. Fill the room to your chosen limit. Confirm the next join is refused. Have a guest leave and rejoin. Old player state should disappear on slot reuse.
4. Test a guest kick, host exit, lost Wi-Fi, sleep and resume. Verify clear messages and responsive gameplay.
5. Repeat on real consoles across two networks. Test a full match, including late arrivals and high latency. Give players the updated game and connection instructions. Keep administration access private.

## Pair an Android phone
1. In the RelayHub dashboard, open Settings. Enter a username and unique 15–128 character password, confirm it and choose Save login. The first successful enrollment closes registration.
2. Transfer Android/RelayHub.apk to your phone or use Find APK in Game Manager. Install the trusted copy. If Android asks for permission to install from that source, limit permission to this installation.
3. Scan the Game Manager QR code with a compatible scanner. Alternatively, use Copy link, paste under Servers in the app and choose Review pairing link. Enter manually is also available.
4. Compare the address, port and all 64 hexadecimal characters of the SHA-256 fingerprint. The PC shows two lines. Only proceed if they match. Choose Save and select and sign in. Biometric login is optional.
5. For another device, select Allow next phone in Windows immediately before signing in. Use Block new phones to cancel. Review Approved phones and revoke lost devices.
6. Use Alerts & widget for monitoring and notifications. Add the widget from the Android home screen. Test on cellular while the PC runs. Monitoring depends on connectivity and background permissions.

## Run and moderate the server
Select a room in Windows or tap one in the Android app to see its details. Reconnecting means a v1 relay is held or a v2 player has been inactive for at least 10 seconds. A Direct listing reports peer play. Removing the listing leaves the peer connection running.

- Rooms shows occupancy and lets you close a match. Players shows individual connections. Kicking a v2 guest lets others continue. Removing the host closes the room.
- Security manages temporary and permanent IP bans and the activity log. A shared IP can affect multiple players.
- Statistics, Uptime and Health show latency, activity, traffic, connection history and resource use. Direct matches that leave the server have no live relay ping.
- Stopping hosting ends matches and pauses game traffic. With phone access enabled the running process can still accept remote start. Exiting from the tray or shutting down Windows requires local recovery.

### Emergency lockdown and attack protection
Choose Lockdown in the Windows or Android header and confirm. This closes rooms, disconnects relay players and blocks new sessions. A direct peer game can continue outside the server. The server remembers lockdown across restarts. Start cannot override it. Choose Restore from Windows or your approved phone and have players rejoin. Keep the process running and phone access enabled for remote administration.

In Windows, open Security and choose Attack protection. On Android, choose Server protection. Use either screen to review the last 60 events, cumulative incident counts and settings. The counts track detected bursts, ban batches and critical incidents. They do not count unique people. Security shows individual active bans. A shared IP can affect multiple players.

- Low records suspicious rejections, including repeated invalid credentials or rate-limit violations. Existing per-address request limits remain active.
- Medium temporarily bans an offending address from multiplayer for ten minutes. An existing permanent ban stays in effect. Check active bans and remove an incorrect ban if needed.
- Critical checks for sustained activity from multiple addresses over three consecutive ten-second windows. At least two windows must also show a high connection rate, a delayed server timer or severe rejection volume. A single address cannot trigger automatic lockdown.

Automatic lockdown starts enabled with Normal sensitivity. Low sensitivity requires stronger evidence. High sensitivity reacts sooner and can increase false alarms. Disabling automatic lockdown keeps logging, temporary bans and alerts active.

Recovery defaults to manual. Choose 5, 15 or 30 minutes to automatically reopen after an automatic lockdown. A continuing multi-address burst can postpone reopening by one minute at a time. Changing an active recovery timer restarts the countdown. Selecting manual recovery or disabling automatic lockdown cancels scheduled reopening. A manual lockdown always requires Restore.

For phone notifications, open Alerts & widget, select Suspected attack alerts, allow Android notifications and start monitoring. Save alert choices if already monitoring. Repeated alerts are grouped. More severe events can still notify you during the cooldown. Keep the phone connected. Review history if monitoring was interrupted.

These are signs of potentially abusive traffic, not proof of an attack. The server cannot stop an upstream bandwidth flood or guarantee phone access when the connection is congested. Contact your internet provider for help with a saturated connection.

### Per-game controls

Open Game Manager in Windows or Manage games in the paired Android app. Select an entry or enter the exact game ID and numeric protocol version. Save to apply changes on the server. Use version 1 for legacy two-player rooms. The same ID and version share one set of limits across both protocols.

- Players per room (2–8) sets the largest room clients may request. Match the capacity in your game to this limit. A larger request is rejected. A higher value cannot expand a two-player game.
- Concurrent rooms limits how many rooms can exist at once. Total players limits combined occupancy, including hosts and reserved seats. Zero removes that individual limit. Server safety limits still apply.
- Hosting controls new room creation. Private rooms controls new private room creation. Guest joins controls new guests in existing rooms. Turn off both hosting and guest joins to freeze new admissions for a game.
- Current players can finish when you lower limits. Close a room separately to end its match. Removing a rule restores defaults. Other IDs and versions continue with their own rules.
- A game ID identifies the room list. It does not authenticate a client. Direct connections outside the server remain under game control.


## TLS, updates and removal
### Automatic certificates
Setup creates a private certificate authority for this Windows user and a one-year server certificate. The listener checks at startup and every 12 hours. Within 30 days of expiry it renews the certificate using the same key. To test manually, select Renew TLS certificate now while hosting and reconnect a client. Routine renewal preserves the client pin.

The SDK uses the public CA and pinned server key. The phone pairs with that key. A web browser may display a trust warning. Keep verification enabled. No system-wide CA installation is needed. Plan to replace the 15-year CA before its final year and redistribute trust settings.

### Maintenance
1. Wait for rooms to empty. Exit RelayHub from the tray. Run the new installer under the same Windows account and select Repair / update. Review the address, port and sign-in settings.
2. The network monitor uses api.ipify.org for public IP checks and may use www.microsoft.com to check connectivity. It reports address changes. Update DNS yourself. Rerun Setup and refresh the affected kits and phone profiles if the configured address, certified LAN address, port or identity changes.
3. Keep private backups of %LOCALAPPDATA%\RelayHubData and %USERPROFILE%\.relayhub. These contain identity, statistics or phone approvals. Windows protects keys for the account. Copying the folders alone cannot migrate the identity to another PC. New identities require fresh kits and phone pairing.
4. To uninstall, exit the server and use Windows Installed apps. Setup retains server data and approvals. Remove router forwarding if you stop hosting permanently. Remove the Android app separately.

## Troubleshooting
- No public rooms. Check game ID, version, selected host and room capacity. Private and full rooms are hidden. The host must keep syncing.
- Local works but remote fails. Check DNS, TCP forwarding, reserved LAN address, Windows firewall profile and upstream NAT. Retest on cellular.
- Remote works but home Wi-Fi fails. Check router loopback, local DNS, client isolation and the certified LAN address.
- TLS error or RH_IO. Verify clocks, URL, CA path, RomFS packaging and pin. Re-export from the correct host after address or identity changes. Never bypass certificate checks.
- Phone denied. Check Save login, username and Approved phones. A reinstalled app may require Allow next phone.
- Port unavailable. Exit duplicate instances or pick a free port. Change the router and client settings too.
- HTTP 403 means access was denied or a session ended. Rejoin if appropriate. HTTP 404 means unavailable or mismatched room details. HTTP 409 can indicate a full room or an admission limit. Check game rules and requested capacity. HTTP 429 means slow down and retry later. HTTP 503 can mean hosting is paused or locked. Check the dashboard before retrying.
- Missing relayhub.pem. Export a configured ZIP through Game Manager. The distribution template contains no host identity.

## Release checks and limitations
Local tests covered eight simulated players, private invites, room limits, phone API commands, certificate renewal and two Windows C clients exchanging movement over HTTPS. The installer extraction test compares each file with its source.

The sample files compiled to ARM objects. Linking a complete 3DS executable, running it on consoles, testing a clean Windows installation, pairing physical Android hardware and testing public Internet connectivity remain unverified. Test on your devices and networks before production use.
