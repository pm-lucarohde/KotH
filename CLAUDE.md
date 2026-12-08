# CLAUDE.md

KotH: king-of-the-hill game on **Stride 4.4**, **.NET 11** (`global.json`), **Vulkan**, **NativeAOT** (Satori GC, LowLatency), Linux;
from Unity (Git up to `577ed3f`, reference in `Reference/unity/`). Peer-to-peer (one peer hosts). Derivations and history: the memory.

## Conventions

- Everything in the repo is **English** (code, logs, `Display`/`userdoc` texts, docs, commits). Replies to Luca in **German**.
- Code comments **at most 4 lines per block**, XML doc included (`.work/english/cblocks.py` checks). Docs short: README ≤ 50 lines, this file ≤ 100. Ask about architecture instead of assuming; no leftovers unasked.
- Logic as in Unity: no regression, bit-exact determinism. Do not touch `Bildschirmfoto_*.png`, `mono_crash.*`. End game
  processes by PID, never `pkill -f KotH…`. Git: push `origin main` after Luca's approval.

## Build and run

```bash
Tools/publish_aot.sh [linux|server|probes]   # NativeAOT -> Bin/{Linux,Server,Probes}/aot (Luca tests only AOT); windows on request
```

- AOT links in the distrobox `aot`; ILC sometimes crashes, then rerun; always `--no-incremental` (else an old scene
  bundle). After new materials/effects/scenes: `Tools/effects/record.sh`. JIT = AOT only with `DOTNET_EnableAVX=0`. Shipping: `Tools/release.sh` (no `koth.dev`, symbols to `.work/symbols`).
- Client: no arguments = main menu, `--offline` alone; `--host`/`--join ADDRESS[:PORT]`, `--name`, `--port`,
  `--min-players`, `--bots N`, `--mode duo|trio|squad`, `--tutorial` (the course), `--display N`, `--map NAME`, `--map-file DIR`, `--fps N`, `--dlss MODE`. Two clients: `Tools/two_clients.sh`.
- Server: real time, `--seconds N` or `--ticks N` (fast, exact end state), `--rounds N` (outcomes); `--map`, `--bots`, `--mode …`, load test `--bodies N`
  (`--map Test`); network `--host`/`--join`/`--bot` (`NetPlay.cs`). Traces `KOTH_TRACE=BotName`, `KOTH_FALLS=1`.
- Test aids (dev builds only: `koth.dev` beside the exe or `KOTH_DEV=1`; `KotHApp.cs` fields, times from the end of the load screen): `KOTH_SHOT=shot.png` (+ `_SECONDS`, `_YAW`,
  `_AT`, `_THIRD=N` (> 1: metres), `_MOVE`, `_BLASTER`, `_FIRE`, `_VIDEO`, `_CROP=x,y,w,h` (every frame) …), `KOTH_HEADLESS=1`, `KOTH_X11=1` (XWayland, else native Wayland), `KOTH_SIZE`, `KOTH_MUSIC_VOLUME=0` (mute), `KOTH_EFFECTLOG`,
  `KOTH_POSLOG`, `KOTH_SHADOWLOG=1` (tiles); menu shots `KOTH_SHOT_MENU`, `_PAUSE`, `_HUD=banner|xp|xp0|board` (XP card, Tab list), `_CHAT=text`, `_TALK=1`, `_LOAD`, `_INTRO=1` (studio intro and splash, headless too), `_SETTINGS=tab`, `_MENU_PART=n` (Customize tab), `_APPLY=s:x.toml`, `_SOCIAL=board|sample`, `_FIND_DROP=n`, `KOTH_SHOT_TUTORIAL=prompt|yes|bubble:N|station:N|finish`; `KOTH_XP=N` (shows), `KOTH_SHOT_TO_MENU=S` (back to the menu), `KOTH_SKYCHECK=1` (custom sky vs game sky), `KOTH_SHOT_LOOK=hex,..,champignon,glow,stars` (`_ALL=1`: every figure), `KOTH_XP_SOLO=1`; `KOTH_SETTINGS`;
  start log `~/.local/share/KotH/logs` (always), `KOTH_START_AWAY=focus|minimize` (`.work/startup/real.sh`); `KOTH_FRAMELOG=f`
  (+`_SECONDS`, `KOTH_VKTIMES=1`; `f.gc` per collection, `KOTH_GCLATENCY`), `KOTH_GPULOG`, `KOTH_SHOT_PILOT=1` (bot pilot, `.work/perf/round.sh`); voice `KOTH_VOICE_LOOPBACK=m` (+`_HOLD=1`); still shots `KOTH_SHOT_STILL=1`, `KOTH_HIDE`, `KOTH_MAPCULL`;
  pipelines `KOTH_PIPELINE_SALT=n` (all cold, as a new build), `KOTH_PIPELINEWARM=0`; Windows `KOTH_MAILBOX=1`, `.work/perf/round.ps1` (`-Present`).

