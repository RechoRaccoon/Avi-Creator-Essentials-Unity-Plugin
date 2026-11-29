using System;
using System.Collections.Generic;
using UnityEditor;
using UnityEditor.SceneManagement;
using UnityEngine;
using UnityEngine.Rendering;

namespace AviCreatorEssentials
{
    /// <summary>
    /// Tail Shaper: reshapes a tail (for example a long fox or cat tail) into a short, round bunny tail directly on the
    /// avatar's mesh. The tail is split into two kinds of pieces: the main tail surface, which is squeezed into a ball
    /// around a fitted centre line, and the fluff shards (the little tufts), which are moved onto the new ball as whole
    /// pieces so they keep their shape and come out of the surface in a natural way. Only vertex positions change, so
    /// bone weights, UVs and every other blend shape are untouched. The result is saved as a new mesh asset (as a blend
    /// shape by default), never over the original, and the settings are saved so it can be reopened later.
    /// </summary>
    public class TailShaperWindow : EditorWindow
    {
        [MenuItem("Tools/Avi Creator Essentials/Tail Shaper (Bunny Tail)…", false, 117)]
        static void FromToolsMenu() { Open(Selection.activeGameObject); }

        [MenuItem("GameObject/Avi Creator Essentials/Reshape Tail…", false, 26)]
        static void FromHierarchy(MenuCommand cmd) { Open(cmd.context as GameObject); }

        [MenuItem("GameObject/Avi Creator Essentials/Reshape Tail…", true)]
        static bool FromHierarchyValid() { return Selection.activeGameObject != null; }

        public static void Open(GameObject go)
        {
            var w = GetWindow<TailShaperWindow>(false, "Tail Shaper", true);
            w.minSize = new Vector2(420, 620);
            if (go != null) w.SetFromObject(go);
            w.Show();
        }

        // ───────────────────────── data ─────────────────────────

        enum Mode { Select, Shape }
        enum SelTool { Brush, Linked }
        enum LinkMode { UVIsland, MeshPart }
        enum OutputKind { BlendShape, Bake }

        const int M = 40;        // samples along the centre line
        const int K = 20;        // bins used while fitting
        const int H = 128;       // bins of the even-spread table
        const string Folder = APUtil.DataRoot + "/Generated/TailShaper";
        const string BallBoneName = "BunnyTail_Ball", BallEndName = "BunnyTail_BallEnd";
        const string ShowColorsPref = "AviCreatorEssentials.TailShaper.ShowColors";
        static readonly Color TailColor = new Color(1f, 0.55f, 0.1f, 1f);
        static readonly Color FluffColor = new Color(0.3f, 0.85f, 0.35f, 1f);

        class TT
        {
            public MeshTarget m;
            public TailShaperTargetData loaded;
            public int[] partOf;                 // per group: -1 not tail, 0 tail, 1 fluff
            public Vector3[] posWork, nrmWork;
            public Vector4[] tanWork;
            public Vector3[] gNsum, gNsumOrig;
            public float[] gu;                   // per group: position along the original centre line (0 = root, 1 = tip)
            public Vector3[] grho;               // per group: world offset from that centre line point
            public float[] gs;                   // per group: smoothed distance from the root over the tail's surface (0..1)
            public Vector2[] gxy;                // per group: direction around the tail (in the centre line's frame)
            public float[] gres;                 // per group: how far it sticks out of (or into) the smooth tail tube
            public float[] gF;                   // per group: where it sits on the ball (0 = root ring, 1 = far end)
            public Vector3[] gBall;              // per group: shaped world position
            public int[] rep;                    // per group: the group it was merged into by the polygon reducer, or -1
        }

        /// <summary>The tail's original centre line and thickness, and the ball for the current settings.</summary>
        class Fit
        {
            public float total, rMax, sMax = 1f;
            public Vector3[] c = new Vector3[M + 1], T = new Vector3[M + 1], N = new Vector3[M + 1], Bn = new Vector3[M + 1];
            public float[] r = new float[M + 1], slopeO = new float[M + 1];
            public float[] cdf = new float[H + 1];
            // the ball (world space): where it joins the body, axis, centre, far end, the root ring's frame,
            // depth and width radii, size, narrowing towards the body
            public Vector3 B, A, C, pole, ringN, ringB;
            public float a, b, R, cos0, pinch;
            public bool ready;
            public bool closed;     // the tail is its own closed piece (not joined to the body), so it becomes a whole ball
        }

        /// <summary>One connected piece of fluff.</summary>
        class Shard
        {
            public int target;
            public List<int> groups = new List<int>();
            public bool wrap;           // spans a lot of the tail (a collar), so it is bent along the surface instead of moved whole
            public Vector3 A;           // where it is rooted (world, original pose)
            public float uA;
            public Vector3 rhoA, rhat;
            public float sA, offA, FA, FMapped;
            public Vector2 xyA;
            public Vector3 axis, flat;  // its own direction (root to far tip) and the normal of its flat side
            public float len;           // root to far tip
            public float angle;         // which way around the tail it sits
        }

        class Snap
        {
            public TailParams p;
            public int active;
            public int[][] partOf;
        }

        // setup
        GameObject m_Root;
        readonly List<Renderer> m_Pending = new List<Renderer>();
        readonly List<Transform> m_TailBones = new List<Transform>();
        Mesh m_UnreadableMesh;
        string m_Status;
        Vector2 m_Scroll;
        TailShaperSettings m_Resume;
        bool m_StartOver;

        // session
        bool m_Active;
        readonly List<TT> m_Sess = new List<TT>();
        readonly List<MeshTarget> m_Meshes = new List<MeshTarget>();
        TailShaperSettings m_Loaded;
        Mode m_Mode;
        readonly List<Snap> m_Undo = new List<Snap>();
        readonly List<Snap> m_Redo = new List<Snap>();
        EarShaperUndoProxy m_Proxy;
        int m_Rev;
        Snap m_PendingSnap;
        Fit m_Fit;
        readonly List<Shard> m_Shards = new List<Shard>();
        Material m_OverlayMat;
        Mesh m_HoverMesh;
        bool m_OverlayDirty;
        TailParams m_P = new TailParams();
        int m_ActivePart;        // 0 = tail, 1 = fluff
        bool m_ShowColors = true;
        int m_ReducedFrom, m_ReducedTo;   // tail points before and after the polygon reducer (for the label)

        // select settings
        float m_BrushCm = 2f, m_BoneThreshold = 0.4f;
        SelTool m_SelTool = SelTool.Brush;
        LinkMode m_LinkMode = LinkMode.UVIsland;

        // output
        OutputKind m_Output = OutputKind.BlendShape;
        string m_ShapeName = "BunnyTail";
        bool m_DefaultOn = true;

        // input state
        bool m_HasHover, m_Stroking, m_StrokeRemove;
        Vector3 m_Hover, m_HoverN;
        TT m_HoverT;
        int m_HoverTri = -1, m_HoverIsland = -1;

        // ───────────────────────── lifecycle ─────────────────────────

        // The session lives as long as the window: Unity hides (disables) docked windows when you maximize another view
        // and shows them again after, so only closing the window, a script reload or Play mode ends it.
        void OnEnable()
        {
            Unsubscribe();
            SceneView.duringSceneGui += OnSceneGUI;
            EditorSceneManager.sceneSaving += OnSceneSaving;
            EditorSceneManager.sceneSaved += OnSceneSaved;
            EditorApplication.playModeStateChanged += OnPlayMode;
            Undo.undoRedoPerformed += OnUndoRedo;
            AssemblyReloadEvents.beforeAssemblyReload += OnBeforeReload;
            m_ShowColors = EditorPrefs.GetBool(ShowColorsPref, true);
            RefreshResume();
        }

        void Unsubscribe()
        {
            SceneView.duringSceneGui -= OnSceneGUI;
            EditorSceneManager.sceneSaving -= OnSceneSaving;
            EditorSceneManager.sceneSaved -= OnSceneSaved;
            EditorApplication.playModeStateChanged -= OnPlayMode;
            Undo.undoRedoPerformed -= OnUndoRedo;
            AssemblyReloadEvents.beforeAssemblyReload -= OnBeforeReload;
        }

        void OnBeforeReload()
        {
            // the session can't survive a script reload, so put the avatar back first
            if (m_Active) EndSession(true);
        }

        void OnDestroy()
        {
            Unsubscribe();
            if (m_Active) EndSession(true);
            if (m_OverlayMat != null) DestroyImmediate(m_OverlayMat);
            if (m_HoverMesh != null) DestroyImmediate(m_HoverMesh);
        }

        void OnPlayMode(PlayModeStateChange s)
        {
            if (s == PlayModeStateChange.ExitingEditMode && m_Active) EndSession(true);
        }

        void OnSceneSaving(UnityEngine.SceneManagement.Scene scene, string path)
        {
            if (!m_Active) return;
            foreach (var t in m_Sess)
                if (t.m.renderer != null) { t.m.SetMesh(t.m.restore); t.m.RestoreWeights(); }
        }

        void OnSceneSaved(UnityEngine.SceneManagement.Scene scene)
        {
            if (!m_Active) return;
            foreach (var t in m_Sess) if (t.m.renderer != null && t.m.preview != null) t.m.SetMesh(t.m.preview);
        }

        void SetFromObject(GameObject go)
        {
            if (m_Active) return;
            if (m_Root == null)
            {
                var a = go.GetComponentInParent<Animator>();
                m_Root = a != null ? a.gameObject : go.transform.root.gameObject;
            }
            AddPending(go);
            RefreshResume();
        }

        void AddPending(GameObject go)
        {
            foreach (var r in go.GetComponents<Renderer>())
                if (MeshTarget.IsMeshRenderer(r) && !m_Pending.Contains(r)) m_Pending.Add(r);
        }

        static TailShaperSettings FindSettingsFor(Mesh m, out TailShaperTargetData td)
        {
            td = null;
            if (m == null) return null;
            foreach (string guid in AssetDatabase.FindAssets("t:TailShaperSettings"))
            {
                var s = AssetDatabase.LoadAssetAtPath<TailShaperSettings>(AssetDatabase.GUIDToAssetPath(guid));
                if (s == null || s.targets == null) continue;
                foreach (var d in s.targets)
                    if (d != null && d.result == m) { td = d; return s; }
            }
            return null;
        }

        void RefreshResume()
        {
            m_Resume = null;
            foreach (var r in m_Pending)
            {
                if (r == null) continue;
                TailShaperTargetData td;
                var s = FindSettingsFor(MeshTarget.GetMesh(r), out td);
                if (s != null) { m_Resume = s; return; }
            }
        }

        // ───────────────────────── session setup ─────────────────────────

        static TT NewTT(MeshTarget m, TailShaperTargetData loaded)
        {
            var t = new TT { m = m, loaded = loaded };
            int gc = m.groupCount;
            t.partOf = new int[gc];
            for (int g = 0; g < gc; g++) t.partOf[g] = -1;
            t.posWork = (Vector3[])m.posOrig.Clone();
            t.nrmWork = (Vector3[])m.nrmOrig.Clone();
            if (m.HasTan) t.tanWork = (Vector4[])m.tanOrig.Clone();
            t.gNsumOrig = new Vector3[gc];
            for (int g = 0; g < gc; g++) t.gNsumOrig[g] = MeshTarget.GroupNormalSum(m, m.posOrig, g);
            t.gNsum = (Vector3[])t.gNsumOrig.Clone();
            t.gu = new float[gc];
            t.grho = new Vector3[gc];
            t.gs = new float[gc];
            t.gxy = new Vector2[gc];
            t.gres = new float[gc];
            t.gF = new float[gc];
            t.gBall = new Vector3[gc];
            t.rep = new int[gc];
            for (int g = 0; g < gc; g++) t.rep[g] = -1;
            return t;
        }

        void StartSession()
        {
            m_Status = null;
            m_UnreadableMesh = null;
            if (EditorApplication.isPlayingOrWillChangePlaymode) { m_Status = "Leave Play mode first."; return; }
            if (m_Root == null) { m_Status = "Pick the avatar root first."; return; }
            var list = new List<TT>();
            TailShaperSettings found = null;
            foreach (var r in m_Pending)
            {
                if (r == null) continue;
                Mesh cur = MeshTarget.GetMesh(r);
                TailShaperTargetData td;
                var s = FindSettingsFor(cur, out td);
                if (s != null && found == null) found = s;
                if (s != found) { s = null; td = null; }
                Mesh src = (td != null && td.original != null) ? td.original : cur;
                string err; Mesh unr;
                var mt = MeshTarget.Build(r, cur, src, out err, out unr);
                if (mt == null) { m_Status = err; m_UnreadableMesh = unr; return; }
                list.Add(NewTT(mt, td));
            }
            if (list.Count == 0) { m_Status = "Add at least one mesh first (select it in the Hierarchy, then press Add selected)."; return; }
            m_Sess.Clear();
            m_Sess.AddRange(list);
            m_Meshes.Clear();
            foreach (var t in m_Sess) m_Meshes.Add(t.m);
            m_Loaded = found;
            m_Undo.Clear();
            m_Redo.Clear();
            m_PendingSnap = null;
            m_Proxy = CreateInstance<EarShaperUndoProxy>();
            m_Proxy.hideFlags = HideFlags.HideAndDontSave;
            m_Rev = 0;
            m_P = new TailParams { version = TailParams.CurrentVersion };
            m_ActivePart = 0;
            bool resumed = false;
            if (found != null && !m_StartOver && found.p != null)
            {
                m_P = found.p.Clone();
                if (m_P.version < TailParams.CurrentVersion)
                {
                    // saved by an older tail shaper, whose sliders meant something else: start from the new bunny tail
                    m_P.ResetBunny();
                }
                m_Output = (OutputKind)Mathf.Clamp(found.output, 0, 1);
                m_ShapeName = string.IsNullOrEmpty(found.shapeName) ? "BunnyTail" : found.shapeName;
                m_DefaultOn = found.defaultOn;
                foreach (var t in m_Sess)
                {
                    var td = t.loaded;
                    if (td == null || td.partOf == null || td.partOf.Length != t.m.n) continue;
                    for (int v = 0; v < t.m.n; v++)
                        if (td.partOf[v] >= 0 && td.partOf[v] <= 1) t.partOf[t.m.group[v]] = td.partOf[v];
                }
                resumed = true;
            }
            foreach (var t in m_Sess)
            {
                t.m.preview = Instantiate(t.m.orig);
                t.m.preview.name = t.m.orig.name + " (tail preview)";
                t.m.preview.hideFlags = HideFlags.HideAndDontSave;
                t.m.SetMesh(t.m.preview);
                t.m.RestoreWeights();
            }
            m_Active = true;
            m_Mode = resumed ? Mode.Shape : Mode.Select;
            m_Fit = null;
            m_Shards.Clear();
            m_OverlayDirty = true;
            if (resumed) RefitAll();
            Recompute(false);
            m_Status = resumed ? "Picked up where you left off. Everything is still adjustable." : null;
            SceneView.RepaintAll();
        }

        void EndSession(bool restore)
        {
            foreach (var t in m_Sess)
            {
                if (restore && t.m.renderer != null) { t.m.SetMesh(t.m.restore); t.m.RestoreWeights(); }
                if (t.m.preview != null) DestroyImmediate(t.m.preview);
                if (t.m.overlay != null) DestroyImmediate(t.m.overlay);
            }
            m_Sess.Clear();
            m_Meshes.Clear();
            m_Shards.Clear();
            m_Fit = null;
            m_Undo.Clear();
            m_Redo.Clear();
            m_PendingSnap = null;
            if (m_Proxy != null) { Undo.ClearUndo(m_Proxy); DestroyImmediate(m_Proxy); m_Proxy = null; }
            m_Rev = 0;
            m_Active = false;
            m_Stroking = false;
            m_HoverT = null;
            RefreshResume();
            Repaint();
            SceneView.RepaintAll();
        }

        static float S(float x) { x = Mathf.Clamp01(x); return x * x * (3f - 2f * x); }

        // ───────────────────────── undo ─────────────────────────

        Snap TakeSnap()
        {
            var s = new Snap { p = m_P.Clone(), active = m_ActivePart, partOf = new int[m_Sess.Count][] };
            for (int i = 0; i < m_Sess.Count; i++) s.partOf[i] = (int[])m_Sess[i].partOf.Clone();
            return s;
        }

        void PushUndo() { PushSnap(TakeSnap()); }

