using System;
using System.Collections.Generic;
using FMOD.Studio;
using FMODUnity;
using HawkNetworking;
using ModdingToolkit;
using UnityEngine;
using UnityEngine.Rendering;

namespace HelicopterDoors
{
    /// <summary>One per helicopter: the split body, the door child, its motion, the colliders and the centre-of-mass pin.</summary>
    internal sealed class HeliDoor : MonoBehaviour
    {
        /// <summary>The whole motion, seconds. Closing: slide for the first 0.7, then tuck onto the hull for the last 0.3.</summary>
        internal const float Duration = 1f, SlideEnd = 0.7f;

        private static readonly HashSet<int> LoggedUnknown = new HashSet<int>();
        private static readonly HashSet<string> LoggedOnce = new HashSet<string>();

        internal Kind Kind;
        internal PlayerVehicle Vehicle;
        private MeshFilter _bodyMf;
        private MeshRenderer _bodyMr;

        internal Entry Entry { get; private set; }
        internal Transform BodyTransform => _bodyMf ? _bodyMf.transform : null;
        internal MeshFilter DoorMf { get; private set; }
        internal MeshRenderer DoorMr { get; private set; }
        internal GameObject HangersGo { get; private set; }
        internal MeshRenderer HangersMr { get; private set; }

        internal uint Id;
        /// <summary>The target state.</summary>
        internal bool Closed;
        /// <summary>The motion clock: 0 open to 1 shut.</summary>
        internal float T;
        internal bool Moving;
        /// <summary>Start finished with an entry: the split body is on, the door child exists, SetClosed and SetMotion work.</summary>
        internal bool Ready;

        // colliders and the pin
        private Rigidbody _rb;
        internal Transform CollidersRoot { get; private set; }
        internal BoxCollider BigBox { get; private set; }
        internal BoxCollider ParkedBox { get; private set; }
        private Vector3 _parkedOriginal;
        internal bool Pinned { get; private set; }
        private int _fixedCount;
        private Vector3 _pinCom, _pinInertia;
        private Quaternion _pinRot;
        private bool _colliderWork;

        // buttons
        internal DoorButton ButtonIn { get; private set; }
        internal DoorButton ButtonOut { get; private set; }
        private bool _buttonsBuilt;

        // pilot hint, hooks, host-without-the-mod
        private PlayerController _hintDriver;
        private bool _hooked;
        private WorldDynamicObject _wdo;
        private float _nextCheck;
        private bool _lastHostReady;
        private bool _hostless;

        // tween and sound
        internal Mesh TweenMesh { get; private set; }
        private byte[] _scratch;
        private EventInstance _sound;
        private bool _registered;

        // ------------------------------------------------------------------ attach

        /// <summary>The NetworkStart postfix: pick the kind by the Body mesh and add the component. The real setup runs in Start.</summary>
        internal static void Attach(PlayerHelicopter heli)
        {
            if (!heli || heli.GetComponent<HeliDoor>()) return;
            var root = heli.transform;
            Transform body = null;
            for (int i = 0; i < root.childCount; i++)
            {
                var c = root.GetChild(i);
                if (c.name == "Body" && c.GetComponent<MeshFilter>() && c.GetComponent<MeshRenderer>()) { body = c; break; }
            }
            if (!body) return;
            var mf = body.GetComponent<MeshFilter>();
            var kind = Fit.ByMesh(mf.sharedMesh);
            if (kind == null)
            {
                int count = mf.sharedMesh ? mf.sharedMesh.vertexCount : 0;
                if ((root.name.StartsWith(Fit.Big.RootPrefix) || root.name.StartsWith(Fit.Rescue.RootPrefix)) && LoggedUnknown.Add(count))
                    Plugin.Instance.LogSource.LogWarning($"unknown helicopter body ({count} vertices); doors off for it");
                return;
            }
            if (DoorMeshes.IsFailed(kind)) return;
            var d = heli.gameObject.AddComponent<HeliDoor>();
            d.Init(kind, heli, mf);
        }

        private void Init(Kind kind, PlayerVehicle vehicle, MeshFilter bodyMf)
        {
            Kind = kind; Vehicle = vehicle; _bodyMf = bodyMf; _bodyMr = bodyMf.GetComponent<MeshRenderer>();
        }

        // ------------------------------------------------------------------ setup

