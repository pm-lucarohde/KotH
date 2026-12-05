#!/usr/bin/env -S dotnet run
// The tutorial's course: a dark grey catwalk along -Z as wide as its obstacles (red as Json's cap), one station per
// technique, a parkour on time to a zone. Writes the Game Studio prefabs TutorialCollision (KotH.Shared: boxes, markers,
// gates, targets, the zone) and TutorialVisual (KotH.Game: boxes, discs, light); ids hashed from names (reruns stable).
//   dotnet run Tools/maps/Tutorial.cs        Measures: KotH.Probes tutorial
using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Runtime.CompilerServices;
using System.Security.Cryptography;
using System.Text;

string root = Path.GetFullPath(Path.Combine(Here(), "../.."));
string FloorCube = Id("model/FloorCube"), ObstacleCube = Id("model/ObstacleCube"), TargetRed = Id("model/TargetRed"), TargetWhite = Id("model/TargetWhite");
var boxes = new List<Box>();
var markers = new List<(string Name, double X, double Y, double Z, double Yaw, (double X, double Y, double Z) Size)>();
var discs = new List<(string Name, double X, double Y, double Z)>();

const double Width = 3.0, Wide = 3.0, Shut = 4.6, Low = 1.1;
// Added to every z from the view's station on (it came later, 10 m long).
double Z0 = 0;
// The catwalk from z0 to z1 (z1 further on), its top at y.
void Walk(string name, double z0, double z1, double width = Width, double y = 0)
    => boxes.Add(new Box(name, 0, y - 0.5, (z0 + z1) / 2 + Z0, width, 1, Math.Abs(z1 - z0), "Floor", true));
void Block(string name, double z, double depth, double bottom, double top, double width = Wide, string look = "Floor", double x = 0)
    => boxes.Add(new Box(name, x, (bottom + top) / 2, z + Z0, width, top - bottom, depth, look, true));
void Mark(string name, double x, double y, double z, double sx = 0, double sy = 0, double sz = 0)
    => markers.Add((name, x, y, z + Z0, 0, (sx, sy, sz)));
// A checkpoint: where a fall in station i puts the body back, and where station i begins.
void Checkpoint(int i, double z) => Mark("Checkpoint" + i, 0, 0.9, z);
// A target facing back along the course, on a post down to the void; its collider carries DamagePercent.
void Target(string name, double x, double y, double z)
{
    boxes.Add(new Box(name, x, y, z + Z0, 1.3, 1.3, 0.2, "Target", true, Hittable: true));
    boxes.Add(new Box(name + "Post", x, (y - 0.65 - 8) / 2, z + Z0 - 0.25, 0.25, y - 0.65 + 8, 0.25, "Rock", false));
    discs.Add((name, x, y, z + Z0 + 0.11));
}
// A gate across the catwalk, opened by its station (TutorialCourse takes the collider out).
void Gate(string name, double z, double height = Shut) => boxes.Add(new Box(name, 0, height / 2, z + Z0, Wide + 0.4, height, 0.5, "Gate", true));

