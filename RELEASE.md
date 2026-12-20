# Releasing the Wuber Helper

How a Helper release is made (the steps 1.1.4 and 1.1.5 followed), with the website picture added from 1.1.6.

1. **Release branch.** `release/<x.y.z>` from `origin/main`, with the PRs it carries merged in (merge commits, no force-push).
2. **Version.** Bump it everywhere the last release did: `app/WuberHelper/WuberHelper.csproj` (`<Version>`),
   `app/WuberHelper/app.manifest` (`x.y.z.0`), `app/msix/AppxManifest.xml` (`x.y.z.0`) and the manifest version test in
   `app/WuberHelper.Tests/WindowTests.cs`.
3. **Notes.** Player text in `app/RELEASE-NOTES.md` (and `app/STORE-LISTING.md` / `app/DOWNLOAD.md` when what the app sends
   changes). Plain words, for players only.
4. **Checks.** `dotnet test app/WuberHelper.sln` (SDK 10) passes on the release branch.
5. **Build.** `dotnet publish app/WuberHelper/WuberHelper.csproj -c Release -r win-x64 --self-contained -p:PublishSingleFile=true
   -p:EnableCompressionInSingleFile=true -p:Version=<x.y.z>`, then the zip and its `.sha256`, and `app/msix/build-msix.ps1 -MakeUpload`
   for the Store (the same steps as `.github/workflows/release.yml`). A `v<x.y.z>` tag runs that workflow and makes a draft release.
6. **Website picture.** From the release build, make the picture of the main window for the website:

   ```
   WuberHelper.exe --screenshot helper-window.png --wuber-version <newest Wuber version>
   ```

   It opens the real main window off screen with made-up sample characters only (it never reads the game folder, the
   settings or the send log), draws it at 100% scale, saves the PNG and exits. Convert it to WebP, 960 px wide with the same
   aspect, and open a pull request on the Wuber repository replacing `site/assets/img/helper-window.webp` (and the picture's
   `width`/`height` in `site/pages/helper.html` when they change). Look at the picture before the PR: sample names only,
   nothing cut off. The maintainer's PC has a job tool, `helper-site-shot.py`, that does this whole step, site tests and
   gate included. The release workflow also renders the picture and keeps it as the run's `helper-window` artifact.
7. **Release PR and draft release.** Open the release PR (not merged until the maintainer says the release goes out) and a
   draft GitHub release with the zip, `.sha256`, `.msix` and `.msixupload`. Publishing, the tag, the Store submission and
   the "latest version" change for the list service are the maintainer's.
