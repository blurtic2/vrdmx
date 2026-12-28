using UnityEngine;
using UnityEngine.InputSystem;

namespace VRDanceManiax
{
    /// <summary>
    /// The keyboard for shortcuts: none while a text field takes the keys, so typing a name does not also play, seek or
    /// press sensors. Everything that reads shortcuts asks here instead of Keyboard.current.
    /// </summary>
    public static class Typing
    {
        static bool _on;
        static int _lastFrame = -1;         // the key that ended the typing is not a shortcut either

        public static void Begin() => _on = true;
        public static void End() { if (_on) _lastFrame = Time.frameCount; _on = false; }

        public static Keyboard Shortcuts => _on || Time.frameCount == _lastFrame ? null : Keyboard.current;
    }
}