// 0 Walk: start on a wider deck.
Mark("PlayerSpawn", 0, 0.9, -2);
Checkpoint(0, -2);
Walk("Start", 2, -6, 4);
Walk("Walk0", -6, -14);
// 1 View: the third-person view tried once (mouse wheel or the pad's view button) opens the gate.
Checkpoint(1, -14);
Walk("WalkView", -14, -24);
Gate("Gate1", -21);
Z0 = -10;
// 2 Jump: a block 1 m high.
Checkpoint(2, -14);
Walk("Walk1", -14, -28);
Block("JumpBlock", -20, 1.0, 0, 1.0, Wide, "Obstacle");
// 3 Spore jump: a wall 2.4 m high (one jump reaches 1.6 m and a step 0.45 m).
Checkpoint(3, -28);
Walk("Walk2", -28, -42);
Block("SporeWall", -35, 1.5, 0, 2.4, Wide, "Obstacle");
// 4 Crouch: a slab 1.1 m up, shut above.
Checkpoint(4, -42);
Walk("Walk3", -42, -58);
Block("CrouchSlab", -50, 4, Low, Shut, Wide, "Obstacle");
// 5 Slide: a run-up, a low roof from 1.5 m before a 1.4 m gap, the deck beyond 0.8 m lower, two steps up.
// A slide carries over the edge (about 4 m from sprint speed); crouch walking stops at it (ledge guard).
Checkpoint(5, -58);
Walk("Walk4", -58, -73.5);
Block("SlideRoof", -74.5, 5, Low, Shut, Wide, "Obstacle");
Walk("SlideDeck", -74.9, -79, Width, -0.8);
Block("SlideStep0", -79.3, 0.6, -1, -0.4, Width);
// 6 Cane: a wider deck, a dummy at 60 % (only the cane hits it), a gate it opens.
Walk("Walk5a", -79.6, -86);
Checkpoint(6, -82);
Walk("CaneDeck", -86, -96, 5);
Mark("Dummy6_0", 0, 0.9, -91);
Walk("Walk5b", -96, -104);
Gate("Gate6", -98);
// 7 Blaster: three targets beside and above the catwalk, a gate at the end.
Checkpoint(7, -104);
Walk("BlasterDeck", -104, -110, 3.5);
Walk("Walk6", -110, -134);
Target("Target7_0", -4, 3, -116);
Target("Target7_1", 5, 4.5, -122);
Target("Target7_2", -3.5, 6, -128);
Gate("Gate7", -132);
// 8 Dash: stairs to a ledge 2.4 m up, three dummies on the deck below (only a dash hits them), a gate after it.
Checkpoint(8, -134);
Walk("Walk7", -134, -136);
for (int s = 0; s < 6; s++)
    Block("Stair" + s, -136.3 - 0.6 * s, 0.6, -1, 0.4 * (s + 1), Width);
Block("Ledge", -140.8, 2.4, -1, 2.4, Width);
Walk("DashDeck", -142, -151, 6);
Mark("Dummy8_0", -1.2, 0.9, -144.5);
Mark("Dummy8_1", 1.2, 0.9, -144.5);
Mark("Dummy8_2", 0, 0.9, -146);
Walk("Walk7b", -151, -160);
Gate("Gate8", -153);
// 9 Parkour on time: every technique once, then the zone taken alone (3 s), the countdown from the arch on.
// The zone's two dummies stand in it (Luca): it counts once a dash has thrown them out.
Checkpoint(9, -156);
Mark("ParkourStart", 0, 0, -158);
Block("ArchLeft", -158, 0.6, 0, 3.6, 0.5, "Rock", -1.6);
Block("ArchRight", -158, 0.6, 0, 3.6, 0.5, "Rock", 1.6);
Block("ArchTop", -158, 0.6, 3.6, 4.1, 3.7, "Rock");
Walk("Walk8a", -160, -188.5);
Block("ParkourJump", -164, 1.0, 0, 1.0, Wide, "Obstacle");
Block("ParkourWall", -171, 1.0, 0, 2.4, Wide, "Obstacle");
Block("ParkourSlab", -179.5, 3, Low, Shut, Wide, "Obstacle");
Block("ParkourRoof", -189.5, 5, Low, Shut, Wide, "Obstacle");
Walk("ParkourDeck", -189.9, -194, Width, -0.8);
Block("ParkourStep0", -194.3, 0.6, -1, -0.4, Width);
Walk("ParkourStep1", -194.6, -196);
Walk("Bridge", -196, -206, 1.2);
Mark("Dummy9_0", 0, 0.9, -201);
Walk("Walk8b", -206, -216);
Target("Target9_0", -4, 3, -208);
Target("Target9_1", 4, 3.5, -210);
Gate("Gate9", -213);
Block("FinalWall", -216.75, 1.5, -1, 2.4, Width, "Obstacle");
Block("FinalLedge", -218.5, 2, -1, 2.4, Width);
Walk("FinalDeck", -219.5, -234, 5);
Mark("Dummy9_1", -1.2, 0.9, -223);
Mark("Dummy9_2", 1.2, 0.9, -223);
double ZoneZ = -223 + Z0;

