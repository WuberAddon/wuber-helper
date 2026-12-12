# Wuber Helper — Microsoft Store Listing Draft

## Short description
Open-source companion tray app for the Wuber World of Warcraft addon. Syncs the shared rider and driver list into your addon data folder.

## Description
Wuber Helper is a lightweight, open-source Windows tray app for the Wuber World of Warcraft addon. It fetches the shared list of characters for your realm type and faction into a data file inside Interface/AddOns/WuberHelper, and reads Wuber's saved file after you log out or /reload. It never touches the running game, and needs no account and no login.

### How it works
1. Open Wuber Helper and let it find your World of Warcraft folder.
2. Tick the characters you want to list, pick their realm type and side if asked, and select **Join the Wuber list**.
3. The app updates your local addon data file automatically in the background.

### What it reads and sends
Wuber Helper reads `WTF/Account/<account>/SavedVariables/Wuber.lua` as plain text (never executed). It never sends your account folder name, file paths, gold, rides, notes, blocks, favourites, chat, or anything from any other addon.

Only five things are sent:
1. **Your ticked characters:** character name, realm type, faction, and role (`driver`, `rider`, or `clicker`).
2. **Your unticked characters:** character name, realm type, and faction, only so the list can take them off.
3. **Drivers your Wuber heard who are already on the list:** character name, realm type, faction, when they were heard open, and place.
4. **A random install number** created once on your PC, used to tell installs apart, enforce daily limits, and remove everything your install added.
5. **Feedback you send from inside the game:** only when you press **Send** in Wuber's **Send feedback** box. It carries your words, your Wuber version, when you wrote it, a message number and your install number. It goes after you log out or `/reload`, and is posted to a private Discord channel that only the maintainer reads. Nothing is sent while the Helper is paused.

### Public vs private data
- **Public list files:** character name, role, when last heard open, and place, per realm type and faction.
- **Kept privately by the service:** the day each name was last confirmed, your install number scrambled with a salted hash (never the raw number itself), removals, and daily send counts per scrambled install number. No network addresses are stored in the database or logs.

### Timing and leaving
- A change is on the list within a few seconds. While World of Warcraft is running, your Helper checks for changes about once a minute (it looks at the names of running programs only to see whether the game is open). The game loads them at your next login or `/reload`.
- If a quick update is ever missed, the list is rebuilt anyway within **15 minutes**.
- Any character not confirmed by a Helper for **30 days** is removed automatically.
- You can leave at any time by unticking characters, selecting **Take all my names off**, turning off **List me** in Wuber inside the game, or using **Take me off** on the website.

## What's new in this version
- Characters no longer show twice when an account folder was copied.
- New characters appear without restarting the Helper.
- "Show me your World of Warcraft folder" now works with any folder inside the game folder.
- The list now reaches the game even when its files were marked read-only.
- Saved files edited in a text editor are now read.
- Long character lists now scroll, so the buttons stay in view.
- Character names are now shown with capitals.

## Links
- **Privacy policy URL:** https://wuber.io/privacy/helper/
- **Website:** https://wuber.io/helper/
- **Source code:** https://github.com/WuberAddon/wuber-helper
