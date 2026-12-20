using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Runtime.CompilerServices;
using UnityEngine;
using UnityEngine.Rendering;

namespace HelicopterDoors
{
    /// <summary>The split of one source Body mesh, shared by every helicopter of that kind.</summary>
    internal sealed class Entry
    {
        public Kind Kind;
        public Mesh Source;
        /// <summary>No door, no hangers.</summary>
        public Mesh Body;
        /// <summary>The open shape, untouched positions.</summary>
        public Mesh Door;
        /// <summary>Slide, z scale and tuck baked in (body-local).</summary>
        public Mesh Fitted;
        /// <summary>Rescue only.</summary>
        public Mesh Hangers;
        /// <summary>The slide as a body-local vector.</summary>
        public Vector3 SlideBody;
        /// <summary>The Rescue tuck as a body-local vector (root x shift), zero for Big.</summary>
        public Vector3 TuckBody;
        public float Slide;
        /// <summary>Door vertex positions in the Door mesh's vertex order, body-local. OpenPos already includes SlideBody.</summary>
        public Vector3[] OpenPos, FitPos;
        /// <summary>The Door mesh's position stream and its layout, for the tween.</summary>
        public byte[] DoorPosBytes;
        public int Stride, PosStream, PosOffset;
        public VertexAttributeFormat PosFmt;
        public int RefCount;
        // For logs and the self-test.
        public int Islands, DoorIslands, HangerIslands, TotalTris, BodyTris, DoorTris;
        public string ReadPath;

        internal void DestroyMeshes()
        {
            foreach (var m in new[] { Body, Door, Fitted, Hangers }) if (m) UnityEngine.Object.Destroy(m);
        }
    }

    internal static class DoorMeshes
    {
        private static readonly Dictionary<Mesh, Entry> Cache = new Dictionary<Mesh, Entry>();
        private static readonly Dictionary<Kind, string> FailedKinds = new Dictionary<Kind, string>();

        /// <summary>How many GPU readbacks ran (the self-test checks a second helicopter of a kind reuses the first split).</summary>
        internal static int Readbacks;

        internal static bool IsFailed(Kind k) => FailedKinds.ContainsKey(k);
        internal static string FailReason(Kind k) => FailedKinds.TryGetValue(k, out var r) ? r : null;
        internal static IEnumerable<Entry> Entries => Cache.Values;

        /// <summary>The split for this source mesh (cached), or null when the kind failed. A failure marks the kind off for the session.</summary>
        internal static Entry Get(Kind kind, Mesh source, Matrix4x4 bodyToRoot)
        {
            if (Cache.TryGetValue(source, out var hit)) return hit;
            if (IsFailed(kind)) return null;
            try
            {
                var e = Make(kind, source, bodyToRoot);
                Cache[source] = e;
                return e;
            }
            catch (Exception ex)
            {
                Fail(kind, ex is CheckFailed ? ex.Message : $"{ex.GetType().Name}: {ex.Message}");
                Plugin.Instance?.LogSource.LogDebug(ex.ToString());
                return null;
            }
        }

        private sealed class CheckFailed : Exception { public CheckFailed(string m) : base(m) { } }

        private static void Fail(Kind kind, string reason)
        {
            FailedKinds[kind] = reason;
            Plugin.Instance?.LogSource.LogError($"Helicopter Doors: {kind.Name} doors off: {reason}");
        }