        /// <summary>Records one undoable step: the state from before the change. Also registers it with Unity's Undo so Ctrl+Z works anywhere.</summary>
        void PushSnap(Snap s)
        {
            m_PendingSnap = null;
            m_Undo.Add(s);
            if (m_Undo.Count > 30) m_Undo.RemoveAt(0);
            m_Redo.Clear();
            if (m_Proxy != null)
            {
                Undo.RegisterCompleteObjectUndo(m_Proxy, "Tail Shaper");
                m_Proxy.rev = ++m_Rev;
            }
        }

        void OnUndoRedo()
        {
            if (!m_Active || m_Proxy == null) return;
            int r = m_Proxy.rev;
            if (r == m_Rev) return;
            bool undo = r < m_Rev;
            while (m_Rev != r)
            {
                if (undo) { InternalUndo(); m_Rev--; }
                else { InternalRedo(); m_Rev++; }
            }
            Repaint();
            SceneView.RepaintAll();
        }

        void InternalUndo()
        {
            if (m_Undo.Count == 0) return;
            var s = m_Undo[m_Undo.Count - 1];
            m_Undo.RemoveAt(m_Undo.Count - 1);
            m_Redo.Add(TakeSnap());
            RestoreSnap(s);
        }

        void InternalRedo()
        {
            if (m_Redo.Count == 0) return;
            var s = m_Redo[m_Redo.Count - 1];
            m_Redo.RemoveAt(m_Redo.Count - 1);
            m_Undo.Add(TakeSnap());
            RestoreSnap(s);
        }

        void RestoreSnap(Snap s)
        {
            m_PendingSnap = null;
            m_P = s.p.Clone();
            m_ActivePart = Mathf.Clamp(s.active, 0, 1);
            for (int i = 0; i < m_Sess.Count && i < s.partOf.Length; i++) m_Sess[i].partOf = s.partOf[i];
            m_OverlayDirty = true;
            RefitAll();
            Recompute(false);
        }

        // ───────────────────────── fitting ─────────────────────────

        static void BuildCum(Vector3[] pts, float[] cum)
        {
            cum[0] = 0f;
            for (int i = 1; i < pts.Length; i++) cum[i] = cum[i - 1] + Vector3.Distance(pts[i], pts[i - 1]);
        }

        /// <summary>Nearest point on a polyline: which segment, how far along it, and how far away the point is.</summary>
        static void Project(Vector3[] pts, Vector3 p, out int seg, out float frac, out float dist)
        {
            float best = float.MaxValue;
            seg = 0; frac = 0f;
            for (int i = 0; i + 1 < pts.Length; i++)
            {
                Vector3 a = pts[i], ab = pts[i + 1] - a;
                float l2 = ab.sqrMagnitude;
                float f = l2 > 1e-14f ? Mathf.Clamp01(Vector3.Dot(p - a, ab) / l2) : 0f;
                float d = (p - (a + ab * f)).sqrMagnitude;
                if (d < best) { best = d; seg = i; frac = f; }
            }
            dist = Mathf.Sqrt(best);
        }

        static Vector3[] Extend(Vector3[] nodes)
        {
            int k = nodes.Length;
            var p = new Vector3[k + 2];
            p[0] = nodes[0] - (nodes[1] - nodes[0]) * 0.5f;
            for (int i = 0; i < k; i++) p[i + 1] = nodes[i];
            p[k + 1] = nodes[k - 1] + (nodes[k - 1] - nodes[k - 2]) * 0.5f;
            return p;
        }

        Vector3 AvatarCenter()
        {
            if (m_Root == null) return Vector3.zero;
            var anim = m_Root.GetComponent<Animator>();
            if (anim != null && anim.isHuman)
            {
                var hips = anim.GetBoneTransform(HumanBodyBones.Hips);
                if (hips != null) return hips.position;
            }
            var rs = m_Root.GetComponentsInChildren<Renderer>();
            if (rs.Length == 0) return m_Root.transform.position;
            Bounds b = rs[0].bounds;
            for (int i = 1; i < rs.Length; i++) b.Encapsulate(rs[i].bounds);
            return b.center;
        }

        void RefitAll()
        {
            m_Fit = null;
            m_Shards.Clear();
            if (m_Root == null) return;
            var f = FitTail();
            if (f == null) return;
            m_Fit = f;
            f.closed = TailIsClosed();
            ComputeGroupData(f);
            ComputeRadii(f);
            ComputeFrames(f);
            ComputeSurface(f);
            BuildShards(f);
        }

        /// <summary>Finds the tail's centre line from the vertices selected as tail (on the original mesh): a curve from root to tip.</summary>
        Fit FitTail()
        {
            var ptT = new List<TT>(); var ptG = new List<int>(); var pts = new List<Vector3>();
            foreach (var t in m_Sess)
                for (int g = 0; g < t.m.groupCount; g++)
                    if (t.partOf[g] == 0) { ptT.Add(t); ptG.Add(g); pts.Add(t.m.gOrigWorld[g]); }
            int n = pts.Count;
            if (n < 12) return null;
            Vector3 mean = Vector3.zero;
            foreach (var p in pts) mean += p;
            mean /= n;

            // main direction: power iteration on the covariance matrix
            Vector3 axis = Vector3.zero;
            float far = 0f;
            foreach (var p in pts) { float d = (p - mean).sqrMagnitude; if (d > far) { far = d; axis = p - mean; } }
            if (axis.sqrMagnitude < 1e-12f) return null;
            axis.Normalize();
            float cxx = 0f, cyy = 0f, czz = 0f, cxy = 0f, cxz = 0f, cyz = 0f;
            foreach (var p in pts)
            {
                Vector3 d = p - mean;
                cxx += d.x * d.x; cyy += d.y * d.y; czz += d.z * d.z;
                cxy += d.x * d.y; cxz += d.x * d.z; cyz += d.y * d.z;
            }
            for (int it = 0; it < 24; it++)
            {
                Vector3 v = new Vector3(cxx * axis.x + cxy * axis.y + cxz * axis.z,
                                        cxy * axis.x + cyy * axis.y + cyz * axis.z,
                                        cxz * axis.x + cyz * axis.y + czz * axis.z);
                if (v.sqrMagnitude < 1e-20f) break;
                axis = v.normalized;
            }

            var ts = new float[n];
            for (int i = 0; i < n; i++) ts[i] = Vector3.Dot(pts[i] - mean, axis);
            var sorted = (float[])ts.Clone();
            Array.Sort(sorted);
            float tmin = sorted[Mathf.Clamp((int)(n * 0.01f), 0, n - 1)];
            float tmax = sorted[Mathf.Clamp((int)(n * 0.99f), 0, n - 1)];
            if (tmax - tmin < 1e-4f) return null;

            // a rough curve through the middle of the tail, then pulled onto the tail a few times so it follows bends
            var nodes = new Vector3[K];
            var acc = new Vector3[K];
            var cnt = new int[K];
            for (int i = 0; i < n; i++)
            {
                int b = Mathf.Clamp((int)((ts[i] - tmin) / (tmax - tmin) * K), 0, K - 1);
                acc[b] += pts[i]; cnt[b]++;
            }
            for (int k = 0; k < K; k++)
                nodes[k] = cnt[k] > 0 ? acc[k] / cnt[k] : mean + axis * (tmin + (k + 0.5f) / K * (tmax - tmin));

            var ps = new float[n];
            var cum = new float[K + 2];
            Vector3[] P = null;
            for (int iter = 0; iter < 5; iter++)
            {
                P = Extend(nodes);
                BuildCum(P, cum);
                float total = cum[K + 1];
                if (total < 1e-5f) return null;
                Array.Clear(cnt, 0, K);
                for (int k = 0; k < K; k++) acc[k] = Vector3.zero;
                for (int i = 0; i < n; i++)
                {
                    int seg; float fr, d;
                    Project(P, pts[i], out seg, out fr, out d);
                    float s = cum[seg] + fr * (cum[seg + 1] - cum[seg]);
                    ps[i] = s;
                    int b = Mathf.Clamp((int)(s / total * K), 0, K - 1);
                    acc[b] += pts[i]; cnt[b]++;
                }
                if (iter == 4) break;
                var next = (Vector3[])nodes.Clone();
                for (int k = 0; k < K; k++) if (cnt[k] > 0) next[k] = acc[k] / cnt[k];
                for (int k = 1; k < K - 1; k++) nodes[k] = 0.25f * next[k - 1] + 0.5f * next[k] + 0.25f * next[k + 1];
                nodes[0] = next[0];
                nodes[K - 1] = next[K - 1];
            }
            float totalP = cum[K + 1];

            // which end is the root? The one that touches the rest of the mesh; otherwise the one nearer the avatar's middle.
            float s0 = RootScore(ptT, ptG, ps, totalP, true), s1 = RootScore(ptT, ptG, ps, totalP, false);
            bool baseAtEnd1;
            if (Mathf.Abs(s0 - s1) > 0.05f) baseAtEnd1 = s1 > s0;
            else
            {
                Vector3 ctr = AvatarCenter();
                baseAtEnd1 = (P[P.Length - 1] - ctr).sqrMagnitude < (P[0] - ctr).sqrMagnitude;
            }
            if (m_P.flipBase) baseAtEnd1 = !baseAtEnd1;

            var f = new Fit();
            for (int i = 0; i <= M; i++)
            {
                float s = totalP * i / M;
                if (baseAtEnd1) s = totalP - s;
                int j = 0;
                while (j < P.Length - 2 && cum[j + 1] < s) j++;
                float seg = cum[j + 1] - cum[j];
                float fr = seg > 1e-9f ? Mathf.Clamp01((s - cum[j]) / seg) : 0f;
                f.c[i] = Vector3.Lerp(P[j], P[j + 1], fr);
            }
            ComputeTangents(f.c, f.T);
            float len = 0f;
            for (int i = 1; i <= M; i++) len += Vector3.Distance(f.c[i], f.c[i - 1]);
            if (len < 1e-5f) return null;
            f.total = len;
            return f;
        }

        static float RootScore(List<TT> ptT, List<int> ptG, float[] ps, float total, bool end0)
        {
            int cnt = 0, adj = 0;
            for (int i = 0; i < ps.Length; i++)
            {
                bool near = end0 ? ps[i] < 0.12f * total : ps[i] > 0.88f * total;
                if (!near) continue;
                cnt++;
                var t = ptT[i];
                foreach (int nb in t.m.nbr[ptG[i]]) if (t.partOf[nb] == -1) { adj++; break; }
            }
            return cnt > 0 ? (float)adj / cnt : 0f;
        }

        static void ComputeTangents(Vector3[] c, Vector3[] T)
        {
            Vector3 last = Vector3.up;
            for (int i = 0; i <= M; i++)
            {
                Vector3 d = c[Mathf.Min(i + 1, M)] - c[Mathf.Max(i - 1, 0)];
                if (d.sqrMagnitude > 1e-14f) last = d.normalized;
                T[i] = last;
            }
        }

        static void SegOf(float u, out int i, out float f)
        {
            float p = Mathf.Clamp01(u) * M;
            i = Mathf.Min((int)p, M - 1);
            f = p - i;
        }

        /// <summary>For every selected group: where along the original centre line it sits and its offset from it.</summary>
        void ComputeGroupData(Fit f)
        {
            foreach (var t in m_Sess)
                for (int g = 0; g < t.m.groupCount; g++)
                {
                    if (t.partOf[g] < 0) continue;
                    Vector3 p = t.m.gOrigWorld[g];
                    int seg; float fr, d;
                    Project(f.c, p, out seg, out fr, out d);
                    t.gu[g] = (seg + fr) / M;
                    t.grho[g] = p - Vector3.Lerp(f.c[seg], f.c[seg + 1], fr);
                }
        }

        static float Median(List<float> l)
        {
            if (l.Count == 0) return 0f;
            l.Sort();
            return l[l.Count / 2];
        }

        static void FillGaps(float[] a, bool[] has)
        {
            int n = a.Length;
            int first = -1;
            for (int i = 0; i < n; i++) if (has[i]) { first = i; break; }
            if (first < 0) { for (int i = 0; i < n; i++) a[i] = 0f; return; }
            for (int i = 0; i < first; i++) a[i] = a[first];
            int prev = first;
            for (int i = first + 1; i < n; i++)
            {
                if (has[i]) { prev = i; continue; }
                int next = -1;
                for (int j = i + 1; j < n; j++) if (has[j]) { next = j; break; }
                if (next < 0) a[i] = a[prev];
                else { float fr = (float)(i - prev) / (next - prev); a[i] = Mathf.Lerp(a[prev], a[next], fr); }
            }
        }

        static Vector3 TangentAt(Vector3[] T, float u)
        {
            int i; float fr;
            SegOf(u, out i, out fr);
            return Vector3.Lerp(T[i], T[i + 1], fr).normalized;
        }

        /// <summary>The tail's thickness along its length: the middle distance of the tail's surface from its centre line.</summary>
        void ComputeRadii(Fit f)
        {
            var lists = new List<float>[K];
            for (int k = 0; k < K; k++) lists[k] = new List<float>();
            foreach (var t in m_Sess)
                for (int g = 0; g < t.m.groupCount; g++)
                {
                    if (t.partOf[g] != 0) continue;
                    float u = t.gu[g];
                    Vector3 Tu = TangentAt(f.T, u);
                    Vector3 rho = t.grho[g];
                    Vector3 perp = rho - Tu * Vector3.Dot(rho, Tu);
                    lists[Mathf.Clamp((int)(u * K), 0, K - 1)].Add(perp.magnitude);
                }
            var rb = new float[K]; var has = new bool[K];
            for (int k = 0; k < K; k++) { has[k] = lists[k].Count > 0; rb[k] = Median(lists[k]); }
            FillGaps(rb, has);
            for (int i = 0; i <= M; i++)
            {
                float x = Mathf.Clamp((float)i / M * K - 0.5f, 0f, K - 1f);
                int a = Mathf.Min((int)x, K - 2);
                f.r[i] = Mathf.Lerp(rb[a], rb[a + 1], x - a);
            }
            for (int pass = 0; pass < 2; pass++)
            {
                var b = (float[])f.r.Clone();
                for (int i = 0; i <= M; i++)
                    f.r[i] = (b[Mathf.Max(i - 1, 0)] + 2f * b[i] + b[Mathf.Min(i + 1, M)]) * 0.25f;
            }
            float mx = 1e-5f;
            for (int i = 0; i <= M; i++) mx = Mathf.Max(mx, f.r[i]);
            f.rMax = mx;
            for (int i = 0; i <= M; i++) f.r[i] = Mathf.Max(f.r[i], 0.08f * mx);   // a floor so the tip never divides by ~0
        }

        /// <summary>Splits the fluff selection into its connected pieces and works out where each one is rooted on the tail.</summary>
        void BuildShards(Fit f)
        {
            m_Shards.Clear();
            for (int ti = 0; ti < m_Sess.Count; ti++)
            {
                var t = m_Sess[ti];
                int gc = t.m.groupCount;
                var seen = new bool[gc];
                var q = new Queue<int>();
                for (int g0 = 0; g0 < gc; g0++)
                {
                    if (t.partOf[g0] != 1 || seen[g0]) continue;
                    var sh = new Shard { target = ti };
                    seen[g0] = true;
                    q.Enqueue(g0);
                    while (q.Count > 0)
                    {
                        int g = q.Dequeue();
                        sh.groups.Add(g);
                        foreach (int nb in t.m.nbr[g])
                            if (!seen[nb] && t.partOf[nb] == 1) { seen[nb] = true; q.Enqueue(nb); }
                    }
                    FitShard(f, t, sh);
                    m_Shards.Add(sh);
                }
            }
        }

        static Vector3 AnyPerp(Vector3 v)
        {
            Vector3 a = Mathf.Abs(v.y) < 0.9f ? Vector3.up : Vector3.right;
            return Vector3.Cross(v, a).normalized;
        }