WriteAssets();
WriteCollision();
WriteVisual();
Console.WriteLine($"{boxes.Count} boxes, {markers.Count} markers, {discs.Count} targets");

// ---- the prefabs ----

// The course's own materials and models: the floor, the obstacles, the targets' red and white (green once hit).
void WriteAssets()
{
    string dir = "KotH.Game/Assets/Tutorial/";
    Material("Floor", (0.4, 0.41, 0.43), 0.2, 0);
    // Json's cap as painted (FigureLook: 0xAD1815), a little lighter for the open sky.
    Material("Obstacle", (0.74, 0.1, 0.08), 0.3, 0);
    Material("TargetRed", (0.8, 0.1, 0.08), 0.3, 0);
    Material("TargetWhite", (0.95, 0.93, 0.88), 0.3, 0);
    Material("TargetHit", (0.25, 0.75, 0.2), 0.3, 0);
    foreach ((string name, string id) in new[] { ("Floor", FloorCube), ("Obstacle", ObstacleCube) })
        Write(dir + $"Models/{name}Cube.sdpromodel", $$"""
            !ProceduralModelAsset
            Id: {{id}}
            SerializedVersion: {Stride: 2.0.0.0}
            Tags: []
            Type: !CubeProceduralModel
                Size: {{Vec(1, 1, 1)}}
                Scale: {{Vec(1, 1, 1)}}
                UvScale: {X: 1.0, Y: 1.0}
                LocalOffset: {{Vec(0, 0, 0)}}
                NumberOfTextureCoordinates: 10
                MaterialInstance:
                    Material: {{Id("asset/" + name)}}:Tutorial/Materials/{{name}}

            """);
    foreach ((string name, string id) in new[] { ("TargetRed", TargetRed), ("TargetWhite", TargetWhite) })
        Write(dir + $"Models/{name}.sdpromodel", $$"""
            !ProceduralModelAsset
            Id: {{id}}
            SerializedVersion: {Stride: 2.0.0.0}
            Tags: []
            Type: !CylinderProceduralModel
                Height: 1.0
                Radius: 0.5
                Tessellation: 40
                Scale: {{Vec(1, 1, 1)}}
                UvScale: {X: 1.0, Y: 1.0}
                LocalOffset: {{Vec(0, 0, 0)}}
                NumberOfTextureCoordinates: 10
                MaterialInstance:
                    Material: {{Id("asset/" + name)}}:Tutorial/Materials/{{name}}

            """);

    void Material(string name, (double R, double G, double B) c, double gloss, double metal)
        => Write(dir + $"Materials/{name}.sdmat", $$"""
            !MaterialAsset
            Id: {{Id("asset/" + name)}}
            SerializedVersion: {Stride: 2.0.0.0}
            Tags: []
            Attributes:
                MicroSurface: !MaterialGlossinessMapFeature
                    GlossinessMap: !ComputeFloat
                        Value: {{F(gloss)}}
                Diffuse: !MaterialDiffuseMapFeature
                    DiffuseMap: !ComputeColor
                        Value: {R: {{F(c.R)}}, G: {{F(c.G)}}, B: {{F(c.B)}}, A: 1.0}
                DiffuseModel: !MaterialDiffuseLambertModelFeature {}
                Specular: !MaterialMetalnessMapFeature
                    MetalnessMap: !ComputeFloat
                        Value: {{F(metal)}}
                SpecularModel: !MaterialSpecularMicrofacetModelFeature
                    Fresnel: !MaterialSpecularMicrofacetFresnelSchlick {}
                    Visibility: !MaterialSpecularMicrofacetVisibilitySmithSchlickGGX {}
                    NormalDistribution: !MaterialSpecularMicrofacetNormalDistributionGGX {}
                    Environment: !MaterialSpecularMicrofacetEnvironmentGGXLUT {}
                Overrides:
                    UVScale: {X: 1.0, Y: 1.0}
            Layers: {}

            """);

    void Write(string path, string text)
    {
        string full = Path.Combine(root, path);
        Directory.CreateDirectory(Path.GetDirectoryName(full));
        File.WriteAllText(full, text);
    }
}

