// GPU readback of a non-readable Mesh and the door split. Everything that needs Unity 2021.2+
// (Mesh.GetVertexBuffer, GetIndexBuffer, GetVertexBufferStride, GetVertexAttributeOffset, GraphicsBuffer)
// lives in this class, in NoInlining methods, so the plugin loads on the Unity 2020.3 builds and only fails when called.
using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Runtime.CompilerServices;
using UnityEngine;
using UnityEngine.Rendering;

namespace HelicopterDoors
{
    /// <summary>A mesh's vertex streams and index buffer as bytes, plus the layout to rebuild it.</summary>
    internal sealed class MeshData
    {
        public VertexAttributeDescriptor[] Attrs;
        public int VertexCount, StreamCount;
        public int[] Stride;
        public byte[][] Stream;
        public SubMeshDescriptor[] Subs;
        public uint[] Index;
        public IndexFormat Fmt;
        public int PosStream, PosOffset, PosDim;
        public VertexAttributeFormat PosFmt;
        public string ReadPath = "";
    }

    internal sealed class SplitResult
    {
        public Mesh Body, Door, Hangers;
        public int Islands, DoorIslands, HangerIslands, TotalTris, BodyTris, DoorTris;
        internal List<int[]>[] DoorT;
        internal Vector3[] Pos;
        public int[] BodyTrisPerSub, DoorTrisPerSub;
        public Bounds DoorBoundsRoot;
        /// <summary>Entry i is the source vertex of door vertex i (the order of every door mesh built from <see cref="DoorT"/>).</summary>
        internal List<int> DoorOrder;
        /// <summary>The door mesh's position stream, as built (open shape).</summary>
        internal byte[] DoorPosBytes;
    }

    internal static class Readback
    {
        // ------------------------------------------------------------------ read

        [MethodImpl(MethodImplOptions.NoInlining)]
        internal static MeshData Read(Mesh m, Action<string> log)
        {
            var sw = Stopwatch.StartNew();
            var d = new MeshData { VertexCount = m.vertexCount, Fmt = m.indexFormat, Attrs = m.GetVertexAttributes() };
            int streams = 0;
            foreach (var a in d.Attrs) streams = Math.Max(streams, a.stream + 1);
            d.StreamCount = streams;
            d.Stride = new int[streams];
            d.Stream = new byte[streams][];
            d.PosStream = -1;
            foreach (var a in d.Attrs)
            {
                int off = m.GetVertexAttributeOffset(a.attribute);
                log($"attr {a.attribute} {a.format} x{a.dimension} stream={a.stream} offset={off}");
                if (a.attribute == VertexAttribute.Position) { d.PosStream = a.stream; d.PosOffset = off; d.PosFmt = a.format; d.PosDim = a.dimension; }
            }
            for (int s = 0; s < streams; s++)
            {
                d.Stride[s] = m.GetVertexBufferStride(s);
                int bytes = d.Stride[s] * d.VertexCount;
                d.Stream[s] = ReadBuffer(m, false, s, bytes, d, log);
                log($"stream {s}: stride={d.Stride[s]} bytes={bytes}");
            }
            if (d.PosStream < 0) throw new InvalidOperationException("no Position attribute");
            if (!(d.PosFmt == VertexAttributeFormat.Float32 && d.PosDim >= 3) && !(d.PosFmt == VertexAttributeFormat.Float16 && d.PosDim >= 3))
                throw new NotSupportedException($"Position format {d.PosFmt} x{d.PosDim} not handled");

            int idxStride = d.Fmt == IndexFormat.UInt16 ? 2 : 4;
            int total = 0;
            d.Subs = new SubMeshDescriptor[m.subMeshCount];
            for (int i = 0; i < d.Subs.Length; i++)
            {
                d.Subs[i] = m.GetSubMesh(i);
                total = Math.Max(total, d.Subs[i].indexStart + d.Subs[i].indexCount);
                log($"submesh {i}: topology={d.Subs[i].topology} indexStart={d.Subs[i].indexStart} indexCount={d.Subs[i].indexCount} baseVertex={d.Subs[i].baseVertex} firstVertex={d.Subs[i].firstVertex} vertexCount={d.Subs[i].vertexCount}");
                if (d.Subs[i].topology != MeshTopology.Triangles) throw new NotSupportedException($"submesh {i} topology {d.Subs[i].topology}");
            }
            byte[] ib = ReadBuffer(m, true, 0, total * idxStride, d, log);
            d.Index = new uint[total];
            for (int i = 0; i < total; i++) d.Index[i] = idxStride == 2 ? BitConverter.ToUInt16(ib, i * 2) : BitConverter.ToUInt32(ib, i * 4);
            log($"index format {d.Fmt}, {total} indices, read in {sw.ElapsedMilliseconds} ms via {d.ReadPath}");
            return d;
        }