        void FitShard(Fit f, TT t, Shard sh)
        {
            // the groups nearest the tail's surface are the tuft's root
            var gaps = new List<KeyValuePair<float, int>>();
            foreach (int g in sh.groups)
            {
                int i; float fr;
                SegOf(t.gu[g], out i, out fr);
                Vector3 Tu = Vector3.Lerp(f.T[i], f.T[i + 1], fr).normalized;
                Vector3 rho = t.grho[g];
                float perp = (rho - Tu * Vector3.Dot(rho, Tu)).magnitude;
                float ro = Mathf.Lerp(f.r[i], f.r[i + 1], fr);
                gaps.Add(new KeyValuePair<float, int>(perp - ro, g));
            }
            gaps.Sort((a, b) => a.Key.CompareTo(b.Key));
            int k = Mathf.Clamp(gaps.Count / 5, Mathf.Min(3, gaps.Count), gaps.Count);
            k = Mathf.Max(k, 1);
            Vector3 A = Vector3.zero, dirSum = Vector3.zero;
            float umin = 1f, umax = 0f;
            for (int j = 0; j < k; j++)
            {
                int g = gaps[j].Value;
                A += t.m.gOrigWorld[g];
                Vector3 Tu = TangentAt(f.T, t.gu[g]);
                Vector3 pr = t.grho[g] - Tu * Vector3.Dot(t.grho[g], Tu);
                if (pr.sqrMagnitude > 1e-12f) dirSum += pr.normalized;
                umin = Mathf.Min(umin, t.gu[g]); umax = Mathf.Max(umax, t.gu[g]);
            }
            A /= k;
            sh.A = A;
            int seg; float frac, dist;
            Project(f.c, A, out seg, out frac, out dist);
            sh.uA = (seg + frac) / M;
            sh.rhoA = A - Vector3.Lerp(f.c[seg], f.c[seg + 1], frac);
            Vector3 To = TangentAt(f.T, sh.uA);
            Vector3 rp = sh.rhoA - To * Vector3.Dot(sh.rhoA, To);
            sh.rhat = rp.sqrMagnitude > 1e-12f ? rp.normalized : AnyPerp(To);
            float sRaw, res; Vector2 xy;
            SurfaceCoord(f, sh.uA, sh.rhoA, out sRaw, out xy, out res);
            sh.sA = Mathf.Clamp01(sRaw / f.sMax);
            sh.xyA = xy.sqrMagnitude > 1e-8f ? xy.normalized : Vector2.zero;
            sh.offA = res;
            sh.FA = CdfAt(f, sh.sA);
            sh.FMapped = sh.FA;
            float spreadAround = dirSum.magnitude / k;       // 1 = all root points on one side, near 0 = all the way round the tail
            sh.wrap = spreadAround < 0.55f || (umax - umin) > 0.3f;
            sh.angle = Mathf.Atan2(sh.xyA.y, sh.xyA.x);

            // the tuft's own shape: from its root to its farthest point, and the normal of its flat side
            Vector3 far = A; float fd = -1f;
            Vector3 mean = Vector3.zero;
            foreach (int g in sh.groups)
            {
                Vector3 p = t.m.gOrigWorld[g];
                mean += p;
                float d = (p - A).sqrMagnitude;
                if (d > fd) { fd = d; far = p; }
            }
            mean /= Mathf.Max(1, sh.groups.Count);
            sh.len = Mathf.Sqrt(Mathf.Max(fd, 0f));
            sh.axis = sh.len > 1e-6f ? (far - A) / sh.len : sh.rhat;
            float cxx = 0f, cyy = 0f, czz = 0f, cxy = 0f, cxz = 0f, cyz = 0f;
            foreach (int g in sh.groups)
            {
                Vector3 d = t.m.gOrigWorld[g] - mean;
                cxx += d.x * d.x; cyy += d.y * d.y; czz += d.z * d.z;
                cxy += d.x * d.y; cxz += d.x * d.z; cyz += d.y * d.z;
            }
            float tr = cxx + cyy + czz;
            // smallest spread direction = largest of (trace - C), found by power iteration
            Vector3 fn = Vector3.Cross(sh.axis, sh.rhat);
            if (fn.sqrMagnitude < 1e-8f) fn = AnyPerp(sh.axis);
            fn.Normalize();
            for (int it = 0; it < 30; it++)
            {
                Vector3 v = new Vector3((tr - cxx) * fn.x - cxy * fn.y - cxz * fn.z,
                                        -cxy * fn.x + (tr - cyy) * fn.y - cyz * fn.z,
                                        -cxz * fn.x - cyz * fn.y + (tr - czz) * fn.z);
                if (v.sqrMagnitude < 1e-20f) break;
                fn = v.normalized;
            }
            fn -= sh.axis * Vector3.Dot(fn, sh.axis);
            if (fn.sqrMagnitude < 1e-10f) fn = AnyPerp(sh.axis);
            fn.Normalize();
            if (Vector3.Dot(fn, sh.rhat) < 0f) fn = -fn;   // its flat side faces away from the tail
            sh.flat = fn;
        }

        // ───────────────────────── surface coordinates ─────────────────────────

        /// <summary>A frame that travels along the centre line without twisting, so "the same side of the tail" means the same thing everywhere.</summary>
        void ComputeFrames(Fit f)
        {
            Vector3 up = m_Root != null ? m_Root.transform.up : Vector3.up;
            Vector3 n0 = up - f.T[0] * Vector3.Dot(up, f.T[0]);
            if (n0.sqrMagnitude < 1e-8f) n0 = AnyPerp(f.T[0]);
            f.N[0] = n0.normalized;
            for (int i = 1; i <= M; i++)
            {
                Vector3 x = f.N[i - 1] - f.T[i] * Vector3.Dot(f.N[i - 1], f.T[i]);
                if (x.sqrMagnitude < 1e-10f) x = AnyPerp(f.T[i]);
                f.N[i] = x.normalized;
            }
            for (int i = 0; i <= M; i++)
            {
                f.Bn[i] = Vector3.Cross(f.T[i], f.N[i]);
                f.slopeO[i] = Slope(f.c, f.r, i);
            }
        }

        /// <summary>
        /// Where a point sits on the tail as a surface: how far from the root (measured along the tail, running over the
        /// rounded tip), which way around the tail, and how far it sticks out of the smooth tube.
        /// </summary>
        static void SurfaceCoord(Fit f, float u, Vector3 rho, out float sRaw, out Vector2 xy, out float res)
        {
            int i; float fr;
            SegOf(u, out i, out fr);
            Vector3 Tu = Vector3.Lerp(f.T[i], f.T[i + 1], fr).normalized;
            float par = Vector3.Dot(rho, Tu);
            Vector3 perp = rho - Tu * par;
            float q = perp.magnitude;
            float ru = Mathf.Lerp(f.r[i], f.r[i + 1], fr);
            float r0 = f.r[0], rt = f.r[M];
            // a closed tail starts at the middle of its root cap, so the cap becomes the back of the ball
            float off = f.closed ? r0 * Mathf.PI * 0.5f : 0f;
            if (u >= 1f - 1e-4f && par > 0f)
            {
                sRaw = off + f.total + rt * Mathf.Atan2(par, Mathf.Max(q, 1e-7f));
                res = Mathf.Sqrt(par * par + q * q) - rt;
            }
            else if (f.closed && u <= 1e-4f && par < 0f)
            {
                sRaw = r0 * Mathf.Atan2(q, -par);
                res = Mathf.Sqrt(par * par + q * q) - r0;
            }
            else
            {
                sRaw = off + Mathf.Max(0f, u * f.total);
                res = q - ru;
            }
            Vector3 Nu = Vector3.Lerp(f.N[i], f.N[i + 1], fr), Bu = Vector3.Lerp(f.Bn[i], f.Bn[i + 1], fr);
            xy = q > 1e-7f ? new Vector2(Vector3.Dot(perp, Nu) / q, Vector3.Dot(perp, Bu) / q) : Vector2.zero;
        }

        /// <summary>Averages a value with its neighbours over the main tail surface only, which irons out crinkles and spikes.</summary>
        static void SmoothTail(TT t, float[] a, int iters)
        {
            var tmp = new float[a.Length];
            for (int it = 0; it < iters; it++)
            {
                for (int g = 0; g < a.Length; g++)
                {
                    tmp[g] = a[g];
                    if (t.partOf[g] != 0) continue;
                    float sum = 0f; int cnt = 0;
                    foreach (int nb in t.m.nbr[g]) if (t.partOf[nb] == 0) { sum += a[nb]; cnt++; }
                    if (cnt > 0) tmp[g] = a[g] + 0.5f * (sum / cnt - a[g]);
                }
                Array.Copy(tmp, a, a.Length);
            }
        }

        static void SmoothTail(TT t, Vector2[] a, int iters)
        {
            var tmp = new Vector2[a.Length];
            for (int it = 0; it < iters; it++)
            {
                for (int g = 0; g < a.Length; g++)
                {
                    tmp[g] = a[g];
                    if (t.partOf[g] != 0) continue;
                    Vector2 sum = Vector2.zero; int cnt = 0;
                    foreach (int nb in t.m.nbr[g]) if (t.partOf[nb] == 0) { sum += a[nb]; cnt++; }
                    if (cnt > 0) tmp[g] = a[g] + 0.5f * (sum / cnt - a[g]);
                }
                Array.Copy(tmp, a, a.Length);
            }
        }

        /// <summary>Surface coordinates for every selected group, plus the table that spreads the tail's points evenly over the ball.</summary>
        /// <summary>True when no point of the tail touches the rest of the mesh: the tail is its own piece (usually pushed into the body).</summary>
        bool TailIsClosed()
        {
            foreach (var t in m_Sess)
                for (int g = 0; g < t.m.groupCount; g++)
                {
                    if (t.partOf[g] != 0) continue;
                    foreach (int nb in t.m.nbr[g]) if (t.partOf[nb] < 0) return false;
                }
            return true;
        }

        void ComputeSurface(Fit f)
        {
            float sMax = 1e-6f;
            foreach (var t in m_Sess)
            {
                for (int g = 0; g < t.m.groupCount; g++)
                {
                    if (t.partOf[g] < 0) continue;
                    float sRaw, res; Vector2 xy;
                    SurfaceCoord(f, t.gu[g], t.grho[g], out sRaw, out xy, out res);
                    t.gs[g] = sRaw; t.gxy[g] = xy; t.gres[g] = res;
                }
                SmoothTail(t, t.gs, 12);
                SmoothTail(t, t.gxy, 6);
                SmoothTail(t, t.gres, 2);
                for (int g = 0; g < t.m.groupCount; g++) if (t.partOf[g] == 0) sMax = Mathf.Max(sMax, t.gs[g]);
            }
            f.sMax = sMax;
            var hist = new float[H];
            foreach (var t in m_Sess)
                for (int g = 0; g < t.m.groupCount; g++)
                {
                    if (t.partOf[g] < 0) continue;
                    t.gs[g] = Mathf.Clamp01(t.gs[g] / sMax);
                    Vector2 xy = t.gxy[g];
                    t.gxy[g] = xy.sqrMagnitude > 1e-8f ? xy.normalized : Vector2.zero;
                    if (t.partOf[g] == 0) hist[Mathf.Min((int)(t.gs[g] * H), H - 1)] += 1f;
                }
            // the share of the tail's points between the root and each distance: used so they cover the ball evenly
            f.cdf[0] = 0f;
            for (int k = 0; k < H; k++) f.cdf[k + 1] = f.cdf[k] + hist[k] + 1e-3f;
            float tot = f.cdf[H];
            for (int k = 0; k <= H; k++) f.cdf[k] /= tot;
        }

        static float Slope(Vector3[] c, float[] r, int i)
        {
            int a = Mathf.Max(i - 1, 0), b = Mathf.Min(i + 1, M);
            float d = (c[b] - c[a]).magnitude;
            if (d < 1e-8f) return 0f;
            return Mathf.Clamp((r[b] - r[a]) / d, -6f, 6f);
        }

        static float CdfAt(Fit f, float s)
        {
            float x = Mathf.Clamp01(s) * H;
            int k = Mathf.Min((int)x, H - 1);
            return Mathf.Lerp(f.cdf[k], f.cdf[k + 1], x - k);
        }

        // ───────────────────────── deformation ─────────────────────────

        /// <summary>
        /// Works out the ball for the current settings. A tail that is its own piece becomes a whole ball, partly sunk into the
        /// body where the tail's root goes in. A tail joined to the body keeps its root ring exactly where it is, so it stays joined.
        /// </summary>
        void PrepareBall(Fit f, TailParams P)
        {
            var rt = m_Root.transform;
            float Ls = Mathf.Max(P.length, 0.02f);
            f.R = Mathf.Max(0.5f * f.total * Ls, 1e-4f);
            f.a = Mathf.Max(f.R * Mathf.Max(P.depth, 0.2f), 1e-4f);
            f.b = f.R * Mathf.Max(P.width, 0.2f);
            f.pinch = Mathf.Clamp(P.pinch, 0f, 0.8f);
            Vector3 A0 = f.c[Mathf.Max(1, M / 8)] - f.c[0];
            A0 = A0.sqrMagnitude > 1e-12f ? A0.normalized : f.T[0];
            Vector3 up = rt.up;
            Vector3 ax = Vector3.Cross(A0, up);
            if (ax.sqrMagnitude < 1e-6f) ax = rt.right;
            ax.Normalize();
            Quaternion Qt = Quaternion.AngleAxis(P.sideDeg, up) * Quaternion.AngleAxis(P.tiltDeg, ax);
            f.A = (Qt * A0).normalized;
            Vector3 nr = Qt * f.N[0];
            nr -= f.A * Vector3.Dot(nr, f.A);
            if (nr.sqrMagnitude < 1e-10f) nr = AnyPerp(f.A);
            f.ringN = nr.normalized;
            f.ringB = Vector3.Cross(f.A, f.ringN);
            if (f.closed)
            {
                f.cos0 = -1f;
                f.B = SkinPoint(f.c[0] - up * (P.dropCm * 0.01f), f.A);
                f.C = f.B + f.A * (f.a * (1f - 2f * Mathf.Clamp01(P.sink)));
            }
            else
            {
                float r0 = Mathf.Max(f.r[0], 1e-4f);
                f.pinch = 0f;
                f.b = Mathf.Max(f.b, r0 * 1.05f);
                float sin0 = Mathf.Min(r0 / f.b, 0.95f);
                f.cos0 = -Mathf.Sqrt(1f - sin0 * sin0);
                f.B = f.c[0];
                f.C = f.B - f.A * (f.a * f.cos0);
            }
            f.pole = f.C + f.A * f.a;
            f.ready = true;
        }

        /// <summary>Where the body's skin is on the line out of the tail's root along the ball's direction (the tail's own root if there's nothing).</summary>
        Vector3 SkinPoint(Vector3 root, Vector3 dir)
        {
            Vector3 o = root + dir * 1f;
            float best = -1f;
            foreach (var t in m_Sess)
            {
                var m = t.m;
                for (int i = 0; i + 2 < m.tris.Length; i += 3)
                {
                    int a = m.tris[i], b = m.tris[i + 1], c = m.tris[i + 2];
                    if (t.partOf[m.group[a]] >= 0 || t.partOf[m.group[b]] >= 0 || t.partOf[m.group[c]] >= 0) continue;
                    float d;
                    if (MeshTarget.RayTri(o, -dir, m.world[a], m.world[b], m.world[c], out d) && d <= 1.0001f && d > best) best = d;
                }
            }
            return best > 0f ? o - dir * best : root;
        }

        /// <summary>How wide the ball is at a height along its axis (1 = full width): it narrows towards the body.</summary>
        static float PinchAt(Fit f, float cphi)
        {
            return 1f - f.pinch * S(-cphi / 0.9f);
        }

        /// <summary>A point on the ball: F = 0 is the root (ring or back), 1 the far end (by surface area, so even F means even spacing),
        /// xy is the direction around the tail. Also gives the surface normal and the direction towards the far end.</summary>
        static void BallPoint(Fit f, float F, Vector2 xy, out Vector3 sp, out Vector3 nE, out Vector3 tN)
        {
            float cphi = f.cos0 + Mathf.Clamp01(F) * (1f - f.cos0);
            float sphi = Mathf.Sqrt(Mathf.Max(0f, 1f - cphi * cphi));
            Vector2 d2 = xy.sqrMagnitude > 1e-8f ? xy.normalized : new Vector2(1f, 0f);
            Vector3 dir = f.ringN * d2.x + f.ringB * d2.y;
            float bw = f.b * PinchAt(f, cphi);
            sp = f.C + f.A * (f.a * cphi) + dir * (bw * sphi);
            nE = (f.A * (cphi / f.a) + dir * (sphi / bw)).normalized;
            Vector3 tg = f.A * (f.a * sphi) - dir * (bw * cphi);
            tg -= nE * Vector3.Dot(tg, nE);
            tN = tg.sqrMagnitude > 1e-12f ? tg.normalized : AnyPerp(nE);
        }

