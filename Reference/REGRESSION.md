# Regression Unity → Stride

The eight movement and combat probes and the DeterminismProbe against the frozen Unity reference
(`Reference/unity/runs/run1..3`, three runs each): `Tools/Regress.cs` compares numbers (5 mm), `Tools/Verdict.cs` verdicts.

## Result (stage 6, 15.10.2026; still holds)

**94 of 94 verdicts as in Unity** (the 95th has no Unity counterpart); the DeterminismProbe is bit-exact, three runs
of each probe are byte-identical.

| Probe | Cases | within 5 mm | display rounding | only 1 % | over | Note |
|---|---|---|---|---|---|---|
| SlopeJump | 6 | 6 | | | | line-identical |
| Crest | 18 | 17 | | 1 | | crouched 0°: on top at tick 196 instead of 195 |
| Impact | 28 | 24 | 4 | | | half values like 2.875 shown as "2.87" |
| JumpHeight | 18 | 18 | | | | |
| Slide | 41 | 41 | | | | byte-identical |
| Sprint | 111 | 111 | | | | byte-identical |
| Melee | 5 (+1) | 5 | | | | "== Font" missing (HUD) |
| Step | 140 | 129 | | 1 | 2 | see below |

## Remaining deviations

1. **Display rounding:** Mono formats floats to 7 digits first, .NET rounds the exact value (2.87499… → "2.87"; also "-0.00").
2. **Precision:** Unity's editor Mono evaluates expressions in double (`RotationProbe`), the port in float like IL2CPP:
   Crest crouched one tick later (5.034 instead of 5.033 m).
3. **Step, right after a teleport:** feet exactly at y = 0, so whether an overlap reports mere touching is float noise
   (PhysX and Bepu alike); only "+ Steps40 still" ends elsewhere (x −14.1 / z 19.0 instead of −14.0 / 19.3), same verdict.
4. **Step, ground angle in wobble cases:** last displayed digit (2.1 instead of 2.0° at t018), from point 2.

## Bugs found during the regression

| Commit | Bug |
|---|---|
| 43c90b0 | Bepu's compound sweep saw only maxDistance² for maxDistance < 1; fix: path as velocity over T = 1 |
| d586828 | Bepu reports mere touching with noise depth; `Depenetrate` lifted by the skin (threshold 1e-5 m) |
| 3e36f07 | `StaticComponent.Teleport` writes pose − centre of mass back; crouched transforms sat up to 0.45 m high |
| d1999a5 | Single `CapsuleCast` (TryStepUp) counted a start overlap as blocked; Unity ignores colliders it starts in |
| d9d3b23 | Penetration direction pointed to the Bepu side instead of the PhysX side |

World queries against PhysX (`worldquery`, 6,500 per kind): identical hit sets, distances p99 < 5 µm.

## NativeAOT

All builds use **x86-64-v2** (`Directory.Build.props`); JIT matches only with `DOTNET_EnableAVX=0`, then AOT and JIT
are byte-identical on every probe. All peers need the same binary.

## Intended changes since the move (hash chain now `2A9372E2A9BCFFD2`)

