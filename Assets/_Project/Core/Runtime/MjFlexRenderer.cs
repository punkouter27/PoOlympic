using System.Collections.Generic;
using Mujoco;
using UnityEngine;

namespace PoOlympic
{
    /// <summary>
    /// Item #8 (Softbody — MuJoCo Native &lt;flexcomp&gt; Mesh Bridge):
    /// Synchronizes every MuJoCo 3.11 deformable &lt;flexcomp&gt; (2D elastic shells and 3D tetrahedral FEM softbodies)
    /// directly from <c>mjData-&gt;flexvert_xpos</c> into dynamic Unity meshes.
    /// Runs 100% inside MuJoCo (zero PhysX components; passes PhysXGuard; bit-exact Python↔Unity RL parity).
    /// </summary>
    [DefaultExecutionOrder(140)]
    public sealed unsafe class MjFlexRenderer : MonoBehaviour
    {
        [Tooltip("Material used to render MuJoCo flexcomp softbodies (defaults to URP Lit if unset).")]
        public Material flexMaterial;
        public Color defaultColor = new(0.24f, 0.72f, 0.92f, 1f);

        public int FlexCount => _bindings.Count;
        public int TotalVertices { get; private set; }

        sealed class FlexMeshBinding
        {
            public int FlexId;
            public int VertAdr;
            public int VertNum;
            public Mesh Mesh;
            public Vector3[] Verts;
            public GameObject Go;
        }

        readonly List<FlexMeshBinding> _bindings = new();
        bool _built;

        void OnDestroy()
        {
            _bindings.Clear();
        }

        void LateUpdate()
        {
            if (!MjScene.InstanceExists || MjScene.Instance.Model == null || MjScene.Instance.Data == null) return;
            var m = MjScene.Instance.Model;
            var d = MjScene.Instance.Data;
            int nflex = (int)m->nflex;
            if (nflex <= 0) return;
            if (!_built) BuildBindings(m, nflex);
            SyncVertices(d);
        }

        void BuildBindings(MujocoLib.mjModel_* m, int nflex)
        {
            _built = true;
            TotalVertices = 0;
            if (flexMaterial == null)
            {
                var shader = Shader.Find("Universal Render Pipeline/Lit") ?? Shader.Find("Sprites/Default");
                if (shader != null) flexMaterial = new Material(shader) { color = defaultColor };
            }

            for (int f = 0; f < nflex; f++)
            {
                int vAdr = m->flex_vertadr[f];
                int vNum = m->flex_vertnum[f];
                int dim = m->flex_dim[f];
                if (vNum <= 0 || dim < 2) continue;

                var tris = new List<int>();
                if (dim == 2)
                {
                    // 2D cloth/shell: each element is a triangle (3 vertex indices)
                    int eAdr = m->flex_elemdataadr[f];
                    int eNum = m->flex_elemnum[f];
                    for (int e = 0; e < eNum; e++)
                    {
                        int a = m->flex_elem[eAdr + 3 * e];
                        int b = m->flex_elem[eAdr + 3 * e + 1];
                        int c = m->flex_elem[eAdr + 3 * e + 2];
                        // MuJoCo right-handed (x, y, z) -> Unity left-handed (x, z, y) swaps winding; emit both faces for cloth
                        tris.Add(a); tris.Add(b); tris.Add(c);
                        tris.Add(a); tris.Add(c); tris.Add(b);
                    }
                }
                else if (dim == 3)
                {
                    // 3D softbody: render its outer boundary shell triangles
                    int sAdr = m->flex_shelldataadr[f];
                    int sNum = m->flex_shellnum[f];
                    for (int s = 0; s < sNum; s++)
                    {
                        int a = m->flex_shell[sAdr + 3 * s];
                        int b = m->flex_shell[sAdr + 3 * s + 1];
                        int c = m->flex_shell[sAdr + 3 * s + 2];
                        tris.Add(a); tris.Add(b); tris.Add(c);
                    }
                }

                if (tris.Count == 0) continue;

                var go = new GameObject($"MjFlex_{f}");
                go.transform.SetParent(transform, false);
                var mf = go.AddComponent<MeshFilter>();
                var mr = go.AddComponent<MeshRenderer>();
                mr.sharedMaterial = flexMaterial;

                var mesh = new Mesh { name = $"MjFlexMesh_{f}" };
                mesh.MarkDynamic();
                var verts = new Vector3[vNum];
                mesh.vertices = verts;
                mesh.triangles = tris.ToArray();
                mf.sharedMesh = mesh;

                _bindings.Add(new FlexMeshBinding
                {
                    FlexId = f,
                    VertAdr = vAdr,
                    VertNum = vNum,
                    Mesh = mesh,
                    Verts = verts,
                    Go = go,
                });
                TotalVertices += vNum;
            }
        }

        void SyncVertices(MujocoLib.mjData_* d)
        {
            if (d->flexvert_xpos == null) return;
            for (int i = 0; i < _bindings.Count; i++)
            {
                var b = _bindings[i];
                for (int v = 0; v < b.VertNum; v++)
                {
                    double* p = d->flexvert_xpos + 3 * (b.VertAdr + v);
                    // MuJoCo (x, y, z) -> Unity (x, z, y)
                    b.Verts[v] = new Vector3((float)p[0], (float)p[2], (float)p[1]);
                }
                b.Mesh.vertices = b.Verts;
                b.Mesh.RecalculateNormals();
                b.Mesh.RecalculateBounds();
            }
        }
    }
}
