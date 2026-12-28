using System;
using System.Collections.Generic;
using UnityEngine;
using UnityEngine.InputSystem;

namespace VRDanceManiax
{
    /// <summary>
    /// Bends a humanoid hand's fingers with a controller: the index finger with the trigger, the other fingers and
    /// the thumb with the grip. Used by the player's arms (HoloArms) and by the replay avatar, which bends its fingers
    /// with the grip and trigger values kept in the recording.
    /// Each joint turns about the axis that swings its bone toward the palm (found once, from the hand's shape).
    /// </summary>
    public class FingerCurl
    {
        public enum Digit { Index, Other, Thumb }

        public readonly List<(Transform joint, Quaternion rest, Vector3 axis, Digit digit)> Joints =
            new List<(Transform, Quaternion, Vector3, Digit)>();

        /// <summary>How far the grip and the trigger are pressed (0 to 1), eased by Follow.</summary>
        public float Grip, Trigger;

        /// <summary>The hand's directions in its current pose: toward the fingertips, toward the thumb side, and out of
        /// the palm. F gives a bone by its name without the side, e.g. "IndexProximal".</summary>
        public static void HandAxes(Func<string, Transform> F, Transform hand, Vector3 fallbackFingers,
                                    Vector3 fallbackThumb, bool left,
                                    out Vector3 fingers, out Vector3 thumbward, out Vector3 palm)
        {
            Transform midProx = F("MiddleProximal"), idxProx = F("IndexProximal"), litProx = F("LittleProximal");
            fingers = midProx != null ? (midProx.position - hand.position).normalized : fallbackFingers;
            thumbward = idxProx != null && litProx != null ? (idxProx.position - litProx.position).normalized : fallbackThumb;
            palm = Vector3.Cross(fingers, thumbward).normalized * (left ? -1f : 1f);
        }

        /// <summary>The finger joints of a hand, with the joints' rotations now as their rest.</summary>
        public static FingerCurl Build(Func<string, Transform> F, Vector3 palm, Vector3 thumbward)
        {
            var c = new FingerCurl();
            Vector3 across = (palm - thumbward * 0.7f).normalized;
            string[] parts = { "Proximal", "Intermediate", "Distal" };
            void Chain(string digit, Digit kind)
            {
                for (int i = 0; i < parts.Length; i++)
                {
                    Transform j = F(digit + parts[i]);
                    if (j == null) continue;
                    Transform next = i + 1 < parts.Length ? F(digit + parts[i + 1]) : (j.childCount > 0 ? j.GetChild(0) : null);
                    Vector3 bone = next != null ? next.position - j.position : j.position - j.parent.position;
                    if (bone.sqrMagnitude < 1e-10f) continue;
                    Vector3 axisWorld = Vector3.Cross(bone, kind == Digit.Thumb ? across : palm).normalized;
                    c.Joints.Add((j, j.localRotation, Quaternion.Inverse(j.rotation) * axisWorld, kind));
                }
            }
            Chain("Index", Digit.Index);
            Chain("Middle", Digit.Other);
            Chain("Ring", Digit.Other);
            Chain("Little", Digit.Other);
            Chain("Thumb", Digit.Thumb);
            return c;
        }

        /// <summary>The fingers of one hand of a humanoid model (null without a hand or fingers).</summary>
        public static FingerCurl Build(Animator model, bool left)
        {
            if (model == null || !model.isHuman) return null;
            Transform F(string name) =>
                Enum.TryParse((left ? "Left" : "Right") + name, out HumanBodyBones b) ? model.GetBoneTransform(b) : null;
            Transform hand = F("Hand"), lower = F("LowerArm");
            if (hand == null) return null;
            Vector3 along = lower != null ? (hand.position - lower.position).normalized : model.transform.right * (left ? -1f : 1f);
            HandAxes(F, hand, along, model.transform.forward, left, out _, out var thumbward, out var palm);
            var c = Build(F, palm, thumbward);
            return c.Joints.Count > 0 ? c : null;
        }

        /// <summary>Eases toward the pressed amounts; k is the share of the way to go this frame.</summary>
        public void Follow(float grip, float trigger, float k)
        {
            Grip = Mathf.Lerp(Grip, Mathf.Clamp01(grip), k);
            Trigger = Mathf.Lerp(Trigger, Mathf.Clamp01(trigger), k);
        }

        float Angle(Digit d, float restCurl, float fullCurl, float grip, float trigger) =>
            d == Digit.Thumb
                ? Mathf.Lerp(restCurl * 0.3f, fullCurl * 0.45f, grip)
                : Mathf.Lerp(restCurl, fullCurl, d == Digit.Index ? trigger : grip);

        /// <summary>Each joint at its rest turned by the bend: restCurl degrees per joint released, fullCurl pressed
        /// (the thumb bends less).</summary>
        public void Apply(float restCurl, float fullCurl)
        {
            foreach (var (joint, rest, axis, digit) in Joints)
                joint.localRotation = rest * Quaternion.AngleAxis(Angle(digit, restCurl, fullCurl, Grip, Trigger), axis);
        }

        readonly Dictionary<Transform, (Quaternion set, Quaternion under)> _onTop = new Dictionary<Transform, (Quaternion, Quaternion)>();

        /// <summary>Adds only the pressed part of the bend to the pose the fingers have now (the avatar's own relaxed
        /// hand stays as it is with nothing pressed). A joint nobody posed since the last call keeps the pose it was
        /// under then, so the bend does not add up frame after frame.</summary>
        public void ApplyOnTop(float restCurl, float fullCurl)
        {
            foreach (var (joint, _, axis, digit) in Joints)
            {
                Quaternion under = joint.localRotation;
                if (_onTop.TryGetValue(joint, out var was) && Quaternion.Angle(was.set, under) < 0.01f) under = was.under;
                float extra = Angle(digit, restCurl, fullCurl, Grip, Trigger) - Angle(digit, restCurl, fullCurl, 0f, 0f);
                Quaternion set = under * Quaternion.AngleAxis(extra, axis);
                joint.localRotation = set;
                _onTop[joint] = (set, under);
            }
        }

        // ---- reading the controllers ----

        static InputAction[] _actions;      // left grip, left trigger, right grip, right trigger

        /// <summary>How far a controller's grip and trigger are pressed now (0 to 1; 0 without a controller).</summary>
        public static void ReadController(bool left, out float grip, out float trigger)
        {
            if (_actions == null)
            {
                _actions = new InputAction[4];
                for (int i = 0; i < 4; i++)
                {
                    string side = i < 2 ? "LeftHand" : "RightHand", what = i % 2 == 0 ? "grip" : "trigger";
                    string usage = i % 2 == 0 ? "Grip" : "Trigger";
                    var a = new InputAction($"{side} {usage}", InputActionType.Value);
                    a.AddBinding($"<XRController>{{{side}}}/{what}");
                    a.AddBinding($"<XRController>{{{side}}}/{{{usage}}}");
                    a.Enable();
                    _actions[i] = a;
                }
            }
            grip = Read(_actions[left ? 0 : 2]);
            trigger = Read(_actions[left ? 1 : 3]);
        }

        static float Read(InputAction a)
        {
            try { return Mathf.Clamp01(a.ReadValue<float>()); }
            catch { return a.IsPressed() ? 1f : 0f; }
        }
    }
}
