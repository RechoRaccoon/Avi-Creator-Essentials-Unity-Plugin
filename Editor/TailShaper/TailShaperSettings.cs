using System;
using System.Collections.Generic;
using UnityEngine;

namespace AviCreatorEssentials
{
    /// <summary>Every slider of the Tail Shaper. The defaults make a round bunny tail with tufts of fluff.</summary>
    [Serializable]
    public class TailParams
    {
        // the tail itself
        public float length = 0.3f;        // new length as a share of the original tail's length
        public float width = 1f;           // 1 = a round ball (as wide as it is long)
        public float round = 0.85f;        // 0 = keeps the original tail profile, 1 = a full ball
        public float neck = 0.2f;          // how much of the new tail (from the root) blends from the old root into the ball
        public float straighten = 0.6f;    // 0 = keeps the original curve (shortened), 1 = straight
        public float tiltDeg = 10f;        // positive tilts the tail up, negative down
        public float sideDeg;              // turns the tail sideways around the avatar's up axis
        public bool flipBase;              // swaps which end of the tail counts as the root

        // the fluff pieces (the little shards around the tail)
        public float fluffSize = 1f;
        public bool fluffAuto = true;      // also scale the fluff with the shorter tail
        public float fluffSpread = 0.6f;   // 0 = keep each tuft where it was along the tail, 1 = spread them over the ball
        public float fluffStandOutDeg = 25f;
        public float fluffLiftCm;          // push the tufts out of (or into) the ball

        // automatic detection of the fluff
        public float fluffDetect = 1.6f;

        public void ResetIdentity()
        {
            length = 1f; width = 1f; round = 0f; neck = 0.2f; straighten = 0f; tiltDeg = 0f; sideDeg = 0f;
            fluffSize = 1f; fluffAuto = false; fluffSpread = 0f; fluffStandOutDeg = 0f; fluffLiftCm = 0f;
        }

        public void ResetBunny()
        {
            float d = fluffDetect; bool f = flipBase;
            ResetIdentity();
            length = 0.3f; width = 1f; round = 0.85f; neck = 0.2f; straighten = 0.6f; tiltDeg = 10f;
            fluffSize = 1f; fluffAuto = true; fluffSpread = 0.6f; fluffStandOutDeg = 25f;
            fluffDetect = d; flipBase = f;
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
    }
}