        static Vector3 ProjectBall(Fit f, Vector3 p)
        {
            Vector3 rel = p - f.C;
            float ax = Vector3.Dot(rel, f.A);
            Vector3 pe = rel - f.A * ax;
            float pm = pe.magnitude;
            for (int it = 0; it < 3; it++)
            {
                float bw = f.b * PinchAt(f, Mathf.Clamp(ax / f.a, -1f, 1f));
                float k = Mathf.Sqrt((ax / f.a) * (ax / f.a) + (pm / bw) * (pm / bw));
                if (k < 1e-8f) return p;
                ax /= k; pm /= k;
            }
            Vector3 dir = pe.sqrMagnitude > 1e-16f ? pe.normalized : AnyPerp(f.A);
            return f.C + f.A * ax + dir * pm;
        }

        static Vector3 BallNormal(Fit f, Vector3 p)
        {
            Vector3 rel = p - f.C;
            float ax = Vector3.Dot(rel, f.A);
            Vector3 pe = rel - f.A * ax;
            float bw = f.b * PinchAt(f, Mathf.Clamp(ax / f.a, -1f, 1f));
            Vector3 n = f.A * (ax / (f.a * f.a)) + pe / (bw * bw);
            return n.sqrMagnitude > 1e-16f ? n.normalized : f.A;
        }

        /// <summary>The original tail surface's direction (towards the tip) and normal at a point.</summary>
        static void OrigFrame(Fit f, float u, Vector3 rhat, out Vector3 tO, out Vector3 nO)
        {
            int i; float fr;
            SegOf(u, out i, out fr);
            Vector3 To = Vector3.Lerp(f.T[i], f.T[i + 1], fr).normalized;
            float slO = Mathf.Lerp(f.slopeO[i], f.slopeO[i + 1], fr);
            Vector3 rh = rhat - To * Vector3.Dot(rhat, To);
            rh = rh.sqrMagnitude > 1e-12f ? rh.normalized : AnyPerp(To);
            tO = (To + rh * slO).normalized;
            nO = (rh - To * slO).normalized;
        }

        /// <summary>The turn that carries a tuft from the old tail surface onto the ball at the same angle, then stands it out.</summary>
        static Quaternion FluffRot(Vector3 tO, Vector3 nO, Vector3 tN, Vector3 nE, float standOutDeg)
        {
            Quaternion Q = Quaternion.LookRotation(tN, nE) * Quaternion.Inverse(Quaternion.LookRotation(tO, nO));
            if (Mathf.Abs(standOutDeg) > 0.01f) Q = Quaternion.AngleAxis(standOutDeg, Vector3.Cross(tN, nE)) * Q;
            return Q;
        }

        bool ReduceActive { get { return m_Output == OutputKind.Bake && m_P.reduce < 0.995f; } }

        /// <summary>Rebuilds the shown mesh: the original, with the tail and its fluff reshaped for the current settings.
        /// In the Select tab the original shape is shown so picking is precise.</summary>
        void Recompute(bool forceShow)
        {
            if (!m_Active || m_Root == null) return;
            bool show = (forceShow || m_Mode != Mode.Select) && m_Fit != null;
            Fit f = m_Fit;
            if (show) PrepareBall(f, m_P);
            float lift = m_P.fluffLiftCm * 0.01f;

            foreach (var t in m_Sess)
            {
                var m = t.m;
                Array.Copy(m.posOrig, t.posWork, m.n);
                Array.Copy(m.nrmOrig, t.nrmWork, m.n);
                if (m.HasTan) Array.Copy(m.tanOrig, t.tanWork, m.n);
                Array.Copy(t.gNsumOrig, t.gNsum, m.groupCount);
                for (int g = 0; g < m.groupCount; g++) t.rep[g] = -1;
            }
            m_ReducedFrom = m_ReducedTo = 0;

            if (show)
            {
                float round = Mathf.Clamp01(m_P.round);
                float smooth = Mathf.Clamp01(m_P.smooth);
                float neck = Mathf.Max(m_P.neck, 0.005f);
                int iters = Mathf.RoundToInt(smooth * 10f);
                float detail = (1f - smooth) * Mathf.Clamp(f.b / Mathf.Max(f.rMax, 1e-5f), 0.3f, 3f);

                // the main tail: every point goes to the same spot on the ball (evenly spread, keeping its side), then gets relaxed
                foreach (var t in m_Sess)
                {
                    var m = t.m;
                    int gc = m.groupCount;
                    for (int g = 0; g < gc; g++)
                    {
                        if (t.partOf[g] != 0) continue;
                        Vector3 sp, nE, tN;
                        float F = CdfAt(f, t.gs[g]);
                        t.gF[g] = F;
                        BallPoint(f, F, t.gxy[g], out sp, out nE, out tN);
                        t.gBall[g] = sp;
                    }
                    if (iters > 0)
                    {
                        var tmp = new Vector3[gc];
                        for (int it = 0; it < iters; it++)
                        {
                            for (int g = 0; g < gc; g++)
                            {
                                if (t.partOf[g] != 0) continue;
                                tmp[g] = t.gBall[g];
                                float w = f.closed ? 1f : S(t.gs[g] / neck);
                                if (w <= 0f) continue;
                                Vector3 sum = Vector3.zero; int cnt = 0;
                                foreach (int nb in m.nbr[g]) if (t.partOf[nb] == 0) { sum += t.gBall[nb]; cnt++; }
                                if (cnt == 0) continue;
                                Vector3 p = t.gBall[g] + (sum / cnt - t.gBall[g]) * (0.5f * w);
                                tmp[g] = Vector3.Lerp(t.gBall[g], ProjectBall(f, p), w);
                            }
                            for (int g = 0; g < gc; g++) if (t.partOf[g] == 0) t.gBall[g] = tmp[g];
                        }
                    }
                    for (int g = 0; g < gc; g++)
                    {
                        if (t.partOf[g] != 0) continue;
                        Vector3 p = t.gBall[g];
                        if (detail > 0f) p += BallNormal(f, p) * (t.gres[g] * detail);
                        float w = (f.closed ? 1f : S(t.gs[g] / neck)) * round;
                        t.gBall[g] = Vector3.Lerp(m.gOrigWorld[g], p, w);
                    }
                }

                if (ReduceActive) ReduceTail(f);

                foreach (var t in m_Sess)
                {
                    var m = t.m;
                    for (int g = 0; g < m.groupCount; g++)
                    {
                        if (t.partOf[g] != 0) continue;
                        Vector3 world = t.gBall[g];
                        for (int k = m.gVertStart[g]; k < m.gVertStart[g + 1]; k++)
                        {
                            int v = m.gVerts[k];
                            if (!m.skinOk[v]) continue;
                            t.posWork[v] = m.skinInv[v].MultiplyPoint3x4(world);
                        }
                    }
                }

                // the fluff: every tuft gets about the same length and is set evenly around the lower part of the ball. Each one
                // lies along the ball and flows down over it like fur (and a little back over its edge), its tip lifting off, so
                // the tips spill past the ball's outline. Small differences in angle and length keep it from looking stamped.
                var ordered = new List<Shard>(m_Shards);
                ordered.Sort((x, y) => x.angle.CompareTo(y.angle));
                int nSh = ordered.Count;
                float arc = Mathf.Clamp(m_P.fluffArc, 0f, 360f) * Mathf.Deg2Rad;
                Vector3 upW = m_Root.transform.up;
                float Lbase = 1.05f * f.R * Mathf.Max(m_P.fluffSize, 0.01f);
                for (int k = 0; k < nSh; k++)
                {
                    var sh = ordered[k];
                    var t = m_Sess[sh.target];
                    var m = t.m;
                    float jit = (k * 0.618f) % 1f - 0.5f;
                    float th = Mathf.PI + m_P.fluffTurnDeg * Mathf.Deg2Rad;
                    if (arc >= 2f * Mathf.PI - 1e-3f) th += 2f * Mathf.PI * k / nSh;
                    else if (nSh > 1) th += arc * (k - (nSh - 1) * 0.5f) / (nSh - 1);
                    float Fk = Mathf.Clamp01(m_P.fluffRing + (nSh > 2 ? (k % 2 == 1 ? 0.07f : -0.07f) : 0f));
                    sh.FMapped = Fk;
                    Vector3 sp, nk, tk;
                    BallPoint(f, Fk, new Vector2(Mathf.Cos(th), Mathf.Sin(th)), out sp, out nk, out tk);
                    Vector3 down = -upW - nk * Vector3.Dot(-upW, nk);
                    down = down.sqrMagnitude > 1e-10f ? down.normalized : Vector3.zero;
                    Vector3 flow = -tk * m_P.fluffAway + down * m_P.fluffDroop;
                    flow = flow.sqrMagnitude > 1e-10f ? flow.normalized : -tk;
                    float al = (m_P.fluffStandOutDeg + 20f * jit) * Mathf.Deg2Rad;
                    Vector3 tip = (flow * Mathf.Cos(al) + nk * Mathf.Sin(al)).normalized;
                    Vector3 flat = nk - tip * Vector3.Dot(nk, tip);
                    if (flat.sqrMagnitude < 1e-10f) flat = AnyPerp(tip);
                    Quaternion Q = Quaternion.LookRotation(tip, flat) * Quaternion.Inverse(Quaternion.LookRotation(sh.axis, sh.flat));
                    float Lt = Lbase * (1f + 0.25f * jit);
                    float sc = Lt / Mathf.Max(sh.len, 1e-5f);
                    Vector3 root = sp - nk * (0.12f * Lt) + nk * lift;
                    foreach (int g in sh.groups)
                    {
                        t.gF[g] = Fk;
                        for (int kk = m.gVertStart[g]; kk < m.gVertStart[g + 1]; kk++)
                        {
                            int v = m.gVerts[kk];
                            if (!m.skinOk[v]) continue;
                            Vector3 w0 = m.skin[v].MultiplyPoint3x4(m.posOrig[v]);
                            Vector3 w1 = m_P.fluffHide ? f.C : root + Q * ((w0 - sh.A) * sc);
                            t.posWork[v] = m.skinInv[v].MultiplyPoint3x4(Vector3.Lerp(w0, w1, round));
                        }
                    }
                }

                // turn the normals and tangents along with the surface they sit on
                foreach (var t in m_Sess)
                {
                    var m = t.m;
                    for (int g = 0; g < m.groupCount; g++)
                    {
                        if (t.partOf[g] < 0) continue;
                        Vector3 nw = MeshTarget.GroupNormalSum(m, t.posWork, g);
                        Vector3 old = t.gNsumOrig[g];
                        t.gNsum[g] = nw;
                        if (old.sqrMagnitude < 1e-16f || nw.sqrMagnitude < 1e-16f) continue;
                        Quaternion q = Quaternion.FromToRotation(old.normalized, nw.normalized);
                        for (int k = m.gVertStart[g]; k < m.gVertStart[g + 1]; k++)
                        {
                            int v = m.gVerts[k];
                            t.nrmWork[v] = (q * m.nrmOrig[v]).normalized;
                            if (m.HasTan)
                            {
                                Vector4 tv = m.tanOrig[v];
                                Vector3 r = q * new Vector3(tv.x, tv.y, tv.z);
                                t.tanWork[v] = new Vector4(r.x, r.y, r.z, tv.w);
                            }
                        }
                    }
                }
            }

            foreach (var t in m_Sess)
            {
                MeshTarget.RefreshWorld(t.m, t.posWork);
                Upload(t);
            }
            m_OverlayDirty = true;
        }

        /// <summary>
        /// Polygon reducer for the tail: the ball is cut into patches of about equal size (rings from the root to the far end,
        /// each cut into about square pieces), and all the tail points in one patch are merged into one. The triangles between
        /// merged points fold away to nothing and are removed when the mesh is baked. The root ring and points the fluff or the
        /// body are attached to are never merged, so nothing tears open.
        /// </summary>
        void ReduceTail(Fit f)
        {
            int eligible = 0;
            foreach (var t in m_Sess)
                for (int g = 0; g < t.m.groupCount; g++) if (Mergeable(t, g)) eligible++;
            if (eligible < 16) return;
            int target = Mathf.Max(12, Mathf.RoundToInt(eligible * Mathf.Clamp(m_P.reduce, 0.03f, 1f)));

            // pick the number of rings that gives about the wanted number of patches
            int bestNb = 2; int[] bestNth = null; int bestDiff = int.MaxValue;
            for (int nb = 2; nb <= 160; nb++)
            {
                var nth = RingPieces(f, nb);
                int tot = 0; foreach (int x in nth) tot += x;
                int diff = Mathf.Abs(tot - target);
                if (diff < bestDiff) { bestDiff = diff; bestNb = nb; bestNth = nth; }
                if (tot > target) break;
            }

            foreach (var t in m_Sess)
            {
                var m = t.m;
                var cells = new Dictionary<long, List<int>>();
                for (int g = 0; g < m.groupCount; g++)
                {
                    if (!Mergeable(t, g)) continue;
                    m_ReducedFrom++;
                    float F = t.gF[g];
                    int band = Mathf.Clamp((int)(F * bestNb), 0, bestNb - 1);
                    Vector2 xy = t.gxy[g];
                    float ang = (Mathf.Atan2(xy.y, xy.x) + Mathf.PI) / (2f * Mathf.PI);
                    int n = bestNth[band];
                    int piece = Mathf.Clamp((int)(ang * n), 0, n - 1);
                    long key = (long)band * 100000 + piece;
                    List<int> l;
                    if (!cells.TryGetValue(key, out l)) { l = new List<int>(); cells[key] = l; }
                    l.Add(g);
                }
                foreach (var l in cells.Values)
                {
                    m_ReducedTo++;
                    if (l.Count < 2) continue;
                    Vector3 mean = Vector3.zero;
                    foreach (int g in l) mean += t.gBall[g];
                    mean /= l.Count;
                    if (m_P.smooth > 0.5f && m_P.round > 0.99f) mean = Vector3.Lerp(mean, ProjectBall(f, mean), (m_P.smooth - 0.5f) * 2f);
                    int keep = l[0]; float best = float.MaxValue;
                    foreach (int g in l) { float d = (t.gBall[g] - mean).sqrMagnitude; if (d < best) { best = d; keep = g; } }
                    foreach (int g in l) { t.gBall[g] = mean; if (g != keep) t.rep[g] = keep; }
                }
            }
        }

        bool Mergeable(TT t, int g)
        {
            if (t.partOf[g] != 0) return false;
            if (m_Fit != null && !m_Fit.closed && t.gs[g] < Mathf.Max(m_P.neck, 0.005f)) return false;
            foreach (int nb in t.m.nbr[g]) if (t.partOf[nb] != 0) return false;
            return true;
        }

        /// <summary>For a ball cut into nb rings (of equal area), how many about square pieces each ring is cut into.</summary>
        static int[] RingPieces(Fit f, int nb)
        {
            var nth = new int[nb];
            for (int k = 0; k < nb; k++)
            {
                float c0 = f.cos0 + (float)k / nb * (1f - f.cos0);
                float c1 = f.cos0 + (float)(k + 1) / nb * (1f - f.cos0);
                float p0 = Mathf.Acos(Mathf.Clamp(c0, -1f, 1f)), p1 = Mathf.Acos(Mathf.Clamp(c1, -1f, 1f));
                float h = Mathf.Max(1e-6f, (p0 - p1) * 0.5f * (f.a + f.b));
                float circ = 2f * Mathf.PI * f.b * Mathf.Sin(0.5f * (p0 + p1));
                nth[k] = Mathf.Max(1, Mathf.RoundToInt(circ / h));
            }
            return nth;
        }

        static void Upload(TT t)
        {
            var pv = t.m.preview;
            if (pv == null) return;
            pv.vertices = t.posWork;
            pv.normals = t.nrmWork;
            if (t.m.HasTan) pv.tangents = t.tanWork;
            pv.RecalculateBounds();
        }

        void SetMode(Mode m)
        {
            if (m == m_Mode) return;
            if (m_Mode == Mode.Select) RefitAll();
            m_Mode = m;
            m_Stroking = false;
            m_HoverT = null;
            Recompute(false);
            SceneView.RepaintAll();
        }

        // ───────────────────────── selection ─────────────────────────