        private static GraphicsBuffer Get(Mesh m, bool index, int stream) => index ? m.GetIndexBuffer() : m.GetVertexBuffer(stream);

        private static bool AllZero(byte[] b) { for (int i = 0; i < b.Length; i++) if (b[i] != 0) return false; return true; }

        /// <summary>Tries GetData (byte[], then uint[]), then AsyncGPUReadback, then again after adding Raw|CopySource to the mesh's buffer target.</summary>
        private static byte[] ReadBuffer(Mesh m, bool index, int stream, int bytes, MeshData d, Action<string> log)
        {
            string what = index ? "index" : "vertex" + stream;
            for (int pass = 0; pass < 2; pass++)
            {
                if (pass == 1)
                {
                    try
                    {
                        if (index) m.indexBufferTarget |= GraphicsBuffer.Target.Raw | GraphicsBuffer.Target.CopySource;
                        else m.vertexBufferTarget |= GraphicsBuffer.Target.Raw | GraphicsBuffer.Target.CopySource;
                        log($"{what}: set buffer target Raw|CopySource");
                    }
                    catch (Exception e) { log($"{what}: setting buffer target failed: {e.GetType().Name}: {e.Message}"); }
                }
                string suffix = pass == 0 ? "" : "+target";
                GraphicsBuffer gb = null;
                try
                {
                    gb = Get(m, index, stream);
                    if (gb == null) { log($"{what}: GetBuffer returned null"); continue; }
                    log($"{what}: buffer count={gb.count} stride={gb.stride} target={gb.target} (want {bytes} bytes)");
                    if ((long)gb.count * gb.stride < bytes) { log($"{what}: buffer smaller than expected"); }
                    try
                    {
                        var b = new byte[bytes];
                        gb.GetData(b);
                        if (!AllZero(b)) { d.ReadPath = "GetData(byte[])" + suffix; return b; }
                        log($"{what}: GetData(byte[]) returned all zeros");
                    }
                    catch (Exception e) { log($"{what}: GetData(byte[]) failed: {e.GetType().Name}: {e.Message}"); }
                    if (bytes % 4 == 0)
                    {
                        try
                        {
                            var u = new uint[bytes / 4];
                            gb.GetData(u);
                            var b = new byte[bytes];
                            Buffer.BlockCopy(u, 0, b, 0, bytes);
                            if (!AllZero(b)) { d.ReadPath = "GetData(uint[])" + suffix; return b; }
                            log($"{what}: GetData(uint[]) returned all zeros");
                        }
                        catch (Exception e) { log($"{what}: GetData(uint[]) failed: {e.GetType().Name}: {e.Message}"); }
                    }
                    try
                    {
                        var req = AsyncGPUReadback.Request(gb);
                        req.WaitForCompletion();
                        if (req.hasError) log($"{what}: AsyncGPUReadback error");
                        else
                        {
                            var na = req.GetData<byte>();
                            var b = new byte[Math.Min(na.Length, bytes)];
                            for (int i = 0; i < b.Length; i++) b[i] = na[i];
                            if (b.Length == bytes && !AllZero(b)) { d.ReadPath = "AsyncGPUReadback" + suffix; return b; }
                            log($"{what}: AsyncGPUReadback gave {na.Length} bytes{(AllZero(b) ? ", all zeros" : "")}");
                        }
                    }
                    catch (Exception e) { log($"{what}: AsyncGPUReadback failed: {e.GetType().Name}: {e.Message}"); }
                }
                finally { if (gb != null) { try { gb.Dispose(); } catch { } } }
            }
            throw new InvalidOperationException($"could not read the {what} buffer back from the GPU");
        }

        // ------------------------------------------------------------------ split

        private static float Half(ushort h)
        {
            int s = (h >> 15) & 1, e = (h >> 10) & 0x1f, f = h & 0x3ff;
            float v;
            if (e == 0) v = (float)(f * Math.Pow(2, -24));
            else if (e == 31) v = f == 0 ? float.PositiveInfinity : float.NaN;
            else v = (float)((1 + f / 1024.0) * Math.Pow(2, e - 15));
            return s == 1 ? -v : v;
        }

