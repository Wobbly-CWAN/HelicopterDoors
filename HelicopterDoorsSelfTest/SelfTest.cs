// Helicopter Doors' in-game test. Never released. Run it with HelicopterDoorsSelfTest/run.sh (queued through run-queued.sh).
// Log lines: "[selftest] HD|<kind>|...". Pictures go to HelicopterDoors-shots/ in the copy, which the runner moves to the run folder.
using System;
using System.Collections;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using BepInEx;
using HarmonyLib;
using HelicopterDoors;
using ModdingToolkit;
using ModdingToolkit.Testing;
using UnityEngine;
using UnityEngine.AddressableAssets;
using Lut = DigitalRuby.SimpleLUT.SimpleLUT;

namespace HelicopterDoorsSelfTest
{
    [BepInPlugin("cwan.helicopterdoorsselftest", "HelicopterDoorsSelfTest", "0.0.1")]
    [BepInDependency("cwan.moddingtoolkit")]
    // Soft, so a mod that failed to load is a FAIL line here instead of a silent skip of the whole test.
    [BepInDependency("cwan.helicopterdoors", BepInDependency.DependencyFlags.SoftDependency)]
    public class SelfTest : SelfTestPlugin
    {
        protected override float SettleSeconds => 15f;
        protected override float SectionLimit => 1500f;

        private static void Row(string kind, string s) => Info("HD|" + kind + "|" + s);
        private static string V(Vector3 v) => $"{v.x:F3},{v.y:F3},{v.z:F3}";
        private static float Now => Time.realtimeSinceStartup;

        // ================================================================== run

        protected override IEnumerator Run()
        {
            // Old builds (Unity < 2021.2): the mod is off by design. Nothing here may touch a game type before this check.
            if (!ReadbackSupported())
            {
                Row("unsupported", $"Unity {Application.unityVersion}; the mod stays off");
                Skip("helicopter doors", "unsupported: Unity " + Application.unityVersion);
                Finish();
                yield break;
            }
            yield return Wait(3f);
            yield return CloseEarlyAccessNotice();
            var world = new Outcome();
            yield return EnterWorld(SaveSlot.Value, world);
            if (!world.Ok) { Finish(); yield break; }
            yield return Guard("world", WorldChecks());
            Finish();
        }

        private static bool ReadbackSupported()
        {
            var p = Application.unityVersion.Split('.');
            return p.Length >= 2 && int.TryParse(p[0], out int a) && int.TryParse(p[1], out int b) && (a > 2021 || (a == 2021 && b >= 2));
        }

        protected override IEnumerator WorldChecks()
        {
            var luts = UnityEngine.Object.FindObjectsOfType<Lut>(true);
            var off = luts.Where(l => Mathf.Abs(l.Brightness) > 1e-4f || Mathf.Abs(l.Contrast) > 1e-4f).ToList();
            Check("screen: the game's brightness and contrast are neutral (0) on every SimpleLUT", luts.Length > 0 && off.Count == 0,
                luts.Length == 0 ? "no SimpleLUT found" : string.Join(", ", luts.Select(l => $"'{l.name}' brightness {l.Brightness:0.###} contrast {l.Contrast:0.###}")));

            // A1
            Check("Helicopter Doors is on", Plugin.On, "Plugin.On");
            if (!Plugin.On) yield break;

            var pc = LocalPc();
            Check("a local player", pc && pc.GetPlayerTransform());
            if (!pc || !pc.GetPlayerTransform()) yield break;
            _home = pc.GetPlayerTransform().position;
            Row("player", "pos=" + V(_home));
            yield return Guard("Big", KindRun(Fit.Big, _home + Vector3.up * 30f), 500);
            yield return Guard("Rescue", KindRun(Fit.Rescue, _home + Vector3.up * 30f + Vector3.forward * 150f), 500);
        }

        private static Vector3 _home;

        // ================================================================== spawning

