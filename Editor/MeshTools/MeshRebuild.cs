using System.Collections.Generic;
using Unity.Collections;
using UnityEngine;
using UnityEngine.Rendering;

namespace AviCreatorEssentials
{
    /// <summary>
    /// Builds a new mesh from an existing one by picking vertices (and giving it new triangle lists), carrying over everything
    /// else: normals, tangents, colours, every UV channel, bone weights (any number per vertex), bind poses and all blend shapes.
    /// </summary>
    public static class MeshRebuild
    {
        static T[] PickArr<T>(T[] a, int[] map)
        {
            var r = new T[map.Length];
            for (int i = 0; i < map.Length; i++) r[i] = a[map[i]];
            return r;
        }

        static List<T> PickList<T>(List<T> a, int[] map)
        {
            var r = new List<T>(map.Length);
            for (int i = 0; i < map.Length; i++) r.Add(a[map[i]]);
            return r;
        }

        /// <param name="map">For every vertex of the new mesh, the vertex of the source mesh it is copied from.</param>
        /// <param name="subTris">One triangle list per sub mesh, written in the new mesh's vertex numbers.</param>
        public static Mesh Build(Mesh src, int[] map, List<int>[] subTris)
        {
            int nOld = src.vertexCount, nNew = map.Length;
            var m = new Mesh { name = src.name };
            if (nNew > 65535 || src.indexFormat == IndexFormat.UInt32) m.indexFormat = IndexFormat.UInt32;
            m.vertices = PickArr(src.vertices, map);
            var nrm = src.normals;
            if (nrm.Length == nOld) m.normals = PickArr(nrm, map);
            var tan = src.tangents;
            if (tan.Length == nOld) m.tangents = PickArr(tan, map);
            var col = src.colors32;
            if (col.Length == nOld) m.colors32 = PickArr(col, map);

            for (int ch = 0; ch < 8; ch++)
            {
                var attr = (VertexAttribute)((int)VertexAttribute.TexCoord0 + ch);
                if (!src.HasVertexAttribute(attr)) continue;
                int dim = src.GetVertexAttributeDimension(attr);
                if (dim == 2)
                {
                    var l = new List<Vector2>();
                    src.GetUVs(ch, l);
                    if (l.Count == nOld) m.SetUVs(ch, PickList(l, map));
                }
                else if (dim == 3)
                {
                    var l = new List<Vector3>();
                    src.GetUVs(ch, l);
                    if (l.Count == nOld) m.SetUVs(ch, PickList(l, map));
                }
                else
                {
                    var l = new List<Vector4>();
                    src.GetUVs(ch, l);
                    if (l.Count == nOld) m.SetUVs(ch, PickList(l, map));
                }
            }

            // bone weights, with as many bones per vertex as the source has
            var bpv = src.GetBonesPerVertex();
            if (bpv.Length == nOld)
            {
                var all = src.GetAllBoneWeights();
                var starts = new int[nOld + 1];
                for (int i = 0; i < nOld; i++) starts[i + 1] = starts[i] + bpv[i];
                var nb = new NativeArray<byte>(nNew, Allocator.Temp);
                var list = new List<BoneWeight1>();
                for (int k = 0; k < nNew; k++)
                {
                    int o = map[k];
                    nb[k] = bpv[o];
                    for (int j = 0; j < bpv[o]; j++) list.Add(all[starts[o] + j]);
                }
                var nw = new NativeArray<BoneWeight1>(list.ToArray(), Allocator.Temp);
                m.SetBoneWeights(nb, nw);
                nb.Dispose();
                nw.Dispose();
            }
            m.bindposes = src.bindposes;

            for (int s = 0; s < src.blendShapeCount; s++)
            {
                string bsName = src.GetBlendShapeName(s);
                for (int f = 0; f < src.GetBlendShapeFrameCount(s); f++)
                {
                    var dv = new Vector3[nOld]; var dn = new Vector3[nOld]; var dt = new Vector3[nOld];
                    src.GetBlendShapeFrameVertices(s, f, dv, dn, dt);
                    m.AddBlendShapeFrame(bsName, src.GetBlendShapeFrameWeight(s, f), PickArr(dv, map), PickArr(dn, map), PickArr(dt, map));
                }
            }

            m.subMeshCount = subTris.Length;
            for (int s = 0; s < subTris.Length; s++) m.SetTriangles(subTris[s], s, false);
            m.bounds = src.bounds;
            return m;
        }
    }
}
