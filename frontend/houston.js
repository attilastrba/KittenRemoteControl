"use strict";

// Houston — live readout for the Kitten Remote Control Telemachus datalink.
// Plain (non-module) script so it can be served without a build step.

// ---- odometer gauge --------------------------------------------------------
// Layout: 5 integer digits, decimal point, 1 fractional digit, then a unit tab.
const INT_DIGITS = 5, FRAC_DIGITS = 1;
const REEL_HEIGHT = 52; // px, must match .reel height in houston.css

function buildGauge(el) {
  el.innerHTML = "";
  const reels = [];
  const sign = document.createElement("div");
  sign.className = "sep sign";
  el.appendChild(sign);
  const total = INT_DIGITS + FRAC_DIGITS;
  for (let i = 0; i < total; i++) {
    if (i === INT_DIGITS) {
      const sep = document.createElement("div");
      sep.className = "sep"; sep.textContent = ".";
      el.appendChild(sep);
    }
    const reel = document.createElement("div");
    reel.className = "reel";
    const strip = document.createElement("div");
    strip.className = "strip";
    for (let d = 0; d <= 9; d++) {
      const s = document.createElement("span"); s.textContent = d; strip.appendChild(s);
    }
    reel.appendChild(strip);
    el.appendChild(reel);
    reels.push(strip);
  }
  const unit = document.createElement("div");
  unit.className = "unit"; unit.textContent = "KM";
  el.appendChild(unit);
  el._reels = reels;
  el._sign = sign;
}

// value in km -> roll each reel. Negative values are allowed only for periapsis.
function setGauge(el, km, allowNegative = false) {
  const reels = el._reels;
  const missing = typeof km !== "number" || !Number.isFinite(km) || (!allowNegative && km < 0);
  const negative = !missing && km < 0;
  el._sign.textContent = negative ? "−" : "";
  el._sign.style.opacity = negative ? "1" : "0";
  let digits = null;
  if (!missing) {
    const scaled = Math.round(Math.abs(km) * Math.pow(10, FRAC_DIGITS));
    const max = Math.pow(10, INT_DIGITS + FRAC_DIGITS) - 1;
    const str = String(Math.min(scaled, max)).padStart(INT_DIGITS + FRAC_DIGITS, "0");
    digits = str.split("").map(Number);
  }
  reels.forEach((strip, i) => {
    if (missing) {
      strip.style.transform = "translateY(0)";      // rest on 0
      strip.parentElement.style.opacity = "0.28";   // dim = no data
    } else {
      strip.parentElement.style.opacity = "1";
      strip.style.transform = `translateY(${-digits[i] * REEL_HEIGHT}px)`;
    }
  });
}

const gauges = {};
document.querySelectorAll(".readout").forEach(el => {
  buildGauge(el);
  gauges[el.dataset.gauge] = el;
});

// ---- delta-v radial gauge --------------------------------------------------
const ARC_R = 52;
const ARC_C = 2 * Math.PI * ARC_R;   // full circumference
const ARC_LEN = 0.75 * ARC_C;        // 270-degree sweep (90-degree gap at the bottom)
const arcTrack = document.querySelector(".arc-track");
const arcVal = document.querySelector(".arc-val");
const dvPct = document.getElementById("dvPct");
const dvStage = document.getElementById("dvStage");
const dvStageMax = document.getElementById("dvStageMax");
const dvStageKmh = document.getElementById("dvStageKmh");
const dvTotal = document.getElementById("dvTotal");
arcTrack.setAttribute("stroke-dasharray", `${ARC_LEN.toFixed(1)} ${ARC_C.toFixed(1)}`);

// delta-v arrives in m/s. Show km/s (÷1000) as the primary, km/h (×3.6) as a small secondary.
function kms(v) { return (typeof v === "number" && v >= 0) ? (v / 1000).toFixed(2) : "--"; }
function kmh(v) { return (typeof v === "number" && v >= 0) ? String(Math.round(v * 3.6)) : "--"; }

