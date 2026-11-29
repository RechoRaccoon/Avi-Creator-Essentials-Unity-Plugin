using System;
using System.Collections.Generic;
using UnityEditor;
using UnityEditor.SceneManagement;
using UnityEngine;
using UnityEngine.Rendering;

namespace AviCreatorEssentials
{
    /// <summary>
    /// Polygon Hider: pick whole pieces of a mesh (hair strands, saber teeth, a horn, a strap...) with Blender-style linked
    /// select (L) or a brush, then remove them from the mesh or hide them behind a blend shape you can toggle in-game.
    /// The result is saved as a new mesh asset, never over the original. Bone weights, UVs, materials and every blend shape
    /// are kept, and the selection is saved so it can be reopened and changed later.
    /// </summary>
    public class PolygonHiderWindow : EditorWindow
    {
        [MenuItem("Tools/Avi Creator Essentials/Remove or Hide Polygons…", false, 118)]
        static void FromToolsMenu() { Open(Selection.activeGameObject); }

        [MenuItem("GameObject/Avi Creator Essentials/Remove or Hide Polygons…", false, 27)]
        static void FromHierarchy(MenuCommand cmd) { Open(cmd.context as GameObject); }

        [MenuItem("GameObject/Avi Creator Essentials/Remove or Hide Polygons…", true)]
        static bool FromHierarchyValid() { return Selection.activeGameObject != null; }

        public static void Open(GameObject go)
        {
            var w = GetWindow<PolygonHiderWindow>(false, "Polygon Hider", true);
            w.minSize = new Vector2(400, 520);
            if (go != null) w.SetFromObject(go);
            w.Show();
        }

        enum SelTool { Linked, Brush }
        enum LinkMode { UVIsland, MeshPart }
        enum OutAction { Remove, HideBlendShape }

        const string Folder = APUtil.DataRoot + "/Generated/PolygonHider";
        static readonly Color SelColor = new Color(1f, 0.2f, 0.25f, 1f);
        static readonly Color ResizeColor = new Color(0.25f, 0.55f, 1f, 1f);

        class PT
        {
            public MeshTarget m;
            public PolygonHiderTargetData loaded;
            public bool[] cut;      // per triangle: removed or hidden
            public bool[] resize;   // per triangle: resized with the sliders
            public bool[] sel;      // the one of the two being selected into right now
        }

        // setup
        GameObject m_Root;
        readonly List<Renderer> m_Pending = new List<Renderer>();
        Mesh m_UnreadableMesh;
        string m_Status;
        Vector2 m_Scroll;
        PolygonHiderSettings m_Resume;
        bool m_StartOver;

        // session
        bool m_Active;
        readonly List<PT> m_Sess = new List<PT>();
        readonly List<MeshTarget> m_Meshes = new List<MeshTarget>();
        PolygonHiderSettings m_Loaded;
        readonly List<bool[][]> m_Undo = new List<bool[][]>();
        readonly List<bool[][]> m_Redo = new List<bool[][]>();
        EarShaperUndoProxy m_Proxy;
        int m_Rev;
        Material m_OverlayMat;
        Mesh m_HoverMesh;
        bool m_OverlayDirty;

        SelTool m_SelTool = SelTool.Linked;
        LinkMode m_LinkMode = LinkMode.MeshPart;
        float m_BrushCm = 1f;
        bool m_Symmetry;
        bool m_PreviewHidden;

        OutAction m_Action = OutAction.HideBlendShape;
        int m_SelSet;                          // 0 = selecting what to remove / hide, 1 = what to resize
        float m_ResizeSize = 1f, m_ResizeLength = 1f, m_ResizeWidth = 1f;
        string m_ShapeName = "HiddenParts";
        bool m_DefaultOn = true;

        bool m_HasHover, m_Stroking, m_StrokeRemove;
        Vector3 m_Hover, m_HoverN;
        PT m_HoverT;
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
            foreach (var t in m_Sess) if (t.m.renderer != null) { t.m.SetMesh(t.m.restore); t.m.RestoreWeights(); }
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

        static PolygonHiderSettings FindSettingsFor(Mesh m, out PolygonHiderTargetData td)
        {
            td = null;
            if (m == null) return null;
            foreach (string guid in AssetDatabase.FindAssets("t:PolygonHiderSettings"))
            {
                var s = AssetDatabase.LoadAssetAtPath<PolygonHiderSettings>(AssetDatabase.GUIDToAssetPath(guid));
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
                PolygonHiderTargetData td;
                var s = FindSettingsFor(MeshTarget.GetMesh(r), out td);
                if (s != null) { m_Resume = s; return; }
            }
        }

        // ───────────────────────── session ─────────────────────────