        private static Vector3 Pos(MeshData d, int v)
        {
            var b = d.Stream[d.PosStream];
            int o = v * d.Stride[d.PosStream] + d.PosOffset;
            if (d.PosFmt == VertexAttributeFormat.Float32)
                return new Vector3(BitConverter.ToSingle(b, o), BitConverter.ToSingle(b, o + 4), BitConverter.ToSingle(b, o + 8));
            return new Vector3(Half(BitConverter.ToUInt16(b, o)), Half(BitConverter.ToUInt16(b, o + 2)), Half(BitConverter.ToUInt16(b, o + 4)));
        }

        private static int Find(int[] p, int x) { while (p[x] != x) { p[x] = p[p[x]]; x = p[x]; } return x; }

        /// <summary>
        /// Weld vertices by position (1 mm), connect them through shared triangles into islands, pick the islands whose bounds
        /// (in the vehicle root's space, via <paramref name="toRoot"/>) sit inside <paramref name="box"/>, and build two meshes.
        /// </summary>
        [MethodImpl(MethodImplOptions.NoInlining)]
        internal static SplitResult Split(MeshData d, Matrix4x4 toRoot, Bounds box, Bounds hangerBox, float eps, string name, Action<string> log)
        {
            var sw = Stopwatch.StartNew();
            int n = d.VertexCount;
            var pos = new Vector3[n];
            var weld = new Dictionary<long, int>();
            var wid = new int[n];
            for (int v = 0; v < n; v++)
            {
                pos[v] = Pos(d, v);
                long qx = (long)Math.Round(pos[v].x * 1000.0) + 1048576, qy = (long)Math.Round(pos[v].y * 1000.0) + 1048576, qz = (long)Math.Round(pos[v].z * 1000.0) + 1048576;
                long key = ((qx & 0x1FFFFF) << 42) | ((qy & 0x1FFFFF) << 21) | (qz & 0x1FFFFF);
                if (!weld.TryGetValue(key, out int w)) { w = weld.Count; weld[key] = w; }
                wid[v] = w;
            }
            var parent = new int[weld.Count];
            for (int i = 0; i < parent.Length; i++) parent[i] = i;
            // triangles as absolute vertex indices, per submesh
            var tris = new List<int[]>();           // a,b,c,sub
            for (int s = 0; s < d.Subs.Length; s++)
            {
                var sd = d.Subs[s];
                for (int t = 0; t + 2 < sd.indexCount; t += 3)
                {
                    int a = (int)d.Index[sd.indexStart + t] + sd.baseVertex, b = (int)d.Index[sd.indexStart + t + 1] + sd.baseVertex, c = (int)d.Index[sd.indexStart + t + 2] + sd.baseVertex;
                    tris.Add(new[] { a, b, c, s });
                    int ra = Find(parent, wid[a]), rb = Find(parent, wid[b]), rc = Find(parent, wid[c]);
                    parent[rb] = ra; parent[Find(parent, rc)] = Find(parent, ra);
                }
            }
            // island bounds in root space
            var minB = new Dictionary<int, Vector3>(); var maxB = new Dictionary<int, Vector3>();
            var triCount = new Dictionary<int, int>();
            var used = new bool[n];
            foreach (var t in tris) { used[t[0]] = used[t[1]] = used[t[2]] = true; }
            for (int v = 0; v < n; v++)
            {
                if (!used[v]) continue;
                int r = Find(parent, wid[v]);
                var p = toRoot.MultiplyPoint3x4(pos[v]);
                if (!minB.ContainsKey(r)) { minB[r] = p; maxB[r] = p; }
                else { minB[r] = Vector3.Min(minB[r], p); maxB[r] = Vector3.Max(maxB[r], p); }
            }
            foreach (var t in tris) { int r = Find(parent, wid[t[0]]); triCount[r] = triCount.TryGetValue(r, out int c) ? c + 1 : 1; }
            var door = new HashSet<int>();
            var hang = new HashSet<int>();
            var near = new Bounds(box.center, box.size + Vector3.one * 1.0f);
            var res = new SplitResult { Islands = minB.Count, DoorBoundsRoot = box };
            log($"{name}: {n} vertices, {weld.Count} welded positions, {tris.Count} triangles, {minB.Count} islands");
            var db = new Bounds(); bool dbInit = false;
            foreach (var kv in minB)
            {
                var mn = kv.Value; var mx = maxB[kv.Key];
                bool inside = mn.x >= box.min.x - eps && mn.y >= box.min.y - eps && mn.z >= box.min.z - eps && mx.x <= box.max.x + eps && mx.y <= box.max.y + eps && mx.z <= box.max.z + eps;
                if (inside) { door.Add(kv.Key); if (!dbInit) { db = new Bounds((mn + mx) * 0.5f, mx - mn); dbInit = true; } else { db.Encapsulate(mn); db.Encapsulate(mx); } }
                bool hanger = !inside && hangerBox.size != Vector3.zero && mn.x >= hangerBox.min.x && mn.y >= hangerBox.min.y && mn.z >= hangerBox.min.z && mx.x <= hangerBox.max.x && mx.y <= hangerBox.max.y && mx.z <= hangerBox.max.z;
                if (hanger) hang.Add(kv.Key);
                var ib = new Bounds((mn + mx) * 0.5f, mx - mn);
                if (inside || hanger || near.Intersects(ib))
                    log($"{name}: island root={kv.Key} tris={triCount[kv.Key]} min=({mn.x:F3},{mn.y:F3},{mn.z:F3}) max=({mx.x:F3},{mx.y:F3},{mx.z:F3}) {(inside ? "DOOR" : hanger ? "HANGER" : "near, kept in body")}");
            }
            res.DoorIslands = door.Count; res.HangerIslands = hang.Count;
            if (dbInit) res.DoorBoundsRoot = db;
            // partition triangles
            var bodyT = new List<int[]>[d.Subs.Length]; var doorT = new List<int[]>[d.Subs.Length]; var hangT = new List<int[]>[d.Subs.Length];
            for (int s = 0; s < d.Subs.Length; s++) { bodyT[s] = new List<int[]>(); doorT[s] = new List<int[]>(); hangT[s] = new List<int[]>(); }
            foreach (var t in tris) { int r = Find(parent, wid[t[0]]); (door.Contains(r) ? doorT : hang.Contains(r) ? hangT : bodyT)[t[3]].Add(t); }
            int hangTris = 0; foreach (var l in hangT) hangTris += l.Count;
            res.TotalTris = tris.Count;
            res.BodyTrisPerSub = new int[d.Subs.Length]; res.DoorTrisPerSub = new int[d.Subs.Length];
            for (int s = 0; s < d.Subs.Length; s++)
            {
                res.BodyTrisPerSub[s] = bodyT[s].Count; res.DoorTrisPerSub[s] = doorT[s].Count;
                res.BodyTris += bodyT[s].Count; res.DoorTris += doorT[s].Count;
            }
            res.BodyTris += hangTris; // hangers are still body art, just in their own mesh
            res.DoorT = doorT; res.Pos = pos;
            res.Body = Build(d, bodyT, pos, name + "_NoDoor", log, null, out _, out _);
            res.Door = Build(d, doorT, pos, name + "_Door", log, null, out res.DoorOrder, out res.DoorPosBytes);
            if (hangTris > 0) res.Hangers = Build(d, hangT, pos, name + "_Hangers", log, null, out _, out _);
            log($"{name}: split in {sw.ElapsedMilliseconds} ms: body {res.BodyTris} tris {res.Body.vertexCount} verts, door {res.DoorTris} tris {res.Door.vertexCount} verts, islands {res.Islands}, door islands {res.DoorIslands}");
            return res;
        }

