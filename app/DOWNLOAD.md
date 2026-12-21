# Download the Wuber Helper

The Wuber Helper is a small open-source tray app for Windows and Linux for the Wuber World of Warcraft addon. It fetches the shared list of characters for your realm type and faction into a data file in `Interface/AddOns/WuberHelper/`, and reads Wuber's saved file after you log out or `/reload`. It never touches the running game, and needs no account and no login.

## How to install

1. Download the zip from the release page.
2. Unzip it anywhere and run `WuberHelper.exe`. When Windows warns, choose **More info**, then **Run anyway**.
   We are in the process of getting a certificate, so soon the app will not need this step.
3. It finds your game folder. Tick your characters and press **Join the Wuber list**.

### On Linux

The Helper runs on Linux with glibc or musl, x64 or arm64, on X11, and on Wayland with XWayland. It needs no libicu and no GTK.

1. Download the tarball for your PC from the release page: `linux-x64` for most PCs and the Steam Deck, `linux-musl-x64` for Alpine and other musl systems, `linux-arm64` for ARM.
2. Unpack it anywhere and run `./wuber-helper`.
3. It finds the game however you installed it: plain Wine, Lutris, Bottles, Heroic, Faugus, PlayOnLinux, CrossOver, or Battle.net added to Steam, also from Flathub or Snap and on another drive. While World of Warcraft is running it is found wherever it is. If neither works, press **Show me your World of Warcraft folder**.

Without a system tray (GNOME without the AppIndicator extension), run `./wuber-helper` again to bring its window back.
To check the download, run `sha256sum WuberHelper-<version>-linux-x64.tar.gz` and compare it with the `.sha256` file.

## What it reads, and what never leaves your PC

The Helper reads `WTF/Account/<account>/SavedVariables/Wuber.lua` as plain text (never executed) and picks out only your character entries, sightings of drivers already on the list, and any feedback you typed in Wuber.

It never sends your account folder name, file paths, gold, rides, notes, blocks, favourites, chat, or anything from any other addon.

## What it sends

1. **Your ticked characters:** character name, realm type, faction, and role (`driver`, `rider`, or `clicker`).
2. **Your unticked characters:** character name, realm type, and faction, only so the list can take them off.
3. **Drivers your Wuber heard who are already on the list:** character name, realm type, faction, when they were heard open, and place.
4. **A random install number** created once on your PC, used to tell installs apart, enforce daily limits, and remove everything your install added.
5. **Feedback you send from inside the game:** only when you press **Send** in Wuber's **Send feedback** box. It carries your words, your Wuber version, when you wrote it, a message number and your install number. It goes after you log out or `/reload`, and is posted to a private Discord channel that only the maintainer reads. Nothing is sent while the Helper is paused.
6. **Which Wuber chat channels worked**, for the realm type and faction of your listed characters. The Helper also shares which Wuber chat channels were working for your realm type and faction, so other players join the right one. It sends channel names only, never your characters or chats.
7. **Which realm type each game server is:** for your saved characters that have a realm type, the game's server number and that realm type. Never the character's name. Once three or more installs agree, the server number and realm type go into a public table that helps Wuber 2.9.0 and later tell your realm type by itself.

## What anyone can see vs what the service keeps privately

- **Public (anyone can read the list files):** character name, role, when last heard open, and place, per realm type and faction. For each realm type and faction also the name of the Wuber chat channel that works and the names of those that do not. A table of game server numbers and their realm types, made from what three or more installs agree on.
- **Kept privately by the service:** the day each name was last confirmed, your install number scrambled with a salted hash (never the raw number itself), removals, and daily send counts per scrambled install number. Which channel names each install last reported, for 7 days. Which realm type each install last gave for each server number, for 60 days. No network addresses are stored in the database or logs.

## How long a change takes

- A change is on the list within about a minute. Your Helper checks for changes when World of Warcraft starts, then every 15 minutes while it runs, and every three hours while it is closed (it looks at the names of running programs only to see whether the game is open; on Linux it also reads the game's own Windows path and Wine prefix, to find the game folder). The game loads them at your next login or `/reload`.
- If a quick update is ever missed, the list is rebuilt anyway within **15 minutes**.
- Copies already packaged inside addon downloads stay until the next addon release.
- Any character not confirmed by a Helper for **30 days** is removed automatically.
- A character marked **"Taken off on wuber.io"** stays off until you tick it again in your own Helper.

## How to leave (five ways)

1. Untick the character in the Helper, or press **Take all my names off**.
2. Turn off **List me** in Wuber inside the game.
3. Use **Take me off** at [wuber.io/privacy/helper/](https://wuber.io/privacy/helper/).
4. Uninstall the Helper or stop using it (names not confirmed for 30 days are removed automatically).
5. Ask on [Discord](https://discord.gg/FH6d3977nS).

## Windows will warn: the file is not signed yet. Check it first:

The app is not code-signed yet (we are getting a certificate; see [CODE_SIGNING.md](../CODE_SIGNING.md)), so Windows SmartScreen shows a warning when you run it. Before clicking **More info** and **Run anyway**, verify the zip against this release:

1. **Check the SHA-256 checksum** in PowerShell and compare it with the `.sha256` file on this release page:

   ```powershell
   Get-FileHash WuberHelper-<version>.zip -Algorithm SHA256
   ```

2. **Check the build record** against the public source repository using the GitHub CLI:

   ```powershell
   gh attestation verify WuberHelper-<version>.zip -R WuberAddon/wuber-helper
   ```

Source code: [github.com/WuberAddon/wuber-helper](https://github.com/WuberAddon/wuber-helper)
