using System;
using System.Collections;
using System.Collections.Generic;
using System.Diagnostics.CodeAnalysis;
using System.IO;
using System.Reflection;
using System.Runtime.CompilerServices;
using System.Runtime.InteropServices;
using System.Security.Cryptography;
using System.Threading;
using Stride.Core.Serialization;
using Stride.Graphics;
using Stride.Rendering;
using Stride.Shaders;
using Stride.Shaders.Compiler;

namespace KotH.Client.Rendering
{
    /// <summary>Stride makes a pipeline when something first draws, so a new build (shaders changed, the driver's
    /// cache misses) hitched mid-round for each one (~360 ms). Every pipeline is kept as its effect request, descriptor
    /// slots and states in pipelines.warm beside the pipeline cache; at the next start a background thread makes them
    /// again from this build's bytecode, so the round's own ones hit the driver's cache. KOTH_PIPELINEWARM=0 leaves it out.</summary>
    public static class PipelineWarmup
    {
        static readonly byte[] Magic = "KOTHPW2\n"u8.ToArray(), MagicBefore = "KOTHPW1\n"u8.ToArray();
        const int Most = 4096;
        // A record no run used in this many starts goes (a pipeline of an earlier build, else replayed forever);
        // 10, not fewer, so a map played now and then keeps its pipelines.
        const int MostIdle = 10;

        sealed class Entry
        {
            public byte[] Record;
            public string Key;
            public int Idle;   // starts in a row without a use, as read from the file
        }

        static readonly Dictionary<EffectBytecode, EffectCompileRequest> requests = new(ReferenceEqualityComparer.Instance);
        static readonly List<Entry> records = new();
        static readonly Dictionary<string, Entry> known = new();
        static readonly HashSet<string> used = new();   // this run's pipelines (the warmup's own are not cached)
        static bool written;
        static GraphicsDevice device;
        static string path;

        // A field of an internal generic type: UnsafeAccessor cannot return it, reflection (kept for NativeAOT) can.
        [DynamicDependency("CachedPipelineStates", typeof(GraphicsDevice))]
        static object Cached(GraphicsDevice device)
            => typeof(GraphicsDevice).GetField("CachedPipelineStates", BindingFlags.Instance | BindingFlags.NonPublic | BindingFlags.Public)!.GetValue(device);

        [UnsafeAccessor(UnsafeAccessorKind.Field, Name = "Description")]
        static extern ref PipelineStateDescription Description(PipelineState state);

        [UnsafeAccessor(UnsafeAccessorKind.Constructor)]
        static extern PipelineState Make(GraphicsDevice device, PipelineStateDescription description);

        [UnsafeAccessor(UnsafeAccessorKind.Method, Name = "get_EffectDescriptorSetReflection")]
        static extern EffectDescriptorSetReflection Reflection(RootSignature signature);

        [UnsafeAccessor(UnsafeAccessorKind.Method, Name = "get_DefaultSetSlot")]
        static extern string DefaultSlot(EffectDescriptorSetReflection reflection);

        [UnsafeAccessor(UnsafeAccessorKind.Method, Name = "get_Layouts")]
        [return: UnsafeAccessorType("System.Collections.Generic.List`1[[Stride.Graphics.EffectDescriptorSetReflection+LayoutEntry, Stride.Graphics]]")]
        static extern object Layouts(EffectDescriptorSetReflection reflection);

        /// <summary>Which request each effect's bytecode came from (EffectRecorder, render threads).</summary>
        public static void Remember(EffectCompileRequest request, EffectBytecode bytecode)
        {
            if (bytecode != null)
                lock (requests)
                    requests.TryAdd(bytecode, request);
        }

        static Thread worker;
        static volatile bool stopping;

        /// <summary>Stops the background warmup thread before Vulkan pipeline cache / device teardown. False if
        /// it is still in the driver after 10 s (one pipeline takes well under one): then the cache must stay.</summary>
        public static bool Stop()
        {
            stopping = true;
            if (worker != null && !worker.Join(10_000))
                return false;
            worker = null;
            return true;
        }

        /// <summary>Once the device and the effect system are there: reads the file and warms on a background thread.</summary>
        public static void Start(GraphicsDevice graphicsDevice, EffectSystem effects, string folder)
        {
            if (device != null || graphicsDevice == null || effects == null || Environment.GetEnvironmentVariable("KOTH_PIPELINEWARM") == "0")
                return;
            stopping = false;
            device = graphicsDevice;
            path = Path.Combine(folder, "pipelines.warm");
            Load();
            if (records.Count == 0)
                return;
            Entry[] todo = records.ToArray();
            worker = new Thread(() => Warm(effects, todo)) { IsBackground = true, Name = "Pipeline warmup", Priority = ThreadPriority.BelowNormal };
            worker.Start();
        }

