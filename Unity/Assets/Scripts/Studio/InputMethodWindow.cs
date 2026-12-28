using System;
using System.Runtime.InteropServices;
using UnityEngine;
using UnityEngine.InputSystem;

namespace VRDanceManiax
{
    /// <summary>
    /// Where an input method (Japanese, Chinese) opens its list of candidates: under the text being typed. It asks Unity
    /// for the place, and Unity counts the position it was given from the corner of the whole window, title bar and
    /// border included, instead of from the picture. In a window the list would cover the text; this makes up for it.
    /// </summary>
    public static class InputMethodWindow
    {
        [StructLayout(LayoutKind.Sequential)] struct Point { public int x, y; }
        [StructLayout(LayoutKind.Sequential)] struct Area { public int left, top, right, bottom; }

        [DllImport("user32.dll")] static extern IntPtr GetFocus();
        [DllImport("user32.dll")] static extern bool GetWindowRect(IntPtr window, out Area area);
        [DllImport("user32.dll")] static extern bool GetClientRect(IntPtr window, out Area area);
        [DllImport("user32.dll")] static extern bool ClientToScreen(IntPtr window, ref Point point);

        const float Gap = 4f;

        /// <summary>The text's place in pixels from the top left, as in OnGUI.</summary>
        public static void OpenUnder(Rect text, Keyboard keyboard)
        {
            var at = new Vector2(text.xMin, text.yMax + Gap);
            IntPtr window = Application.isEditor ? IntPtr.Zero : GetFocus();
            var corner = new Point();
            if (window != IntPtr.Zero && GetWindowRect(window, out var whole) && GetClientRect(window, out var picture) && ClientToScreen(window, ref corner))
            {
                // the picture can be smaller than the window it is stretched over
                at = new Vector2(at.x * picture.right / Screen.width + corner.x - whole.left,
                                 at.y * picture.bottom / Screen.height + corner.y - whole.top);
            }
            keyboard.SetIMECursorPosition(at);
        }
    }
}
