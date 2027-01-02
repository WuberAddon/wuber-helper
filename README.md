# Wuber Helper

Wuber Helper is an optional companion app and list service for the Wuber World of Warcraft addon that lets players add their characters to the shared Wuber list, remove them at any time, and fetch the current list for their realm type and faction. Licensed under GPL-3.0.

## Mac

The Mac app lives in `app/WuberHelper.Mac` and shares `app/WuberHelper.Core` and `app/WuberHelper/Shared` with the Windows app. It sits in the menu bar.

1. Build it with the .NET 10 SDK: `app/WuberHelper.Mac/build.sh` (Apple silicon), or `build.sh osx-x64` (Intel).
2. Drag `app/WuberHelper.Mac/dist/Wuber Helper.app` to Applications and open it.

The game folder is found through Spotlight, also on another disk. Settings and the send log are in `~/Library/Application Support/WuberHelper`. Tests: `dotnet test app/WuberHelper.Mac.Tests`.
