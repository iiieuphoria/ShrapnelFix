# ShrapnelFix

For **SPT 5.0.0**. Makes grenade fragments fly at body height instead of mostly over heads or into the floor, so grenades are properly lethal at mid range. Works standalone and with FIKA.

It has two parts:

- **Client plugin (required)** — reshapes how fragments are fired.
- **Server mod (optional, recommended)** — lets fragments get through light armor, and gives every FIKA player the same settings.

## What it changes

Vanilla (`EFT.ExplosionSharedMethods`) does the following:

- It only ever creates **30** fragments, whatever the grenade's `FragmentsCount` says (90 for the F-1, 100 for the VOG-17).
- It sprays them over a whole hemisphere. At 5 m, about two-thirds pass above a standing player's head.
- Fragments start about 10 cm off the floor, so low obstacles block them.
- It aims 0–2 fragments per nearby player at a fixed point 0.8 m above their feet. That point is above a prone body.
- Fragment penetration is only 3–15, so almost any armor stops it. Hits on a plate or helmet just do armor damage.

The client plugin changes that:

| | Vanilla | ShrapnelFix (defaults) |
|---|---|---|
| Fragment origin (ground bursts) | ~10 cm | +0.3 m. Clamped under tables and ceilings, and skipped when the grenade is at someone's feet |
| Random fragments | `min(30, FragmentsCount)`, hemisphere | full `FragmentsCount` (cap 100), 85% inside a −5° to +25° band that follows slopes |
| Aimed fragments | 0–2 at feet + 0.8 m | vanilla shots plus the same share again, aimed along the feet-to-head line |
| Ground detection | Terrain + low-poly colliders only | also bullet-collision layers, so upper floors and catwalks aren't treated as mid-air bursts |
| Mid-air burst above 2 m | plain sphere (75% downward only above 4 m) | 50% of upward fragments mirrored downward |
| Launcher round on a wall or ceiling | sphere, half into the surface | hemisphere facing away from the surface |
| Blast (non-fragment) damage | unchanged | unchanged, including its origin (toggle) |

The server mod adds:

| | Vanilla | ShrapnelFixServer (defaults) |
|---|---|---|
| Fragment penetration | 3–15 | ×2 (6–30): sometimes gets through class 2–3, class 4+ still stops it |
| Fragment damage / armor damage | 25–55 / 32–38 | unchanged (×1) |
| Client settings | each player's own `.cfg` | one shared set from the server, read-only in F12 |

Every fragment is still a normal game shot. Armor, cover penetration, and damage overhauls such as TraumaCore and P.L.A.T.E. apply to them automatically. Landmines, artillery and scripted map explosions are never changed.

## Install

Extract the zip into your SPT folder (the one with `EscapeFromTarkov.exe`). It contains:

- `BepInEx/plugins/ShrapnelFix/ShrapnelFix.dll` — the client plugin
- `BepInEx/plugins/ManagedJson.dll` — a library the client plugin needs (Newtonsoft.Json under another name, because the game has its own copy)
- `SPT_Runtime/user/mods/ShrapnelFixServer/` — the server mod and its `config.json`

You can leave the server mod out. The client then uses its own F12 settings and vanilla fragment stats.

**FIKA:**
- Every machine needs the client plugin: host, headless client (if used) and every player.
- The server mod only needs to be on the machine running the SPT server.
- With the server mod installed, everyone automatically gets the same settings.
- Without it, copy the same `BepInEx/config/com.iieuphoria.shrapnelfix.cfg` to every machine yourself. Otherwise a grenade's lethality depends on who threw it.

## Settings

### Client (F12)

When the server mod is enforcing a setting, it shows as read-only in F12 and its value comes from the server's `config.json`. Performance and Debug settings are always per-machine.

