using System;
using System.Collections.Generic;
using FMODUnity;
using ModdingToolkit;
using UnityEngine;
using UnityEngine.AddressableAssets;
using UnityEngine.ResourceManagement.AsyncOperations;

namespace HelicopterDoors
{
    /// <summary>The button art (loaded once from a vehicle prefab) and one look-alike button on a helicopter.</summary>
    internal sealed class DoorButton
    {
        private static readonly string[] Keys = { "Vehicle_DeliveryTruck", "Vehicle_Ambulance", "Vehicle_FireTruck" };
        private static AsyncOperationHandle<GameObject> _handle; // kept for the whole process: our copies share the prefab's meshes and materials
        internal static bool ArtReady { get; private set; }
        internal static string ArtKey { get; private set; }
        internal static Transform PlateSource { get; private set; }
        internal static AnimationClip PressClip { get; private set; }

        private static Plugin _mod;

        // ------------------------------------------------------------------ art

        internal static void LoadArt(Plugin mod)
        {
            _mod = mod;
            TryKey(0);
        }

        private static void TryKey(int i)
        {
            var log = _mod.LogSource;
            if (i >= Keys.Length) { log.LogWarning("door buttons off: no button art found"); return; }
            try
            {
                var h = Addressables.LoadAssetAsync<GameObject>(Keys[i]);
                h.Completed += op =>
                {
                    try
                    {
                        if (op.Status == AsyncOperationStatus.Succeeded && op.Result && Find(op.Result, Keys[i])) { _handle = op; return; }
                        log.LogDebug($"button art: {Keys[i]} unusable ({op.Status})");
                    }
                    catch (Exception e) { log.LogDebug($"button art: {Keys[i]}: {e.Message}"); }
                    TryKey(i + 1);
                };
            }
            catch (Exception e) { log.LogDebug($"button art: {Keys[i]}: {e.Message}"); TryKey(i + 1); }
        }

        private static bool Find(GameObject prefab, string key)
        {
            foreach (var b in prefab.GetComponentsInChildren<TouchInteractButton>(true))
            {
                var plate = b.transform.Find("ButtonPlate");
                if (!plate) continue;
                var cap = plate.Find("Button");
                if (!cap || !cap.GetComponent<GrabInteract>()) continue;
                var anim = b.GetComponent<Animation>();
                if (!anim || !anim.clip) continue;
                PlateSource = plate; PressClip = anim.clip; ArtKey = key; ArtReady = true;
                _mod.LogSource.LogInfo($"door button art from {key}");
                return true;
            }
            return false;
        }

        // ------------------------------------------------------------------ one button

        private readonly HeliDoor _door;
        private readonly int _source;
        private readonly ButtonSpec _spec;
        internal GameObject Root { get; private set; }
        internal Transform Plate { get; private set; }
        internal Transform Cap { get; private set; }
        internal GrabInteract Grab { get; private set; }
        internal ModInteractable Interactable { get; private set; }
        internal readonly List<BoxCollider> Boxes = new List<BoxCollider>();
        internal EasyPlayerGrab[] EasyGrabs = new EasyPlayerGrab[0];
        internal int Stripped;
        private Animation _anim;
        internal Vector3 UpLocal;     // plate-local unit axis that points up on the plate
        private Vector3 _thinLocal;   // plate-local unit axis, signed towards the cap
        private BoxCollider _plateBox;

        private DoorButton(HeliDoor door, int source, ButtonSpec spec) { _door = door; _source = source; _spec = spec; }

        internal static DoorButton Build(HeliDoor door, ButtonSpec spec, int source)
        {
            var b = new DoorButton(door, source, spec);
            b.Make();
            return b;
        }

        private static bool Keep(Component c) =>
            c is Transform || c is MeshFilter || c is MeshRenderer || c is BoxCollider || c is GrabInteract || c is EasyPlayerGrab;