        float Radius { get { return m_BrushCm * 0.01f; } }

        void PaintSelectAt(Vector3 c)
        {
            float r2 = Radius * Radius;
            foreach (var t in m_Sess)
            {
                var m = t.m;
                for (int g = 0; g < m.groupCount; g++)
                {
                    if ((m.gWorld[g] - c).sqrMagnitude > r2) continue;
                    if (!m_StrokeRemove) { if (t.partOf[g] != m_ActivePart) { t.partOf[g] = m_ActivePart; m_OverlayDirty = true; } }
                    else if (t.partOf[g] == m_ActivePart) { t.partOf[g] = -1; m_OverlayDirty = true; }
                }
            }
        }

        int[] IslandArray(MeshTarget m) { return m.IslandArray(m_LinkMode == LinkMode.UVIsland); }

        /// <summary>Blender-style L: puts the whole connected piece under the cursor into the active part (or takes it out).</summary>
        void LinkedAtHover(bool add)
        {
            if (m_HoverT == null || m_HoverTri < 0) return;
            PushUndo();
            var m = m_HoverT.m;
            LinkIsland(m_HoverT, IslandArray(m)[m.tris[m_HoverTri * 3]], add);
            m_OverlayDirty = true;
            m_Status = null;
            Repaint();
            SceneView.RepaintAll();
        }

        void LinkIsland(TT t, int island, bool add)
        {
            var arr = IslandArray(t.m);
            for (int v = 0; v < t.m.n; v++)
            {
                if (arr[v] != island) continue;
                int g = t.m.group[v];
                if (add) t.partOf[g] = m_ActivePart;
                else if (t.partOf[g] == m_ActivePart) t.partOf[g] = -1;
            }
        }

        void Grow()
        {
            foreach (var t in m_Sess)
            {
                var add = new List<int>();
                for (int g = 0; g < t.m.groupCount; g++)
                {
                    if (t.partOf[g] >= 0) continue;
                    foreach (int nb in t.m.nbr[g]) if (t.partOf[nb] == m_ActivePart) { add.Add(g); break; }
                }
                foreach (int g in add) t.partOf[g] = m_ActivePart;
            }
            m_OverlayDirty = true;
        }

        void Shrink()
        {
            foreach (var t in m_Sess)
            {
                var rem = new List<int>();
                for (int g = 0; g < t.m.groupCount; g++)
                {
                    if (t.partOf[g] != m_ActivePart) continue;
                    foreach (int nb in t.m.nbr[g]) if (t.partOf[nb] != m_ActivePart) { rem.Add(g); break; }
                }
                foreach (int g in rem) t.partOf[g] = -1;
            }
            m_OverlayDirty = true;
        }

        /// <summary>The top bone of every chain with "tail" in its name (not the bones this tool adds).</summary>
        List<Transform> FindTailBoneList()
        {
            var list = new List<Transform>();
            if (m_Root == null) return list;
            foreach (var tr in m_Root.GetComponentsInChildren<Transform>(true))
            {
                string n = tr.name.ToLowerInvariant();
                if (!n.Contains("tail") || n.Contains("detail") || n.Contains("retail") || n.Contains("tailor") || n.Contains("ponytail")) continue;
                if (tr.name == BallBoneName || tr.name == BallEndName) continue;
                var p = tr.parent;
                if (p != null && p != m_Root.transform && p.name.ToLowerInvariant().Contains("tail")) continue;
                list.Add(tr);
            }
            return list;
        }

        void FindTailBones()
        {
            m_TailBones.Clear();
            m_TailBones.AddRange(FindTailBoneList());
            m_Status = m_TailBones.Count == 0
                ? "No bones with \"tail\" in the name were found. Drag your tail bone in manually, or just select the tail with the brush or L."
                : "Found " + m_TailBones.Count + " tail bone(s).";
        }

        /// <summary>Selects everything weighted to the tail bones as the tail, then works out which pieces are fluff.</summary>
        void AutoDetect()
        {
            var set = new HashSet<Transform>();
            foreach (var b in m_TailBones) if (b != null) foreach (var c in b.GetComponentsInChildren<Transform>(true)) set.Add(c);
            if (set.Count == 0) { m_Status = "Add at least one tail bone first (Find tail bones)."; return; }
            int picked = 0;
            PushUndo();
            foreach (var t in m_Sess)
            {
                var m = t.m;
                if (m.smr == null || m.bw == null || m.bw.Length != m.n) continue;
                var bones = m.smr.bones;
                var isB = new bool[bones.Length];
                for (int j = 0; j < bones.Length; j++) isB[j] = bones[j] != null && set.Contains(bones[j]);
                for (int v = 0; v < m.n; v++)
                {
                    var b = m.bw[v];
                    float w = 0f;
                    if (b.boneIndex0 < isB.Length && isB[b.boneIndex0]) w += b.weight0;
                    if (b.boneIndex1 < isB.Length && isB[b.boneIndex1]) w += b.weight1;
                    if (b.boneIndex2 < isB.Length && isB[b.boneIndex2]) w += b.weight2;
                    if (b.boneIndex3 < isB.Length && isB[b.boneIndex3]) w += b.weight3;
                    if (w >= m_BoneThreshold) { t.partOf[m.group[v]] = 0; picked++; }
                }
            }
            if (picked == 0)
            {
                m_Status = "Nothing is weighted to those bones. Check the bones, lower Min bone weight, or select the tail by hand.";
                m_OverlayDirty = true;
                return;
            }
            int added = CompletePieces(0);
            SplitFluff();
            m_OverlayDirty = true;
            int tufts = m_Shards.Count;
            m_Status = m_Fit == null
                ? "Selected the tail from the bone weights, but couldn't fit a tail shape to it. Check the selection."
                : "Tail selected from the bone weights" + (added > 0 ? " (plus " + added + " points of the same mesh pieces that are only lightly weighted, like the root inside the body)" : "") + ", and " + tufts + " piece" + (tufts == 1 ? "" : "s") + " of fluff found. Check it in the Scene view (orange = tail, green = fluff) and fix anything with the brush or L.";
        }

        /// <summary>
        /// Every connected mesh piece that is already at least half selected (as anything) gets the rest of it added to the given
        /// part. This catches the root of a tail that is pushed into the body and weighted mostly to the hips. Returns how many points were added.
        /// </summary>
        int CompletePieces(int part)
        {
            int added = 0;
            foreach (var t in m_Sess)
            {
                int gc = t.m.groupCount;
                var seen = new bool[gc];
                var q = new Queue<int>();
                var list = new List<int>();
                for (int g0 = 0; g0 < gc; g0++)
                {
                    if (seen[g0] || t.partOf[g0] < 0) continue;
                    list.Clear();
                    seen[g0] = true; q.Enqueue(g0);
                    int sel = 0;
                    while (q.Count > 0)
                    {
                        int g = q.Dequeue();
                        list.Add(g);
                        if (t.partOf[g] >= 0) sel++;
                        foreach (int nb in t.m.nbr[g]) if (!seen[nb]) { seen[nb] = true; q.Enqueue(nb); }
                    }
                    if (sel * 2 < list.Count) continue;
                    foreach (int g in list) if (t.partOf[g] < 0) { t.partOf[g] = part; added++; }
                }
            }
            m_OverlayDirty = true;
            return added;
        }

        /// <summary>Of everything currently selected as tail: the biggest connected piece stays the tail, the other pieces become
        /// fluff, and so does anything that sticks far out of the tail's tube.</summary>
        void SplitFluff()
        {
            var comps = new List<List<int>>();
            var compT = new List<int>();
            for (int ti = 0; ti < m_Sess.Count; ti++)
            {
                var t = m_Sess[ti];
                int gc = t.m.groupCount;
                var seen = new bool[gc];
                var q = new Queue<int>();
                for (int g0 = 0; g0 < gc; g0++)
                {
                    if (t.partOf[g0] != 0 || seen[g0]) continue;
                    var list = new List<int>();
                    seen[g0] = true;
                    q.Enqueue(g0);
                    while (q.Count > 0)
                    {
                        int g = q.Dequeue();
                        list.Add(g);
                        foreach (int nb in t.m.nbr[g])
                            if (!seen[nb] && t.partOf[nb] == 0) { seen[nb] = true; q.Enqueue(nb); }
                    }
                    comps.Add(list);
                    compT.Add(ti);
                }
            }
            if (comps.Count == 0) return;
            int main = 0;
            for (int i = 1; i < comps.Count; i++) if (comps[i].Count > comps[main].Count) main = i;
            for (int i = 0; i < comps.Count; i++)
            {
                if (i == main) continue;
                var t = m_Sess[compT[i]];
                foreach (int g in comps[i]) t.partOf[g] = 1;
            }

            // pieces of the tail that stick well out of its tube are fluff too (tufts that are welded onto the tail), if asked for
            RefitAll();
            if (m_Fit != null && m_P.fluffCarve)
            {
                Fit f = m_Fit;
                float k = Mathf.Max(1.1f, m_P.fluffDetect);
                foreach (var t in m_Sess)
                    for (int g = 0; g < t.m.groupCount; g++)
                    {
                        if (t.partOf[g] != 0) continue;
                        float u = t.gu[g];
                        if (u < 0.04f) continue;
                        int i; float fr;
                        SegOf(u, out i, out fr);
                        Vector3 Tu = Vector3.Lerp(f.T[i], f.T[i + 1], fr).normalized;
                        Vector3 rho = t.grho[g];
                        float d = (rho - Tu * Vector3.Dot(rho, Tu)).magnitude;
                        float ro = Mathf.Lerp(f.r[i], f.r[i + 1], fr);
                        if (d > k * ro && d - ro > 0.003f) t.partOf[g] = 1;
                    }
                RefitAll();
            }
        }

        // ───────────────────────── input ─────────────────────────

        void BeginStroke(Event e)
        {
            m_Stroking = false;
            if (m_Mode != Mode.Select || !m_HasHover) return;
            if (m_SelTool == SelTool.Linked) { LinkedAtHover(!(e.control || e.command)); return; }
            m_StrokeRemove = e.control || e.command;
            m_Stroking = true;
            PushUndo();
            PaintSelectAt(m_Hover);
        }

        void DragStroke()
        {
            if (m_Stroking && m_Mode == Mode.Select && m_HasHover) PaintSelectAt(m_Hover);
        }

        void EndStroke()
        {
            m_Stroking = false;
            m_OverlayDirty = true;
            Repaint();
        }

        void UpdateHover(Event e)
        {
            Ray ray = HandleUtility.GUIPointToWorldRay(e.mousePosition);
            MeshTarget ht; int tri;
            m_HasHover = MeshTarget.Raycast(m_Meshes, ray, out m_Hover, out m_HoverN, out ht, out tri);
            m_HoverT = null;
            if (m_HasHover) foreach (var t in m_Sess) if (t.m == ht) { m_HoverT = t; break; }
            m_HoverTri = m_HasHover ? tri : -1;
            if (m_Mode == Mode.Select && m_SelTool == SelTool.Linked)
            {
                int isl = (m_HasHover && m_HoverT != null) ? IslandArray(ht)[ht.tris[tri * 3]] : -1;
                if (isl != m_HoverIsland || m_HoverT == null) { m_HoverIsland = isl; RebuildHoverMesh(); }
            }
        }

        // ───────────────────────── scene view ─────────────────────────

        void EnsureOverlayMat()
        {
            if (m_OverlayMat != null) return;
            var sh = Shader.Find("Hidden/Internal-Colored");
            if (sh == null) return;
            m_OverlayMat = new Material(sh) { hideFlags = HideFlags.HideAndDontSave };
            m_OverlayMat.SetInt("_SrcBlend", (int)BlendMode.SrcAlpha);
            m_OverlayMat.SetInt("_DstBlend", (int)BlendMode.OneMinusSrcAlpha);
            m_OverlayMat.SetInt("_Cull", 0);
            m_OverlayMat.SetInt("_ZWrite", 0);
            if (m_OverlayMat.HasProperty("_ZTest")) m_OverlayMat.SetInt("_ZTest", (int)CompareFunction.LessEqual);
        }

        void RebuildOverlay()
        {
            foreach (var t in m_Sess)
            {
                var m = t.m;
                var verts = new List<Vector3>();
                var cols = new List<Color>();
                for (int i = 0; i < m.tris.Length; i += 3)
                {
                    int a = m.tris[i], b = m.tris[i + 1], c = m.tris[i + 2];
                    int pa = t.partOf[m.group[a]], pb = t.partOf[m.group[b]], pcc = t.partOf[m.group[c]];
                    if (pa < 0 && pb < 0 && pcc < 0) continue;
                    int part = pa >= 0 ? pa : (pb >= 0 ? pb : pcc);
                    int same = (pa == part ? 1 : 0) + (pb == part ? 1 : 0) + (pcc == part ? 1 : 0);
                    Color baseCol = part == 0 ? TailColor : FluffColor;
                    float alpha = same >= 2 ? (part == m_ActivePart ? 0.6f : 0.4f) : 0.18f;
                    Color col = new Color(baseCol.r, baseCol.g, baseCol.b, alpha);
                    int[] idx = { a, b, c };
                    foreach (int v in idx)
                    {
                        Vector3 nrm = m.skin[v].MultiplyVector(t.nrmWork[v]).normalized;
                        verts.Add(m.world[v] + nrm * 0.0006f);
                        cols.Add(col);
                    }
                }
                if (m.overlay == null)
                    m.overlay = new Mesh { hideFlags = HideFlags.HideAndDontSave, indexFormat = IndexFormat.UInt32 };
                m.overlay.Clear();
                if (verts.Count == 0) continue;
                var tris = new int[verts.Count];
                for (int i = 0; i < tris.Length; i++) tris[i] = i;
                m.overlay.SetVertices(verts);
                m.overlay.SetColors(cols);
                m.overlay.SetTriangles(tris, 0);
            }
            m_OverlayDirty = false;
        }

        void RebuildHoverMesh()
        {
            if (m_HoverMesh == null) m_HoverMesh = new Mesh { hideFlags = HideFlags.HideAndDontSave, indexFormat = IndexFormat.UInt32 };
            m_HoverMesh.Clear();
            if (m_HoverT == null || m_HoverIsland < 0) return;
            var t = m_HoverT;
            var m = t.m;
            var arr = IslandArray(m);
            var verts = new List<Vector3>();
            var cols = new List<Color>();
            Color col = new Color(1f, 1f, 1f, 0.35f);
            for (int i = 0; i + 2 < m.tris.Length; i += 3)
            {
                if (arr[m.tris[i]] != m_HoverIsland) continue;
                for (int k = 0; k < 3; k++)
                {
                    int v = m.tris[i + k];
                    Vector3 nrm = m.skin[v].MultiplyVector(t.nrmWork[v]).normalized;
                    verts.Add(m.world[v] + nrm * 0.0009f);
                    cols.Add(col);
                }
            }
            if (verts.Count == 0) return;
            var tris = new int[verts.Count];
            for (int i = 0; i < tris.Length; i++) tris[i] = i;
            m_HoverMesh.SetVertices(verts);
            m_HoverMesh.SetColors(cols);
            m_HoverMesh.SetTriangles(tris, 0);
        }