function updateDeltaV(stage, stageMax, total) {
  const s = num(stage), sm = num(stageMax), t = num(total);
  const has = sm > 0 && s >= 0;
  const frac = has ? Math.max(0, Math.min(1, s / sm)) : 0;

  arcVal.setAttribute("stroke-dasharray", `${(frac * ARC_LEN).toFixed(1)} ${ARC_C.toFixed(1)}`);
  arcVal.style.stroke = frac > 0.3 ? "var(--ok)" : frac > 0.1 ? "#f5b942" : "var(--bad)";
  dvPct.textContent = has ? Math.round(frac * 100) : "--";
  dvStage.textContent = kms(s);
  dvStageMax.textContent = kms(sm);
  dvStageKmh.textContent = kmh(s);
  dvTotal.textContent = kms(t);
}

// ---- polling and controls --------------------------------------------------
const statusEl = document.getElementById("status");
const statusText = document.getElementById("statusText");
const verEl = document.getElementById("ver");
const errEl = document.getElementById("err");
const diagnosticsStatus = document.getElementById("diagnosticsStatus");
const commandStatus = document.getElementById("commandStatus");
const throttleInput = document.getElementById("throttleInput");
const throttleValue = document.getElementById("throttleValue");
const referenceFrameSelect = document.getElementById("referenceFrameSelect");
const attitudeModeSelect = document.getElementById("attitudeModeSelect");
const attitudeTrackTargetSelect = document.getElementById("attitudeTrackTargetSelect");
const stabilizationSelect = document.getElementById("stabilizationSelect");
const setReferenceFrameButton = document.getElementById("setReferenceFrameButton");
const setAttitudeModeButton = document.getElementById("setAttitudeModeButton");
const setAttitudeTrackTargetButton = document.getElementById("setAttitudeTrackTargetButton");
const setStabilizationButton = document.getElementById("setStabilizationButton");
const refreshAutopilotButton = document.getElementById("refreshAutopilotButton");
const controlButtons = [
  throttleInput,
  document.getElementById("setThrottleButton"),
  document.getElementById("engineOnButton"),
  document.getElementById("engineOffButton"),
  document.getElementById("stageButton"),
  referenceFrameSelect,
  attitudeModeSelect,
  attitudeTrackTargetSelect,
  stabilizationSelect,
  setReferenceFrameButton,
  setAttitudeModeButton,
  setAttitudeTrackTargetButton,
  setStabilizationButton
];
const diagnosticOutputs = {
  throttle: document.getElementById("telemetryThrottle"),
  engine: document.getElementById("telemetryEngine"),
  speed: document.getElementById("orbitalSpeed"),
  propellant: document.getElementById("propellantMass"),
  mass: document.getElementById("totalMass")
};

let datalinkTimer = null;
let connectionGeneration = 0;
let datalinkController = null;
let diagnosticsController = null;
let commandPending = false;
let controlAvailable = false;
let throttleDirty = false;

function connectionConfig() {
  const rawHost = document.getElementById("host").value.trim() || "localhost";
  const parsedHost = new URL(`http://${rawHost}`);
  if (parsedHost.username || parsedHost.password || parsedHost.port || parsedHost.pathname !== "/" ||
      parsedHost.search || parsedHost.hash || !parsedHost.hostname) {
    throw new Error("Enter a hostname or IP address without a scheme, path, or port.");
  }

  const port = parsePort(document.getElementById("port").value, "Datalink");
  const restPort = parsePort(document.getElementById("restPort").value, "REST");
  const rateValue = Number.parseInt(document.getElementById("rate").value, 10);
  const rate = Number.isFinite(rateValue) ? Math.min(5000, Math.max(100, rateValue)) : 500;
  return { origin: parsedHost.origin, port, restPort, rate };
}

function parsePort(value, label) {
  if (!/^\d+$/.test(value.trim())) throw new Error(`${label} port must be a number from 1 to 65535.`);
  const port = Number(value);
  if (!Number.isInteger(port) || port < 1 || port > 65535)
    throw new Error(`${label} port must be a number from 1 to 65535.`);
  return port;
}

