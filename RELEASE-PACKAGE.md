# Borea release package

Version: **0.1.0-borea.2** (experimental prerelease).

This document records the historical .2 package and the local packaging process. The .2 binary predates the current source's loopback-by-default and HTTP-hardening changes; do not assume that an existing ZIP or `dist/` runtime contains those changes. Refresh the prebuilt files from current source and rerun package validation before preparing another distribution.

The archive has exactly one top-level folder:

```text
KittenRemoteControl/
  KittenRemoteControl.dll
  KittenRemoteControl.deps.json
  mod.toml
  build-info.json
  README.md
  CHANGELOG.md
  LICENSE
  NOTICE.txt
  openapi.yaml
  frontend/
    houston.html
    houston.css
    houston.js
    astronaut-cat.svg
    start-houston.cmd
    start-houston.ps1
  licenses/
```

No KSA, Brutal, Planet, StarMap, Harmony, Grapevine, or stub DLL is distributed. The game and loader provide runtime dependencies. Only the mod DLL is included. ZIP entry paths use forward slashes for Borea on different platforms; this is not a claim that the game integration was tested on those platforms.

## Build a release

Use a .NET 10 SDK, the actual game installation, and the StarMap loader installation intended for the build. StarMap 0.4.8 was used to validate the historical .2 release; that does not guarantee compatibility with other loader versions. Build and test against the exact game and loader versions intended for publication, and record those versions:

```powershell
.\build-package.ps1 -GamePath 'C:\Program Files\Ahwoo\Games\Kitten Space Agency' -StarMapPath "$env:LOCALAPPDATA\Borea\Loaders\StarMap" -RefreshPrebuilt
```

The output is `artifacts/KittenRemoteControl-0.1.0-borea.2.zip` and its `.sha256` checksum. `-RefreshPrebuilt` updates the three tracked runtime files and `build-info.json` under `dist/KittenRemoteControl`. Commit these with their source changes. Source fingerprints normalize line endings so Windows and CI checkouts agree.

`package-release.ps1` verifies the prebuilt binary and source hashes and packages them without requiring game assemblies. The GitHub workflow runs that validation and produces an artifact; it does not compile against stubs or publish a release. `test-package.ps1 -ZipPath <archive>` checks paths, metadata, required frontend files and runtime hashes.

## Install into Borea

Close the game. Open the chosen instance's mods folder from Borea. Replace the previous `KittenRemoteControl` folder with the folder from the archive, preserving any local changes separately. Keep or add this entry in the instance's `manifest.toml` (do not duplicate it):

```toml
[[mods]]
id = "KittenRemoteControl"
enabled = true
```

Launch through Borea and start the simulation. The status window shows the active ports and connected clients. REST uses localhost:8080; Telemachus uses localhost:8085. The historical .2 binary binds to all network interfaces without authentication or TLS; firewall it and never expose it to the public internet. Current source defaults to loopback; non-loopback binding requires `KRC_ALLOW_UNSAFE_LAN=true` and should be used only on a trusted private network or VPN. See the README's network guidance.

For Houston, open the installed mod's `frontend` folder, run `start-houston.cmd`, and browse to http://localhost:8000/houston.html. Keep its server window open. Python 3 is needed for this helper, not for the mod. You can also run `python3 -m http.server 8000` from that folder. For a package rebuilt from current source, set `KRC_ALLOWED_ORIGINS=http://localhost:8000` in the environment inherited by Borea before launching KSA; direct `file://` use and unlisted browser origins are rejected. The historical .2 binary predates this origin policy. Houston uses the serving host and datalink port 8085 by default.

## Publish later

See `release/RELEASING.md`, `release/RELEASE-NOTES.md`, the forum-post draft and `release/borea/KittenRemoteControl.toml.template`. A ZIP that installs manually is not automatically listed in Borea Discover. The catalogue needs a published GitHub release and a separate content-index listing.

Run the regression checks with "dotnet run --project tests/RegressionTests.csproj". They link the production transport and telemetry helpers; no substitute KSA/StarMap assemblies are used. CI runs them with a .NET 10 SDK.
