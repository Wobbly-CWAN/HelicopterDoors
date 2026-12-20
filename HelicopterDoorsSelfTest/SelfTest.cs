// Helicopter Doors' in-game test. Never released. Run it with HelicopterDoorsSelfTest/run.sh (queued through run-queued.sh).
// Log lines: "[selftest] HD|<kind>|...". Pictures go to HelicopterDoors-shots/ in the copy, which the runner moves to the run folder.
using System;
using System.Collections;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Reflection;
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
    public partial class SelfTest : SelfTestPlugin
    {
        protected override float SettleSeconds => 15f;
        protected override float SectionLimit => 2400f;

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
            bool media = Config.Bind("SelfTest", "Media", false, "Take the README/CWAN pictures instead of running the checks").Value;
            yield return Guard("world", media ? MediaRun() : WorldChecks());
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
            if (Config.Bind("SelfTest", "Quick", false, "Stop after the 'is on' check (the Crossplay exe's log-line run)").Value) { Row("quick", "stopping after the on check"); yield break; }

            var pc = LocalPc();
            Check("a local player", pc && pc.GetPlayerTransform());
            if (!pc || !pc.GetPlayerTransform()) yield break;
            _home = pc.GetPlayerTransform().position;
            Row("player", "pos=" + V(_home));
            yield return Guard("Big", KindRun(Fit.Big, _home + Vector3.up * 30f), 500);
            yield return Guard("Rescue", KindRun(Fit.Rescue, _home + Vector3.up * 30f + Vector3.forward * 150f), 500);
            yield return Guard("Big colliders and motion", KindRun2(Fit.Big), 600);
            yield return Guard("Rescue colliders and motion", KindRun2(Fit.Rescue), 600);
            yield return Guard("Big buttons", KindRun3(Fit.Big), 600);
            yield return Guard("Rescue buttons", KindRun3(Fit.Rescue), 600);
            DestroyTestFloor();
            yield return Guard("Big sync", KindRun4(Fit.Big), 600);
            yield return Guard("Rescue sync", KindRun4(Fit.Rescue), 600);
            yield return Guard("split-screen", SplitRun(), 600);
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
            yield return SpawnKind(kind, pos + Vector3.forward * 150f, h2);
            HeliDoor d2 = null;
            for (int f = 0; f < 30 && h2.Go; f++) { yield return null; d2 = h2.Go.GetComponent<HeliDoor>(); if (d2 && d2.Ready) break; }
            Check($"{tag} B3: a second helicopter shares the split", d2 && d2.Ready && d2.Entry == e && d2.Entry.Body == e.Body && DoorMeshes.Readbacks == reads && e.RefCount >= 2, $"readbacks {reads}->{DoorMeshes.Readbacks}, refcount {e.RefCount}");
            DestroyVehicle(h2.Go);
            yield return Frames(10);
            yield return new WaitForSecondsRealtime(5f);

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


        // ================================================================== stage 2: pin, motion, colliders, blocking, destroy

        private static Vector3 GroundSpawn(Vector3 around)
        {
            var from = around + Vector3.up * 60f;
            return Physics.Raycast(from, Vector3.down, out var hit, 200f, ~0, QueryTriggerInteraction.Ignore) ? hit.point + Vector3.up * 1.5f : around;
        }

        private static IEnumerator WaitReady(GameObject go, Outcome result)
        {
            HeliDoor d = null;
            for (int f = 0; f < 60 && go; f++) { yield return null; d = go.GetComponent<HeliDoor>(); if (d && d.Ready) break; }
            result.Ok = d && d.Ready; result.Data = null;
            if (result.Ok) result.Detail = "ok";
        }

        private static void Wake(GameObject go)
        {
            foreach (var v in go.GetComponentsInChildren<VehicleSceneCollidersPerformance>(true)) v.WakeUp();
        }

        private static IEnumerator WaitPinned(HeliDoor d, float seconds)
        {
            float t0 = Now;
            while (d && !d.Pinned && Now - t0 < seconds) yield return null;
        }

        private static string PinText(Rigidbody rb) => $"com {V(rb.centerOfMass)} inertia {V(rb.inertiaTensor)} rot {rb.inertiaTensorRotation.eulerAngles}";

        private static bool PinEqual(Rigidbody a, Rigidbody b, out string detail)
        {
            float dc = (a.centerOfMass - b.centerOfMass).magnitude, di = (a.inertiaTensor - b.inertiaTensor).magnitude, dr = Quaternion.Angle(a.inertiaTensorRotation, b.inertiaTensorRotation);
            detail = $"dCom {dc:E1}, dInertia {di:E1}, dRot {dr:F4} deg";
            return dc < 1e-4f && di < 1e-4f && dr < 0.01f;
        }

        private static Vector3 BoxCentreBody(BoxCollider b, Transform body) => body.InverseTransformPoint(b.transform.TransformPoint(b.center));

        private IEnumerator UntilNotMoving(HeliDoor d, float seconds)
        {
            float t0 = Now;
            while (d && (d.Moving || !Mathf.Approximately(d.T, d.Closed ? 1f : 0f)) && Now - t0 < seconds) yield return null;
        }

        private IEnumerator KindRun2(Kind kind)
        {
            string tag = kind.Name;
            var pc = LocalPc();
            var ground = GroundSpawn(_home + new Vector3(0f, 0f, -40f));

            // ---- B4: pin. Twin A is untouched (its HeliDoor is destroyed in the spawn callback, before Start); B is under test.
            var hA = new Holder(); var hB = new Holder();
            yield return SpawnKind(kind, ground, hA, nb => { var hd = nb ? nb.GetComponent<HeliDoor>() : null; if (hd) UnityEngine.Object.DestroyImmediate(hd); });
            yield return SpawnKind(kind, ground + Vector3.right * 20f, hB);
            if (!hA.Go || !hB.Go) { Check($"{tag} B4: twins spawned", false); yield break; }
            var ready = new Outcome();
            yield return WaitReady(hB.Go, ready);
            var d = hB.Go.GetComponent<HeliDoor>();
            Check($"{tag} B4: B set up", ready.Ok);
            if (!ready.Ok) yield break;
            var e = d.Entry; var body = d.BodyTransform;
            var aBodyMf = hA.Go.GetComponentsInChildren<MeshFilter>(true).FirstOrDefault(m => m.name == "Body");
            bool aClean = aBodyMf && aBodyMf.sharedMesh && aBodyMf.sharedMesh.name == "Body" && aBodyMf.sharedMesh.vertexCount == kind.VertexCount
                && !hA.Go.GetComponentsInChildren<Transform>(true).Any(t => t.name.StartsWith("HeliDoors."));
            Check($"{tag} B4: twin A is untouched (source Body mesh, no HeliDoors children)", aClean);
            Wake(hA.Go); Wake(hB.Go);
            yield return WaitPinned(d, 10f);
            Check($"{tag} B4: B pinned", d.Pinned, d.Pinned ? "" : $"colliders root {(d.CollidersRoot ? d.CollidersRoot.gameObject.activeInHierarchy.ToString() : "none")}");
            if (!d.Pinned) yield break;
            var rbA = hA.Go.GetComponent<Rigidbody>(); var rbB = hB.Go.GetComponent<Rigidbody>();
            bool eq = PinEqual(rbA, rbB, out string eqText);
            Check($"{tag} B4: pin equals the untouched twin", eq, $"{eqText}; A {PinText(rbA)}; B {PinText(rbB)}");
            Vector3 parkedOrig = d.ParkedBox ? d.ParkedBox.center : Vector3.zero;
            Vector3 parkedOrigBody = d.ParkedBox ? BoxCentreBody(d.ParkedBox, body) : Vector3.zero;
            if (kind.HasParkedBox) Check($"{tag} B4: Rescue parked box found", d.ParkedBox);
            if (kind.HasBox) Check($"{tag} B4: Big door box made, disabled before the close", d.BigBox && !d.BigBox.enabled && d.BigBox.gameObject.layer == LayerMask.NameToLayer("Vehicle"));

            // ---- B5: close
            Sync.HostToggle(d, 1, null);
            float t0 = Now;
            while (d.T < 0.25f && Now - t0 < 3f) yield return null;
            bool part = d.T > 0f && d.T < SlideEndOf() && d.Moving;
            if (kind.HasBox) part &= d.BigBox.enabled && (d.BigBox.transform.localPosition - BigRest(d, 0f)).sqrMagnitude > 1e-6f && (d.BigBox.transform.localPosition - BigRest(d, 1f)).sqrMagnitude > 1e-6f;
            Check($"{tag} B5: part way through the slide{(kind.HasBox ? " (Big collider on, sweeping)" : "")}", part, $"T {d.T:F2}");
            // B6: tuck
            t0 = Now;
            while ((d.T < 0.72f || d.T > 0.98f) && d.T < 1f && Now - t0 < 3f) yield return null;
            HeliDoor.Phases(d.T, out float s6, out float k6);
            bool tween = k6 > 0f && k6 < 1f && d.DoorMf.sharedMesh == d.TweenMesh && d.TweenMesh;
            bool between = false; string vtx = "";
            if (tween)
            {
                var v0 = d.TweenMesh.vertices[0]; var a = e.OpenPos[0]; var b = e.FitPos[0];
                float tol = 0.002f;
                between = v0.x >= Mathf.Min(a.x, b.x) - tol && v0.x <= Mathf.Max(a.x, b.x) + tol && v0.y >= Mathf.Min(a.y, b.y) - tol && v0.y <= Mathf.Max(a.y, b.y) + tol && v0.z >= Mathf.Min(a.z, b.z) - tol && v0.z <= Mathf.Max(a.z, b.z) + tol;
                vtx = $"v0 {V(v0)} open {V(a)} fit {V(b)}";
            }
            Check($"{tag} B6: during the tuck the door is the tween mesh, its first vertex between open and fitted", tween && between, $"T {d.T:F2} k {k6:F2} {vtx}");
            yield return UntilNotMoving(d, 4f);
            yield return Wait(0.3f);
            bool shut = d.T == 1f && d.DoorMf.sharedMesh == e.Fitted && d.DoorMf.transform.localPosition == Vector3.zero && (!d.HangersGo || !d.HangersGo.activeSelf);
            Check($"{tag} B5: shut: T 1, fitted mesh, door at its own origin{(kind.HasHangers ? ", hangers hidden" : "")}", shut, $"T {d.T:F3}");
            if (kind.HasBox)
            {
                var bb = d.BigBox;
                var want = body.TransformPoint(kind.BoxCentre);
                Check($"{tag} B5: Big box on, layer Vehicle, under Colliders, world centre within 1 cm of the table", bb.enabled && bb.gameObject.layer == LayerMask.NameToLayer("Vehicle") && bb.transform.parent == d.CollidersRoot && (bb.bounds.center - want).magnitude < 0.01f,
                    $"enabled {bb.enabled} layer {LayerMask.LayerToName(bb.gameObject.layer)} off {(bb.bounds.center - want).magnitude:F4} m");
            }
            if (kind.HasParkedBox && d.ParkedBox)
            {
                var c = BoxCentreBody(d.ParkedBox, body);
                var want = parkedOrigBody + e.SlideBody + e.TuckBody;
                Check($"{tag} B5: Rescue box centre within 1 cm of its original centre + slide + tuck (body-local)", (c - want).magnitude < 0.01f, $"{V(c)} want {V(want)}");
            }
            eq = PinEqual(rbA, rbB, out eqText);
            Check($"{tag} B5: pin still equals A when shut", eq, eqText);

            // ---- B7: open. The Big box goes off in the same frame.
            yield return Wait(1.1f);
            Sync.HostToggle(d, 1, null);
            bool offAtOnce = !kind.HasBox || !d.BigBox.enabled;
            Check($"{tag} B7: opening switches the Big box off in the same frame", offAtOnce);
            yield return UntilNotMoving(d, 4f);
            yield return Wait(0.3f);
            bool open = d.T == 0f && d.DoorMf.sharedMesh == e.Door && d.DoorMf.transform.localPosition == Vector3.zero && (!d.HangersGo || d.HangersGo.activeSelf);
            Check($"{tag} B7: open: T 0, open mesh, door at its own origin{(kind.HasHangers ? ", hangers back" : "")}", open, $"T {d.T:F3}");
            if (kind.HasParkedBox && d.ParkedBox) Check($"{tag} B7: Rescue box back at its original centre", (d.ParkedBox.center - parkedOrig).magnitude < 1e-4f, $"{V(d.ParkedBox.center)} vs {V(parkedOrig)}");
            eq = PinEqual(rbA, rbB, out eqText);
            Check($"{tag} B7: pin still equals A when open", eq, eqText);

            // ---- B8: throttle
            yield return Wait(1.1f);
            bool before = d.Closed;
            Sync.HostToggle(d, 1, null);
            yield return Wait(0.1f);
            Sync.HostToggle(d, 1, null);
            Check($"{tag} B8: two toggles 0.1 s apart change the state once", d.Closed == !before, $"closed {before} -> {d.Closed}");
            yield return UntilNotMoving(d, 4f);
            DestroyVehicle(hA.Go);

            // ---- B16: destroy mid-slide, on this B (it is shut now; open it and destroy at T about 0.4)
            yield return Wait(1.1f);
            var errors = new List<string>();
            Application.LogCallback cb = (msg, stack, type) =>
            {
                if ((type == LogType.Exception || type == LogType.Error) && ((msg ?? "").Contains("HelicopterDoors") || (stack ?? "").Contains("HelicopterDoors"))) errors.Add(msg);
            };
            Application.logMessageReceived += cb;
            uint id = d.Id; int refs0 = e.RefCount;
            Sync.HostToggle(d, 1, null);
            t0 = Now;
            while (d.T > 0.6f && Now - t0 < 3f) yield return null; // opening from shut: T falls from 1 to about 0.6
            float tAt = d.T;
            DestroyVehicle(hB.Go);
            yield return Wait(6f);
            Application.logMessageReceived -= cb;
            Check($"{tag} B16: destroyed mid-slide (T {tAt:F2}): no exception naming HelicopterDoors", errors.Count == 0, string.Join(" | ", errors.Take(3)));
            Check($"{tag} B16: registry no longer holds the id, the mesh refcount dropped", !Sync.Registry.ContainsKey(id) && e.RefCount < refs0, $"registered {Sync.Registry.ContainsKey(id)}, refcount {refs0} -> {e.RefCount}");

            // ---- fresh helicopter 30 m up: D mid-motion shots, then B9 and B10
            var air = _home + Vector3.up * 30f + Vector3.forward * (kind == Fit.Big ? 0f : 150f) + Vector3.right * 40f;
            var hC = new Holder();
            yield return SpawnKind(kind, air, hC);
            if (!hC.Go) { Check($"{tag} B9: air copy spawned", false); yield break; }
            yield return WaitReady(hC.Go, ready);
            var dc = hC.Go.GetComponent<HeliDoor>();
            if (!ready.Ok) { Check($"{tag} B9: air copy set up", false); yield break; }
            Wake(hC.Go);
            yield return WaitPinned(dc, 10f);
            Check($"{tag} B9: air copy pinned", dc.Pinned);
            if (!dc.Pinned) { DestroyVehicle(hC.Go); yield break; }

            // D: mid-slide and mid-tuck, frozen with timeScale 0 so all four views show the same pose
            Sync.HostToggle(dc, 1, null);
            t0 = Now;
            while (dc.T < 0.40f && Now - t0 < 3f) yield return null;
            Time.timeScale = 0f;
            float tSlide = dc.T;
            yield return Shots(kind, dc, "mid-slide");
            Time.timeScale = 1f;
            t0 = Now;
            while (dc.T < 0.85f && Now - t0 < 3f) yield return null;
            Time.timeScale = 0f;
            float tTuck = dc.T;
            yield return Shots(kind, dc, "mid-tuck");
            Time.timeScale = 1f;
            Row(tag, $"mid shots at T {tSlide:F2} and {tTuck:F2}");
            yield return UntilNotMoving(dc, 4f);
            yield return Wait(0.3f);

            yield return BlockingTests(kind, dc);

            DestroyVehicle(hC.Go);
            yield return Frames(10);
            yield return new WaitForSecondsRealtime(5f);
        }

        private static float SlideEndOf() => HeliDoor.SlideEnd;

        /// <summary>The Big box's local position (in Colliders space) when the slide progress is s.</summary>
        private static Vector3 BigRest(HeliDoor d, float s) => d.CollidersRoot.InverseTransformVector(d.BodyTransform.TransformVector(d.Entry.SlideBody * (s - 1f)));

        private static int ReachMask()
        {
            int dyn = LayerMask.NameToLayer("DynamicObject"), rag = LayerMask.NameToLayer("Ragdoll"), m = 0;
            for (int l = 0; l < 32; l++)
                if ((dyn >= 0 && !Physics.GetIgnoreLayerCollision(l, dyn)) || (rag >= 0 && !Physics.GetIgnoreLayerCollision(l, rag))) m |= 1 << l;
            return m;
        }

        // Body-local floor top and the opening's centre z (the collider gap's centre for Big), from the plan's section 12.
        private static float FloorTop(Kind k) => k == Fit.Big ? 0.81f : 1.33f;
        private static float OpeningZ(Kind k) => k == Fit.Big ? 0.335f : -1.50f;
        private static float WallOuter(Kind k) => k == Fit.Big ? 1.78f : 2.27f;

        private IEnumerator BlockingTests(Kind kind, HeliDoor d)
        {
            string tag = kind.Name;
            var body = d.BodyTransform; var root = d.transform;
            int vehicle = LayerMask.NameToLayer("Vehicle"), dyn = LayerMask.NameToLayer("DynamicObject"), rag = LayerMask.NameToLayer("Ragdoll");
            Check($"{tag} B9: layer 15 collides with DynamicObject and Ragdoll", !Physics.GetIgnoreLayerCollision(vehicle, dyn) && !Physics.GetIgnoreLayerCollision(vehicle, rag), $"vehicle layer {vehicle}, dyn {dyn}, rag {rag}");
            int mask = ReachMask();
            Vector3 origin = body.TransformPoint(new Vector3(0f, FloorTop(kind) + 1.0f, OpeningZ(kind)));
            var dir = body.right;
            var ours = new HashSet<Collider>();
            if (d.BigBox) ours.Add(d.BigBox);
            if (d.ParkedBox) ours.Add(d.ParkedBox);

            // closed
            d.SetClosed(true, false);
            yield return WaitFixed(3);
            Physics.SyncTransforms();
            string closedHit = "nothing";
            bool hitOurs = false;
            foreach (var h in Physics.SphereCastAll(origin, 0.25f, dir, 3f, mask, QueryTriggerInteraction.Ignore).OrderBy(x => x.distance))
            {
                if (!h.collider.transform.IsChildOf(root)) continue;
                closedHit = $"{h.collider.name} at {h.distance:F2} m";
                hitOurs = ours.Contains(h.collider);
                break;
            }
            Check($"{tag} B9: shut, a sphere cast from the bay toward the opening hits {(kind.HasBox ? "the door box" : "the moved parked box")}", hitOurs, closedHit);

            // open
            d.SetClosed(false, false);
            yield return WaitFixed(3);
            Physics.SyncTransforms();
            var vehHits = Physics.SphereCastAll(origin, 0.25f, dir, 3f, mask, QueryTriggerInteraction.Ignore).Where(h => h.collider.transform.IsChildOf(root)).OrderBy(x => x.distance).ToList();
            Check($"{tag} B9: open, the same cast hits nothing of the vehicle", vehHits.Count == 0, vehHits.Count == 0 ? "" : $"{vehHits[0].collider.name} at {vehHits[0].distance:F2} m, {vehHits.Count} hits");

            // B10: cargo stand-ins in a banked helicopter
            yield return CargoTest(kind, d, false, true);
            yield return CargoTest(kind, d, false, false);
            yield return CargoTest(kind, d, true, true);
            yield return CargoTest(kind, d, true, false);
        }

        private static IEnumerator WaitFixed(int n) { for (int i = 0; i < n; i++) yield return new WaitForFixedUpdate(); }

        /// <summary>One cargo stand-in (cube or standing capsule) on the bay floor, the helicopter banked 50 degrees to the door side. shut: door closed, expect it to stay in; else open, expect it out.</summary>
        private IEnumerator CargoTest(Kind kind, HeliDoor d, bool capsule, bool shut)
        {
            string tag = $"{kind.Name} B10 {(capsule ? "capsule" : "cube")} {(shut ? "shut" : "open")}";
            var body = d.BodyTransform; var rb = d.GetComponent<Rigidbody>();
            d.SetClosed(shut, false);
            yield return WaitFixed(3);
            var start = rb.rotation;
            var local = capsule
                ? new Vector3(kind == Fit.Big ? 1.07f : 1.48f, FloorTop(kind) + 0.81f, OpeningZ(kind))
                : new Vector3(kind == Fit.Big ? 1.07f : 1.48f, FloorTop(kind) + 0.26f, OpeningZ(kind));
            var go = new GameObject("HeliDoorsCargo");
            go.layer = capsule ? LayerMask.NameToLayer("Ragdoll") : LayerMask.NameToLayer("DynamicObject");
            go.transform.SetPositionAndRotation(body.TransformPoint(local), body.rotation);
            if (capsule) { var cc = go.AddComponent<CapsuleCollider>(); cc.radius = 0.25f; cc.height = 1.6f; cc.direction = 1; }
            else { var bc = go.AddComponent<BoxCollider>(); bc.size = Vector3.one * 0.5f; }
            var crb = go.AddComponent<Rigidbody>(); crb.mass = capsule ? 60f : 20f;
            yield return Wait(0.5f);

            Vector3 sill = new Vector3(WallOuter(kind) - 0.2f, FloorTop(kind), OpeningZ(kind));
            float y0 = body.TransformPoint(sill).y;
            var target = Quaternion.AngleAxis(-50f, body.forward) * start;
            int steps = Mathf.Max(1, Mathf.RoundToInt(2f / Time.fixedDeltaTime));
            for (int i = 1; i <= steps; i++) { yield return new WaitForFixedUpdate(); rb.MoveRotation(Quaternion.Slerp(start, target, i / (float)steps)); }
            int hold = Mathf.RoundToInt(2f / Time.fixedDeltaTime);
            for (int i = 0; i < hold; i++) { yield return new WaitForFixedUpdate(); rb.MoveRotation(target); }
            float y1 = body.TransformPoint(sill).y;
            var lp = body.InverseTransformPoint(go.transform.position);
            bool inside = lp.x < WallOuter(kind) && lp.y > FloorTop(kind) - 0.3f;
            Row(kind.Name, $"{tag}: sill y {y0:F2} -> {y1:F2}, cargo body-local {V(lp)}");
            Check($"{tag}: banking drops the door-side sill (the roll sign is right)", y1 < y0 - 0.2f, $"{y0:F2} -> {y1:F2}");
            Check($"{tag}: the stand-in {(shut ? "stays in" : "ends outside")}", shut ? inside : !inside, $"body-local {V(lp)} (wall outer {WallOuter(kind):F2}, floor {FloorTop(kind):F2})");
            UnityEngine.Object.Destroy(go);
            rb.MoveRotation(start); rb.rotation = start;
            yield return WaitFixed(3);
        }


        // ================================================================== stage 3: buttons (B11 to B13) and the button pictures

        private static readonly FieldInfo NearbyField = AccessTools.Field(typeof(PlayerControllerInteractor), "nearbyAction");
        private static readonly FieldInfo RequestingField = AccessTools.Field(typeof(PlayerControllerInteractor), "bRequestEnterExit");
        private static readonly MethodInfo RequestEnterMethod = AccessTools.Method(typeof(PlayerControllerInteractor), "RequestEnter", new[] { typeof(IActionEnterExitInteract) });

        private static object Nearby(PlayerController pc) => NearbyField.GetValue(pc.GetPlayerControllerInteractor());

        /// <summary>The interactor's key path: the same checks its UpdateActions makes, then its private RequestEnter.</summary>
        private static bool PressInteract(PlayerController pc)
        {
            var it = pc.GetPlayerControllerInteractor();
            if (!it.IsActionEnterExitNear() || !it.IsAllowedToActionInteract() || (bool)RequestingField.GetValue(it)) return false;
            RequestEnterMethod.Invoke(it, new[] { Nearby(pc) });
            return true;
        }

        private static IEnumerator Targeted(ModInteractable h, ModPlayer p, PlayerController pc, float seconds, Outcome got)
        {
            got.Ok = false;
            float t0 = Now;
            while (Now - t0 < seconds)
            {
                var rc = pc.GetPlayerCharacter() ? pc.GetPlayerCharacter().GetRagdollController() : null;
                if (rc && (!rc.IsActiveRagdoll() || rc.IsKnockedout())) rc.Wakeup(true);
                if (h.IsTargetedBy(p)) { got.Ok = true; got.Seconds = Now - t0; yield break; }
                yield return new WaitForSecondsRealtime(0.25f);
            }
        }

        private static void PutPlayer(PlayerController pc, Vector3 feet, Vector3 facing)
        {
            var ch = pc.GetPlayerCharacter();
            if (ch) ch.SetPlayerPositionAndRotation(feet, Quaternion.LookRotation(new Vector3(facing.x, 0f, facing.z)), true);
        }

        private static bool GroundBelow(Vector3 from, Transform ignoreRoot, out float y)
        {
            var hits = Physics.RaycastAll(from, Vector3.down, 6f, ~0, QueryTriggerInteraction.Ignore);
            Array.Sort(hits, (a, b) => a.distance.CompareTo(b.distance));
            foreach (var h in hits)
            {
                if (h.collider.transform.IsChildOf(ignoreRoot)) continue;
                var l = LayerMask.LayerToName(h.collider.gameObject.layer);
                if (l == "Ragdoll" || l == "OnlyRagdoll") continue;
                y = h.point.y; return true;
            }
            y = 0f; return false;
        }

        private static GameObject _testFloor;
        private static void DestroyTestFloor() { if (_testFloor) UnityEngine.Object.Destroy(_testFloor); _testFloor = null; }

        private IEnumerator KindRun3(Kind kind)
        {
            try { yield return KindRun3Inner(kind); }
            finally { DestroyTestFloor(); }
        }

        private static Vector3 _testFloorTop;

        /// <summary>A clear flat test floor on a layer that ragdoll hits ignore; its top goes to _testFloorTop. On failure the check is recorded and _testFloor stays null.</summary>
        private IEnumerator MakeTestFloor(PlayerController pc, string tag, Outcome o)
        {
            DestroyTestFloor();
            int floorLayer = 0;
            foreach (var fh in Physics.RaycastAll(_home + Vector3.up * 2f, Vector3.down, 20f, ~0, QueryTriggerInteraction.Ignore).OrderBy(x => x.distance))
            {
                var ln = LayerMask.LayerToName(fh.collider.gameObject.layer);
                if (ln == "Ragdoll" || ln == "OnlyRagdoll") continue;
                floorLayer = fh.collider.gameObject.layer; break;
            }
            var fc = _home + new Vector3(0f, 40f, -80f);
            bool clear = false; string clearDetail = "";
            for (int tries = 0; tries < 4 && !clear; tries++)
            {
                var hits = Physics.OverlapBox(fc + Vector3.up * 6.1f, new Vector3(20f, 6f, 20f), Quaternion.identity, ~0, QueryTriggerInteraction.Ignore)
                    .Where(c => !(pc.GetPlayerCharacter() && c.transform.IsChildOf(pc.GetPlayerCharacter().transform))).ToList();
                if (hits.Count == 0) { clear = true; clearDetail = $"floor top y {fc.y:F1}"; break; }
                clearDetail = "blocked by " + string.Join(", ", hits.Take(3).Select(c => c.name));
                fc += Vector3.up * 20f;
            }
            Check($"{tag}: a clear flat test floor", clear, clearDetail);
            if (!clear) yield break;
            _testFloor = new GameObject("HD.TestFloor");
            _testFloor.transform.position = fc;
            _testFloor.layer = floorLayer;
            var fbox = _testFloor.AddComponent<BoxCollider>(); fbox.center = new Vector3(0f, -0.5f, 0f); fbox.size = new Vector3(40f, 1f, 40f);
            _testFloorTop = fc;
            yield return Frames(2);
            o.Ok = true;
        }

        private IEnumerator KindRun3Inner(Kind kind)
        {
            string tag = kind.Name;
            var pc = LocalPc(); var p1 = Net.PlayerFor(pc);
            Check($"{tag} B11: a local player to press with", pc && p1 != null);
            if (!pc || p1 == null) yield break;
            var fo = new Outcome();
            yield return MakeTestFloor(pc, $"{tag} B11", fo);
            if (!fo.Ok) yield break;
            var ground = _testFloorTop;
            var h = new Holder();
            yield return SpawnKind(kind, ground + Vector3.up * 0.05f, h);
            if (!h.Go) { Check($"{tag} B11: spawned", false); yield break; }
            var ready = new Outcome();
            yield return WaitReady(h.Go, ready);
            var d = h.Go.GetComponent<HeliDoor>();
            Check($"{tag} B11: set up", ready.Ok);
            if (!ready.Ok) { DestroyVehicle(h.Go); yield break; }
            Wake(h.Go);
            yield return WaitPinned(d, 10f);
            Check($"{tag} B11: pinned", d.Pinned);
            float t0 = Now;
            while ((d.ButtonIn == null || d.ButtonOut == null) && Now - t0 < 30f) yield return null;
            Check($"{tag} B11: door button art ready ({DoorButton.ArtKey})", DoorButton.ArtReady && d.ButtonIn != null && d.ButtonOut != null);
            if (d.ButtonIn == null || d.ButtonOut == null) { DestroyVehicle(h.Go); yield break; }
            yield return Frames(3);
            var body = d.BodyTransform;
            int veh = LayerMask.NameToLayer("Vehicle");
            var specs = new[] { kind.Inside, kind.Outside };
            var btns = new[] { d.ButtonIn, d.ButtonOut };
            var names = new[] { "inside", "outside" };
            for (int i = 0; i < 2; i++)
            {
                var b = btns[i]; var sp = specs[i];
                Check($"{tag} B11 {names[i]}: root exists, cap stands off the plate by over 2 cm", b.Root && b.CapOffset() > 0.02f, $"{b.CapOffset():F3} m");
                float off = (b.BackFaceBody() - sp.WallPoint).magnitude;
                Check($"{tag} B11 {names[i]}: plate back face within 1 mm of the wall point", off < 0.001f, $"{off * 1000f:F2} mm");
                float face = Vector3.Angle(body.InverseTransformDirection(b.Plate.TransformDirection((b.Cap.position - b.Plate.position).normalized)), sp.Facing);
                Row(tag, $"{names[i]} cap points {face:F1} deg off the facing, back face {V(b.BackFaceBody())}, cap {V(body.InverseTransformPoint(b.Cap.position))}");
                var upBody = body.InverseTransformDirection(b.Plate.TransformDirection(b.UpLocal));
                var wantUp = Vector3.ProjectOnPlane(Vector3.up, sp.Facing);
                float upAng = Vector3.Angle(upBody, wantUp);
                Check($"{tag} B11 {names[i]}: plate upright", upAng < 1f, $"{upAng:F2} deg");
                var pbox = b.Plate.GetComponent<BoxCollider>() ?? b.Plate.GetComponentInChildren<BoxCollider>(true);
                Row(tag, $"{names[i]} plate box size {(pbox ? V(pbox.size) : "none")}");
                Check($"{tag} B11 {names[i]}: cap on layer Vehicle with a GrabInteract", b.Cap.gameObject.layer == veh && b.Grab);
                var it = b.Interactable;
                Check($"{tag} B11 {names[i]}: F interaction active, no error, range 0.8", it != null && it.Active && it.Error == null && it.PriorityRange.HasValue && Mathf.Abs(it.PriorityRange.Value - 0.8f) < 1e-4f, it != null ? it.ToString() : "none");
                foreach (var eg in b.EasyGrabs)
                {
                    var ov = Startup.EasyGrabOverrideRef != null ? Startup.EasyGrabOverrideRef(eg) : null;
                    Check($"{tag} B11 {names[i]}: EasyPlayerGrab override null or inside its own plate", ov == null || ov.IsChildOf(b.Plate), ov ? ov.name : "null");
                }
                Row(tag, $"{names[i]} button: {b.EasyGrabs.Length} EasyPlayerGrab kept, {b.Stripped} components stripped, {b.Boxes.Count} boxes enabled={b.Boxes.All(x => x && x.enabled)}");
            }
            Check($"{tag} B11: no HeliDoors.Staging object left", GameObject.Find("HeliDoors.Staging") == null);

            // D: button pictures, door shut
            d.SetClosed(true, false);
            yield return Frames(3);
            for (int i = 0; i < 2; i++)
            {
                var sp = specs[i];
                var wall = body.TransformPoint(sp.WallPoint);
                var outDir = body.TransformDirection(sp.Facing);
                var side = Vector3.Cross(Vector3.up, outDir).normalized;
                yield return Snap($"{tag}-btn-{names[i]}-close", wall + outDir * 0.9f + side * 0.25f + Vector3.up * 0.15f, wall + outDir * 0.05f, 50f);
                yield return Snap($"{tag}-btn-{names[i]}-mid", wall + outDir * 2.4f + side * 0.9f + Vector3.up * 0.4f, wall, 55f);
            }
            d.SetClosed(false, false);
            yield return Frames(3);

            // B12: grab
            var hand = pc.GetPlayerCharacter() ? pc.GetPlayerCharacter().GetComponentsInChildren<RagdollHandJoint>(true).FirstOrDefault() : null;
            Check($"{tag} B12: a hand joint to grab with", hand);
            if (hand)
            {
                bool before = d.Closed;
                bool err = false;
                try { d.ButtonIn.Grab.OnPlayerArmGrab(pc.GetPlayerCharacter(), hand); } catch (Exception e) { err = true; Row("err", "grab: " + e); }
                yield return Frames(2);
                var anim = d.ButtonIn.Root.GetComponent<Animation>();
                Check($"{tag} B12: grab flips the state, plays the press, no exception", !err && d.Closed != before && anim.isPlaying, $"closed {before} -> {d.Closed}, playing {anim.isPlaying}");
                bool mid = d.Closed;
                try { d.ButtonOut.Grab.OnPlayerArmGrab(pc.GetPlayerCharacter(), hand); } catch (Exception) { }
                yield return Frames(2);
                Check($"{tag} B12: a second grab within 2 s is refused (either button)", !d.ButtonIn.Grab.IsGrabbable() && !d.ButtonOut.Grab.IsGrabbable() && d.Closed == mid);
                yield return UntilNotMoving(d, 4f);
                yield return Wait(2.2f);
            }

            // B13: F, inside then outside
            for (int i = 0; i < 2; i++)
            {
                var b = btns[i]; var sp = specs[i];
                var stand = body.TransformPoint(sp.WallPoint + sp.Facing * 0.65f);
                float y;
                if (i == 0) y = body.TransformPoint(new Vector3(0f, FloorTop(kind), 0f)).y + 0.02f;
                else if (!GroundBelow(stand + Vector3.up * 0.5f, d.transform, out y)) { Check($"{tag} B13 {names[i]}: ground found below the standing spot", false); continue; }
                else y += 0.02f;
                PutPlayer(pc, new Vector3(stand.x, y, stand.z), -body.TransformDirection(sp.Facing));
                var got = new Outcome();
                var standFeet = new Vector3(stand.x, y, stand.z);
                float tUp = Now; bool replaced = false;
                while (Now - tUp < 6f)
                {
                    yield return new WaitForSecondsRealtime(0.25f);
                    var rc0 = pc.GetPlayerCharacter() ? pc.GetPlayerCharacter().GetRagdollController() : null;
                    if (rc0 && (!rc0.IsActiveRagdoll() || rc0.IsKnockedout())) rc0.Wakeup(true);
                    if (pc.GetPlayerTransform().position.y - y >= 0.35f) break;
                    if (!replaced && Now - tUp > 3f) { replaced = true; PutPlayer(pc, standFeet, -body.TransformDirection(sp.Facing)); }
                }
                yield return Targeted(b.Interactable, p1, pc, 8f, got);
                var hp = pc.GetPlayerTransform().position;
                float flat = new Vector2(hp.x - b.Cap.position.x, hp.z - b.Cap.position.z).magnitude;
                Check($"{tag} B13 {names[i]}: standing beside it, F targets it", got.Ok, $"flat {flat:F2} m, hips {hp.y - y:F2} m up, body-local hips {V(body.InverseTransformPoint(hp))}, nearby {(Nearby(pc) is Component nc && nc ? nc.gameObject.name : "none")}");
                if (!got.Ok) continue;
                bool isCap = Nearby(pc) is Component c2 && c2 && c2.gameObject == b.Cap.gameObject;
                Check($"{tag} B13 {names[i]}: the interactor's target is the cap", isCap);
                bool wasClosed = d.Closed;
                string prompt = b.PromptText;
                Check($"{tag} B13 {names[i]}: prompt reads '{(wasClosed ? "Open door" : "Close door")}'", prompt == (wasClosed ? "Open door" : "Close door"), prompt);
                bool went = PressInteract(pc);
                yield return Frames(2);
                Check($"{tag} B13 {names[i]}: F flips the state", went && d.Closed != wasClosed, $"key {went}, closed {wasClosed} -> {d.Closed}");
                yield return UntilNotMoving(d, 4f);
                yield return Wait(1.2f);
            }
            PutPlayer(pc, _home, Vector3.forward);
            DestroyVehicle(h.Go);
            yield return Frames(10);
            yield return new WaitForSecondsRealtime(5f);
        }

        private static Vector3 GroundBelowPoint(Vector3 p)
        {
            return Physics.Raycast(p + Vector3.up * 2f, Vector3.down, out var hit, 20f, ~0, QueryTriggerInteraction.Ignore) ? hit.point : p - Vector3.up * 1.5f;
        }

        // ================================================================== stage 4: sync, pilot, replacement, late join (B14, B15, B17) and split-screen (C)

        private static readonly MethodInfo RequestExitMethod = AccessTools.Method(typeof(PlayerControllerInteractor), "RequestExit", new[] { typeof(IActionEnterExitInteract) });

        private sealed class Rig { public GameObject Go; public HeliDoor D; }

        /// <summary>Spawn a helicopter of the kind on the ground near <paramref name="around"/>, wait for the door's setup, wake it and wait for the pin.</summary>
        private static IEnumerator SpawnRig(Kind kind, Vector3 around, Rig rig, string why, Action<HawkNetworking.HawkNetworkBehaviour> onSpawn = null, Vector3? at = null)
        {
            var h = new Holder();
            yield return SpawnKind(kind, at ?? GroundBelowPoint(GroundSpawn(around)) + Vector3.up * 0.05f, h, onSpawn);
            rig.Go = h.Go;
            if (!h.Go) { Check($"{kind.Name} {why}: spawned", false); yield break; }
            var ready = new Outcome();
            yield return WaitReady(h.Go, ready);
            rig.D = h.Go.GetComponent<HeliDoor>();
            if (!ready.Ok) { Check($"{kind.Name} {why}: set up", false); yield break; }
            Wake(h.Go);
            yield return WaitPinned(rig.D, 10f);
        }

        private static ActionEnterExitInteract SeatOf(HeliDoor d) => Traverse.Create(d.Vehicle).Field("actionInteract").GetValue<ActionEnterExitInteract>();

        /// <summary>The interactor's private RequestEnter on the helicopter's driver seat; waits up to 5 s for the player to be the driver.</summary>
        private static IEnumerator SeatPlayer(PlayerController pc, HeliDoor d, Outcome o)
        {
            o.Ok = false;
            var act = SeatOf(d);
            if (!act) yield break;
            PutPlayer(pc, d.transform.position + d.transform.right * 4f + Vector3.up * 0.3f, -d.transform.right);
            yield return Frames(5);
            try { RequestEnterMethod.Invoke(pc.GetPlayerControllerInteractor(), new object[] { act }); } catch (Exception e) { Row("err", "seat: " + e.GetType().Name + " " + e.Message); yield break; }
            float t0 = Now;
            while (Now - t0 < 5f && d.Vehicle.GetDriverPlayerController() != pc) yield return null;
            o.Ok = d.Vehicle.GetDriverPlayerController() == pc;
            yield return Frames(5);
        }

        private static IEnumerator Unseat(PlayerController pc, HeliDoor d)
        {
            try { RequestExitMethod.Invoke(pc.GetPlayerControllerInteractor(), new object[] { SeatOf(d) }); } catch (Exception e) { Row("err", "unseat: " + e.GetType().Name + " " + e.Message); }
            float t0 = Now;
            while (Now - t0 < 5f && d && d.Vehicle.GetDriverPlayerController() == pc) yield return null;
            yield return Frames(5);
        }

        private static List<InputHintData> Hints(PlayerController pc)
        {
            var ih = pc.GetPlayerControllerInputHint();
            return ih ? Traverse.Create(ih).Field("validActiveHints").GetValue<List<InputHintData>>() ?? new List<InputHintData>() : new List<InputHintData>();
        }

        private static InputHintData OurHint(PlayerController pc, HeliDoor d) => Hints(pc).FirstOrDefault(x => ReferenceEquals(x.handle, d) && x.actionName == "Vehicle_Special_1");

        private static bool ActionMapEnabled(PlayerController pc, string action)
        {
            var ih = pc.GetPlayerControllerInputHint();
            var rp = ih ? Traverse.Create(ih).Field("player").GetValue<Rewired.Player>() : null;
            if (rp == null) return false;
            int id = Rewired.ReInput.mapping.GetActionId(action);
            foreach (var m in rp.controllers.maps.GetAllMaps())
                if (m.enabled && m.ContainsAction(id)) return true;
            return false;
        }

        private IEnumerator KindRun4(Kind kind)
        {
            DestroyTestFloor();
            string tag = kind.Name;
            var pc = LocalPc(); var p1 = Net.PlayerFor(pc);
            Check($"{tag} B14: a local player", pc && p1 != null);
            if (!pc || p1 == null) yield break;

            // B14: the pilot's action
            var rig = new Rig();
            yield return SpawnRig(kind, _home + new Vector3(0f, 0f, -80f), rig, "B14");
            if (!rig.D || !rig.D.Pinned) { DestroyVehicle(rig.Go); yield break; }
            var d = rig.D;
            Check($"{tag} B14: buttons are shown with the mod on the host (offline)", d.ButtonIn != null && d.ButtonIn.Root.activeSelf && d.ButtonOut != null && d.ButtonOut.Root.activeSelf);
            var seated = new Outcome();
            yield return SeatPlayer(pc, d, seated);
            if (!seated.Ok) Skip($"{tag} B14: pilot checks", "the player did not take the driver's seat in 5 s");
            else
            {
                yield return Wait(0.5f);
                var hint = OurHint(pc, d);
                Check($"{tag} B14: the driver's hint is ours: 'Close door' on Vehicle_Special_1", hint != null && hint.hintText == "Close door", hint != null ? hint.hintText : "none");
                Check($"{tag} B14: the Rewired map holding Vehicle_Special_1 is enabled", ActionMapEnabled(pc, "Vehicle_Special_1"));
                Sync.RequestToggle(d, 0, p1);
                yield return Frames(3);
                Check($"{tag} B14: the pilot key flips the state, the hint turns to 'Open door'", d.Closed && OurHint(pc, d)?.hintText == "Open door", $"closed {d.Closed}, hint {OurHint(pc, d)?.hintText}");
                yield return UntilNotMoving(d, 4f);
                yield return Unseat(pc, d);
                yield return Wait(0.5f);
                Check($"{tag} B14: leaving the seat removes the hint", OurHint(pc, d) == null);
            }
            PutPlayer(pc, _home, Vector3.forward);
            DestroyVehicle(rig.Go);
            yield return Frames(10);
            yield return new WaitForSecondsRealtime(5f);

            // B15a: replacement at rest, the new copy already set up
            var b = new Rig(); var c = new Rig();
            yield return SpawnRig(kind, _home + new Vector3(0f, 0f, -80f), b, "B15a old");
            yield return SpawnRig(kind, _home + new Vector3(25f, 0f, -80f), c, "B15a new");
            if (b.D && c.D)
            {
                var wdo = b.Go.GetComponent<WorldDynamicObject>();
                Check($"{tag} B15a: the helicopter has a WorldDynamicObject", wdo);
                if (wdo)
                {
                    b.D.SetClosed(true, false);
                    yield return Frames(2);
                    try { wdo.OnReplacement(c.D.Vehicle.networkObject); } catch (Exception e) { Row("err", "replace: " + e); }
                    yield return Frames(3);
                    Check($"{tag} B15a: the new copy is closed at T 1, not moving", c.D.Closed && Mathf.Approximately(c.D.T, 1f) && !c.D.Moving, $"closed {c.D.Closed} T {c.D.T:F2} moving {c.D.Moving}");
                    Check($"{tag} B15a: the old copy is inactive", !b.Go.activeInHierarchy);
                }
            }
            DestroyVehicle(b.Go); DestroyVehicle(c.Go);
            yield return Frames(10);
            yield return new WaitForSecondsRealtime(5f);

            // B15b: mid-slide, the new copy not set up yet
            var b2 = new Rig();
            yield return SpawnRig(kind, _home + new Vector3(0f, 0f, -80f), b2, "B15b old");
            if (b2.D)
            {
                var wdo = b2.Go.GetComponent<WorldDynamicObject>();
                if (!wdo) Check($"{tag} B15b: the helicopter has a WorldDynamicObject", false);
                else
                {
                    Sync.HostToggle(b2.D, 1, null);
                    float stamp = Sync.LastToggle[b2.D.Id];
                    float tCall = -1f; uint newId = 0; bool pendingOk = false; (bool Closed, float T) pend = default;
                    var c2 = new Rig();
                    yield return WaitFor(() => b2.D.T >= 0.2f, 3f);
                    yield return SpawnRig(kind, _home + new Vector3(25f, 0f, -80f), c2, "B15b new", nb =>
                    {
                        tCall = b2.D.T;
                        newId = nb.networkObject.GetNetworkID();
                        wdo.OnReplacement(nb.networkObject);
                        pendingOk = Sync.Pending.TryGetValue(newId, out pend);
                    });
                    Check($"{tag} B15b: called mid-slide (T {tCall:F2}) and Pending held the motion", tCall > 0.05f && tCall < 0.97f && pendingOk && pend.Closed && Mathf.Abs(pend.T - tCall) < 0.05f,
                        $"T at call {tCall:F2}, pending {pendingOk} {pend.Closed} {pend.T:F2}");
                    if (c2.D)
                    {
                        Check($"{tag} B15b: the new copy took the motion on and was still moving, its T near the old one's", c2.D.Closed && Mathf.Abs(c2.D.T - tCall) < 0.25f, $"C T {c2.D.T:F2}, closed {c2.D.Closed}, moving {c2.D.Moving}, old call T {tCall:F2}");
                        Check($"{tag} B15b: the throttle stamp carried over", Sync.LastToggle.TryGetValue(c2.D.Id, out var s2) && Mathf.Approximately(s2, stamp), $"{(Sync.LastToggle.TryGetValue(c2.D.Id, out var s3) ? s3.ToString("F2") : "none")} vs {stamp:F2}");
                        bool wasClosed = c2.D.Closed;
                        Sync.HostToggle(c2.D, 1, null);
                        Check($"{tag} B15b: a toggle right after is dropped by the throttle", c2.D.Closed == wasClosed);
                        yield return UntilNotMoving(c2.D, 3f);
                        Check($"{tag} B15b: the new copy reaches T 1", Mathf.Approximately(c2.D.T, 1f), $"T {c2.D.T:F2}");
                    }
                    Sync.Pending.Remove(newId);
                    DestroyVehicle(c2.Go);
                }
            }
            DestroyVehicle(b2.Go);
            yield return Frames(10);
            yield return new WaitForSecondsRealtime(5f);

            // B17: late join through the in-process seams
            var l = new Rig();
            yield return SpawnRig(kind, _home + new Vector3(0f, 0f, -80f), l, "B17");
            if (l.D)
            {
                l.D.SetClosed(true, false);
                const uint Fake = 4000000000u;
                using (var ms = new MemoryStream())
                {
                    using (var w = new BinaryWriter(ms, new System.Text.UTF8Encoding(false), true)) Sync.WriteSnapshot(w, new[] { l.D.Id, Fake });
                    ms.Position = 0;
                    using (var r = new BinaryReader(ms, new System.Text.UTF8Encoding(false), true)) Sync.ApplySnapshot(r);
                }
                Check($"{tag} B17: a snapshot keeps a known door closed and parks an unknown id", l.D.Closed && Mathf.Approximately(l.D.T, 1f) && Sync.Pending.TryGetValue(Fake, out var fp) && fp.Closed && Mathf.Approximately(fp.T, 1f));
                Sync.Pending.Remove(Fake);
                using (var ms = new MemoryStream())
                {
                    using (var w = new BinaryWriter(ms, new System.Text.UTF8Encoding(false), true)) Sync.WriteState(w, l.D.Id, false, true, 1, 0f);
                    ms.Position = 0;
                    using (var r = new BinaryReader(ms, new System.Text.UTF8Encoding(false), true)) Sync.ApplyState(r);
                }
                yield return Frames(3);
                Check($"{tag} B17: a state message opens it with motion", !l.D.Closed && l.D.T < 1f && l.D.Moving, $"closed {l.D.Closed} T {l.D.T:F2} moving {l.D.Moving}");
                yield return UntilNotMoving(l.D, 3f);
                var dd = new Rig();
                yield return SpawnRig(kind, _home + new Vector3(25f, 0f, -80f), dd, "B17 D", nb => { Sync.Pending[nb.networkObject.GetNetworkID()] = (true, 1f); });
                Check($"{tag} B17: a helicopter spawned with a pending closed state starts closed without animating", dd.D && dd.D.Closed && Mathf.Approximately(dd.D.T, 1f) && !dd.D.Moving, dd.D ? $"closed {dd.D.Closed} T {dd.D.T:F2}" : "no door");
                DestroyVehicle(dd.Go);
            }
            DestroyVehicle(l.Go);
            yield return Frames(10);
            yield return new WaitForSecondsRealtime(5f);
        }

        /// <summary>C: two local players, one in each helicopter. Each keeps its own hint; player 2's pilot key and F work.</summary>
        private IEnumerator SplitRun()
        {
            try { yield return SplitRunInner(); }
            finally { DestroyTestFloor(); }
        }

        private IEnumerator SplitRunInner()
        {
            var pc1 = LocalPc(); var big = new Rig(); var res = new Rig();
            var fo = new Outcome();
            yield return MakeTestFloor(pc1, "C", fo);
            if (!fo.Ok) yield break;
            yield return SpawnRig(Fit.Big, _home + new Vector3(0f, 0f, -80f), big, "C", at: _testFloorTop + Vector3.up * 0.05f);
            yield return SpawnRig(Fit.Rescue, _home + new Vector3(30f, 0f, -80f), res, "C");
            if (!big.D || !res.D) { DestroyVehicle(big.Go); DestroyVehicle(res.Go); yield break; }
            var joined = new Outcome();
            yield return JoinLocalPlayer(joined);
            Check("C: a second local player joined", joined.Ok);
            var pc2 = LastJoined;
            if (!joined.Ok || !pc2) { yield return DropJoinedPlayers(); DestroyVehicle(big.Go); DestroyVehicle(res.Go); yield break; }
            var p2 = Net.PlayerFor(pc2);
            var s1 = new Outcome(); var s2 = new Outcome();
            yield return SeatPlayer(pc1, big.D, s1);
            yield return SeatPlayer(pc2, res.D, s2);
            if (!s1.Ok || !s2.Ok) Skip("C: split-screen pilot checks", $"seating failed (player 1 {s1.Ok}, player 2 {s2.Ok})");
            else
            {
                yield return Wait(0.5f);
                Check("C: each player's hint component holds only its own helicopter's hint",
                    OurHint(pc1, big.D) != null && OurHint(pc1, res.D) == null && OurHint(pc2, res.D) != null && OurHint(pc2, big.D) == null);
                Sync.RequestToggle(res.D, 0, p2);
                yield return Frames(3);
                Check("C: player 2's pilot key closes the Rescue only", res.D.Closed && !big.D.Closed && OurHint(pc2, res.D)?.hintText == "Open door" && OurHint(pc1, big.D)?.hintText == "Close door");
                yield return UntilNotMoving(res.D, 4f);
                yield return Unseat(pc2, res.D);
            }
            // F for player 2 on Big's inside button
            if (big.D.ButtonIn != null)
            {
                var body = big.D.BodyTransform; var sp = Fit.Big.Inside;
                var stand = body.TransformPoint(sp.WallPoint + sp.Facing * 0.65f);
                float y = body.TransformPoint(new Vector3(0f, FloorTop(Fit.Big), 0f)).y + 0.02f;
                var toButton = -body.TransformDirection(sp.Facing);
                var standFeet2 = new Vector3(stand.x, y, stand.z);
                PutPlayer(pc2, standFeet2, toButton);
                float tUp2 = Now; bool replaced2 = false;
                while (Now - tUp2 < 6f)
                {
                    yield return new WaitForSecondsRealtime(0.25f);
                    var rc2 = pc2.GetPlayerCharacter() ? pc2.GetPlayerCharacter().GetRagdollController() : null;
                    if (rc2 && (!rc2.IsActiveRagdoll() || rc2.IsKnockedout())) rc2.Wakeup(true);
                    if (pc2.GetPlayerTransform().position.y - y >= 0.35f) break;
                    if (!replaced2 && Now - tUp2 > 3f) { replaced2 = true; PutPlayer(pc2, standFeet2, toButton); }
                }
                // face the button (owner: player 2 did not face it): turn the standing character toward it
                {
                    var hp2 = pc2.GetPlayerTransform().position;
                    var dir = Vector3.ProjectOnPlane(big.D.ButtonIn.Cap.position - hp2, Vector3.up);
                    if (dir.sqrMagnitude > 1e-4f) PutPlayer(pc2, new Vector3(hp2.x, y, hp2.z), dir);
                    yield return Wait(0.3f);
                    Row("C", $"player 2 hips {V(pc2.GetPlayerTransform().position)}, forward {V(pc2.GetPlayerTransform().forward)}, to button {V(dir.normalized)}");
                }
                var got = new Outcome();
                yield return Targeted(big.D.ButtonIn.Interactable, p2, pc2, 8f, got);
                Check("C: player 2 is targeting Big's inside button", got.Ok);
                if (got.Ok)
                {
                    var nearby2 = Nearby(pc2) as Component;
                    bool isCap = nearby2 && nearby2.gameObject == big.D.ButtonIn.Cap.gameObject;
                    float flat2 = Vector3.ProjectOnPlane(pc2.GetPlayerTransform().position - big.D.ButtonIn.Cap.position, Vector3.up).magnitude;
                    string nearName = nearby2 ? nearby2.name : "none";
                    Check("C: player 2's interactor target is Big's inside cap", isCap, $"nearby {nearName}, hips-to-cap flat {flat2:F2} m");
                }
                if (got.Ok && Nearby(pc2) is Component cc2 && cc2 && cc2.gameObject == big.D.ButtonIn.Cap.gameObject)
                {
                    bool before = big.D.Closed;
                    float flatF = Vector3.ProjectOnPlane(pc2.GetPlayerTransform().position - big.D.ButtonIn.Cap.position, Vector3.up).magnitude;
                    bool went = PressInteract(pc2);
                    yield return Wait(0.5f);
                    Check("C: player 2's F flips Big's door", went && big.D.Closed != before, $"nearby {cc2.name}, hips-to-cap flat {flatF:F2} m, key {went}, closed {before} -> {big.D.Closed}, T {big.D.T:F2}, throttled {Sync.Throttled(big.D)}, hostReady {Sync.HostReady}");
                    yield return UntilNotMoving(big.D, 4f);
                }
            }
            yield return Unseat(pc1, big.D);
            PutPlayer(pc1, _home, Vector3.forward);
            yield return DropJoinedPlayers();
            DestroyVehicle(big.Go); DestroyVehicle(res.Go);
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