        private static List<VehicleAssetReference> AllRefs()
        {
            var vm = UnitySingleton<VehicleManager>.GetRawInstance();
            var refs = new List<VehicleAssetReference>();
            if (!vm) return refs;
            var lists = Traverse.Create(vm).Field("allVehiclesAssetReferences").GetValue<List<AllVehiclesAssetReferences>>();
            if (lists == null) return refs;
            foreach (var all in lists)
            {
                var arr = all ? Traverse.Create(all).Field("vehicleAssetReferences").GetValue<VehicleAssetReference[]>() : null;
                if (arr != null) refs.AddRange(arr);
            }
            return refs;
        }

        private static string KeyOf(VehicleAssetReference vr)
        {
            try
            {
                var h = Addressables.LoadResourceLocationsAsync(vr.prefab.RuntimeKey);
                h.WaitForCompletion();
                var l = h.Result;
                string s = l != null && l.Count > 0 ? l[0].PrimaryKey : "";
                Addressables.Release(h);
                return s ?? "";
            }
            catch (Exception e) { return "?" + e.GetType().Name; }
        }

        private sealed class Holder { public GameObject Go; }
        private static readonly Dictionary<Kind, VehicleAssetReference> Refs = new Dictionary<Kind, VehicleAssetReference>();

        private static IEnumerator SpawnRef(VehicleAssetReference vr, Vector3 pos, Holder h, Action<HawkNetworking.HawkNetworkBehaviour> onSpawn)
        {
            HawkNetworking.HawkNetworkBehaviour spawned = null; bool done = false;
            try
            {
                NetworkPrefab.SpawnNetworkPrefab(vr.prefab, nb =>
                {
                    spawned = nb;
                    if (nb) { var rb = nb.GetComponent<Rigidbody>(); if (rb) rb.isKinematic = true; }
                    try { onSpawn?.Invoke(nb); } catch (Exception e) { Row("err", "onSpawn: " + e); }
                    done = true;
                }, pos, Quaternion.identity, null, false);
            }
            catch (Exception e) { Row("err", $"spawn {vr.guidStr}: {e.Message}"); yield break; }
            float t0 = Now;
            while (!done && Now - t0 < 15f) yield return null;
            if (spawned) h.Go = spawned.gameObject;
        }

        /// <summary>Spawn a helicopter of the kind, kinematic. The first call finds the prefab by its location key (the spike's way) and remembers it.</summary>
        private static IEnumerator SpawnKind(Kind kind, Vector3 pos, Holder h, Action<HawkNetworking.HawkNetworkBehaviour> onSpawn = null)
        {
            if (Refs.TryGetValue(kind, out var known)) { yield return SpawnRef(known, pos, h, onSpawn); yield break; }
            var all = AllRefs();
            var cands = new List<VehicleAssetReference>();
            foreach (var vr in all)
            {
                if (vr?.prefab == null) continue;
                if (KeyOf(vr).IndexOf(kind.Name, StringComparison.OrdinalIgnoreCase) >= 0) cands.Add(vr);
            }
            if (cands.Count == 0) { Row("find", $"{kind.Name}: no location match, spawning every prefab until the name matches"); cands = all.Where(r => r?.prefab != null).ToList(); }
            foreach (var vr in cands)
            {
                var t = new Holder();
                yield return SpawnRef(vr, pos, t, onSpawn);
                if (!t.Go) continue;
                yield return Frames(3);
                if (t.Go.name.IndexOf(kind.Name, StringComparison.OrdinalIgnoreCase) >= 0) { Refs[kind] = vr; h.Go = t.Go; yield break; }
                DestroyVehicle(t.Go);
                yield return Frames(3);
            }
        }

        private static void DestroyVehicle(GameObject go)
        {
            if (!go) return;
            try { var veh = go.GetComponentInChildren<PlayerVehicle>(true); if (veh) veh.DestroyGameObject(); else UnityEngine.Object.Destroy(go); }
            catch (Exception e) { Row("err", "destroy: " + e.Message); UnityEngine.Object.Destroy(go); }
        }

        // ================================================================== one kind

