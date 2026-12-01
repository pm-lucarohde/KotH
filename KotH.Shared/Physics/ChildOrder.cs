using System;
using System.Numerics;
using BepuPhysics;
using BepuPhysics.Collidables;
using BepuPhysics.CollisionDetection;
using BepuPhysics.CollisionDetection.CollisionTasks;
using BepuPhysics.CollisionDetection.SweepTasks;
using BepuUtilities.Memory;

namespace KotH.Shared.Physics
{
    /// <summary>A big compound's children in index order, as a plain compound tests them: its tree finds
    /// the same children in tree order, and ties in sweeps, contacts and their reduction go to the
    /// first. Sorted, the tree only saves time and every result stays bit for bit.</summary>
    public static class ChildOrder
    {
        /// <summary>Swaps the sweep and collision tasks of every convex against a big compound,
        /// once per simulation.</summary>
        public static void Install(BepuPhysics.Simulation simulation)
        {
            SweepTaskRegistry sweeps = simulation.NarrowPhase.SweepTaskRegistry;
            if (sweeps.GetTask(Capsule.TypeId, BigCompound.TypeId) is ConvexCompoundSweepTask<Capsule, CapsuleWide, BigCompound, SortedSweep<Capsule>>)
                return;
            sweeps.Register(new ConvexCompoundSweepTask<Sphere, SphereWide, BigCompound, SortedSweep<Sphere>>());
            sweeps.Register(new ConvexCompoundSweepTask<Capsule, CapsuleWide, BigCompound, SortedSweep<Capsule>>());
            sweeps.Register(new ConvexCompoundSweepTask<Box, BoxWide, BigCompound, SortedSweep<Box>>());
            sweeps.Register(new ConvexCompoundSweepTask<Cylinder, CylinderWide, BigCompound, SortedSweep<Cylinder>>());
            sweeps.Register(new ConvexCompoundSweepTask<Triangle, TriangleWide, BigCompound, SortedSweep<Triangle>>());
            sweeps.Register(new ConvexCompoundSweepTask<ConvexHull, ConvexHullWide, BigCompound, SortedSweep<ConvexHull>>());

            CollisionTaskRegistry tasks = simulation.NarrowPhase.CollisionTaskRegistry;
            tasks.Register(new ConvexCompoundCollisionTask<Sphere, BigCompound, SortedOverlaps<Sphere, SphereWide>, ConvexCompoundContinuations<BigCompound>, NonconvexReduction>());
            tasks.Register(new ConvexCompoundCollisionTask<Capsule, BigCompound, SortedOverlaps<Capsule, CapsuleWide>, ConvexCompoundContinuations<BigCompound>, NonconvexReduction>());
            tasks.Register(new ConvexCompoundCollisionTask<Box, BigCompound, SortedOverlaps<Box, BoxWide>, ConvexCompoundContinuations<BigCompound>, NonconvexReduction>());
            tasks.Register(new ConvexCompoundCollisionTask<Triangle, BigCompound, SortedOverlaps<Triangle, TriangleWide>, ConvexCompoundContinuations<BigCompound>, NonconvexReduction>());
            tasks.Register(new ConvexCompoundCollisionTask<Cylinder, BigCompound, SortedOverlaps<Cylinder, CylinderWide>, ConvexCompoundContinuations<BigCompound>, NonconvexReduction>());
            tasks.Register(new ConvexCompoundCollisionTask<ConvexHull, BigCompound, SortedOverlaps<ConvexHull, ConvexHullWide>, ConvexCompoundContinuations<BigCompound>, NonconvexReduction>());
        }

        // Insertion: a handful of children, mostly in order already; Span.Sort allocated under NativeAOT.
        static void Sort(in Buffer<int> children, int count)
        {
            Span<int> c = children;
            for (int i = 1; i < count; i++)
            {
                int v = c[i], j = i - 1;
                for (; j >= 0 && c[j] > v; j--)
                    c[j + 1] = c[j];
                c[j + 1] = v;
            }
        }

        struct SortedOverlaps<TConvex, TConvexWide> : IConvexCompoundOverlapFinder
            where TConvex : unmanaged, IConvexShape
            where TConvexWide : unmanaged, IShapeWide<TConvex>
        {
            public void FindLocalOverlaps(ref Buffer<BoundsTestedPair> pairs, int pairCount, BufferPool pool, Shapes shapes,
                                          float dt, out ConvexCompoundTaskOverlaps overlaps)
            {
                default(ConvexCompoundOverlapFinder<TConvex, TConvexWide, BigCompound>)
                    .FindLocalOverlaps(ref pairs, pairCount, pool, shapes, dt, out overlaps);
                for (int i = 0; i < pairCount; i++)
                {
                    ref ConvexCompoundOverlaps o = ref overlaps.GetOverlapsForPair(i);
                    Sort(o.Overlaps, o.Count);
                }
            }
        }

        struct SortedSweep<TShape> : IConvexCompoundSweepOverlapFinder<TShape, BigCompound>
            where TShape : unmanaged, IConvexShape
        {
            public static void FindOverlaps(ref TShape shapeA, Quaternion orientationA, in BodyVelocity velocityA,
                                            ref BigCompound compoundB, Vector3 offsetB, Quaternion orientationB,
                                            in BodyVelocity velocityB, float maximumT, Shapes shapes, BufferPool pool,
                                            out ChildOverlapsCollection overlaps)
            {
                ConvexCompoundSweepOverlapFinder<TShape, BigCompound>.FindOverlaps(ref shapeA, orientationA, velocityA,
                    ref compoundB, offsetB, orientationB, velocityB, maximumT, shapes, pool, out overlaps);
                Sort(overlaps.Overlaps, overlaps.Count);
            }
        }
    }
}