        private void Start()
        {
            if (Kind == null || !_bodyMf) { Destroy(this); return; }
            var body = _bodyMf.transform;
            var bodyToRoot = Matrix4x4.TRS(body.localPosition, body.localRotation, body.localScale);
            Entry = DoorMeshes.Get(Kind, _bodyMf.sharedMesh, bodyToRoot);
            if (Entry == null) { Destroy(this); return; }
            Entry.RefCount++;
            _bodyMf.sharedMesh = Entry.Body;

            // the door, and the rail hangers (Rescue)
            var doorGo = NewPart("HeliDoors.Door", body, Entry.Door);
            DoorMf = doorGo.GetComponent<MeshFilter>(); DoorMr = doorGo.GetComponent<MeshRenderer>();
            if (Entry.Hangers)
            {
                HangersGo = NewPart("HeliDoors.Hangers", body, Entry.Hangers);
                HangersMr = HangersGo.GetComponent<MeshRenderer>();
            }

            // colour: the game's own ApplyProperty writes the same block to every renderer in the customize component's array
            var mpb = new MaterialPropertyBlock();
            _bodyMr.GetPropertyBlock(mpb);
            DoorMr.SetPropertyBlock(mpb);
            if (HangersMr) HangersMr.SetPropertyBlock(mpb);
            AddToCustomize();

            _rb = GetComponent<Rigidbody>();
            SetupColliders(body);

            TryBuildButtons();

            Id = Vehicle && Vehicle.networkObject != null ? Vehicle.networkObject.GetNetworkID() : 0u;
            Sync.Register(this); _registered = true;
            Ready = true;
            ApplyPose();
            Hook();
            if (Sync.Pending.TryGetValue(Id, out var p)) { Sync.Pending.Remove(Id); SetMotion(p.Closed, p.T); }
        }

        // ------------------------------------------------------------------ hooks and the pilot's action

        private void Hook()
        {
            if (Vehicle) { Vehicle.onPlayerDriverChanged += OnDriverChanged; _hooked = true; }
            _wdo = GetComponent<WorldDynamicObject>();
            if (_wdo) _wdo.onReplacement += OnReplacement;
            _lastHostReady = Sync.HostReady;
            if (Vehicle) { var drv = Vehicle.GetDriverPlayerController(); if (drv && drv.IsLocal() && _lastHostReady) AddHint(drv); }
        }

        private void Unhook()
        {
            if (_hooked && Vehicle) Vehicle.onPlayerDriverChanged -= OnDriverChanged;
            _hooked = false;
            if (_wdo) _wdo.onReplacement -= OnReplacement;
            _wdo = null;
        }

        private void OnDriverChanged(ActionEnterExitInteract actionInteract, PlayerController previous, PlayerController current)
        {
            if (previous && previous.IsLocal()) RemoveHint(previous);
            if (current && current.IsLocal() && Sync.HostReady && Ready && !_hostless) AddHint(current);
        }

        private void AddHint(PlayerController pc)
        {
            ModSafe.Run(Plugin.Instance, "pilot hint", () =>
            {
                var hint = pc.GetPlayerControllerInputHint();
                if (!hint) return;
                hint.AddHint(this, "Vehicle_Special_1", Closed ? "Open door" : "Close door", OnPilotKey, -1);
                _hintDriver = pc;
            });
        }

        private void RemoveHint(PlayerController pc)
        {
            ModSafe.Run(Plugin.Instance, "pilot hint", () =>
            {
                var hint = pc ? pc.GetPlayerControllerInputHint() : null;
                if (hint) hint.RemoveHint(this, "Vehicle_Special_1");
            });
            if (_hintDriver == pc) _hintDriver = null;
        }

        /// <summary>The hint text follows the door state; AddHint on the same handle updates in place.</summary>
        private void RefreshHint()
        {
            if (_hintDriver) AddHint(_hintDriver);
        }

        private void OnPilotKey(InputHintData data, Rewired.Player player)
        {
            if (!player.GetButtonDown(data.actionName)) return;
            var drv = Vehicle ? Vehicle.GetDriverPlayerController() : null;
            if (drv) Sync.RequestToggle(this, 0, Net.PlayerFor(drv));
        }

        private void OnReplacement(HawkNetworkObject repl) => Sync.OnReplacement(this, repl);

