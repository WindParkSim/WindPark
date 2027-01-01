using System.IO.Compression;
using System.Text;
using System.Text.Json;
using System.Text.Json.Serialization;

namespace WindPark.TurbinePhysicsLab;

/// <summary>
/// Generates a 100% offline self-contained interactive HTML curve dashboard (zero external CDN requests)
/// with model picker, 3-scale overlay mode (0.85 MW vs 3.0 MW vs 18.0 MW), scenario switcher,
/// dual-panel Canvas plots, and automated invariant pass/fail tables.
/// </summary>
public static class HtmlReportGenerator
{
    private static readonly JsonSerializerOptions CompactJson = new()
    {
        PropertyNamingPolicy = JsonNamingPolicy.CamelCase,
        DefaultIgnoreCondition = JsonIgnoreCondition.WhenWritingNull
    };

    public static void WriteReport(string outDir, LabSummaryDocument summary)
    {
        Directory.CreateDirectory(outDir);
        static double[][] PackSamples(IReadOnlyList<TimeSeriesSample> samples) =>
            samples.Select(static s => new[]
            {
                s.TimeSec,
                s.SimulatedTick,
                s.WindMps,
                s.PitchDeg,
                s.RotorRpm,
                s.ActiveMw,
                s.AeroTorqueKnm,
                s.GenTorqueKnm,
                s.BrakeTorqueKnm,
                s.BrakeDiscTempC,
                s.BrakePadWearPct
            }).ToArray();

        static object PackTrace(TraceResult trace) => new
        {
            trace.SourceLabel,
            trace.Metrics,
            trace.Invariants,
            samples = PackSamples(trace.Samples)
        };

        var compact = new
        {
            summary.GeneratedUtc,
            summary.ReferenceDtSec,
            summary.ScadaTimeDilation,
            summary.ModelCount,
            summary.ScenarioCount,
            runs = summary.Runs.Select(r => new
            {
                r.ModelId,
                r.DisplayName,
                r.RatedPowerMw,
                r.RotorDiameterM,
                r.Archetype,
                r.ScenarioId,
                r.ScenarioName,
                r.ScenarioDescription,
                r.PrimaryMetricNote,
                r.RotorPhysics,
                referenceTrace = PackTrace(r.ReferenceTrace),
                liveEngineTrace = r.LiveEngineTrace is null ? null : PackTrace(r.LiveEngineTrace)
            }).ToArray()
        };

        byte[] rawBytes = JsonSerializer.SerializeToUtf8Bytes(compact, CompactJson);
        using var gzStream = new MemoryStream();
        using (var gzip = new GZipStream(gzStream, CompressionLevel.SmallestSize, leaveOpen: true))
        {
            gzip.Write(rawBytes);
        }
        string payloadGzB64 = Convert.ToBase64String(gzStream.ToArray());

        string html = $$"""
<!DOCTYPE html>
<html lang="en">
<head>
<meta charset="utf-8" />
<meta name="viewport" content="width=device-width, initial-scale=1.0" />
<title>WindPark Turbine Physics Lab — Curve &amp; Invariant Dashboard</title>
<style>
  :root {
    --bg: #12151a;
    --panel: #1a1f27;
    --panel-alt: #212833;
    --border: #313b4a;
    --text: #dce3ec;
    --muted: #8b98aa;
    --ref: #4ea8de;
    --live: #e09f3e;
    --wind: #6c809a;
    --aero: #56cfe1;
    --gen: #74c69d;
    --brake: #e76f51;
    --pass: #52b788;
    --fail: #e76f51;
  }
  * { box-sizing: border-box; }
  body { margin: 0; font-family: "Segoe UI", system-ui, sans-serif; background: var(--bg); color: var(--text); font-size: 13px; }
  header { padding: 14px 20px; border-bottom: 1px solid var(--border); background: var(--panel); display: flex; flex-wrap: wrap; justify-content: space-between; align-items: center; gap: 12px; }
  header h1 { margin: 0; font-size: 16px; font-weight: 600; letter-spacing: 0.3px; }
  header .meta { color: var(--muted); font-size: 12px; font-family: Consolas, monospace; }
  .controls { display: flex; flex-wrap: wrap; gap: 10px; align-items: center; padding: 12px 20px; background: var(--panel-alt); border-bottom: 1px solid var(--border); }
  .controls label { color: var(--muted); font-size: 11px; text-transform: uppercase; letter-spacing: 0.5px; margin-right: 4px; }
  select, button { background: var(--panel); color: var(--text); border: 1px solid var(--border); border-radius: 3px; padding: 5px 10px; font-size: 12px; cursor: pointer; }
  button.active { border-color: var(--ref); background: #1e3142; }
  main { padding: 16px 20px 32px; max-width: 1560px; margin: 0 auto; }
  .banner { background: var(--panel); border: 1px solid var(--border); border-radius: 4px; padding: 10px 14px; margin-bottom: 14px; display: flex; flex-wrap: wrap; justify-content: space-between; gap: 12px; }
  .banner .desc { color: var(--text); max-width: 920px; }
  .banner .note { color: var(--muted); font-size: 12px; margin-top: 3px; }
  .kpis { display: grid; grid-template-columns: repeat(auto-fit, minmax(150px, 1fr)); gap: 8px; margin-bottom: 14px; }
  .kpi { background: var(--panel); border: 1px solid var(--border); border-radius: 4px; padding: 8px 10px; }
  .kpi .k { font-size: 11px; color: var(--muted); text-transform: uppercase; }
  .kpi .v { font-size: 15px; font-family: Consolas, monospace; margin-top: 3px; }
  .kpi .sub { font-size: 11px; font-family: Consolas, monospace; color: var(--live); margin-top: 2px; }
  .grid { display: grid; grid-template-columns: repeat(auto-fit, minmax(540px, 1fr)); gap: 12px; margin-bottom: 16px; }
  .chart-card { background: var(--panel); border: 1px solid var(--border); border-radius: 4px; padding: 10px 12px; }
  .chart-title { display: flex; justify-content: space-between; align-items: center; margin-bottom: 6px; font-weight: 600; font-size: 12px; }
  .legend { display: flex; gap: 12px; font-size: 11px; font-weight: 400; color: var(--muted); }
  .dot { display: inline-block; width: 9px; height: 3px; margin-right: 4px; vertical-align: middle; }
  canvas { width: 100%; height: 220px; display: block; }
  table { width: 100%; border-collapse: collapse; background: var(--panel); border: 1px solid var(--border); font-size: 12px; }
  th, td { padding: 6px 10px; border-bottom: 1px solid var(--border); text-align: left; }
  th { background: var(--panel-alt); color: var(--muted); font-weight: 600; font-size: 11px; text-transform: uppercase; }
  td.mono { font-family: Consolas, monospace; }
  .badge { display: inline-block; padding: 2px 6px; border-radius: 2px; font-size: 10px; font-weight: 700; font-family: Consolas, monospace; }
  .badge.pass { background: rgba(82,183,136,0.16); color: var(--pass); border: 1px solid rgba(82,183,136,0.45); }
  .badge.fail { background: rgba(231,111,81,0.16); color: var(--fail); border: 1px solid rgba(231,111,81,0.45); }
  h2 { font-size: 14px; margin: 18px 0 8px; color: var(--text); font-weight: 600; }
</style>
</head>
<body>
<header>
  <h1>WindPark Turbine Physics Lab (BL-182)</h1>
  <div class="meta" id="headerMeta"></div>
</header>
<div class="controls">
  <div>
    <label for="modelSelect">Model</label>
    <select id="modelSelect"></select>
  </div>
  <div>
    <label for="scenarioSelect">Scenario</label>
    <select id="scenarioSelect"></select>
  </div>
  <button id="axisToggle">X-Axis: Physical Seconds</button>
  <button id="compare3Btn">Overlay 3 Scales (0.85 / 3.0 / 18 MW)</button>
</div>
<main>
  <div class="banner">
    <div>
      <div class="desc" id="scenarioDesc"></div>
      <div class="note" id="scenarioNote"></div>
    </div>
    <div class="meta" id="modelSpecs"></div>
  </div>
  <div class="kpis" id="kpiStrip"></div>
  <div class="grid" id="chartGrid">
    <div class="chart-card"><div class="chart-title"><span>Rotor RPM &amp; Wind (m/s)</span><span class="legend" id="leg0"></span></div><canvas id="cRpm"></canvas></div>
    <div class="chart-card"><div class="chart-title"><span>Blade Pitch Angle (°)</span><span class="legend" id="leg1"></span></div><canvas id="cPitch"></canvas></div>
    <div class="chart-card"><div class="chart-title"><span>Active Power (MW)</span><span class="legend" id="leg2"></span></div><canvas id="cMw"></canvas></div>
    <div class="chart-card"><div class="chart-title"><span>Brake Disc Temperature (°C)</span><span class="legend" id="leg3"></span></div><canvas id="cTemp"></canvas></div>
    <div class="chart-card"><div class="chart-title"><span>Torques (kNm) — Reference Solver</span><span class="legend" id="leg4"></span></div><canvas id="cTorque"></canvas></div>
    <div class="chart-card"><div class="chart-title"><span>Brake Pad Wear (%)</span><span class="legend" id="leg5"></span></div><canvas id="cWear"></canvas></div>
  </div>
  <h2>Automated Physics Invariants (Selected Model &amp; Scenario)</h2>
  <table id="invTable"><thead><tr><th>Source</th><th>Invariant</th><th>Status</th><th>Expected</th><th>Actual</th></tr></thead><tbody></tbody></table>
  <h2 id="sumHeading">Global Summary Matrix (All Loaded Runs — Failures Highlighted)</h2>
  <table id="sumTable"><thead><tr><th>Model</th><th>Scenario</th><th>Ref Stop (s / ticks)</th><th>Live Stop (s / ticks)</th><th>Ref Peak Temp °C</th><th>Ref Max ΔPitch/t</th><th>Live Max ΔPitch/t</th><th>Ref Checks</th><th>Live Checks</th></tr></thead><tbody></tbody></table>
</main>
<script>
const DATA_GZ_B64 = "{{payloadGzB64}}";
const FIELD_IDX = { timeSec: 0, simulatedTick: 1, windMps: 2, pitchDeg: 3, rotorRpm: 4, activeMw: 5, aeroTorqueKnm: 6, genTorqueKnm: 7, brakeTorqueKnm: 8, brakeDiscTempC: 9, brakePadWearPct: 10 };
let DATA = null;
let useTicks = false;
let overlay3 = false;

const modelSel = document.getElementById('modelSelect');
const scenSel = document.getElementById('scenarioSelect');
const axisBtn = document.getElementById('axisToggle');
const cmpBtn = document.getElementById('compare3Btn');

async function loadData() {
  const bin = Uint8Array.from(atob(DATA_GZ_B64), c => c.charCodeAt(0));
  const stream = new Blob([bin]).stream().pipeThrough(new DecompressionStream('gzip'));
  return JSON.parse(await new Response(stream).text());
}

function findRun(mid, sid) {
  return DATA.runs.find(r => r.modelId === mid && r.scenarioId === sid);
}

function drawPlot(canvasId, legendId, seriesList, yUnit) {
  const canvas = document.getElementById(canvasId);
  const dpr = window.devicePixelRatio || 1;
  const w = canvas.clientWidth || 540;
  const h = canvas.clientHeight || 220;
  canvas.width = w * dpr;
  canvas.height = h * dpr;
  const ctx = canvas.getContext('2d');
  ctx.scale(dpr, dpr);
  ctx.clearRect(0, 0, w, h);

  const pad = { l: 48, r: 14, t: 10, b: 24 };
  const pw = w - pad.l - pad.r;
  const ph = h - pad.t - pad.b;

  let xMax = 1, yMin = Infinity, yMax = -Infinity;
  seriesList.forEach(s => {
    s.pts.forEach(p => {
      if (p.x > xMax) xMax = p.x;
      if (p.y < yMin) yMin = p.y;
      if (p.y > yMax) yMax = p.y;
    });
  });
  if (!Number.isFinite(yMin) || !Number.isFinite(yMax)) { yMin = 0; yMax = 1; }
  if (Math.abs(yMax - yMin) < 1e-4) { yMin -= 1; yMax += 1; }
  const yPad = (yMax - yMin) * 0.08;
  yMin -= yPad; yMax += yPad;

  const mapX = x => pad.l + (x / Math.max(0.001, xMax)) * pw;
  const mapY = y => pad.t + ph - ((y - yMin) / (yMax - yMin)) * ph;

  ctx.strokeStyle = '#252d3a';
  ctx.lineWidth = 1;
  ctx.font = '10px Consolas, monospace';
  ctx.fillStyle = '#8b98aa';
  for (let i = 0; i <= 4; i++) {
    const gy = pad.t + (ph * i) / 4;
    const val = yMax - ((yMax - yMin) * i) / 4;
    ctx.beginPath(); ctx.moveTo(pad.l, gy); ctx.lineTo(w - pad.r, gy); ctx.stroke();
    ctx.fillText(val.toFixed(Math.abs(val) >= 100 ? 0 : 1), 4, gy + 3);
  }
  for (let i = 0; i <= 5; i++) {
    const gx = pad.l + (pw * i) / 5;
    const xVal = (xMax * i) / 5;
    ctx.beginPath(); ctx.moveTo(gx, pad.t); ctx.lineTo(gx, h - pad.b); ctx.stroke();
    ctx.fillText(useTicks ? `${xVal.toFixed(1)}t` : `${xVal.toFixed(0)}s`, gx - 10, h - 7);
  }

  seriesList.forEach(s => {
    if (!s.pts.length) return;
    ctx.save();
    ctx.strokeStyle = s.color;
    ctx.lineWidth = s.width || 2;
    if (s.dash) ctx.setLineDash(s.dash);
    ctx.beginPath();
    s.pts.forEach((p, idx) => {
      const cx = mapX(p.x), cy = mapY(p.y);
      if (idx === 0) ctx.moveTo(cx, cy);
      else ctx.lineTo(cx, cy);
    });
    ctx.stroke();
    if (s.markers) {
      ctx.setLineDash([]);
      ctx.fillStyle = s.color;
      s.pts.forEach(p => {
        ctx.beginPath();
        ctx.arc(mapX(p.x), mapY(p.y), 2.5, 0, Math.PI * 2);
        ctx.fill();
      });
    }
    ctx.restore();
  });

  const leg = document.getElementById(legendId);
  leg.innerHTML = seriesList.map(s => `<span><i class="dot" style="background:${s.color}"></i>${s.label}</span>`).join('');
  ctx.fillStyle = '#6c809a';
  ctx.fillText(yUnit, pad.l + 4, pad.t + 10);
}

function pts(trace, field) {
  const xIdx = useTicks ? 1 : 0;
  const yIdx = FIELD_IDX[field];
  return trace.samples.map(s => ({ x: s[xIdx], y: s[yIdx] }));
}

function render() {
  const sid = scenSel.value;
  const mid = modelSel.value;
  const run = findRun(mid, sid);
  if (!run) return;

  document.getElementById('scenarioDesc').textContent = run.scenarioDescription;
  document.getElementById('scenarioNote').textContent = run.primaryMetricNote;
  const rp = run.rotorPhysics;
  const ratedKe = (0.5 * rp.rotorInertiaKgM2 * Math.pow(rp.ratedRotorRpm * 2 * Math.PI / 60, 2) / 1e6).toFixed(1);
  document.getElementById('modelSpecs').textContent =
    `Mass: ${rp.rotorMassTonnes}t | J: ${(rp.rotorInertiaKgM2/1e6).toFixed(2)}e6 kg·m² | Rated: ${rp.ratedRotorRpm} RPM (${ratedKe} MJ) | Slew: ${rp.normalPitchSlewDegPerSec}/${rp.emergencyPitchSlewDegPerSec}°/s | Brake: ${rp.mechanicalBrakeTorqueKnm} kNm`;

  const rm = run.referenceTrace.metrics;
  const lm = run.liveEngineTrace ? run.liveEngineTrace.metrics : null;
  document.getElementById('kpiStrip').innerHTML = [
    ['Stop Time (Ref)', rm.stopTimeSec >= 0 ? `${rm.stopTimeSec}s (${rm.stopTimeTicks}t)` : '—', lm ? `Live: ${lm.stopTimeSec >= 0 ? lm.stopTimeSec+'s ('+lm.stopTimeTicks+'t)' : '—'}` : ''],
    ['Sync Time (Ref)', rm.startupSyncTimeSec >= 0 ? `${rm.startupSyncTimeSec}s (${rm.startupSyncTimeTicks}t)` : '—', lm ? `Live: ${lm.startupSyncTimeSec >= 0 ? lm.startupSyncTimeSec+'s ('+lm.startupSyncTimeTicks+'t)' : '—'}` : ''],
    ['Peak RPM', `${rm.peakRpm} RPM`, lm ? `Live: ${lm.peakRpm} RPM` : ''],
    ['Peak Brake Temp', `${rm.peakBrakeDiscTempC} °C`, lm ? `Live: ${lm.peakBrakeDiscTempC} °C` : ''],
    ['Pad Wear Δ', `+${rm.brakePadWearDeltaPct}%`, lm ? `Live: +${lm.brakePadWearDeltaPct}%` : ''],
    ['Brake Energy', `${rm.brakeEnergyDissipatedMj} / ${rm.initialKineticEnergyMj} MJ`, `Max ΔPitch/t: ${rm.maxPitchJumpDegPerTick}°`],
  ].map(([k,v,s]) => `<div class="kpi"><div class="k">${k}</div><div class="v">${v}</div>${s ? `<div class="sub">${s}</div>` : ''}</div>`).join('');

  if (overlay3) {
    const trio = [
      { id: 'compact-starter-0p85mw', label: '0.85 MW', color: '#52b788' },
      { id: 'geared-dfig-3mw', label: '3.0 MW', color: '#4ea8de' },
      { id: 'offshore-mega-18mw', label: '18.0 MW', color: '#e76f51' },
    ].map(t => ({ ...t, run: findRun(t.id, sid) })).filter(t => t.run);

    drawPlot('cRpm', 'leg0', trio.map(t => ({ label: t.label, color: t.color, pts: pts(t.run.referenceTrace, 'rotorRpm') })), 'RPM');
    drawPlot('cPitch', 'leg1', trio.map(t => ({ label: t.label, color: t.color, pts: pts(t.run.referenceTrace, 'pitchDeg') })), 'deg');
    drawPlot('cMw', 'leg2', trio.map(t => ({ label: t.label, color: t.color, pts: pts(t.run.referenceTrace, 'activeMw') })), 'MW');
    drawPlot('cTemp', 'leg3', trio.map(t => ({ label: t.label, color: t.color, pts: pts(t.run.referenceTrace, 'brakeDiscTempC') })), '°C');
    drawPlot('cTorque', 'leg4', trio.map(t => ({ label: t.label + ' Aero', color: t.color, pts: pts(t.run.referenceTrace, 'aeroTorqueKnm') })), 'kNm');
    drawPlot('cWear', 'leg5', trio.map(t => ({ label: t.label, color: t.color, pts: pts(t.run.referenceTrace, 'brakePadWearPct') })), '%');
  } else {
    const ref = run.referenceTrace;
    const live = run.liveEngineTrace;
    const pair = (field, label) => {
      const list = [{ label: `Ref ${label}`, color: '#4ea8de', pts: pts(ref, field) }];
      if (live) list.push({ label: `Live ${label}`, color: '#e09f3e', pts: pts(live, field), markers: true, dash: [5,3] });
      return list;
    };
    drawPlot('cRpm', 'leg0', [...pair('rotorRpm','RPM'), { label: 'Wind m/s', color: '#6c809a', width: 1.2, dash: [2,3], pts: pts(ref, 'windMps') }], 'RPM / m/s');
    drawPlot('cPitch', 'leg1', pair('pitchDeg', 'Pitch'), 'deg');
    drawPlot('cMw', 'leg2', pair('activeMw', 'MW'), 'MW');
    drawPlot('cTemp', 'leg3', pair('brakeDiscTempC', 'Disc °C'), '°C');
    drawPlot('cTorque', 'leg4', [
      { label: 'Aero', color: '#56cfe1', pts: pts(ref, 'aeroTorqueKnm') },
      { label: 'Gen', color: '#74c69d', pts: pts(ref, 'genTorqueKnm') },
      { label: 'Brake', color: '#e76f51', pts: pts(ref, 'brakeTorqueKnm') },
    ], 'kNm');
    drawPlot('cWear', 'leg5', pair('brakePadWearPct', 'Wear %'), '%');
  }

  const invBody = document.querySelector('#invTable tbody');
  const rows = [];
  const addInv = (src, list) => list.forEach(c => rows.push(
    `<tr><td>${src}</td><td class="mono">${c.name}</td><td><span class="badge ${c.passed?'pass':'fail'}">${c.passed?'PASS':'FAIL'}</span></td><td>${c.expected}</td><td class="mono">${c.actual}</td></tr>`
  ));
  addInv('Reference (0.1s)', run.referenceTrace.invariants);
  if (run.liveEngineTrace) addInv('Live Engine', run.liveEngineTrace.invariants);
  invBody.innerHTML = rows.join('');
}

async function init() {
  try {
    DATA = await loadData();
  } catch (err) {
    document.getElementById('headerMeta').textContent = `Failed to decompress embedded dataset (requires DecompressionStream): ${err}`;
    return;
  }

  const models = [...new Map(DATA.runs.map(r => [r.modelId, r])).values()];
  const scenarios = [...new Map(DATA.runs.map(r => [r.scenarioId, r])).values()];

  document.getElementById('headerMeta').textContent =
    `Models: ${DATA.modelCount} | Scenarios: ${DATA.scenarioCount} | dt: ${DATA.referenceDtSec}s | SCADA Dilation: ${DATA.scadaTimeDilation}× | Generated: ${DATA.generatedUtc}`;

  models.forEach(m => {
    const o = document.createElement('option');
    o.value = m.modelId;
    o.textContent = `${m.ratedPowerMw.toFixed(2)} MW — ${m.displayName} (${m.rotorDiameterM}m)`;
    modelSel.appendChild(o);
  });
  if (models.some(m => m.modelId === 'geared-dfig-3mw')) modelSel.value = 'geared-dfig-3mw';

  scenarios.forEach(s => {
    const o = document.createElement('option');
    o.value = s.scenarioId;
    o.textContent = s.scenarioName;
    scenSel.appendChild(o);
  });

  const params = new URLSearchParams(window.location.search);
  const pModel = params.get('model');
  if (pModel && models.some(m => m.modelId === pModel)) modelSel.value = pModel;
  const pScenario = params.get('scenario');
  if (pScenario && scenarios.some(s => s.scenarioId === pScenario)) scenSel.value = pScenario;
  if (params.get('ticks') === '1') {
    useTicks = true;
    axisBtn.textContent = 'X-Axis: SCADA Ticks (1 min)';
    axisBtn.classList.add('active');
  }
  if (params.get('overlay3') === '1') {
    overlay3 = true;
    cmpBtn.classList.add('active');
  }
  if (params.get('compact') === '1') {
    document.getElementById('sumHeading').style.display = 'none';
    document.getElementById('sumTable').style.display = 'none';
  }

  axisBtn.onclick = () => {
    useTicks = !useTicks;
    axisBtn.textContent = useTicks ? 'X-Axis: SCADA Ticks (1 min)' : 'X-Axis: Physical Seconds';
    axisBtn.classList.toggle('active', useTicks);
    render();
  };
  cmpBtn.onclick = () => {
    overlay3 = !overlay3;
    cmpBtn.classList.toggle('active', overlay3);
    render();
  };
  modelSel.onchange = render;
  scenSel.onchange = render;
  window.onresize = render;

  const sumBody = document.querySelector('#sumTable tbody');
  sumBody.innerHTML = DATA.runs.map(r => {
    const rm = r.referenceTrace.metrics;
    const lm = r.liveEngineTrace ? r.liveEngineTrace.metrics : null;
    const rf = r.referenceTrace.invariants.filter(i => !i.passed).map(i => i.name);
    const lf = r.liveEngineTrace ? r.liveEngineTrace.invariants.filter(i => !i.passed).map(i => i.name) : [];
    return `<tr>
      <td class="mono">${r.modelId}</td>
      <td>${r.scenarioId}</td>
      <td class="mono">${rm.stopTimeSec >= 0 ? rm.stopTimeSec+'s / '+rm.stopTimeTicks+'t' : '—'}</td>
      <td class="mono">${lm && lm.stopTimeSec >= 0 ? lm.stopTimeSec+'s / '+lm.stopTimeTicks+'t' : '—'}</td>
      <td class="mono">${rm.peakBrakeDiscTempC}</td>
      <td class="mono">${rm.maxPitchJumpDegPerTick}°</td>
      <td class="mono">${lm ? lm.maxPitchJumpDegPerTick+'°' : '—'}</td>
      <td>${rf.length ? `<span class="badge fail">${rf.join(', ')}</span>` : '<span class="badge pass">ALL PASS</span>'}</td>
      <td>${r.liveEngineTrace ? (lf.length ? `<span class="badge fail">${lf.join(', ')}</span>` : '<span class="badge pass">ALL PASS</span>') : '—'}</td>
    </tr>`;
  }).join('');

  render();
  document.body.dataset.ready = '1';
}

init();
</script>
</body>
</html>
""";

        File.WriteAllText(Path.Combine(outDir, "index.html"), html, new UTF8Encoding(false));
    }
}
