# WindPark Economy Balance Guide

This document locks in WindPark's **BL-108** financial balance model and tuning envelopes so future turbine models, US-state maps, BESS racks (`BL-177`), Admin HQ offices, upgrades, and Contracts stay financially coherent and fun without hundreds of hours of grinding.

All hard bounds below are enforced automatically in CI by `tests/FinancialRebalanceEconomyTests.cs`.

---

## 1. Core Design Goals

- **Realistic Market Mechanics, Playable Career Pacing:** Keep authentic `$/MWh` wholesale/PPA prices, diurnal demand curves, negative overnight pricing, and BESS arbitrage spreads. Target **`~25–45` real play hours** for a full 48-pad Texas buildout and a first new turbine within **`~25–40` simulated days**.
- **Earned Progress, Not Windfalls:** Routine energy sales sustain operations and steady growth; opt-in Contracts accelerate capital expansion (`~20–35%` of career capital).
- **Clear Regional Pressure Gradient:** Starter onshore maps (Texas, Nebraska) flow smoothly with healthy daily margin per MW. Aged legacy maps (California) apply genuine repair-vs-repower pressure because older units sit past their 10-year Federal PTC window and carry higher regional labor multipliers.
- **Pure Cash-Gating:** No loans or bankruptcy states. Routine plant-crew maintenance stays non-blocking at low cash; capital construction, contractor work orders, and new hires require cash on hand.

---

## 2. Canonical Tuning Envelopes

### Turbines (`data/turbines/*.json`)
| Metric | Onshore Band | Offshore Band | Reference Assumptions |
| :--- | :--- | :--- | :--- |
| Build CapEx (`capexUsd / ratedPowerMw`) | `$175,000 – $320,000 / MW` | `$220,000 – $360,000 / MW` | Pre-multiplier base preset cost (live presets sit at `$219k–$230k` onshore, `$269k–$280k` offshore) |
| Base Annual O&M (`baseAnnualOpexUsd / ratedPowerMw`) | `$20,000 – $75,000 / MW-yr` | `$20,000 – $75,000 / MW-yr` | Scaled `0.75 + 0.25 * crewPayrollMultiplier` |
| Single-Turbine Payback (Energy + PTC + REC) | `200 – 420` sim days | `180 – 300` sim days | `0.38` CF @ `$78/MWh` onshore; `0.48` CF @ `$115/MWh` offshore (~60 sim days per new unit on a 6-turbine starter fleet, ~25–40 days with Contracts) |

### Map Multipliers & Starting Cash (`data/maps/*.json`)
- **Bounded CapEx Blend:** `ExpansionPricingPolicy.ComputeTurbineCapexUsd` uses `0.70 * turbineBuildCapexMultiplier + 0.30 * foundationCapexMultiplier` (never raw multiplication) so civil/subsea foundation complexity never explodes nacelle/rotor hardware cost.
- **Starting Cash Sizing:**
  - Starter onshore (TX, NE): `~1.2x` a starter turbine (`$800k–$850k`).
  - Aged legacy pressure (CA): tight runway (`$750k`) paired with half of legacy 1.5 MW units already past `87,600` operating hours.
  - Greenfield (NV): `$6.8M` starting capital funds aux triad (`UPS` + `ATS` + `GEN`) + Substation Tier 1 + 3 starter turbines + 1 BESS rack with comfortable greenfield buildout runway (`>= $500k` CI buffer floor).
  - Offshore (VA): funds early operational buffer and repairs without hitting an insurmountable build wall (`$1.85M`).

### Clean-Energy Incentives
- **Federal Production Tax Credit (PTC):** `$27.50/MWh` on exported clean wind MWh while `turbine.OperatingHours < 87,600.0` (10 years). Repowering resets `OperatingHours` to `0.0` and restores eligibility.
- **State Renewable Energy Certificates (RECs):** `$4.00–$24.00/MWh` per state (`marketProfile.stateRecUsdPerMwh`), paid on all exported clean wind MWh.
- **Negative-Price Interaction:** With active PTC + REC, mild negative spot prices remain net-positive. Only deep negative dips below `-(PTC + REC)` (or post-PTC turbines) create true negative operating margins.