        private static Mesh Build(MeshData d, List<int[]>[] perSub, Vector3[] pos, string name, Action<string> log, Func<Vector3, Vector3> map, out List<int> orderOut, out byte[] posBytes)
        {
            posBytes = null;
            var remap = new int[d.VertexCount];
            for (int i = 0; i < remap.Length; i++) remap[i] = -1;
            var order = new List<int>();
            foreach (var l in perSub) foreach (var t in l) for (int k = 0; k < 3; k++) if (remap[t[k]] < 0) { remap[t[k]] = order.Count; order.Add(t[k]); }
            int n = order.Count;
            var m = new Mesh { name = name };
            m.SetVertexBufferParams(n, d.Attrs);
            for (int s = 0; s < d.StreamCount; s++)
            {
                int st = d.Stride[s];
                var buf = new byte[n * st];
                for (int i = 0; i < n; i++) Buffer.BlockCopy(d.Stream[s], order[i] * st, buf, i * st, st);
                if (map != null && s == d.PosStream)
                    for (int i = 0; i < n; i++) WritePos(d.PosFmt, buf, i * st + d.PosOffset, map(pos[order[i]]));
                if (s == d.PosStream) posBytes = buf;
                m.SetVertexBufferData(buf, 0, 0, buf.Length, s);
            }
            bool wide = n > 65535;
            int total = 0; foreach (var l in perSub) total += l.Count * 3;
            m.SetIndexBufferParams(total, wide ? IndexFormat.UInt32 : IndexFormat.UInt16);
            if (wide)
            {
                var idx = new uint[total]; int p = 0;
                foreach (var l in perSub) foreach (var t in l) { idx[p++] = (uint)remap[t[0]]; idx[p++] = (uint)remap[t[1]]; idx[p++] = (uint)remap[t[2]]; }
                m.SetIndexBufferData(idx, 0, 0, total);
            }
            else
            {
                var idx = new ushort[total]; int p = 0;
                foreach (var l in perSub) foreach (var t in l) { idx[p++] = (ushort)remap[t[0]]; idx[p++] = (ushort)remap[t[1]]; idx[p++] = (ushort)remap[t[2]]; }
                m.SetIndexBufferData(idx, 0, 0, total);
            }
            m.subMeshCount = perSub.Length;
            int start = 0;
            var flags = MeshUpdateFlags.DontRecalculateBounds | MeshUpdateFlags.DontValidateIndices;
            for (int s = 0; s < perSub.Length; s++)
            {
                m.SetSubMesh(s, new SubMeshDescriptor(start, perSub[s].Count * 3, MeshTopology.Triangles), flags);
                start += perSub[s].Count * 3;
            }
            if (n > 0)
            {
                Func<int, Vector3> P = i => map != null ? map(pos[order[i]]) : pos[order[i]];
                var b = new Bounds(P(0), Vector3.zero);
                for (int i = 1; i < n; i++) b.Encapsulate(P(i));
                m.bounds = b;
            }
            log($"{name}: {n} vertices, {total / 3} triangles, index {(wide ? "UInt32" : "UInt16")}");
            orderOut = order;
            return m;
        }

