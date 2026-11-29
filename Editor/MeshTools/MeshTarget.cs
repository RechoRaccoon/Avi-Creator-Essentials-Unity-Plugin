using System;
using System.Collections.Generic;
using UnityEngine;

namespace AviCreatorEssentials
{
    /// <summary>
    /// Mesh data shared by the mesh tools (Tail Shaper, Polygon Hider): vertices that sit at the same position are welded
    /// into groups so UV seams never split, plus neighbours, UV islands and connected parts, the skinning matrices that
    /// turn mesh positions into world positions for the avatar's current pose, and ray picking.
    /// </summary>
    public class MeshTarget
    {
        public Renderer renderer;
        public SkinnedMeshRenderer smr;
        public MeshFilter filter;
        public Mesh orig;       // the untouched mesh the tool starts from
        public Mesh restore;    // the mesh that was on the renderer before the session
        public Mesh preview;
        public Mesh overlay;
        public float[] weights;
        public int n;
        public int[] tris;      // all sub meshes, one after the other
        public int[] triSub;    // sub mesh of each triangle (index / 3)
        public int subCount;
        public BoneWeight[] bw;
        public Vector2[] uv;
        public Vector3[] posOrig, nrmOrig;
        public Vector4[] tanOrig;
        public Matrix4x4[] skin, skinInv;
        public bool[] skinOk;
        public Vector3[] world;                       // current world position of every vertex
        public int[] group, groupRep, gVertStart, gVerts, gTriStart, gTris;
        public int groupCount;
        public int[][] nbr;
        public Vector3[] gWorld, gOrigWorld;
        public int[] islandUV, islandMesh;

        public bool HasTan { get { return tanOrig != null && tanOrig.Length == n; } }
        public int TriCount { get { return tris.Length / 3; } }

        // ───────────────────────── renderer helpers ─────────────────────────

        public static Mesh GetMesh(Renderer r)
        {
            var smr = r as SkinnedMeshRenderer;
            if (smr != null) return smr.sharedMesh;
            var f = r != null ? r.GetComponent<MeshFilter>() : null;
            return f != null ? f.sharedMesh : null;
        }

        public void SetMesh(Mesh m)
        {
            if (smr != null) smr.sharedMesh = m;
            else if (filter != null) filter.sharedMesh = m;
        }

        public void RestoreWeights()
        {
            if (smr == null || weights == null || smr.sharedMesh == null) return;
            int c = Mathf.Min(weights.Length, smr.sharedMesh.blendShapeCount);
            for (int i = 0; i < c; i++) smr.SetBlendShapeWeight(i, weights[i]);
        }

        public static bool IsMeshRenderer(Renderer r)
        {
            return r is SkinnedMeshRenderer || (r is MeshRenderer && r.GetComponent<MeshFilter>() != null);
        }

        // ───────────────────────── building ─────────────────────────

