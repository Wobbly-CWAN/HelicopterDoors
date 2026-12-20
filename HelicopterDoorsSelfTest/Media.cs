// Mode "Media = true" (CFG='Media = true'): the five README/CWAN pictures at 1920x1080, daylight, clear weather, taken from the real screen
// with the main camera moved by this test (so post-processing is in, and the game's own F prompt shows in d and e). Files go to
// HelicopterDoors-shots/media-*.png.
using System;
using System.Collections;
using System.IO;
using System.Linq;
using HarmonyLib;
using HelicopterDoors;
using ModdingToolkit;
using ModdingToolkit.Testing;
using UnityEngine;
using Lut = DigitalRuby.SimpleLUT.SimpleLUT;

namespace HelicopterDoorsSelfTest
{
    public partial class SelfTest
    {
        private static bool _camOn; private static Vector3 _camPos; private static Quaternion _camRot; private static float _camFov = 45f;
        private static void OnPreCull(Camera c)
        {
            if (!_camOn || c != Camera.main) return;
            c.transform.SetPositionAndRotation(_camPos, _camRot);
            c.fieldOfView = _camFov;
        }

        private static System.Collections.Generic.List<Canvas> _hidden = new System.Collections.Generic.List<Canvas>();
        /// <summary>Hide (false) or restore (true) the screen-space canvases: the world pictures a to c show no HUD.</summary>
        private static void Hud(bool on)
        {
            if (on) { foreach (var c in _hidden) if (c) c.enabled = true; _hidden.Clear(); return; }
            foreach (var c in UnityEngine.Object.FindObjectsOfType<Canvas>()) if (c.enabled && c.renderMode != RenderMode.WorldSpace) { _hidden.Add(c); c.enabled = false; }
        }

        private IEnumerator Media(string name, Vector3 eye, Vector3 look, float fov)
        {
            _camPos = eye; _camRot = Quaternion.LookRotation(look - eye, Vector3.up); _camFov = fov; _camOn = true;
            yield return Frames(4);
            yield return new WaitForEndOfFrame();
            Texture2D tex = null;
            try
            {
                tex = ScreenCapture.CaptureScreenshotAsTexture();
                Directory.CreateDirectory(ShotDir);
                var file = System.IO.Path.Combine(ShotDir, $"media-{name}.png");
                File.WriteAllBytes(file, tex.EncodeToPNG());
                Info($"media {name} {tex.width}x{tex.height} screenshot {file}");
            }
            catch (Exception e) { Row("err", $"media {name}: {e}"); }
            finally { if (tex) UnityEngine.Object.Destroy(tex); }
        }

        /// <summary>Ground top of a flat, clear 28 m square near home (grid of 7x7 heights within 0.6 m, nothing standing in the box above it), or false.</summary>
        private bool FindFlatSpot(PlayerController pc, out Vector3 top)
        {
            top = default; float best = 9f; bool found = false;
            for (int r = 0; r < 3; r++)
                for (int a = 0; a < 12; a++)
                {
                    float ang = a * 30f * Mathf.Deg2Rad, dist = 40f + r * 45f;
                    var c = _home + new Vector3(Mathf.Cos(ang), 0f, Mathf.Sin(ang)) * dist;
                    float lo = 1e9f, hi = -1e9f; bool ok = true;
                    for (int i = -3; i <= 3 && ok; i++)
                        for (int j = -3; j <= 3 && ok; j++)
                        {
                            var o = c + new Vector3(i * 4f, 60f, j * 4f);
                            var hit = Physics.RaycastAll(o, Vector3.down, 140f, ~0, QueryTriggerInteraction.Ignore).OrderBy(h => h.distance)
                                .Where(h => { var l = LayerMask.LayerToName(h.collider.gameObject.layer); return l != "Ragdoll" && l != "OnlyRagdoll"; }).Cast<RaycastHit?>().FirstOrDefault();
                            if (hit == null) { ok = false; break; }
                            lo = Mathf.Min(lo, hit.Value.point.y); hi = Mathf.Max(hi, hit.Value.point.y);
                        }
                    if (!ok) continue;
                    Row("media", $"candidate {r}/{a}: height range {hi - lo:F2} m");
                    if (hi - lo > 1.2f || hi - lo >= best) continue;
                    var mid = new Vector3(c.x, (lo + hi) * 0.5f, c.z);
                    var over = Physics.OverlapBox(mid + Vector3.up * 5.5f, new Vector3(14f, 4.5f, 14f), Quaternion.identity, ~0, QueryTriggerInteraction.Ignore)
                        .Where(x => !(pc.GetPlayerCharacter() && x.transform.IsChildOf(pc.GetPlayerCharacter().transform))).ToList();
                    if (over.Count > 0) continue;
                    best = hi - lo; top = new Vector3(c.x, hi, c.z); found = true;
                }
            return found;
        }