## Tests: probes and regression
No unit tests; probes against the frozen Unity reference, exit 0 = passed (known fails: `netstate` since 5c95973, `rotation` ≤ 3 ULP; log only, judged by Verdict/Regress: `step`, `crest`, `slopejump`, `impact`, `melee`).

```bash
Bin/Probes/aot/KotH.Probes <worldquery|rotation|slopejump|crest|impact|jumpheight|slide|sprint|melee|blaster|dash|step|
  determinism|clock|stairrun|rampfoot|crouchedge|edgeslip|ladder|knockback|thirdperson|wallknock|capture|chain|netstate|netplay|hostile|custommap|progress|tutorial|bots>
Bin/Probes/aot/KotH.Probes determinism hashes   # hash chain 28366336E685DE48
Bin/Probes/aot/KotH.Probes bots climb 12        # MountDestiny, mean ≤ 140 s; also bots stats 12, bots jumplab, bots duel 600 (fixed holder)
.work/tools/climb_many.sh DIR 8 13 && dotnet run .work/tools/climb_many.cs -- DIR   # 104 seeds, each bot
.work/tools/stride_runs.sh 3; R=Reference/unity/runs; .work/perf/zero.sh   # zero.sh: rounds + menu allocate 0 B
dotnet run Tools/Verdict.cs -- $R/run1,$R/run2,$R/run3 .work/regress/run1   # verdicts (95, 94 the same)
dotnet run Tools/Regress.cs -- $R/run1,$R/run2,$R/run3 .work/regress/run1   # numbers within 5 mm / 1 %
```
- Deviations and intended changes: `Reference/REGRESSION.md`. Regression only if the measuring path is touched; bots
  ≥ 100 runs; runs ≤ 15 min. `.work/` holds tools and measurements (`/tmp` is volatile).
- Bot traces: `KOTH_BOTTRACE=tick` (`_BOT=n`), `KOTH_HOPLOG=n`, `KOTH_BOTPATH=file`, `KOTH_CLIMB_FIRST=k`, `KOTH_CLIMB_TEAM=2|3|4` (+`KOTH_CLIMB_SECONDS=1200`), `_PEACE=1`; `bots rounds N` (`KOTH_ROUNDS_MAP`, `_MODE`, `_BOTS`, `_TRACE=k`: balance, natural view and keys).

## Architecture

**KotH.Shared** (the whole simulation, no graphics), **KotH.Game** (client, `MainScene`, visible prefabs), **KotH.Linux**
(exe), **KotH.Server** (`HeadlessWorld`, 40 Hz), **KotH.Probes** (`Harness/`, `Ref` = Unity), **ThirdParty** (READMEs; Stride patched: `StridePatched`).