        static void Warm(EffectSystem effects, Entry[] todo)
        {
            long at = StartLog.Now;
            int made = 0, gone = 0;
            foreach (Entry entry in todo)
            {
                if (stopping)
                    break;
                try
                {
                    if (Replay(effects, entry.Record))
                        made++;
                }
                catch (Exception)
                {
                    // An effect or state this build no longer has: dropped at the next save.
                    gone++;
                    lock (records)
                        if (records.Remove(entry))
                            known.Remove(entry.Key);
                }
            }
            StartLog.Took($"pipelines warmed, {made} of {todo.Length}{(gone > 0 ? $", {gone} gone" : "")}", at);
        }

        static bool Replay(EffectSystem effects, byte[] record)
        {
            var reader = new BinaryReader(new MemoryStream(record));
            var stream = new MemoryStream(reader.ReadBytes(reader.ReadInt32()));
            var serial = new BinarySerializationReader(stream);
            serial.Context.SerializerSelector = SerializerSelector.AssetWithReuse;
            EffectCompileRequest request = null;
            serial.SerializeExtended(ref request, ArchiveMode.Deserialize);
            string defaultSlot = reader.ReadString();
            int slotCount = reader.ReadInt32();
            var slots = new List<string>(slotCount);
            for (int i = 0; i < slotCount; i++)
                slots.Add(reader.ReadString());

            Effect effect = effects.LoadEffect(request.EffectName, request.UsedParameters).WaitForResult();
            var reflection = EffectDescriptorSetReflection.New(device, effect.Bytecode, slots, defaultSlot);
            using RootSignature signature = RootSignature.New(device, reflection);
            var description = new PipelineStateDescription
            {
                RootSignature = signature,
                EffectBytecode = effect.Bytecode,
                BlendState = Read<BlendStateDescription>(reader),
                SampleMask = reader.ReadUInt32(),
                RasterizerState = Read<RasterizerStateDescription>(reader),
                DepthStencilState = Read<DepthStencilStateDescription>(reader),
                PrimitiveType = (PrimitiveType)reader.ReadInt32(),
                Output = Read<RenderOutputDescription>(reader),
            };
            int inputs = reader.ReadInt32();
            if (inputs >= 0)
            {
                description.InputElements = new InputElementDescription[inputs];
                for (int i = 0; i < inputs; i++)
                    description.InputElements[i] = new InputElementDescription
                    {
                        SemanticName = reader.ReadString(), SemanticIndex = reader.ReadInt32(), Format = (PixelFormat)reader.ReadInt32(),
                        InputSlot = reader.ReadInt32(), AlignedByteOffset = reader.ReadInt32(),
                        InputSlotClass = (InputClassification)reader.ReadInt32(), InstanceDataStepRate = reader.ReadInt32(),
                    };
            }
            // Made outside the device's cache (its key holds this signature, nobody else's) and dropped again:
            // what stays is the driver's compiled pipeline in the pipeline cache. Not once the game is closing.
            if (stopping)
                return false;
            using PipelineState state = Make(device, description);
            return true;
        }

        /// <summary>With the pipeline cache's save (off the game thread): this run's pipelines join the file.</summary>
        public static void Save()
        {
            if (device == null)
                return;
            try
            {
                object cached = Cached(device);
                var states = new List<PipelineState>();
                lock (cached)
                    foreach (PipelineState state in ((IDictionary)cached).Values)
                        states.Add(state);
                bool changed = !written;
                var live = new List<(byte[] Record, string Key)>();
                foreach (PipelineState state in states)
                {
                    PipelineStateDescription d = Description(state);
                    EffectCompileRequest request;
                    lock (requests)
                        if (d?.EffectBytecode == null || d.RootSignature == null || !requests.TryGetValue(d.EffectBytecode, out request))
                            continue;
                    byte[] record = Record(request, d);
                    string key = Key(record);
                    live.Add((record, key));
                }
                lock (records)
                {
                    foreach ((byte[] record, string key) in live)
                        changed |= used.Add(key);
                    foreach ((byte[] record, string key) in live)
                        if (!known.ContainsKey(key) && MakeRoom())
                        {
                            var entry = new Entry { Record = record, Key = key };
                            known.Add(key, entry);
                            records.Add(entry);
                        }
                }
                if (changed)
                    Write();
            }
            catch (Exception e)
            {
                StartLog.Warn($"pipeline warmup not saved: {e.GetType().Name}: {e.Message} at {e.StackTrace?.Split('\n')[0].Trim()}");
            }
        }

