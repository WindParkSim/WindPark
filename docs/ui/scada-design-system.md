# WindPark SCADA Visual Design System (Spec)

WindPark uses a **high-density, non-3D industrial SCADA / control-room aesthetic** designed for Windows 11 desktop clarity, rapid fault triage, and zero visual clutter.

## Core Design Tokens & Semantics
- **Typography:** Clean industrial sans-serif for labels + mandatory **tabular numerals (`tabular-nums`)** for all live telemetry, MW/kW, RPM, temperatures, percentages, and USD ledgers so numbers never jitter during ticks.
- **Themes:** High-contrast **Control-Room Dark** (default) and **High-Contrast Light** (accessibility).
- **Status Color Semantics (Color + Icon + Text — Never Color Alone):**
  - `NOMINAL / RATED_POWER`: Calm industrial green/teal
  - `ADVISORY / DERATED / CURTAILMENT / YAW_UNTWIST`: Amber / muted gold
  - `WARNING / HIGH_WIND_CUT_OUT / LOTO_MAINTENANCE`: High-visibility orange / safety blue-stripe for LOTO
  - `CRITICAL / EMERGENCY / FAULT_TRIP`: Saturated red with priority badge & acknowledgment state
  - `OFFLINE / STANDBY`: Neutral cool slate

## Primary SCADA Views (`src/ui/views/`)
1. **Top Control & Status Bar:** Time/speed (`0x`, `1x`, `2x`, `5x`, `10x`, `30x`), global Plant Posture selector, active weather/hazard badge, POI/PCC live MW export, cash balance, auxiliary/black-start status, and alarm ticker.
2. **Plant Overview & 2D Layout:** Compact KPI tiles + non-3D 2D site schematic displaying dynamic wind direction, wake cones, feeder groupings, and clickable turbine markers.
3. **Turbine Matrix:** Virtualized, filterable status grid (supports 100+ turbines smoothly under fast-forward).
4. **Asset Detail Drawer:** 7 turbine subsystem health panels + quick unit actions (`Derate`, `Spin-Down/Park`, `Yaw Untwist`, `Open Breaker`, `Reboot PLC`, `Fire Suppression`), plus MV collector/substation and BESS (`SoC`/`SoH`/`PCS`) controls.
5. **Operations & Dispatch Console:** Work-order queue (`Planned`, `Scheduled Offline`, `Emergency/Expedited`), LOTO/crane wind gates, fatigue/shift status, specialist hiring, longevity inspections, and EMS/Fire/Police dispatch.
6. **Historian & Financial Ledger:** Throttled time-series charts (wind vs. power, BESS SoC vs. spot price, subsystem trends), 4-way lost-MWh attribution, and revenue vs. OpEx ledger.
7. **Alarms, Modals & Onboarding:** Alarm prioritization/acknowledgment/shelving, simulated event modals, interactive tutorial walkthrough, and contextual SCADA glossary tooltips.