        private IEnumerator MediaRun()
        {
            var luts = UnityEngine.Object.FindObjectsOfType<Lut>(true);
            Check("screen: brightness and contrast neutral", luts.Length > 0 && luts.All(l => Mathf.Abs(l.Brightness) < 1e-4f && Mathf.Abs(l.Contrast) < 1e-4f));
            Check("Helicopter Doors is on", Plugin.On);
            var pc = LocalPc(); var p1 = pc ? Net.PlayerFor(pc) : null;
            Check("a local player", pc && p1 != null);
            if (!Plugin.On || !pc || p1 == null) yield break;
            _home = pc.GetPlayerTransform().position;
            Camera.onPreCull += OnPreCull;
            try { yield return MediaInner(pc, p1); }
            finally { Hud(true); Camera.onPreCull -= OnPreCull; _camOn = false; Time.timeScale = 1f; DestroyTestFloor(); }
        }

        private IEnumerator MediaInner(PlayerController pc, ModPlayer p1)
        {
            Screen.SetResolution(1920, 1080, FullScreenMode.Windowed);
            var dnc = DayNightCycle.Instance;
            AccessTools.Field(typeof(DayNightCycle), "startTimeOfDay").SetValue(dnc, 70f);
            dnc.ApplyStartTimeOfDay();
            dnc.SetSpeed(0f);
            UnitySingleton<WeatherSystem>.Instance.ServerSetWeatherByIndex(0, true, float.MaxValue);
            yield return new WaitForSecondsRealtime(4f);
            Check("window is 1920x1080", Screen.width == 1920 && Screen.height == 1080, $"{Screen.width}x{Screen.height}");

            Vector3 spot;
            bool natural = FindFlatSpot(pc, out spot);
            Row("media", natural ? $"flat natural spot {V(spot)}" : "no flat natural spot; using the test floor");
            if (natural)
            {
                // The terrain under the picture isn't dead flat: a thin invisible floor at its highest point keeps the skids level and the player upright.
                var fl = new GameObject("HD.TestFloor"); fl.transform.position = spot;
                var lay = Physics.RaycastAll(spot + Vector3.up * 2f, Vector3.down, 6f, ~0, QueryTriggerInteraction.Ignore).OrderBy(x => x.distance).FirstOrDefault();
                fl.layer = lay.collider ? lay.collider.gameObject.layer : 0;
                var fb = fl.AddComponent<BoxCollider>(); fb.center = new Vector3(0f, -0.5f, 0f); fb.size = new Vector3(30f, 1f, 30f);
                _testFloor = fl;
                yield return Frames(2);
            }
            else
            {
                var fo = new Outcome();
                yield return MakeTestFloor(pc, "media", fo);
                if (!fo.Ok) yield break;
                spot = _testFloorTop;
            }
            var away = spot + new Vector3(60f, 0f, 60f);   // the player waits far from the picture

            foreach (var kind in new[] { Fit.Big, Fit.Rescue })
            {
                string tag = kind.Name;
                PutPlayer(pc, GroundBelowPoint(away + Vector3.up * 20f) + Vector3.up * 0.1f, Vector3.forward);
                var h = new Holder();
                yield return SpawnKind(kind, spot + Vector3.up * 0.05f, h);
                if (!h.Go) { Check($"{tag}: spawned", false); continue; }
                var ready = new Outcome();
                yield return WaitReady(h.Go, ready);
                var d = h.Go.GetComponent<HeliDoor>();
                Check($"{tag}: set up", ready.Ok);
                if (!ready.Ok) { DestroyVehicle(h.Go); continue; }
                Wake(h.Go);
                yield return WaitPinned(d, 10f);
                float t0 = Now;
                while ((d.ButtonIn == null || d.ButtonOut == null) && Now - t0 < 30f) yield return null;
                Check($"{tag}: pinned and buttons ready", d.Pinned && d.ButtonIn != null && d.ButtonOut != null);
                if (!d.Pinned) { DestroyVehicle(h.Go); continue; }
                yield return Wait(3f);   // let it settle on the ground

                var root = d.transform; var body = d.BodyTransform;
                var boxC = (kind.DoorMin + kind.DoorMax) * 0.5f;
                float s = Mathf.Sign(boxC.x);
                float openC = (kind.OpenMinZ + kind.OpenMaxZ) * 0.5f;
                var c = root.TransformPoint(new Vector3(boxC.x, boxC.y, openC));
                Vector3 R = root.right * s, Fw = root.forward;
                var rends = h.Go.GetComponentsInChildren<MeshRenderer>().Where(r => r.enabled && r.bounds.size.magnitude < 40f).ToList();
                var bnd = rends[0].bounds; foreach (var r in rends) bnd.Encapsulate(r.bounds);
                float dist = bnd.extents.magnitude * 2.3f;
                Row("media", $"{tag}: bounds centre {V(bnd.center)} size {V(bnd.size)}, door centre {V(c)}");

                d.SetClosed(true, false);
                yield return Wait(1.5f);
                // a (Big) and b (Rescue): the whole helicopter, door shut, door side toward the camera, from forward of the door
                var look = Vector3.Lerp(bnd.center, c, 0.5f);
                Hud(false);
                yield return Media(kind == Fit.Big ? "a-cargo-door-shut" : "b-rescue-door-shut", look + R * dist * 0.88f + Fw * dist * 0.28f + Vector3.up * dist * 0.12f, look, 42f);
                Hud(true);

                if (kind == Fit.Big)
                {
                    // c: the door mid-slide, a closer three-quarter view
                    d.SetClosed(false, false);
                    yield return Wait(0.5f);
                    Sync.HostToggle(d, 1, null);
                    t0 = Now;
                    while (d.T < 0.40f && Now - t0 < 3f) yield return null;
                    Time.timeScale = 0f;
                    Row("media", $"{tag}: mid-slide T {d.T:F2}");
                    Hud(false);
                    yield return Media("c-door-mid-slide", c + R * 5.5f + Fw * 5.5f + Vector3.up * 1.0f, c, 45f);
                    Hud(true);
                    Time.timeScale = 1f;
                    yield return UntilNotMoving(d, 4f);
                    yield return Wait(0.5f);

                    // d (inside, door open: "Close door") and e (outside, door shut: "Open door")
                    for (int i = 0; i < 2; i++)
                    {
                        var b = i == 0 ? d.ButtonIn : d.ButtonOut; var sp = i == 0 ? kind.Inside : kind.Outside;
                        d.SetClosed(i == 1, false);
                        yield return Wait(1.5f);
                        var wall = body.TransformPoint(sp.WallPoint);
                        var outDir = body.TransformDirection(sp.Facing);
                        var stand = body.TransformPoint(sp.WallPoint + sp.Facing * 0.65f);
                        float y;
                        if (i == 0) y = body.TransformPoint(new Vector3(0f, FloorTop(kind), 0f)).y + 0.02f;
                        else if (!GroundBelow(stand + Vector3.up * 0.5f, d.transform, out y)) { Check("e: ground found below the standing spot", false); continue; }
                        else y += 0.02f;
                        var feet = new Vector3(stand.x, y, stand.z);
                        var faceDir = -body.TransformDirection(sp.Facing);
                        PutPlayer(pc, feet, faceDir);
                        float tUp = Now; bool replaced = false;
                        while (Now - tUp < 6f)
                        {
                            yield return new WaitForSecondsRealtime(0.25f);
                            var rc0 = pc.GetPlayerCharacter() ? pc.GetPlayerCharacter().GetRagdollController() : null;
                            if (rc0 && (!rc0.IsActiveRagdoll() || rc0.IsKnockedout())) rc0.Wakeup(true);
                            if (pc.GetPlayerTransform().position.y - y >= 0.35f) break;
                            if (!replaced && Now - tUp > 3f) { replaced = true; PutPlayer(pc, feet, faceDir); }
                        }
                        var got = new Outcome();
                        yield return Targeted(b.Interactable, p1, pc, 8f, got);
                        string nm = i == 0 ? "d-inside-button-prompt" : "e-outside-button";
                        Check($"{nm}: the player is targeting the button", got.Ok, $"prompt '{b.PromptText}', nearby {(Nearby(pc) is Component nc && nc ? nc.name : "none")}");
                        yield return Wait(0.6f);
                        var side = Vector3.Cross(Vector3.up, outDir).normalized;
                        var hp = pc.GetPlayerTransform().position;
                        var eye = hp + outDir * 1.7f + side * 0.55f + Vector3.up * 1.6f;
                        yield return Media(nm, eye, wall + Vector3.up * 0.05f - outDir * 0.1f, 55f);
                        Row("media", $"{nm}: hips {V(hp)}, wall {V(wall)}");
                    }
                }
                _camOn = false;
                PutPlayer(pc, _home, Vector3.forward);
                DestroyVehicle(h.Go);
                yield return Frames(10);
                yield return new WaitForSecondsRealtime(3f);
            }
        }
    }
}