        /// <summary>Once a second: the host-without-the-mod state and the pilot hint following HostReady.</summary>
        private void CheckHost()
        {
            bool ready = Sync.HostReady;
            bool hostless = Net.IsOnlineClient && !Net.HostHasMod(MyPluginInfo.PLUGIN_GUID);
            if (hostless != _hostless)
            {
                _hostless = hostless;
                if (ButtonIn != null) ButtonIn.Root.SetActive(!hostless);
                if (ButtonOut != null) ButtonOut.Root.SetActive(!hostless);
                if (hostless && Closed) SetClosed(false, false);
            }
            if (ready != _lastHostReady)
            {
                _lastHostReady = ready;
                var drv = Vehicle ? Vehicle.GetDriverPlayerController() : null;
                if (drv && drv.IsLocal())
                {
                    if (ready && !_hostless) AddHint(drv); else RemoveHint(drv);
                }
            }
        }

        private void TryBuildButtons()
        {
            if (_buttonsBuilt || !DoorButton.ArtReady || !_bodyMf) return;
            _buttonsBuilt = true;
            try
            {
                ButtonIn = DoorButton.Build(this, Kind.Inside, 1);
                ButtonOut = DoorButton.Build(this, Kind.Outside, 2);
                if (Pinned) { ButtonIn.SetCollidersEnabled(true); ButtonOut.SetCollidersEnabled(true); WritePin(); }
                if (_hostless) { ButtonIn.Root.SetActive(false); ButtonOut.Root.SetActive(false); }
            }
            catch (Exception e) { LogOnce("buttons-" + Kind.Name, $"{Kind.Name}: door buttons failed: {e.GetType().Name}: {e.Message}"); }
        }

        /// <summary>The press animation and sound on the button a state change came from (source 1 inside, 2 outside).</summary>
        internal void PressButton(int source)
        {
            var b = source == 1 ? ButtonIn : source == 2 ? ButtonOut : null;
            if (b != null) b.PlayPress();
        }

        private GameObject NewPart(string name, Transform body, Mesh mesh)
        {
            var go = new GameObject(name) { layer = body.gameObject.layer };
            go.transform.SetParent(body, false);
            go.AddComponent<MeshFilter>().sharedMesh = mesh;
            var mr = go.AddComponent<MeshRenderer>();
            mr.sharedMaterials = _bodyMr.sharedMaterials;
            mr.shadowCastingMode = _bodyMr.shadowCastingMode; mr.receiveShadows = _bodyMr.receiveShadows;
            mr.lightProbeUsage = _bodyMr.lightProbeUsage; mr.reflectionProbeUsage = _bodyMr.reflectionProbeUsage;
            mr.motionVectorGenerationMode = _bodyMr.motionVectorGenerationMode; mr.renderingLayerMask = _bodyMr.renderingLayerMask;
            return go;
        }

        private void AddToCustomize()
        {
            if (Startup.RenderersRef == null) return;
            foreach (var cz in GetComponentsInChildren<PlayerVehicleCustomize>(true))
            {
                ref var arr = ref Startup.RenderersRef(cz);
                if (arr == null || Array.IndexOf(arr, _bodyMr) < 0) continue;
                var list = new List<Renderer>(arr) { DoorMr };
                if (HangersMr) list.Add(HangersMr);
                arr = list.ToArray();
            }
        }

        private static void LogOnce(string key, string msg)
        {
            if (LoggedOnce.Add(key)) Plugin.Instance.LogSource.LogWarning(msg);
        }

        private static void Body2(Transform body, Transform to, Vector3 centre, Vector3 size, out Vector3 c, out Vector3 s)
        {
            c = to.InverseTransformPoint(body.TransformPoint(centre));
            var a = to.InverseTransformVector(body.TransformVector(new Vector3(size.x, 0, 0)));
            var b = to.InverseTransformVector(body.TransformVector(new Vector3(0, size.y, 0)));
            var d = to.InverseTransformVector(body.TransformVector(new Vector3(0, 0, size.z)));
            s = new Vector3(Mathf.Abs(a.x) + Mathf.Abs(b.x) + Mathf.Abs(d.x), Mathf.Abs(a.y) + Mathf.Abs(b.y) + Mathf.Abs(d.y), Mathf.Abs(a.z) + Mathf.Abs(b.z) + Mathf.Abs(d.z));
        }