| Section | Setting | Default | Notes |
|---|---|---|---|
| 1. General | Enabled | on | Off = vanilla |
| | Disabled maps | empty | Location ids, comma separated: `factory4_day, factory4_night, bigmap, Woods, Shoreline, Interchange, RezervBase, laboratory, Lighthouse, TarkovStreets, Sandbox, Sandbox_high, Labyrinth` |
| | Include 40mm/30mm launcher rounds | on | |
| | Global lethality multiplier | 1.0 | Scales random fragment count and extra aimed fragments |
| 2. Origin | Origin lift (m) | 0.3 | Ground bursts only |
| | Lift blast origin too | off | On = waist-high cover stops protecting your head |
| | Fix ground detection | on | |
| 3. Spray | Reshape random spray | on | Off = vanilla spray, but with the fixed ground detection |
| | Fragment count scale / Max fragments per explosion | 1.0 / 100 | |
| | Band min / max elevation | −5° / 25° | |
| | Fraction in band | 0.85 | |
| | Align band to slopes | on | Up to 35° |
| | Airburst down bias | 0.5 | Bursts more than 2 m up |
| | Launcher rounds spray away from walls | on | |
| | Speed factor min / max | 0.8 / 1.0 | Vanilla 0.5–0.95 |
| 4. Aimed fragments | Aimed fragment multiplier | 2.0 | 1.0 = vanilla. Max 4 extra per target |
| | Aim along feet-to-head line | on | |
| 5. Performance | Fragments per frame (per explosion / all explosions) | 30 / 90 | |
| | Skip extra fragments for grenades of other players | on | FIKA only, see below |
| 6. Per-grenade multipliers | F-1, RGD-5, M67, RGN, RGO, VOG-17, VOG-25, V40, 40mm VOG-25, VOG-30, M433, 40x46 HE | 1.0 | Modded or unlisted grenades use the global multiplier only |
| 7. Debug | Draw fragment rays / Log explosions and fragment hits | off | |

### Server (`SPT_Runtime/user/mods/ShrapnelFixServer/config.json`)

- **`FragmentStats`** — Damage, Penetration and ArmorDamage multipliers for each of the 5 fragment types. Several grenades share each type, and the file lists which ones. Results are rounded to whole numbers. Set `"Enabled": false` to keep vanilla stats.
- **`ClientSettings`** — the values sent to every client. Delete a line to let players choose that setting themselves, or set `"Enforce": false` to send nothing. The names must match the F12 names exactly; `python tools/check_config_keys.py` checks this.

Restart the SPT server after editing. Clients pick up the change at their next game start.

## How FIKA counts fragment hits

A fragment hit from another human player's grenade is only counted on that player's machine. Everywhere else, the hit just shows a bullet mark and a flinch. "Skip extra fragments for grenades of other players" uses this: on machines where the extra fragments would be visual only, it fires vanilla's fragments instead. That saves CPU, mostly on the host and headless client.

Grenades from bots are always fully simulated, because each player's own machine counts bot hits on that player. In single player the setting has no effect.

## Tuning

- **Start with debug on.** Throw a grenade near bots in a room. Green rays are band fragments, yellow are stray fragments, red are extra aimed fragments. `LogOutput.log` gets one line per explosion and one per fragment body hit.
- **Too lethal:** lower *Aimed fragment multiplier* first (try 1.5), then *Fraction in band* (0.7), or the per-grenade multipliers. Against armored targets, lower the server's Penetration multiplier (1.5).
- **Too weak at range:** raise *Fragment count scale* or the per-grenade multiplier rather than the lift.
- **Low cover:** an origin lift above ~0.4 m starts letting fragments clear knee-high cover. Keep *Lift blast origin too* off unless you want that.
- **TraumaCore:** its fragmentation adds wound damage per fragment hit. If grenades feel like overkill with it, lower the global multiplier to about 0.7.
- **Performance:** each fragment is a full ballistic shot. On weak CPUs, or with many grenade-happy bots, lower *Max fragments per explosion* (60) and *Fragments per frame (all explosions)* (60).

## Known issues

- With "Skip extra fragments for grenades of other players" on, the machines that skip them show fewer fragment marks for grenades of other players. Damage is unaffected.
- Extra aimed fragments fire immediately and ignore the per-frame caps. There are at most 4 per target.
- Multipliers below 1 only reduce the random spray. Aimed fragments never drop below vanilla.
- Debug rays are straight lines to the first surface. Real shots also drop, ricochet and penetrate.
- If a game update renames a patched method, that patch logs an error at startup and switches itself off. The rest keeps working.

## Building

```bash
dotnet build Client -c Release
```

```bash
dotnet build Server -c Release
```

Both need the .NET 10 SDK and the shared `_template-5.0` folder next to this one. Outputs go to `Client/bin/Release/net10.0/ShrapnelFix.dll` and `Server/bin/Release/net10.0/ShrapnelFixServer.dll`.