        private void Make()
        {
            var body = _door.BodyTransform;
            Root = new GameObject(_source == 1 ? "HeliDoors.ButtonIn" : "HeliDoors.ButtonOut") { layer = LayerMask.NameToLayer("Vehicle") };
            Root.transform.SetParent(body, false);
            _anim = Root.AddComponent<Animation>();
            _anim.AddClip(PressClip, PressClip.name);
            _anim.clip = _anim.GetClip(PressClip.name);
            _anim.playAutomatically = false;

            // copy the plate inactive, so nothing on it wakes up on the helicopter's rigidbody before it's cleaned
            var staging = new GameObject("HeliDoors.Staging");
            staging.SetActive(false);
            var plate = UnityEngine.Object.Instantiate(PlateSource.gameObject, staging.transform, false);
            plate.name = "ButtonPlate";
            var stripped = new List<string>();
            for (int pass = 0; pass < 4; pass++)
                foreach (var c in plate.GetComponentsInChildren<Component>(true))
                {
                    if (!c || Keep(c)) continue;
                    string n = c.GetType().Name;
                    try { UnityEngine.Object.DestroyImmediate(c); stripped.Add(n); } catch (Exception) { }
                }
            Stripped = stripped.Count;
            if (stripped.Count > 0) Plugin.Instance.LogSource.LogDebug($"button copy: stripped {string.Join(", ", stripped)}");
            foreach (var t in plate.GetComponentsInChildren<Transform>(true)) t.gameObject.layer = Root.layer;
            foreach (var bc in plate.GetComponentsInChildren<BoxCollider>(true)) { bc.enabled = false; Boxes.Add(bc); }

            var list = new List<EasyPlayerGrab>();
            foreach (var eg in plate.GetComponentsInChildren<EasyPlayerGrab>(true))
            {
                if (Startup.EasyGrabOverrideRef == null) { UnityEngine.Object.DestroyImmediate(eg); continue; }
                ref var ov = ref Startup.EasyGrabOverrideRef(eg);
                if (ov && !ov.IsChildOf(plate.transform)) ov = null;
                list.Add(eg);
            }
            EasyGrabs = list.ToArray();

            plate.transform.SetParent(Root.transform, false);
            plate.SetActive(true);
            UnityEngine.Object.Destroy(staging);
            Plate = plate.transform;
            Cap = Plate.Find("Button");
            Grab = Cap ? Cap.GetComponent<GrabInteract>() : null;

            // facing: the plate box's thin axis, signed towards the cap
            _plateBox = Plate.GetComponent<BoxCollider>() ?? Plate.GetComponentInChildren<BoxCollider>(true);
            var sz = _plateBox.size;
            int ax = sz.x <= sz.y && sz.x <= sz.z ? 0 : (sz.y <= sz.z ? 1 : 2);
            var axis = Vector3.zero; axis[ax] = 1f;
            var capLocal = Plate.InverseTransformPoint(Cap.position);
            float sign = Vector3.Dot(capLocal - _plateBox.center, axis) >= 0f ? 1f : -1f;
            _thinLocal = axis * sign;
            Root.transform.localPosition = Vector3.zero; Root.transform.localRotation = Quaternion.identity;
            var outInRoot = Root.transform.InverseTransformDirection(Plate.TransformDirection(_thinLocal)).normalized;
            // up: of the two non-thin plate axes, the one most vertical in root space, signed up
            Vector3 bestUp = Vector3.up; float bestY = -1f;
            for (int k = 0; k < 3; k++)
            {
                if (k == ax) continue;
                var a = Vector3.zero; a[k] = 1f;
                var d = Root.transform.InverseTransformDirection(Plate.TransformDirection(a)).normalized;
                if (Mathf.Abs(d.y) > bestY) { bestY = Mathf.Abs(d.y); UpLocal = d.y >= 0f ? a : -a; bestUp = d.y >= 0f ? d : -d; }
            }
            Root.transform.localRotation = Quaternion.LookRotation(_spec.Facing, Vector3.up) * Quaternion.Inverse(Quaternion.LookRotation(outInRoot, bestUp));
            // place: the plate box's back-face centre onto the wall point
            Root.transform.localPosition += _spec.WallPoint - BackFaceBody();

            Grab.onPlayerArmGrab += OnGrab;
            Grab.isGrabbableFunc = CanGrab;

            if (Sync.FOn)
            {
                Interactable = ModInteract.Add(_mod, "helicopter door button", Cap.gameObject, OnUse, new ModInteractOptions
                {
                    CanUse = CanUse,
                    Prompt = _ => PromptText,
                    PriorityRange = 0.8f,
                    HighlightColor = new Color32(0xF7, 0xC0, 0x00, 255),
                });
                if (Interactable != null && Interactable.Error != null)
                    _mod.LogSource.LogError($"door button F interaction: {Interactable.Error}");
            }
        }

        /// <summary>The plate box's back-face centre (opposite the cap), body-local.</summary>
        internal Vector3 BackFaceBody()
        {
            Vector3 half = Vector3.Scale(_plateBox.size, _thinLocal) * 0.5f; // signed half thickness along the thin axis
            var backLocal = _plateBox.center - half;
            return _door.BodyTransform.InverseTransformPoint(_plateBox.transform.TransformPoint(backLocal));
        }

        /// <summary>How far the cap's centre stands off the plate along the thin axis, metres.</summary>
        internal float CapOffset()
        {
            var capLocal = Plate.InverseTransformPoint(Cap.position);
            return Vector3.Dot(capLocal - _plateBox.center, _thinLocal);
        }

        internal void SetCollidersEnabled(bool on) { foreach (var b in Boxes) if (b) b.enabled = on; }

        // ------------------------------------------------------------------ use

        private void OnGrab(PlayerCharacter c, RagdollHandJoint h)
        {
            try { if (h) h.ForceUngrab(); } catch (Exception) { }
            Sync.HostToggle(_door, _source, c ? c.GetPlayerController() : null);
        }

        internal string PromptText => _door.Closed ? "Open door" : "Close door";

        private bool CanGrab() => Plugin.On && _door && _door.Ready && !Sync.GrabCooldown(_door);

        private bool CanUse(ModPlayer p) => _door && _door.Ready && Sync.HostReady && !Sync.Throttled(_door);

        private void OnUse(ModPlayer p) => Sync.RequestToggle(_door, _source, p);

        internal void PlayPress()
        {
            ModSafe.Run(_mod, "button press", () =>
            {
                _anim.Rewind(); _anim.Play();
                RuntimeManager.PlayOneShotAttached("event:/Objects/Objects_Button", Root);
            });
        }

        internal void Dispose()
        {
            try { Interactable?.Dispose(); } catch (Exception) { }
            Interactable = null;
        }
    }
}