function endpoint(config, port, path) {
  return new URL(path, `${config.origin}:${port}`).toString();
}

async function fetchJson(url, options = {}, timeoutMs = 2000) {
  const { signal: requestedSignal, abortOnTimeout, ...requestOptions } = options;
  const controller = requestedSignal ? null : new AbortController();
  const signal = requestedSignal || controller.signal;
  const timeoutController = setTimeout(() => {
    if (controller) controller.abort();
    else if (abortOnTimeout) abortOnTimeout();
  }, timeoutMs);
  try {
    const response = await fetch(url, { ...requestOptions, signal, cache: "no-store" });
    let data;
    try { data = await response.json(); }
    catch { throw new Error(`The API at ${url} returned invalid JSON.`); }
    if (!response.ok) throw new Error(data.error || `HTTP ${response.status}`);
    if (data && typeof data.error === "string") throw new Error(data.error);
    return data;
  } finally {
    clearTimeout(timeoutController);
  }
}

function setOnline(on) {
  statusEl.classList.toggle("live", on);
  statusText.textContent = on ? "CONNECTED" : "OFFLINE";
}

function num(v) { return (typeof v === "number" && Number.isFinite(v)) ? v : -1; }

function setControlAvailability(available) {
  controlAvailable = available;
  controlButtons.forEach(button => { button.disabled = !available || commandPending; });
  refreshAutopilotButton.disabled = commandPending;
}

function setDiagnostic(name, value) {
  diagnosticOutputs[name].textContent = value;
}

function clearDiagnostics(message = "Unavailable") {
  Object.keys(diagnosticOutputs).forEach(name => setDiagnostic(name, message));
  setControlAvailability(false);
}

function resetDatalink(message) {
  setOnline(false);
  verEl.textContent = "version —";
  errEl.textContent = message;
  errEl.className = "err";
  setGauge(gauges.apoapsis, -1);
  setGauge(gauges.periapsis, -1);
  setGauge(gauges.altitude, -1);
  updateDeltaV(-1, -1, -1);
}

function pollDatalink(generation, config) {
  if (datalinkController) return;
  const controller = new AbortController();
  datalinkController = controller;
  const q = "ap=o.ApAkm&pe=o.PeAkm&alt=v.altitude&ver=a.version" +
            "&dvS=dv.stageDVActual&dvSM=dv.stageMaxDVActual&dvT=dv.totalDVActual";
  const url = `${endpoint(config, config.port, "/telemachus/datalink")}?${q}`;

  fetchJson(url, { signal: controller.signal, abortOnTimeout: () => controller.abort() })
    .then(data => {
      if (generation !== connectionGeneration) return;
      const alt = typeof data.alt === "number" && data.alt >= 0 ? data.alt / 1000 : -1;
      setGauge(gauges.apoapsis, num(data.ap));
      const periapsis = num(data.pe);
      setGauge(gauges.periapsis, periapsis === -1 ? null : periapsis, true);
      setGauge(gauges.altitude, alt);
      updateDeltaV(data.dvS, data.dvSM, data.dvT);

      const online = typeof data.ver === "string" && data.ver.length > 0;
      setOnline(online);
      verEl.textContent = online ? `version ${data.ver}` : "version —";
      errEl.textContent = online ? "" : "Datalink responded without a version heartbeat.";
      errEl.className = online ? "" : "err";
    })
    .catch(error => {
      if (generation !== connectionGeneration) return;
      resetDatalink(`No datalink at ${url}. Check KSA, the port, and the allowed browser origin. ${error.message}`);
    })
    .finally(() => {
      if (datalinkController === controller) datalinkController = null;
    });
}

