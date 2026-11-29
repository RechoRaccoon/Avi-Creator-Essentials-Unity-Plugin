using System;
using System.Collections.Generic;
using UnityEngine;

namespace AviCreatorEssentials
{
    /// <summary>Every slider of the Tail Shaper. The defaults make a round bunny tail with tufts of fluff.</summary>
    [Serializable]
    public class TailParams
    {
        public const int CurrentVersion = 3;

        // the ball
        public float length = 0.15f;       // the ball's diameter as a share of the original tail's length
        public float width = 1f;           // 1 = round, lower = narrower, higher = a wider puff
        public float depth = 0.8f;         // how far it sticks out compared with its width (1 = a sphere, lower = flatter)
        public float pinch = 0.3f;         // how much narrower it gets towards the body
        public float sink = 0.4f;          // how much of the ball sits inside the body (share of its depth)
        public float dropCm = 5f;          // moves the ball down from where the tail's root goes into the body
        public float round = 1f;           // 0 = the original tail, 1 = the full bunny tail
        public float smooth = 1f;          // 1 = a perfectly smooth ball, lower keeps the tail's own bumps
        public float neck = 0.06f;         // tails joined to the body: how much of the tail eases from the original root into the ball
        public float straighten = 0.6f;    // no longer used (kept so older settings still load)
        public float reduce = 1f;          // share of the main tail's points kept by the polygon reducer (baked output only)
        public bool simplifyBones = true;  // on apply: weight the tail to one ball bone instead of the long chain
        public int version;                // CurrentVersion; older saves get the new defaults when reopened
        public float tiltDeg = 10f;        // positive tilts the ball up, negative down
        public float sideDeg;              // turns the ball sideways around the avatar's up axis
        public bool flipBase;              // swaps which end of the tail counts as the root

        // the fluff pieces (the separate tufts around the tail): evened out and set around the ball's edge as fur points
        public bool fluffHide;             // hide the fluff (removed when baked, shrunk away inside the ball otherwise)
        public float fluffSize = 1f;       // every tuft gets about the same length: this times the ball's radius
        public float fluffRing = 0.68f;    // where on the ball they start: 0 = at the body, 0.5 = the edge, 1 = the far end
        public float fluffArc = 220f;      // how far around the ball they go (centred on the bottom); 360 = all the way round
        public float fluffTurnDeg;         // turns the whole set around the ball
        public float fluffStandOutDeg = 25f;  // how much the tips lift off the ball
        public float fluffDroop = 1f;      // how much they flow towards the ground
        public float fluffAway = 0.3f;     // how much they flow back towards the body (over the ball's edge)
        public float fluffLiftCm;          // push the tufts out of (or into) the ball
        public bool fluffAuto = true;      // no longer used
        public float fluffSpread = 0.6f;   // no longer used

        // automatic detection of the fluff
        public bool fluffCarve;            // also take parts that stick out of the tail's tube as fluff (not only separate pieces)
        public float fluffDetect = 1.6f;

        public void ResetIdentity()
        {
            round = 0f; reduce = 1f; fluffHide = false;
        }

        public void ResetBunny()
        {
            float d = fluffDetect; bool f = flipBase, c = fluffCarve; float rd = reduce; bool sb = simplifyBones;
            var n = new TailParams();
            JsonUtility.FromJsonOverwrite(JsonUtility.ToJson(n), this);
            fluffDetect = d; flipBase = f; fluffCarve = c; reduce = rd; simplifyBones = sb;
            version = CurrentVersion;
        }

        public TailParams Clone() { return JsonUtility.FromJson<TailParams>(JsonUtility.ToJson(this)); }
    }

    /// <summary>What was done to one mesh, so it can be reopened later.</summary>
    [Serializable]
    public class TailShaperTargetData
    {
        public string rendererName;
        public Mesh original;     // the untouched mesh the shaping starts from
        public Mesh result;       // the mesh that was put on the avatar
        public int[] partOf;      // per vertex of the original mesh: 0 = tail, 1 = fluff, -1 = not part of the tail
    }

    /// <summary>Saved next to the generated meshes. It is only used by the Tail Shaper to resume editing and is never part of the avatar.</summary>
    public class TailShaperSettings : ScriptableObject
    {
        public TailParams p = new TailParams();
        public List<TailShaperTargetData> targets = new List<TailShaperTargetData>();
        public int output;
        public string shapeName = "BunnyTail";
        public bool defaultOn = true;
        public List<string> disabledPhysBones = new List<string>();   // PhysBones (paths from the avatar root) turned off when the ball bone took over
    }
}