void WriteCollision()
{
    var parts = new StringBuilder();
    var roots = new List<string>();
    foreach (Box b in boxes)
    {
        if (!b.Solid)
            continue;
        string id = Id("c/" + b.Name);
        roots.Add(id);
        parts.Append(EntityHead(id, b.Name, "c/" + b.Name, b.X, b.Y, b.Z, 0, (1, 1, 1)));
        string body = Id("c/" + b.Name + "/static");
        parts.Append($$"""
                    {{Key("c/" + b.Name + "/s")}}: !Stride.BepuPhysics.StaticComponent,Stride.BepuPhysics
                        Id: {{body}}
                        Collider: !Stride.BepuPhysics.Definitions.Colliders.CompoundCollider,Stride.BepuPhysics
                            Colliders:
                                {{Key("c/" + b.Name + "/box")}}: !Stride.BepuPhysics.Definitions.Colliders.BoxCollider,Stride.BepuPhysics
                                    Mass: 1.0
                                    PositionLocal: {{Vec(0, 0, 0)}}
                                    RotationLocal: {X: 0.0, Y: 0.0, Z: 0.0, W: 1.0}
                                    Size: {{Vec(b.SX, b.SY, b.SZ)}}
                        CollisionGroup: {}
                        ContactEventHandler: null

""");
        if (b.Hittable)
            parts.Append($$"""
                    {{Key("c/" + b.Name + "/d")}}: !KotH.DamagePercent
                        Id: {{Id("c/" + b.Name + "/damage")}}

""");
    }
    foreach (var m in markers)
    {
        string id = Id("m/" + m.Name);
        roots.Add(id);
        var scale = m.Size.X > 0 ? m.Size : (1, 1, 1);
        parts.Append(EntityHead(id, m.Name, "m/" + m.Name, m.X, m.Y, m.Z, m.Yaw, scale));
    }
    // The parkour's zone on the final deck, drawn as a round's (ZoneVisual); the course, not a HillMatch, rules it.
    string zone = Id("m/CaptureZone");
    roots.Add(zone);
    parts.Append(EntityHead(zone, "CaptureZone", "m/CaptureZone", 0, 1.5, ZoneZ, 0, (1, 1, 1)));
    parts.Append($$"""
                    {{Key("m/CaptureZone/z")}}: !KotH.CaptureZone
                        Id: {{Id("m/CaptureZone/zone")}}
                        Size: {{Vec(4, 3, 5)}}
                        WarmupSeconds: 3.0

""");
    Save("KotH.Shared/Assets/Maps/Tutorial/TutorialCollision.sdprefab", Id("TutorialCollision"), roots, parts.ToString());
}

