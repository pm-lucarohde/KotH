# Stride.Voxels (patched)

From `stride3d/stride`, tag `releases/4.4.0` (a0fdf91) plus the voxel changes of `releases/4.4.1` (1be8907; unchanged in 4.4.3),
`sources/engine/Stride.Voxels`, MIT (`LICENSE.md`). Kept in the repo to fix and extend it (Luca's choice), without
`DefaultGraphicsCompositorVoxels.sdgfxcomp` and the strong-name `InternalsVisibleTo`. Every change is marked
`KotH patch` in the code.

## Fixes

- `VoxelVolumeProcessor`: volumes live across frames instead of being recreated each frame (GC spikes every 0.4 s).
- A volume with `Voxelize = false` keeps voxels and passes: no voxel views, culling or shadow views every frame.
- `VoxelMarchSetHemisphere6`: the sixth cone nearly doubled the second; it is `(0, 0.895, 0.445)` now.
- A volume leaving the scene frees its storage's GPU memory (`IVoxelStorage.Release`); on a map change KotH sets
  `ForgetLightmapKey`, so the old lightmap and sun map are no longer read.
- `LightVoxelRenderer`: the shader group pool is cleared instead of reset, and the marcher shaders are built once a
  frame and kept while equal: before, every frame made new groups and every object's effect compared them deep.
- No allocations per frame (24.11.2026): composed key names cached (`VoxelNames`, the sparse storage's sampling
  keys), the voxelising pass and its closures only when a volume voxelises, unchanged layouts skipped.
- Vulkan: typed buffers hold at most 2²⁷ elements. The sparse bake waits with `UnorderedAccessBarrier` (4.4.1)
  between passes that share a UAV.

## Additions

- **Dynamic groups:** with `Voxelize` off, only `DynamicGroups` are voxelised each frame and written back per box
  (`BufferToTextureBox`). KotH no longer uses this; the code stays.
- **Sparse storage** (`VoxelStorageSparse`): the whole 256 m volume at 0.125 m only where something is: 1 m cells as
  8³ bricks (9³ with filter border), a page table, an atlas in three levels and a dense 1 m volume with mips (220,000
  bricks). Baked over several frames, each step until two read-back counts agree within 0.1 % (`BakeVoxels` waits for
  `Baked`). About 1.2 ms more than 0.5 m clipmaps at 1440p (RTX 3070), cone `Steps` 7.
- **Sky through the cones:** `LightVoxel.Sky` and `SkyIntensity`; `MarchSky` returns the bent normal and open share,
  lighting diffuse by the skybox SH and specular by the prefiltered cubemap. Replaces a separate skybox light.
- **Capsules for figures:** `LightVoxel.Occluders`, up to 12 groups of 8 capsules; `CapsuleVisibility` darkens the
  diffuse light (about 0.5 ms with 12 figures in a crowd).
- **Lightmap:** `LightVoxel.LightmapSize` (Mount Destiny 4096): meshes with `TEXCOORD1` (`Tools/maps/MapUV`) get the
  voxel light baked once (stage `LightmapBake`, RGBA16F, dilated); `LightmapRenderFeature` sets `KOTH_LIGHTMAP`, then
  only the capsules are live (map GI ~1.3 → ~0.15 ms). A second target (RG16F) bakes the sun from KotH's static shadow
  map (`ForwardRendererVoxels.SunLightmapKey`).
- **Start log:** `VoxelStorageSparse.Report` (KotH sets it to `StartLog.Mark`) gets each bake step with its frames
  and read-backs; `ForwardRendererVoxels` reports the lightmap's frames.