### Simulation
- `SimulationSystem` is the only clock: contacts → `Motor.Simulate` → `SeparateBodies` → `TieTeams` → `Publish` → `SyncHull` →
  combat → `HillMatch`. `Capture`/`Restore`/`Resimulate` (`WorldSnapshot`); no static state; client ticks in Draw (`SimulationJob`).
- `MotorState` holds **every** motor field (`Pack = 1`); `DeterminismProbe` checks bit-exactly with mutation tests.
- `TickClock` = Unity's player loop (`dt = 0.025f`); visuals interpolate, never feed back. Never read `TransformComponent`.
- `UMath` computes Unity's formulas operation by operation (never Stride's helpers); Sin/Cos/Atan2/Acos only via
  `DetMath` (`BannedSymbols.txt`). `WorldQueries`: Bepu with PhysX semantics; body hulls on layer 6 (`Hittable`).
- Jams: `PlayerMotor.EscapeJam` (up and aside, path clear by ray); never in probes, no state field.
- Coordinates: Stride −Z forward; Unity → Stride `z → −z`, yaw → −yaw, quaternion `(x,y,z,w) → (−x,−y,z,w)`.

### Network
- Rollback in a star: `HostSession` confirms ticks (inputs, joins, leaves), checksums every 40 ticks, state on desync;
  `PeerSession` (host too, `LocalTransport`) predicts, rolls back (ring 128, ≤ 15 ticks). `StateCodec` v4, `NetId` ≥ 4,
  same `BuildId` (MVID, instruction set, assets). `GameRoot` = `INetWorld`; wins only confirmed; never smooth corrections.
- Steam (app 480, `KotH.Game/Steam`; shots with `KOTH_STEAM=1`): the lobby's "host" hosts, a gone or slow one hands over
  (`HostChange.cs`, probe `migrate`); private rounds `PasswordKey` (probe `password`). Chat (T), push-to-talk voice
  (Opus, full ≤ 4 m, silent ≥ 30 m), Esc Players mutes: member to member (`SteamMesh`, `Comms`, `VoiceChat`).
  Else UDP (LiteNetLib 2.1.4, `--host`/`--join`, server), encrypted, key pinned by invite `koth://…&key=` (probe `secure`).

### Round (`KotH.Shared/Match`)
- `HillMatch`: 3 s alone takes the zone, holder scores inside; phases `Running`/`Over` (+ `Waiting`/`Countdown` net).
  Net `MatchStage`: lobby on MountDestiny, host picks the map (Esc), countdown end restarts there, round end back.
  Respawn below `RespawnBelow` (percent, points, shots stay), spawn ring round the zone (`MatchState.Seed`), lobby on markers.
- Teams (`MatchMode` duo/trio/squad): `Team` ids at round start (wishes: invite, `SteamParty`), most inside take, row chain. `mighty`: `ModeRules` → `MotorTuning`; `free` ("1, 2, 3, Free", 5–16): `HillMatch.Free.cs`, roles in `BodyState` (probe `modes`).

