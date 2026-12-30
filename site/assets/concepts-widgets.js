/* WindPark Core Concepts Interactive Engineering Demonstrators
 * Zero-dependency registry mounted via <div class="scada-widget concept-widget" data-concept-widget="id"></div>
 * Reuses Graphite Dark .scada-widget/.sw-* classes from styles.css.
 */
(function () {
  "use strict";

  function esc(v) {
    return String(v)
      .replace(/&/g, "&amp;")
      .replace(/</g, "&lt;")
      .replace(/>/g, "&gt;")
      .replace(/"/g, "&quot;");
  }

  function spurGearPath(cx, cy, outerR, innerR, teeth) {
    const pts = [];
    const step = (Math.PI * 2) / teeth;
    for (let i = 0; i < teeth; i += 1) {
      const a0 = i * step;
      const a1 = a0 + step * 0.22;
      const a2 = a0 + step * 0.34;
      const a3 = a0 + step * 0.66;
      const a4 = a0 + step * 0.78;
      pts.push([cx + Math.cos(a0) * innerR, cy + Math.sin(a0) * innerR]);
      pts.push([cx + Math.cos(a1) * innerR, cy + Math.sin(a1) * innerR]);
      pts.push([cx + Math.cos(a2) * outerR, cy + Math.sin(a2) * outerR]);
      pts.push([cx + Math.cos(a3) * outerR, cy + Math.sin(a3) * outerR]);
      pts.push([cx + Math.cos(a4) * innerR, cy + Math.sin(a4) * innerR]);
    }
    return "M" + pts.map(function (p) { return p[0].toFixed(1) + "," + p[1].toFixed(1); }).join("L") + "Z";
  }

  // Smooth tapered utility airfoil blade extending upward from origin (0,0) to (0,-length)
  function bladePath(len) {
    return (
      "M-3.4,-5 " +
      "C-7.2," + (-len * 0.22).toFixed(1) + " -6.4," + (-len * 0.56).toFixed(1) + " -2.4," + (-len * 0.96).toFixed(1) + " " +
      "Q-0.4," + (-len).toFixed(1) + " 1.2," + (-len * 0.96).toFixed(1) + " " +
      "C2.8," + (-len * 0.52).toFixed(1) + " 3.2," + (-len * 0.2).toFixed(1) + " 3.4,-5 Z"
    );
  }

  // 1. Utility Wind Turbine Aerodynamics & Storm Cut-Out Simulator
  function mountWindTurbine(root) {
    let windMph = 21;
    let paused = false;
    let angle = 18;
    let lastTs = null;

    function calcState(mph) {
      const ms = mph / 2.237;
      if (mph < 7) {
        return {
          ms: ms, rpm: 0, mw: 0, pitch: 48,
          posLabel: "Resting (Waiting)",
          foilLabel: "Waiting for Wind",
          foilColor: "#94a1ae",
          label: "WAITING FOR WIND",
          badge: "sw-badge--info",
          statusCls: ""
        };
      }
      if (mph > 55) {
        return {
          ms: ms, rpm: 0, mw: 0, pitch: 88,
          posLabel: "Turned Edge-On",
          foilLabel: "Turned Edge-On (Safe)",
          foilColor: "#ff8c91",
          label: "STORM SAFE MODE",
          badge: "sw-badge--crit",
          statusCls: "sw-status-bar--crit"
        };
      }
      if (mph <= 27) {
        const norm = (mph - 7) / 20;
        const mw = Math.min(3.6, 3.6 * Math.pow(norm, 2.25));
        const rpm = 6.2 + norm * 7.8;
        return {
          ms: ms, rpm: rpm, mw: mw, pitch: 0.5,
          posLabel: "Catching Wind",
          foilLabel: "Catching Wind",
          foilColor: "#8adba8",
          label: "MAKING ELECTRICITY",
          badge: "sw-badge--ok",
          statusCls: "sw-status-bar--ok"
        };
      }
      const over = (mph - 27) / 28;
      return {
        ms: ms, rpm: 14.0, mw: 3.6, pitch: 2.0 + over * 22.0,
        posLabel: "Spilling Extra Wind",
        foilLabel: "Tilting Edge-On",
        foilColor: "#f0ae43",
        label: "FULL POWER (STEADY)",
        badge: "sw-badge--ok",
        statusCls: "sw-status-bar--ok"
      };
    }

    root.innerHTML =
      '<div class="sw-header">' +
        '<span class="sw-try-pill">TRY IT &bull; INTERACTIVE</span><span class="sw-eyebrow">Interactive Model // How Wind Spins a Turbine</span>' +
        '<span class="sw-badge sw-badge--ok" data-el="badge">MAKING ELECTRICITY</span>' +
      '</div>' +
      '<div class="sw-body">' +
        '<div class="cw-svg-wrap">' +
          '<svg viewBox="0 0 620 250" width="100%" role="img" aria-label="Animated wind turbine reacting to wind speed from calm air to storm winds">' +
            '<defs>' +
              '<linearGradient id="cw-sky" x1="0" y1="0" x2="0" y2="1">' +
                '<stop offset="0%" stop-color="#111923"/><stop offset="100%" stop-color="#1a2430"/>' +
              '</linearGradient>' +
              '<linearGradient id="cw-tower" x1="0" y1="0" x2="1" y2="0">' +
                '<stop offset="0%" stop-color="#8b97a4"/><stop offset="45%" stop-color="#e2e8f0"/><stop offset="100%" stop-color="#6b7785"/>' +
              '</linearGradient>' +
            '</defs>' +
            '<rect width="620" height="250" fill="url(#cw-sky)"/>' +
            '<path d="M0,218 Q180,204 340,214 T620,212 L620,250 L0,250 Z" fill="#17241e"/>' +
            '<line x1="0" y1="216" x2="620" y2="216" stroke="#2c4938" stroke-width="2"/>' +
            '<g data-el="wind-arrows" stroke="#7cb9e2" stroke-width="2" stroke-linecap="round" opacity="0.85">' +
              '<line x1="36" y1="74" x2="112" y2="74"/><polygon points="112,69 124,74 112,79" fill="#7cb9e2" stroke="none"/>' +
              '<line x1="22" y1="114" x2="98" y2="114"/><polygon points="98,109 110,114 98,119" fill="#7cb9e2" stroke="none"/>' +
              '<line x1="42" y1="154" x2="118" y2="154"/><polygon points="118,149 130,154 118,159" fill="#7cb9e2" stroke="none"/>' +
            '</g>' +
            '<text data-el="wind-label" x="26" y="42" fill="#7cb9e2" font-family="Consolas, monospace" font-size="11.5" font-weight="700">WIND: 21 mph (9.4 m/s)</text>' +
            '<g transform="translate(278,114)">' +
              '<polygon points="-7,104 7,104 4,0 -4,0" fill="url(#cw-tower)" stroke="#4a5562" stroke-width="0.7"/>' +
              '<rect x="-12" y="102" width="24" height="5" fill="#47535e"/>' +
              '<g>' +
                '<path d="M-24,-10 L20,-10 Q28,-10 28,-2 L28,4 Q28,11 20,11 L-24,11 Q-30,11 -30,2 L-30,-2 Q-30,-10 -24,-10 Z" fill="#cfd6dd" stroke="#5a6572" stroke-width="1"/>' +
                '<rect x="8" y="-14" width="12" height="5" rx="1" fill="#8b97a4"/>' +
              '</g>' +
              '<g transform="translate(-26,0)">' +
                '<g data-el="blades">' +
                  '<path data-el="b1" d="' + bladePath(86) + '" fill="#edf2f7" stroke="#9aa6b2" stroke-width="0.8"/>' +
                  '<path data-el="b2" d="' + bladePath(86) + '" fill="#edf2f7" stroke="#9aa6b2" stroke-width="0.8" transform="rotate(120)"/>' +
                  '<path data-el="b3" d="' + bladePath(86) + '" fill="#edf2f7" stroke="#9aa6b2" stroke-width="0.8" transform="rotate(240)"/>' +
                '</g>' +
                '<circle cx="0" cy="0" r="8.5" fill="#e2e8f0" stroke="#4a5562" stroke-width="1.2"/>' +
                '<circle cx="0" cy="0" r="3" fill="#4ead73"/>' +
              '</g>' +
            '</g>' +
            '<g transform="translate(402,60)">' +
              '<rect x="0" y="0" width="196" height="122" rx="5" fill="rgba(14,17,20,0.88)" stroke="#2c343d"/>' +
              '<text x="14" y="23" fill="#94a1ae" font-family="Consolas, monospace" font-size="10" font-weight="700">HOW THE BLADE TILTS</text>' +
              '<line x1="20" y1="68" x2="176" y2="68" stroke="#36414c" stroke-dasharray="3 3"/>' +
              '<g data-el="foil" transform="translate(98,68)">' +
                '<path d="M-44,0 C-32,-12 10,-10 46,0 C10,5 -30,6 -44,0 Z" fill="#cfd6dd" stroke="#7cb9e2" stroke-width="1.5"/>' +
                '<circle cx="-12" cy="0" r="3" fill="#4ead73"/>' +
              '</g>' +
              '<text data-el="foil-text" x="98" y="106" text-anchor="middle" fill="#8adba8" font-family="Consolas, monospace" font-size="10.5" font-weight="700">Catching Wind</text>' +
            '</g>' +
          '</svg>' +
        '</div>' +
        '<div class="cw-slider-row">' +
          '<label class="cw-label" for="cw-wind-range">Wind Speed: <strong data-el="wind-val">21 mph (9.4 m/s)</strong></label>' +
          '<input id="cw-wind-range" class="cw-range" type="range" min="0" max="64" step="1" value="21">' +
        '</div>' +
        '<div class="sw-toolbar">' +
          '<button type="button" class="sw-btn" data-preset="4">Calm (4 mph)</button>' +
          '<button type="button" class="sw-btn" data-preset="20">Breeze (20 mph)</button>' +
          '<button type="button" class="sw-btn" data-preset="32">Full Power (32 mph)</button>' +
          '<button type="button" class="sw-btn sw-btn--danger" data-preset="60">Storm (60 mph)</button>' +
          '<button type="button" class="sw-btn" data-el="pause">Pause</button>' +
        '</div>' +
        '<div class="cw-metrics">' +
          '<div class="cw-metric"><span>Electricity Made</span><strong data-el="mw">1.65 MW</strong></div>' +
          '<div class="cw-metric"><span>Homes Powered</span><strong data-el="homes">~1,320 homes</strong></div>' +
          '<div class="cw-metric"><span>Blade Speed</span><strong data-el="rpm">11.8 turns/min</strong></div>' +
          '<div class="cw-metric"><span>Blade Position</span><strong data-el="pitch">Catching Wind</strong></div>' +
        '</div>' +
        '<div class="sw-status-bar sw-status-bar--ok" data-el="status">Steady breeze! The curved blades catch the wind and spin smoothly to make electricity.</div>' +
      '</div>';

    const el = function (k) { return root.querySelector('[data-el="' + k + '"]'); };
    const range = root.querySelector("#cw-wind-range");

    function updateUI() {
      const s = calcState(windMph);
      el("badge").className = "sw-badge " + s.badge;
      el("badge").textContent = s.label;
      el("wind-val").textContent = windMph + " mph (" + s.ms.toFixed(1) + " m/s)";
      el("mw").textContent = s.mw.toFixed(2) + " MW";
      el("rpm").textContent = s.rpm.toFixed(1) + " turns/min";
      el("pitch").textContent = s.posLabel;
      el("homes").textContent = s.mw > 0 ? "~" + Math.round(s.mw * 800).toLocaleString() + " homes" : "0 homes";
      el("wind-label").textContent = "WIND: " + windMph + " mph (" + s.ms.toFixed(1) + " m/s)";
      el("foil").setAttribute("transform", "translate(98,68) rotate(" + (-s.pitch).toFixed(1) + ")");
      el("foil-text").textContent = s.foilLabel;
      el("foil-text").setAttribute("fill", s.foilColor);

      const arrows = el("wind-arrows");
      arrows.setAttribute("opacity", windMph < 3 ? "0.25" : (windMph > 50 ? "1" : "0.85"));

      // Visually thin blades slightly as pitch approaches edge-on
      const thin = Math.max(0.28, Math.cos((s.pitch * Math.PI) / 180));
      ["b1", "b2", "b3"].forEach(function (bid, i) {
        const base = i * 120;
        el(bid).setAttribute("transform", "rotate(" + base + ") scale(" + thin.toFixed(2) + ",1)");
      });

      const status = el("status");
      status.className = "sw-status-bar " + s.statusCls;
      if (windMph < 7) {
        status.textContent = "The air is too calm (under 7 mph). There is not enough breeze to turn these giant blades, so the turbine waits quietly.";
      } else if (windMph > 55) {
        status.textContent = "Storm winds are too strong (over 55 mph)! The blades twist edge-on so wind slides right past them, and the turbine parks safely.";
      } else if (windMph > 27) {
        status.textContent = "Full power (3.6 MW)! The blades tilt slightly edge-on to spill extra wind so the turbine stays steady and safe instead of spinning too fast.";
      } else {
        status.textContent = "Steady breeze! Wind glides over the curved blades like airplane wings, pulling the rotor around to make electricity.";
      }
    }

    range.addEventListener("input", function () {
      windMph = parseInt(range.value, 10);
      updateUI();
    });

    root.querySelectorAll("[data-preset]").forEach(function (btn) {
      btn.addEventListener("click", function () {
        windMph = parseInt(btn.getAttribute("data-preset"), 10);
        range.value = String(windMph);
        updateUI();
      });
    });

    el("pause").addEventListener("click", function () {
      paused = !paused;
      el("pause").textContent = paused ? "Resume" : "Pause";
    });

    function tick(ts) {
      if (lastTs === null) {
        lastTs = ts;
      }
      const dt = Math.min(0.05, (ts - lastTs) / 1000);
      lastTs = ts;
      if (!paused) {
        const s = calcState(windMph);
        if (s.rpm > 0) {
          angle = (angle + s.rpm * 6 * dt * 1.4) % 360;
          el("blades").setAttribute("transform", "rotate(" + angle.toFixed(1) + ")");
        }
      }
      requestAnimationFrame(tick);
    }

    updateUI();
    requestAnimationFrame(tick);
  }

  // 2. Interactive Electromagnetic Generator & Glowing Load Lamp
  function mountGenerator(root) {
    let running = false;
    let speedPct = 65;
    let angle = 0;
    let phase = 0;
    let lastTs = null;

    root.innerHTML =
      '<div class="sw-header">' +
        '<span class="sw-try-pill">TRY IT &bull; INTERACTIVE</span><span class="sw-eyebrow">Interactive Model // Spinning Magnet &amp; Lightbulb</span>' +
        '<span class="sw-badge sw-badge--info" data-el="badge">OFF</span>' +
      '</div>' +
      '<div class="sw-body">' +
        '<div class="cw-svg-wrap">' +
          '<svg viewBox="0 0 620 205" width="100%" role="img" aria-label="Interactive spinning magnet generator sending electricity through a power smoother to a glowing lightbulb">' +
            '<defs>' +
              '<radialGradient id="cw-lamp-glow" cx="50%" cy="50%" r="50%">' +
                '<stop offset="0%" stop-color="#fff6d6" stop-opacity="1"/>' +
                '<stop offset="45%" stop-color="#f0ae43" stop-opacity="0.72"/>' +
                '<stop offset="100%" stop-color="#f0ae43" stop-opacity="0"/>' +
              '</radialGradient>' +
            '</defs>' +
            '<rect width="620" height="205" fill="#0e1114"/>' +
            // Stator housing & copper windings
            '<circle cx="118" cy="100" r="64" fill="#182028" stroke="#5b6673" stroke-width="2"/>' +
            '<circle cx="118" cy="100" r="52" fill="#0e1114" stroke="#d98236" stroke-width="11" stroke-dasharray="14 6"/>' +
            '<g data-el="rotor" transform="translate(118,100)">' +
              '<rect x="-32" y="-14" width="32" height="28" rx="3" fill="#e55960"/>' +
              '<rect x="0" y="-14" width="32" height="28" rx="3" fill="#58a4d6"/>' +
              '<text x="-16" y="5" text-anchor="middle" fill="#fff" font-family="Consolas, monospace" font-size="13" font-weight="700">N</text>' +
              '<text x="16" y="5" text-anchor="middle" fill="#fff" font-family="Consolas, monospace" font-size="13" font-weight="700">S</text>' +
              '<circle cx="0" cy="0" r="5" fill="#e2e8f0"/>' +
            '</g>' +
            '<text x="118" y="186" text-anchor="middle" fill="#d5dce3" font-family="Consolas, monospace" font-size="10">SPINNING MAGNET + COPPER WIRE</text>' +
            // Wire 1 (variable wave)
            '<path d="M182,100 L248,100" stroke="#47535e" stroke-width="4"/>' +
            '<path data-el="wave-in" d="M184,100 L246,100" fill="none" stroke="#58a4d6" stroke-width="2.2" opacity="0.25"/>' +
            // Power smoother box
            '<rect x="250" y="60" width="152" height="80" rx="5" fill="#152938" stroke="#58a4d6" stroke-width="2"/>' +
            '<text x="326" y="88" text-anchor="middle" fill="#7cb9e2" font-family="Consolas, monospace" font-size="10.5" font-weight="700">POWER SMOOTHER</text>' +
            '<text x="326" y="105" text-anchor="middle" fill="#edf2f7" font-family="Consolas, monospace" font-size="10">(CONVERTER)</text>' +
            '<text data-el="conv-hz" x="326" y="126" text-anchor="middle" fill="#94a1ae" font-family="Consolas, monospace" font-size="9">OFF</text>' +
            // Wire 2 (clean 60 Hz)
            '<path d="M402,100 L488,100" stroke="#47535e" stroke-width="4"/>' +
            '<path data-el="wave-out" d="M404,100 L486,100" fill="none" stroke="#4ead73" stroke-width="2.4" opacity="0.25"/>' +
            // Lamp assembly
            '<circle data-el="glow" cx="532" cy="96" r="62" fill="url(#cw-lamp-glow)" opacity="0"/>' +
            '<circle data-el="bulb" cx="532" cy="94" r="31" fill="#1e242c" stroke="#64707d" stroke-width="2.5"/>' +
            '<path data-el="filament" d="M522,110 L522,92 L528,84 L536,84 L542,92 L542,110" fill="none" stroke="#525d68" stroke-width="2.5" stroke-linejoin="round"/>' +
            '<rect x="518" y="122" width="28" height="16" rx="2" fill="#4f5964" stroke="#808b97"/>' +
            '<text data-el="lamp-label" x="532" y="160" text-anchor="middle" fill="#94a1ae" font-family="Consolas, monospace" font-size="10" font-weight="700">LIGHTBULB: OFF</text>' +
          '</svg>' +
        '</div>' +
        '<div class="sw-toolbar">' +
          '<button type="button" class="sw-btn sw-btn--amber" data-el="toggle">Turn Generator ON</button>' +
          '<button type="button" class="sw-btn" data-spd="35">Gentle Wind (35%)</button>' +
          '<button type="button" class="sw-btn" data-spd="70">Steady Wind (70%)</button>' +
          '<button type="button" class="sw-btn" data-spd="100">Strong Wind (100%)</button>' +
        '</div>' +
        '<div class="cw-slider-row">' +
          '<label class="cw-label" for="cw-gen-range">How Fast the Wind Spins the Magnet: <strong data-el="spd-val">65%</strong></label>' +
          '<input id="cw-gen-range" class="cw-range" type="range" min="15" max="100" step="1" value="65">' +
        '</div>' +
        '<div class="cw-metrics">' +
          '<div class="cw-metric"><span>Magnet Spin Speed</span><strong data-el="rpm">0 RPM</strong></div>' +
          '<div class="cw-metric"><span>Raw Wavy Power</span><strong data-el="rawhz">0.0 Hz</strong></div>' +
          '<div class="cw-metric"><span>Smooth Home Power</span><strong data-el="outhz">0.0 Hz</strong></div>' +
          '<div class="cw-metric"><span>Homes Powered</span><strong data-el="homes">0 homes</strong></div>' +
        '</div>' +
        '<div class="sw-status-bar" data-el="status">Generator is off. Click <strong>Turn Generator ON</strong> to spin the magnet inside the copper wire and light up the bulb.</div>' +
      '</div>';

    const el = function (k) { return root.querySelector('[data-el="' + k + '"]'); };
    const range = root.querySelector("#cw-gen-range");

    function updateUI() {
      const f = running ? speedPct / 100 : 0;
      const rpm = Math.round(f * 1500);
      const rawHz = f * 50.0;
      const kw = Math.round(Math.pow(f, 1.8) * 3600);
      const homes = Math.round((kw / 1000) * 800);
      el("toggle").textContent = running ? "Turn Generator OFF" : "Turn Generator ON";
      el("toggle").className = running ? "sw-btn sw-btn--danger" : "sw-btn sw-btn--amber";
      el("badge").className = "sw-badge " + (running ? "sw-badge--ok" : "sw-badge--info");
      el("badge").textContent = running ? "MAKING POWER" : "OFF";
      el("spd-val").textContent = speedPct + "%";
      el("rpm").textContent = rpm.toLocaleString() + " RPM";
      el("rawhz").textContent = rawHz.toFixed(1) + " Hz";
      el("outhz").textContent = running ? "60.0 Hz Steady" : "0.0 Hz";
      el("conv-hz").textContent = running ? "STEADY 60 Hz FOR HOMES" : "OFF";
      el("conv-hz").setAttribute("fill", running ? "#8adba8" : "#94a1ae");
      el("homes").textContent = running ? "~" + homes.toLocaleString() + " homes" : "0 homes";
      el("glow").setAttribute("opacity", (f * 0.95).toFixed(2));
      el("bulb").setAttribute("fill", running ? "rgba(255,226,138," + (0.25 + f * 0.72).toFixed(2) + ")" : "#1e242c");
      el("bulb").setAttribute("stroke", running ? "#f0ae43" : "#64707d");
      el("filament").setAttribute("stroke", running ? "#fff7d6" : "#525d68");
      el("wave-in").setAttribute("opacity", running ? "1" : "0.2");
      el("wave-out").setAttribute("opacity", running ? "1" : "0.2");
      el("lamp-label").textContent = running ? "LIGHTBULB: " + (f >= 0.9 ? "BRIGHT (100%)" : Math.round(f * 100) + "%") : "LIGHTBULB: OFF";
      el("lamp-label").setAttribute("fill", running ? "#f0ae43" : "#94a1ae");
      el("status").className = "sw-status-bar " + (running ? "sw-status-bar--ok" : "");
      el("status").innerHTML = running
        ? "The spinning magnet pushes tiny electrical charges through the copper wire at <strong>" + rawHz.toFixed(1) + " Hz</strong>. The Power Smoother turns that bumpy wind power into a steady <strong>60.0 Hz</strong> beat so home lights never flicker! (Output: " + kw.toLocaleString() + " kW)"
        : "Generator is off. Click <strong>Turn Generator ON</strong> to spin the magnet inside the copper wire and light up the bulb.";
    }

    function wavePath(xStart, xEnd, amp, cycles, ph) {
      const pts = [];
      for (let i = 0; i <= 28; i += 1) {
        const t = i / 28;
        const x = xStart + t * (xEnd - xStart);
        const y = 100 + Math.sin(t * cycles * Math.PI * 2 - ph) * amp;
        pts.push(x.toFixed(1) + "," + y.toFixed(1));
      }
      return "M" + pts.join("L");
    }

    el("toggle").addEventListener("click", function () {
      running = !running;
      updateUI();
    });
    range.addEventListener("input", function () {
      speedPct = parseInt(range.value, 10);
      updateUI();
    });
    root.querySelectorAll("[data-spd]").forEach(function (btn) {
      btn.addEventListener("click", function () {
        speedPct = parseInt(btn.getAttribute("data-spd"), 10);
        range.value = String(speedPct);
        if (!running) {
          running = true;
        }
        updateUI();
      });
    });

    function tick(ts) {
      if (lastTs === null) { lastTs = ts; }
      const dt = Math.min(0.05, (ts - lastTs) / 1000);
      lastTs = ts;
      if (running) {
        const f = speedPct / 100;
        angle = (angle + dt * f * 440) % 360;
        phase += dt * (4 + f * 9);
        el("rotor").setAttribute("transform", "translate(118,100) rotate(" + angle.toFixed(1) + ")");
        el("wave-in").setAttribute("d", wavePath(184, 246, 14 * f, 1.5 + f * 2.5, phase));
        el("wave-out").setAttribute("d", wavePath(404, 486, 12, 3.0, phase * 1.1));
      }
      requestAnimationFrame(tick);
    }

    updateUI();
    requestAnimationFrame(tick);
  }

  // 3. Interactive Gearbox Step-Up vs. Direct-Drive Demonstrator
  function mountGearbox(root) {
    let mode = "utility"; // 1 | 15 | utility | dd
    let inRpm = 12;
    let angle = 0;
    let lastTs = null;

    const MODES = {
      "1": {
        label: "No Gears (1 turn -> 1 spin)",
        boost: "No boost",
        ready: "Too Slow",
        ratio: 1,
        visRatio: 1,
        takeaway: "Too slow for a normal generator!",
        desc: "Without gears, the generator turns at the exact same slow speed as the giant blades. That is way too slow for a normal compact generator to make strong electricity."
      },
      "15": {
        label: "Small Gear (1 turn -> 15 spins)",
        boost: "15x faster",
        ready: "Partway",
        ratio: 15,
        visRatio: 2.6,
        takeaway: "1 slow blade turn = 15 faster spins!",
        desc: "One gear wheel gives a nice speed boost, just like switching up on a bicycle! Still, most big wind turbines need more than one gear stage to reach full generator speed."
      },
      "utility": {
        label: "Turbine Gearbox (1 turn -> 100 spins)",
        boost: "100x faster",
        ready: "Yes! Full Speed",
        ratio: 100,
        visRatio: 4.5,
        takeaway: "1 slow blade turn = 100 fast spins!",
        desc: "Real geared wind turbines stack toothed wheels inside a gearbox filled with cooling oil. One slow turn of the giant blades spins the generator 100 times faster!"
      },
      "dd": {
        label: "Giant Magnet Ring (No Gears)",
        boost: "Direct ring",
        ready: "Yes! Big Magnet Ring",
        ratio: 1,
        visRatio: 1,
        takeaway: "Big magnet ring works even at slow speed!",
        desc: "Direct-drive turbines skip the gearbox completely! They bolt the blades straight onto a huge donut-shaped ring packed with extra magnets, so it makes plenty of power even while spinning slowly."
      }
    };

    const bigPath = spurGearPath(0, 0, 68, 57, 24);
    const smallPath = spurGearPath(0, 0, 30, 22, 10);

    root.innerHTML =
      '<div class="sw-header">' +
        '<span class="sw-try-pill">TRY IT &bull; INTERACTIVE</span><span class="sw-eyebrow">Interactive Model // How Gears Speed Up Slow Blades</span>' +
        '<span class="sw-badge sw-badge--ok" data-el="badge">100x FASTER</span>' +
      '</div>' +
      '<div class="sw-body">' +
        '<div class="cw-svg-wrap">' +
          '<svg viewBox="0 0 620 205" width="100%" role="img" aria-label="Animated interlocking gears showing how slow blade turns speed up a fast generator wheel">' +
            '<rect width="620" height="205" fill="#0e1114"/>' +
            '<g data-el="geared-view">' +
              '<g data-el="gear-big" transform="translate(175,100)">' +
                '<path d="' + bigPath + '" fill="#1e3142" stroke="#7cb9e2" stroke-width="2"/>' +
                '<circle r="15" fill="#0e1114" stroke="#7cb9e2" stroke-width="2"/>' +
                '<line x1="0" y1="0" x2="0" y2="-52" stroke="#7cb9e2" stroke-width="3"/>' +
              '</g>' +
              '<g data-el="gear-small" transform="translate(267,100)">' +
                '<path d="' + smallPath + '" fill="#162d20" stroke="#4ead73" stroke-width="2"/>' +
                '<circle r="8" fill="#0e1114" stroke="#4ead73" stroke-width="2"/>' +
                '<line x1="0" y1="0" x2="0" y2="-20" stroke="#8adba8" stroke-width="2.5"/>' +
              '</g>' +
              '<text x="175" y="186" text-anchor="middle" fill="#7cb9e2" font-family="Consolas, monospace" font-size="10.5" font-weight="700">SLOW BLADE WHEEL</text>' +
              '<text x="267" y="156" text-anchor="middle" fill="#8adba8" font-family="Consolas, monospace" font-size="9.5">FAST GENERATOR</text>' +
            '</g>' +
            '<g data-el="dd-view" visibility="hidden">' +
              '<circle cx="205" cy="100" r="76" fill="#182028" stroke="#e09a2b" stroke-width="10" stroke-dasharray="10 5"/>' +
              '<g data-el="dd-ring" transform="translate(205,100)">' +
                '<circle r="58" fill="#152938" stroke="#58a4d6" stroke-width="4" stroke-dasharray="8 8"/>' +
                '<line x1="0" y1="-54" x2="0" y2="54" stroke="#7cb9e2" stroke-width="3"/>' +
                '<line x1="-54" y1="0" x2="54" y2="0" stroke="#7cb9e2" stroke-width="3"/>' +
              '</g>' +
              '<text x="205" y="194" text-anchor="middle" fill="#f0ae43" font-family="Consolas, monospace" font-size="10" font-weight="700">GIANT MAGNET RING (NO GEARBOX)</text>' +
            '</g>' +
            '<rect x="348" y="42" width="248" height="122" rx="5" fill="#171b20" stroke="#2c343d"/>' +
            '<text x="366" y="70" fill="#94a1ae" font-family="Consolas, monospace" font-size="9.5" font-weight="700">HOW FAST IT SPINS</text>' +
            '<text x="366" y="96" fill="#edf2f7" font-family="Consolas, monospace" font-size="11.5">Blades In:     <tspan data-el="svg-in" fill="#7cb9e2">12 turns/min</tspan></text>' +
            '<text x="366" y="118" fill="#edf2f7" font-family="Consolas, monospace" font-size="11.5">Generator Out: <tspan data-el="svg-out" fill="#8adba8">1,200 turns/min</tspan></text>' +
            '<text data-el="svg-torque" x="366" y="144" fill="#f0ae43" font-family="Segoe UI, sans-serif" font-size="11">1 slow blade turn = 100 fast spins!</text>' +
          '</svg>' +
        '</div>' +
        '<div class="sw-toolbar">' +
          '<button type="button" class="sw-btn" data-mode="1">No Gears (1 turn &rarr; 1 spin)</button>' +
          '<button type="button" class="sw-btn" data-mode="15">Small Gear (1 turn &rarr; 15 spins)</button>' +
          '<button type="button" class="sw-btn sw-btn--active" data-mode="utility">Turbine Gearbox (1 turn &rarr; 100 spins)</button>' +
          '<button type="button" class="sw-btn" data-mode="dd">Giant Magnet Ring (No Gears)</button>' +
        '</div>' +
        '<div class="cw-slider-row">' +
          '<label class="cw-label" for="cw-gbx-range">Blade Spin Speed: <strong data-el="in-val">12 turns per minute</strong></label>' +
          '<input id="cw-gbx-range" class="cw-range" type="range" min="8" max="18" step="1" value="12">' +
        '</div>' +
        '<div class="cw-metrics">' +
          '<div class="cw-metric"><span>Blade Speed</span><strong data-el="m-in">12 turns/min</strong></div>' +
          '<div class="cw-metric"><span>Speed Boost</span><strong data-el="m-rat">100x faster</strong></div>' +
          '<div class="cw-metric"><span>Generator Speed</span><strong data-el="m-out">1,200 turns/min</strong></div>' +
          '<div class="cw-metric"><span>Ready for Grid?</span><strong data-el="m-trq">Yes! Full Speed</strong></div>' +
        '</div>' +
        '<div class="sw-status-bar sw-status-bar--ok" data-el="status"></div>' +
      '</div>';

    const el = function (k) { return root.querySelector('[data-el="' + k + '"]'); };
    const range = root.querySelector("#cw-gbx-range");

    function updateUI() {
      const m = MODES[mode];
      const outRpm = inRpm * m.ratio;
      el("badge").textContent = mode === "dd" ? "DIRECT RING" : (m.ratio === 1 ? "NO BOOST" : m.ratio + "x FASTER");
      el("badge").className = "sw-badge " + (mode === "dd" ? "sw-badge--amber" : (m.ratio === 1 ? "sw-badge--info" : "sw-badge--ok"));
      el("in-val").textContent = inRpm + " turns per minute";
      el("m-in").textContent = inRpm + " turns/min";
      el("m-rat").textContent = m.boost;
      el("m-out").textContent = outRpm.toLocaleString() + " turns/min";
      el("m-trq").textContent = m.ready;
      el("svg-in").textContent = inRpm + " turns/min";
      el("svg-out").textContent = outRpm.toLocaleString() + " turns/min";
      el("svg-torque").textContent = m.takeaway;
      el("geared-view").setAttribute("visibility", mode === "dd" ? "hidden" : "visible");
      el("dd-view").setAttribute("visibility", mode === "dd" ? "visible" : "hidden");
      el("status").textContent = m.desc;
    }

    root.querySelectorAll("[data-mode]").forEach(function (btn) {
      btn.addEventListener("click", function () {
        mode = btn.getAttribute("data-mode");
        root.querySelectorAll("[data-mode]").forEach(function (b) { b.classList.toggle("sw-btn--active", b === btn); });
        updateUI();
      });
    });
    range.addEventListener("input", function () {
      inRpm = parseInt(range.value, 10);
      updateUI();
    });

    function tick(ts) {
      if (lastTs === null) { lastTs = ts; }
      const dt = Math.min(0.05, (ts - lastTs) / 1000);
      lastTs = ts;
      const m = MODES[mode];
      angle = (angle + inRpm * 3.8 * dt) % 3600;
      if (mode === "dd") {
        el("dd-ring").setAttribute("transform", "translate(205,100) rotate(" + angle.toFixed(1) + ")");
      } else {
        el("gear-big").setAttribute("transform", "translate(175,100) rotate(" + angle.toFixed(1) + ")");
        el("gear-small").setAttribute("transform", "translate(267,100) rotate(" + (-angle * m.visRatio + 18).toFixed(1) + ")");
      }
      requestAnimationFrame(tick);
    }

    updateUI();
    requestAnimationFrame(tick);
  }

  // 4. Interactive Voltage Ladder & Heat-Loss Explorer
  function mountVoltageLadder(root) {
    const OPTS = {
      "690": {
        label: "Low: 690 V (Turbine)", badgeTxt: "LOW: 690 V", v: 690, lossPct: 99, badge: "sw-badge--crit", statusCls: "sw-status-bar--crit",
        barColor: "#e55960", strokeW: 12,
        lossLabel: "OVER 99% LOST AS HEAT!",
        note: "Too crowded! At low voltage (690 V), a huge crowd of 83,674 Amps has to squeeze down the wire. Friction heats the wire up so badly that almost all the electricity is wasted before it reaches town."
      },
      "34500": {
        label: "Medium: 34.5 kV (Plant Cables)", badgeTxt: "MEDIUM: 34.5 kV", v: 34500, lossPct: 24, badge: "sw-badge--amber", statusCls: "sw-status-bar--warn",
        barColor: "#e09a2b", strokeW: 6,
        lossLabel: "ENERGY LOST AS HEAT: ~24% (OK FOR SHORT CABLES)",
        note: "Much better for short trips! Raising the push to 34,500 V (34.5 kV) shrinks the crowd in the wire 50 times smaller. That works great for underground cables inside the wind power plant."
      },
      "230000": {
        label: "High: 230 kV (Big Towers)", badgeTxt: "HIGH: 230 kV", v: 230000, lossPct: 1.6, badge: "sw-badge--ok", statusCls: "sw-status-bar--ok",
        barColor: "#4ead73", strokeW: 2.5,
        lossLabel: "ENERGY LOST AS HEAT: ~1.6% (GREAT!)",
        note: "Super efficient! At 230,000 V (230 kV), a tiny, calm stream of only 251 Amps travels 30 miles down cool wires. Over 98% of the electricity arrives safely in town!"
      }
    };
    let sel = "230000";

    root.innerHTML =
      '<div class="sw-header">' +
        '<span class="sw-try-pill">TRY IT &bull; INTERACTIVE</span><span class="sw-eyebrow">Interactive Model // Sending Electricity 30 Miles to Town</span>' +
        '<span class="sw-badge sw-badge--ok" data-el="badge">HIGH: 230 kV</span>' +
      '</div>' +
      '<div class="sw-body">' +
        '<div class="sw-toolbar">' +
          '<button type="button" class="sw-btn" data-v="690">Low: 690 V (Turbine)</button>' +
          '<button type="button" class="sw-btn" data-v="34500">Medium: 34.5 kV (Plant Cables)</button>' +
          '<button type="button" class="sw-btn sw-btn--active" data-v="230000">High: 230 kV (Big Towers)</button>' +
        '</div>' +
        '<div class="cw-svg-wrap">' +
          '<svg viewBox="0 0 620 150" width="100%" role="img" aria-label="Sending electricity 30 miles from a wind plant to town at low, medium, and high voltage">' +
            '<rect width="620" height="150" fill="#0e1114"/>' +
            '<rect x="24" y="42" width="112" height="62" rx="4" fill="#171b20" stroke="#7cb9e2" stroke-width="1.8"/>' +
            '<text x="80" y="69" text-anchor="middle" fill="#7cb9e2" font-family="Consolas, monospace" font-size="10" font-weight="700">WIND PLANT</text>' +
            '<text x="80" y="88" text-anchor="middle" fill="#edf2f7" font-family="Consolas, monospace" font-size="10">100 MW Start</text>' +
            '<line data-el="wire" x1="136" y1="73" x2="484" y2="73" stroke="#4ead73" stroke-width="2.5"/>' +
            '<text data-el="svg-mid" x="310" y="54" text-anchor="middle" fill="#d5dce3" font-family="Consolas, monospace" font-size="11" font-weight="700">Crowd in Wire: 251 Amps (30-Mile Trip)</text>' +
            '<rect x="190" y="92" width="240" height="14" rx="2" fill="#1d242c" stroke="#36414c"/>' +
            '<rect data-el="loss-bar" x="192" y="94" width="6" height="10" rx="1" fill="#4ead73"/>' +
            '<text data-el="loss-txt" x="310" y="124" text-anchor="middle" fill="#8adba8" font-family="Consolas, monospace" font-size="9.5" font-weight="700">ENERGY LOST AS HEAT: ~1.6% (GREAT!)</text>' +
            '<rect x="484" y="42" width="112" height="62" rx="4" fill="#171b20" stroke="#e09a2b" stroke-width="1.8"/>' +
            '<text x="540" y="69" text-anchor="middle" fill="#f0ae43" font-family="Consolas, monospace" font-size="10" font-weight="700">TOWN / HOMES</text>' +
            '<text data-el="svg-del" x="540" y="88" text-anchor="middle" fill="#edf2f7" font-family="Consolas, monospace" font-size="10">98.4 MW</text>' +
          '</svg>' +
        '</div>' +
        '<div class="cw-metrics">' +
          '<div class="cw-metric"><span>Push (Voltage)</span><strong data-el="mv">230,000 V (230 kV)</strong></div>' +
          '<div class="cw-metric"><span>Crowd (Current)</span><strong data-el="mi">251 Amps</strong></div>' +
          '<div class="cw-metric"><span>Wasted as Heat</span><strong data-el="ml">~1.6%</strong></div>' +
          '<div class="cw-metric"><span>Reaches Town</span><strong data-el="md">98.4 MW</strong></div>' +
        '</div>' +
        '<div class="sw-status-bar sw-status-bar--ok" data-el="status"></div>' +
      '</div>';

    const el = function (k) { return root.querySelector('[data-el="' + k + '"]'); };

    function render() {
      const o = OPTS[sel];
      const amps = Math.round(100e6 / (Math.sqrt(3) * o.v));
      const delivered = Math.max(0.5, 100 * (1 - o.lossPct / 100));
      el("badge").className = "sw-badge " + o.badge;
      el("badge").textContent = o.badgeTxt;
      el("wire").setAttribute("stroke", o.barColor);
      el("wire").setAttribute("stroke-width", String(o.strokeW));
      el("svg-mid").textContent = "Crowd in Wire: " + amps.toLocaleString() + " Amps (30-Mile Trip)";
      el("loss-bar").setAttribute("width", String(Math.max(5, Math.round(2.36 * o.lossPct))));
      el("loss-bar").setAttribute("fill", o.barColor);
      el("loss-txt").textContent = o.lossLabel;
      el("loss-txt").setAttribute("fill", o.barColor);
      el("svg-del").textContent = o.lossPct >= 99 ? "<1 MW" : delivered.toFixed(1) + " MW";
      el("mv").textContent = o.v >= 1000 ? o.v.toLocaleString() + " V (" + (o.v / 1000) + " kV)" : o.v + " V";
      el("mi").textContent = amps.toLocaleString() + " Amps";
      el("ml").textContent = o.lossPct >= 99 ? "Over 99%" : "~" + o.lossPct.toFixed(1) + "%";
      el("md").textContent = o.lossPct >= 99 ? "Under 1 MW" : delivered.toFixed(1) + " MW";
      el("status").className = "sw-status-bar " + o.statusCls;
      el("status").textContent = o.note;
    }

    root.querySelectorAll("[data-v]").forEach(function (btn) {
      btn.addEventListener("click", function () {
        sel = btn.getAttribute("data-v");
        root.querySelectorAll("[data-v]").forEach(function (b) { b.classList.toggle("sw-btn--active", b === btn); });
        render();
      });
    });
    render();
  }

  // 5. Interactive BESS Everyday Scenarios & Gust Smoothing
  function mountBessStorage(root) {
    const SCEN = {
      night: {
        title: "2:00 AM Windy Night: Saving Extra Power",
        badge: "sw-badge--info",
        mode: "Charging Up",
        soc: 78,
        wind: "85 MW (Strong)",
        bess: "+35 MW Saved",
        grid: "50 MW Steady",
        fillW: 112,
        barClr: "#58a4d6",
        statusCls: "",
        note: "Most families are asleep, so town power lines can only carry 50 MW right now. Instead of wasting the extra 35 MW of wind, the giant battery charges up and saves it for tomorrow!"
      },
      gusts: {
        title: "Gusty Wind Smoothing: Keeping Voltage Steady",
        badge: "sw-badge--ok",
        mode: "Smoothing Gusts",
        soc: 64,
        wind: "40 to 75 MW (Bumpy)",
        bess: "Absorbs & Fills",
        grid: "55 MW Smooth",
        fillW: 92,
        barClr: "#4ead73",
        statusCls: "sw-status-bar--ok",
        note: "Real wind jumps up and down in sudden gusts! In a blink of an eye, the battery soaks up sudden wind spikes and fills in brief calm dips so voltage stays rock-steady for towns and homes."
      },
      peak: {
        title: "6:30 PM Dinner Rush: Helping Homes",
        badge: "sw-badge--amber",
        mode: "Helping Homes",
        soc: 34,
        wind: "28 MW (Light)",
        bess: "42 MW Added",
        grid: "70 MW Steady",
        fillW: 48,
        barClr: "#e09a2b",
        statusCls: "sw-status-bar--warn",
        note: "Everyone gets home, cooks dinner, and turns on lights right as the wind slows down! The giant battery releases the energy it saved earlier so homes get all 70 MW they need."
      },
      blackout: {
        title: "Storm Power Outage: Emergency Backup",
        badge: "sw-badge--crit",
        mode: "Backup Power",
        soc: 56,
        wind: "0 MW (Storm Stop)",
        bess: "Powers Plant Gear",
        grid: "Power Lines Down",
        fillW: 80,
        barClr: "#e55960",
        statusCls: "sw-status-bar--crit",
        note: "When a storm knocks out outside power lines, the wind plant still needs electricity for its own computers, warning lights, and safety gear. The battery keeps the plant awake until lines return."
      }
    };
    let key = "night";

    root.innerHTML =
      '<div class="sw-header">' +
        '<span class="sw-try-pill">TRY IT &bull; INTERACTIVE</span><span class="sw-eyebrow">Interactive Model // Giant Batteries (BESS)</span>' +
        '<span class="sw-badge sw-badge--info" data-el="badge">CHARGING UP</span>' +
      '</div>' +
      '<div class="sw-body">' +
        '<div class="sw-toolbar">' +
          '<button type="button" class="sw-btn sw-btn--active" data-s="night">2:00 AM Windy Night</button>' +
          '<button type="button" class="sw-btn" data-s="gusts">Gusty Wind Smoothing</button>' +
          '<button type="button" class="sw-btn" data-s="peak">6:30 PM Dinner Rush</button>' +
          '<button type="button" class="sw-btn sw-btn--danger" data-s="blackout">Storm Power Outage</button>' +
        '</div>' +
        '<div class="cw-svg-wrap">' +
          '<svg viewBox="0 0 620 155" width="100%" role="img" aria-label="Power flow between wind turbines, a giant battery, and towns across four everyday scenarios">' +
            '<rect width="620" height="155" fill="#0e1114"/>' +
            '<rect x="20" y="38" width="144" height="74" rx="4" fill="#171b20" stroke="#7cb9e2" stroke-width="1.8"/>' +
            '<text x="92" y="66" text-anchor="middle" fill="#7cb9e2" font-family="Consolas, monospace" font-size="10" font-weight="700">WIND TURBINES</text>' +
            '<text data-el="sw-wind" x="92" y="88" text-anchor="middle" fill="#edf2f7" font-family="Consolas, monospace" font-size="10.5">85 MW (Strong)</text>' +
            '<line x1="164" y1="75" x2="216" y2="75" stroke="#58a4d6" stroke-width="3"/>' +
            '<rect x="216" y="28" width="188" height="94" rx="5" fill="#15221a" stroke="#4ead73" stroke-width="2"/>' +
            '<text x="310" y="50" text-anchor="middle" fill="#8adba8" font-family="Consolas, monospace" font-size="10" font-weight="700">GIANT BATTERY (BESS)</text>' +
            '<rect x="236" y="60" width="148" height="24" rx="2" fill="#0e1114" stroke="#36414c"/>' +
            '<rect data-el="soc-bar" x="238" y="62" width="112" height="20" rx="1" fill="#58a4d6"/>' +
            '<text data-el="sw-soc" x="310" y="106" text-anchor="middle" fill="#edf2f7" font-family="Consolas, monospace" font-size="10.5">Battery Level: 78%</text>' +
            '<line x1="404" y1="75" x2="456" y2="75" stroke="#e09a2b" stroke-width="3"/>' +
            '<rect x="456" y="38" width="144" height="74" rx="4" fill="#171b20" stroke="#e09a2b" stroke-width="1.8"/>' +
            '<text x="528" y="66" text-anchor="middle" fill="#f0ae43" font-family="Consolas, monospace" font-size="10" font-weight="700">TOWNS &amp; HOMES</text>' +
            '<text data-el="sw-grid" x="528" y="88" text-anchor="middle" fill="#edf2f7" font-family="Consolas, monospace" font-size="10.5">50 MW Steady</text>' +
            '<text data-el="sw-title" x="310" y="141" text-anchor="middle" fill="#94a1ae" font-family="Consolas, monospace" font-size="9.5"></text>' +
          '</svg>' +
        '</div>' +
        '<div class="cw-metrics">' +
          '<div class="cw-metric"><span>Battery Job</span><strong data-el="m-mode">Charging Up</strong></div>' +
          '<div class="cw-metric"><span>Battery Level</span><strong data-el="m-soc">78%</strong></div>' +
          '<div class="cw-metric"><span>Wind Coming In</span><strong data-el="m-wind">85 MW (Strong)</strong></div>' +
          '<div class="cw-metric"><span>Steady Power Out</span><strong data-el="m-grid">50 MW Steady</strong></div>' +
        '</div>' +
        '<div class="sw-status-bar" data-el="status"></div>' +
      '</div>';

    const el = function (k) { return root.querySelector('[data-el="' + k + '"]'); };

    function render() {
      const s = SCEN[key];
      el("badge").className = "sw-badge " + s.badge;
      el("badge").textContent = s.mode.toUpperCase();
      el("sw-wind").textContent = s.wind;
      el("sw-grid").textContent = s.grid;
      el("soc-bar").setAttribute("width", String(s.fillW));
      el("soc-bar").setAttribute("fill", s.barClr);
      el("sw-soc").textContent = "Battery Level: " + s.soc + "%";
      el("sw-title").textContent = s.title.toUpperCase();
      el("m-mode").textContent = s.mode;
      el("m-wind").textContent = s.wind;
      el("m-soc").textContent = s.soc + "%";
      el("m-grid").textContent = s.grid;
      el("status").className = "sw-status-bar " + s.statusCls;
      el("status").textContent = s.note;
    }

    root.querySelectorAll("[data-s]").forEach(function (btn) {
      btn.addEventListener("click", function () {
        key = btn.getAttribute("data-s");
        root.querySelectorAll("[data-s]").forEach(function (b) { b.classList.toggle("sw-btn--active", b === btn); });
        render();
      });
    });
    render();
  }

  // 6. Interactive LOTO Multi-Lock Safety Padlocks Simulator
  function mountLotoPadlocks(root) {
    let locks = { mech: true, elec: true, ctrl: true };
    let energized = false;
    let lastBlocked = false;

    function lockCount() {
      return (locks.mech ? 1 : 0) + (locks.elec ? 1 : 0) + (locks.ctrl ? 1 : 0);
    }

    function render() {
      const n = lockCount();
      const badgeCls = energized ? "sw-badge--crit" : (n > 0 ? "sw-badge--ok" : "sw-badge--amber");
      const badgeTxt = energized ? "POWER ON (LIVE!)" : (n > 0 ? "LOCKED SAFE (" + n + " LOCKS)" : "UNLOCKED");
      const statusCls = energized ? "sw-status-bar--crit" : (lastBlocked ? "sw-status-bar--warn" : (n > 0 ? "sw-status-bar--ok" : ""));
      const statusTxt = energized
        ? "All 3 workers removed their locks, so the switch could finally be turned back ON. Always make sure everyone is safely outside before restoring power!"
        : (lastBlocked
          ? "BLOCKED! " + n + " personal safety padlock" + (n === 1 ? " is" : "s are") + " still holding the switch open. Nobody can turn power back on until every worker finishes and unlocks their own padlock!"
          : (n > 0
            ? "Safe to work! Each worker keeps the only key to their own padlock until they step safely out of the machine."
            : "All 3 padlocks are off. Now the switch can be turned back on after everyone checks that the area is completely clear."));

      root.innerHTML =
        '<div class="sw-header">' +
          '<span class="sw-try-pill">TRY IT &bull; INTERACTIVE</span><span class="sw-eyebrow">Interactive Model // Worker Safety Padlocks (LOTO)</span>' +
          '<span class="sw-badge ' + badgeCls + '">' + badgeTxt + '</span>' +
        '</div>' +
        '<div class="sw-body">' +
          '<div class="cw-svg-wrap">' +
            '<svg viewBox="0 0 620 175" width="100%" role="img" aria-label="Main power switch held open safely by three personal worker padlocks labeled Alex, Maya, and Sam">' +
              '<rect width="620" height="175" fill="#0e1114"/>' +
              '<rect x="34" y="24" width="190" height="126" rx="5" fill="#1d242c" stroke="' + (energized ? "#e55960" : "#4ead73") + '" stroke-width="2"/>' +
              '<text x="129" y="48" text-anchor="middle" fill="#94a1ae" font-family="Consolas, monospace" font-size="10" font-weight="700">MAIN POWER SWITCH</text>' +
              '<rect x="66" y="64" width="126" height="28" rx="3" fill="' + (energized ? "#46181c" : "#162d20") + '" stroke="' + (energized ? "#e55960" : "#4ead73") + '"/>' +
              '<text x="129" y="82" text-anchor="middle" fill="' + (energized ? "#ff8c91" : "#8adba8") + '" font-family="Consolas, monospace" font-size="10.5" font-weight="700">' + (energized ? "POWER ON (LIVE!)" : "POWER OFF (SAFE)") + '</text>' +
              '<rect x="92" y="106" width="74" height="16" rx="3" fill="#6b7785"/>' +
              '<line x1="166" y1="114" x2="262" y2="96" stroke="#c0c9d2" stroke-width="7" stroke-linecap="round"/>' +
              // Multi-lock hasp jaw
              '<rect x="256" y="74" width="46" height="44" rx="18" fill="none" stroke="#d5dce3" stroke-width="6"/>' +
              // Three padlocks
              '<g opacity="' + (locks.mech ? "1" : "0.18") + '">' +
                '<path d="M352,70 C352,50 384,50 384,70" fill="none" stroke="#cfd5db" stroke-width="5"/>' +
                '<rect x="344" y="70" width="48" height="44" rx="4" fill="#c93b42" stroke="#f09599"/>' +
                '<text x="368" y="96" text-anchor="middle" fill="#fff" font-family="Consolas, monospace" font-size="10" font-weight="700">ALEX</text>' +
              '</g>' +
              '<g opacity="' + (locks.elec ? "1" : "0.18") + '">' +
                '<path d="M432,70 C432,50 464,50 464,70" fill="none" stroke="#cfd5db" stroke-width="5"/>' +
                '<rect x="424" y="70" width="48" height="44" rx="4" fill="#2b7ab0" stroke="#7cb9e2"/>' +
                '<text x="448" y="96" text-anchor="middle" fill="#fff" font-family="Consolas, monospace" font-size="10" font-weight="700">MAYA</text>' +
              '</g>' +
              '<g opacity="' + (locks.ctrl ? "1" : "0.18") + '">' +
                '<path d="M512,70 C512,50 544,50 544,70" fill="none" stroke="#cfd5db" stroke-width="5"/>' +
                '<rect x="504" y="70" width="48" height="44" rx="4" fill="#b87b1a" stroke="#f0ae43"/>' +
                '<text x="528" y="96" text-anchor="middle" fill="#fff" font-family="Consolas, monospace" font-size="10" font-weight="700">SAM</text>' +
              '</g>' +
              '<text x="448" y="140" text-anchor="middle" fill="#94a1ae" font-family="Consolas, monospace" font-size="9.5">' + (n === 0 ? "ZERO PADLOCKS LEFT" : n + " OF 3 PADLOCKS STILL ON") + '</text>' +
            '</svg>' +
          '</div>' +
          '<div class="sw-toolbar">' +
            '<button type="button" class="sw-btn ' + (locks.mech ? "sw-btn--active" : "") + '" data-lock="mech">Alex\'s Lock (Blades &amp; Gears): ' + (locks.mech ? "ON" : "Off") + '</button>' +
            '<button type="button" class="sw-btn ' + (locks.elec ? "sw-btn--active" : "") + '" data-lock="elec">Maya\'s Lock (Electrician): ' + (locks.elec ? "ON" : "Off") + '</button>' +
            '<button type="button" class="sw-btn ' + (locks.ctrl ? "sw-btn--active" : "") + '" data-lock="ctrl">Sam\'s Lock (Computers): ' + (locks.ctrl ? "ON" : "Off") + '</button>' +
          '</div>' +
          '<div class="sw-toolbar">' +
            '<button type="button" class="sw-btn sw-btn--danger" data-act="close">Try Turning Power Back ON</button>' +
            '<button type="button" class="sw-btn" data-act="reset">Put All 3 Locks Back On</button>' +
          '</div>' +
          '<div class="sw-status-bar ' + statusCls + '">' + esc(statusTxt) + '</div>' +
        '</div>';

      root.querySelectorAll("[data-lock]").forEach(function (btn) {
        btn.addEventListener("click", function () {
          const k = btn.getAttribute("data-lock");
          if (energized) { return; }
          locks[k] = !locks[k];
          lastBlocked = false;
          render();
        });
      });
      root.querySelector('[data-act="close"]').addEventListener("click", function () {
        if (lockCount() > 0) {
          lastBlocked = true;
          energized = false;
        } else {
          lastBlocked = false;
          energized = true;
        }
        render();
      });
      root.querySelector('[data-act="reset"]').addEventListener("click", function () {
        locks = { mech: true, elec: true, ctrl: true };
        energized = false;
        lastBlocked = false;
        render();
      });
    }

    render();
  }

  // 7. Interactive Power Curve & Cubic Wind Speed Explorer
  function mountPowerCurve(root) {
    let v = 10.0;

    function curveMw(spd) {
      if (spd < 3 || spd > 25) { return 0; }
      if (spd <= 12) { return Math.min(3.6, 3.6 * Math.pow((spd - 3) / 9, 2.35)); }
      return 3.6;
    }

    function regionOf(spd) {
      if (spd < 3) { return { name: "Below Cut-In", pitch: "48°", cls: "sw-badge--info", bar: "" }; }
      if (spd > 25) { return { name: "High-Wind Cut-Out", pitch: "88° (Feathered)", cls: "sw-badge--crit", bar: "sw-status-bar--crit" }; }
      if (spd <= 12) { return { name: "Cubic MPPT Ramp", pitch: "0.5° (Fine)", cls: "sw-badge--ok", bar: "sw-status-bar--ok" }; }
      const p = 2 + ((spd - 12) / 13) * 22;
      return { name: "Rated Plateau", pitch: p.toFixed(1) + "° (Spilling Lift)", cls: "sw-badge--amber", bar: "sw-status-bar--ok" };
    }

    const pts = [];
    for (let s = 0; s <= 30; s += 0.25) {
      const x = 54 + (s / 30) * 518;
      const y = 186 - (curveMw(s) / 3.6) * 142;
      pts.push(x.toFixed(1) + "," + y.toFixed(1));
    }

    root.innerHTML =
      '<div class="sw-header">' +
        '<span class="sw-try-pill">TRY IT &bull; INTERACTIVE</span><span class="sw-eyebrow">Interactive Explorer // 3.6 MW Power Curve &amp; v³ Energy Rule</span>' +
        '<span class="sw-badge sw-badge--ok" data-el="badge">CUBIC MPPT RAMP</span>' +
      '</div>' +
      '<div class="sw-body">' +
        '<div class="cw-svg-wrap">' +
          '<svg viewBox="0 0 600 226" width="100%" role="img" aria-label="Interactive wind turbine power curve from 0 to 30 meters per second">' +
            '<rect width="600" height="226" fill="#0e1114"/>' +
            '<rect x="106" y="28" width="155" height="158" fill="rgba(88,164,214,0.07)"/>' +
            '<rect x="261" y="28" width="225" height="158" fill="rgba(78,173,115,0.08)"/>' +
            '<rect x="486" y="28" width="86" height="158" fill="rgba(229,89,96,0.10)"/>' +
            '<line x1="54" y1="44" x2="572" y2="44" stroke="#2c343d" stroke-dasharray="4 3"/>' +
            '<line x1="54" y1="186" x2="572" y2="186" stroke="#414b56" stroke-width="1.5"/>' +
            '<line x1="54" y1="28" x2="54" y2="186" stroke="#414b56" stroke-width="1.5"/>' +
            '<polyline points="' + pts.join(" ") + '" fill="none" stroke="#58a4d6" stroke-width="3"/>' +
            '<line data-el="vx" x1="226" y1="28" x2="226" y2="186" stroke="#f0ae43" stroke-dasharray="3 3"/>' +
            '<circle data-el="dot" cx="226" cy="95" r="7" fill="#f0ae43" stroke="#0e1114" stroke-width="2"/>' +
            '<text x="46" y="48" text-anchor="end" fill="#94a1ae" font-family="Consolas, monospace" font-size="9.5">3.6 MW</text>' +
            '<text x="46" y="190" text-anchor="end" fill="#94a1ae" font-family="Consolas, monospace" font-size="9.5">0 MW</text>' +
            '<text x="106" y="204" text-anchor="middle" fill="#d5dce3" font-family="Consolas, monospace" font-size="9.5">3</text>' +
            '<text x="140" y="204" text-anchor="middle" fill="#7cb9e2" font-family="Consolas, monospace" font-size="9.5">5</text>' +
            '<text x="226" y="204" text-anchor="middle" fill="#7cb9e2" font-family="Consolas, monospace" font-size="9.5">10</text>' +
            '<text x="261" y="204" text-anchor="middle" fill="#8adba8" font-family="Consolas, monospace" font-size="9.5">12</text>' +
            '<text x="486" y="204" text-anchor="middle" fill="#ff8c91" font-family="Consolas, monospace" font-size="9.5">25</text>' +
            '<text x="572" y="204" text-anchor="middle" fill="#94a1ae" font-family="Consolas, monospace" font-size="9.5">30 m/s</text>' +
          '</svg>' +
        '</div>' +
        '<div class="cw-slider-row">' +
          '<label class="cw-label" for="cw-pc-range">Wind Speed: <strong data-el="vval">10.0 m/s</strong></label>' +
          '<input id="cw-pc-range" class="cw-range" type="range" min="0" max="30" step="0.5" value="10">' +
        '</div>' +
        '<div class="sw-toolbar">' +
          '<button type="button" class="sw-btn" data-p="3">Cut-In (3 m/s)</button>' +
          '<button type="button" class="sw-btn" data-p="5">5 m/s Baseline</button>' +
          '<button type="button" class="sw-btn sw-btn--active" data-p="10">10 m/s (2x Wind = 8x Raw Power)</button>' +
          '<button type="button" class="sw-btn" data-p="14">Rated (14 m/s)</button>' +
          '<button type="button" class="sw-btn sw-btn--danger" data-p="26">Cut-Out (26 m/s)</button>' +
        '</div>' +
        '<div class="cw-metrics">' +
          '<div class="cw-metric"><span>Turbine Output</span><strong data-el="mw">0.00 MW</strong></div>' +
          '<div class="cw-metric"><span>Blade Pitch</span><strong data-el="pitch">0.5°</strong></div>' +
          '<div class="cw-metric"><span>Raw Energy vs. 5 m/s (v³)</span><strong data-el="ratio">8.0x</strong></div>' +
          '<div class="cw-metric"><span>Operating Region</span><strong data-el="reg">MPPT Ramp</strong></div>' +
        '</div>' +
        '<div class="sw-status-bar sw-status-bar--ok" data-el="status"></div>' +
      '</div>';

    const el = function (k) { return root.querySelector('[data-el="' + k + '"]'); };
    const range = root.querySelector("#cw-pc-range");

    function update() {
      const mw = curveMw(v);
      const r = regionOf(v);
      const x = 54 + (v / 30) * 518;
      const y = 186 - (mw / 3.6) * 142;
      const v3 = Math.pow(v / 5, 3);
      el("badge").className = "sw-badge " + r.cls;
      el("badge").textContent = r.name.toUpperCase();
      el("vval").textContent = v.toFixed(1) + " m/s (" + (v * 2.237).toFixed(1) + " mph)";
      el("vx").setAttribute("x1", x.toFixed(1));
      el("vx").setAttribute("x2", x.toFixed(1));
      el("dot").setAttribute("cx", x.toFixed(1));
      el("dot").setAttribute("cy", y.toFixed(1));
      el("mw").textContent = mw.toFixed(2) + " MW";
      el("pitch").textContent = r.pitch;
      el("ratio").textContent = v <= 0 ? "0.0x" : v3.toFixed(v3 < 10 ? 1 : 0) + "x";
      el("reg").textContent = r.name;
      el("status").className = "sw-status-bar " + r.bar;
      el("status").textContent = v > 25
        ? "Above cut-out (25 m/s): blades feather to 88° and output drops cleanly to 0 MW to protect structural loads."
        : ("Raw wind energy scales with speed cubed (v³): at " + v.toFixed(1) + " m/s the wind carries " + v3.toFixed(1) + "x the energy of a 5.0 m/s breeze.");
    }

    range.addEventListener("input", function () { v = parseFloat(range.value); update(); });
    root.querySelectorAll("[data-p]").forEach(function (btn) {
      btn.addEventListener("click", function () {
        v = parseFloat(btn.getAttribute("data-p"));
        range.value = String(v);
        root.querySelectorAll("[data-p]").forEach(function (b) { b.classList.toggle("sw-btn--active", b === btn); });
        update();
      });
    });
    update();
  }

  // 8. Interactive Wholesale LMP & Curtailment Dispatch Calculator
  function mountLmpDispatch(root) {
    let lmp = -15;
    let strat = "export"; // export | bess | feather
    let ppaOn = false;

    root.innerHTML =
      '<div class="sw-header">' +
        '<span class="sw-try-pill">TRY IT &bull; INTERACTIVE</span><span class="sw-eyebrow">Interactive Model // Wholesale LMP Settlement &amp; Curtailment</span>' +
        '<span class="sw-badge sw-badge--crit" data-el="badge">NEGATIVE LMP</span>' +
      '</div>' +
      '<div class="sw-body">' +
        '<div class="cw-slider-row">' +
          '<label class="cw-label" for="cw-lmp-range">Wholesale Spot LMP (at POI): <strong data-el="lmp-val">-$15 / MWh</strong></label>' +
          '<input id="cw-lmp-range" class="cw-range" type="range" min="-30" max="120" step="5" value="-15">' +
        '</div>' +
        '<div class="sw-toolbar">' +
          '<button type="button" class="sw-btn sw-btn--active" data-st="export">Export Full 60 MW</button>' +
          '<button type="button" class="sw-btn" data-st="bess">Charge BESS 30 MW + Curtail 30 MW</button>' +
          '<button type="button" class="sw-btn" data-st="feather">Feather Surplus (0 MW Export)</button>' +
          '<button type="button" class="sw-btn" data-el="ppa">50% PPA ($45/MWh): OFF</button>' +
        '</div>' +
        '<div class="cw-metrics">' +
          '<div class="cw-metric"><span>Spot Cashflow / hr</span><strong data-el="spot">-$900</strong></div>' +
          '<div class="cw-metric"><span>PPA Cashflow / hr</span><strong data-el="ppa-cf">$0</strong></div>' +
          '<div class="cw-metric"><span>Est. Stored Value (at $65 Peak)</span><strong data-el="stored">$0</strong></div>' +
          '<div class="cw-metric"><span>Net Hourly Value</span><strong data-el="net">-$900</strong></div>' +
        '</div>' +
        '<div class="sw-status-bar sw-status-bar--crit" data-el="status"></div>' +
      '</div>';

    const el = function (k) { return root.querySelector('[data-el="' + k + '"]'); };
    const range = root.querySelector("#cw-lmp-range");

    function fmtUsd(n) {
      return (n < 0 ? "-$" : "$") + Math.abs(Math.round(n)).toLocaleString();
    }

    function update() {
      const exported = strat === "export" ? 60 : 0;
      const storedMwh = strat === "bess" ? 30 : 0;
      const ppaMw = ppaOn ? Math.min(30, exported) : 0;
      const spotMw = Math.max(0, exported - ppaMw);
      const spotCf = spotMw * lmp;
      const ppaCf = ppaMw * 45;
      const storedVal = storedMwh * 65 * 0.88; // approximate round-trip efficiency
      const net = spotCf + ppaCf + storedVal;

      el("lmp-val").textContent = fmtUsd(lmp) + " / MWh";
      el("spot").textContent = fmtUsd(spotCf);
      el("ppa-cf").textContent = fmtUsd(ppaCf);
      el("stored").textContent = fmtUsd(storedVal);
      el("net").textContent = fmtUsd(net);
      el("ppa").textContent = "50% PPA ($45/MWh): " + (ppaOn ? "ON" : "OFF");
      el("ppa").classList.toggle("sw-btn--active", ppaOn);

      if (lmp < 0) {
        el("badge").className = "sw-badge sw-badge--crit";
        el("badge").textContent = "NEGATIVE LMP";
      } else if (lmp < 25) {
        el("badge").className = "sw-badge sw-badge--amber";
        el("badge").textContent = "LOW SPOT PRICE";
      } else {
        el("badge").className = "sw-badge sw-badge--ok";
        el("badge").textContent = "POSITIVE MARKET";
      }

      const st = el("status");
      if (net < 0) {
        st.className = "sw-status-bar sw-status-bar--crit";
        st.textContent = "Exporting unhedged megawatts at negative LMP loses " + fmtUsd(net) + "/hr while adding drivetrain wear. Try charging BESS or feathering surplus turbines.";
      } else if (strat === "bess") {
        st.className = "sw-status-bar sw-status-bar--ok";
        st.textContent = "Diverting 30 MW into BESS avoids negative-price export losses and preserves ~" + fmtUsd(storedVal) + "/hr of future evening-peak value (assuming ~88% round-trip efficiency).";
      } else {
        st.className = "sw-status-bar sw-status-bar--ok";
        st.textContent = strat === "feather"
          ? "Voluntary feathering stops negative-price export losses and reduces turbine fatigue until spot LMP recovers."
          : ("Plant earns " + fmtUsd(net) + "/hr net across spot and PPA contracts.");
      }
    }

    range.addEventListener("input", function () { lmp = parseInt(range.value, 10); update(); });
    root.querySelectorAll("[data-st]").forEach(function (btn) {
      btn.addEventListener("click", function () {
        strat = btn.getAttribute("data-st");
        root.querySelectorAll("[data-st]").forEach(function (b) { b.classList.toggle("sw-btn--active", b === btn); });
        update();
      });
    });
    el("ppa").addEventListener("click", function () { ppaOn = !ppaOn; update(); });
    update();
  }

  const REGISTRY = {
    "wind-turbine": mountWindTurbine,
    "generator": mountGenerator,
    "gearbox": mountGearbox,
    "voltage-ladder": mountVoltageLadder,
    "bess-storage": mountBessStorage,
    "loto-padlocks": mountLotoPadlocks,
    "power-curve": mountPowerCurve,
    "lmp-dispatch": mountLmpDispatch
  };

  document.querySelectorAll("[data-concept-widget]").forEach(function (node) {
    const id = node.getAttribute("data-concept-widget");
    if (REGISTRY[id]) {
      REGISTRY[id](node);
    }
  });
})();