        private IEnumerator KindRun(Kind kind, Vector3 pos)
        {
            string tag = kind.Name;
            var h = new Holder();
            yield return SpawnKind(kind, pos, h);
            Check($"{tag}: spawned", h.Go);
            if (!h.Go) yield break;
            var go = h.Go;
            HeliDoor d = null;
            for (int f = 0; f < 30; f++) { yield return null; d = go.GetComponent<HeliDoor>(); if (d && d.Ready) break; }

            // B1: setup
            bool ok1 = d && d.Ready;
            Check($"{tag} B1: HeliDoor present and set up within 30 frames", ok1, ok1 ? $"id {d.Id}" : (DoorMeshes.FailReason(kind) ?? "no HeliDoor"));
            if (!ok1) yield break;
            var e = d.Entry;
            var body = d.BodyTransform;
            var bodyMf = body.GetComponent<MeshFilter>(); var bodyMr = body.GetComponent<MeshRenderer>();
            Check($"{tag} B1: Body mesh is the split body", bodyMf.sharedMesh == e.Body && e.Body.vertexCount < kind.VertexCount, $"{bodyMf.sharedMesh.name} {bodyMf.sharedMesh.vertexCount} verts");
            var doorTr = body.Find("HeliDoors.Door");
            Check($"{tag} B1: HeliDoors.Door child with Body's materials", doorTr && doorTr.GetComponent<MeshRenderer>() && doorTr.GetComponent<MeshRenderer>().sharedMaterials.SequenceEqual(bodyMr.sharedMaterials) && doorTr.GetComponent<MeshFilter>().sharedMesh == e.Door);
            Check($"{tag} B1: Hangers child {(kind.HasHangers ? "present" : "absent")}", (body.Find("HeliDoors.Hangers") != null) == kind.HasHangers);
            var bp = new MaterialPropertyBlock(); bodyMr.GetPropertyBlock(bp);
            var dp = new MaterialPropertyBlock(); d.DoorMr.GetPropertyBlock(dp);
            Check($"{tag} B1: door _ReplaceColor equals Body's", bp.GetColor("_ReplaceColor") == dp.GetColor("_ReplaceColor"), $"body {bp.GetColor("_ReplaceColor")} door {dp.GetColor("_ReplaceColor")} empty={bp.isEmpty}");
            var cz = go.GetComponentsInChildren<PlayerVehicleCustomize>(true).FirstOrDefault(c => c.renderers != null && c.renderers.Contains(bodyMr));
            Check($"{tag} B1: door renderer is in the customize component's renderers", cz && cz.renderers.Contains(d.DoorMr) && (!d.HangersMr || cz.renderers.Contains(d.HangersMr)), cz ? $"{cz.renderers.Length} renderers" : "no customize component holds Body's renderer");

            // B2: split numbers
            Check($"{tag} B2: door islands {kind.DoorIslands}, hanger islands {kind.HangerIslands}", e.DoorIslands == kind.DoorIslands && e.HangerIslands == kind.HangerIslands, $"{e.DoorIslands} of {e.Islands}, hangers {e.HangerIslands}");
            Check($"{tag} B2: triangle sums add up", e.BodyTris + e.DoorTris == e.TotalTris && e.DoorTris > 0, $"body {e.BodyTris} + door {e.DoorTris} vs {e.TotalTris}");
            Check($"{tag} B2: computed slide within 2 mm of {kind.ExpectedSlide:F3}", Mathf.Abs(e.Slide - kind.ExpectedSlide) <= 0.002f, $"{e.Slide:F4} via {e.ReadPath}");

            // B3: cache
            int reads = DoorMeshes.Readbacks;
            var h2 = new Holder();
            yield return SpawnKind(kind, pos + Vector3.right * 25f, h2);
            HeliDoor d2 = null;
            for (int f = 0; f < 30 && h2.Go; f++) { yield return null; d2 = h2.Go.GetComponent<HeliDoor>(); if (d2 && d2.Ready) break; }
            Check($"{tag} B3: a second helicopter shares the split", d2 && d2.Ready && d2.Entry == e && d2.Entry.Body == e.Body && DoorMeshes.Readbacks == reads && e.RefCount >= 2, $"readbacks {reads}->{DoorMeshes.Readbacks}, refcount {e.RefCount}");
            DestroyVehicle(h2.Go);

            // D: open and closed pictures
            yield return Shots(kind, d, "open");
            d.SetClosed(true, false);
            yield return Frames(5);
            Check($"{tag} D: snapped shut (T 1, fitted mesh)", d.Closed && d.T == 1f && d.DoorMf.sharedMesh == e.Fitted);
            yield return Shots(kind, d, "closed");
            d.SetClosed(false, false);
            yield return Frames(3);
            Check($"{tag} D: snapped open (T 0, open mesh)", !d.Closed && d.T == 0f && d.DoorMf.sharedMesh == e.Door);
            DestroyVehicle(go);
            yield return Frames(10);
            yield return new WaitForSecondsRealtime(5f);
        }

