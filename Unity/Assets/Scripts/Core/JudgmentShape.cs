using UnityEngine;

namespace VRDanceManiax
{
    /// <summary>
    /// Draws a capsule, sphere or round disc that covers the sensors, exactly as big as its collider: along local Z, centered.
    /// Only a picture, with no collider of its own. Used for previews in the settings menu.
    /// </summary>
    public class JudgmentShape
    {
        const int Around = 28, CapRings = 8;
        static readonly int BaseColorId = Shader.PropertyToID("_BaseColor");
        static readonly Color ShapeColor = new Color(1f, 0.55f, 0.2f, 0.35f);

        readonly GameObject _go;
        readonly Mesh _mesh;
        readonly Vector3[] _vertices = new Vector3[(CapRings + 1) * 2 * Around];
        float _radius = -1f, _length = -1f, _flat;

        public JudgmentShape(Transform parent, Material material)
        {
            _go = new GameObject("Judgment", typeof(MeshFilter), typeof(MeshRenderer));
            _go.transform.SetParent(parent, false);
            _mesh = new Mesh { name = "Judgment" };
            _go.GetComponent<MeshFilter>().sharedMesh = _mesh;
            var r = _go.GetComponent<MeshRenderer>();
            r.sharedMaterial = material == null ? null : new Material(material) { renderQueue = PlayMenu.OverQueue };     // over the menu
            r.shadowCastingMode = UnityEngine.Rendering.ShadowCastingMode.Off;
            r.receiveShadows = false;
            var block = new MaterialPropertyBlock();
            block.SetColor(BaseColorId, ShapeColor);
            r.SetPropertyBlock(block);
        }

        /// <summary>Moves and turns the shape in its parent's space (its axis is local Z).</summary>
        public void Place(Vector3 position, Quaternion rotation)
        {
            if (_go != null) _go.transform.SetLocalPositionAndRotation(position, rotation);
        }

        /// <summary>length: between the centers of the two round ends (0 = a sphere).</summary>
        public void Set(bool visible, float radius, float length) => Set(visible, radius, length, 0f);

        /// <summary>A disc across local Z with a rounded rim (outer radius = half thickness: a sphere).</summary>
        public void SetDisc(bool visible, float halfThickness, float outerRadius) =>
            Set(visible, halfThickness, 0f, Mathf.Max(0f, outerRadius - halfThickness));

        void Set(bool visible, float radius, float length, float flat)
        {
            if (_go == null) return;                // destroyed with its parent
            _go.SetActive(visible);
            if (!visible || (Mathf.Abs(radius - _radius) < 1e-4f && Mathf.Abs(length - _length) < 1e-3f &&
                             Mathf.Abs(flat - _flat) < 1e-4f)) return;
            bool first = _radius < 0f;
            _radius = radius;
            _length = length;
            _flat = flat;

            // rings from the back pole to the front pole; the two middle rings are the ends of the straight part
            int rings = (CapRings + 1) * 2;
            for (int i = 0; i < rings; i++)
            {
                bool front = i > CapRings;
                float a = front ? (i - CapRings - 1) / (float)CapRings * 90f : i / (float)CapRings * 90f - 90f;
                float z = Mathf.Sin(a * Mathf.Deg2Rad) * radius + (front ? 0.5f : -0.5f) * length;
                // a disc's poles stay points, which closes its flat faces
                float r = Mathf.Cos(a * Mathf.Deg2Rad) * radius + (i == 0 || i == rings - 1 ? 0f : flat);
                for (int j = 0; j < Around; j++)
                {
                    float t = j * Mathf.PI * 2f / Around;
                    _vertices[i * Around + j] = new Vector3(Mathf.Cos(t) * r, Mathf.Sin(t) * r, z);
                }
            }
            _mesh.vertices = _vertices;
            if (first)
            {
                var tris = new int[(rings - 1) * Around * 6];
                int k = 0;
                for (int i = 0; i < rings - 1; i++)
                    for (int j = 0; j < Around; j++)
                    {
                        int p = i * Around + j, q = i * Around + (j + 1) % Around;
                        tris[k++] = p; tris[k++] = q; tris[k++] = p + Around;
                        tris[k++] = q; tris[k++] = q + Around; tris[k++] = p + Around;
                    }
                _mesh.triangles = tris;
            }
            _mesh.RecalculateNormals();
            _mesh.RecalculateBounds();
        }
    }
}