        [MethodImpl(MethodImplOptions.NoInlining)]
        private static Entry Make(Kind kind, Mesh source, Matrix4x4 bodyToRoot)
        {
            var log = Plugin.Instance.LogSource;
            Action<string> dbg = s => log.LogDebug($"{kind.Name}|{s}");
            var sw = Stopwatch.StartNew();
            Readbacks++;
            var md = Readback.Read(source, dbg);
            var doorBox = new Bounds((kind.DoorMin + kind.DoorMax) * 0.5f, kind.DoorMax - kind.DoorMin);
            var hangerBox = kind.HasHangers
                ? new Bounds((kind.HangerMin + kind.HangerMax) * 0.5f, kind.HangerMax - kind.HangerMin)
                : new Bounds(Vector3.zero, Vector3.zero);
            var sr = Readback.Split(md, bodyToRoot, doorBox, hangerBox, 0.01f, source.name, dbg);
            if (sr.DoorIslands != kind.DoorIslands) throw new CheckFailed($"found {sr.DoorIslands} door islands, expected {kind.DoorIslands}");
            if (sr.HangerIslands != kind.HangerIslands) throw new CheckFailed($"found {sr.HangerIslands} hanger islands, expected {kind.HangerIslands}");
            if (sr.BodyTris + sr.DoorTris != sr.TotalTris || sr.DoorTris <= 0)
                throw new CheckFailed($"triangle counts don't add up: body {sr.BodyTris} + door {sr.DoorTris} vs source {sr.TotalTris}");

            float doorC = sr.DoorBoundsRoot.center.z, doorLen = sr.DoorBoundsRoot.size.z;
            float openC = (kind.OpenMinZ + kind.OpenMaxZ) * 0.5f, openLen = kind.OpenMaxZ - kind.OpenMinZ;
            float slide = openC - doorC;
            float zs = (openLen + 2f * kind.Overlap) / doorLen;
            var fromRoot = bodyToRoot.inverse;
            Vector3 slideBody = fromRoot.MultiplyVector(new Vector3(0f, 0f, slide));
            Func<Vector3, Vector3> map = pb =>
            {
                var p = bodyToRoot.MultiplyPoint3x4(pb);
                p.z = openC + (p.z - doorC) * zs;
                p.x += kind.ShiftAt(p.y);
                return fromRoot.MultiplyPoint3x4(p);
            };
            var fitted = Readback.BuildMapped(md, sr, map, source.name + "_DoorFitted", dbg);
            int n = sr.DoorOrder.Count;
            var open = new Vector3[n]; var fit = new Vector3[n];
            for (int i = 0; i < n; i++)
            {
                var p = sr.Pos[sr.DoorOrder[i]];
                open[i] = p + slideBody;
                fit[i] = map(p);
            }
            var e = new Entry
            {
                Kind = kind, Source = source, Body = sr.Body, Door = sr.Door, Fitted = fitted, Hangers = sr.Hangers,
                Slide = slide, SlideBody = slideBody,
                TuckBody = kind.HasParkedBox ? fromRoot.MultiplyVector(new Vector3(kind.ShiftX[0], 0f, 0f)) : Vector3.zero,
                OpenPos = open, FitPos = fit,
                DoorPosBytes = sr.DoorPosBytes, Stride = md.Stride[md.PosStream], PosStream = md.PosStream, PosOffset = md.PosOffset, PosFmt = md.PosFmt,
                Islands = sr.Islands, DoorIslands = sr.DoorIslands, HangerIslands = sr.HangerIslands,
                TotalTris = sr.TotalTris, BodyTris = sr.BodyTris, DoorTris = sr.DoorTris, ReadPath = md.ReadPath,
            };
            log.LogInfo($"{kind.Name}: split in {sw.ElapsedMilliseconds} ms, door {sr.DoorTris} tris, {sr.DoorIslands} islands, slide {slide:F3}, read via {md.ReadPath}");
            return e;
        }

        internal static void Release(Entry e) { if (e != null && e.RefCount > 0) e.RefCount--; }

        /// <summary>On world unload: drop entries whose source mesh is gone and that nothing uses.</summary>
        internal static void Purge()
        {
            List<Mesh> dead = null;
            foreach (var kv in Cache)
                if (!kv.Key && kv.Value.RefCount <= 0) (dead ?? (dead = new List<Mesh>())).Add(kv.Key);
            if (dead == null) return;
            foreach (var k in dead) { Cache[k].DestroyMeshes(); Cache.Remove(k); }
        }
    }
}