        // ================================================================== pictures

        private static int _shotNo;
        private static string ShotDir => System.IO.Path.Combine(Paths.GameRootPath, "HelicopterDoors-shots");

        /// <summary>The fit sheet's views of the door side: side, front quarter, rear quarter, high rear quarter.</summary>
        private IEnumerator Shots(Kind kind, HeliDoor d, string state)
        {
            var root = d.transform;
            var boxC = (kind.DoorMin + kind.DoorMax) * 0.5f;
            float s = Mathf.Sign(boxC.x);
            float openC = (kind.OpenMinZ + kind.OpenMaxZ) * 0.5f;
            var c = root.TransformPoint(new Vector3(boxC.x, boxC.y, openC));
            Vector3 R = root.right * s, Fw = root.forward, U = root.up;
            string[] names = { "side", "front", "rear", "high" };
            Vector3[] eyes =
            {
                c + R * 18f + U * 1.5f,
                c + R * 4.5f + Fw * 4.5f + U * 0.3f,
                c + R * 4.5f - Fw * 4.5f + U * 0.3f,
                c + R * 4f - Fw * 3f + U * 5f,
            };
            for (int i = 0; i < names.Length; i++) yield return Snap($"{kind.Name}-{state}-{names[i]}", eyes[i], c, 45f);
        }

        private IEnumerator Snap(string name, Vector3 eye, Vector3 look, float fov)
        {
            yield return new WaitForEndOfFrame();
            var camGo = new GameObject("HeliDoorsCam");
            RenderTexture rt = null; Texture2D tex = null;
            try
            {
                var cam = camGo.AddComponent<Camera>();
                var main = Camera.main;
                if (main) cam.CopyFrom(main); else cam.clearFlags = CameraClearFlags.Skybox;
                cam.enabled = false;
                cam.targetTexture = null;
                cam.cullingMask = ~0;
                cam.allowHDR = false; cam.allowMSAA = false;
                cam.fieldOfView = fov; cam.nearClipPlane = 0.3f; cam.farClipPlane = 600f;
                cam.transform.position = eye;
                cam.transform.rotation = Quaternion.LookRotation(look - eye, Vector3.up);
                rt = new RenderTexture(1280, 720, 24, RenderTextureFormat.ARGB32);
                cam.targetTexture = rt;
                cam.aspect = 1280f / 720f;
                cam.Render();
                RenderTexture.active = rt;
                tex = new Texture2D(1280, 720, TextureFormat.RGB24, false);
                tex.ReadPixels(new Rect(0, 0, 1280, 720), 0, 0);
                RenderTexture.active = null;
                Directory.CreateDirectory(ShotDir);
                var file = System.IO.Path.Combine(ShotDir, $"{++_shotNo:00}-{name}.png");
                File.WriteAllBytes(file, tex.EncodeToPNG());
                Info("screenshot " + file);
            }
            catch (Exception e) { Row("err", $"snap {name}: {e}"); }
            finally
            {
                RenderTexture.active = null;
                if (rt) { rt.Release(); UnityEngine.Object.Destroy(rt); }
                if (tex) UnityEngine.Object.Destroy(tex);
                UnityEngine.Object.Destroy(camGo);
            }
        }
    }
}