        /// <summary>The door again, with every vertex position moved by <paramref name="map"/> (Body-local in, Body-local out).</summary>
        [MethodImpl(MethodImplOptions.NoInlining)]
        internal static Mesh BuildMapped(MeshData d, SplitResult sr, Func<Vector3, Vector3> map, string name, Action<string> log)
            => Build(d, sr.DoorT, sr.Pos, name, log, map, out _, out _);

        internal static void WritePos(VertexAttributeFormat fmt, byte[] buf, int o, Vector3 p)
        {
            if (fmt == VertexAttributeFormat.Float32)
            {
                Buffer.BlockCopy(BitConverter.GetBytes(p.x), 0, buf, o, 4); Buffer.BlockCopy(BitConverter.GetBytes(p.y), 0, buf, o + 4, 4); Buffer.BlockCopy(BitConverter.GetBytes(p.z), 0, buf, o + 8, 4);
                return;
            }
            Buffer.BlockCopy(BitConverter.GetBytes(ToHalf(p.x)), 0, buf, o, 2); Buffer.BlockCopy(BitConverter.GetBytes(ToHalf(p.y)), 0, buf, o + 2, 2); Buffer.BlockCopy(BitConverter.GetBytes(ToHalf(p.z)), 0, buf, o + 4, 2);
        }

        internal static ushort ToHalf(float f)
        {
            uint x = BitConverter.ToUInt32(BitConverter.GetBytes(f), 0);
            uint sign = (x >> 16) & 0x8000; int e = (int)((x >> 23) & 0xff) - 127 + 15; uint m = x & 0x7fffff;
            if (e <= 0) return (ushort)sign;               // tiny values flush to zero (door coordinates are metres)
            if (e >= 31) return (ushort)(sign | 0x7c00);
            uint h = sign | ((uint)e << 10) | (m >> 13);
            if ((m & 0x1000) != 0) h++;                    // round half up; a carry rolls into the exponent correctly
            return (ushort)h;
        }

        [MethodImpl(MethodImplOptions.NoInlining)]
        internal static bool Supported()
        {
            // Mesh.GetVertexBuffer arrived in Unity 2021.2
            var p = Application.unityVersion.Split('.');
            if (p.Length < 2 || !int.TryParse(p[0], out int major) || !int.TryParse(p[1], out int minor)) return false;
            return major > 2021 || (major == 2021 && minor >= 2);
        }
    }
}