        public static MeshTarget Build(Renderer r, Mesh restoreMesh, Mesh src, out string err, out Mesh unreadable)
        {
            err = null;
            unreadable = null;
            var t = new MeshTarget { renderer = r };
            t.smr = r as SkinnedMeshRenderer;
            t.filter = r.GetComponent<MeshFilter>();
            if (src == null) { err = r.name + " has no mesh."; return null; }
            if (!src.isReadable)
            {
                unreadable = src;
                err = "The mesh \"" + src.name + "\" is not readable. Turn on Read/Write for it (button below) and try again.";
                return null;
            }
            t.orig = src;
            t.restore = restoreMesh;
            if (t.smr != null && restoreMesh != null)
            {
                t.weights = new float[restoreMesh.blendShapeCount];
                for (int i = 0; i < t.weights.Length; i++) t.weights[i] = t.smr.GetBlendShapeWeight(i);
            }
            int n = src.vertexCount;
            t.n = n;
            t.subCount = src.subMeshCount;
            var triList = new List<int>();
            var subList = new List<int>();
            for (int s = 0; s < src.subMeshCount; s++)
            {
                if (src.GetTopology(s) != MeshTopology.Triangles)
                {
                    err = "The mesh \"" + src.name + "\" has a sub mesh that is not made of triangles, which this tool can't handle.";
                    return null;
                }
                int[] st = src.GetTriangles(s);
                triList.AddRange(st);
                for (int k = 0; k < st.Length / 3; k++) subList.Add(s);
            }
            t.tris = triList.ToArray();
            t.triSub = subList.ToArray();
            t.posOrig = src.vertices;
            var nrm = src.normals;
            if (nrm.Length != n)
            {
                var tmp = UnityEngine.Object.Instantiate(src);
                tmp.RecalculateNormals();
                nrm = tmp.normals;
                UnityEngine.Object.DestroyImmediate(tmp);
            }
            t.nrmOrig = nrm;
            var tan = src.tangents;
            t.tanOrig = tan.Length == n ? tan : null;
            t.bw = src.boneWeights;
            var uv = src.uv;
            t.uv = uv.Length == n ? uv : new Vector2[n];
            t.world = new Vector3[n];
            ComputeSkin(t);
            BuildGroups(t);
            BuildIslands(t);
            t.gWorld = new Vector3[t.groupCount];
            t.gOrigWorld = new Vector3[t.groupCount];
            RefreshWorld(t, t.posOrig);
            RefreshOrigWorld(t);
            return t;
        }

        static void AddScaled(ref Matrix4x4 acc, Matrix4x4 m, float w)
        {
            if (w <= 0f) return;
            for (int k = 0; k < 16; k++) acc[k] += m[k] * w;
        }

        /// <summary>Per vertex matrix from mesh space to world space for the avatar's current pose.</summary>
        public static void ComputeSkin(MeshTarget t)
        {
            int n = t.n;
            t.skin = new Matrix4x4[n];
            t.skinInv = new Matrix4x4[n];
            t.skinOk = new bool[n];
            Matrix4x4 rootM = t.renderer.transform.localToWorldMatrix;
            Matrix4x4[] bm = null;
            bool skinned = t.smr != null && t.smr.bones != null && t.smr.bones.Length > 0 && t.bw != null && t.bw.Length == n;
            if (skinned)
            {
                var bones = t.smr.bones;
                var bind = t.orig.bindposes;
                bm = new Matrix4x4[bones.Length];
                for (int j = 0; j < bones.Length; j++)
                    bm[j] = (bones[j] != null && j < bind.Length) ? bones[j].localToWorldMatrix * bind[j] : rootM;
            }
            for (int i = 0; i < n; i++)
            {
                Matrix4x4 s = rootM;
                if (skinned)
                {
                    var b = t.bw[i];
                    Matrix4x4 acc = new Matrix4x4();
                    float tot = 0f;
                    if (b.boneIndex0 < bm.Length) { AddScaled(ref acc, bm[b.boneIndex0], b.weight0); tot += Mathf.Max(0f, b.weight0); }
                    if (b.boneIndex1 < bm.Length) { AddScaled(ref acc, bm[b.boneIndex1], b.weight1); tot += Mathf.Max(0f, b.weight1); }
                    if (b.boneIndex2 < bm.Length) { AddScaled(ref acc, bm[b.boneIndex2], b.weight2); tot += Mathf.Max(0f, b.weight2); }
                    if (b.boneIndex3 < bm.Length) { AddScaled(ref acc, bm[b.boneIndex3], b.weight3); tot += Mathf.Max(0f, b.weight3); }
                    if (tot > 1e-5f)
                    {
                        for (int k = 0; k < 16; k++) acc[k] /= tot;
                        s = acc;
                    }
                }
                t.skin[i] = s;
                if (Mathf.Abs(s.determinant) > 1e-12f) { t.skinInv[i] = s.inverse; t.skinOk[i] = true; }
                else { t.skinInv[i] = Matrix4x4.identity; t.skinOk[i] = false; }
            }
        }