        void StartSession()
        {
            m_Status = null;
            m_UnreadableMesh = null;
            if (EditorApplication.isPlayingOrWillChangePlaymode) { m_Status = "Leave Play mode first."; return; }
            var list = new List<PT>();
            PolygonHiderSettings found = null;
            foreach (var r in m_Pending)
            {
                if (r == null) continue;
                Mesh cur = MeshTarget.GetMesh(r);
                PolygonHiderTargetData td;
                var s = FindSettingsFor(cur, out td);
                if (s != null && found == null) found = s;
                if (s != found) { s = null; td = null; }
                Mesh src = (td != null && td.original != null) ? td.original : cur;
                string err; Mesh unr;
                var mt = MeshTarget.Build(r, cur, src, out err, out unr);
                if (mt == null) { m_Status = err; m_UnreadableMesh = unr; return; }
                var pt = new PT { m = mt, loaded = td, cut = new bool[mt.TriCount], resize = new bool[mt.TriCount] };
                pt.sel = pt.cut;
                list.Add(pt);
            }
            if (list.Count == 0) { m_Status = "Add at least one mesh first (select it in the Hierarchy, then press Add selected)."; return; }
            m_Sess.Clear();
            m_Sess.AddRange(list);
            m_Meshes.Clear();
            foreach (var t in m_Sess) m_Meshes.Add(t.m);
            m_Loaded = found;
            bool resumed = false;
            if (found != null && !m_StartOver)
            {
                m_Action = (OutAction)Mathf.Clamp(found.action, 0, 1);
                m_ShapeName = string.IsNullOrEmpty(found.shapeName) ? "HiddenParts" : found.shapeName;
                m_DefaultOn = found.defaultOn;
                foreach (var t in m_Sess)
                {
                    if (t.loaded == null || t.loaded.selectedTris == null) continue;
                    foreach (int ti in t.loaded.selectedTris) if (ti >= 0 && ti < t.cut.Length) t.cut[ti] = true;
                    if (t.loaded.resizedTris != null)
                        foreach (int ti in t.loaded.resizedTris) if (ti >= 0 && ti < t.resize.Length) t.resize[ti] = true;
                }
                m_ResizeSize = found.resizeSize; m_ResizeLength = found.resizeLength; m_ResizeWidth = found.resizeWidth;
                resumed = true;
            }
            m_Undo.Clear();
            m_Redo.Clear();
            m_Proxy = CreateInstance<EarShaperUndoProxy>();
            m_Proxy.hideFlags = HideFlags.HideAndDontSave;
            m_Rev = 0;
            foreach (var t in m_Sess)
            {
                t.m.preview = Instantiate(t.m.orig);
                t.m.preview.name = t.m.orig.name + " (polygon preview)";
                t.m.preview.hideFlags = HideFlags.HideAndDontSave;
                t.m.SetMesh(t.m.preview);
                t.m.RestoreWeights();
            }
            m_Active = true;
            m_PreviewHidden = false;
            SetSelSet(0);
            m_OverlayDirty = true;
            UpdatePreview();
            m_Status = resumed ? "Picked up where you left off. Change the selection and apply again." : null;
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
            m_Undo.Clear();
            m_Redo.Clear();
            if (m_Proxy != null) { Undo.ClearUndo(m_Proxy); DestroyImmediate(m_Proxy); m_Proxy = null; }
            m_Rev = 0;
            m_Active = false;
            m_Stroking = false;
            m_HoverT = null;
            RefreshResume();
            Repaint();
            SceneView.RepaintAll();
        }

        void SetSelSet(int k)
        {
            m_SelSet = Mathf.Clamp(k, 0, 1);
            foreach (var t in m_Sess) t.sel = m_SelSet == 0 ? t.cut : t.resize;
            m_OverlayDirty = true;
        }

        /// <summary>
        /// The mesh's positions, normals and tangents with every piece of the resize selection scaled from its root: Length along
        /// the piece (from its root to its farthest point), Width across it, Size both. The root is where the piece is joined to
        /// the rest of the mesh, or, for a loose piece (like a hair strand stuck into the head), its end nearest the rest of the mesh.
        /// Points the piece shares with the rest of the mesh stay where they are, so nothing tears.
        /// </summary>
        void ResizeInto(PT t, Vector3[] pos, Vector3[] nrm, Vector4[] tan)
        {
            var m = t.m;
            Array.Copy(m.posOrig, pos, m.n);
            Array.Copy(m.nrmOrig, nrm, m.n);
            if (tan != null && m.HasTan) Array.Copy(m.tanOrig, tan, m.n);
            bool any = false;
            foreach (bool b in t.resize) if (b) { any = true; break; }
            if (!any) return;
            float S = m_ResizeSize, L = m_ResizeLength, W = m_ResizeWidth;
            if (Mathf.Abs(S - 1f) < 1e-4f && Mathf.Abs(L - 1f) < 1e-4f && Mathf.Abs(W - 1f) < 1e-4f) return;
            int gc = m.groupCount;
            var gIn = new bool[gc]; var gOut = new bool[gc];
            var adj = new List<int>[gc];
            for (int ti = 0; ti < m.TriCount; ti++)
            {
                int a = m.group[m.tris[ti * 3]], b = m.group[m.tris[ti * 3 + 1]], c = m.group[m.tris[ti * 3 + 2]];
                if (t.resize[ti]) { gIn[a] = gIn[b] = gIn[c] = true; AddAdj(adj, a, b); AddAdj(adj, b, c); AddAdj(adj, c, a); }
                else gOut[a] = gOut[b] = gOut[c] = true;
            }
            var piece = new int[gc];
            for (int g = 0; g < gc; g++) piece[g] = -1;
            var q = new Queue<int>();
            var members = new List<int>();
            int id = 0;
            for (int g0 = 0; g0 < gc; g0++)
            {
                if (!gIn[g0] || piece[g0] >= 0) continue;
                members.Clear();
                piece[g0] = id; q.Enqueue(g0);
                while (q.Count > 0)
                {
                    int g = q.Dequeue();
                    members.Add(g);
                    if (adj[g] == null) continue;
                    foreach (int nb in adj[g]) if (piece[nb] < 0) { piece[nb] = id; q.Enqueue(nb); }
                }

                // the root
                Vector3 root = Vector3.zero; int rc = 0;
                foreach (int g in members) if (gOut[g]) { root += m.gOrigWorld[g]; rc++; }
                if (rc > 0) root /= rc;
                else
                {
                    Vector3 mn = m.gOrigWorld[members[0]], mx = mn, mean = Vector3.zero;
                    foreach (int g in members)
                    {
                        Vector3 p = m.gOrigWorld[g]; mean += p;
                        mn = new Vector3(Mathf.Min(mn.x, p.x), Mathf.Min(mn.y, p.y), Mathf.Min(mn.z, p.z));
                        mx = new Vector3(Mathf.Max(mx.x, p.x), Mathf.Max(mx.y, p.y), Mathf.Max(mx.z, p.z));
                    }
                    mean /= members.Count;
                    float margin = (mx - mn).magnitude * 0.5f + 0.02f;
                    var cand = new List<Vector3>();
                    for (int g = 0; g < gc; g++)
                    {
                        if (piece[g] == id || (gIn[g] && !gOut[g])) continue;   // only the rest of the mesh, not other pieces being resized
                        Vector3 p = m.gOrigWorld[g];
                        if (p.x < mn.x - margin || p.y < mn.y - margin || p.z < mn.z - margin || p.x > mx.x + margin || p.y > mx.y + margin || p.z > mx.z + margin) continue;
                        cand.Add(p);
                    }
                    if (cand.Count == 0) root = mean;
                    else
                    {
                        var near = new List<KeyValuePair<float, int>>();
                        foreach (int g in members)
                        {
                            float best = float.MaxValue;
                            Vector3 p = m.gOrigWorld[g];
                            foreach (var c in cand) { float d = (c - p).sqrMagnitude; if (d < best) best = d; }
                            near.Add(new KeyValuePair<float, int>(best, g));
                        }
                        near.Sort((x, y) => x.Key.CompareTo(y.Key));
                        int k = Mathf.Max(1, near.Count / 6);
                        for (int j = 0; j < k; j++) root += m.gOrigWorld[near[j].Value];
                        root /= k;
                    }
                }
                Vector3 far = root; float fd = 0f;
                foreach (int g in members) { float d = (m.gOrigWorld[g] - root).sqrMagnitude; if (d > fd) { fd = d; far = m.gOrigWorld[g]; } }
                id++;
                if (fd < 1e-10f) continue;
                Vector3 axis = (far - root).normalized;

                foreach (int g in members)
                {
                    if (gOut[g]) continue;
                    for (int kk = m.gVertStart[g]; kk < m.gVertStart[g + 1]; kk++)
                    {
                        int v = m.gVerts[kk];
                        if (!m.skinOk[v]) continue;
                        Vector3 w0 = m.skin[v].MultiplyPoint3x4(m.posOrig[v]);
                        Vector3 d = w0 - root;
                        float along = Vector3.Dot(d, axis);
                        Vector3 perp = d - axis * along;
                        pos[v] = m.skinInv[v].MultiplyPoint3x4(root + (axis * (along * L) + perp * W) * S);
                        Vector3 nw = m.skin[v].MultiplyVector(m.nrmOrig[v]);
                        float na = Vector3.Dot(nw, axis);
                        Vector3 n2 = axis * (na / L) + (nw - axis * na) / W;
                        nrm[v] = m.skinInv[v].MultiplyVector(n2).normalized;
                        if (tan != null && m.HasTan)
                        {
                            Vector4 tv = m.tanOrig[v];
                            Vector3 tw = m.skin[v].MultiplyVector(new Vector3(tv.x, tv.y, tv.z));
                            float ta = Vector3.Dot(tw, axis);
                            Vector3 t2 = m.skinInv[v].MultiplyVector(axis * (ta * L) + (tw - axis * ta) * W).normalized;
                            tan[v] = new Vector4(t2.x, t2.y, t2.z, tv.w);
                        }
                    }
                }
            }
        }