### Plant Workforce Payroll (`CrewExperiencePolicy`)
| Grade | Base Hourly Payroll | Onboarding / Escrow CapEx | Work Speed |
| :--- | :--- | :--- | :--- |
| Wind Technician I | `$45 / hr` | `$15,000` | `0.85x` |
| Wind Technician II | `$65 / hr` | `$25,000` | `1.00x` |
| Wind Technician III | `$90 / hr` | `$42,000` | `1.15x` |
| Sr. Wind Technician | `$120 / hr` | `$68,000` | `1.30x` |

Legacy saves carrying pre-rebalance `$105/$145/$205/$285` hourly wages are rescaled idempotently by `SaveGameMigrator`.

### Contracts, Grants & Awards (`data/contracts/contract-catalog.json`)
- **Active Slots & Anti-Exploit Rules:** Max 3 concurrent active slots; opt-in progress only; 7-day abandon cooldown; minimum `>= 4` commissioned turbines on all `RETROFIT_FLEET_SHARE` grants; `cooldownDays >= 30` on all `REPEATABLE` contracts.
- **Award Calibration:** Hardware retrofit grants reimburse `~60–85%` of typical starter-fleet CapEx (`$15,000 – $250,000` for standard awards and Tier 1; up to `$700,000` for late-game mega-tiers such as `100 GWh` clean energy delivery or 6 capital projects).
- **Ledger Separation:** Contract payouts settle strictly into `ContractAwardsUsd`, never `RevenueUsd`, so `30-Day Positive Revenue Growth` cannot self-trigger from grant payouts.
- **Onshore / Offshore Parity:** Every onshore-only environmental/noise contract must have clean filtering (`access: ONSHORE`) and offshore-applicable counterparts (`access: OFFSHORE` or `ALL`).

### Admin HQ Offices (`data/upgrades/upgrade-catalog.json`)
- **Bounds:** `CapexUsd <= $100,000`, `HourlyOverheadUsd <= $25.00/hr`, and any office generating direct daily revenue (`HQ_VISITORS_CENTER`) must pay back in `<= 150` simulated days.
- **Organic Discovery Rule:** `HQ_GRANTS_MANAGER` (`$25,000` CapEx, `$15/hr` overhead, `+10%` on `GOVERNMENT_GRANT` only) must remain strictly unhinted across all UI, Contracts console text, website pages, and player guides prior to commissioning.

---

## 3. Guardrails for Upcoming BESS Catalog Expansion (`BL-177`)

When adding the 3 player-selectable BESS rack models (`1 MWh` Generac legacy, `4 MWh` Tesla Megapack 2 XL, `8 MWh` Envision Energy), keep total rack CapEx anchored to **`~$55,000–$85,000 / MWh`** with diminishing per-MWh economies of scale (e.g., 1 MWh highest `$/MWh`, 8 MWh lowest `$/MWh`) and scale `ec-bess-rack-cell-refresh` proportionally (~`45–50%` of rack CapEx). Verify that:
1. Typical daily arbitrage spread (`$40–$80/MWh` peak-to-trough) delivers reasonable multi-year/sub-year rack payback without turning a single 8 MWh rack into an instant money printer.
2. Substation tier MWh ceilings (`GetMaxBessCeilingsForTier`) gate high-density 8 MWh racks naturally across Tiers 1–4.
3. Add matching `data/bess/*.json` envelope assertions to `tests/FinancialRebalanceEconomyTests.cs`.

---

## 4. Checklist When Modifying Economic Data

1. Update the paired schema/skill if adding new economic fields, then run `uv run tools/schema-validator/validate.py`.
2. Regenerate map JSON presets via `uv run tools/catalog-generator/generate_presets.py` when editing `docs/catalog/maps/*.md`.
3. Run `dotnet test WindPark.sln -c Release --filter FinancialRebalanceEconomyTests` to verify all envelope, anti-exploit, and TX-vs-CA pressure-gradient assertions pass.
4. Keep `site/guide/workforce-hiring.html`, `site/guide/demand-finance.html`, and `site/glossary.html` aligned with any player-visible number changes, then run `uv run tools/site/check_site_seo.py` and `uv run tools/copy-audit/scan_copy.py`.