        /// <summary>Welds vertices that share a position (UV seams, hard edges) into groups so they always move together.</summary>
        static void BuildGroups(MeshTarget t)
        {
            int n = t.n;
            float q = Mathf.Max(t.orig.bounds.size.magnitude * 1e-6f, 1e-9f);
            var dict = new Dictionary<Vector3Int, int>(n);
            t.group = new int[n];
            var reps = new List<int>();
            for (int i = 0; i < n; i++)
            {
                var p = t.posOrig[i];
                var key = new Vector3Int(Mathf.RoundToInt(p.x / q), Mathf.RoundToInt(p.y / q), Mathf.RoundToInt(p.z / q));
                int g;
                if (!dict.TryGetValue(key, out g)) { g = reps.Count; dict[key] = g; reps.Add(i); }
                t.group[i] = g;
            }
            int gc = reps.Count;
            t.groupCount = gc;
            t.groupRep = reps.ToArray();

            t.gVertStart = new int[gc + 1];
            for (int i = 0; i < n; i++) t.gVertStart[t.group[i] + 1]++;
            for (int g = 0; g < gc; g++) t.gVertStart[g + 1] += t.gVertStart[g];
            t.gVerts = new int[n];
            var fill = new int[gc];
            for (int i = 0; i < n; i++) { int g = t.group[i]; t.gVerts[t.gVertStart[g] + fill[g]++] = i; }

            int tc = t.tris.Length / 3;
            t.gTriStart = new int[gc + 1];
            for (int k = 0; k < t.tris.Length; k++) t.gTriStart[t.group[t.tris[k]] + 1]++;
            for (int g = 0; g < gc; g++) t.gTriStart[g + 1] += t.gTriStart[g];
            t.gTris = new int[t.tris.Length];
            var fill2 = new int[gc];
            for (int ti = 0; ti < tc; ti++)
                for (int c = 0; c < 3; c++)
                {
                    int g = t.group[t.tris[ti * 3 + c]];
                    t.gTris[t.gTriStart[g] + fill2[g]++] = ti;
                }

            var lists = new List<int>[gc];
            for (int ti = 0; ti < tc; ti++)
            {
                int a = t.group[t.tris[ti * 3]], b = t.group[t.tris[ti * 3 + 1]], c = t.group[t.tris[ti * 3 + 2]];
                Link(lists, a, b); Link(lists, b, c); Link(lists, c, a);
            }
            t.nbr = new int[gc][];
            for (int g = 0; g < gc; g++) t.nbr[g] = lists[g] != null ? lists[g].ToArray() : new int[0];
        }

        static void Link(List<int>[] lists, int a, int b)
        {
            if (a == b) return;
            if (lists[a] == null) lists[a] = new List<int>(6);
            if (lists[b] == null) lists[b] = new List<int>(6);
            if (!lists[a].Contains(b)) lists[a].Add(b);
            if (!lists[b].Contains(a)) lists[b].Add(a);
        }

        static int Find(int[] p, int x)
        {
            while (p[x] != x) { p[x] = p[p[x]]; x = p[x]; }
            return x;
        }

        static void Union(int[] p, int a, int b)
        {
            int ra = Find(p, a), rb = Find(p, b);
            if (ra != rb) p[ra] = rb;
        }

        /// <summary>Per vertex island ids: UV islands (like Blender's L) and connected mesh parts (ignoring UVs).</summary>
        static void BuildIslands(MeshTarget t)
        {
            int n = t.n;
            var pu = new int[n]; var pm = new int[n];
            for (int i = 0; i < n; i++) { pu[i] = i; pm[i] = i; }
            for (int i = 0; i + 2 < t.tris.Length; i += 3)
            {
                int a = t.tris[i], b = t.tris[i + 1], c = t.tris[i + 2];
                Union(pu, a, b); Union(pu, b, c);
                Union(pm, t.group[a], t.group[b]); Union(pm, t.group[b], t.group[c]);
            }
            var seen = new Dictionary<Vector3Int, int>(n);
            for (int i = 0; i < n; i++)
            {
                var key = new Vector3Int(t.group[i], Mathf.RoundToInt(t.uv[i].x * 8192f), Mathf.RoundToInt(t.uv[i].y * 8192f));
                int first;
                if (seen.TryGetValue(key, out first)) Union(pu, first, i); else seen[key] = i;
            }
            t.islandUV = new int[n];
            t.islandMesh = new int[n];
            for (int i = 0; i < n; i++) { t.islandUV[i] = Find(pu, i); t.islandMesh[i] = Find(pm, t.group[i]); }
        }