async function pollDiagnostics(generation, config) {
  if (diagnosticsController) return;
  const controller = new AbortController();
  diagnosticsController = controller;
  const url = endpoint(config, config.port, "/telemachus/datalink");
  const read = () => fetchJson(url, {
    method: "POST",
    headers: { "Content-Type": "application/json" },
    body: JSON.stringify({
      throttle: "f.throttle",
      engine: "f.engineState",
      speed: "v.speed",
      mass: "v.mass"
    }),
    signal: controller.signal,
    abortOnTimeout: () => controller.abort()
  });

  try {
    let data;
    try { data = await read(); }
    catch (error) { data = { error }; }
    if (generation !== connectionGeneration) return;

    const throttleOk = !data.error && typeof data.throttle === "number" &&
      Number.isFinite(data.throttle) && data.throttle >= 0 && data.throttle <= 1;
    const engineOk = !data.error && typeof data.engine === "boolean";
    const hasVessel = throttleOk && engineOk;
    setControlAvailability(hasVessel);

    if (hasVessel) {
      const throttle = data.throttle;
      setDiagnostic("throttle", `${(throttle * 100).toFixed(0)}%`);
      setDiagnostic("engine", data.engine ? "ON" : "OFF");
      if (!throttleDirty) {
        throttleInput.value = String(Math.max(0, Math.min(1, throttle)));
        updateThrottleValue();
      }
    } else {
      setDiagnostic("throttle", "Unavailable");
      setDiagnostic("engine", "Unavailable");
    }

    const speedValid = hasVessel && typeof data.speed === "number" && Number.isFinite(data.speed) && data.speed >= 0;
    const massValid = hasVessel && typeof data.mass === "number" && Number.isFinite(data.mass) && data.mass >= 0;
    setDiagnostic("speed", speedValid ? `${formatNumber(data.speed)} m/s` : "Unavailable");
    setDiagnostic("mass", massValid ? `${formatNumber(data.mass)} kg` : "Unavailable");
    setDiagnostic("propellant", "Unavailable");

    const errors = data.error ? [data.error.message] : [];
    if (!hasVessel) {
      diagnosticsStatus.textContent = errors.length
        ? `No controlled-vessel state from Telemachus. ${errors.join("; ")}`
        : "No controlled vessel is available; Telemachus diagnostics are hidden rather than reported as zero.";
      diagnosticsStatus.className = "message error";
    } else if (errors.length) {
      diagnosticsStatus.textContent = `Telemachus connected; some diagnostics failed. ${errors.join("; ")}`;
      diagnosticsStatus.className = "message error";
    } else {
      diagnosticsStatus.textContent = "Telemachus connected · controlled vessel confirmed";
      diagnosticsStatus.className = "message success";
    }
  } finally {
    if (diagnosticsController === controller) diagnosticsController = null;
  }
}

function formatNumber(value) {
  return new Intl.NumberFormat(undefined, { maximumFractionDigits: 2 }).format(value);
}

function updateThrottleValue() {
  throttleValue.textContent = `${Math.round(Number(throttleInput.value) * 100)}%`;
}

function fillSelect(select, items, selectedValue) {
  const previous = selectedValue ?? select.value;
  select.replaceChildren();
  for (const item of items) {
    const option = document.createElement("option");
    option.value = item.value;
    option.textContent = item.label;
    select.appendChild(option);
  }
  if (previous !== undefined && previous !== null && Array.from(select.options).some(o => o.value === String(previous))) {
    select.value = String(previous);
  }
}

async function restRequest(path, options = {}) {
  const config = connectionConfig();
  return fetchJson(endpoint(config, config.restPort, path), options, 3000);
}

