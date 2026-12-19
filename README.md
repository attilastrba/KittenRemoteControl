# Kitten Remote Control

Remote control **and** live telemetry for **Kitten Space Agency (KSA)**, exposed over HTTP. The mod
provides a REST API, a partial Telemachus-compatible datalink, an in-game connection window, and an
optional browser dashboard. It is intended for scripts, hardware-controller experiments, and clients
such as the [MicroBlocks Telemachus library](https://gitlab.com/attila.strba/microblocks-ksp-telemachus).

> **Project status:** This is an experimental community mod with an evolving API; it is not an
> official KSA component or a complete implementation of Telemachus. The built-in `TcpListener`
> server avoids the Windows-only `HttpListener`/http.sys dependency. Wine/CrossOver support motivated
> that design, but those environments have not been retested for the current source.
>
> Neither server provides authentication or TLS. Both bind to loopback by default. Browser requests
> with an `Origin` header are rejected unless that exact origin is configured; this is not
> authentication. Non-loopback access is an explicit, unauthenticated option: use it only on a
> trusted private network or VPN, and never expose the ports to the public internet.


## What's in the box

| Component | Port | What it is |
|-----------|------|-----------|
| **Control REST API** | 8080 | JSON REST endpoints for control + telemetry (`/control/*`, `/telemetry/*`). |
| **Telemachus datalink** | 8085 | A partial implementation of `/telemachus/datalink`; client compatibility depends on the keys and features used. |
| **In-game window** | — | An ImGui overlay for live listener status, LAN access, browser origins and connected clients. |
| **Houston dashboard** | — | A self-contained web page (`frontend/houston.html`) with KSA-style rolling-odometer gauges. |

Jump to: [Telemachus datalink](#telemachus-datalink-partial-compatibility) ·
[Houston dashboard](#houston-web-dashboard) ·
[In-game window](#in-game-status-window) ·
[REST API](#protocol)

## Installation with Borea

The historical **0.1.0-borea.2** package was tested with **KSA 2026.10.25.5707** and **StarMap 0.4.8** on Windows. That validation describes the released package, not the later source changes; see [compatibility](#requirements-and-compatibility) and [release packaging](RELEASE-PACKAGE.md) before building or distributing an updated package.

**Security warning:** the historical 0.1.0-borea.2 binary binds to all network interfaces and has no authentication or TLS. Use it only on a trusted private network, firewall its ports, and never expose it to the public internet. The current source defaults to loopback, but those changes are not in that old package until it is rebuilt and validated.

1. Download the versioned mod ZIP from [GitHub Releases](https://github.com/attilastrba/KittenRemoteControl/releases), or build it locally as below.
2. Close the game. In Borea open your instance's mods folder and extract the ZIP's single `KittenRemoteControl` folder there, replacing the previous installation.
3. Enable `KittenRemoteControl` in the instance manifest, launch through Borea, and start the simulation. See [release installation details](RELEASE-PACKAGE.md) for the manifest entry.
4. Check the in-game connection window or http://localhost:8080/telemetry/totalMass.

### Houston quick start

Serve the installed mod's `frontend` folder with **start-houston.cmd** or Python, then visit **http://localhost:8000/houston.html**. Keep the server window open. Use host `localhost` and datalink port `8085`. Python 3 is needed only for this optional web server. In the current source, add `http://localhost:8000` under Allowed browser origins in the in-game window and apply; `file://` pages and unlisted origins are rejected by design. The historical 0.1.0-borea.2 package does not include these UI settings, so configure its environment before launch instead.

Alternatively, run `python3 -m http.server 8000` **from the frontend folder**. Running it from the repository root serves Houston at `/frontend/houston.html` instead. Port 8000 hosts the dashboard; the mod does not host dashboard files on port 8080.

### Build from source

Install a .NET 10 SDK; full Visual Studio is unnecessary. Use actual installed game and loader assemblies:

```powershell
.\build-package.ps1 -GamePath 'C:\Program Files\Ahwoo\Games\Kitten Space Agency' -StarMapPath "$env:LOCALAPPDATA\Borea\Loaders\StarMap" -RefreshPrebuilt
```

The versioned ZIP and SHA-256 checksum are written to `artifacts/`. It includes the mod, Houston and its startup helper, documentation and license references. Game/loader DLLs and obsolete dependencies are excluded. See [RELEASE-PACKAGE.md](RELEASE-PACKAGE.md) for packaging and [release/RELEASING.md](release/RELEASING.md) for the later Borea catalogue submission.

### Requirements and compatibility

- The 0.1.0-borea.2 release was tested with KSA 2026.10.25.5707, StarMap API 0.4.8, and .NET 10 on Windows. The current source has also been build-verified against installed KSA and StarMap 0.5.4 assemblies, but has not received a new in-game validation.
- Python 3 is optional for serving Houston, not required by the mod.
- Wine/CrossOver, hardware controllers, and every third-party Telemachus client have not been validated against the current source.
- REST routes and response structures are retained from this branch.

### Network access and browser origins

The servers listen on `127.0.0.1` by default. The default allowed browser origins are
`http://localhost:8000`, `http://127.0.0.1:8000`, and `http://0.0.0.0:8000`. To use a different
origin, open the in-game **Kitten Remote Control** window, add the dashboard's exact page origin to
**Allowed browser origins** (comma-separated), then click **Apply network settings**. The update
takes effect immediately on both servers. The controls apply for the current game session only; on
the next launch, startup environment settings are used again. The historical 0.1.0-borea.2 package
does not include these UI controls.

Alternatively, to replace the defaults before starting StarMap/Borea, set:

```bash
export KRC_ALLOWED_ORIGINS=http://localhost:8000
# Start Borea/StarMap from this shell so it inherits the setting.
```

On PowerShell, use `$env:KRC_ALLOWED_ORIGINS = 'http://localhost:8000'` before launching Borea.
Add `http://127.0.0.1:8000` and `http://0.0.0.0:8000` as separate comma-delimited entries if needed.
Requests from unlisted browser origins are rejected; the origin list is not authentication.

To opt into remote access on a **trusted private network or VPN**, check **Allow LAN access** in the
in-game window, add Houston's exact page origin (for example, `http://192.168.1.20:8000`), and click
**Apply network settings**. Both listeners restart immediately; their live addresses and errors are
shown in the window. Alternatively, set `KRC_ALLOW_UNSAFE_LAN=true` and optionally
`KRC_LISTEN_ADDRESS=0.0.0.0` before starting the game. Remote non-browser clients do not send browser
origins and are not authenticated. There is no authentication or TLS, so firewall these ports, use
only a trusted private network or VPN, and never expose them through port forwarding. An origin
allowlist is not authentication.

## Telemachus datalink (partial compatibility)

A second HTTP server on **port 8085** implements the compatible core of the
[Telemachus-1 OpenAPI](https://github.com/TeaGuild/Telemachus-1/blob/main/docs/openapi.yaml):
`/api/{key}`, `/telemachus/datalink`, and the `/datalink` WebSocket stream. It is still a
partial implementation: KSA is not 100% compatible with KSP, so the complete KSP API cannot be
truthfully exposed. Compatibility depends on the keys and features a client uses. A MicroBlocks
Telemachus library may be used for the implemented subset, but each client and use case should be
tested rather than assumed to work unchanged.

- **Request:** `label=apiString` pairs, either as a **GET** query string
  (`?alt=v.altitude&ap=o.ApAkm`) or a **POST** JSON body (`{"alt":"v.altitude"}`).
- **Response:** a flat JSON object keyed by *your* labels, e.g. `{"alt":250000,"ap":874.0}`.
- **Per-key API:** `GET /api/v.altitude` returns `{"v.altitude":250000}`. API arguments use
  `?args=...`; output options are `scale=min,max`, `precision=N`, and `int=true`.
- **WebSocket:** connect to `ws://host:8085/datalink`, then send
  `{"+":["v.altitude","o.PeA"],"rate":500}` to receive
  periodic JSON objects. Send `{"-":["o.PeA"]}` to unsubscribe.
- **Reserved GET params:** `_int=true` (return integers), `_precision=N` (round to N decimals), and
  `_scale=min,max` (default scale for the first numeric argument in the batch). A per-key
  `|scale:min,max` overrides the batch scale.
- **Input scaling example:** `?_scale=0,1023&t=f.setThrottle[512]` sets throttle to about 50%;
  `f.setThrottle[512]|scale:0,1023` is the equivalent per-key form.
- **Conventions:** unknown/unavailable values return `-1`; `a.version` always answers (it's the
  connection heartbeat); commands return `0` only after successful execution. Invalid input and
  failed commands return an HTTP error with a JSON `error` field.

### Implemented keys (so far)

| Key | Type | Meaning |
|-----|------|---------|
| `a.version` | read | Version string; answerable in every scene (heartbeat). |
| `v.altitude` | read | Altitude above sea level (m). |
| `o.ApA` / `o.PeA` | read | Apoapsis / periapsis **altitude** ASL (m). |
| `o.ApAkm` / `o.PeAkm` | read | Same, in **km** (non-stock convenience keys). |
| `o.ApR` / `o.PeR` | read | Apoapsis / periapsis **radius** from the body centre (m). |
| `dv.totalDVActual` | read | Total vessel delta-v remaining (m/s). |
| `dv.stageDVActual` | read | Current firing stage delta-v remaining (m/s); `-1` while idle or when unavailable. Indexed stage requests return `-1` because KSA doesn't expose a reliable stage index. |
| `dv.stageMaxDVActual` | read | Highest current-stage delta-v observed while the stage remains identifiable (m/s); not necessarily the ignition value. Resets on idle/unknown stage or craft change. Non-stock. |
| `f.setThrottle[0..1]` | command | Set engine throttle; accepts `_scale` or per-key `\|scale:min,max`. |
| `f.stage` | command | Fire the next stage. |
| `f.engine[true\|false]` | command | Engine on/off; bare `f.engine` toggles. Non-stock, follows the Telemachus toggle convention. |
| `v.speed` / `v.surfaceSpeed` / `v.obtSpeed` | read | KSA orbital-speed value (m/s); these aliases are approximate because KSA does not expose KSP's separate speed frames. |
| `v.mass` | read | Vessel mass (kg). |
| `f.throttle` | read | Current engine throttle (0..1). |
| `f.engineState` | read | Current engine on/off state; KSA adapter extension used by Houston. |
| `o.orbitalSpeed` | read | Vessel orbital speed (m/s). |
| `a.mods` | read | Empty object; no optional KSP integrations are loaded. |
| `a.api` | read | List of keys implemented by this KSA adapter. |
| `t.isPaused` / `p.paused` | read | Always `false`; pause state is not exposed by the current KSA API. |

Notes: the "current stage" is detected by thrust (the sequence that's actually firing), not KSA's
active-stage index. Since KSA doesn't expose the actual ignition delta-v, `dv.stageMaxDVActual` is
only an observed peak and may start below ignition delta-v if polling begins mid-burn. It resets
when stage identity is unknown/idle or the controlled craft changes. A periapsis
of exactly `-1` is ambiguous because that is also the unavailable-value sentinel. KSA has **no
KSP-style named resources** (it's a substance/chemistry sim), so `r.resource[...]` keys are
intentionally *not* implemented; use `dv.*` and telemetry instead. Other
keys (additional orbital elements, time/warp, SAS/attitude, fly-by-wire, targets, resources,
science, docking, alarms, and optional KSP mods) remain unsupported unless KSA exposes equivalent
state or commands. Unsupported or unavailable values return `-1`; this is not the same as a valid
KSP value.

**Examples** — use `curl -g` so the shell doesn't try to glob `[` `]`:

```bash
# heartbeat
curl "http://localhost:8085/telemachus/datalink?v=a.version"                    # {"v":"1.0.0"}

# telemetry (apoapsis/periapsis in km, altitude in m)
curl "http://localhost:8085/telemachus/datalink?ap=o.ApAkm&pe=o.PeAkm&alt=v.altitude"

# set throttle to ~50% using global batch scaling
curl -g "http://localhost:8085/telemachus/datalink?_scale=0,1023&c1=f.setThrottle[512]" # {"c1":0}

# equivalent per-command scaling
curl -g "http://localhost:8085/telemachus/datalink?c1=f.setThrottle[512]|scale:0,1023" # {"c1":0}

# stage / engine on
curl -g "http://localhost:8085/telemachus/datalink?c1=f.stage"
curl -g "http://localhost:8085/telemachus/datalink?c1=f.engine[true]"
```

## In-game status window

When the mod loads it draws an ImGui overlay titled **"Kitten Remote Control"** in-game. It shows
whether each listener is running and its bind address, provides session-only controls for LAN access
and allowed browser origins, and lists connected clients — IP, port, request count, last request line,
and a `LIVE`/`idle` indicator. Apply changes to restart both servers immediately; if a rebind fails,
the previous settings are restored when possible and the error is shown. LAN access is unauthenticated
and unencrypted; use it only on a trusted network or VPN.

## Houston web dashboard

`frontend/houston.html` is a self-contained web dashboard (no external dependencies, no build step)
that polls the datalink and shows **Apoapsis / Periapsis / Altitude** on KSA-style rolling-odometer
gauges, with a connection light, editable host/port/refresh-rate, and an astronaut-cat mascot. 🐱‍🚀
It also exposes vessel controls (throttle, engine, staging) and autopilot settings (reference frame,
attitude mode, stabilization) once a controlled vessel is confirmed via the REST API.

**On the same machine as KSA** — serve the frontend over HTTP (the API rejects `file://` origins):

```bash
cd frontend
python3 -m http.server 8000
# Open http://localhost:8000/houston.html in a browser.
```

**From a phone or another device** — serving Houston is not sufficient by itself: the API binds to
loopback by default. Remote use requires the explicit unsafe LAN setting described in [Network
access and browser origins](#network-access-and-browser-origins), an exact origin entry for the
dashboard host, and a trusted private network or VPN.

```bash
cd frontend
python3 -m http.server 8000
# then on the phone (same Wi-Fi):  http://<host-ip>:8000/houston.html
```

When served over HTTP the page automatically targets the serving host for the datalink. In the
current source, enable **Allow LAN access**, add that exact page origin (for example
`http://192.168.1.20:8000`) in the in-game window, and apply the settings. With older packages, set
`KRC_ALLOW_UNSAFE_LAN=true` and `KRC_ALLOWED_ORIGINS` before launching the game. (First run on macOS
may prompt to allow incoming connections for Python — click Allow.)

## Protocol

The server uses a RESTful HTTP API with JSON request/response format, served by a built-in
lightweight HTTP server (raw `TcpListener`). It does **not** use `System.Net.HttpListener`, so it
runs on Wine/CrossOver where the Windows HTTP Server API (http.sys) is unavailable.

### Base URL
```
http://localhost:8080
```

### Response Format

All endpoints return JSON objects. Successful responses include relevant data, error responses include an `error` field.

**Success Example:**
```json
{
  "throttle": 0.75
}
```

**Error Example:**
```json
{
  "error": "Throttle must be between 0.0 and 1.0, got 1.5"
}
```

## Available Endpoints

### Control Endpoints

#### GET /control/throttle
Get the current engine throttle value (0.0 to 1.0).

**Response:**
```json
{
  "throttle": 0.75
}
```

**cURL Example:**
```bash
curl http://localhost:8080/control/throttle
```

#### PUT /control/throttle
Set the engine throttle value (0.0 to 1.0).

**Request Body (JSON):**
```json
{
  "throttle": 0.5
}
```

**Or plain value:**
```
0.5
```

**Success Response:**
```json
{
  "success": true,
  "throttle": 0.5
}
```

**Error Response:**
```json
{
  "error": "Throttle must be between 0.0 and 1.0, got 1.5"
}
```

**cURL Examples:**
```bash
# JSON
curl -X PUT -H "Content-Type: application/json" -d '{"throttle":0.5}' http://localhost:8080/control/throttle

# Plain value
curl -X PUT -H "Content-Type: text/plain" -d '0.5' http://localhost:8080/control/throttle
```

#### GET /control/engineOn
Get the engine on/off status.

**Response:**
```json
{
  "engineOn": true
}
```

**cURL Example:**
```bash
curl http://localhost:8080/control/engineOn
```

#### PUT /control/engineOn
Turn the engine on or off.

**Request Body (JSON):**
```json
{
  "engineOn": true
}
```

**Or plain value:** `true`, `false`, `1`, or `0`

**Success Response:**
```json
{
  "success": true,
  "engineOn": true
}
```

**cURL Examples:**
```bash
# JSON
curl -X PUT -H "Content-Type: application/json" -d '{"engineOn":true}' http://localhost:8080/control/engineOn

# Plain value
curl -X PUT -H "Content-Type: text/plain" -d '1' http://localhost:8080/control/engineOn
```

#### GET /control/thrusters
Get the current thruster command flags as a dictionary mapping thruster names to boolean (true = command on).

**Response:**
```json
{
  "thrusters": {
    "RollRight": true,
    "RollLeft": false,
    "PitchUp": false,
    "PitchDown": false,
    "YawRight": false,
    "YawLeft": false,
    "TranslateForward": false,
    "TranslateBackward": false,
    "TranslateRight": false,
    "TranslateLeft": false,
    "TranslateDown": false,
    "TranslateUp": false
  }
}
```

**cURL Example:**
```bash
curl http://localhost:8080/control/thrusters
```

#### POST /control/thrusters
Set thruster command flags in batch by providing a JSON object mapping thruster enum names to boolean/number/string values. Numbers and the strings "1"/"true" (case-insensitive) are treated as true; 0 and "0"/"false" are false.

Behaviour: this endpoint performs a partial update — only the keys provided in the request are changed; unspecified flags remain as they were.

**Request Body (JSON with `thrusters` object):**
```json
{
  "thrusters": {
    "RollRight": true,
    "PitchUp": 1,
    "TranslateUp": "true",
    "YawLeft": 0
  }
}
```

**Or request body can be the object itself:**
```json
{
  "RollRight": true,
  "PitchUp": 1
}
```

**Success Response:**
```json
{
  "success": true,
  "thrusters": {
    "RollRight": true,
    "RollLeft": false,
    "PitchUp": true,
    ...
  }
}
```

**Error Responses:**
- Unknown thruster names → 400 with a list of unknown keys.
```json
{ "error": "Unknown thruster keys", "unknown": ["Foo"] }
```
- Invalid JSON structure → 400

**cURL Example:**
```bash
curl -X POST -H "Content-Type: application/json" -d '{"thrusters":{"RollRight":1,"PitchUp":0}}' http://localhost:8080/control/thrusters
```

#### GET /control/referenceFrame
Get the current navball/reference frame for the controlled vehicle.

**Response:**
```json
{
  "frame": "LVLH",
  "frameId": 0
}
```

**cURL Example:**
```bash
curl http://localhost:8080/control/referenceFrame
```

#### PUT /control/referenceFrame
Set the navball/reference frame. Value can be the enum name (case-insensitive) or its numeric value.

**Request Body (JSON with name):**
```json
{
  "frame": "LVLH"
}
```

**Request Body (JSON with ID):**
```json
{
  "frame": 0
}
```

**Or plain value:** `LVLH` or `0`

**Success Response:**
```json
{
  "success": true,
  "frame": "LVLH",
  "frameId": 0
}
```

**Error Response:**
```json
{
  "error": "Invalid reference frame: 'unknown'"
}
```

**cURL Examples:**
```bash
# JSON with name
curl -X PUT -H "Content-Type: application/json" -d '{"frame":"LVLH"}' http://localhost:8080/control/referenceFrame

# JSON with ID
curl -X PUT -H "Content-Type: application/json" -d '{"frame":0}' http://localhost:8080/control/referenceFrame

# Plain value
curl -X PUT -H "Content-Type: text/plain" -d 'LVLH' http://localhost:8080/control/referenceFrame
```

**Note:** When setting the reference frame, the server will also attempt to update the flight computer (RateHold) if the flight computer is in auto attitude mode.

#### GET /control/referenceFrames
List all available reference frames.

**Response:**
```json
{
  "frames": [
    { "name": "LVLH", "value": 0 },
    { "name": "Inertial", "value": 1 },
    { "name": "Surface", "value": 2 }
  ]
}
```

**cURL Example:**
```bash
curl http://localhost:8080/control/referenceFrames
```

#### GET /control/flightComputer/attitudeMode
Get the current attitude mode of the vehicle's flight computer.

**Response:**
```json
{
  "attitudeMode": "Auto",
  "modeId": 0
}
```

**cURL Example:**
```bash
curl http://localhost:8080/control/flightComputer/attitudeMode
```

#### GET /control/flightComputer/attitudeModes
List all available flight computer attitude modes.

**Response:**
```json
{
  "modes": [
    { "name": "Auto", "value": 0 },
    { "name": "Manual", "value": 1 },
    { "name": "Hold", "value": 2 }
  ]
}
```

**cURL Example:**
```bash
curl http://localhost:8080/control/flightComputer/attitudeModes
```

#### PUT /control/flightComputer/attitudeMode
Set the flight computer attitude mode by name or ID.

**Request Body (JSON):**
```json
{
  "mode": "Auto"
}
```

**Or:** `{"mode": 0}` or plain value `Auto` or `0`

**Success Response:**
```json
{
  "success": true,
  "attitudeMode": "Auto",
  "modeId": 0
}
```

**Error Response:**
```json
{
  "error": "Invalid FlightComputer AttitudeMode: 'Foo'"
}
```

**cURL Examples:**
```bash
# JSON
curl -X PUT -H "Content-Type: application/json" -d '{"mode":"Auto"}' http://localhost:8080/control/flightComputer/attitudeMode

# Plain value
curl -X PUT -H "Content-Type: text/plain" -d 'Auto' http://localhost:8080/control/flightComputer/attitudeMode
```

#### PUT /control/flightComputer/stabilization
Enable or disable stabilization.

**Request Body (JSON):**
```json
{
  "stabilization": true
}
```

**Or plain value:** `true`, `false`, `1`, or `0`

**Success Response:**
```json
{
  "success": true,
  "stabilization": true
}
```

**cURL Examples:**
```bash
# JSON
curl -X PUT -H "Content-Type: application/json" -d '{"stabilization":true}' http://localhost:8080/control/flightComputer/stabilization

# Plain value
curl -X PUT -H "Content-Type: text/plain" -d '1' http://localhost:8080/control/flightComputer/stabilization
```

### Telemetry Endpoints

All telemetry endpoints are read-only (GET only) and return numeric values in JSON format.

#### GET /telemetry/apoapsis
Get the apoapsis (highest point) of the current orbit in meters.

**Response:**
```json
{
  "apoapsis": 750000.0
}
```

**cURL Example:**
```bash
curl http://localhost:8080/telemetry/apoapsis
```

#### GET /telemetry/periapsis
Get the periapsis (lowest point) of the current orbit in meters.

**Response:**
```json
{
  "periapsis": 250000.0
}
```

**cURL Example:**
```bash
curl http://localhost:8080/telemetry/periapsis
```

#### GET /telemetry/orbitingBody/meanRadius
Get the mean radius of the body being orbited in meters.

**Response:**
```json
{
  "meanRadius": 600000.0
}
```

**cURL Example:**
```bash
curl http://localhost:8080/telemetry/orbitingBody/meanRadius
```

#### GET /telemetry/apoapsis_elevation
Get the apoapsis elevation above the surface (apoapsis - body mean radius) in meters.

**Response:**
```json
{
  "apoapsisElevation": 150000.0
}
```

**cURL Example:**
```bash
curl http://localhost:8080/telemetry/apoapsis_elevation
```

#### GET /telemetry/periapsis_elevation
Get the periapsis elevation above the surface (periapsis - body mean radius) in meters.

**Response:**
```json
{
  "periapsisElevation": 80000.0
}
```

**cURL Example:**
```bash
curl http://localhost:8080/telemetry/periapsis_elevation
```

#### GET /telemetry/orbitalSpeed
Get the current orbital speed of the vessel in m/s.

**Response:**
```json
{
  "orbitalSpeed": 2250.5
}
```

**cURL Example:**
```bash
curl http://localhost:8080/telemetry/orbitalSpeed
```

#### GET /telemetry/propellantMass
Get the current propellant mass of the vessel in kg.

**Response:**
```json
{
  "propellantMass": 1500.25
}
```

**cURL Example:**
```bash
curl http://localhost:8080/telemetry/propellantMass
```

#### GET /telemetry/totalMass
Get the total mass of the vessel in kg.

**Response:**
```json
{
  "totalMass": 5000.75
}
```

**cURL Example:**
```bash
curl http://localhost:8080/telemetry/totalMass
```

## Examples with Various Tools

### Python
```python
import requests

# GET example
response = requests.get("http://localhost:8080/telemetry/apoapsis")
print(response.json())  # {'apoapsis': 750000.0}

# PUT example with JSON
response = requests.put(
    "http://localhost:8080/control/throttle",
    json={"throttle": 0.5}
)
print(response.json())  # {'success': True, 'throttle': 0.5}

# PUT example with plain value
response = requests.put(
    "http://localhost:8080/control/throttle",
    data="0.5",
    headers={"Content-Type": "text/plain"}
)
print(response.json())  # {'success': True, 'throttle': 0.5}
```

### JavaScript (Node.js)
```javascript
// GET example
fetch('http://localhost:8080/telemetry/orbitalSpeed')
  .then(res => res.json())
  .then(data => console.log(data));  // {orbitalSpeed: 2250.5}

// PUT example
fetch('http://localhost:8080/control/throttle', {
  method: 'PUT',
  headers: {'Content-Type': 'application/json'},
  body: JSON.stringify({throttle: 0.5})
})
  .then(res => res.json())
  .then(data => console.log(data));  // {success: true, throttle: 0.5}
```

### PowerShell
```powershell
# GET example
$response = Invoke-RestMethod -Uri "http://localhost:8080/telemetry/apoapsis"
Write-Host $response.apoapsis  # 750000.0

# PUT example with JSON
$body = @{throttle = 0.5} | ConvertTo-Json
$response = Invoke-RestMethod -Uri "http://localhost:8080/control/throttle" -Method Put -Body $body -ContentType "application/json"
Write-Host $response.throttle  # 0.5

# PUT example with plain value
$response = Invoke-RestMethod -Uri "http://localhost:8080/control/throttle" -Method Put -Body "0.5" -ContentType "text/plain"
Write-Host $response.throttle  # 0.5
```

### C#
```csharp
using System.Net.Http;
using System.Text;
using System.Text.Json;

var client = new HttpClient { BaseAddress = new Uri("http://localhost:8080") };

// GET example
var getResponse = await client.GetAsync("/telemetry/apoapsis");
var getJson = await getResponse.Content.ReadAsStringAsync();
var getResult = JsonSerializer.Deserialize<Dictionary<string, double>>(getJson);
Console.WriteLine(getResult["apoapsis"]);  // 750000.0

// PUT example with JSON
var putData = new { throttle = 0.5 };
var putJson = JsonSerializer.Serialize(putData);
var putContent = new StringContent(putJson, Encoding.UTF8, "application/json");
var putResponse = await client.PutAsync("/control/throttle", putContent);
var putResult = await putResponse.Content.ReadAsStringAsync();
Console.WriteLine(putResult);  // {"success":true,"throttle":0.5}
```

## Error Handling

All endpoints return error responses with HTTP status codes:
- **200 OK**: Successful operation
- **400 Bad Request**: Invalid input (e.g., value out of range, invalid enum value)
- **409 Conflict**: No controlled vessel or the selected vessel changed before the command ran
- **503 Service Unavailable**: A queued command was canceled during request timeout or shutdown
- **500 Internal Server Error**: Server-side error

**Error Response Format:**
```json
{
  "error": "Error message describing what went wrong"
}
```

Common error scenarios:
- **No vehicle controlled**: When trying to access control/telemetry without an active vessel
- **Invalid value**: When setting values outside allowed ranges
- **Invalid enum**: When providing an invalid reference frame or attitude mode name
- **Field not found**: When reflection fails to access internal game structures

## Development

### Build
```bash
.\build-package.ps1 -GamePath <installed-game-directory> -StarMapPath <installed-loader-directory>
```

### Deployment
Use the versioned ZIP in `artifacts/`, which includes the frontend and metadata. Do not copy stale `bin/` or legacy `dist/` files without running the release packager.

For local development outside Borea, a freshly built `KittenRemoteControl.dll`, its `.deps.json`, and `mod.toml` can be placed in `<Game Directory>/Content/KittenRemoteControl/`. Do not copy game or loader assemblies into the mod directory. Enable the mod in the game manifest and launch through StarMap; deployment does not change the manifest.

## Features

- ✅ RESTful HTTP API with JSON
- ✅ Built-in lightweight HTTP server (no `HttpListener` / http.sys dependency — works under Wine/CrossOver)
- ✅ Flexible input (JSON objects or plain values)
- ✅ Proper HTTP status codes
- ✅ Clean and modern API design
- ✅ Loopback by default; optional unauthenticated remote access requires explicit opt-in
- ✅ Async/await for non-blocking requests
- ✅ Thread-safe
- ✅ Clean reflection-based access to private game structures

## Technical Details

The server uses a built-in `TcpListener`-based HTTP/1.1 server (see `TcpHttpServer.cs`):
- Ports: 8080 (REST) and 8085 (Telemachus), bound to loopback by default
- Remote binding: requires `KRC_ALLOW_UNSAFE_LAN=true`; `KRC_LISTEN_ADDRESS` selects the address
- Browser access: exact origins from `KRC_ALLOWED_ORIGINS`; defaults are `http://localhost:8000`, `http://127.0.0.1:8000`, and `http://0.0.0.0:8000`
- HTTP bodies: capped at 1 MiB; chunked transfer and `Expect: 100-continue` are rejected
- Protocol: HTTP/1.1
- Format: JSON (with fallback to plain text for simple values)
- Encoding: UTF-8

Access to private game structures (`_manualControlInputs`) is achieved through reflection via `ManualControlHelper`, with proper struct write-back to ensure changes persist.

## API Reference

### Control Endpoints
| Endpoint | Method | Description | Request | Response |
|----------|--------|-------------|---------|----------|
| `/control/throttle` | GET | Get throttle | - | `{throttle: float}` |
| `/control/throttle` | PUT | Set throttle (0.0-1.0) | `{throttle: float}` or plain | `{success: bool, throttle: float}` |
| `/control/engineOn` | GET | Get engine state | - | `{engineOn: bool}` |
| `/control/engineOn` | PUT | Set engine on/off | `{engineOn: bool}` or `0`/`1` | `{success: bool, engineOn: bool}` |
| `/control/thrusters` | GET | Get current thruster commands | - | `{thrusters: {thrusterName: bool}}` |
| `/control/thrusters` | POST | Set thruster commands (batch) | `{thrusters: {thrusterName: bool}}` or plain | `{success: bool, thrusters: {thrusterName: bool}}` |
| `/control/referenceFrame` | GET | Get reference frame | - | `{frame: string, frameId: int}` |
| `/control/referenceFrame` | PUT | Set reference frame | `{frame: string/int}` or plain | `{success: bool, frame: string, frameId: int}` |
| `/control/referenceFrames` | GET | List reference frames | - | `{frames: array}` |
| `/control/flightComputer/attitudeMode` | GET | Get attitude mode | - | `{attitudeMode: string, modeId: int}` |
| `/control/flightComputer/attitudeMode` | PUT | Set attitude mode | `{mode: string/int}` or plain | `{success: bool, attitudeMode: string, modeId: int}` |
| `/control/flightComputer/attitudeModes` | GET | List attitude modes | - | `{modes: array}` |
| `/control/flightComputer/stabilization` | PUT | Set stabilization | `{stabilization: bool}` or `0`/`1` | `{success: bool, stabilization: bool}` |

### Telemetry Endpoints (All GET, Read-Only)
| Endpoint | Description | Response |
|----------|-------------|----------|
| `/telemetry/apoapsis` | Apoapsis altitude (m) | `{apoapsis: float}` |
| `/telemetry/periapsis` | Periapsis altitude (m) | `{periapsis: float}` |
| `/telemetry/orbitingBody/meanRadius` | Body mean radius (m) | `{meanRadius: float}` |
| `/telemetry/apoapsis_elevation` | Apoapsis above surface (m) | `{apoapsisElevation: float}` |
| `/telemetry/periapsis_elevation` | Periapsis above surface (m) | `{periapsisElevation: float}` |
| `/telemetry/orbitalSpeed` | Orbital velocity (m/s) | `{orbitalSpeed: float}` |
| `/telemetry/propellantMass` | Propellant mass (kg) | `{propellantMass: float}` |
| `/telemetry/totalMass` | Total vessel mass (kg) | `{totalMass: float}` |

## OpenAPI Documentation

See [openapi.yaml](openapi.yaml) for the complete OpenAPI 3.0 specification.

## License

This project is distributed under the [MIT License](LICENSE).