| # | Date | Change | Check |
|---|---|---|---|
| 1 | 16.10. | Held space no longer triggers the double jump (Stride's `IsKeyPressed` repeats) | `KeyPresses` |
| 2 | 16.10. | Slide right out of a sprint jump when landing with crouch held | 3 slide cases without Unity |
| 3 | 16.10. | No more stalling when sprinting up stairs (step-up within `stepSettleTicks`) | `stairrun`: 154/2916 → 0 |
| 4 | 20.10. | `Nudge` sweeps instead of pushing bodies through ramps | `rampfoot` crowd: 8/8 → 0 |
| 5 | 20.10. | Crouched at a ramp's side edge no longer sinks (downward push swept) | `rampfoot` 5,940 runs: 286 → 0 |
| 6 | 20.10. | Crouched edges between step height and sphere centre count as walls (no jitter) | `crouchedge`: 20 → 0 |
| 7 | 20.10. | Knockback by damage percent (12 m / 1.2 m at 100 %, speed carry from 10 %) | `knockback` |
| 8 | 20.10. | Hit area of three cylinders following the mushroom figure | MeleeProbe measures on purpose |
| 9 | 20.10. | Third-person camera (mouse wheel), simulation untouched | `thirdperson` |
| 10 | 20.10. | Knockback bounces off walls (40 %, `KnockWallBounce`) | `wallknock` |
| 11 | 20.10. | Capture zone and rounds (`HillMatch`) | `capture` |
| 12 | 20.10. | No static simulation state (several worlds per process) | determinism: two worlds |
| 13 | 20.10. | Same results under glibc 2.35 and 2.43; builds need glibc ≥ 2.43 | `.work/tools/libmcheck` |
| 14 | 20.10. | Snapshot as bytes (`StateCodec`), rollback across joins and leaves | `netstate` |
| 15 | 20.10. | Rollback core: host, prediction, repair | `netplay` (11 peers, lossy net) |
| 16 | 20.10. | Lobby, countdown, 12 spawn points | `capture`, `netplay` |
| 17 | 20.10. | Prediction continues foreign turns for 8 ticks | `netplay` |
| 18 | 20.10. | Real UDP (LiteNetLib), datagrams ≤ 1200 B, input clamping | `netplay`, UDP smoke test |
| 19 | 21.10. | Alone only while capturing; the holder keeps scoring with others inside | `capture` |
| 20 | 03.11. | Dash down (crouch in the air from 1.5 m); state +17 bytes, chain `67AB05EEE3468AFD` (fields only) | `dash`, runs identical |
| 21 | 11.11. | Standing on a block edge slips off once the axis is 0.2 m past (walkable contact > 30°, no ground under the axis within 0.3 m), jump kept; no state field, chain unchanged; StepProbe: 3 edge cases end a few cm apart, verdicts same. Crouched ledge guard 0.5 → 0.3 m (= snap) | `edgeslip` |
| 22 | 13.11. | Double jump also after leaving ground or a ladder without a jump (walked or knocked off, let go): the same double tap within 1 s; state +1 byte (`FellOff`), `StateCodec` v9. Chain `70AFCFC7C1AB4C36` from the window fields only (without them identical, feature off = old chain); verdicts same. Bots keep a double tap back while seen `FellOff` (a missed take-off, else a low lone double jump); 104 seeds each 312/312, means as before (Domus 18.6 s, TheLadder 46.3 s, MountDestiny 89.6 s) | `edgeslip`, `ladder`, `chain` |
| 23 | 13.11. | The two ticks a step-up settles in steer with ground rates (a sprint up a flight met every riser in them, never landed and flew to the top in air control, keys let go or not); `IsOnFeet` for the looks only. No state field; chain `28366336E685DE48`. StepProbe's own `+ Steps` cases climb a tick earlier or later, same heights and ends; verdicts same. Bots 104 seeds each 312/312 (MountDestiny 90.9 s, Domus 17.6 s, TheLadder 42.4 s) | `stairrun`, `step` |
| 24 | 25.11. | Hits knock as if the target had 10 % more (`DamagePercent.KnockOffset`): a fresh body flies like one at 10 %, distance, height and speed share shifted alike; the reference dummy keeps 0, chain unchanged | `modes` (expects the shifted scale), reference probes with offset 0 |
| 25 | 15.12. | A jump that meets a face steeper than the slope limit rises to its top before the steep slide takes over: Unity's 3 m/s downhill floor threw it back down mid-rise (Luca). While rising against such a face the vertical flies as in free air and only the horizontal push into the face goes (`RiseAgainstSteep`); a tick the sweep still laid that push onto the face as height is moved again without it. Held jump, sprint into Ramp55: top 1.506 m vs 1.500 m flat (before 1.63 m taking off early, 0.64–1.09 m thrown back; Luca: no higher than flat). No state field, chain unchanged, verdicts and regress as before. Bots 312/312 MountDestiny 94.7 s (94.4 s without), TheLadder, Domus, Volcano (40 seeds) as without | steep-face jumps logged with `KOTH_POSLOG` |
| 26 | 15.12. | A face too steep to stand on is a wall at its foot (Luca, F8 marks on MountDestiny: the body walked a few mm up it per tick, lost the floor and slid back, or rose 6 cm when the probe read the face and fell back). A grounded tick the sweep lifted along such a face, and a falling one it lifted at all, is moved again without the horizontal push into it, unless the ankle meets a stair's upright riser (in the air too, with #25's rise: sprint jumps onto stair edges lost their speed). TryStepUp takes no ledge in the ground's own plane less than 2 cm above it, and no lip before a sloped steep face (both lifted the body and let it fall back). Chain `2A9372E2A9BCFFD2`. Verdicts 93 same: StepProbe "Ramp55 walk up" stays at the bottom without sliding (intended); Regress 19 over. Bots 312/312 MountDestiny 92.9 s, TheLadder 64.5 s, Domus 104 seeds 18.0 s (before 16.9), duo 24 seeds 172.8 s all on top (before #25: 245.0 s, 2 not) | walk-in lab at the marks (`bots jumplab` with a temporary walk mode), `stairrun`, `step` |
| 27 | 20.12. | Three gameplay/movement updates (Luca): (1) Getting hit mid-dash applies lateral knockback without cancelling the slam or lifting it; `knock` sheds at air acceleration while falling and the slam still strikes on landing. (2) Double jump (`DoubleJumpWindow = 0`) stays open for the entire time in the air (including after sliding off a steep face) rather than closing after 1 s. (3) Walking/sprinting from a walkable slope into a vertical step (Domus circular tiled roof into the stone rim) no longer snags: `StairAhead` and `TryStepUp` follow walkable ankle hits to the riser behind them, and `TryStepUp`'s lip check verifies steep capsule contacts 2 cm above so 90° step corners are not rejected as steep slopes. No state field; chain `F64A9A9916A6A0DD`. Verdicts 93 same, Regress 19 over (unchanged). Bots (12 seeds, 0 not on top): Domus 15.1 s, Pyramid 9.4 s, TheLadder 63.1 s, MountDestiny 91.4 s | `dash`, `edgeslip`, `stairrun`, `step`, Domus & MountDestiny `KOTH_POSLOG` |
| 28 | 22.12. | #27's `StairAhead` rewrite is undone (it counted a walkable or missing hit towards the touched face as a stair, so Luca's MountDestiny marks crept and bobbed again: lab flips/bobs 102/561, 15/58, 10/606 against 73/364, 2/24, 10/30 on 15.12.). The Domus roof-to-rim edge met at an angle (45°, the ankle ray saw only the rising roof, the rim lay beside it) is now `TryStepUp`'s: when the ankle finds no riser it asks the capsule cast for the steep face moved into and measures the step straight towards it, with the same room, ledge and lip checks. A step that can be climbed head-on is then climbed at an angle too. No state field; chain `F64A9A9916A6A0DD` (unchanged). Verdicts 93 same, Regress 19 over. Bots 104 seeds 312/312: MountDestiny 93.4 s (#27 91.7 s), Domus 17.5 s (17.5 s); 12 seeds Pyramid 9.4 s, TheLadder 66.1 s | walk-in lab (`bots jumplab`, temporary walk mode) at the three marks and two Domus rim spots, all probes |
