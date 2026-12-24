## 🔗 Active Planned Synergy Clusters

*(Hard prerequisites appear in `Flags / Deps` below; completed waves and 76 archived milestones live in [`docs/BACKLOG_ARCHIVE.md`](docs/BACKLOG_ARCHIVE.md).)*

- **Foundational Architecture Refactor (Execute First):** `BL-135` (Phase 1 Sensor Descriptors -> Phase 2 Compile-Time `*InternalState` Firewall -> Phase 3 Canonical Sub-Records & Lockout Bitmask) is a prerequisite ahead of Sensors/Dashboards (`BL-094` → `BL-099`), Aux Power/Blackout (`BL-120`, `BL-127`, `BL-133`), and Yaw/Bearings/Burnout (`BL-134`, `BL-111`, `BL-112`, `BL-114`).
- **Workforce, Maintenance & Turbine Wear:** `BL-135` → `BL-134` (Realistic Yaw Slew & Alignment) → `BL-111` (Yaw Brake/Motor, after `BL-110`) · `BL-110` (Crew Experience & Recruitment) ↔ `BL-112` (Hidden Burnout) ↔ `BL-114` (Turbine Bearings); `BL-108` (Economy/Contracts) shares payroll/OpEx tuning.
- **Blackout, Switchyard & Diesel Aux:** `BL-107` (HV Breaker Timing/Surge) ↔ `BL-109` (Sequential Ramp-In Review) · `BL-135` → `BL-120` (`UPS-001` Breaker & LOTO) ↔ `BL-127` (Zero-Crew `AUX-403` Dark-Blackout Recovery) ↔ `BL-133` (Buildable `UPS-001`/`ATS-001`/`GEN-001`, Sensor-Verified Control Power & 3-Mode Controls).
- **Alarms, Sensors & Dashboards:** `BL-115` (Sensor Matrix Cascading Filters & `GEN-001` Parity) → `BL-116` (Diesel Sensors) · `BL-093` (Alarm Cards Mock-up) + `BL-135` → `BL-094` (`SensorDetailWindow`) → `BL-099` (Custom Dashboards) + `BL-098` (`TurbineDetailWindow` Tabs).
- **UI Walkthrough, Help & Catalog Parity:** `BL-090` (Tooltip Revisit) · `BL-083` (`HOLD`: Help Hub — keep XAML `x:Name` & `UiWalkthroughCatalog` parity); `BL-088` (Event/Wrench Catalog Audit).