async function refreshAutopilotState(showStatus = false) {
  try { connectionConfig(); }
  catch (error) {
    if (showStatus) {
      commandStatus.textContent = error.message;
      commandStatus.className = "message error";
    }
    return;
  }

  const [framesResult, modesResult, targetsResult, frameResult, modeResult, targetResult, stabilizationResult] =
    await Promise.allSettled([
      restRequest("/control/referenceFrames"),
      restRequest("/control/flightComputer/attitudeModes"),
      restRequest("/control/flightComputer/attitudeTrackTargets"),
      restRequest("/control/referenceFrame"),
      restRequest("/control/flightComputer/attitudeMode"),
      restRequest("/control/flightComputer/attitudeTrackTarget"),
      restRequest("/control/flightComputer/stabilization")
    ]);

  const value = result => result.status === "fulfilled" ? result.value : null;
  const frames = value(framesResult)?.frames;
  const modes = value(modesResult)?.modes;
  const targets = value(targetsResult)?.targets;
  const frame = value(frameResult)?.frame;
  const mode = value(modeResult)?.attitudeMode;
  const target = value(targetResult)?.attitudeTrackTarget;
  const stabilization = value(stabilizationResult)?.stabilization;

  if (Array.isArray(frames)) {
    fillSelect(referenceFrameSelect, frames.map(item => ({ value: item.name, label: item.name })), frame);
  }
  if (Array.isArray(modes)) {
    fillSelect(attitudeModeSelect, modes.map(item => ({ value: item.name, label: item.name })), mode);
  }
  if (Array.isArray(targets)) {
    fillSelect(attitudeTrackTargetSelect, targets.map(item => ({ value: item.name, label: item.name })), target);
  }
  if (typeof stabilization === "boolean") {
    stabilizationSelect.value = stabilization ? "true" : "false";
  } else if (typeof mode === "string") {
    stabilizationSelect.value = mode === "Auto" ? "true" : "false";
  }

  const errors = [framesResult, modesResult, targetsResult, frameResult, modeResult, targetResult, stabilizationResult]
    .filter(result => result.status === "rejected")
    .map(result => result.reason?.message || "request failed");
  if (showStatus) {
    commandStatus.textContent = errors.length
      ? `Autopilot state refresh incomplete: ${errors.join("; ")}`
      : "Autopilot state refreshed.";
    commandStatus.className = errors.length ? "message error" : "message success";
  }
}

async function sendRestCommand(path, body, description, onSuccess) {
  if (commandPending || !controlAvailable) return;
  commandPending = true;
  controlButtons.forEach(button => { button.disabled = true; });
  commandStatus.textContent = `Sending ${description}…`;
  commandStatus.className = "message";
  try {
    const data = await restRequest(path, {
      method: "PUT",
      headers: { "Content-Type": "application/json" },
      body: JSON.stringify(body)
    });
    if (data.error) throw new Error(data.error);
    if (onSuccess) onSuccess(data);
    commandStatus.textContent = `${description} acknowledged.`;
    commandStatus.className = "message success";
    pollCurrentConnections();
    refreshAutopilotState(false).catch(() => {});
  } catch (error) {
    commandStatus.textContent = `No acknowledgement for ${description}; outcome is unknown. ${error.message}`;
    commandStatus.className = "message error";
  } finally {
    commandPending = false;
    setControlAvailability(controlAvailable);
  }
}

function pollCurrentConnections() {
  const generation = connectionGeneration;
  let config;
  try {
    config = connectionConfig();
  } catch (error) {
    setOnline(false);
    resetDatalink(error.message);
    clearDiagnostics(error.message);
    diagnosticsStatus.textContent = error.message;
    diagnosticsStatus.className = "message error";
    return;
  }

  pollDatalink(generation, config);
  pollDiagnostics(generation, config).catch(error => {
    if (generation !== connectionGeneration) return;
    clearDiagnostics("Unavailable");
    diagnosticsStatus.textContent = `REST diagnostics failed: ${error.message}`;
    diagnosticsStatus.className = "message error";
  });
}

function restart() {
  connectionGeneration++;
  if (datalinkController) datalinkController.abort();
  if (diagnosticsController) diagnosticsController.abort();
  if (datalinkTimer) clearInterval(datalinkTimer);

  resetDatalink("Connecting to the configured datalink…");
  clearDiagnostics("Connecting…");
  pollCurrentConnections();
  refreshAutopilotState(false).catch(() => {});

  let rate = 500;
  try { rate = connectionConfig().rate; } catch { /* the validation message is shown by pollCurrentConnections */ }
  datalinkTimer = setInterval(pollCurrentConnections, rate);
}

