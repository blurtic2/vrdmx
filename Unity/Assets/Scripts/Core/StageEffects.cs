using UnityEngine;

namespace VRDanceManiax
{
    /// <summary>Scrolls a material's main texture slowly (the LED wall behind the stage).</summary>
    public class ScrollTexture : MonoBehaviour
    {
        public Vector2 speed = new Vector2(0.02f, 0f);
        Material _mat;

        void Start() => _mat = GetComponent<Renderer>().material;

        void Update()
        {
            if (_mat != null) _mat.mainTextureOffset += speed * Time.deltaTime;
        }
    }

    /// <summary>Swings a stage light (its pivot) back and forth slowly, around its local up and right axes.</summary>
    public class StageLightSweep : MonoBehaviour
    {
        [Range(0f, 45f)] public float yawDegrees = 12f;
        [Range(0f, 45f)] public float pitchDegrees = 6f;
        [Range(2f, 30f)] public float periodSeconds = 9f;
        [Range(0f, 1f)] public float phase;

        Quaternion _rest;

        void Start() => _rest = transform.localRotation;

        void Update()
        {
            float t = (Time.time / periodSeconds + phase) * Mathf.PI * 2f;
            transform.localRotation = _rest * Quaternion.Euler(pitchDegrees * Mathf.Sin(t * 0.7f), yawDegrees * Mathf.Sin(t), 0f);
        }
    }
}
