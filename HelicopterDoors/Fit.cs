using UnityEngine;

namespace HelicopterDoors
{
    /// <summary>Where one button sits and which way it points, in the Body's local space.</summary>
    internal struct ButtonSpec
    {
        /// <summary>Where the plate's back face sits.</summary>
        public Vector3 WallPoint;
        /// <summary>The way the cap points.</summary>
        public Vector3 Facing;
        public ButtonSpec(Vector3 wall, Vector3 facing) { WallPoint = wall; Facing = facing; }
    }

    /// <summary>
    /// One helicopter type: how to recognise its Body mesh, where its door is, and the numbers that close it onto the hull.
    /// Root = the vehicle root's local space (the prefab space). Body-local = the Body child's space.
    /// </summary>
    internal sealed class Kind
    {
        public string Name;
        /// <summary>The root's name starts with this (scene copies may not carry "(Clone)").</summary>
        public string RootPrefix;
        public string BodyMeshName = "Body";
        public int VertexCount, SubMeshCount;
        public Vector3 DoorMin, DoorMax;
        public int DoorIslands;
        /// <summary>Zero size = no hangers.</summary>
        public Vector3 HangerMin, HangerMax;
        public int HangerIslands;
        /// <summary>The mesh opening's jambs, root z.</summary>
        public float OpenMinZ, OpenMaxZ;
        /// <summary>The slide the run must compute (root +z).</summary>
        public float ExpectedSlide;
        /// <summary>Metres the closed door overlaps each jamb (a z scale about the door's centre).</summary>
        public float Overlap;
        /// <summary>Root x shift towards the hull as a piecewise linear function of root y, clamped at both ends.</summary>
        public float[] ShiftY, ShiftX;
        /// <summary>Big: the new door box, Body-local. HasBox false for Rescue.</summary>
        public bool HasBox;
        public Vector3 BoxCentre, BoxSize;
        /// <summary>Rescue: the existing parked-door box to move, Body-local (found by centre and size).</summary>
        public bool HasParkedBox;
        public Vector3 ParkedCentre, ParkedSize;
        public ButtonSpec Inside, Outside;

        public bool HasHangers => HangerMax != Vector3.zero;

        /// <summary>The spike's ShiftAt: linear between the points, clamped.</summary>
        public float ShiftAt(float y)
        {
            var ys = ShiftY; var xs = ShiftX;
            if (ys.Length == 1 || y <= ys[0]) return xs[0];
            for (int i = 1; i < ys.Length; i++)
                if (y <= ys[i]) return Mathf.Lerp(xs[i - 1], xs[i], (y - ys[i - 1]) / (ys[i] - ys[i - 1]));
            return xs[xs.Length - 1];
        }

        public override string ToString() => Name;
    }

    /// <summary>The fit table and the button table (plan sections 2 and 7). Nothing else lives here.</summary>
    internal static class Fit
    {
        /// <summary>The game's SlidingDoorSound event. The other candidate is "event:/Objects/Objects_RollerShutter" (the game's ShutterDoor); the owner picks by ear.</summary>
        public const string SlideSound = "event:/Objects/Farm/Objects_BarnDoor";

        public static readonly Kind Big = new Kind
        {
            Name = "HelicopterBig", RootPrefix = "Vehicle_HelicopterBig",
            VertexCount = 2034, SubMeshCount = 2,
            DoorMin = new Vector3(-2.60f, 0.75f, -3.95f), DoorMax = new Vector3(-1.955f, 3.40f, -1.40f), DoorIslands = 6,
            HangerIslands = 0,
            OpenMinZ = -1.673f, OpenMaxZ = 0.774f, ExpectedSlide = 2.239f, Overlap = 0.025f,
            ShiftY = new[] { 0.79f, 1.506f, 2.447f, 3.369f }, ShiftX = new[] { 0.248f, 0.107f, 0.100f, 0.250f },
            HasBox = true, BoxCentre = new Vector3(1.67f, 2.06f, 0.335f), BoxSize = new Vector3(0.22f, 2.66f, 2.30f),
            Inside = new ButtonSpec(new Vector3(1.900f, 1.80f, 2.00f), new Vector3(-1f, 0f, 0f)),
            Outside = new ButtonSpec(new Vector3(1.814f, 1.10f, -1.20f), new Vector3(0.944f, -0.330f, 0f)),
        };

        public static readonly Kind Rescue = new Kind
        {
            Name = "RescueHelicopter", RootPrefix = "Vehicle_RescueHelicopter",
            VertexCount = 5348, SubMeshCount = 2,
            DoorMin = new Vector3(2.33f, 1.20f, -6.30f), DoorMax = new Vector3(2.90f, 4.50f, -2.85f), DoorIslands = 3,
            HangerMin = new Vector3(1.70f, 1.28f, -3.70f), HangerMax = new Vector3(2.45f, 4.46f, -2.85f), HangerIslands = 2,
            OpenMinZ = -3.168f, OpenMaxZ = 0.182f, ExpectedSlide = 3.065f, Overlap = 0.025f,
            ShiftY = new[] { 0f }, ShiftX = new[] { -0.468f },
            HasParkedBox = true, ParkedCentre = new Vector3(2.55f, 2.87f, -4.56f), ParkedSize = new Vector3(0.37f, 3.38f, 3.35f),
            Inside = new ButtonSpec(new Vector3(2.089f, 2.45f, -3.55f), new Vector3(-1f, 0f, 0f)),
            Outside = new ButtonSpec(new Vector3(1.975f, 1.60f, 0.75f), new Vector3(0.969f, -0.247f, 0f)),
        };

        public static readonly Kind[] All = { Big, Rescue };

        /// <summary>The kind whose Body mesh this is (name, vertex count and sub-mesh count all match), or null.</summary>
        public static Kind ByMesh(Mesh m)
        {
            if (!m) return null;
            foreach (var k in All)
                if (m.name == k.BodyMeshName && m.vertexCount == k.VertexCount && m.subMeshCount == k.SubMeshCount) return k;
            return null;
        }
    }
}
