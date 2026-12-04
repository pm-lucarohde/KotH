# KotH map kit

Build a KotH map in **Stride Game Studio 4.4** or **Unity** (2022.3 LTS or 6), export it as a map package, play it
and share it on the Steam Workshop. Sky and sun are the game's unless you add a Map sky; per object you choose whether its
shadow is baked or live.
New to it? [GUIDE.pdf](GUIDE.pdf) walks through a first map step by step, with pictures.

## Setup
- **Stride:** Game Studio 4.4.1 and the .NET 11 SDK; open `Stride/KotHMapKit.slnx`.
- **Unity:** open the project `Unity/KotHMapKit` (Built-in pipeline), or add the package `Unity/com.koth.mapkit`
  to your own project (Package Manager → Add package from disk; URP and Built-in materials both work).
- The sample scene `MyMap`: ground, a stepped hill, the zone, four spawns, crates, a pillar, a bush and a pond.
  Unity: **KotH → New map scene** starts an empty one with the parts every map needs.

## Building a map
Add the **KotH map** components:

| Component | On | What it does |
|---|---|---|
| Map info | any object, once | folder name, title, author, description, workshop visibility, change note |
| Map zone | the zone, once | position = centre, scale = size in metres; shape box, cylinder or polygon (corners = child objects in order); rules |
| Map spawn | a figure | a player's feet; face the zone or the object's forward; up to 12 |
| Map object | an object or a group | shadow Baked / Live / Off, collision Mesh / None / InvisibleWall, template |
| Map ladder | an empty at its foot on a wall, forward out of the wall | climbable strip (width, height); the game's ladder model or your own |
| Map trampoline | an empty at its foot on the ground | bounces whoever lands on its top (diameter, height, bounce); the game's model or your own |
| Map lava | the pit, once per pit | position = centre, scale = size, top = surface; burns in waves (damage, wave time, respawn) |
| Map bots | any object, optional | bot tuning by name (see the component's description) |
| Map sky | the directional light, optional | your panorama as sky and light; the sun from the light (direction, colour), its strength, clouds, fog colour |
| Map ignore | helpers | never exported (scale figures; Unity: also EditorOnly and inactive objects) |

- **Templates:** Surface (colour and texture by UVs), Terrain (texture projected from the sides, `TextureScale`
  metres per repeat), Leaves (alpha cut, both sides), Water (the game's waves; players wade in it), Lava (Volcano's
  glowing magma). Colour, texture, glossiness and metalness come from the material; normal maps are not drawn yet.
- **Ladders, trampolines, lava:** with Model off, build the look yourself (a trampoline solid up to its top). Lava
  burns only inside a Map lava; draw its surface with template Lava and, like water, collision None. Bots climb
  ladders and keep off lava.
- **Shadows:** Baked is cheapest (lightmap, static sun shadow). Live costs time each frame (drawn into the moving casters' shadow tiles); use it sparingly.
- **Collision** is the drawn mesh itself. Decoration you walk through: None. Invisible walls: InvisibleWall.
- **Unity terrains** export as one mesh with their first layer's texture; place trees as objects.
- **Stride textures:** untick **Stream** in each texture asset, else the export keeps only the colour.
- **Sky:** an equirectangular panorama (2:1, at most 8192 × 4096), middle = forward (Stride −Z; Unity as
  Skybox/Panoramic shows it). Fog and cloud shade follow its horizon; Clouds off for night or space.
- **Scale:** a player is 1.8 m tall and 0.8 m wide, jumps 1.6 m (double jump +1.1 m). Bots find their own way.
- **Limits:** static geometry only (no scripts, nothing that moves; maps with ladders, trampolines or lava need an
  up-to-date game), at most 256 m on every axis
  (Stride: the red bounds; Unity: select Map info, its box turns red beyond).

## Export and test
- **Stride:** run the game from Game Studio (Windows) or `Stride/export.sh` (Linux, `--show` keeps the window open).
  It exports when the scene shows, the camera's view becomes the preview; fly (right mouse, W A S D), F5 again.
- **Unity:** **KotH → Export map** (Ctrl+Shift+E); the main camera's view becomes the preview, errors and warnings
  go to the Console. Command line: `Unity -batchmode -quit -projectPath P -executeMethod KotH.MapKit.Editor.MapKitMenu.Batch`.
- The package lands in the game's maps folder (`~/.local/share/KotH/maps/NAME`, Windows `%LOCALAPPDATA%\KotH\maps`;
  under Proton the Linux folder). Test it in the game: **Host server**, then in the lobby **Esc → Map**
  (or alone with bots: `KotH --offline --map-file FOLDER`, `KotH.exe` on Windows).

## Upload
- **SteamCMD:** the export writes `NAME.workshop.vdf` beside the folder (visibility, title, description and change
  note from Map info). `steamcmd +login <user> +workshop_build_item <path to NAME.workshop.vdf> +quit`; SteamCMD
  writes the new item id back into the vdf and later exports keep it.
- Hosts pick the map in the lobby (Esc → Map); guests without it download it from the workshop when they join.
