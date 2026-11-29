using System;
using System.Collections.Generic;
using UnityEngine;

namespace AviCreatorEssentials
{
    /// <summary>What was removed or hidden on one mesh, so it can be reopened later.</summary>
    [Serializable]
    public class PolygonHiderTargetData
    {
        public string rendererName;
        public Mesh original;        // the untouched mesh the selection was made on
        public Mesh result;          // the mesh that was put on the avatar
        public int[] selectedTris;   // the selected polygons (triangle numbers of the original mesh)
    }

    /// <summary>Saved next to the generated meshes. It is only used by the Polygon Hider to resume editing and is never part of the avatar.</summary>
    public class PolygonHiderSettings : ScriptableObject
    {
        public List<PolygonHiderTargetData> targets = new List<PolygonHiderTargetData>();
        public int action;                       // 0 = remove, 1 = hide with a blend shape
        public string shapeName = "HiddenParts";
        public bool defaultOn = true;
    }
}