        /// <summary>Shows the mesh with the selected polygons taken out when "Preview without the selection" is on.</summary>
        void UpdatePreview()
        {
            foreach (var t in m_Sess)
            {
                var m = t.m;
                if (m.preview == null) continue;
                var subs = new List<int>[m.subCount];
                for (int s = 0; s < m.subCount; s++) subs[s] = new List<int>();
                for (int ti = 0; ti < m.TriCount; ti++)
                {
                    if (m_PreviewHidden && t.cut[ti]) continue;
                    var l = subs[m.triSub[ti]];
                    l.Add(m.tris[ti * 3]); l.Add(m.tris[ti * 3 + 1]); l.Add(m.tris[ti * 3 + 2]);
                }
                for (int s = 0; s < m.subCount; s++) m.preview.SetTriangles(subs[s], s, false);
                var pos = new Vector3[m.n]; var nrm = new Vector3[m.n]; Vector4[] tan = m.HasTan ? new Vector4[m.n] : null;
                ResizeInto(t, pos, nrm, tan);
                m.preview.vertices = pos;
                m.preview.normals = nrm;
                if (tan != null) m.preview.tangents = tan;
                m.preview.RecalculateBounds();
                MeshTarget.RefreshWorld(m, pos);
            }
            m_OverlayDirty = true;
            SceneView.RepaintAll();
        }

        // ───────────────────────── undo ─────────────────────────

        bool[][] TakeSnap()
        {
            var s = new bool[m_Sess.Count * 2][];
            for (int i = 0; i < m_Sess.Count; i++) { s[i * 2] = (bool[])m_Sess[i].cut.Clone(); s[i * 2 + 1] = (bool[])m_Sess[i].resize.Clone(); }
            return s;
        }

        void PushUndo()
        {
            m_Undo.Add(TakeSnap());
            if (m_Undo.Count > 40) m_Undo.RemoveAt(0);
            m_Redo.Clear();
            if (m_Proxy != null)
            {
                Undo.RegisterCompleteObjectUndo(m_Proxy, "Polygon selection");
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
                var from = undo ? m_Undo : m_Redo;
                var to = undo ? m_Redo : m_Undo;
                if (from.Count > 0)
                {
                    var s = from[from.Count - 1];
                    from.RemoveAt(from.Count - 1);
                    to.Add(TakeSnap());
                    for (int i = 0; i < m_Sess.Count && i * 2 + 1 < s.Length; i++) { m_Sess[i].cut = s[i * 2]; m_Sess[i].resize = s[i * 2 + 1]; }
                    SetSelSet(m_SelSet);
                }
                m_Rev += undo ? -1 : 1;
            }
            UpdatePreview();
            Repaint();
        }

        // ───────────────────────── selecting ─────────────────────────

        int[] IslandArray(MeshTarget m) { return m.IslandArray(m_LinkMode == LinkMode.UVIsland); }