void WriteVisual()
{
    var parts = new StringBuilder();
    var children = new List<string>();
    string rootId = Id("v/root"), rootTransform = Id("v/root/t");
    foreach (Box b in boxes)
    {
        string model = b.Look switch
        {
            "Rock" or "Gate" => "971327A3-557E-59DE-8121-1E0097D44E8E:Models/RockCube",
            "Obstacle" => ObstacleCube + ":Tutorial/Models/ObstacleCube",
            "Target" => "971327A3-557E-59DE-8121-1E0097D44E8E:Models/RockCube",
            _ => FloorCube + ":Tutorial/Models/FloorCube",
        };
        string name = b.Look == "Gate" || b.Look == "Target" ? b.Name + "Visual" : b.Name;
        // Gates go away: not baked (lightmap, static sun map, voxels) and no shadow, else it stays (Luca).
        children.Add(Visual(parts, "v/" + b.Name, name, b.X, b.Y, b.Z, (b.SX, b.SY, b.SZ), model, 0, baked: b.Look != "Gate"));
    }
    // The targets' faces: a red disc, a white ring, a red bull's eye, turned to face +Z.
    foreach (var d in discs)
    {
        children.Add(Visual(parts, "v/" + d.Name + "/0", d.Name + "Disc0", d.X, d.Y, d.Z, (1.2, 0.04, 1.2), TargetRed + ":Tutorial/Models/TargetRed", 90));
        children.Add(Visual(parts, "v/" + d.Name + "/1", d.Name + "Disc1", d.X, d.Y, d.Z + 0.02, (0.8, 0.04, 0.8), TargetWhite + ":Tutorial/Models/TargetWhite", 90));
        children.Add(Visual(parts, "v/" + d.Name + "/2", d.Name + "Disc2", d.X, d.Y, d.Z + 0.04, (0.36, 0.04, 0.36), TargetRed + ":Tutorial/Models/TargetRed", 90));
    }
    string gi = Id("v/GI/t");
    children.Add(gi);
    string head = $$"""
        -   Entity:
                Id: {{rootId}}
                Name: TutorialVisual
                Components:
                    {{Key("v/root/tk")}}: !TransformComponent
                        Id: {{rootTransform}}
                        Position: {{Vec(0, 0, 0)}}
                        Rotation: {X: 0.0, Y: 0.0, Z: 0.0, W: 1.0}
                        Scale: {{Vec(1, 1, 1)}}
                        Children:

""";
    var list = new StringBuilder(head);
    foreach (string child in children)
        list.Append($"                            {Key("v/child/" + child)}: ref!! {child}\n");
    parts.Append(GiEntity(gi));
    Save("KotH.Game/Assets/Maps/Tutorial/TutorialVisual.sdprefab", Id("TutorialVisual"), new List<string> { rootId }, list + parts.ToString());
}

// One entity with a model, as a child of the visual root; returns its transform's id.
string Visual(StringBuilder parts, string key, string name, double x, double y, double z, (double X, double Y, double Z) scale, string model, double pitch, bool baked = true)
{
    string transform = Id(key + "/t");
    double s = Math.Sin(pitch * Math.PI / 360), c = Math.Cos(pitch * Math.PI / 360);
    parts.Append($$"""
        -   Entity:
                Id: {{Id(key)}}
                Name: {{name}}
                Components:
                    {{Key(key + "/tk")}}: !TransformComponent
                        Id: {{transform}}
                        Position: {{Vec(x, y, z)}}
                        Rotation: {X: {{F(s)}}, Y: 0.0, Z: 0.0, W: {{F(c)}}}
                        Scale: {{Vec(scale.X, scale.Y, scale.Z)}}
                        Children: {}
                    {{Key(key + "/mk")}}: !ModelComponent
                        Id: {{Id(key + "/m")}}
                        Model: {{model}}
                        Materials: {}
                        RenderGroup: {{(baked ? "Group3" : "Group0")}}
                        IsShadowCaster: {{(baked ? "true" : "false")}}

""");
    return transform;
}

string EntityHead(string id, string name, string key, double x, double y, double z, double yaw, (double X, double Y, double Z) scale)
{
    double s = Math.Sin(yaw * Math.PI / 360), c = Math.Cos(yaw * Math.PI / 360);
    return $$"""
        -   Entity:
                Id: {{id}}
                Name: {{name}}
                Components:
                    {{Key(key + "/tk")}}: !TransformComponent
                        Id: {{Id(key + "/t")}}
                        Position: {{Vec(x, y, z)}}
                        Rotation: {X: 0.0, Y: {{F(s)}}, Z: 0.0, W: {{F(c)}}}
                        Scale: {{Vec(scale.X, scale.Y, scale.Z)}}
                        Children: {}

""";
}

