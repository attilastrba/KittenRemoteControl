# Changelog

## Unreleased

- Default both HTTP servers to loopback; require an explicit setting for non-loopback access and restrict browser origins to configured entries.
- Add session-only in-game controls for LAN binding and allowed browser origins, with live listener status and rollback reporting when a rebind fails.
- Validate HTTP framing and request sizes, reject unsupported transfer encodings, and cancel queued control work safely on timeout or unload.
- Serialize control changes on the game thread, validate Telemachus inputs and scaling, and report failed or stale commands instead of acknowledging them as successful.
- Report uncertain stage delta-v as unavailable, track an observed stage peak rather than implying ignition delta-v, and display negative periapsis values in Houston.

These source changes are not included in the historical 0.1.0-borea.2 package. Refresh and validate the prebuilt runtime against the current source before making a new package.

## 0.1.0-borea.2 — 2026-11-01

- Use the body's mean radius consistently for REST and Telemachus orbital elevations.
- Reset stage delta-v peak tracking when the craft/stage changes, no craft is available, or the mod unloads.
- Cancel and close accepted HTTP clients at shutdown and wait for executing handlers before returning.
- Time out incomplete requests after 15 seconds and discard queued main-thread commands on unload.
- Add regression checks for telemetry helpers, craft switching, fragmented HTTP, CORS, shutdown, timeouts and restart; run them in CI.

Build and regression checks passed. The previously running game was not restarted for this revision; these checks do not establish new in-game or Wine/CrossOver validation.

## 0.1.0-borea.1 — 2026-10-31

Experimental Borea compatibility prerelease, based on `fix/wine-httplistener-tcp-server`.

- Build against actual KSA 2026.10.25.5707 and StarMap API 0.4.8 assemblies on .NET 10.
- Correct the immediate-load callback signature and declare the mod entry assembly.
- Preserve the TCP REST server, Telemachus datalink, MicroBlocks protocol, in-game status window and Houston dashboard.
- Package the dashboard and a Windows startup helper with the mod.
- Ship a single mod folder, checksums and build provenance; exclude game/loader assemblies and obsolete dependencies.
- Validate releases against the source fingerprint and archive contents instead of building release binaries from stubs.

Verified on Windows through Borea: in-game status window, 15 REST GET endpoints, Telemachus GET/POST/OPTIONS and throttle change/readback/restore. The user confirmed Houston works after starting its HTTP server. Wine/CrossOver, physical controllers, active thruster firing, staging and engine ignition were not tested in this release session.