        Vector3 MirrorPoint(Vector3 p)
        {
            if (m_Root == null) return new Vector3(-p.x, p.y, p.z);
            var rt = m_Root.transform;
            Vector3 l = rt.InverseTransformPoint(p); l.x = -l.x; return rt.TransformPoint(l);
        }

        void SetIsland(PT t, int island, bool add)
        {
            var arr = IslandArray(t.m);
            for (int ti = 0; ti < t.m.TriCount; ti++)
                if (arr[t.m.tris[ti * 3]] == island) t.sel[ti] = add;
        }

        void LinkedAtHover(bool add)
        {
            if (m_HoverT == null || m_HoverTri < 0) return;
            PushUndo();
            var m = m_HoverT.m;
            int island = IslandArray(m)[m.tris[m_HoverTri * 3]];
            SetIsland(m_HoverT, island, add);
            if (m_Symmetry)
            {
                Vector3 mp = MirrorPoint(m_Hover);
                PT bt = null; int bestTri = -1; float bestD = 0.03f * 0.03f;
                foreach (var t in m_Sess)
                    for (int ti = 0; ti < t.m.TriCount; ti++)
                    {
                        Vector3 c = (t.m.world[t.m.tris[ti * 3]] + t.m.world[t.m.tris[ti * 3 + 1]] + t.m.world[t.m.tris[ti * 3 + 2]]) / 3f;
                        float d = (c - mp).sqrMagnitude;
                        if (d < bestD) { bestD = d; bt = t; bestTri = ti; }
                    }
                if (bt != null)
                {
                    int isl = IslandArray(bt.m)[bt.m.tris[bestTri * 3]];
                    if (bt != m_HoverT || isl != island) SetIsland(bt, isl, add);
                }
            }
            m_Status = null;
            UpdatePreview();
            Repaint();
        }

        float Radius { get { return m_BrushCm * 0.01f; } }

        void BrushAt(Vector3 c)
        {
            var centers = new List<Vector3> { c };
            if (m_Symmetry) centers.Add(MirrorPoint(c));
            float r2 = Radius * Radius;
            foreach (var t in m_Sess)
            {
                var m = t.m;
                for (int ti = 0; ti < m.TriCount; ti++)
                {
                    if (t.sel[ti] != m_StrokeRemove) continue;
                    if (m_PreviewHidden && t.cut[ti]) continue;
                    bool hit = false;
                    foreach (var cc in centers)
                    {
                        for (int k = 0; k < 3 && !hit; k++) if ((m.world[m.tris[ti * 3 + k]] - cc).sqrMagnitude <= r2) hit = true;
                        if (hit) break;
                    }
                    if (hit) { t.sel[ti] = !m_StrokeRemove; m_OverlayDirty = true; }
                }
            }
        }

        void Grow()
        {
            foreach (var t in m_Sess)
            {
                var m = t.m;
                var gsel = new bool[m.groupCount];
                for (int ti = 0; ti < m.TriCount; ti++)
                    if (t.sel[ti]) for (int k = 0; k < 3; k++) gsel[m.group[m.tris[ti * 3 + k]]] = true;
                for (int ti = 0; ti < m.TriCount; ti++)
                    if (!t.sel[ti]) for (int k = 0; k < 3; k++) if (gsel[m.group[m.tris[ti * 3 + k]]]) { t.sel[ti] = true; break; }
            }
        }

        void Shrink()
        {
            foreach (var t in m_Sess)
            {
                var m = t.m;
                var gun = new bool[m.groupCount];
                for (int ti = 0; ti < m.TriCount; ti++)
                    if (!t.sel[ti]) for (int k = 0; k < 3; k++) gun[m.group[m.tris[ti * 3 + k]]] = true;
                for (int ti = 0; ti < m.TriCount; ti++)
                    if (t.sel[ti]) for (int k = 0; k < 3; k++) if (gun[m.group[m.tris[ti * 3 + k]]]) { t.sel[ti] = false; break; }
            }
        }