        private void SetupColliders(Transform body)
        {
            for (int i = 0; i < body.childCount; i++)
                if (body.GetChild(i).name == "Colliders") { CollidersRoot = body.GetChild(i); break; }
            if (!CollidersRoot)
            {
                LogOnce("nocolliders-" + Kind.Name, $"{Kind.Name}: no Body/Colliders; the door moves, no collider and no pin");
                return;
            }
            if (Kind.HasBox)
            {
                var go = new GameObject("HeliDoors.DoorCollider") { layer = LayerMask.NameToLayer("Vehicle") };
                go.transform.SetParent(CollidersRoot, false);
                var box = go.AddComponent<BoxCollider>();
                Body2(body, CollidersRoot, Kind.BoxCentre, Kind.BoxSize, out var c, out var s);
                box.center = c; box.size = s; box.isTrigger = false; box.enabled = false;
                BigBox = box; _colliderWork = true;
            }
            else if (Kind.HasParkedBox)
            {
                BoxCollider hit = null; int count = 0;
                foreach (var bc in CollidersRoot.GetComponentsInChildren<BoxCollider>(true))
                {
                    Body2(bc.transform, body, bc.center, bc.size, out var c, out var s);
                    if (Near(c, Kind.ParkedCentre) && Near(s, Kind.ParkedSize)) { hit = bc; count++; }
                }
                if (count != 1)
                {
                    LogOnce("parked-" + Kind.Name, $"{Kind.Name}: found {count} parked-door boxes, expected 1; the door moves, no collider work");
                    return;
                }
                ParkedBox = hit; _parkedOriginal = hit.center; _colliderWork = true;
            }
        }

        private static bool Near(Vector3 a, Vector3 b) => Mathf.Abs(a.x - b.x) <= 0.02f && Mathf.Abs(a.y - b.y) <= 0.02f && Mathf.Abs(a.z - b.z) <= 0.02f;

        // ------------------------------------------------------------------ pose

        /// <summary>Slide progress 0..1 (the first 0.7 of the clock) and tuck progress 0..1 (the last 0.3).</summary>
        internal static void Phases(float t, out float s, out float k)
        {
            s = Mathf.SmoothStep(0f, 1f, Mathf.Clamp01(t / SlideEnd));
            k = Mathf.SmoothStep(0f, 1f, Mathf.Clamp01((t - SlideEnd) / (1f - SlideEnd)));
        }

        private void ApplyPose()
        {
            if (!Ready || Entry == null) return;
            Phases(T, out float s, out float k);
            var tr = DoorMf.transform;
            if (k <= 0f) { DoorMf.sharedMesh = Entry.Door; tr.localPosition = Entry.SlideBody * s; }
            else if (k >= 1f) { DoorMf.sharedMesh = Entry.Fitted; tr.localPosition = Vector3.zero; }
            else
            {
                EnsureTween();
                int n = Entry.OpenPos.Length;
                for (int i = 0; i < n; i++)
                    Readback.WritePos(Entry.PosFmt, _scratch, i * Entry.Stride + Entry.PosOffset, Vector3.Lerp(Entry.OpenPos[i], Entry.FitPos[i], k));
                TweenMesh.SetVertexBufferData(_scratch, 0, 0, _scratch.Length, Entry.PosStream,
                    MeshUpdateFlags.DontRecalculateBounds | MeshUpdateFlags.DontValidateIndices | MeshUpdateFlags.DontNotifyMeshUsers);
                DoorMf.sharedMesh = TweenMesh; tr.localPosition = Vector3.zero;
            }
            if (HangersGo) HangersGo.SetActive(k <= 0f);

            var body = _bodyMf.transform;
            if (BigBox)
            {
                BigBox.transform.localPosition = CollidersRoot.InverseTransformVector(body.TransformVector(Entry.SlideBody * (s - 1f)));
                BigBox.enabled = Pinned && Closed;
            }
            if (ParkedBox && Pinned)
            {
                var delta = Entry.SlideBody * s + Entry.TuckBody * k;
                ParkedBox.center = _parkedOriginal + ParkedBox.transform.InverseTransformVector(body.TransformVector(delta));
            }
            if (Pinned) WritePin();
        }

        private void EnsureTween()
        {
            if (TweenMesh) return;
            TweenMesh = Instantiate(Entry.Door);
            TweenMesh.name = Entry.Door.name + "_Tween";
            var b = Entry.Door.bounds; b.center += Entry.SlideBody;
            b.Encapsulate(Entry.Fitted.bounds);
            TweenMesh.bounds = b;
            TweenMesh.MarkDynamic();
            _scratch = (byte[])Entry.DoorPosBytes.Clone();
        }

        // ------------------------------------------------------------------ the pin

