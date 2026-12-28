using System.Collections.Generic;
using UnityEngine;
using UnityEngine.XR;

namespace VRDanceManiax
{
    /// <summary>
    /// Marks a collider as part of the player's body that blocks the sensor beams (hands, estimated arms).
    /// A sensor zone counts as covered while any collider with a SensorBlocker (on it or a parent) overlaps it.
    /// </summary>
    public class SensorBlocker : MonoBehaviour { }

    public static class XRState
    {
        static readonly List<XRDisplaySubsystem> Displays = new List<XRDisplaySubsystem>();

        /// <summary>True while a headset is actually rendering (the XR display subsystem is running).</summary>
        public static bool Running
        {
            get
            {
                SubsystemManager.GetSubsystems(Displays);
                foreach (var d in Displays) if (d.running) return true;
                return false;
            }
        }
    }
}
