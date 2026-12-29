# Pipes of the outdoor units (`HVACREFRIG`, `HVACDRAIN`)

User request and approval 29/12: both commands must size the refrigerant and the drain pipes that connect to outdoor units.

## 1. Before

- An end on `ODU-n HP` has no kW in its name: no capacity is read, the index list stops at 250 (28 kW) and Apply is blocked.
- A root at the outdoor unit does not read its HP (automatic from the indoor total).
- The joint of two modules (above 24 HP) is treated as a refnet.
- `HVACDRAIN`: kW typed by hand, one unit is always D27.
- `OU-NIV n kW` / `OU-HP n kW` (local) are read by their kW as VRV indoor units.

## 2. Approved behaviour

**P1 Reading.** An end (or the root) on an outdoor unit block takes its HP: the module HP of `HVACAI_ODU` xdata, else the block name
`ODU-n HP` (`OduPlanner.TryParseHp`). It wins over labels and saved indoor capacities. The dialog names it as an outdoor unit and the HP can
be edited there.

**P2 `HVACREFRIG`.**
- A pipe with only outdoor units on one side is sized by the sum of their HP with `VrvTables.MainByHp` (module to kit: the module's HP;
  between kits: the sum upstream; to the first refnet: the system). The indoor side keeps its rules, and is capped by the main pipe.
- With outdoor units read, the "Auto" HP is their sum (a HP chosen in the header still wins for the main pipe and the ratio).
- A joint with outdoor units on the outdoor side gets no refnet; the kit is named like the refnet kits (dialog and command line):
  `BHFQ22P1007` for 2 modules, `BHFQ22P1517` for 3.
- Lines of several outdoor units that are not joined to the picked root (a roof plan: outdoor units on one side, one free end to the shaft)
  are sized in the same run.
- Local outdoor units (`OU-NIV`, `OU-HP`, `OU-n BTUH`): a warning only; their sizes wait for the maker's table from the user.

**P3 `HVACDRAIN`.**
- Outdoor unit: kW equivalent = HP x 2.64, so the default factor gives 6 L/h per HP. ASSUMPTION: Daikin gives no drain flow for outdoor
  units. The smallest pipe is D34, above that the table (1/100, default factor: D34 to 14 HP, D48 for 16-28 HP).
- One indoor unit of 22.4 or 28 kW: D34 instead of D27 (51-64 L/h; Daikin allows 50 L/h for VP25 at 1/100). Smaller units keep D27.

**P4 Checks.** Core tests, new scripted scenarios on both CADs, the old scenarios of both commands, both builds.

## 3. Sources

- Outdoor pipe sizes and kits: Daikin RXMLQ-T / RXYLQ-T manual 4P543426-1D (8 HP 19.1/9.5, 10 HP 22.2/9.5, 12-16 HP 28.6/12.7, 18-22 HP
  28.6/15.9, 24 HP 34.9/15.9, 26-34 HP 34.9/19.1, 36-42 HP 41.3/19.1): equal to `VrvTables.MainByHp`; above 42 HP not confirmed.
- Pipes between kits by the total upstream, module to kit by the module: Daikin REYQ-P manual 3P201178-4B.
- Drain flows at 1/100: VP25 50, VP30 88, VP40 175, VP50 334 L/h (Daikin VRV II manual, read through a search extract).

## 4. Progress

- 29/12: plan approved (all three proposals).