// The voxel light as on the Test map, over the course's middle.
string GiEntity(string transform) => $$"""
        -   Entity:
                Id: {{Id("v/GI")}}
                Name: GI
                Components:
                    {{Key("v/GI/tk")}}: !TransformComponent
                        Id: {{transform}}
                        Position: {{Vec(0, 40, -123)}}
                        Rotation: {X: 0.0, Y: 0.0, Z: 0.0, W: 1.0}
                        Scale: {{Vec(1, 1, 1)}}
                        Children: {}
                    {{Key("v/GI/vk")}}: !Stride.Rendering.Voxels.VoxelVolumeComponent,Stride.Voxels
                        Id: {{Id("v/GI/volume")}}
                        Voxelize: false
                        VoxelizationMethod: !Stride.Rendering.Voxels.VoxelizationMethodDominantAxis,Stride.Voxels {}
                        Storage: !Stride.Rendering.Voxels.VoxelStorageSparse,Stride.Voxels {}
                        Attributes:
                            {{Key("v/GI/attr")}}: !Stride.Rendering.Voxels.VoxelAttributeEmissionOpacity,Stride.Voxels
                                VoxelLayout: !Stride.Rendering.Voxels.VoxelLayoutIsotropic,Stride.Voxels
                                    StorageFormat: RGBA8
                                    maxBrightness: 2.0
                                Modifiers: {}
                        VoxelVolumeSize: 256.0
                        AproximateVoxelSize: 0.125
                        VoxelGridSnapping: true
                        StaticGroups: Group3
                        VisualizeVoxels: false
                        VisualizeIndex: 0
                    {{Key("v/GI/lk")}}: !LightComponent
                        Id: {{Id("v/GI/light")}}
                        Type: !Stride.Rendering.Voxels.VoxelGI.LightVoxel,Stride.Voxels
                            Volume: ref!! {{Id("v/GI/volume")}}
                            AttributeIndex: 0
                            DiffuseMarcher: !Stride.Rendering.Voxels.VoxelMarchSetHemisphere6,Stride.Voxels
                                Marcher: !Stride.Rendering.Voxels.VoxelMarchConePerMipmap,Stride.Voxels
                                    Steps: 7
                            BounceIntensityScale: 0.0
                            SpecularIntensityScale: 0.0
                            Sky: F9A75D1E-7197-4A46-90CF-5A7F970DCDCA:Skybox
                            SkyIntensity: 0.26
                        Intensity: 0.27
                    {{Key("v/GI/bk")}}: !KotH.Client.Rendering.BakeVoxels,KotH.Game
                        Id: {{Id("v/GI/bake")}}
                        Frames: 2
                    {{Key("v/GI/ok")}}: !KotH.Client.Rendering.FigureOccluders,KotH.Game
                        Id: {{Id("v/GI/occluders")}}

""";

void Save(string path, string id, List<string> roots, string parts)
{
    var t = new StringBuilder();
    t.Append($"!PrefabAsset\nId: {id}\nSerializedVersion: {{Stride: 3.1.0.1}}\nTags: []\nHierarchy:\n    RootParts:\n");
    foreach (string r in roots)
        t.Append($"        - ref!! {r}\n");
    t.Append("    Parts:\n").Append(parts);
    string full = Path.Combine(root, path);
    Directory.CreateDirectory(Path.GetDirectoryName(full));
    File.WriteAllText(full, t.ToString());
    Console.WriteLine($"{path}: {roots.Count} roots");
}

static string Id(string name)
{
    byte[] h = MD5.HashData(Encoding.UTF8.GetBytes("KotH.Tutorial/" + name));
    h[6] = (byte)((h[6] & 0x0F) | 0x50);
    h[8] = (byte)((h[8] & 0x3F) | 0x80);
    string x = Convert.ToHexString(h);
    return $"{x[..8]}-{x[8..12]}-{x[12..16]}-{x[16..20]}-{x[20..]}";
}

static string Key(string name) => Convert.ToHexString(MD5.HashData(Encoding.UTF8.GetBytes("KotH.Tutorial.Key/" + name))).ToLowerInvariant();

static string F(double v) => (Math.Abs(v) < 1e-9 ? 0.0 : v).ToString("0.0#####", CultureInfo.InvariantCulture);

static string Vec(double x, double y, double z) => $"{{X: {F(x)}, Y: {F(y)}, Z: {F(z)}}}";

static string Here([CallerFilePath] string path = "") => Path.GetDirectoryName(path);

record Box(string Name, double X, double Y, double Z, double SX, double SY, double SZ, string Look, bool Solid, bool Hittable = false);