        static byte[] Record(EffectCompileRequest request, PipelineStateDescription d)
        {
            var memory = new MemoryStream();
            var writer = new BinaryWriter(memory);
            var serialized = new MemoryStream();
            var serial = new BinarySerializationWriter(serialized);
            serial.Context.SerializerSelector = SerializerSelector.AssetWithReuse;
            serial.SerializeExtended(request, ArchiveMode.Serialize);
            writer.Write((int)serialized.Length);
            writer.Write(serialized.GetBuffer(), 0, (int)serialized.Length);
            EffectDescriptorSetReflection reflection = Reflection(d.RootSignature);
            writer.Write(DefaultSlot(reflection));
            var layouts = (IList)Layouts(reflection);
            writer.Write(layouts.Count);
            foreach (object entry in layouts)
                writer.Write(SlotName(entry.ToString()));
            Write(writer, d.BlendState);
            writer.Write(d.SampleMask);
            Write(writer, d.RasterizerState);
            Write(writer, d.DepthStencilState);
            writer.Write((int)d.PrimitiveType);
            Write(writer, d.Output);
            writer.Write(d.InputElements?.Length ?? -1);
            foreach (InputElementDescription e in d.InputElements ?? [])
            {
                writer.Write(e.SemanticName ?? "");
                writer.Write(e.SemanticIndex);
                writer.Write((int)e.Format);
                writer.Write(e.InputSlot);
                writer.Write(e.AlignedByteOffset);
                writer.Write((int)e.InputSlotClass);
                writer.Write(e.InstanceDataStepRate);
            }
            return memory.ToArray();
        }

        // LayoutEntry is an internal record struct; its generated ToString reads "LayoutEntry { Name = X, Layout = … }".
        static string SlotName(string entry)
        {
            int from = entry.IndexOf("Name = ", StringComparison.Ordinal) + 7;
            int to = entry.IndexOf(", Layout =", from, StringComparison.Ordinal);
            if (from < 7 || to < from)
                throw new FormatException($"unexpected layout entry: {entry}");
            return entry[from..to];
        }

        static void Write<T>(BinaryWriter writer, T value) where T : unmanaged
            => writer.Write(MemoryMarshal.AsBytes(new ReadOnlySpan<T>(in value)));

        static T Read<T>(BinaryReader reader) where T : unmanaged
            => MemoryMarshal.Read<T>(reader.ReadBytes(Unsafe.SizeOf<T>()));

        static string Key(byte[] record) => Convert.ToHexString(SHA256.HashData(record));

        // The struct sizes head the file: another Stride layout reads as no file.
        static int[] Sizes => [Unsafe.SizeOf<BlendStateDescription>(), Unsafe.SizeOf<RasterizerStateDescription>(),
                               Unsafe.SizeOf<DepthStencilStateDescription>(), Unsafe.SizeOf<RenderOutputDescription>()];

        // Full: the oldest record no pipeline of this run uses goes, so a new build's pipelines are still kept.
        static bool MakeRoom()
        {
            if (records.Count < Most)
                return true;
            for (int i = 0; i < records.Count; i++)
                if (!used.Contains(records[i].Key))
                {
                    known.Remove(records[i].Key);
                    records.RemoveAt(i);
                    return true;
                }
            return false;
        }

        static void Load()
        {
            try
            {
                if (!File.Exists(path))
                    return;
                var reader = new BinaryReader(File.OpenRead(path));
                using (reader)
                {
                    // The file before idle counts reads as all used just now.
                    ReadOnlySpan<byte> magic = reader.ReadBytes(Magic.Length);
                    bool before = magic.SequenceEqual(MagicBefore);
                    if (!before && !magic.SequenceEqual(Magic))
                        return;
                    foreach (int size in Sizes)
                        if (reader.ReadInt32() != size)
                            return;
                    for (int n = reader.ReadInt32(); n > 0; n--)
                    {
                        int idle = before ? 0 : reader.ReadInt32();
                        var entry = new Entry { Record = reader.ReadBytes(reader.ReadInt32()), Idle = idle };
                        entry.Key = Key(entry.Record);
                        if (known.TryAdd(entry.Key, entry))
                            records.Add(entry);
                    }
                }
            }
            catch (Exception e)
            {
                StartLog.Warn($"pipeline warmup not read: {e.Message}");
                records.Clear();
                known.Clear();
            }
        }

        static void Write()
        {
            Directory.CreateDirectory(Path.GetDirectoryName(path));
            string temporary = path + ".new";
            using (var writer = new BinaryWriter(File.Create(temporary)))
            {
                writer.Write(Magic);
                foreach (int size in Sizes)
                    writer.Write(size);
                lock (records)
                {
                    // Idle counts from the file's, so saving twice in one run does not count twice.
                    int kept = 0;
                    foreach (Entry entry in records)
                        kept += Idle(entry) <= MostIdle ? 1 : 0;
                    writer.Write(kept);
                    foreach (Entry entry in records)
                        if (Idle(entry) <= MostIdle)
                        {
                            writer.Write(Idle(entry));
                            writer.Write(entry.Record.Length);
                            writer.Write(entry.Record);
                        }
                }
            }
            File.Move(temporary, path, overwrite: true);
            written = true;
        }

        static int Idle(Entry entry) => used.Contains(entry.Key) ? 0 : entry.Idle + 1;
    }
}