        private void FixedUpdate()
        {
            if (!Pinned && (!CollidersRoot || CollidersRoot.gameObject.activeInHierarchy)) _fixedCount++;
        }

        /// <summary>Once Colliders has been awake for 2 FixedUpdates, with all our colliders off and the Rescue box at its original centre, freeze the rigidbody's mass properties.</summary>
        private void TryPin()
        {
            if (Pinned || (!_colliderWork && ButtonIn == null && ButtonOut == null) || !_rb || _fixedCount < 2) return;
            _pinCom = _rb.centerOfMass; _pinInertia = _rb.inertiaTensor; _pinRot = _rb.inertiaTensorRotation;
            Pinned = true;
            ButtonIn?.SetCollidersEnabled(true); ButtonOut?.SetCollidersEnabled(true);
            ApplyPose();
        }

        private void WritePin()
        {
            if (!_rb) return;
            _rb.centerOfMass = _pinCom; _rb.inertiaTensor = _pinInertia; _rb.inertiaTensorRotation = _pinRot;
        }

        // ------------------------------------------------------------------ state

        /// <summary>Set the target. Animated: the motion runs with sound; otherwise the door jumps.</summary>
        internal void SetClosed(bool closed, bool animate)
        {
            if (!Ready || closed == Closed) return;
            Closed = closed;
            if (!animate) { T = closed ? 1f : 0f; Moving = false; ApplyPose(); RefreshHint(); return; }
            Moving = true;
            ApplyPose(); // the Big collider switches on (closing) or off (opening) in this frame
            StartSound();
            RefreshHint();
        }

        /// <summary>A replacement or a late state that carries the motion on: target and clock.</summary>
        internal void SetMotion(bool closed, float t)
        {
            if (!Ready) return;
            Closed = closed; T = Mathf.Clamp01(t);
            ApplyPose();
            RefreshHint();
            if (Mathf.Approximately(T, closed ? 1f : 0f)) { Moving = false; return; }
            Moving = true;
            StartSound();
        }

        private void Update()
        {
            if (!Ready) return;
            if (!_buttonsBuilt) TryBuildButtons();
            if (!Pinned) TryPin();
            if (Time.unscaledTime >= _nextCheck) { _nextCheck = Time.unscaledTime + 1f; CheckHost(); }
            float target = Closed ? 1f : 0f;
            if (!Mathf.Approximately(T, target))
            {
                T = Mathf.MoveTowards(T, target, Time.deltaTime / Duration);
                ApplyPose();
                if (Mathf.Approximately(T, target)) { T = target; Moving = false; ApplyPose(); EndSound(); }
            }
        }

        // ------------------------------------------------------------------ sound

        private void StartSound()
        {
            ModSafe.Run(Plugin.Instance, "door sound", () =>
            {
                StopSound(true);
                _sound = RuntimeManager.CreateInstance(Fit.SlideSound);
                RuntimeManager.AttachInstanceToGameObject(_sound, DoorMf.transform, (Rigidbody)null);
                float v = Entry.Slide / (Duration * SlideEnd) * Time.fixedDeltaTime;
                _sound.setParameterByName("Speed", v * v);
                _sound.start();
            });
        }

        private void EndSound()
        {
            ModSafe.Run(Plugin.Instance, "door sound", () =>
            {
                if (!_sound.isValid()) return;
                _sound.triggerCue(); _sound.release(); _sound.clearHandle();
            });
        }

        private void StopSound(bool fade)
        {
            try
            {
                if (_sound.isValid())
                {
                    _sound.stop(fade ? FMOD.Studio.STOP_MODE.ALLOWFADEOUT : FMOD.Studio.STOP_MODE.IMMEDIATE);
                    _sound.release(); _sound.clearHandle();
                }
            }
            catch (Exception) { }
        }

        // ------------------------------------------------------------------ lifetime

        private void OnDisable()
        {
            StopSound(false);
            if (_hintDriver) RemoveHint(_hintDriver);
        }

        private void OnDestroy()
        {
            StopSound(false);
            if (_hintDriver) RemoveHint(_hintDriver);
            Unhook();
            if (_registered) { Sync.Unregister(this); _registered = false; }
            if (Entry != null) { DoorMeshes.Release(Entry); Entry = null; }
            if (TweenMesh) Destroy(TweenMesh);
            ButtonIn?.Dispose(); ButtonOut?.Dispose();
            Ready = false;
        }
    }
}
