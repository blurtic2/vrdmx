using System;
using System.Collections.Generic;
using UnityEngine;
using VRM;

namespace VRDanceManiax
{
    /// <summary>
    /// Sets a VRM 0.x avatar's expression (blink, mouth, emotions) from name/value pairs: preset names such as "Blink", "Blink_L", "A", "Joy" and the model's own clip names.
    /// Used in replays (the default avatar blinks).
    /// </summary>
    public static class AvatarExpression
    {
        static readonly Dictionary<string, BlendShapeKey> Keys = new Dictionary<string, BlendShapeKey>();
        static readonly List<KeyValuePair<BlendShapeKey, float>> Buffer = new List<KeyValuePair<BlendShapeKey, float>>();

        static BlendShapeKey KeyOf(string name)
        {
            if (Keys.TryGetValue(name, out var k)) return k;
            k = Enum.TryParse(name, true, out BlendShapePreset preset) && preset != BlendShapePreset.Unknown
                ? BlendShapeKey.CreateFromPreset(preset)
                : BlendShapeKey.CreateUnknown(name);
            Keys[name] = k;
            return k;
        }

        /// <summary>Applies the values to the avatar's VRMBlendShapeProxy (nothing if it has none). Clips not listed
        /// keep their value.</summary>
        public static void Apply(VRMBlendShapeProxy proxy, IList<(string name, float value)> values)
        {
            if (proxy == null || values == null || values.Count == 0) return;
            Buffer.Clear();
            foreach (var (name, value) in values) Buffer.Add(new KeyValuePair<BlendShapeKey, float>(KeyOf(name), value));
            proxy.SetValues(Buffer);
        }

        /// <summary>The avatar's VRMBlendShapeProxy, or null.</summary>
        public static VRMBlendShapeProxy ProxyOf(Animator avatar) =>
            avatar != null ? avatar.GetComponentInChildren<VRMBlendShapeProxy>() : null;
    }
}