### Maps and assets
- **Game Studio is the source of all assets** (YAML editable; Proton: CRLF, `.nuget` a symlink, never replace files there); `GraphicsCompositor` without `Archetype`.
- Per map `Maps/NAME`: `NAMECollision` (Shared: collision, markers, zone, bots; no models) and `NAMEVisual` (Game), root
  assets; `Hosting/Maps.cs` (`All` = host's choice). Map change in-process (`GameRoot.UnloadMap`); menu always MountDestiny.
- Probes load `Test`, except `bots climb`/`jumplab`. **MountDestiny** (123 m): `Tools/maps/Mountain.cs` → `MapUV`;
  textures `Textures.cs`, sky `Sky.cs`, clouds `Clouds.cs`; grass `GrassField`, shells `ShellField`. View ≤ 20 km. **Domus** (Shotbow's Minecraft map "Atrium" in Roman dress, with permission): `Domus.cs` (round arena from `ArenaShapes.cs`, `Arena.Hull` = collision only) → `MapUV --map Domus`; `.sdm3d` slots in glb order. **Volcano**: `Mountain.cs --map Volcano` (crater, ring zone `Hole`, `MagmaPool` waves, palms). **TheLadder** (KRMisha/Invensations' Minecraft tower, with permission): `Ladder.cs` (painted marble, collision in 4 m cubes), `Ladder`/`BouncePad` entities → `PlayerMotor` climbing and trampolines, probe `ladder map`. **Pyramid** (Minecraft KotH schematic, with permission): `Pyramid.cs` (Maya step pyramid, shrine spawns, pond with wading effects), far forest as billboards (`Impostors.cs`, `TreeBillboard.sdsl`).
- Custom maps: `KotH.MapFormat` (map.toml, map.glb, KTRN collision.bin), id `local:|ws:NAME@HASH`, `MapLibrary`; objects `[[ladder]]`/`[[trampoline]]`/`[[lava]]` (format 2; `MapProps` models, `LavaArea` on the zone, water → `GroundSurface.FromWater`); kit `MapKit/` (Stride: `export.sh`, textures not streamable; Unity 2022.3/6 package `com.koth.mapkit`, box `unity`, `sync.sh` after MapFormat changes); workshop `SteamUgc` (makers upload with SteamCMD, guests download on join).

### Client
- HUD `HudRenderer` (SpriteBatch) with Avalonia parts (`HillBoard`→`HudView`, `LoadView`) via `MenuOverlay`; main menu
  `KotH.Game/Menu` (map behind at 30 fps), Esc `PauseMenu`; `KotH.Game/Settings` (TOML, `QualityLevels`: High = assets).
  Levels (`Match/Progress.cs`, `ProgressKeeper`): Steam rounds with a person; boards "KotH XP"/"KotH Wins" (`SteamStats`); maps unlock by level (`Levels.MapLevel`).
- Texts `Localization/Loc` (`Strings/<lang>.txt` key=value, 17 languages, `en` base; new text → every file); gamepad `Gamepad/Pad` (SDL), menus by focus `PadMenuNav` (`KOTH_PAD=namepart`, `_STYLE=ps`, `_TRACE=1`; virtual pad in-game `KOTH_FAKEPAD="steps"`, Windows `.work/pad/menu.ps1`).
- Start: the studio intro (`StudioIntro`, Stride.Video; `Tools/intro/build.sh`), then Stride's splash (`StartSplash`, menu map loads behind it); Esc skips each.
- `MusicPlayer`, `SoundEffects` (sounds relative to the camera). Light: VXGI with a 4096² lightmap, static sun map,
  a shadow tile per moving caster (`SunShadowMapRenderer`, `FigureShadowMasks`); fog, clouds `AtmosphereEffects` before FXAA/DLSS; map clusters `MapCulling`.

### Bots (`KotH.Shared/Bots`) and figure
- **Only the host computes them, deterministically:** `BotDirector` decides tick t from the final state at t − 8;
  no bot state in the snapshot; in the client on its own thread. Read only snapshot states (teams: the lead's memory via `Peer`), no `System.Random`.
- `ClimbGrid` (0.5 m columns, floors, moves in seconds; missed jumps dearer: `Resources/Maps/*Jumps.txt`, `Tools/bots/learn_jumps.sh MAP`),
  RTAA*, `JumpPilot` flies every jump in the motor model first (no jitter, Luca), `BotBrain` utility AI with `ManeuverWfc`. Status: 312/312 on top, mean 90 s; duo 72/72 (≤ 470 s); TheLadder 312/312, 45 s; Volcano 152 s.
- Figure (visuals only): `Mushroom.glb` (20 clips, `.work/rig/build.sh`), `Champignon.glb` (own cap, `.work/champignon/build_cap.py`);
  the game moves `Mouth`, `Leaf.*`, lids, `Look`, `Recoil`, `*ArmSwing.R`: **clips have no channels for them.** Cane/`Blaster` on `Grip.R`.