        void OnSceneGUI(SceneView sv)
        {
            if (!m_Active) return;
            Event e = Event.current;

            if (e.type == EventType.Repaint)
            {
                if (m_OverlayDirty) RebuildOverlay();
                EnsureOverlayMat();
                if (m_OverlayMat != null && sv.camera != null)
                {
                    if (m_ShowColors)
                        foreach (var t in m_Sess)
                            if (t.m.overlay != null && t.m.overlay.vertexCount > 0)
                                Graphics.DrawMesh(t.m.overlay, Matrix4x4.identity, m_OverlayMat, 0, sv.camera);
                    if (m_Mode == Mode.Select && m_SelTool == SelTool.Linked && m_HoverMesh != null && m_HoverMesh.vertexCount > 0)
                        Graphics.DrawMesh(m_HoverMesh, Matrix4x4.identity, m_OverlayMat, 0, sv.camera);
                }
            }

            if (e.type == EventType.KeyDown && e.keyCode == KeyCode.H && !e.control && !e.command && !e.alt && !e.shift)
            {
                SetShowColors(!m_ShowColors);
                e.Use();
                return;
            }

            if (e.type == EventType.KeyDown && e.keyCode == KeyCode.L && m_Mode == Mode.Select && !e.control && !e.command && !e.alt)
            {
                LinkedAtHover(!e.shift);
                e.Use();
                return;
            }

            if (m_Mode == Mode.Shape)
            {
                if (e.type == EventType.MouseDown) m_PendingSnap = TakeSnap();
                if (e.type == EventType.MouseUp) m_PendingSnap = null;
                ShapeHandles();
                return;
            }

            int id = GUIUtility.GetControlID(FocusType.Passive);
            switch (e.GetTypeForControl(id))
            {
                case EventType.Layout:
                    HandleUtility.AddDefaultControl(id);
                    break;
                case EventType.MouseMove:
                    UpdateHover(e); sv.Repaint();
                    break;
                case EventType.MouseDown:
                    if (e.button == 0 && !e.alt)
                    {
                        UpdateHover(e);
                        BeginStroke(e);
                        GUIUtility.hotControl = id;
                        e.Use();
                    }
                    break;
                case EventType.MouseDrag:
                    if (GUIUtility.hotControl == id)
                    {
                        UpdateHover(e);
                        DragStroke();
                        e.Use();
                        sv.Repaint();
                    }
                    break;
                case EventType.MouseUp:
                    if (GUIUtility.hotControl == id && e.button == 0)
                    {
                        EndStroke();
                        GUIUtility.hotControl = 0;
                        e.Use();
                    }
                    break;
                case EventType.Repaint:
                    if (m_HasHover && m_SelTool == SelTool.Brush)
                    {
                        Handles.color = m_ActivePart == 0 ? TailColor : FluffColor;
                        Handles.DrawWireDisc(m_Hover, m_HoverN, Radius);
                    }
                    break;
            }
        }

        void SetShowColors(bool on)
        {
            m_ShowColors = on;
            EditorPrefs.SetBool(ShowColorsPref, on);
            Repaint();
            SceneView.RepaintAll();
        }

        void ShapeHandles()
        {
            if (m_Fit == null || !m_Fit.ready) return;
            Fit f = m_Fit;
            Handles.color = new Color(0.8f, 0.8f, 0.8f, 0.5f);
            Handles.DrawPolyLine(f.c);
            Handles.color = TailColor;
            Handles.DrawLine(f.B, f.pole);
            Handles.DrawWireDisc(f.C, f.A, f.b);
            Handles.SphereHandleCap(0, f.B, Quaternion.identity, HandleUtility.GetHandleSize(f.B) * 0.06f, EventType.Repaint);
            Vector3 tip = f.pole;
            float hs = HandleUtility.GetHandleSize(tip) * 0.15f;
            EditorGUI.BeginChangeCheck();
            Vector3 nt = Handles.Slider(tip, f.A, hs, Handles.ConeHandleCap, 0f);
            if (EditorGUI.EndChangeCheck())
            {
                if (m_PendingSnap != null) { PushSnap(m_PendingSnap); m_PendingSnap = null; }
                float dl = Vector3.Dot(nt - tip, f.A);
                m_P.length = Mathf.Clamp(m_P.length + dl / Mathf.Max(f.total, 1e-5f), 0.05f, 1.5f);
                Recompute(false);
                Repaint();
            }
        }

        // ───────────────────────── output ─────────────────────────

        static void EnsureFolder(string path)
        {
            var parts = path.Split('/');
            string cur = parts[0];
            for (int i = 1; i < parts.Length; i++)
            {
                string next = cur + "/" + parts[i];
                if (!AssetDatabase.IsValidFolder(next)) AssetDatabase.CreateFolder(cur, parts[i]);
                cur = next;
            }
        }

        class Frame { public float weight; public Vector3[] v, n, t; }

        static void AddBlendShape(Mesh m, string name, Vector3[] dv, Vector3[] dn, Vector3[] dt)
        {
            int nv = m.vertexCount;
            var names = new List<string>();
            var all = new List<List<Frame>>();
            for (int s = 0; s < m.blendShapeCount; s++)
            {
                string sn = m.GetBlendShapeName(s);
                if (sn == name) continue;
                var fl = new List<Frame>();
                for (int f = 0; f < m.GetBlendShapeFrameCount(s); f++)
                {
                    var fr = new Frame { weight = m.GetBlendShapeFrameWeight(s, f), v = new Vector3[nv], n = new Vector3[nv], t = new Vector3[nv] };
                    m.GetBlendShapeFrameVertices(s, f, fr.v, fr.n, fr.t);
                    fl.Add(fr);
                }
                names.Add(sn); all.Add(fl);
            }
            m.ClearBlendShapes();
            for (int i = 0; i < names.Count; i++)
                foreach (var fr in all[i]) m.AddBlendShapeFrame(names[i], fr.weight, fr.v, fr.n, fr.t);
            m.AddBlendShapeFrame(name, 100f, dv, dn, dt);
        }

        void ApplyToAvatar()
        {
            Recompute(true);   // make sure the arrays hold the full shaped result, whatever tab we're on
            EnsureFolder(Folder);
            string shape = string.IsNullOrWhiteSpace(m_ShapeName) ? "BunnyTail" : m_ShapeName.Trim();
            var settings = m_Loaded != null ? m_Loaded : CreateInstance<TailShaperSettings>();
            if (settings.disabledPhysBones == null) settings.disabledPhysBones = new List<string>();
            var newTargets = new List<TailShaperTargetData>();
            var notes = new List<string>();
            bool reduce = ReduceActive;
            int count = 0;

            // which meshes changed, and the shaped world positions (so they can be re-expressed if the bones change)
            var anyArr = new bool[m_Sess.Count];
            bool anyAtAll = false, anySkinned = false;
            for (int i = 0; i < m_Sess.Count; i++)
            {
                var t = m_Sess[i];
                for (int v = 0; v < t.m.n; v++)
                    if ((t.posWork[v] - t.m.posOrig[v]).sqrMagnitude > 1e-14f) { anyArr[i] = true; break; }
                anyAtAll |= anyArr[i];
                if (anyArr[i] && t.m.smr != null) anySkinned = true;
            }

            // the bones: one ball bone (plus an end bone) instead of the long chain
            Transform tailRoot = null, ball = null;
            if (m_P.simplifyBones && anySkinned)
            {
                tailRoot = PickTailRoot();
                if (tailRoot == null) notes.Add("No tail bone was found, so the bones were left as they were. Add the tail bone in the Select tab (Find tail bones) to get a single ball bone.");
                else ball = MakeBallBones(tailRoot, m_Fit);
            }

            for (int i = 0; i < m_Sess.Count; i++)
            {
                var t = m_Sess[i];
                var m = t.m;
                bool any = anyArr[i];

                // put the renderer back on a real mesh before recording the change (it is showing the preview right now)
                m.SetMesh(m.restore);
                m.RestoreWeights();
                if (!any)
                {
                    if (m.restore != m.orig)
                    {
                        Undo.RecordObject(m.renderer, "Apply tail shape");
                        m.SetMesh(m.orig);
                        m.RestoreWeights();
                        EditorUtility.SetDirty(m.renderer);
                    }
                    continue;
                }

                Transform[] newBones = null; Matrix4x4[] newBind = null; BoneWeight[] newBW = null;
                if (ball != null && m.smr != null && m.bw != null && m.bw.Length == m.n)
                    if (!Rebone(t, tailRoot, ball, out newBones, out newBind, out newBW)) { newBones = null; newBind = null; newBW = null; }

                // the bones the renderer will use: with the ball bone, or back to the original list if the bones aren't simplified
                Transform[] finalBones = null;
                if (m.smr != null)
                {
                    finalBones = newBones ?? m.smr.bones;
                    if (newBones == null && !m_P.simplifyBones) finalBones = TrimBallBones(m.smr.bones, m.orig.bindposes.Length);
                }

                bool blend = m_Output == OutputKind.BlendShape && m.smr != null;
                Mesh nm = Instantiate(m.orig);
                nm.name = m.orig.name + (blend ? "_TailShape" : "_TailShaped");
                if (newBW != null) { nm.boneWeights = newBW; nm.bindposes = newBind; }
                if (finalBones != null && nm.bindposes.Length < finalBones.Length && nm.bindposes.Length > 0)
                {
                    var bp = new List<Matrix4x4>(nm.bindposes);
                    Matrix4x4 rl2w = m.renderer.transform.localToWorldMatrix;
                    while (bp.Count < finalBones.Length)
                    {
                        var bb = finalBones[bp.Count];
                        bp.Add(bb != null ? bb.worldToLocalMatrix * rl2w : Matrix4x4.identity);
                    }
                    nm.bindposes = bp.ToArray();
                }
                if (blend)
                {
                    var dv = new Vector3[m.n]; var dn = new Vector3[m.n]; var dt = new Vector3[m.n];
                    for (int v = 0; v < m.n; v++)
                    {
                        dv[v] = t.posWork[v] - m.posOrig[v];
                        dn[v] = t.nrmWork[v] - m.nrmOrig[v];
                        if (m.HasTan)
                            dt[v] = new Vector3(t.tanWork[v].x - m.tanOrig[v].x, t.tanWork[v].y - m.tanOrig[v].y, t.tanWork[v].z - m.tanOrig[v].z);
                    }
                    AddBlendShape(nm, shape, dv, dn, dt);
                }
                else
                {
                    nm.vertices = t.posWork;
                    nm.normals = t.nrmWork;
                    if (m.HasTan) nm.tangents = t.tanWork;
                }
                // make the bounds cover the reshaped tail so it doesn't get culled
                Bounds b = nm.bounds;
                for (int v = 0; v < m.n; v++)
                    if ((t.posWork[v] - m.posOrig[v]).sqrMagnitude > 1e-14f) b.Encapsulate(t.posWork[v]);
                if ((reduce || m_P.fluffHide) && !blend)
                {
                    int before = nm.triangles.Length / 3;
                    Mesh red = ReduceMesh(nm, t, m_P.fluffHide);
                    if (red != null)
                    {
                        red.name = nm.name;
                        DestroyImmediate(nm);
                        nm = red;
                        notes.Add(m.renderer.name + (m_P.fluffHide ? ": the fluff was removed" + (reduce ? " and the tail's polygons reduced" : "") : ": the tail's polygons were reduced") + ", " + before + " → " + (nm.triangles.Length / 3) + " triangles in the whole mesh.");
                    }
                }
                nm.bounds = b;

                // always a new mesh file: overwriting the earlier result in place leaves a skinned renderer that already uses it
                // drawing stale data (or nothing, if the vertex count changed). The earlier file is kept so Ctrl+Z can go back to it.
                string path = AssetDatabase.GenerateUniqueAssetPath(Folder + "/" + APUtil.SafeFileName(nm.name) + ".asset");
                AssetDatabase.CreateAsset(nm, path);

                Undo.RecordObject(m.renderer, "Apply tail shape");
                if (m.filter != null && m.smr == null) Undo.RecordObject(m.filter, "Apply tail shape");
                if (finalBones != null && m.smr != null) m.smr.bones = finalBones;
                m.SetMesh(nm);
                m.RestoreWeights();
                if (blend && m_DefaultOn && m.smr != null)
                {
                    int idx = nm.GetBlendShapeIndex(shape);
                    if (idx >= 0) m.smr.SetBlendShapeWeight(idx, 100f);
                }
                EditorUtility.SetDirty(m.renderer);
                PrefabUtility.RecordPrefabInstancePropertyModifications(m.renderer);

                var td = new TailShaperTargetData { rendererName = m.renderer.name, original = m.orig, result = nm, partOf = new int[m.n] };
                for (int v = 0; v < m.n; v++) td.partOf[v] = t.partOf[m.group[v]];
                newTargets.Add(td);
                count++;
            }

            if (ball != null)
            {
                string pb = MovePhysBones(tailRoot, ball, settings);
                notes.Add("The tail now moves with one bone, \"" + BallBoneName + "\" (with \"" + BallEndName + "\" at the far end), instead of the long chain. " + pb);
                if (m_Output == OutputKind.BlendShape)
                    notes.Add("With the blend shape turned off, the long tail still shows but now moves as one piece with the ball bone. Untick Simplify tail bones if you want to keep the long tail's bones working.");
            }
            else if (!m_P.simplifyBones && anyAtAll) RemoveBallBones(settings, notes);

            if (count > 0)
            {
                settings.p = m_P.Clone();
                settings.targets = newTargets;
                settings.output = (int)m_Output;
                settings.shapeName = shape;
                settings.defaultOn = m_DefaultOn;
                if (m_Loaded == null)
                {
                    string sp = AssetDatabase.GenerateUniqueAssetPath(Folder + "/" + APUtil.SafeFileName(m_Root != null ? m_Root.name : "Avatar") + "_TailShaperSettings.asset");
                    AssetDatabase.CreateAsset(settings, sp);
                }
                else EditorUtility.SetDirty(settings);
            }
            else if (m_Loaded == null) DestroyImmediate(settings);
            AssetDatabase.SaveAssets();
            EndSession(false);
            m_Status = count == 0
                ? "Nothing was changed, so no mesh was made. Your avatar uses its original mesh."
                : "Done. " + count + " mesh" + (count == 1 ? "" : "es") + " saved in " + Folder + " and put on your avatar. The original meshes were not touched. To keep adjusting later, select the mesh again and press Resume. Ctrl+Z undoes the swap.";
            if (notes.Count > 0) m_Status += "\n\n" + string.Join("\n\n", notes.ToArray());
        }

        // ───────────────────────── bones ─────────────────────────

        static void AddW(ref Matrix4x4 acc, Matrix4x4 m, float w)
        {
            if (w <= 0f) return;
            for (int k = 0; k < 16; k++) acc[k] += m[k] * w;
        }

        /// <summary>The tail chain's top bone: the bone slots from the Select tab, or else bones named "tail", whichever carries the most of the selected tail.</summary>
        Transform PickTailRoot()
        {
            var wts = new Dictionary<Transform, float>();
            foreach (var t in m_Sess)
            {
                var m = t.m;
                if (m.smr == null || m.bw == null || m.bw.Length != m.n) continue;
                var bones = m.smr.bones;
                for (int v = 0; v < m.n; v++)
                {
                    if (t.partOf[m.group[v]] < 0) continue;
                    var b = m.bw[v];
                    AddBoneW(wts, bones, b.boneIndex0, b.weight0);
                    AddBoneW(wts, bones, b.boneIndex1, b.weight1);
                    AddBoneW(wts, bones, b.boneIndex2, b.weight2);
                    AddBoneW(wts, bones, b.boneIndex3, b.weight3);
                }
            }
            var cands = new List<Transform>();
            foreach (var b in m_TailBones) if (b != null) cands.Add(b);
            if (cands.Count == 0) cands = FindTailBoneList();
            Transform best = null; float bestW = 0f;
            foreach (var c in cands)
            {
                float sum = 0f;
                foreach (var d in c.GetComponentsInChildren<Transform>(true)) { float w; if (wts.TryGetValue(d, out w)) sum += w; }
                if (sum > bestW) { bestW = sum; best = c; }
            }
            return best;
        }

        static void AddBoneW(Dictionary<Transform, float> d, Transform[] bones, int i, float w)
        {
            if (w <= 0f || i < 0 || i >= bones.Length || bones[i] == null) return;
            float o; d.TryGetValue(bones[i], out o);
            d[bones[i]] = o + w;
        }

        static Transform MakeChild(Transform parent, string name)
        {
            var tr = parent.Find(name);
            if (tr != null) { Undo.RecordObject(tr, "Apply tail shape"); return tr; }
            var go = new GameObject(name);
            Undo.RegisterCreatedObjectUndo(go, "Apply tail shape");
            go.transform.SetParent(parent, false);
            return go.transform;
        }

        /// <summary>Adds (or moves) the ball bone at the tail's root, pointing along the ball, with an end bone at the ball's far end.</summary>
        static Transform MakeBallBones(Transform tailRoot, Fit f)
        {
            var ball = MakeChild(tailRoot, BallBoneName);
            ball.position = f.B;
            ball.rotation = Quaternion.FromToRotation(Vector3.up, f.A);
            ball.localScale = Vector3.one;
            var end = MakeChild(ball, BallEndName);
            end.position = f.pole;
            end.localRotation = Quaternion.identity;
            end.localScale = Vector3.one;
            return ball;
        }