async function sendCommand(label, expression, description) {
  if (commandPending || !controlAvailable) return;
  let config;
  try { config = connectionConfig(); }
  catch (error) {
    commandStatus.textContent = error.message;
    commandStatus.className = "message error";
    return;
  }

  commandPending = true;
  controlButtons.forEach(button => { button.disabled = true; });
  commandStatus.textContent = `Sending ${description}…`;
  commandStatus.className = "message";
  const url = endpoint(config, config.port, "/telemachus/datalink");
  const controller = new AbortController();
  const timeout = setTimeout(() => controller.abort(), 5000);
  try {
    const data = await fetchJson(url, {
      method: "POST",
      headers: { "Content-Type": "application/json" },
      body: JSON.stringify({ [label]: expression }),
      signal: controller.signal
    }, 5000);
    if (data[label] !== 0) throw new Error("The server did not acknowledge the command.");
    commandStatus.textContent = `${description} acknowledged. Check the diagnostics readout for the resulting state.`;
    commandStatus.className = "message success";
    throttleDirty = false;
    pollCurrentConnections();
  } catch (error) {
    commandStatus.textContent = `No acknowledgement for ${description}; outcome is unknown. Check the vessel before trying again. ${error.message}`;
    commandStatus.className = "message error";
  } finally {
    clearTimeout(timeout);
    commandPending = false;
    setControlAvailability(controlAvailable);
  }
}

throttleInput.addEventListener("input", () => {
  throttleDirty = true;
  updateThrottleValue();
});
document.getElementById("setThrottleButton").addEventListener("click", () => {
  sendCommand("throttle", `f.setThrottle[${Number(throttleInput.value).toFixed(2)}]`, "Throttle change");
});
document.getElementById("engineOnButton").addEventListener("click", () =>
  sendCommand("engine", "f.engine[true]", "Engine-on command"));
document.getElementById("engineOffButton").addEventListener("click", () =>
  sendCommand("engine", "f.engine[false]", "Engine-off command"));
document.getElementById("stageButton").addEventListener("click", () => {
  if (window.confirm("Stage the currently controlled vessel? This may ignite engines or release hardware."))
    sendCommand("stage", "f.stage", "Stage command");
});
setReferenceFrameButton.addEventListener("click", () => {
  if (!referenceFrameSelect.value) return;
  sendRestCommand("/control/referenceFrame", { frame: referenceFrameSelect.value }, `Reference frame ${referenceFrameSelect.value}`);
});
setAttitudeModeButton.addEventListener("click", () => {
  if (!attitudeModeSelect.value) return;
  sendRestCommand("/control/flightComputer/attitudeMode", { mode: attitudeModeSelect.value }, `Attitude mode ${attitudeModeSelect.value}`);
});
setAttitudeTrackTargetButton.addEventListener("click", () => {
  if (!attitudeTrackTargetSelect.value) return;
  sendRestCommand("/control/flightComputer/attitudeTrackTarget", { target: attitudeTrackTargetSelect.value },
    `Attitude orientation ${attitudeTrackTargetSelect.value}`);
});
setStabilizationButton.addEventListener("click", () => {
  const stabilization = stabilizationSelect.value === "true";
  sendRestCommand("/control/flightComputer/stabilization", { stabilization }, `Stabilization ${stabilization ? "enabled" : "disabled"}`);
});
refreshAutopilotButton.addEventListener("click", () => {
  refreshAutopilotState(true).catch(error => {
    commandStatus.textContent = `Autopilot state refresh failed: ${error.message}`;
    commandStatus.className = "message error";
  });
});

["host", "port", "restPort", "rate"].forEach(id =>
  document.getElementById(id).addEventListener("change", () => {
    throttleDirty = false;
    restart();
  }));

// When served over HTTP, default to the page's host for use from another device.
if (location.protocol.startsWith("http") && location.hostname)
  document.getElementById("host").value = location.hostname;

restart();