        void UpdateHover(Event e)
        {
            Ray ray = HandleUtility.GUIPointToWorldRay(e.mousePosition);
            MeshTarget ht; int tri;
            Func<MeshTarget, int, bool> skip = null;
            if (m_PreviewHidden)
                skip = (mt, ti) => { foreach (var t in m_Sess) if (t.m == mt) return t.cut[ti]; return false; };
            m_HasHover = MeshTarget.Raycast(m_Meshes, ray, out m_Hover, out m_HoverN, out ht, out tri, skip);
            m_HoverT = null;
            if (m_HasHover) foreach (var t in m_Sess) if (t.m == ht) { m_HoverT = t; break; }
            m_HoverTri = m_HasHover ? tri : -1;
            if (m_SelTool == SelTool.Linked)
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
                for (int set = 0; set < 2; set++)
                {
                    bool[] arr = set == 0 ? t.cut : t.resize;
                    if (set == 0 && m_PreviewHidden) continue;
                    Color bc = set == 0 ? SelColor : ResizeColor;
                    Color col = new Color(bc.r, bc.g, bc.b, set == m_SelSet ? 0.55f : 0.3f);
                    for (int ti = 0; ti < m.TriCount; ti++)
                    {
                        if (!arr[ti]) continue;
                        for (int k = 0; k < 3; k++)
                        {
                            int v = m.tris[ti * 3 + k];
                            Vector3 nrm = m.skin[v].MultiplyVector(m.nrmOrig[v]).normalized;
                            verts.Add(m.world[v] + nrm * 0.0006f);
                            cols.Add(col);
                        }
                    }
                }
                if (m.overlay == null) m.overlay = new Mesh { hideFlags = HideFlags.HideAndDontSave, indexFormat = IndexFormat.UInt32 };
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
            for (int ti = 0; ti < m.TriCount; ti++)
            {
                if (arr[m.tris[ti * 3]] != m_HoverIsland) continue;
                if (m_PreviewHidden && t.cut[ti]) continue;
                for (int k = 0; k < 3; k++)
                {
                    int v = m.tris[ti * 3 + k];
                    Vector3 nrm = m.skin[v].MultiplyVector(m.nrmOrig[v]).normalized;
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
                    foreach (var t in m_Sess)
                        if (t.m.overlay != null && t.m.overlay.vertexCount > 0)
                            Graphics.DrawMesh(t.m.overlay, Matrix4x4.identity, m_OverlayMat, 0, sv.camera);
                    if (m_SelTool == SelTool.Linked && m_HoverMesh != null && m_HoverMesh.vertexCount > 0)
                        Graphics.DrawMesh(m_HoverMesh, Matrix4x4.identity, m_OverlayMat, 0, sv.camera);
                }
            }

            if (e.type == EventType.KeyDown && e.keyCode == KeyCode.L && !e.control && !e.command && !e.alt)
            {
                LinkedAtHover(!e.shift);
                e.Use();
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
                        bool remove = e.control || e.command;
                        if (m_HasHover)
                        {
                            if (m_SelTool == SelTool.Linked) LinkedAtHover(!remove);
                            else
                            {
                                PushUndo();
                                m_StrokeRemove = remove;
                                m_Stroking = true;
                                BrushAt(m_Hover);
                            }
                        }
                        GUIUtility.hotControl = id;
                        e.Use();
                    }
                    break;
                case EventType.MouseDrag:
                    if (GUIUtility.hotControl == id)
                    {
                        UpdateHover(e);
                        if (m_Stroking && m_HasHover) BrushAt(m_Hover);
                        e.Use();
                        sv.Repaint();
                    }
                    break;
                case EventType.MouseUp:
                    if (GUIUtility.hotControl == id && e.button == 0)
                    {
                        if (m_Stroking) { m_Stroking = false; UpdatePreview(); Repaint(); }
                        GUIUtility.hotControl = 0;
                        e.Use();
                    }
                    break;
                case EventType.Repaint:
                    if (m_HasHover && m_SelTool == SelTool.Brush)
                    {
                        Handles.color = SelColor;
                        Handles.DrawWireDisc(m_Hover, m_HoverN, Radius);
                        if (m_Symmetry)
                        {
                            Handles.color = new Color(SelColor.r, SelColor.g, SelColor.b, 0.45f);
                            Handles.DrawWireDisc(MirrorPoint(m_Hover), m_HoverN, Radius);
                        }
                    }
                    break;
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

        /// <summary>The mesh without the selected polygons, and without the vertices only they used. Every material slot is kept.</summary>
        static Mesh BuildRemoved(PT t, Mesh src)
        {
            var m = t.m;
            var newIdx = new int[m.n];
            for (int i = 0; i < m.n; i++) newIdx[i] = -1;
            var map = new List<int>();
            var subs = new List<int>[m.subCount];
            for (int s = 0; s < m.subCount; s++) subs[s] = new List<int>();
            for (int ti = 0; ti < m.TriCount; ti++)
            {
                if (t.cut[ti]) continue;
                var l = subs[m.triSub[ti]];
                for (int k = 0; k < 3; k++)
                {
                    int v = m.tris[ti * 3 + k];
                    if (newIdx[v] < 0) { newIdx[v] = map.Count; map.Add(v); }
                    l.Add(newIdx[v]);
                }
            }
            return MeshRebuild.Build(src, map.ToArray(), subs);
        }

        /// <summary>
        /// The whole mesh, with the selected polygons given vertices of their own (where they touched the rest), plus a blend
        /// shape that shrinks every selected piece down to a point. At 100 the pieces are gone, at 0 they are back.
        /// </summary>
        static Mesh BuildHidden(PT t, string shapeName, Mesh src, Vector3[] pos, Vector3[] nrm, Vector4[] tan)
        {
            var m = t.m;
            int n = m.n;
            var usedSel = new bool[n];
            var usedUn = new bool[n];
            for (int ti = 0; ti < m.TriCount; ti++)
                for (int k = 0; k < 3; k++)
                {
                    int v = m.tris[ti * 3 + k];
                    if (t.cut[ti]) usedSel[v] = true; else usedUn[v] = true;
                }
            var map = new List<int>(n);
            for (int i = 0; i < n; i++) map.Add(i);
            var dup = new int[n];
            for (int i = 0; i < n; i++)
            {
                dup[i] = i;
                if (usedSel[i] && usedUn[i]) { dup[i] = map.Count; map.Add(i); }
            }
            var subs = new List<int>[m.subCount];
            for (int s = 0; s < m.subCount; s++) subs[s] = new List<int>();
            for (int ti = 0; ti < m.TriCount; ti++)
            {
                var l = subs[m.triSub[ti]];
                for (int k = 0; k < 3; k++)
                {
                    int v = m.tris[ti * 3 + k];
                    l.Add(t.cut[ti] ? dup[v] : v);
                }
            }
            var mesh = MeshRebuild.Build(src, map.ToArray(), subs);

            // connected pieces of the selection (welded, so seams don't split a piece), and the middle of each
            int gc = m.groupCount;
            var comp = new int[gc];
            for (int g = 0; g < gc; g++) comp[g] = -1;
            var gsel = new bool[gc];
            for (int ti = 0; ti < m.TriCount; ti++)
                if (t.cut[ti]) for (int k = 0; k < 3; k++) gsel[m.group[m.tris[ti * 3 + k]]] = true;
            var selAdj = new List<int>[gc];
            for (int ti = 0; ti < m.TriCount; ti++)
            {
                if (!t.cut[ti]) continue;
                int a = m.group[m.tris[ti * 3]], b = m.group[m.tris[ti * 3 + 1]], c = m.group[m.tris[ti * 3 + 2]];
                AddAdj(selAdj, a, b); AddAdj(selAdj, b, c); AddAdj(selAdj, c, a);
            }
            var centers = new List<Vector3>();
            var q = new Queue<int>();
            for (int g0 = 0; g0 < gc; g0++)
            {
                if (!gsel[g0] || comp[g0] >= 0) continue;
                int id = centers.Count;
                Vector3 sum = Vector3.zero; int cnt = 0;
                comp[g0] = id; q.Enqueue(g0);
                while (q.Count > 0)
                {
                    int g = q.Dequeue();
                    sum += pos[m.groupRep[g]]; cnt++;
                    if (selAdj[g] == null) continue;
                    foreach (int nb in selAdj[g]) if (comp[nb] < 0) { comp[nb] = id; q.Enqueue(nb); }
                }
                centers.Add(sum / Mathf.Max(cnt, 1));
            }

            int nn = map.Count;
            var dv = new Vector3[nn]; var dn = new Vector3[nn]; var dt = new Vector3[nn];
            for (int i = 0; i < n; i++)
            {
                if (!usedSel[i]) continue;
                int target = dup[i];
                int c = comp[m.group[i]];
                if (c < 0) continue;
                dv[target] = centers[c] - pos[i];
                // also flatten the normals (and tangents) to nothing: outline shaders push every vertex out along its
                // normal, which would otherwise leave a small dot of outline where each piece was shrunk to
                dn[target] = -nrm[i];
                if (tan != null) dt[target] = -new Vector3(tan[i].x, tan[i].y, tan[i].z);
            }
            mesh.AddBlendShapeFrame(UniqueShapeName(mesh, shapeName), 100f, dv, dn, dt);
            return mesh;
        }

        static string UniqueShapeName(Mesh m, string name)
        {
            string n = name;
            int k = 2;
            while (m.GetBlendShapeIndex(n) >= 0) n = name + " " + k++;
            return n;
        }

        static void AddAdj(List<int>[] l, int a, int b)
        {
            if (a == b) return;
            if (l[a] == null) l[a] = new List<int>(6);
            if (l[b] == null) l[b] = new List<int>(6);
            if (!l[a].Contains(b)) l[a].Add(b);
            if (!l[b].Contains(a)) l[b].Add(a);
        }

        void Apply()
        {
            EnsureFolder(Folder);
            string shape = string.IsNullOrWhiteSpace(m_ShapeName) ? "HiddenParts" : m_ShapeName.Trim();
            var settings = m_Loaded != null ? m_Loaded : CreateInstance<PolygonHiderSettings>();
            var newTargets = new List<PolygonHiderTargetData>();
            int count = 0, removedTris = 0, resizedTris = 0;
            bool fellBack = false;
            foreach (var t in m_Sess)
            {
                var m = t.m;
                int nsel = 0, nres = 0;
                foreach (bool b in t.cut) if (b) nsel++;
                foreach (bool b in t.resize) if (b) nres++;
                m.SetMesh(m.restore);
                m.RestoreWeights();
                if (nsel == 0 && nres == 0)
                {
                    if (m.restore != m.orig)
                    {
                        Undo.RecordObject(m.renderer, "Remove or hide polygons");
                        if (m.filter != null && m.smr == null) Undo.RecordObject(m.filter, "Remove or hide polygons");
                        m.SetMesh(m.orig);
                        m.RestoreWeights();
                        EditorUtility.SetDirty(m.renderer);
                    }
                    continue;
                }
                // the resized pieces first, then the removing or hiding on top of that
                var pos = new Vector3[m.n]; var nrm = new Vector3[m.n]; Vector4[] tan = m.HasTan ? new Vector4[m.n] : null;
                ResizeInto(t, pos, nrm, tan);
                Mesh src = m.orig, resized = null;
                if (nres > 0)
                {
                    resized = Instantiate(m.orig);
                    resized.vertices = pos;
                    resized.normals = nrm;
                    if (tan != null) resized.tangents = tan;
                    resized.RecalculateBounds();
                    src = resized;
                }
                bool hide = nsel > 0 && m_Action == OutAction.HideBlendShape && m.smr != null;
                if (nsel > 0 && m_Action == OutAction.HideBlendShape && m.smr == null) fellBack = true;
                Mesh nm;
                if (nsel == 0) { nm = resized; resized = null; }
                else nm = hide ? BuildHidden(t, shape, src, pos, nrm, tan) : BuildRemoved(t, src);
                if (resized != null) DestroyImmediate(resized);
                nm.name = m.orig.name + (nsel == 0 ? "_Resized" : (hide ? "_Hidden" : "_Trimmed"));

                // always a new mesh file: overwriting the earlier result in place leaves a skinned renderer that already uses it
                // drawing stale data (or nothing, if the vertex count changed). The earlier file is kept so Ctrl+Z can go back to it.
                string path = AssetDatabase.GenerateUniqueAssetPath(Folder + "/" + APUtil.SafeFileName(nm.name) + ".asset");
                AssetDatabase.CreateAsset(nm, path);

                Undo.RecordObject(m.renderer, "Remove or hide polygons");
                if (m.filter != null && m.smr == null) Undo.RecordObject(m.filter, "Remove or hide polygons");
                m.SetMesh(nm);
                m.RestoreWeights();
                if (hide && m_DefaultOn)
                {
                    int idx = nm.blendShapeCount - 1;
                    if (idx >= 0) m.smr.SetBlendShapeWeight(idx, 100f);
                }
                EditorUtility.SetDirty(m.renderer);
                PrefabUtility.RecordPrefabInstancePropertyModifications(m.renderer);

                var idxs = new List<int>();
                for (int ti = 0; ti < t.cut.Length; ti++) if (t.cut[ti]) idxs.Add(ti);
                var ridx = new List<int>();
                for (int ti = 0; ti < t.resize.Length; ti++) if (t.resize[ti]) ridx.Add(ti);
                newTargets.Add(new PolygonHiderTargetData { rendererName = m.renderer.name, original = m.orig, result = nm, selectedTris = idxs.ToArray(), resizedTris = ridx.ToArray() });
                resizedTris += nres;
                count++;
                removedTris += nsel;
            }

            if (count > 0)
            {
                settings.targets = newTargets;
                settings.action = (int)m_Action;
                settings.shapeName = shape;
                settings.defaultOn = m_DefaultOn;
                settings.resizeSize = m_ResizeSize; settings.resizeLength = m_ResizeLength; settings.resizeWidth = m_ResizeWidth;
                if (m_Loaded == null)
                {
                    string sp = AssetDatabase.GenerateUniqueAssetPath(Folder + "/" + APUtil.SafeFileName(m_Root != null ? m_Root.name : "Avatar") + "_PolygonHiderSettings.asset");
                    AssetDatabase.CreateAsset(settings, sp);
                }
                else EditorUtility.SetDirty(settings);
            }
            else if (m_Loaded == null) DestroyImmediate(settings);
            AssetDatabase.SaveAssets();
            EndSession(false);
            if (count == 0) m_Status = "Nothing was selected, so no mesh was made. Your avatar uses its original mesh.";
            else
            {
                m_Status = "Done. " + (removedTris > 0 ? removedTris + " triangle" + (removedTris == 1 ? "" : "s") + (m_Action == OutAction.Remove ? " removed" : " hidden behind the blend shape \"" + shape + "\"") : "") +
                           (resizedTris > 0 ? (removedTris > 0 ? ", " : "") + resizedTris + " triangle" + (resizedTris == 1 ? "" : "s") + " resized" : "") +
                           ". The new mesh is in " + Folder + " and the original was not touched. To change it later, select the mesh again and press Resume. Ctrl+Z undoes the swap.";
                if (fellBack) m_Status += " A mesh without a Skinned Mesh Renderer can't have blend shapes, so its polygons were removed instead.";
            }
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
            EditorGUILayout.HelpBox("Pick pieces of a mesh, such as hair strands, saber teeth or a horn, and remove them or hide them behind a blend shape you can toggle in-game. The result is a new mesh; your original is never touched.", MessageType.None);
            EditorGUILayout.Space(4);
            m_Root = (GameObject)EditorGUILayout.ObjectField(new GUIContent("Avatar root", "Used for symmetry (its left/right) and for naming the saved files. Optional."), m_Root, typeof(GameObject), true);
            EditorGUILayout.Space(2);
            EditorGUILayout.LabelField("Meshes", EditorStyles.boldLabel);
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
            EditorGUILayout.LabelField("Select the mesh (hair, head, body...) in the Hierarchy and press Add selected.", EditorStyles.wordWrappedMiniLabel);
            EditorGUILayout.Space(6);
            if (m_Resume != null)
            {
                EditorGUILayout.HelpBox("Polygons were removed or hidden on this mesh before. Resume brings back the original mesh with your earlier selection, so you can change it.", MessageType.Info);
                m_StartOver = EditorGUILayout.ToggleLeft("Start over instead (keeps using the same saved mesh)", m_StartOver);
            }
            using (new EditorGUI.DisabledScope(m_Pending.Count == 0))
                if (GUILayout.Button(m_Resume != null && !m_StartOver ? "Resume" : "Start selecting", GUILayout.Height(30))) StartSession();

            if (m_UnreadableMesh != null && GUILayout.Button("Enable Read/Write on \"" + m_UnreadableMesh.name + "\""))
            {
                string p = AssetDatabase.GetAssetPath(m_UnreadableMesh);
                var imp = AssetImporter.GetAtPath(p) as ModelImporter;
                if (imp != null) { imp.isReadable = true; imp.SaveAndReimport(); m_Status = "Read/Write turned on. Press Start selecting again."; m_UnreadableMesh = null; }
                else m_Status = "This mesh isn't from a model file, so Read/Write can't be changed here.";
            }
        }

        void DrawSession()
        {
            EditorGUILayout.LabelField("What you're selecting", EditorStyles.miniBoldLabel);
            int ss = GUILayout.Toolbar(m_SelSet, new[] { "Remove / hide (red)", "Resize (blue)" }, GUILayout.Height(24), GUILayout.MinWidth(0));
            if (ss != m_SelSet) { SetSelSet(ss); SceneView.RepaintAll(); }
            EditorGUILayout.HelpBox("Hover a piece and press L to add the whole connected piece (Shift+L removes), or click with the Linked tool (Ctrl+click removes). The Brush paints single polygons. Red pieces are removed or hidden, blue pieces are resized with the sliders below; both happen when you apply.", MessageType.None);
            if (m_SelSet == 1)
            {
                EditorGUI.BeginChangeCheck();
                m_ResizeSize = EditorGUILayout.Slider(new GUIContent("Size", "Scales each blue piece from its root (where it joins the head or body)."), m_ResizeSize, 0.1f, 3f);
                m_ResizeLength = EditorGUILayout.Slider(new GUIContent("Length", "Stretches each blue piece along itself, from its root to its tip."), m_ResizeLength, 0.1f, 3f);
                m_ResizeWidth = EditorGUILayout.Slider(new GUIContent("Width", "Makes each blue piece wider or narrower (and thicker or thinner)."), m_ResizeWidth, 0.1f, 3f);
                if (EditorGUI.EndChangeCheck()) UpdatePreview();
                if (GUILayout.Button("Reset sizes")) { m_ResizeSize = m_ResizeLength = m_ResizeWidth = 1f; UpdatePreview(); }
            }
            m_SelTool = (SelTool)GUILayout.Toolbar((int)m_SelTool, new[] { "Linked (L)", "Brush" }, GUILayout.Height(24));
            if (m_SelTool == SelTool.Linked)
            {
                EditorGUI.BeginChangeCheck();
                m_LinkMode = (LinkMode)EditorGUILayout.EnumPopup(new GUIContent("Link by", "Mesh part: everything connected by geometry (best for hair strands, teeth and other separate pieces). UV island: the connected piece of the UV unwrap, so a piece can stop at a UV seam."), m_LinkMode);
                if (EditorGUI.EndChangeCheck()) { m_HoverIsland = -1; if (m_HoverMesh != null) m_HoverMesh.Clear(); }
            }
            else
            {
                m_BrushCm = EditorGUILayout.Slider("Brush size (cm)", m_BrushCm, 0.1f, 15f);
                EditorGUILayout.LabelField("Left-drag to add polygons, Ctrl+drag to remove them.", EditorStyles.wordWrappedMiniLabel);
            }
            m_Symmetry = EditorGUILayout.Toggle(new GUIContent("Symmetry (left/right)", "Also picks the matching piece on the other side of the avatar."), m_Symmetry);
            bool ph = EditorGUILayout.Toggle(new GUIContent("Preview without the selection", "Hides the selected polygons in the Scene view so you can see the result, and pick what was behind them."), m_PreviewHidden);
            if (ph != m_PreviewHidden) { m_PreviewHidden = ph; m_HoverIsland = -1; if (m_HoverMesh != null) m_HoverMesh.Clear(); UpdatePreview(); }

            EditorGUILayout.BeginHorizontal();
            if (GUILayout.Button("Grow")) { PushUndo(); Grow(); UpdatePreview(); }
            if (GUILayout.Button("Shrink")) { PushUndo(); Shrink(); UpdatePreview(); }
            if (GUILayout.Button("Invert")) { PushUndo(); foreach (var t in m_Sess) for (int i = 0; i < t.sel.Length; i++) t.sel[i] = !t.sel[i]; UpdatePreview(); }
            if (GUILayout.Button("Clear")) { PushUndo(); foreach (var t in m_Sess) Array.Clear(t.sel, 0, t.sel.Length); UpdatePreview(); }
            EditorGUILayout.EndHorizontal();

            // select a whole material slot
            foreach (var t in m_Sess)
            {
                if (t.m.subCount <= 1) continue;
                var mats = t.m.renderer.sharedMaterials;
                EditorGUILayout.LabelField(t.m.renderer.name + " material:");
                // the buttons wrap onto more rows when they don't fit the window
                float avail = Mathf.Max(120f, position.width - 30f), used = 0f;
                EditorGUILayout.BeginHorizontal();
                for (int s = 0; s < t.m.subCount; s++)
                {
                    string label = s < mats.Length && mats[s] != null ? mats[s].name : "Slot " + s;
                    var content = new GUIContent(label, "Add every polygon that uses this material. Ctrl+click removes them.");
                    float bw = Mathf.Min(avail, EditorStyles.miniButton.CalcSize(content).x + 6f);
                    if (used > 0f && used + bw > avail)
                    {
                        EditorGUILayout.EndHorizontal();
                        EditorGUILayout.BeginHorizontal();
                        used = 0f;
                    }
                    used += bw + 4f;
                    if (GUILayout.Button(content, EditorStyles.miniButton, GUILayout.Width(bw)))
                    {
                        bool add = !(Event.current.control || Event.current.command);
                        PushUndo();
                        for (int ti = 0; ti < t.m.TriCount; ti++) if (t.m.triSub[ti] == s) t.sel[ti] = add;
                        UpdatePreview();
                    }
                }
                EditorGUILayout.EndHorizontal();
            }

            int total = 0, sel = 0;
            foreach (var t in m_Sess) { total += t.sel.Length; foreach (bool b in t.sel) if (b) sel++; }
            EditorGUILayout.LabelField(sel + " of " + total + " triangles selected", EditorStyles.miniLabel);

            EditorGUILayout.Space(4);
            EditorGUILayout.BeginHorizontal();
            using (new EditorGUI.DisabledScope(m_Undo.Count == 0)) if (GUILayout.Button("Undo (Ctrl+Z)")) Undo.PerformUndo();
            using (new EditorGUI.DisabledScope(m_Redo.Count == 0)) if (GUILayout.Button("Redo")) Undo.PerformRedo();
            if (GUILayout.Button("Refresh pose"))
            {
                foreach (var t in m_Sess) { MeshTarget.ComputeSkin(t.m); MeshTarget.RefreshWorld(t.m, t.m.posOrig); MeshTarget.RefreshOrigWorld(t.m); }
                m_OverlayDirty = true; SceneView.RepaintAll();
            }
            EditorGUILayout.EndHorizontal();

            EditorGUILayout.Space(8);
            EditorGUILayout.LabelField("Finish", EditorStyles.boldLabel);
            EditorGUILayout.LabelField("Red pieces:", EditorStyles.miniBoldLabel);
            m_Action = (OutAction)GUILayout.Toolbar((int)m_Action, new[] { "Remove (delete)", "Hide (blend shape)" }, GUILayout.Height(24), GUILayout.MinWidth(0));
            if (m_Action == OutAction.Remove)
                EditorGUILayout.LabelField("The polygons are deleted from the new mesh, which also lowers its polygon count.", EditorStyles.wordWrappedMiniLabel);
            else
            {
                EditorGUILayout.LabelField("The polygons stay in the mesh, and a blend shape shrinks each selected piece to nothing (outlines included). Set it to 100 to hide them, 0 to show them, so you can make an in-game toggle. The polygon count does not go down.", EditorStyles.wordWrappedMiniLabel);
                m_ShapeName = EditorGUILayout.TextField("Blend shape name", m_ShapeName);
                m_DefaultOn = EditorGUILayout.Toggle(new GUIContent("Hidden by default", "Sets the blend shape to 100 on the avatar."), m_DefaultOn);
            }
            EditorGUILayout.BeginHorizontal();
            if (GUILayout.Button(m_Loaded != null ? "Apply changes to avatar" : "Apply to avatar", GUILayout.Height(28))) { Apply(); GUIUtility.ExitGUI(); }
            if (GUILayout.Button("Cancel", GUILayout.Height(28), GUILayout.Width(80)))
            {
                if (EditorUtility.DisplayDialog("Cancel", "Discard this session and put the avatar's meshes back as they were?", "Discard", "Keep working")) { EndSession(true); GUIUtility.ExitGUI(); }
            }
            EditorGUILayout.EndHorizontal();
        }
    }
}