        /// <summary>
        /// Moves the weights of the tail (and its fluff) from the long chain of tail bones onto two: the tail's top bone for the
        /// root ring, fading into the ball bone for the ball. The shaped positions are then re-expressed for the new weights, so
        /// the tail looks exactly the same in the current pose.
        /// </summary>
        bool Rebone(TT t, Transform tailRoot, Transform ball, out Transform[] bones, out Matrix4x4[] bind, out BoneWeight[] bw)
        {
            var m = t.m;
            var smr = m.smr;
            var bl = new List<Transform>(smr.bones);
            var bp = new List<Matrix4x4>(m.orig.bindposes);
            Matrix4x4 rl2w = smr.transform.localToWorldMatrix;
            while (bp.Count < bl.Count) { var bb = bl[bp.Count]; bp.Add(bb != null ? bb.worldToLocalMatrix * rl2w : Matrix4x4.identity); }
            int iRoot = bl.IndexOf(tailRoot);
            if (iRoot < 0) { iRoot = bl.Count; bl.Add(tailRoot); bp.Add(tailRoot.worldToLocalMatrix * rl2w); }
            int iBall = bl.IndexOf(ball);
            if (iBall < 0) { iBall = bl.Count; bl.Add(ball); bp.Add(ball.worldToLocalMatrix * rl2w); }
            else bp[iBall] = ball.worldToLocalMatrix * rl2w;   // the ball bone may have moved since it was last used
            int nb = bl.Count;
            var isTail = new bool[nb];
            var mats = new Matrix4x4[nb];
            for (int j = 0; j < nb; j++)
            {
                isTail[j] = bl[j] != null && (bl[j] == tailRoot || bl[j].IsChildOf(tailRoot));
                mats[j] = bl[j] != null && j < bp.Count ? bl[j].localToWorldMatrix * bp[j] : rl2w;
            }
            bw = (BoneWeight[])m.bw.Clone();
            bool changed = false;
            var idx = new int[6]; var wts = new float[6];
            for (int v = 0; v < m.n; v++)
            {
                int g = m.group[v];
                if (t.partOf[g] < 0 || !m.skinOk[v]) continue;
                var b = m.bw[v];
                int c = 0; float wT = 0f;
                int[] bi = { b.boneIndex0, b.boneIndex1, b.boneIndex2, b.boneIndex3 };
                float[] bwt = { b.weight0, b.weight1, b.weight2, b.weight3 };
                for (int k = 0; k < 4; k++)
                {
                    if (bwt[k] <= 0f || bi[k] < 0 || bi[k] >= nb) continue;
                    if (isTail[bi[k]]) wT += bwt[k];
                    else { idx[c] = bi[k]; wts[c] = bwt[k]; c++; }
                }
                if (wT <= 1e-6f) continue;
                float a = S(t.gF[g] / 0.35f);
                if (1f - a > 1e-4f) { idx[c] = iRoot; wts[c] = wT * (1f - a); c++; }
                if (a > 1e-4f) { idx[c] = iBall; wts[c] = wT * a; c++; }
                // strongest four, normalised
                for (int x = 0; x < c; x++)
                    for (int y = x + 1; y < c; y++)
                        if (wts[y] > wts[x]) { float tw = wts[x]; wts[x] = wts[y]; wts[y] = tw; int ti = idx[x]; idx[x] = idx[y]; idx[y] = ti; }
                int use = Mathf.Min(c, 4);
                float tot = 0f;
                for (int x = 0; x < use; x++) tot += wts[x];
                if (tot <= 1e-6f) continue;
                var nbw = new BoneWeight();
                if (use > 0) { nbw.boneIndex0 = idx[0]; nbw.weight0 = wts[0] / tot; }
                if (use > 1) { nbw.boneIndex1 = idx[1]; nbw.weight1 = wts[1] / tot; }
                if (use > 2) { nbw.boneIndex2 = idx[2]; nbw.weight2 = wts[2] / tot; }
                if (use > 3) { nbw.boneIndex3 = idx[3]; nbw.weight3 = wts[3] / tot; }
                bw[v] = nbw;
                changed = true;

                // the shaped world position, re-expressed for the new weights
                Matrix4x4 sk = new Matrix4x4();
                for (int x = 0; x < use; x++) AddW(ref sk, mats[idx[x]], wts[x] / tot);
                if (Mathf.Abs(sk.determinant) < 1e-12f) continue;
                Matrix4x4 inv = sk.inverse;
                Matrix4x4 old = m.skin[v];
                t.posWork[v] = inv.MultiplyPoint3x4(old.MultiplyPoint3x4(t.posWork[v]));
                t.nrmWork[v] = inv.MultiplyVector(old.MultiplyVector(t.nrmWork[v])).normalized;
                if (m.HasTan)
                {
                    Vector4 tv = t.tanWork[v];
                    Vector3 r = inv.MultiplyVector(old.MultiplyVector(new Vector3(tv.x, tv.y, tv.z))).normalized;
                    t.tanWork[v] = new Vector4(r.x, r.y, r.z, tv.w);
                }
            }
            bones = bl.ToArray();
            bind = bp.ToArray();
            return changed;
        }

        /// <summary>The bone list without the ball bones this tool added at the end (used when bones are no longer simplified).</summary>
        static Transform[] TrimBallBones(Transform[] bones, int origCount)
        {
            if (bones == null || bones.Length <= origCount || origCount <= 0) return bones;
            for (int j = origCount; j < bones.Length; j++)
                if (bones[j] != null && bones[j].name != BallBoneName && bones[j].name != BallEndName) return bones;
            var r = new Transform[origCount];
            Array.Copy(bones, r, origCount);
            return r;
        }

        static Type FindType(string fullName)
        {
            foreach (var asm in AppDomain.CurrentDomain.GetAssemblies())
            {
                var ty = asm.GetType(fullName, false);
                if (ty != null) return ty;
            }
            return null;
        }

        static Transform PhysBoneRoot(Component c)
        {
            var so = new SerializedObject(c);
            var rp = so.FindProperty("rootTransform");
            var rt = rp != null ? rp.objectReferenceValue as Transform : null;
            return rt != null ? rt : c.transform;
        }

        string PathOf(Transform tr)
        {
            return m_Root != null ? AnimationUtility.CalculateTransformPath(tr, m_Root.transform) : tr.name;
        }

        /// <summary>If the tail has a VRChat PhysBone, a copy is put on the ball bone and the old one (on the long chain) is turned off.</summary>
        string MovePhysBones(Transform tailRoot, Transform ball, TailShaperSettings settings)
        {
            var type = FindType("VRC.SDK3.Dynamics.PhysBone.Components.VRCPhysBone");
            if (type == null) return "Add a PhysBone to \"" + BallBoneName + "\" to make the ball bounce.";
            if (ball.GetComponent(type) != null) return "Its PhysBone is on \"" + BallBoneName + "\".";
            Component src = null;
            var olds = new List<Component>();
            foreach (var c in m_Root.GetComponentsInChildren(type, true))
            {
                var rt = PhysBoneRoot(c);
                if (rt == null || !(rt == tailRoot || rt.IsChildOf(tailRoot))) continue;
                if (rt == ball || rt.IsChildOf(ball)) continue;
                olds.Add(c);
                if (src == null || (c is Behaviour && ((Behaviour)c).enabled && !(src is Behaviour && ((Behaviour)src).enabled))) src = c;
            }
            if (src == null) return "Add a PhysBone to \"" + BallBoneName + "\" to make the ball bounce.";
            UnityEditorInternal.ComponentUtility.CopyComponent(src);
            UnityEditorInternal.ComponentUtility.PasteComponentAsNew(ball.gameObject);
            var nc = ball.GetComponent(type);
            if (nc != null)
            {
                var so = new SerializedObject(nc);
                var rp = so.FindProperty("rootTransform");
                if (rp != null) rp.objectReferenceValue = ball;
                var ig = so.FindProperty("ignoreTransforms");
                if (ig != null && ig.isArray) ig.arraySize = 0;
                so.ApplyModifiedProperties();
                if (nc is Behaviour) { Undo.RecordObject(nc, "Apply tail shape"); ((Behaviour)nc).enabled = true; }
            }
            foreach (var c in olds)
            {
                var bh = c as Behaviour;
                if (bh == null || !bh.enabled) continue;
                Undo.RecordObject(bh, "Apply tail shape");
                bh.enabled = false;
                string p = PathOf(c.transform);
                if (!settings.disabledPhysBones.Contains(p)) settings.disabledPhysBones.Add(p);
            }
            return "The tail's PhysBone was copied onto it (the old one on the long chain is turned off, not deleted).";
        }

        /// <summary>Simplify tail bones was turned off: removes the ball bones and turns the tail's old PhysBone back on.</summary>
        void RemoveBallBones(TailShaperSettings settings, List<string> notes)
        {
            if (m_Root == null) return;
            bool removed = false;
            foreach (var tr in m_Root.GetComponentsInChildren<Transform>(true))
            {
                if (tr == null || tr.name != BallBoneName) continue;
                Undo.DestroyObjectImmediate(tr.gameObject);
                removed = true;
            }
            var type = FindType("VRC.SDK3.Dynamics.PhysBone.Components.VRCPhysBone");
            if (type != null && settings.disabledPhysBones != null)
            {
                foreach (string p in settings.disabledPhysBones)
                {
                    var tr = string.IsNullOrEmpty(p) ? m_Root.transform : m_Root.transform.Find(p);
                    if (tr == null) continue;
                    foreach (var c in tr.GetComponents(type))
                    {
                        var bh = c as Behaviour;
                        if (bh == null || bh.enabled) continue;
                        Undo.RecordObject(bh, "Apply tail shape");
                        bh.enabled = true;
                    }
                }
                settings.disabledPhysBones.Clear();
            }
            if (removed) notes.Add("The ball bone was removed and the tail uses its original bones again.");
        }

        /// <summary>Bakes the polygon reducer: drops the triangles that folded away when tail points were merged, and the vertices nothing uses any more.</summary>
        static Mesh ReduceMesh(Mesh nm, TT t, bool dropFluff)
        {
            var m = t.m;
            bool anyMerged = false;
            for (int g = 0; g < m.groupCount; g++) if (t.rep[g] >= 0 || (dropFluff && t.partOf[g] == 1)) { anyMerged = true; break; }
            if (!anyMerged || nm.vertexCount != m.n) return null;
            Func<int, int> R = v => { int g = m.group[v]; return t.rep[g] >= 0 ? t.rep[g] : g; };
            int sc = nm.subMeshCount;
            var keepTris = new List<int>[sc];
            var used = new bool[m.n];
            var seen = new HashSet<string>();
            for (int s = 0; s < sc; s++)
            {
                keepTris[s] = new List<int>();
                int[] tr = nm.GetTriangles(s);
                for (int i = 0; i + 2 < tr.Length; i += 3)
                {
                    int a = tr[i], b = tr[i + 1], c = tr[i + 2];
                    if (dropFluff && (t.partOf[m.group[a]] == 1 || t.partOf[m.group[b]] == 1 || t.partOf[m.group[c]] == 1)) continue;
                    int ra = R(a), rb = R(b), rc = R(c);
                    bool merged = t.rep[m.group[a]] >= 0 || t.rep[m.group[b]] >= 0 || t.rep[m.group[c]] >= 0;
                    if (merged)
                    {
                        if (ra == rb || rb == rc || ra == rc) continue;
                        int x = Mathf.Min(ra, Mathf.Min(rb, rc)), z = Mathf.Max(ra, Mathf.Max(rb, rc)), y = ra + rb + rc - x - z;
                        if (!seen.Add(s + ":" + x + ":" + y + ":" + z)) continue;
                    }
                    keepTris[s].Add(a); keepTris[s].Add(b); keepTris[s].Add(c);
                    used[a] = used[b] = used[c] = true;
                }
            }
            var newIndex = new int[m.n];
            var map = new List<int>();
            for (int v = 0; v < m.n; v++)
            {
                if (!used[v]) { newIndex[v] = -1; continue; }
                newIndex[v] = map.Count;
                map.Add(v);
            }
            for (int s = 0; s < sc; s++)
                for (int i = 0; i < keepTris[s].Count; i++) keepTris[s][i] = newIndex[keepTris[s][i]];
            return MeshRebuild.Build(nm, map.ToArray(), keepTris);
        }

        // ───────────────────────── window UI ─────────────────────────

        void OnGUI()
        {
            // no sideways scrolling: everything is laid out at the window's width (long rows wrap or shrink instead)
            m_Scroll = EditorGUILayout.BeginScrollView(m_Scroll, false, false, GUIStyle.none, GUI.skin.verticalScrollbar, GUIStyle.none);
            EditorGUILayout.BeginVertical(GUILayout.Width(Mathf.Max(200f, position.width - 18f)));
            if (!m_Active) DrawSetup(); else DrawSession();
            if (!string.IsNullOrEmpty(m_Status)) EditorGUILayout.HelpBox(m_Status, MessageType.Info);
            EditorGUILayout.EndVertical();
            EditorGUILayout.EndScrollView();
        }

        void DrawSetup()
        {
            EditorGUILayout.HelpBox("Reshape a tail right on the mesh, for example a long fox or cat tail into a short round bunny tail with tufts of fluff coming out of it. Only vertex positions change, so the armature, bone weights and UVs stay exactly as they are. The result is saved as a new mesh and your original is never touched.", MessageType.None);
            EditorGUILayout.Space(4);
            m_Root = (GameObject)EditorGUILayout.ObjectField(new GUIContent("Avatar root", "The avatar's top object. Its up direction is used for the tail's tilt."), m_Root, typeof(GameObject), true);
            EditorGUILayout.Space(2);
            EditorGUILayout.LabelField("Meshes that contain the tail", EditorStyles.boldLabel);
            EditorGUI.BeginChangeCheck();
            for (int i = 0; i < m_Pending.Count; i++)
            {
                EditorGUILayout.BeginHorizontal();
                m_Pending[i] = (Renderer)EditorGUILayout.ObjectField(m_Pending[i], typeof(Renderer), true);
                if (GUILayout.Button("×", GUILayout.Width(22))) { m_Pending.RemoveAt(i); i--; }
                EditorGUILayout.EndHorizontal();
            }
            if (EditorGUI.EndChangeCheck()) RefreshResume();
            EditorGUILayout.BeginHorizontal();
            if (GUILayout.Button("Add selected"))
            {
                foreach (var go in Selection.gameObjects) { AddPending(go); if (m_Root == null) SetFromObject(go); }
                RefreshResume();
            }
            if (GUILayout.Button("Clear")) { m_Pending.Clear(); RefreshResume(); }
            EditorGUILayout.EndHorizontal();
            EditorGUILayout.LabelField("Select the body mesh in the Hierarchy and press Add selected. If the fluff pieces of the tail are a separate mesh, add that too.", EditorStyles.wordWrappedMiniLabel);
            EditorGUILayout.Space(6);

            if (m_Resume != null)
            {
                EditorGUILayout.HelpBox("This tail was shaped before. Resume picks up exactly where you left off: the same selection and sliders, all still adjustable.", MessageType.Info);
                m_StartOver = EditorGUILayout.ToggleLeft("Start over instead (keeps using the same saved mesh)", m_StartOver);
            }
            using (new EditorGUI.DisabledScope(m_Root == null || m_Pending.Count == 0))
                if (GUILayout.Button(m_Resume != null && !m_StartOver ? "Resume shaping" : "Start shaping", GUILayout.Height(30))) StartSession();

            if (m_UnreadableMesh != null && GUILayout.Button("Enable Read/Write on \"" + m_UnreadableMesh.name + "\""))
            {
                string p = AssetDatabase.GetAssetPath(m_UnreadableMesh);
                var imp = AssetImporter.GetAtPath(p) as ModelImporter;
                if (imp != null) { imp.isReadable = true; imp.SaveAndReimport(); m_Status = "Read/Write turned on. Press Start shaping again."; m_UnreadableMesh = null; }
                else m_Status = "This mesh isn't from a model file, so Read/Write can't be changed here.";
            }
        }

