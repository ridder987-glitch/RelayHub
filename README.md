# RelayHub for Nintendo 3DS homebrew

Host 2–8 player rooms on a Windows PC and connect your own 3DS homebrew game using a C client. Players only need the compatible game build. The host can manage rooms from Windows or an Android phone.

**[Download the v1.3.0 test release](https://github.com/ridder987-glitch/RelayHub/releases/tag/v1.3.0)** · [Setup guide](Guide.md) · [C SDK](SDK/START-HERE.md) · [Protocol](SDK/AI-HANDOFF.md)

Choose **RelayHub-1.3.0-Windows-3DS.zip** under Assets for the installer and APK. GitHub’s automatically generated source archives contain the repository files.

## v1.3.0 patch notes · Emergency controls on Windows and Android

- Choose **Lockdown** to close hosted rooms, disconnect relay players and block new sessions. Approved phone administration stays available while the server is running. Use **Restore** on either device. Manual lockdown survives restarts.
- **Low** records suspicious bursts while the existing request limits slow traffic. **Medium** adds a ten-minute multiplayer IP ban and a phone alert. **Critical** can trigger automatic lockdown when sustained multi-source rejections coincide with unusually heavy connection activity, a delayed server timer or severe rejection volume.
- Open **Security → Attack protection** on Windows or **Server protection** on Android for incident history, totals by severity, the automatic lockdown switch and three sensitivity levels. Defaults are automatic lockdown on, normal sensitivity and manual restore. Optional recovery timers are 5, 15 or 30 minutes. A continuing multi-source flood can delay recovery.
- On Android, enable **Suspected attack alerts** in **Alerts & widget** and start monitoring. Critical alerts can interrupt the cooldown for lower-severity events.

**Upgrading from 1.2.0** — Wait for rooms to empty, exit RelayHub from the tray and run RelayHubSetup.exe under the same Windows account. Choose **Repair / update** and install RelayHub.apk over the previous public app. No game or SDK changes are required. [Protection guide](Guide.md#run-and-moderate-the-server)

**Limits** — This detects suspicious activity reaching RelayHub. Shared addresses can cause false positives. Direct peer matches can continue after their listing closes. An attack that saturates the internet connection can also prevent phone access and alerts.

**Testing** — Local checks passed for synthetic incident escalation, timer recovery, persistent lockdown, authenticated administration, room expiry and relay reconnection. All 29 automated public Android tests passed. This release has not been tested on a physical Android phone, on physical consoles or during a real DDoS attack.

## v1.2.0 patch notes · Reconnection and room details

- **Reconnect after a brief interruption.** Two-player WebSocket games can opt into a 60-second recovery window. In v2 rooms for 2–8 players, the C SDK can recover the same slot from the same IP within 60 seconds of the last accepted request. Other members can keep playing during a guest outage.
- **Show game details in the room browser.** Public hosts can share up to four numbers, such as map, difficulty, round or game mode. The detailed browser includes full rooms. Private rooms stay hidden.
- **Manage rooms from Windows and Android.** Select a room to see game details, reconnecting players and direct-play listings. Removing a direct listing leaves peer gameplay running.
- **Check a LAN setup.** Game Manager now checks the configured address, TCP listener and TLS certificate name and dates. Test from a second device to confirm reachability.
- **Integrate with the updated C SDK.** The cursor sample demonstrates custom fields and opt-in recovery. Session recovery restores a connection or slot. The game must exchange fresh state. Server restarts, expired sessions and deliberate exits require a new session.

**Upgrading** — Wait for rooms to empty, exit RelayHub from the tray and run RelayHubSetup.exe under the same Windows account. Choose **Repair / update** and install the new public APK over the previous one. Existing games can keep using their current protocol. Developers should re-export the SDK and rebuild with matching headers and sources to enable the new features. [Integration guide](Guide.md#integrate-an-existing-game)

## v1.1.1 patch notes · .NET 10 LTS

The Windows server and installer now bundle .NET 10 LTS (10.0.16). No separate .NET installation is required. The multiplayer protocol and C SDK interface are unchanged. Existing v1.1.0 games need no changes.

Android v1.1.1 shows the app and server versions under **Server details**. On older servers, only the app version appears.

**Upgrading from v1.1.0** — Wait for rooms to empty, exit RelayHub from the system tray and run RelayHubSetup.exe under the same Windows account. Choose **Repair / update**. Install RelayHub.apk over the previous public app. [See the setup guide](Guide.md#install-on-windows).

## v1.1.0 patch notes · Per-game controls

Windows and Android administrators can now save rules for each game ID and protocol version. Set players per room (2–8), concurrent rooms and total players. Independently allow new rooms, private room creation and guest joins.

For example, a four-player game with three rooms and a total limit of ten can have two full rooms and two players in the third. Lowering limits leaves existing matches intact. Legacy two-player games still need game-side changes to support larger groups.

**Upgrading from 1.0.0** — Wait for rooms to empty, exit RelayHub from the tray and choose **Repair / update** in the new installer under the same Windows account. Install the new APK over the previous public app. Existing games retain their defaults until you save a rule. [Read the operating guide](Guide.md#run-and-moderate-the-server).


## Get started

1. **Server owners** — Extract the release ZIP and run RelayHubSetup.exe on Windows x64. Choose a host name or IPv4 address. For Internet play, forward TCP 41648 or the port you selected to the host PC.
2. **Developers** — In Game Manager, export a kit for your game ID and protocol version. Build the [cursor sample](SDK/sample/main.c) with the exported configuration before integrating your game. The repository template uses a placeholder address.
3. **Players** — Use the same game build, then host or join a room. Private rooms require an ID and a separate invitation code.

For guided setup, upload the release ZIP to ChatGPT and paste the message in [00-START-HERE.txt](00-START-HERE.txt). Keep credentials, keys and personal configuration private.

## What RelayHub handles

- Public discovery, private invites and a 2–8 player relay. [Legacy two-player direct handoff](SDK/Direct-v1.md) uses a separate protocol.
- Automatic TLS certificate renewal, a Windows dashboard and optional Android administration.
- Player moderation, live traffic, latency and connection history.

Your game implements its multiplayer interface, game rules and state synchronization. Unmodified commercial games cannot connect automatically.

## Testing and feedback

**Original server:** Two-player multiplayer was tested successfully on physical Nintendo 3DS hardware.

**RelayHub v1.2.0** — Local tests covered two-player WebSocket recovery, eight simulated group members, room metadata, expiry, legacy clients, moderation, LAN checks and installer extraction. All 19 automated Android tests passed. The updated C core compiled for ARM and ran in Windows tests.

**RelayHub v1.1.1** — Local checks passed for eight simulated players over HTTPS, private invitations, room limits, session expiry, certificate rotation, phone administration and installer extraction. All 18 Android automation tests passed.

**Standalone RelayHub v1.0.0:** Eight C clients exchanged messages over HTTPS in a local Windows test. Local checks also covered room capacity, private invitations, session expiry and TLS certificate renewal. All 16 automated Android tests passed.

**Still to verify:** The SDK demo compiled to ARM object files. A complete 3DS build and console tests of the standalone release are pending, including sessions with three to eight physical consoles. A clean Windows installation, physical Android devices and public Internet play also remain unverified.

The Windows installer is unsigned.

When reporting issues, include your platform, version, steps to reproduce and what you expected. Remove IP addresses, invite codes, tokens and credentials from screenshots or logs.

## Source and build

The Windows server is at the repository root. [Installer](Installer), [Android](Android) and [SDK](SDK) contain the setup program, companion app and client library. See [BUILD.md](BUILD.md) for build commands and dependencies.

**AI disclosure** — ChatGPT and Codex were used extensively to develop the server, Android app, SDK, tests and documentation. This is a test release. Please review the source and verify behavior before hosting on the public Internet.