        // ───────────────────────── world positions ─────────────────────────

        /// <summary>Recomputes the world position of every vertex from the given mesh-space positions.</summary>
        public static void RefreshWorld(MeshTarget t, Vector3[] pos)
        {
            for (int i = 0; i < t.n; i++) t.world[i] = t.skin[i].MultiplyPoint3x4(pos[i]);
            for (int g = 0; g < t.groupCount; g++) t.gWorld[g] = t.world[t.groupRep[g]];
        }

        public static void RefreshOrigWorld(MeshTarget t)
        {
            for (int g = 0; g < t.groupCount; g++) { int v = t.groupRep[g]; t.gOrigWorld[g] = t.skin[v].MultiplyPoint3x4(t.posOrig[v]); }
        }

        public static Vector3 GroupNormalSum(MeshTarget t, Vector3[] pos, int g)
        {
            Vector3 s = Vector3.zero;
            for (int k = t.gTriStart[g]; k < t.gTriStart[g + 1]; k++)
            {
                int ti = t.gTris[k] * 3;
                Vector3 p0 = pos[t.tris[ti]], p1 = pos[t.tris[ti + 1]], p2 = pos[t.tris[ti + 2]];
                s += Vector3.Cross(p1 - p0, p2 - p0);
            }
            return s;
        }

        // ───────────────────────── picking ─────────────────────────

        public static bool RayTri(Vector3 o, Vector3 d, Vector3 a, Vector3 b, Vector3 c, out float t)
        {
            t = 0f;
            Vector3 e1 = b - a, e2 = c - a;
            Vector3 p = Vector3.Cross(d, e2);
            float det = Vector3.Dot(e1, p);
            if (det > -1e-12f && det < 1e-12f) return false;
            float inv = 1f / det;
            Vector3 s = o - a;
            float u = Vector3.Dot(s, p) * inv;
            if (u < 0f || u > 1f) return false;
            Vector3 q = Vector3.Cross(s, e1);
            float v = Vector3.Dot(d, q) * inv;
            if (v < 0f || u + v > 1f) return false;
            t = Vector3.Dot(e2, q) * inv;
            return t > 1e-5f;
        }

        /// <summary>Finds the nearest triangle under the ray among all targets, using their current world positions.
        /// Triangles for which skip returns true are ignored (for example polygons that are already hidden).</summary>
        public static bool Raycast(List<MeshTarget> targets, Ray ray, out Vector3 hit, out Vector3 normal, out MeshTarget ht, out int htri, Func<MeshTarget, int, bool> skip = null)
        {
            hit = Vector3.zero; normal = Vector3.up; ht = null; htri = -1;
            float best = float.MaxValue;
            foreach (var t in targets)
            {
                for (int i = 0; i < t.tris.Length; i += 3)
                {
                    if (skip != null && skip(t, i / 3)) continue;
                    Vector3 a = t.world[t.tris[i]], b = t.world[t.tris[i + 1]], c = t.world[t.tris[i + 2]];
                    float d;
                    if (RayTri(ray.origin, ray.direction, a, b, c, out d) && d < best)
                    {
                        best = d;
                        ht = t; htri = i / 3;
                        Vector3 nrm = Vector3.Cross(b - a, c - a).normalized;
                        if (Vector3.Dot(nrm, ray.direction) > 0f) nrm = -nrm;
                        normal = nrm;
                    }
                }
            }
            if (best == float.MaxValue) return false;
            hit = ray.origin + ray.direction * best;
            return true;
        }

        public int[] IslandArray(bool uvIslands) { return uvIslands ? islandUV : islandMesh; }
    }
}
