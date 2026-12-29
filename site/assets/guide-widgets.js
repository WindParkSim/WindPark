/* WindPark Guide Interactive SCADA Micro-Widgets
 * Extensible registry: add a new mount function to WIDGET_REGISTRY and place
 * <div class="scada-widget" data-widget="your-id"></div> in any guide page.
 */

(function () {
  "use strict";

  function esc(val) {
    return String(val)
      .replace(/&/g, "&amp;")
      .replace(/</g, "&lt;")
      .replace(/>/g, "&gt;")
      .replace(/"/g, "&quot;");
  }

  // 1. OT 4-Tier COMMS_LOSS Cascade Simulator (ot-hierarchy.html)
  function mountOtCommsCascade(root) {
    let convState = "NOMINAL"; // NOMINAL | COMMS_LOSS | REBOOTING
    let timer = null;

    const convSensors = [
      ["TUR-002-GBX-OTMP", "Gearbox Oil Temp", "64.2 °C"],
      ["TUR-002-GEN-STMP", "Generator Stator Temp", "78.5 °C"],
      ["TUR-002-CNV-DCLK", "Converter DC Link Voltage", "1,120 V"],
      ["TUR-002-NAC-WSPD", "Nacelle Wind Speed", "9.4 m/s"]
    ];
    const ptchSensors = [
      ["TUR-002-PTC-B1AG", "Blade 1 Pitch Angle", "2.4 °"],
      ["TUR-002-PTC-HPRS", "Pitch Hydraulic Pressure", "184 bar"]
    ];

    function render() {
      const dead = convState === "COMMS_LOSS";
      const rebooting = convState === "REBOOTING";
      const badgeCls = dead ? "sw-badge--crit" : (rebooting ? "sw-badge--info" : "sw-badge--ok");
      const badgeText = dead ? "COMMS_LOSS" : (rebooting ? "REBOOTING..." : "NOMINAL");
      const convNodeCls = dead ? "sw-node--dead" : (rebooting ? "sw-node--info" : "sw-node--live");

      const statusMsg = dead
        ? "TUR-002-PLC-CONV: Heartbeat lost. All 4 child Tier-4 sensors cascaded to COMMS_LOSS. TUR-002-PLC-PTCH remains NOMINAL."
        : (rebooting
          ? "Command queued: Remote reboot sent to TUR-002-PLC-CONV (TUR-002). Awaiting polling heartbeat..."
          : "All supervised Tier-3 controllers reporting nominal heartbeat. 6 of 6 displayed Tier-4 sensors online.");
      const statusCls = dead ? "sw-status-bar--crit" : (rebooting ? "" : "sw-status-bar--ok");

      root.innerHTML =
        '<div class="sw-header">' +
          '<span class="sw-try-pill">TRY IT &bull; INTERACTIVE</span><span class="sw-eyebrow">Interactive Simulator // 4-Tier COMMS_LOSS Cascade</span>' +
          '<span class="sw-badge ' + badgeCls + '">TUR-002-PLC-CONV: ' + badgeText + '</span>' +
        '</div>' +
        '<div class="sw-body">' +
          '<div class="sw-toolbar">' +
            '<button type="button" class="sw-btn ' + (dead ? "sw-btn--active" : "sw-btn--danger") + '" data-act="drop"' + (dead || rebooting ? " disabled" : "") + '>Simulate PLC-CONV COMMS_LOSS</button>' +
            '<button type="button" class="sw-btn ' + (dead ? "sw-btn--amber" : "") + '" data-act="reboot"' + (!dead ? " disabled" : "") + '>Reboot TUR-002-PLC-CONV</button>' +
            '<button type="button" class="sw-btn" data-act="reset">Reset</button>' +
          '</div>' +
          '<div class="sw-well" style="margin-bottom:10px;display:flex;justify-content:space-between;flex-wrap:wrap;gap:6px;">' +
            '<span class="sw-mono" style="font-size:11.5px;"><strong style="color:#7cb9e2;">TIER 1:</strong> Amarillo High Plains Plant</span>' +
            '<span class="sw-mono" style="font-size:11.5px;"><strong style="color:#7cb9e2;">TIER 2:</strong> Asset TUR-002</span>' +
          '</div>' +
          '<div class="sw-grid-2">' +
            '<div class="sw-node ' + convNodeCls + '">' +
              '<div style="display:flex;justify-content:space-between;gap:6px;margin-bottom:7px;align-items:center;">' +
                '<strong class="sw-mono" style="font-size:11.5px;color:#edf2f7;">TUR-002-PLC-CONV</strong>' +
                '<span class="sw-badge ' + badgeCls + '">' + badgeText + '</span>' +
              '</div>' +
              convSensors.map(function (s) {
                const reading = dead ? "COMMS_LOSS" : (rebooting ? "POLLING..." : s[2]);
                const clr = dead ? "#ff8c91" : (rebooting ? "#7cb9e2" : "#8adba8");
                return '<div class="sw-row">' +
                  '<span><span class="sw-mono" style="color:#94a1ae;font-size:10.5px;">' + s[0] + '</span><br>' + s[1] + '</span>' +
                  '<strong class="sw-mono" style="color:' + clr + ';white-space:nowrap;">' + reading + '</strong>' +
                '</div>';
              }).join("") +
            '</div>' +
            '<div class="sw-node sw-node--live">' +
              '<div style="display:flex;justify-content:space-between;gap:6px;margin-bottom:7px;align-items:center;">' +
                '<strong class="sw-mono" style="font-size:11.5px;color:#edf2f7;">TUR-002-PLC-PTCH</strong>' +
                '<span class="sw-badge sw-badge--ok">NOMINAL</span>' +
              '</div>' +
              ptchSensors.map(function (s) {
                return '<div class="sw-row">' +
                  '<span><span class="sw-mono" style="color:#94a1ae;font-size:10.5px;">' + s[0] + '</span><br>' + s[1] + '</span>' +
                  '<strong class="sw-mono" style="color:#8adba8;white-space:nowrap;">' + s[2] + '</strong>' +
                '</div>';
              }).join("") +
              '<div style="padding:8px 8px 2px;font-size:11px;color:#94a1ae;">Sibling Tier-3 controller on the same turbine stays healthy. Compare parent IDs before dispatching sensor replacements.</div>' +
            '</div>' +
          '</div>' +
          '<div class="sw-status-bar ' + statusCls + '">' + esc(statusMsg) + '</div>' +
        '</div>';

      root.querySelector('[data-act="drop"]').addEventListener("click", function () {
        convState = "COMMS_LOSS";
        render();
      });
      root.querySelector('[data-act="reboot"]').addEventListener("click", function () {
        convState = "REBOOTING";
        render();
        if (timer) {
          clearTimeout(timer);
        }
        timer = setTimeout(function () {
          convState = "NOMINAL";
          render();
        }, 950);
      });
      root.querySelector('[data-act="reset"]').addEventListener("click", function () {
        if (timer) {
          clearTimeout(timer);
        }
        convState = "NOMINAL";
        render();
      });
    }

    render();
  }

  // 2. SCADA Alarm Annunciator, Silence & Sticky Note Simulator (alarms.html)
  function mountAlarmAnnunciator(root) {
    const initial = [
      {
        id: "alm-1", sev: "CRIT", code: "GBX-401", asset: "TUR-004", ctrl: "TUR-004-IO-DRVT",
        source: "TUR-004-GBX-OTMP", title: "GEARBOX OIL TEMP HIGH",
        desc: "TUR-004: Gearbox sump oil temperature exceeded 92.0 °C (limit: 90.0 °C). Automatic protective spin-down initiated.",
        reading: "92.4 °C", isSensor: true, read: false, acked: false, silenced: false
      },
      {
        id: "alm-2", sev: "WARN", code: "BES-204", asset: "BES-001", ctrl: "BES-001-PLC-BMS",
        source: "BES-001-RCK-TEMP", title: "BESS RACK TEMP ELEVATED",
        desc: "BES-001: Rack B module temperature at 43.8 °C (warning: 42.0 °C). HVAC cooling ramp active.",
        reading: "43.8 °C", isSensor: true, read: false, acked: false, silenced: false
      },
      {
        id: "alm-3", sev: "ADV", code: "AGC-102", asset: "SYSOP", ctrl: "SUB-001-IED-POI",
        source: "Utility AGC Signal", title: "UTILITY AGC EXPORT CURTAILMENT",
        desc: "SYSOP: Transmission operator issued 18.5 MW export cap at 138 kV POI due to regional congestion.",
        reading: "18.5 MW Cap", isSensor: false, read: false, acked: false, silenced: false
      },
      {
        id: "alm-4", sev: "LOTO", code: "LOT-001", asset: "TUR-002", ctrl: "TUR-002-PLC-CONV",
        source: "Safety Interlock", title: "LOTO LOCK ENGAGED",
        desc: "TUR-002: Physical and logical isolation active. Zero energy state verified for maintenance.",
        reading: "LOCKED", isSensor: false, read: true, acked: true, silenced: false
      }
    ];

    let alarms = initial.map(function (a) { return Object.assign({}, a); });
    let activeFilters = { CRIT: true, WARN: true, ADV: true, INFO: true, LOTO: true };
    let selectedId = "alm-1";
    let hornSilenced = false;
    let stickyOpen = false;
    let stickyMemoOpen = false;
    let stickyCleared = false;
    let feedback = "Click an alarm row to mark it seen. Compare horn silence (F9) vs. silencing an OEM sensor alert.";
    let feedbackCls = "";

    function sevClass(sev) {
      return { CRIT: "crit", WARN: "warn", ADV: "adv", INFO: "info", LOTO: "loto" }[sev] || "info";
    }

    function render() {
      const counts = { CRIT: 0, WARN: 0, ADV: 0, INFO: 0, LOTO: 0 };
      alarms.forEach(function (a) { if (!a.acked) { counts[a.sev] += 1; } });
      const visible = alarms.filter(function (a) { return activeFilters[a.sev]; });
      const sel = alarms.find(function (a) { return a.id === selectedId; }) || visible[0] || null;

      const filterStrip = ["CRIT", "WARN", "ADV", "INFO", "LOTO"].map(function (s) {
        const cls = activeFilters[s] ? "sw-btn--active" : "";
        return '<button type="button" class="sw-btn ' + cls + '" data-flt="' + s + '" style="padding:4px 8px;font-size:11px;font-family:var(--font-mono);">' +
          s + ': ' + counts[s] + '</button>';
      }).join("");

      const listHtml = visible.length > 0
        ? visible.map(function (a) {
          const isSel = sel && sel.id === a.id;
          const tags = [a.acked ? "ACK" : "UNACK", a.silenced ? "SILENCED" : ""].filter(Boolean).join(" / ");
          return '<button type="button" class="sw-alarm-card sw-alarm-card--' + sevClass(a.sev) + (a.read ? " is-read" : "") + (isSel ? " is-selected" : "") + '" data-sel="' + a.id + '">' +
            '<div style="display:flex;justify-content:space-between;gap:8px;align-items:center;">' +
              '<strong class="sw-mono" style="font-size:11.5px;color:#edf2f7;">' + a.code + ' // ' + esc(a.title) + '</strong>' +
              '<span class="sw-mono" style="font-size:10px;color:#cbd5e1;">' + tags + '</span>' +
            '</div>' +
            '<div class="sw-mono" style="font-size:10.5px;color:#94a1ae;margin-top:2px;">' + a.asset + ' &bull; ' + a.reading + (a.isSensor ? " &bull; OEM SENSOR" : " &bull; NON-SENSOR EVENT") + '</div>' +
          '</button>';
        }).join("")
        : '<div class="sw-well" style="color:#94a1ae;font-size:12px;">No alarms match active severity filters.</div>';

      const stickyHtml = (stickyOpen && sel)
        ? '<div class="sw-sticky-note" style="border-top-color:' + (sel.sev === "CRIT" ? "#e55960" : (sel.sev === "WARN" ? "#e09a2b" : "#58a4d6")) + ';">' +
            '<div style="display:flex;justify-content:space-between;align-items:center;padding:7px 10px;border-bottom:1px solid #414b56;background:#1e2329;">' +
              '<span class="sw-mono" style="font-size:11.5px;font-weight:700;color:#edf2f7;">NOTE // ' + sel.code + ' ' + sel.sev + '</span>' +
              '<div style="display:flex;gap:6px;align-items:center;">' +
                '<span class="sw-badge ' + (stickyCleared ? "sw-badge--ok" : "sw-badge--crit") + '">' + (stickyCleared ? "CLEARED" : "ACTIVE") + '</span>' +
                '<button type="button" class="sw-btn" data-act="toggle-clear" style="padding:2px 6px;font-size:10.5px;">' + (stickyCleared ? "Mark Active" : "Simulate Clear") + '</button>' +
                '<button type="button" class="sw-btn" data-act="close-sticky" style="padding:2px 6px;font-size:10.5px;">Close</button>' +
              '</div>' +
            '</div>' +
            '<div style="padding:9px 11px;background:#0e1114;font-size:11.5px;display:grid;grid-template-columns:64px 1fr;gap:3px 8px;">' +
              '<span class="sw-mono" style="color:#707e8c;">ASSET</span><span class="sw-mono" style="color:#58a4d6;font-weight:700;">' + sel.asset + '</span>' +
              '<span class="sw-mono" style="color:#707e8c;">TIER-3</span><span class="sw-mono" style="color:#c4b5fd;">' + sel.ctrl + '</span>' +
              '<span class="sw-mono" style="color:#707e8c;">SOURCE</span><span class="sw-mono" style="color:#4ead73;">' + esc(sel.source) + '</span>' +
              '<span class="sw-mono" style="color:#707e8c;">READ</span><span class="sw-mono" style="color:#edf2f7;">' + esc(sel.reading) + '</span>' +
            '</div>' +
            '<button type="button" class="sw-btn" data-act="toggle-memo" style="width:100%;text-align:left;border-left:0;border-right:0;border-bottom:0;font-size:11px;">' +
              (stickyMemoOpen ? "&#9662; Operator Shift Memo" : "&#9656; Operator Shift Memo (Click to Expand)") +
            '</button>' +
            (stickyMemoOpen
              ? '<div style="padding:8px 10px;background:#171b20;border-top:1px solid #2c343d;"><textarea rows="2" style="width:100%;background:#0e1114;color:#d5dce3;border:1px solid #414b56;padding:6px;font-family:var(--font-sans);font-size:11.5px;" placeholder="Add shift handoff note for this detached alert..."></textarea></div>'
              : "") +
          '</div>'
        : "";

      root.innerHTML =
        '<div class="sw-header">' +
          '<span class="sw-try-pill">TRY IT &bull; INTERACTIVE</span><span class="sw-eyebrow">Interactive Simulator // Alarm Annunciator, Silence &amp; Pop-Out Note</span>' +
          '<span class="sw-badge ' + (hornSilenced ? "sw-badge--warn" : "sw-badge--info") + '">' + (hornSilenced ? "HORN SILENCED (F9)" : "HORN ARMED") + '</span>' +
        '</div>' +
        '<div class="sw-body">' +
          '<div class="sw-toolbar" style="margin-bottom:9px;">' + filterStrip + '</div>' +
          '<div class="sw-grid-2">' +
            '<div>' + listHtml + '</div>' +
            '<div class="sw-well">' +
              (sel
                ? '<div class="sw-mono" style="font-size:11px;color:#7cb9e2;margin-bottom:4px;">' + sel.code + ' // ' + sel.sev + (sel.isSensor ? " (OEM Sensor Alert)" : " (Operational Event)") + '</div>' +
                  '<div style="font-weight:700;color:#edf2f7;margin-bottom:5px;font-size:12.5px;">' + esc(sel.title) + '</div>' +
                  '<div style="font-size:12px;color:#94a1ae;margin-bottom:10px;">' + esc(sel.desc) + '</div>' +
                  '<div style="display:flex;flex-wrap:wrap;gap:6px;">' +
                    '<button type="button" class="sw-btn" data-act="ack">ACK Selected</button>' +
                    '<button type="button" class="sw-btn" data-act="ack-all">ACK ALL</button>' +
                    '<button type="button" class="sw-btn" data-act="horn">' + (hornSilenced ? "Re-Arm Horn" : "Silence Horn (F9)") + '</button>' +
                    '<button type="button" class="sw-btn" data-act="silence-oem">' + (sel.silenced ? "Unsilence Sensor Alert" : "Silence OEM Alert") + '</button>' +
                    '<button type="button" class="sw-btn sw-btn--active" data-act="popout">' + (stickyOpen ? "Hide Pop-Out Note" : "Pop Out Note") + '</button>' +
                  '</div>'
                : '<span style="color:#94a1ae;font-size:12px;">Select an alarm to inspect actions.</span>') +
            '</div>' +
          '</div>' +
          stickyHtml +
          '<div class="sw-status-bar ' + feedbackCls + '">' + esc(feedback) + '</div>' +
        '</div>';

      root.querySelectorAll("[data-flt]").forEach(function (btn) {
        btn.addEventListener("click", function () {
          const s = btn.getAttribute("data-flt");
          activeFilters[s] = !activeFilters[s];
          render();
        });
      });
      root.querySelectorAll("[data-sel]").forEach(function (btn) {
        btn.addEventListener("click", function () {
          const id = btn.getAttribute("data-sel");
          selectedId = id;
          const a = alarms.find(function (x) { return x.id === id; });
          if (a) {
            a.read = true;
            stickyCleared = false;
            feedback = "Inspected " + a.code + ". Marked as seen (read). Underlying fault remains active until resolved.";
            feedbackCls = "";
          }
          render();
        });
      });
      const act = function (name, fn) {
        const el = root.querySelector('[data-act="' + name + '"]');
        if (el) { el.addEventListener("click", fn); }
      };
      act("ack", function () {
        if (!sel) { return; }
        sel.acked = true;
        sel.read = true;
        feedback = "Acknowledged " + sel.code + ". Unacknowledged counter decremented; alarm remains visible while condition persists.";
        feedbackCls = "sw-status-bar--ok";
        render();
      });
      act("ack-all", function () {
        alarms.forEach(function (a) { a.acked = true; a.read = true; });
        feedback = "ACK ALL executed. All visible alarms acknowledged. Physical faults remain active until cleared.";
        feedbackCls = "sw-status-bar--ok";
        render();
      });
      act("horn", function () {
        hornSilenced = !hornSilenced;
        feedback = hornSilenced
          ? "Alarm horn silenced (F9). New incoming alarms will sound the horn again."
          : "Alarm horn re-armed.";
        feedbackCls = "sw-status-bar--warn";
        render();
      });
      act("silence-oem", function () {
        if (!sel) { return; }
        if (!sel.isSensor) {
          feedback = "Rejected: " + sel.code + " is a non-sensor operational/safety event and cannot be silenced via OEM alert silencing.";
          feedbackCls = "sw-status-bar--crit";
        } else {
          sel.silenced = !sel.silenced;
          feedback = sel.silenced
            ? "OEM alert silenced on " + sel.source + ". Underlying sensor reading continues to update live."
            : "OEM alert unsilenced on " + sel.source + ".";
          feedbackCls = "sw-status-bar--ok";
        }
        render();
      });
      act("popout", function () {
        stickyOpen = !stickyOpen;
        render();
      });
      act("close-sticky", function () {
        stickyOpen = false;
        render();
      });
      act("toggle-memo", function () {
        stickyMemoOpen = !stickyMemoOpen;
        render();
      });
      act("toggle-clear", function () {
        stickyCleared = !stickyCleared;
        render();
      });
    }

    render();
  }

  // 3. LOTO 4-Step Isolation Interlock Sequencer (dispatch-work-orders.html)
  function mountLotoSequencer(root) {
    let parked = false;
    let isolated = false;
    let lotoLocked = false;
    let crewCheckedIn = false;
    let msg = "TUR-004 online at 14.2 RPM. Crew PW-02 en route for gearbox inspection. Attempt steps in order (or out of order to test interlocks).";
    let msgCls = "";

    function render() {
      const steps = [
        ["1. Spin-Down / Park", parked],
        ["2. Electrical Isolate", isolated],
        ["3. Engage LOTO Lock", lotoLocked],
        ["4. Crew PW-02 Inside", crewCheckedIn]
      ];
      root.innerHTML =
        '<div class="sw-header">' +
          '<span class="sw-try-pill">TRY IT &bull; INTERACTIVE</span><span class="sw-eyebrow">Interactive Simulator // Turbine LOTO Safety Interlock (TUR-004)</span>' +
          '<span class="sw-badge ' + (lotoLocked ? "sw-badge--loto" : "sw-badge--ok") + '">' + (lotoLocked ? "LOTO LOCK: ON" : "LOTO LOCK: OFF") + '</span>' +
        '</div>' +
        '<div class="sw-body">' +
          '<div class="sw-grid-4" style="margin-bottom:12px;">' +
            steps.map(function (st) {
              return '<div class="sw-step-pill ' + (st[1] ? "is-done" : "") + '">' + esc(st[0]) + '<br>' + (st[1] ? "VERIFIED" : "OPEN") + '</div>';
            }).join("") +
          '</div>' +
          '<div class="sw-grid-4" style="margin-bottom:12px;">' +
            '<div class="sw-well"><div class="sw-mono" style="font-size:10px;color:#707e8c;">ROTOR SPEED</div><div class="sw-mono" style="font-size:14px;font-weight:700;color:' + (parked ? "#8adba8" : "#edf2f7") + ';">' + (parked ? "0.0 RPM" : "14.2 RPM") + '</div></div>' +
            '<div class="sw-well"><div class="sw-mono" style="font-size:10px;color:#707e8c;">ELECTRICAL PATH</div><div class="sw-mono" style="font-size:14px;font-weight:700;color:' + (isolated ? "#8adba8" : "#e09a2b") + ';">' + (isolated ? "ISOLATED" : "ENERGIZED") + '</div></div>' +
            '<div class="sw-well"><div class="sw-mono" style="font-size:10px;color:#707e8c;">LOTO TAG</div><div class="sw-mono" style="font-size:14px;font-weight:700;color:' + (lotoLocked ? "#ffffff" : "#94a1ae") + ';">' + (lotoLocked ? "LOCKED" : "UNLOCKED") + '</div></div>' +
            '<div class="sw-well"><div class="sw-mono" style="font-size:10px;color:#707e8c;">CREW PW-02</div><div class="sw-mono" style="font-size:14px;font-weight:700;color:' + (crewCheckedIn ? "#f0ae43" : "#7cb9e2") + ';">' + (crewCheckedIn ? "IN ZONE" : "AT GATE") + '</div></div>' +
          '</div>' +
          '<div class="sw-toolbar">' +
            '<button type="button" class="sw-btn ' + (parked ? "sw-btn--active" : "") + '" data-act="park">1. Spin-Down / Park</button>' +
            '<button type="button" class="sw-btn ' + (isolated ? "sw-btn--active" : "") + '" data-act="iso">2. Isolate Electrical Path</button>' +
            '<button type="button" class="sw-btn ' + (lotoLocked ? "sw-btn--loto-on" : "") + '" data-act="loto">3. Engage LOTO Lock</button>' +
            '<button type="button" class="sw-btn ' + (crewCheckedIn ? "sw-btn--amber" : "") + '" data-act="crew">' + (crewCheckedIn ? "4. Complete &amp; Clear Crew" : "4. Check In Crew PW-02") + '</button>' +
            '<button type="button" class="sw-btn sw-btn--danger" data-act="unlock">Remove LOTO Lock</button>' +
            '<button type="button" class="sw-btn" data-act="reset">Reset</button>' +
          '</div>' +
          '<div class="sw-status-bar ' + msgCls + '">' + esc(msg) + '</div>' +
        '</div>';

      root.querySelector('[data-act="park"]').addEventListener("click", function () {
        parked = true;
        msg = "TUR-004: Blades feathered to 88°, rotor stopped at 0.0 RPM, holding brake applied.";
        msgCls = "sw-status-bar--ok";
        render();
      });
      root.querySelector('[data-act="iso"]').addEventListener("click", function () {
        if (!parked) {
          msg = "Warning: Bring TUR-004 to Spin-Down / Park before opening the isolation breaker.";
          msgCls = "sw-status-bar--warn";
        } else {
          isolated = true;
          msg = "TUR-004: Local unit electrical isolator opened. Zero feed voltage verified.";
          msgCls = "sw-status-bar--ok";
        }
        render();
      });
      root.querySelector('[data-act="loto"]').addEventListener("click", function () {
        if (!parked) {
          msg = "LOTO engagement rejected. Unit not parked (rotor energized/spinning).";
          msgCls = "sw-status-bar--crit";
        } else if (!isolated) {
          msg = "LOTO engagement rejected. Electrical isolation path not open.";
          msgCls = "sw-status-bar--crit";
        } else {
          lotoLocked = true;
          msg = "TUR-004: LOTO lock engaged and verified. Safe zero-energy boundary established.";
          msgCls = "sw-status-bar--ok";
        }
        render();
      });
      root.querySelector('[data-act="crew"]').addEventListener("click", function () {
        if (!crewCheckedIn) {
          if (!lotoLocked) {
            msg = "Waiting: LOTO Clearance. Required LOTO safety clearance is not verified.";
            msgCls = "sw-status-bar--warn";
          } else {
            crewCheckedIn = true;
            msg = "Crew PW-02 checked into TUR-004 work zone. Work order [MNT-GEAR-TUR-004] active.";
            msgCls = "sw-status-bar--ok";
          }
        } else {
          crewCheckedIn = false;
          msg = "Crew signed off and clear of hazard zone. Zero personnel in LOTO zone.";
          msgCls = "sw-status-bar--ok";
        }
        render();
      });
      root.querySelector('[data-act="unlock"]').addEventListener("click", function () {
        if (crewCheckedIn) {
          msg = "LOTO unlock disabled while maintenance crew PW-02 actively checked into TUR-004 (work order [MNT-GEAR-TUR-004]).";
          msgCls = "sw-status-bar--crit";
        } else if (!lotoLocked) {
          msg = "LOTO lock is already unlocked.";
          msgCls = "";
        } else {
          lotoLocked = false;
          msg = "TUR-004: LOTO lock removed. Re-close isolation path and restart unit when ready.";
          msgCls = "sw-status-bar--warn";
        }
        render();
      });
      root.querySelector('[data-act="reset"]').addEventListener("click", function () {
        parked = false; isolated = false; lotoLocked = false; crewCheckedIn = false;
        msg = "Demo reset. TUR-004 online at 14.2 RPM.";
        msgCls = "";
        render();
      });
    }

    render();
  }

  // 4. Plant-Wide Power Balance & Negative LMP Simulator (demand-finance.html)
  function mountPowerBalance(root) {
    const presets = {
      normal:   { gen: 28.4, dem: 24.0, price: 46.5, label: "Normal Surplus" },
      negative: { gen: 35.6, dem: 14.0, price: -14.5, label: "Negative Spot Price" },
      deficit:  { gen: 16.2, dem: 31.8, price: 68.0, label: "Evening Deficit" },
      curtail:  { gen: 18.0, dem: 29.0, price: 39.0, label: "AGC Curtailed" }
    };
    let state = Object.assign({}, presets.negative);
    let activeKey = "negative";

    function fmtPrice(p) { return p < 0 ? "-$" + Math.abs(p).toFixed(1) : "$" + p.toFixed(1); }
    function fmtRate(r) { return (r >= 0 ? "+$" : "-$") + Math.round(Math.abs(r)).toLocaleString("en-US") + "/hr"; }

    function render() {
      const maxScale = 42;
      const genPct = Math.max(0, Math.min(100, (state.gen / maxScale) * 100));
      const demPct = Math.max(0, Math.min(100, (state.dem / maxScale) * 100));
      const delta = state.gen - state.dem;
      const negLoss = delta > 0.3 && state.price < 0;
      const isSurplus = delta >= 0;
      const gapLeft = Math.min(genPct, demPct);
      const gapWidth = Math.abs(genPct - demPct);
      const matched = Math.min(genPct, demPct);

      const gapBg = negLoss
        ? "repeating-linear-gradient(45deg, rgba(229,89,96,0.62), rgba(229,89,96,0.62) 4px, rgba(229,89,96,0.16) 4px, rgba(229,89,96,0.16) 8px)"
        : (isSurplus
          ? "rgba(78,173,115,0.40)"
          : "repeating-linear-gradient(45deg, rgba(88,164,214,0.48), rgba(88,164,214,0.48) 4px, rgba(88,164,214,0.12) 4px, rgba(88,164,214,0.12) 8px)");
      const statusColor = negLoss ? "#ff8c91" : (isSurplus ? "#8adba8" : "#7cb9e2");
      const statusLabel = Math.abs(delta) < 0.4
        ? "BALANCED (0.0 MW)"
        : (negLoss ? "+" + delta.toFixed(1) + " MW OVER-PROD (LOSS)" : (isSurplus ? "+" + delta.toFixed(1) + " MW SURPLUS" : delta.toFixed(1) + " MW DEFICIT"));

      // Illustrative 60% PPA ($44/MWh) / 40% Spot blend minus ~$820/hr fixed O&M
      const revHr = (state.gen * 0.6 * 44.0) + (state.gen * 0.4 * state.price) - 820.0;
      const note = negLoss
        ? "Red Zebra Stripes: Exporting surplus power into negative spot LMP. Uncontracted spot MW cost money to deliver; charge BESS or feather/curtail."
        : (isSurplus
          ? "Solid Surplus: Generation exceeds local demand at positive spot price. Surplus revenue earns positive cashflow."
          : "Blue Zebra Stripes: Demand exceeds plant generation. External grid generators cover the shortfall.");
      const noteCls = negLoss ? "sw-status-bar--crit" : (isSurplus ? "sw-status-bar--ok" : "");

      root.innerHTML =
        '<div class="sw-header">' +
          '<span class="sw-try-pill">TRY IT &bull; INTERACTIVE</span><span class="sw-eyebrow">Interactive Simulator // Live Power Balance &amp; LMP</span>' +
          '<span class="sw-badge ' + (negLoss ? "sw-badge--crit" : (isSurplus ? "sw-badge--ok" : "sw-badge--info")) + '">' + esc(statusLabel) + '</span>' +
        '</div>' +
        '<div class="sw-body">' +
          '<div class="sw-toolbar">' +
            Object.keys(presets).map(function (k) {
              return '<button type="button" class="sw-btn ' + (activeKey === k ? "sw-btn--active" : "") + '" data-pre="' + k + '">' + esc(presets[k].label) + '</button>';
            }).join("") +
          '</div>' +
          '<div class="sw-grid-4" style="margin-bottom:12px;">' +
            '<div class="sw-well"><div class="sw-mono" style="font-size:10px;color:#707e8c;">GEN</div><div class="sw-mono" style="font-size:15px;font-weight:700;color:#edf2f7;">' + state.gen.toFixed(1) + ' MW</div></div>' +
            '<div class="sw-well"><div class="sw-mono" style="font-size:10px;color:#707e8c;">DEMAND</div><div class="sw-mono" style="font-size:15px;font-weight:700;color:#7cb9e2;">' + state.dem.toFixed(1) + ' MW</div></div>' +
            '<div class="sw-well"><div class="sw-mono" style="font-size:10px;color:#707e8c;">SPOT LMP</div><div class="sw-mono" style="font-size:15px;font-weight:700;color:' + (state.price < 0 ? "#ff8c91" : "#8adba8") + ';">' + fmtPrice(state.price) + '/MWh</div></div>' +
            '<div class="sw-well"><div class="sw-mono" style="font-size:10px;color:#707e8c;">EST. NET RATE</div><div class="sw-mono" style="font-size:15px;font-weight:700;color:' + (revHr < 0 ? "#ff8c91" : "#8adba8") + ';">' + fmtRate(revHr) + '</div></div>' +
          '</div>' +
          '<div class="sw-well" style="margin-bottom:12px;">' +
            '<div style="display:flex;justify-content:space-between;font-size:10.5px;margin-bottom:6px;" class="sw-mono">' +
              '<span style="color:#94a1ae;">LIVE POWER BALANCE (0 to 42 MW)</span>' +
              '<span style="color:' + statusColor + ';font-weight:700;">' + esc(statusLabel) + '</span>' +
            '</div>' +
            '<div class="sw-balance-track">' +
              '<div style="position:absolute;top:0;bottom:0;left:0;width:' + matched.toFixed(1) + '%;background:rgba(78,173,115,0.68);"></div>' +
              '<div style="position:absolute;top:0;bottom:0;left:' + gapLeft.toFixed(1) + '%;width:' + gapWidth.toFixed(1) + '%;background:' + gapBg + ';"></div>' +
              '<div style="position:absolute;top:-3px;bottom:-3px;left:calc(' + genPct.toFixed(1) + '% - 2px);width:4px;background:' + (negLoss ? "#e55960" : "#4ead73") + ';"></div>' +
              '<div style="position:absolute;top:-3px;bottom:-3px;left:calc(' + demPct.toFixed(1) + '% - 2px);width:4px;background:#ffffff;border:1px solid #58a4d6;"></div>' +
            '</div>' +
            '<div style="display:flex;justify-content:space-between;font-size:10.5px;margin-top:5px;" class="sw-mono">' +
              '<span style="color:' + (negLoss ? "#ff8c91" : "#8adba8") + ';">&#9660; GEN ' + state.gen.toFixed(1) + ' MW</span>' +
              '<span style="color:#7cb9e2;">&#9650; DEM ' + state.dem.toFixed(1) + ' MW</span>' +
            '</div>' +
          '</div>' +
          '<div class="sw-slider-row"><label>Plant Gen (MW)</label><input type="range" min="0" max="42" step="0.5" value="' + state.gen + '" data-sl="gen"><span class="sw-mono" style="text-align:right;">' + state.gen.toFixed(1) + ' MW</span></div>' +
          '<div class="sw-slider-row"><label>Grid Demand (MW)</label><input type="range" min="0" max="42" step="0.5" value="' + state.dem + '" data-sl="dem"><span class="sw-mono" style="text-align:right;">' + state.dem.toFixed(1) + ' MW</span></div>' +
          '<div class="sw-slider-row"><label>Spot LMP ($/MWh)</label><input type="range" min="-25" max="120" step="0.5" value="' + state.price + '" data-sl="price"><span class="sw-mono" style="text-align:right;">' + fmtPrice(state.price) + '</span></div>' +
          '<div class="sw-status-bar ' + noteCls + '">' + esc(note) + '</div>' +
        '</div>';

      root.querySelectorAll("[data-pre]").forEach(function (btn) {
        btn.addEventListener("click", function () {
          activeKey = btn.getAttribute("data-pre");
          state = Object.assign({}, presets[activeKey]);
          render();
        });
      });
      root.querySelectorAll("[data-sl]").forEach(function (sl) {
        sl.addEventListener("input", function () {
          activeKey = "";
          state[sl.getAttribute("data-sl")] = Number(sl.value);
          render();
        });
      });
    }

    render();
  }

  // 5. Switchyard 480 V Aux Bus & Breaker Control Power Visualizer (switchyard.html)
  function mountAuxSwitchyard(root) {
    let gridOnline = true;
    let atsMode = "AUTO"; // AUTO | DIESEL | UPS
    let bessBlackStart = false;

    function render() {
      let auxSource = "NONE";
      let controlPower = false;
      let dieselRunning = false;
      let upsDraining = false;

      if (atsMode === "DIESEL") {
        auxSource = "GEN-001 (BACKUP DIESEL)";
        dieselRunning = true;
        controlPower = true;
      } else if (atsMode === "UPS") {
        auxSource = "UPS-001 (STATION BATTERY)";
        upsDraining = true;
        controlPower = true;
      } else if (gridOnline) {
        auxSource = "138 kV UTILITY GRID AUX";
        controlPower = true;
      } else if (bessBlackStart) {
        auxSource = "BES-001 (ISLANDED BLACK-START)";
        controlPower = true;
      } else {
        auxSource = "GEN-001 (AUTO TRANSFER)";
        dieselRunning = true;
        controlPower = true;
      }

      const statusText = gridOnline
        ? "138 kV Utility Grid online. Active aux source: " + auxSource + ". Breaker control power verified."
        : (bessBlackStart
          ? "138 kV Grid blackout. BES-001 islanded black-start supplying 480 V Station Aux Bus."
          : "138 kV Grid blackout. ATS-001 holding critical control power via " + auxSource + ".");

      root.innerHTML =
        '<div class="sw-header">' +
          '<span class="sw-try-pill">TRY IT &bull; INTERACTIVE</span><span class="sw-eyebrow">Interactive Simulator // 480 V Aux Bus &amp; Breaker Control Power</span>' +
          '<span class="sw-badge ' + (gridOnline ? "sw-badge--ok" : "sw-badge--crit") + '">' + (gridOnline ? "138 kV GRID: ONLINE" : "138 kV GRID: BLACKOUT") + '</span>' +
        '</div>' +
        '<div class="sw-body">' +
          '<div class="sw-toolbar">' +
            '<button type="button" class="sw-btn ' + (gridOnline ? "sw-btn--active" : "sw-btn--danger") + '" data-act="grid">' + (gridOnline ? "Simulate 138 kV Blackout" : "Restore 138 kV Grid") + '</button>' +
            '<button type="button" class="sw-btn ' + (atsMode === "AUTO" ? "sw-btn--active" : "") + '" data-ats="AUTO">ATS: AUTO</button>' +
            '<button type="button" class="sw-btn ' + (atsMode === "DIESEL" ? "sw-btn--active" : "") + '" data-ats="DIESEL">Manual: Diesel</button>' +
            '<button type="button" class="sw-btn ' + (atsMode === "UPS" ? "sw-btn--active" : "") + '" data-ats="UPS">Manual: UPS</button>' +
            '<button type="button" class="sw-btn ' + (bessBlackStart ? "sw-btn--amber" : "") + '" data-act="bess">BESS Black-Start: ' + (bessBlackStart ? "ON" : "OFF") + '</button>' +
          '</div>' +
          '<div class="sw-grid-3">' +
            '<div class="sw-node ' + (controlPower ? "sw-node--live" : "sw-node--dead") + '">' +
              '<div class="sw-mono" style="font-size:10.5px;color:#94a1ae;">480 V STATION AUX BUS</div>' +
              '<div class="sw-mono" style="font-size:13px;font-weight:700;color:#edf2f7;margin-top:4px;">' + esc(auxSource) + '</div>' +
              '<div style="font-size:11px;color:#94a1ae;margin-top:3px;">Supplies relays, HVAC, heaters, and control room.</div>' +
            '</div>' +
            '<div class="sw-node ' + (controlPower ? "sw-node--live" : "sw-node--dead") + '">' +
              '<div class="sw-mono" style="font-size:10.5px;color:#94a1ae;">BREAKER CONTROL POWER</div>' +
              '<div class="sw-mono" style="font-size:13px;font-weight:700;color:' + (controlPower ? "#8adba8" : "#ff8c91") + ';margin-top:4px;">' + (controlPower ? "ENERGIZED (READY)" : "LOCKED OUT") + '</div>' +
              '<div style="font-size:11px;color:#94a1ae;margin-top:3px;">Remote HV/MV switching requires live DC control power.</div>' +
            '</div>' +
            '<div class="sw-node ' + (dieselRunning || upsDraining ? "sw-node--warn" : "sw-node--info") + '">' +
              '<div class="sw-mono" style="font-size:10.5px;color:#94a1ae;">BACKUP RESERVES</div>' +
              '<div class="sw-mono" style="font-size:12px;color:#edf2f7;margin-top:4px;">GEN-001: ' + (dieselRunning ? "RUNNING (FUEL BURN)" : "STANDBY") + '</div>' +
              '<div class="sw-mono" style="font-size:12px;color:' + (upsDraining ? "#f0ae43" : "#8adba8") + ';margin-top:2px;">UPS-001: ' + (upsDraining ? "DISCHARGING" : "FLOAT CHARGE") + '</div>' +
            '</div>' +
          '</div>' +
          '<div class="sw-status-bar ' + (gridOnline ? "sw-status-bar--ok" : "sw-status-bar--warn") + '">' + esc(statusText) + '</div>' +
        '</div>';

      root.querySelector('[data-act="grid"]').addEventListener("click", function () {
        gridOnline = !gridOnline;
        render();
      });
      root.querySelectorAll("[data-ats]").forEach(function (btn) {
        btn.addEventListener("click", function () {
          atsMode = btn.getAttribute("data-ats");
          render();
        });
      });
      root.querySelector('[data-act="bess"]').addEventListener("click", function () {
        bessBlackStart = !bessBlackStart;
        render();
      });
    }

    render();
  }

  // 6. EMERG-400 Plant-Wide ESD & SYS ARM State Machine (catastrophic-response.html)
  function mountEmergEsdHold(root) {
    // States: NORMAL | CONFIRM | STEP_102 | STEP_101 | STEP_103 | HOLD | ARMED_READY
    let phase = "NORMAL";
    let holdMinutes = 30;
    let timer = null;

    function clearT() {
      if (timer) { clearTimeout(timer); timer = null; }
    }

    function runSequence() {
      phase = "STEP_102"; render();
      timer = setTimeout(function () {
        phase = "STEP_101"; render();
        timer = setTimeout(function () {
          phase = "STEP_103"; render();
          timer = setTimeout(function () {
            phase = "HOLD";
            holdMinutes = 30;
            render();
          }, 950);
        }, 950);
      }, 900);
    }

    function render() {
      const done102 = ["STEP_101", "STEP_103", "HOLD", "ARMED_READY"].indexOf(phase) >= 0;
      const done101 = ["STEP_103", "HOLD", "ARMED_READY"].indexOf(phase) >= 0;
      const done103 = ["HOLD", "ARMED_READY"].indexOf(phase) >= 0;
      const badge = phase === "NORMAL" ? ["sw-badge--ok", "PLANT NORMAL"]
        : (phase === "CONFIRM" ? ["sw-badge--warn", "AWAITING CONFIRM"]
          : (phase === "ARMED_READY" ? ["sw-badge--warn", "SYS ARM READY"]
            : ["sw-badge--crit", "EMERG-400 ACTIVE"]));

      let msg = "Plant operating normally. Trigger Plant Emergency Stop to walk through the automated EMERG-400 sequence.";
      let msgCls = "sw-status-bar--ok";
      if (phase === "CONFIRM") {
        msg = "CONFIRM PLANT EMERGENCY SHUTDOWN: Open all grid exports, idle BESS, park fleet, and enforce 30-min hold?";
        msgCls = "sw-status-bar--warn";
      } else if (phase === "STEP_102") {
        msg = "EMERG-102: BESS set to IDLE due to GENERAL ALARM.";
        msgCls = "sw-status-bar--crit";
      } else if (phase === "STEP_101") {
        msg = "EMERG-101: All turbines commanded to Spin-Down / Park due to GENERAL ALARM.";
        msgCls = "sw-status-bar--crit";
      } else if (phase === "STEP_103") {
        msg = "EMERG-103: Switchyard breakers isolated. GEN-001, UPS-001, and ATS-001 remain preserved.";
        msgCls = "sw-status-bar--crit";
      } else if (phase === "HOLD") {
        msg = "EMERG-400: Mandatory safety hold active (" + holdMinutes + " min remaining). Complete safety inspection before SYS ARM reset.";
        msgCls = "sw-status-bar--crit";
      } else if (phase === "ARMED_READY") {
        msg = "30-min hold elapsed and safety checks passed. Amber-keyline SYS ARM ready to restore normal control posture.";
        msgCls = "sw-status-bar--warn";
      }

      root.innerHTML =
        '<div class="sw-header">' +
          '<span class="sw-try-pill">TRY IT &bull; INTERACTIVE</span><span class="sw-eyebrow">Interactive Simulator // EMERG-400 Shutdown &amp; SYS ARM Reset</span>' +
          '<span class="sw-badge ' + badge[0] + '">' + badge[1] + '</span>' +
        '</div>' +
        '<div class="sw-body">' +
          '<div class="sw-grid-4" style="margin-bottom:12px;">' +
            '<div class="sw-step-pill ' + (phase === "STEP_102" ? "is-alert" : (done102 ? "is-done" : "")) + '">EMERG-102<br>BESS Idle</div>' +
            '<div class="sw-step-pill ' + (phase === "STEP_101" ? "is-alert" : (done101 ? "is-done" : "")) + '">EMERG-101<br>Fleet Park</div>' +
            '<div class="sw-step-pill ' + (phase === "STEP_103" ? "is-alert" : (done103 ? "is-done" : "")) + '">EMERG-103<br>Switchyard Iso</div>' +
            '<div class="sw-step-pill ' + (phase === "HOLD" ? "is-alert" : (phase === "ARMED_READY" ? "is-active" : "")) + '">EMERG-400<br>' + (phase === "HOLD" ? holdMinutes + "m Hold" : (phase === "ARMED_READY" ? "Ready" : "30m Hold")) + '</div>' +
          '</div>' +
          '<div class="sw-toolbar">' +
            (phase === "NORMAL" ? '<button type="button" class="sw-btn sw-btn--danger" data-act="trigger">PLANT EMERGENCY STOP</button>' : "") +
            (phase === "CONFIRM" ? '<button type="button" class="sw-btn sw-btn--danger" data-act="proceed">[PROCEED]</button><button type="button" class="sw-btn" data-act="cancel">[CANCEL]</button>' : "") +
            (phase === "HOLD" ? '<button type="button" class="sw-btn" data-act="ff">Fast-Forward 30-Min Hold</button>' : "") +
            (phase === "ARMED_READY" ? '<button type="button" class="sw-btn sw-btn--amber" data-act="sysarm">SYS ARM (Reset Plant)</button>' : "") +
            '<button type="button" class="sw-btn" data-act="reset">Reset Demo</button>' +
          '</div>' +
          '<div class="sw-well" style="font-size:11.5px;color:#94a1ae;">' +
            '<strong style="color:#edf2f7;">Preserved Auxiliary Assets During EMERG-103:</strong> ' +
            '<span class="sw-mono" style="color:#8adba8;">GEN-001</span>, <span class="sw-mono" style="color:#8adba8;">UPS-001</span>, <span class="sw-mono" style="color:#8adba8;">ATS-001</span> stay energized so SCADA alarms, lighting, and breaker control power remain alive.' +
          '</div>' +
          '<div class="sw-status-bar ' + msgCls + '">' + esc(msg) + '</div>' +
        '</div>';

      const bind = function (name, fn) {
        const el = root.querySelector('[data-act="' + name + '"]');
        if (el) { el.addEventListener("click", fn); }
      };
      bind("trigger", function () { phase = "CONFIRM"; render(); });
      bind("cancel", function () { phase = "NORMAL"; render(); });
      bind("proceed", runSequence);
      bind("ff", function () { holdMinutes = 0; phase = "ARMED_READY"; render(); });
      bind("sysarm", function () { phase = "NORMAL"; holdMinutes = 30; render(); });
      bind("reset", function () { clearT(); phase = "NORMAL"; holdMinutes = 30; render(); });
    }

    render();
  }

  // 7. Interactive ACTION_BTN States & IEC 60073 Lamp Gallery (main-screen.html)
  function mountUiControlsGallery(root) {
    let derateState = "IDLE"; // IDLE | EXECUTING | COMPLETE | SELECTED
    let pausedDemo = false;
    let rejectActive = false;
    let lotoState = "OFF"; // OFF | ON
    let estopState = "IDLE"; // IDLE | EXECUTING | LOCKED | ARMING
    let lampTest = false;
    let statusMsg = "Click any sample control below to preview WindPark's real button feedback, animation timing, or IEC 60073 lamp test.";
    let timers = [];

    function clearTimers() {
      timers.forEach(clearTimeout);
      timers = [];
    }

    function render() {
      const derateAttr = derateState === "EXECUTING" ? "executing"
        : (derateState === "COMPLETE" ? "confirmed_complete"
        : (derateState === "SELECTED" ? "confirmed_selected" : "idle"));
      const derateLabel = derateState === "SELECTED" ? "Derate 70% Active" : "Derate 70%";

      const estopAttr = estopState === "EXECUTING" ? "executing"
        : (estopState === "LOCKED" ? "locked_red" : "idle");
      const estopLabel = estopState === "LOCKED" ? "E-STOP LOCKED" : "Unit E-STOP";
      const sysarmReady = estopState === "LOCKED";
      const sysarmArming = estopState === "ARMING";

      root.innerHTML =
        '<div class="sw-header">' +
          '<span class="sw-try-pill">TRY IT &bull; INTERACTIVE</span><span class="sw-eyebrow">Interactive Reference // Button States &amp; IEC 60073 Lamps</span>' +
          '<span class="sw-badge sw-badge--info">LIVE PREVIEW</span>' +
        '</div>' +
        '<div class="sw-body">' +
          '<div class="wp-ui-grid">' +
            '<div class="wp-ui-cell">' +
              '<button type="button" class="wp-ui-btn" data-act="derate" data-wp-state="' + derateAttr + '">' + esc(derateLabel) + '</button>' +
              '<div class="wp-ui-cap"><strong>Action Lifecycle</strong>Idle &rarr; Steel Blue pulse &rarr; solid hold</div>' +
            '</div>' +
            '<div class="wp-ui-cell">' +
              '<button type="button" class="wp-ui-btn" data-act="paused" data-wp-state="' + (pausedDemo ? "queued_paused" : "idle") + '">' + (pausedDemo ? "Queued (Paused)" : "Simulate Paused") + '</button>' +
              '<div class="wp-ui-cap"><strong>Queued While Paused</strong>Dimmed slower Steel Blue pulse</div>' +
            '</div>' +
            '<div class="wp-ui-cell">' +
              '<button type="button" class="wp-ui-btn" data-act="reject" data-wp-state="' + (rejectActive ? "rejected" : "idle") + '">Test Blocked</button>' +
              '<div class="wp-ui-cap"><strong>Interlock Rejected</strong>Quiet dim-amber outline, zero blink</div>' +
            '</div>' +
            '<div class="wp-ui-cell">' +
              '<div style="display:flex;gap:5px;">' +
                '<button type="button" class="wp-ui-btn" data-act="loto-on" data-wp-state="' + (lotoState === "ON" ? "loto_selected" : "idle") + '">LOTO ON</button>' +
                '<button type="button" class="wp-ui-btn" data-act="loto-off" data-wp-state="' + (lotoState === "OFF" ? "confirmed_selected" : "idle") + '">LOTO OFF</button>' +
              '</div>' +
              '<div class="wp-ui-cap"><strong>Lockout Tag Pair</strong>Inverted slate ON vs. Steel Blue OFF</div>' +
            '</div>' +
            '<div class="wp-ui-cell">' +
              '<div style="display:flex;gap:5px;flex-wrap:wrap;justify-content:center;">' +
                '<button type="button" class="wp-ui-btn wp-ui-btn--proceed" data-act="proceed">PROCEED</button>' +
                '<button type="button" class="wp-ui-btn wp-ui-btn--soft-danger" data-act="soft911">911 / USCG</button>' +
              '</div>' +
              '<div class="wp-ui-cap"><strong>Dialog &amp; Tier-2 Red</strong>Purple commit &bull; Soft red emergency</div>' +
            '</div>' +
            '<div class="wp-ui-cell">' +
              '<div style="display:flex;gap:5px;flex-wrap:wrap;justify-content:center;">' +
                '<button type="button" class="wp-ui-btn wp-ui-btn--danger" data-act="estop" data-wp-state="' + estopAttr + '"' + (estopState === "LOCKED" || sysarmArming ? " disabled" : "") + '>' + esc(estopLabel) + '</button>' +
                '<button type="button" class="wp-ui-btn wp-ui-btn--sysarm" data-act="sysarm" data-wp-state="' + (sysarmArming ? "executing" : "idle") + '"' + (!sysarmReady ? " disabled" : "") + '>SYS ARM</button>' +
              '</div>' +
              '<div class="wp-ui-cap"><strong>Tier-1 Danger &amp; SYS ARM</strong>Red E-STOP &rarr; Amber-keyline reset</div>' +
            '</div>' +
          '</div>' +
          '<div class="wp-iec-panel">' +
            '<div style="font-family:Consolas,monospace;font-size:10px;color:#94a1ae;letter-spacing:0.06em;text-transform:uppercase;margin-bottom:8px;">IEC 60073 Flat 4-Color Indicator Faceplate</div>' +
            '<div class="wp-iec-grid">' +
              '<div class="wp-iec-lamp"><span class="wp-iec-dot wp-iec-dot--red' + (lampTest || estopState === "LOCKED" ? " is-lit" : "") + '"></span><span>Fault / Lockout</span></div>' +
              '<div class="wp-iec-lamp"><span class="wp-iec-dot wp-iec-dot--yellow' + (lampTest || lotoState === "ON" || rejectActive ? " is-lit" : "") + '"></span><span>Caution / Isolated</span></div>' +
              '<div class="wp-iec-lamp"><span class="wp-iec-dot wp-iec-dot--green' + (lampTest || estopState !== "LOCKED" ? " is-lit" : "") + '"></span><span>Nominal / Healthy</span></div>' +
              '<div class="wp-iec-lamp"><span class="wp-iec-dot wp-iec-dot--white' + (lampTest || pausedDemo ? " is-lit" : "") + '"></span><span>Mode Active</span></div>' +
            '</div>' +
            '<button type="button" class="wp-ui-btn" data-act="lamptest">Hold: Lamp Test</button>' +
          '</div>' +
          '<div class="sw-status-bar">' + esc(statusMsg) + '</div>' +
        '</div>';

      root.querySelector('[data-act="derate"]').addEventListener("click", function () {
        if (derateState === "EXECUTING" || derateState === "COMPLETE") { return; }
        clearTimers();
        if (derateState === "SELECTED") {
          derateState = "IDLE";
          statusMsg = "Derate 70% cleared. Button returned to resting neutral slate (IDLE).";
          render();
          return;
        }
        derateState = "EXECUTING";
        statusMsg = "EXECUTING: Fast Steel Blue pulse runs strictly on the clicked button until verification arrives.";
        render();
        timers.push(setTimeout(function () {
          derateState = "COMPLETE";
          statusMsg = "CONFIRMED_COMPLETE: Quiet solid Steel Blue hold (zero blink) confirms actuation finished.";
          render();
          timers.push(setTimeout(function () {
            derateState = "SELECTED";
            statusMsg = "CONFIRMED_SELECTED: Stateful toggle locked active. Click again to return to IDLE.";
            render();
          }, 1200));
        }, 1400));
      });

      root.querySelector('[data-act="paused"]').addEventListener("click", function () {
        pausedDemo = !pausedDemo;
        statusMsg = pausedDemo
          ? "QUEUED_PAUSED: Slower, dimmed Steel Blue pulse shows a command queued safely while paused."
          : "Paused queue cleared back to resting neutral slate.";
        render();
      });

      root.querySelector('[data-act="reject"]').addEventListener("click", function () {
        rejectActive = true;
        statusMsg = "REJECTED: Quiet dim-amber outline holds briefly (no blink) when an interlock blocks a command.";
        render();
        timers.push(setTimeout(function () {
          rejectActive = false;
          render();
        }, 1100));
      });

      root.querySelector('[data-act="loto-on"]').addEventListener("click", function () {
        lotoState = "ON";
        statusMsg = "LOTO_SELECTED: Inverted mid-slate fill with white text distinguishes an active physical lockout tag.";
        render();
      });
      root.querySelector('[data-act="loto-off"]').addEventListener("click", function () {
        lotoState = "OFF";
        statusMsg = "CONFIRMED_SELECTED: Steel Blue outline marks LOTO OFF (unlocked state).";
        render();
      });

      root.querySelector('[data-act="proceed"]').addEventListener("click", function () {
        statusMsg = "PROCEED (Purple border): Reserved exclusively for confirming high-impact dialog actions.";
        render();
      });
      root.querySelector('[data-act="soft911"]').addEventListener("click", function () {
        statusMsg = "Tier-2 Soft Danger (2px red keyline): Used for reversible urgent actions such as 911/USCG dispatch.";
        render();
      });

      root.querySelector('[data-act="estop"]').addEventListener("click", function () {
        if (estopState !== "IDLE") { return; }
        clearTimers();
        estopState = "EXECUTING";
        statusMsg = "Unit E-STOP EXECUTING: Pulsing red strictly during active emergency isolation.";
        render();
        timers.push(setTimeout(function () {
          estopState = "LOCKED";
          statusMsg = "LOCKED_RED: Dimmed red (never grey). SYS ARM now shows its amber-keyline ready state.";
          render();
        }, 1400));
      });

      root.querySelector('[data-act="sysarm"]').addEventListener("click", function () {
        if (estopState !== "LOCKED") { return; }
        clearTimers();
        estopState = "ARMING";
        statusMsg = "SYS ARM arming: Calm Steel Blue pulse (zero red) returns the E-STOP safely to rest.";
        render();
        timers.push(setTimeout(function () {
          estopState = "IDLE";
          statusMsg = "SYS ARM complete: Unit E-STOP returned to resting muted-red keyline state.";
          render();
        }, 1300));
      });

      const lt = root.querySelector('[data-act="lamptest"]');
      const ltOn = function () { lampTest = true; statusMsg = "Lamp Test active: All four IEC 60073 indicator colors lit (Red, Yellow, Green, White)."; render(); };
      const ltOff = function () { if (lampTest) { lampTest = false; render(); } };
      lt.addEventListener("pointerdown", ltOn);
      lt.addEventListener("pointerup", ltOff);
      lt.addEventListener("pointerleave", ltOff);
      lt.addEventListener("keydown", function (e) { if (e.key === " " || e.key === "Enter") { e.preventDefault(); ltOn(); } });
      lt.addEventListener("keyup", ltOff);
    }

    render();
  }

  // 8. Interactive 4-Tier OT/SCADA Folder-Tree Explorer (ot-hierarchy.html)
  function mountOtHierarchyTree(root) {
    const TREE = {
      id: "WINDPARK-FACILITY",
      tier: "T1",
      desc: "Entire Plant Site (Onshore or Offshore Array)",
      domain: "all",
      note: "Top-level containment node. Both onshore stations and offshore wind arrays share identical Tier-2 through Tier-4 naming rules.",
      children: [
        {
          id: "TUR-001", tier: "T2", desc: "Wind Turbine Asset (TUR-001 .. TUR-048)", domain: "turbines",
          note: "Each turbine owns 8 dedicated Tier-3 subsystem controllers supervising single-value field probes in the hub, nacelle, and tower base.",
          children: [
            {
              id: "TUR-001-IO-DRVT", tier: "T3", desc: "Drivetrain & Lubrication I/O Module", domain: "turbines",
              note: "Collects gearbox sump oil, lubrication filter pressure, main bearing, and speed readings.",
              children: [
                { id: "TUR-001-OIL-TEMP", tier: "T4", desc: "Gearbox sump oil temperature (°C)", note: "Single-value RTD. Triggers thermal derate or shutdown if oil overheats." },
                { id: "TUR-001-OIL-LVL", tier: "T4", desc: "Gearbox sump oil level (%)", note: "Discrete probe separate from temperature. Warns on leaks before bearing starvation." },
                { id: "TUR-001-GEAR-SPD", tier: "T4", desc: "Gearbox output speed encoder (RPM)", note: "Cross-checks drivetrain ratio and overspeed protection." }
              ]
            },
            {
              id: "TUR-001-PLC-PTCH", tier: "T3", desc: "Blade Pitch Controller PLC", domain: "turbines",
              note: "Commands blade angle from fine pitch (~0°) to full feather (85-90°) across all three blades.",
              children: [
                { id: "TUR-001-PITCH-RES", tier: "T4", desc: "Blade pitch angle resolver (°)", note: "Live blade pitch feedback displayed on the Turbine Detail dial." },
                { id: "TUR-001-PITCH-ASYM", tier: "T4", desc: "Blade 1-3 pitch asymmetry (°)", note: "Detects stuck hydraulic valves or lagging electric pitch actuators." },
                { id: "TUR-001-PITCH-RESV", tier: "T4", desc: "Emergency pitch reserve charge (%)", note: "Backup battery or accumulator reserve guaranteeing fail-safe feathering." }
              ]
            },
            {
              id: "TUR-001-PLC-CONV", tier: "T3", desc: "Power Converter & Grid-Tie PLC", domain: "turbines",
              note: "Regulates active MW, reactive MVAr / STATCOM voltage support, and DC link stability.",
              children: [
                { id: "TUR-001-CNV-DCLK", tier: "T4", desc: "Converter DC link voltage (V)", note: "Monitors power-electronic bus health during gusts and grid faults." },
                { id: "TUR-001-GND-IED", tier: "T4", desc: "Converter ground-fault relay", note: "Trips feeder protection if insulation breaks down." }
              ]
            },
            {
              id: "TUR-001-PLC-YAWN", tier: "T3", desc: "Nacelle Yaw Steering PLC", domain: "turbines",
              note: "Points the nacelle into wind, enforces wake-steering offsets, and unwinds down-tower cables.",
              children: [
                { id: "TUR-001-YAW-AZIM", tier: "T4", desc: "Nacelle yaw azimuth encoder (°)", note: "Compass heading fed to the yaw compass and wake map." },
                { id: "TUR-001-YAW-TWIST", tier: "T4", desc: "Down-tower cable twist counter (turns)", note: "Triggers automatic untwist cycle before cable strain limits." }
              ]
            },
            {
              id: "TUR-001-IO-GENR", tier: "T3", desc: "Generator Winding & Bearing I/O", domain: "turbines",
              note: "Supervises stator RTD temperatures and drive/non-drive end bearing monitors.",
              children: [
                { id: "TUR-001-STAT-RTD", tier: "T4", desc: "Generator stator RTD temp (°C)", note: "Primary thermal limit sensor for generator load capability." }
              ]
            },
            {
              id: "TUR-001-IO-BRAK", tier: "T3", desc: "Rotor Holding Brake & Pin I/O", domain: "turbines",
              note: "Tracks brake pad wear, disc temperature, and lock-pin engagement.",
              children: [
                { id: "TUR-001-BRK-WEAR", tier: "T4", desc: "Holding brake pad wear (%)", note: "Signals scheduled pad replacement ahead of storm season." },
                { id: "TUR-001-BRK-TEMP", tier: "T4", desc: "Holding brake disc temp (°C)", note: "Spikes immediately after aggressive emergency stops." }
              ]
            },
            {
              id: "TUR-001-IO-NENV", tier: "T3", desc: "Nacelle Environment & Door I/O", domain: "turbines",
              note: "Aggregates icing, smoke, humidity, acoustic noise, tower door contacts, and unit LOTO interlock switch.",
              children: [
                { id: "TUR-001-LOTO-SW", tier: "T4", desc: "Unit LOTO isolation switch contact", note: "Verifies physical/logical safety lock engagement." },
                { id: "TUR-001-ROTOR-ACOUST", tier: "T4", desc: "Rotor acoustic noise monitor (dBA)", note: "Supports night low-noise compliance verification." }
              ]
            },
            {
              id: "TUR-001-RTU-CMS", tier: "T3", desc: "Condition Monitoring System RTU", domain: "turbines",
              note: "Dedicated high-frequency vibration and oil-debris early warning unit.",
              children: [
                { id: "TUR-001-CMS-VIB", tier: "T4", desc: "Drivetrain CMS vibration (mm/s)", note: "Catches bearing spalling weeks ahead of catastrophic failure." }
              ]
            }
          ]
        },
        {
          id: "BES-001", tier: "T2", desc: "Battery Energy Storage Yard", domain: "bess",
          note: "Co-located LFP storage bank with BMS, cell racks, bidirectional PCS, and off-gas safety RTU.",
          children: [
            {
              id: "BES-001-PLC-BMS", tier: "T3", desc: "Battery Management System PLC", domain: "bess",
              note: "Calculates state of charge (SoC), pack voltage, and rack safety limits.",
              children: [
                { id: "BES-001-SYS-SOC", tier: "T4", desc: "System state of charge (%)", note: "Available energy percentage for arbitrage or black-start." },
                { id: "BES-001-SYS-VOLT", tier: "T4", desc: "DC battery bus voltage (V)", note: "Monitors stack voltage balance across active racks." }
              ]
            },
            {
              id: "BES-1XX-IO-CELL", tier: "T3", desc: "Per-Rack Cell Monitoring I/O", domain: "bess",
              note: "Monitors container rack temperatures and HVAC cooling performance.",
              children: [
                { id: "BES-001-SYS-TEMP", tier: "T4", desc: "Battery rack temperature (°C)", note: "Hot racks trigger HVAC ramp or protective idle." },
                { id: "BES-001-HVAC-TMP", tier: "T4", desc: "Enclosure HVAC outlet temp (°C)", note: "Confirms cooling loop health under heavy discharge." }
              ]
            },
            {
              id: "BES-001-PLC-PCS", tier: "T3", desc: "Power Conversion System PLC", domain: "bess",
              note: "Controls Auto, Standby Idle, Manual Charge/Discharge, and Islanded Black-Start inverter modes.",
              children: [
                { id: "BES-001-PCS-MW", tier: "T4", desc: "PCS active power flow (MW)", note: "Negative when charging; positive when exporting to grid." }
              ]
            },
            {
              id: "BES-001-RTU-SAFE", tier: "T3", desc: "BESS Safety & Off-Gas RTU", domain: "bess",
              note: "Supervises electrolyte off-gas detection and cabinet tamper contacts.",
              children: [
                { id: "BES-001-OFFGAS-H2", tier: "T4", desc: "Hydrogen (H2) off-gas sensor (ppm)", note: "Early thermal-runaway indicator triggering purge and isolation." },
                { id: "BES-001-OFFGAS-CO", tier: "T4", desc: "Carbon monoxide (CO) off-gas (ppm)", note: "Independent secondary cell-venting detector." }
              ]
            }
          ]
        },
        {
          id: "SUB-001 / FDR-###", tier: "T2", desc: "Main Substation & Collector Feeders", domain: "substation",
          note: "Groups the 138 kV Point of Interconnection (POI), main power transformer, and MV collector feeders FDR-001..FDR-008.",
          children: [
            {
              id: "SUB-001-RTU-XFMR", tier: "T3", desc: "Main Transformer Health RTU", domain: "substation",
              note: "Tracks oil, winding, dissolved gas, and SF6 insulation health.",
              children: [
                { id: "SUB-001-XFMR-OIL", tier: "T4", desc: "Transformer top-oil temp (°C)", note: "Primary thermal rating monitor on the main step-up unit." },
                { id: "SUB-001-XFMR-WDG", tier: "T4", desc: "Transformer winding temp (°C)", note: "Tracks peak conductor heating under full export." },
                { id: "SUB-001-XFMR-DGA", tier: "T4", desc: "Dissolved gas analysis (ppm)", note: "Detects incipient internal arcing or insulation breakdown." },
                { id: "SUB-001-BRK-SF6", tier: "T4", desc: "HV breaker SF6 gas pressure", note: "Loss of SF6 blocks safe breaker switching." }
              ]
            },
            {
              id: "SUB-001-IED-POI", tier: "T3", desc: "138 kV POI Protection IED", domain: "substation",
              note: "High-speed metering and protective relay at the utility grid boundary.",
              children: [
                { id: "SUB-001-POI-MW", tier: "T4", desc: "Net exported active power (MW)", note: "Revenue settlement meter feeding the regional grid." },
                { id: "SUB-001-POI-HZ", tier: "T4", desc: "Grid frequency (Hz)", note: "Nominal 60.00 Hz in North America." },
                { id: "SUB-001-POI-KV", tier: "T4", desc: "POI transmission voltage (kV)", note: "Monitors voltage sags and reactive support need." }
              ]
            },
            {
              id: "FDR-001-IED", tier: "T3", desc: "Feeder Relay (FDR-001 .. FDR-008)", domain: "substation",
              note: "Protects each underground 34.5 kV collector branch independently.",
              children: [
                { id: "FDR-001-PWR", tier: "T4", desc: "Feeder active power (MW)", note: "Sum of turbines reporting along collector branch 001." },
                { id: "FDR-001-CURR", tier: "T4", desc: "Feeder line current (A)", note: "Monitors conductor ampacity and fault surges." }
              ]
            },
            {
              id: "SUB-001-IDS-GW", tier: "T3", desc: "Substation OT-IDS Gateway", domain: "substation",
              note: "Watches control network traffic for unauthorized commands or anomalies.",
              children: [
                { id: "SUB-001-OT-IDS", tier: "T4", desc: "OT network intrusion status", note: "Cross-check against gate PACS logs before assuming attack." }
              ]
            }
          ]
        },
        {
          id: "MET / CLV / AUX", tier: "T2", desc: "Weather Towers, Hazards & Aux Power", domain: "aux",
          note: "Site-wide meteorological masts (MET-001..002), civil hazards (CLV-001), backup diesel (GEN-001), UPS-001, and ATS-001.",
          children: [
            {
              id: "MET-001-RTU", tier: "T3", desc: "Meteorological Mast RTU", domain: "aux",
              note: "Primary site reference wind, LiDAR, smoke, and icing mast.",
              children: [
                { id: "MET-001-ANEM-90", tier: "T4", desc: "90 m hub-height anemometer (m/s)", note: "Reference wind speed driving top-bar telemetry." },
                { id: "MET-001-VANE-90", tier: "T4", desc: "90 m wind direction vane (°)", note: "Feeds fleet yaw orientation and wake cone direction." },
                { id: "MET-001-LIDAR", tier: "T4", desc: "Remote LiDAR inflow scan", note: "Previews approaching gusts and wind shear." },
                { id: "MET-001-SMOKE", tier: "T4", desc: "Ambient wildfire smoke sensor", note: "Prompts nacelle HVAC switch to Smoke Recirc." },
                { id: "MET-001-ICE", tier: "T4", desc: "Atmospheric icing detector", note: "Coordinates anti-icing heaters and exclusion zones." }
              ]
            },
            {
              id: "CLV-001-RTU", tier: "T3", desc: "Civil Site Hazard RTU", domain: "aux",
              note: "Monitors drainage, heavy rain, and pad flooding across access roads.",
              children: [
                { id: "CLV-001-RAIN", tier: "T4", desc: "Site rainfall rate (mm/h)", note: "Displayed in the top-right weather telemetry bar." },
                { id: "CLV-001-FLOOD", tier: "T4", desc: "Road / pad flood level sensor", note: "Flags unsafe truck access after heavy storms." }
              ]
            },
            {
              id: "GEN-001-RTU-AUX", tier: "T3", desc: "Backup Diesel Generator RTU", domain: "aux",
              note: "Supervises black-start diesel fuel level and starting batteries.",
              children: [
                { id: "GEN-001-AUX-DSL", tier: "T4", desc: "Diesel fuel reserve (%)", note: "Critical runtime reserve during extended grid blackouts." },
                { id: "GEN-001-BATT-V", tier: "T4", desc: "Cranking battery voltage (V)", note: "Dead starter batteries prevent remote diesel start." }
              ]
            },
            {
              id: "UPS-001-PLC / ATS-001-PLC", tier: "T3", desc: "Station UPS & Transfer Switch PLCs", domain: "aux",
              note: "Keeps the 480 V auxiliary bus and 125 V DC breaker control power alive.",
              children: [
                { id: "UPS-001-SOC", tier: "T4", desc: "Station UPS battery SoC (%)", note: "Short-term bridge powering relays and SCADA comms." },
                { id: "ATS-001-BUS-V", tier: "T4", desc: "480 V auxiliary bus voltage (V)", note: "Zero volts locks out remote breaker switching." },
                { id: "ATS-001-STATE", tier: "T4", desc: "ATS active source state", note: "Shows Grid, Diesel, UPS, or BESS Black-Start feed." }
              ]
            }
          ]
        },
        {
          id: "FNC / GAT / ADM", tier: "T2", desc: "Physical Security & Access Zones", domain: "security",
          note: "Dedicated PIDS/PACS panels covering perimeter fencing, entry gates, and O&M building security.",
          children: [
            {
              id: "FNC-001-PIDS-PNL", tier: "T3", desc: "Perimeter Intrusion Detection Panel", domain: "security",
              note: "Supervises fence-line sensors and outdoor radar zones around the yard.",
              children: [
                { id: "FNC-001-PIDS", tier: "T4", desc: "Fence vibration / cut contact", note: "Corroborate against active crew visits before calling Police." },
                { id: "FNC-001-RADAR", tier: "T4", desc: "Perimeter ground radar track", note: "Detects unauthorized vehicles or approach after hours." },
                { id: "FNC-001-SEISMIC", tier: "T4", desc: "Buried seismic cable sensor", note: "Early alert along remote rural substation approaches." }
              ]
            },
            {
              id: "GAT-001-PACS-PNL", tier: "T3", desc: "Main Gate Access Control Panel", domain: "security",
              note: "Monitors badge swipes, vehicle barriers, and gate-open contacts.",
              children: [
                { id: "GAT-001-PACS", tier: "T4", desc: "Gate access / forced-open contact", note: "Authorized crew arrivals log here automatically." }
              ]
            },
            {
              id: "ADM-001-PACS-PNL", tier: "T3", desc: "O&M Admin Building Security Panel", domain: "security",
              note: "Protects control-room doors, windows, and server closets.",
              children: [
                { id: "ADM-001-GLASS", tier: "T4", desc: "Glass-break acoustic detector", note: "Indicates forced entry into the O&M building." }
              ]
            }
          ]
        }
      ]
    };

    const expanded = new Set(["WINDPARK-FACILITY", "TUR-001", "TUR-001-IO-DRVT"]);
    let filter = "all";
    let selected = {
      node: TREE.children[0].children[0].children[0],
      path: ["WINDPARK-FACILITY", "TUR-001", "TUR-001-IO-DRVT", "TUR-001-OIL-TEMP"]
    };

    function collectExpandable(node, out) {
      if (node.children && node.children.length) {
        out.push(node.id);
        node.children.forEach(function (c) { collectExpandable(c, out); });
      }
    }

    function renderNode(node, path) {
      const hasKids = node.children && node.children.length > 0;
      const isOpen = hasKids && expanded.has(node.id);
      const isSel = selected && selected.node.id === node.id;
      const tierCls = "ot-tree-tier--" + node.tier.toLowerCase();
      const chev = hasKids ? (isOpen ? "&#9662;" : "&#9656;") : "&middot;";
      const pathStr = path.join("|");
      let html = '<li><button type="button" class="ot-tree-node' + (isSel ? " is-selected" : "") + '"' +
        ' data-node-id="' + esc(node.id) + '" data-node-path="' + esc(pathStr) + '"' +
        (hasKids ? ' aria-expanded="' + (isOpen ? "true" : "false") + '"' : "") + '>' +
        '<span class="ot-tree-chev" aria-hidden="true">' + chev + '</span>' +
        '<span class="ot-tree-tier ' + tierCls + '">' + esc(node.tier) + '</span>' +
        '<span class="ot-tree-id">' + esc(node.id) + '</span>' +
        '<span class="ot-tree-desc">' + esc(node.desc) + '</span>' +
        '</button>';
      if (hasKids && isOpen) {
        let kids = node.children;
        if (node.tier === "T1" && filter !== "all") {
          kids = kids.filter(function (c) { return c.domain === filter; });
        }
        html += '<ul class="ot-tree-branch">' + kids.map(function (c) {
          return renderNode(c, path.concat([c.id]));
        }).join("") + '</ul>';
      }
      html += '</li>';
      return html;
    }

    function findById(node, id) {
      if (node.id === id) { return node; }
      if (node.children) {
        for (let i = 0; i < node.children.length; i++) {
          const hit = findById(node.children[i], id);
          if (hit) { return hit; }
        }
      }
      return null;
    }

    function render() {
      const filters = [
        ["all", "All"],
        ["turbines", "Turbines"],
        ["bess", "BESS"],
        ["substation", "Substation"],
        ["aux", "Weather / Aux"],
        ["security", "Security"]
      ];
      const filterBtns = filters.map(function (f) {
        return '<button type="button" class="sw-btn' + (filter === f[0] ? " sw-btn--active" : "") + '" data-flt="' + f[0] + '">' + f[1] + '</button>';
      }).join("");

      root.innerHTML =
        '<div class="sw-header">' +
          '<span class="sw-try-pill">TRY IT &bull; INTERACTIVE</span><span class="sw-eyebrow">Interactive Explorer // 4-Tier OT Asset-to-Sensor Tree</span>' +
          '<span class="sw-badge sw-badge--info">CLICK TO EXPAND</span>' +
        '</div>' +
        '<div class="sw-body">' +
          '<div class="sw-toolbar" style="justify-content:space-between;">' +
            '<div style="display:flex;flex-wrap:wrap;gap:5px;">' + filterBtns + '</div>' +
            '<div style="display:flex;gap:5px;">' +
              '<button type="button" class="sw-btn" data-act="expand">Expand All</button>' +
              '<button type="button" class="sw-btn" data-act="collapse">Collapse to Tier 2</button>' +
            '</div>' +
          '</div>' +
          '<div class="ot-tree" role="tree" aria-label="WindPark 4-tier OT hierarchy folder tree">' +
            '<ul class="ot-tree-list">' + renderNode(TREE, [TREE.id]) + '</ul>' +
          '</div>' +
          '<div class="ot-tree-inspector">' +
            '<div class="ot-tree-crumb">' + esc(selected.path.join("  >  ")) + '</div>' +
            '<div><strong style="color:#edf2f7;">' + esc(selected.node.tier) + ' &middot; ' + esc(selected.node.desc) + ':</strong> ' + esc(selected.node.note) + '</div>' +
          '</div>' +
        '</div>';

      root.querySelectorAll("[data-flt]").forEach(function (btn) {
        btn.addEventListener("click", function () {
          filter = btn.getAttribute("data-flt");
          expanded.add("WINDPARK-FACILITY");
          if (filter !== "all") {
            TREE.children.forEach(function (c) {
              if (c.domain === filter) { expanded.add(c.id); }
            });
          }
          render();
        });
      });

      root.querySelector('[data-act="expand"]').addEventListener("click", function () {
        const ids = [];
        collectExpandable(TREE, ids);
        ids.forEach(function (id) { expanded.add(id); });
        render();
      });

      root.querySelector('[data-act="collapse"]').addEventListener("click", function () {
        expanded.clear();
        expanded.add("WINDPARK-FACILITY");
        render();
      });

      root.querySelectorAll("[data-node-id]").forEach(function (btn) {
        btn.addEventListener("click", function () {
          const id = btn.getAttribute("data-node-id");
          const path = (btn.getAttribute("data-node-path") || "").split("|").filter(Boolean);
          const node = findById(TREE, id);
          if (!node) { return; }
          if (node.children && node.children.length > 0) {
            if (expanded.has(id) && selected.node.id === id) {
              expanded.delete(id);
            } else {
              expanded.add(id);
            }
          }
          selected = { node: node, path: path };
          render();
        });
      });
    }

    render();
  }

  const WIDGET_REGISTRY = {
    "ot-comms-cascade": mountOtCommsCascade,
    "ot-hierarchy-tree": mountOtHierarchyTree,
    "alarm-annunciator": mountAlarmAnnunciator,
    "loto-sequencer": mountLotoSequencer,
    "power-balance": mountPowerBalance,
    "aux-switchyard": mountAuxSwitchyard,
    "emerg-esd-hold": mountEmergEsdHold,
    "ui-controls-gallery": mountUiControlsGallery
  };

  document.querySelectorAll("[data-widget]").forEach(function (el) {
    const id = el.getAttribute("data-widget");
    if (id && WIDGET_REGISTRY[id]) {
      WIDGET_REGISTRY[id](el);
    }
  });
})();