        void DrawSession()
        {
            string[] names = { "1  Select", "2  Shape" };
            int mi = GUILayout.Toolbar((int)m_Mode, names, GUILayout.Height(26));
            if (mi != (int)m_Mode) SetMode((Mode)mi);
            bool sc = EditorGUILayout.ToggleLeft(new GUIContent("Show selection colours (H)", "The orange and green tint over the tail and fluff. Turn it off to see what the tail really looks like while you shape it. H toggles it in the Scene view."), m_ShowColors);
            if (sc != m_ShowColors) SetShowColors(sc);
            EditorGUILayout.Space(4);

            if (m_Mode == Mode.Select) DrawSelectPanel(); else DrawShapePanel();

            EditorGUILayout.Space(6);
            EditorGUILayout.BeginHorizontal();
            using (new EditorGUI.DisabledScope(m_Undo.Count == 0)) if (GUILayout.Button("Undo (Ctrl+Z)")) Undo.PerformUndo();
            using (new EditorGUI.DisabledScope(m_Redo.Count == 0)) if (GUILayout.Button("Redo")) Undo.PerformRedo();
            if (GUILayout.Button("Refresh pose"))
            {
                foreach (var t in m_Sess) { MeshTarget.ComputeSkin(t.m); MeshTarget.RefreshOrigWorld(t.m); }
                RefitAll(); Recompute(false);
            }
            EditorGUILayout.EndHorizontal();

            EditorGUILayout.Space(8);
            EditorGUILayout.LabelField("Finish", EditorStyles.boldLabel);
            EditorGUI.BeginChangeCheck();
            m_Output = (OutputKind)EditorGUILayout.EnumPopup(new GUIContent("Save as", "Blend shape keeps the original tail and adds the bunny tail as a shape you can toggle in-game. Bake replaces the vertex positions in the new mesh (and can reduce the tail's polygons)."), m_Output);
            if (EditorGUI.EndChangeCheck()) { Recompute(false); SceneView.RepaintAll(); }
            if (m_Output == OutputKind.BlendShape)
            {
                m_ShapeName = EditorGUILayout.TextField("Blend shape name", m_ShapeName);
                m_DefaultOn = EditorGUILayout.Toggle(new GUIContent("Turn it on by default", "Sets the blend shape to 100 on the avatar."), m_DefaultOn);
            }
            EditorGUILayout.BeginHorizontal();
            if (GUILayout.Button(m_Loaded != null ? "Apply changes to avatar" : "Apply to avatar", GUILayout.Height(28))) { ApplyToAvatar(); GUIUtility.ExitGUI(); }
            if (GUILayout.Button("Cancel", GUILayout.Height(28), GUILayout.Width(80)))
            {
                if (EditorUtility.DisplayDialog("Cancel", "Discard this session and put the avatar's meshes back as they were?", "Discard", "Keep working")) { EndSession(true); GUIUtility.ExitGUI(); }
            }
            EditorGUILayout.EndHorizontal();
        }

        void DrawSelectPanel()
        {
            EditorGUILayout.HelpBox("This tab shows the original tail so you can pick precisely. Select the main tail surface as \"Tail\" (orange) and the little tufts around it as \"Fluff\" (green). Fastest: find the tail bone below and press Select tail from bones, which finds the tail and splits the fluff off for you. Then fix anything with the brush or L.", MessageType.None);

            EditorGUILayout.LabelField("What you're selecting into", EditorStyles.miniBoldLabel);
            int ap = GUILayout.Toolbar(m_ActivePart, new[] { "Tail (orange)", "Fluff (green)" }, GUILayout.Height(24));
            if (ap != m_ActivePart) { m_ActivePart = ap; m_OverlayDirty = true; SceneView.RepaintAll(); }

            m_SelTool = (SelTool)GUILayout.Toolbar((int)m_SelTool, new[] { "Paint (brush)", "Linked (L)" }, GUILayout.Height(24));
            if (m_SelTool == SelTool.Brush)
            {
                m_BrushCm = EditorGUILayout.Slider("Brush size (cm)", m_BrushCm, 0.3f, 20f);
                EditorGUILayout.LabelField("Left-drag over the mesh to add. Ctrl removes.", EditorStyles.wordWrappedMiniLabel);
            }
            else
            {
                EditorGUI.BeginChangeCheck();
                m_LinkMode = (LinkMode)EditorGUILayout.EnumPopup(new GUIContent("Link by", "UV island: the connected piece of the UV unwrap, like the painter's Select tool. Mesh part: connected geometry, ignoring UVs."), m_LinkMode);
                if (EditorGUI.EndChangeCheck()) { m_HoverIsland = -1; if (m_HoverMesh != null) m_HoverMesh.Clear(); }
                EditorGUILayout.LabelField("Click a piece to add the whole connected piece (white shows what you'd get). Ctrl+click removes. The L key does the same in either tool: L adds, Shift+L removes.", EditorStyles.wordWrappedMiniLabel);
            }

            EditorGUILayout.Space(4);
            EditorGUILayout.LabelField("Select by tail bones", EditorStyles.boldLabel);
            for (int i = 0; i < m_TailBones.Count; i++)
            {
                EditorGUILayout.BeginHorizontal();
                m_TailBones[i] = (Transform)EditorGUILayout.ObjectField(m_TailBones[i], typeof(Transform), true);
                if (GUILayout.Button("×", GUILayout.Width(22))) { m_TailBones.RemoveAt(i); i--; }
                EditorGUILayout.EndHorizontal();
            }
            EditorGUILayout.BeginHorizontal();
            if (GUILayout.Button("Find tail bones")) FindTailBones();
            if (GUILayout.Button("Add bone slot")) m_TailBones.Add(null);
            EditorGUILayout.EndHorizontal();
            m_BoneThreshold = EditorGUILayout.Slider("Min bone weight", m_BoneThreshold, 0.05f, 1f);
            m_P.fluffCarve = EditorGUILayout.ToggleLeft(new GUIContent("Also take bumps on the tail as fluff", "Off: only separate pieces count as fluff, and the whole tail surface becomes the ball. On: parts that stick out of the tail's tube are split off as fluff too (for tufts modelled into the tail)."), m_P.fluffCarve);
            using (new EditorGUI.DisabledScope(!m_P.fluffCarve))
                m_P.fluffDetect = EditorGUILayout.Slider(new GUIContent("Bump detection", "How far a part has to stick out of the tail's tube to count as fluff. Lower finds more."), m_P.fluffDetect, 1.1f, 4f);
            if (GUILayout.Button("Select tail from bones (and find the fluff)", GUILayout.Height(26))) AutoDetect();
            if (GUILayout.Button("Re-detect fluff in the current tail selection")) { PushUndo(); SplitFluff(); m_OverlayDirty = true; SceneView.RepaintAll(); }
            if (GUILayout.Button(new GUIContent("Complete half-selected mesh pieces", "Adds the rest of every connected mesh piece that is at least half selected to the part you're selecting into. Use it if part of the tail (like its root inside the body) stayed grey.")))
            { PushUndo(); int n = CompletePieces(m_ActivePart); m_Status = n > 0 ? "Added " + n + " points." : "Nothing to add: no half-selected mesh pieces."; SceneView.RepaintAll(); }

            EditorGUILayout.Space(4);
            EditorGUILayout.BeginHorizontal();
            if (GUILayout.Button("Grow")) { PushUndo(); Grow(); }
            if (GUILayout.Button("Shrink")) { PushUndo(); Shrink(); }
            if (GUILayout.Button("Clear this part")) { PushUndo(); foreach (var t in m_Sess) for (int g = 0; g < t.m.groupCount; g++) if (t.partOf[g] == m_ActivePart) t.partOf[g] = -1; m_OverlayDirty = true; }
            EditorGUILayout.EndHorizontal();
            int tailN = 0, fluffN = 0;
            foreach (var t in m_Sess) foreach (int p in t.partOf) { if (p == 0) tailN++; else if (p == 1) fluffN++; }
            EditorGUILayout.LabelField("Tail: " + tailN + "   Fluff: " + fluffN + " points", EditorStyles.miniLabel);
        }

        // Takes an undo snapshot when an edit starts (a click, or a key typed into a field), so a whole slider drag is one step.
        void BeginParamEdit()
        {
            var t = Event.current.type;
            if ((t == EventType.MouseDown || t == EventType.KeyDown) && m_PendingSnap == null) m_PendingSnap = TakeSnap();
        }

        void EndParamEdit(bool changed)
        {
            if (changed)
            {
                if (m_PendingSnap != null) PushSnap(m_PendingSnap); else PushUndo();
                Recompute(false);
                SceneView.RepaintAll();
            }
            var t = Event.current.type;
            if (t == EventType.MouseUp || t == EventType.KeyUp) m_PendingSnap = null;
        }

        void DrawShapePanel()
        {
            if (m_Fit == null)
            {
                EditorGUILayout.HelpBox("Couldn't work out the tail's shape from the selection. Go to the Select tab and select the tail surface as \"Tail\" (orange). A few hundred points along its whole length work best.", MessageType.Warning);
                if (GUILayout.Button("Look again")) { RefitAll(); Recompute(false); }
                return;
            }
            EditorGUILayout.HelpBox("The whole tail surface is spread evenly over a smooth ball (grey = original centre line, orange = the ball), and the fluff tufts are evened out and set around the ball's edge as fur points. Drag the arrow at the far end in the Scene view to set the size, or use the sliders. Fit: tail " + (m_Fit.total * 100f).ToString("0.#") + " cm long" + (m_Fit.closed ? " (its own piece, so it becomes a whole ball sunk into the body)" : " (joined to the body, so the ball keeps its root ring)") + ", " + m_Shards.Count + " tuft" + (m_Shards.Count == 1 ? "" : "s") + " of fluff.", MessageType.None);

            bool flip = EditorGUILayout.Toggle(new GUIContent("Swap root and tip", "Use this if the ball ends up on the wrong end (the end attached to the body is the root)."), m_P.flipBase);
            if (flip != m_P.flipBase) { PushUndo(); m_P.flipBase = flip; RefitAll(); Recompute(false); SceneView.RepaintAll(); }

            var P = m_P;
            EditorGUILayout.LabelField("Ball", EditorStyles.boldLabel);
            BeginParamEdit();
            EditorGUI.BeginChangeCheck();
            P.length = EditorGUILayout.Slider(new GUIContent("Size", "The ball's size, as a share of the original tail's length."), P.length, 0.05f, 1f);
            P.width = EditorGUILayout.Slider(new GUIContent("Width", "1 = round, lower = narrower, higher = a wider puff."), P.width, 0.3f, 2f);
            P.depth = EditorGUILayout.Slider(new GUIContent("Depth", "How far it sticks out compared with its width. 1 = a full sphere, lower = flatter against the body."), P.depth, 0.3f, 1.5f);
            if (m_Fit.closed)
            {
                P.pinch = EditorGUILayout.Slider(new GUIContent("Narrower at the body", "How much the ball narrows towards the body, so it doesn't bulge where it joins."), P.pinch, 0f, 0.8f);
                P.sink = EditorGUILayout.Slider(new GUIContent("Sink into the body", "How much of the ball sits inside the body. 0 = the ball just touches it."), P.sink, 0f, 0.8f);
                P.dropCm = EditorGUILayout.Slider(new GUIContent("Move down (cm)", "Moves the ball down from where the tail's root goes into the body. Negative moves it up."), P.dropCm, -15f, 15f);
            }
            else P.neck = EditorGUILayout.Slider(new GUIContent("Root blend", "How much of the tail, from the body, eases from the original root into the ball. Higher = a softer join."), P.neck, 0.01f, 0.4f);
            P.smooth = EditorGUILayout.Slider(new GUIContent("Smooth / round", "1 = a perfectly smooth ball. Lower keeps more of the original tail's bumps."), P.smooth, 0f, 1f);
            P.round = EditorGUILayout.Slider(new GUIContent("Bunny tail amount", "0 = the original tail, 1 = the full bunny tail. In between morphs from one to the other."), P.round, 0f, 1f);
            P.tiltDeg = EditorGUILayout.Slider(new GUIContent("Tilt up / down", "Positive points the ball more upwards, negative more downwards."), P.tiltDeg, -60f, 90f);
            P.sideDeg = EditorGUILayout.Slider("Turn sideways", P.sideDeg, -90f, 90f);

            EditorGUILayout.Space(4);
            EditorGUILayout.LabelField("Fluff", EditorStyles.boldLabel);
            if (m_Shards.Count == 0)
                EditorGUILayout.HelpBox("No fluff is selected, so only the main tail changes. Select the separate tufts as Fluff in the Select tab to have them come out of the ball.", MessageType.None);
            P.fluffHide = EditorGUILayout.ToggleLeft(new GUIContent("Hide the fluff", "Takes the tufts away: they are removed when baked, and shrunk away inside the ball in a blend shape."), P.fluffHide);
            using (new EditorGUI.DisabledScope(P.fluffHide))
            {
                P.fluffSize = EditorGUILayout.Slider(new GUIContent("Size", "Every tuft gets about the same length. 1 = about the ball's radius."), P.fluffSize, 0.1f, 3f);
                P.fluffRing = EditorGUILayout.Slider(new GUIContent("Where on the ball", "Where the tufts come out: 0 = at the body, 0.5 = the ball's edge, 1 = its far end."), P.fluffRing, 0f, 1f);
                P.fluffArc = EditorGUILayout.Slider(new GUIContent("Spread around (°)", "How far around the ball the tufts go, centred on the bottom. 360 = all the way round."), P.fluffArc, 0f, 360f);
                P.fluffTurnDeg = EditorGUILayout.Slider(new GUIContent("Turn around (°)", "Turns the whole set of tufts around the ball."), P.fluffTurnDeg, -180f, 180f);
                P.fluffDroop = EditorGUILayout.Slider(new GUIContent("Flow down", "How much the tufts flow down over the ball."), P.fluffDroop, 0f, 2f);
                P.fluffAway = EditorGUILayout.Slider(new GUIContent("Flow back", "How much they flow back over the ball's edge, towards the body."), P.fluffAway, -1f, 2f);
                P.fluffStandOutDeg = EditorGUILayout.Slider(new GUIContent("Lift tips (°)", "How much the tips lift off the ball. 0 = lying flat on it."), P.fluffStandOutDeg, -20f, 80f);
                P.fluffLiftCm = EditorGUILayout.Slider(new GUIContent("Push out / into the ball (cm)", "Lifts the tufts off the surface. Negative sinks them in; use it if they float or poke through."), P.fluffLiftCm, -3f, 3f);
            }

            EditorGUILayout.Space(4);
            EditorGUILayout.LabelField("Polygons and bones", EditorStyles.boldLabel);
            using (new EditorGUI.DisabledScope(m_Output != OutputKind.Bake))
                P.reduce = EditorGUILayout.Slider(new GUIContent("Tail polygons (%)", "Reduces the polygons of the main tail surface. 100 keeps them all. Points close together on the ball are merged and the triangles between them are removed when it's baked. The fluff, the root ring and anything joined to them are kept."), P.reduce * 100f, 5f, 100f) / 100f;
            if (m_Output != OutputKind.Bake)
                EditorGUILayout.LabelField("Polygon reduction needs Save as: Bake (below), because a blend shape has to keep every polygon of the original tail.", EditorStyles.wordWrappedMiniLabel);
            else if (m_ReducedFrom > 0 && m_ReducedTo < m_ReducedFrom)
                EditorGUILayout.LabelField("Tail points: " + m_ReducedFrom + " → " + m_ReducedTo, EditorStyles.miniLabel);
            P.simplifyBones = EditorGUILayout.ToggleLeft(new GUIContent("Simplify tail bones (one ball bone for physics)", "When you apply, a bone \"" + BallBoneName + "\" is added at the tail's root (with an end bone at the far end of the ball) and the tail and fluff are weighted to it instead of the long chain of tail bones. If the tail has a PhysBone, a copy goes onto the ball bone and the old one is turned off."), P.simplifyBones);
            EndParamEdit(EditorGUI.EndChangeCheck());

            EditorGUILayout.Space(4);
            EditorGUILayout.BeginHorizontal();
            if (GUILayout.Button("Preset: Bunny tail")) { PushUndo(); P.ResetBunny(); Recompute(false); }
            if (GUILayout.Button("Preset: Big puff")) { PushUndo(); P.ResetBunny(); P.length = 0.22f; P.width = 1.1f; P.depth = 0.9f; P.fluffSize = 1.2f; Recompute(false); }
            if (GUILayout.Button("Preset: Cotton ball")) { PushUndo(); P.ResetBunny(); P.length = 0.12f; P.depth = 1f; P.pinch = 0.15f; P.fluffSize = 0.7f; P.fluffArc = 360f; Recompute(false); }
            EditorGUILayout.EndHorizontal();
            if (GUILayout.Button("No change (original tail)")) { PushUndo(); P.ResetIdentity(); Recompute(false); }
        }
    }
}
