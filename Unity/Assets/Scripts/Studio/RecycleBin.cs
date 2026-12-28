using System;
using System.IO;
using System.Runtime.InteropServices;

namespace VRDanceManiax
{
    /// <summary>Sends a folder to the Windows recycle bin, from where the user can take it back.</summary>
    public static class RecycleBin
    {
        [StructLayout(LayoutKind.Sequential, CharSet = CharSet.Unicode)]
        struct Operation
        {
            public IntPtr window;
            public uint what;
            public IntPtr from, to;
            public ushort flags;
            [MarshalAs(UnmanagedType.Bool)] public bool aborted;
            public IntPtr mappings;
            public IntPtr title;
        }

        [DllImport("shell32.dll", CharSet = CharSet.Unicode, EntryPoint = "SHFileOperationW")]
        static extern int Run(ref Operation op);

        const uint Delete = 3;
        // Windows asks nothing itself, except when something is too big for the bin and would be gone for good
        const ushort Silent = 0x4, NoConfirmation = 0x10, AllowUndo = 0x40, NoErrorWindow = 0x400, WarnIfForGood = 0x4000;

        /// <summary>False when it is still there (a file in use, or the user said no).</summary>
        public static bool Send(string folder)
        {
            string path = Path.GetFullPath(folder).TrimEnd('\\', '/');
            // Windows takes a list of paths that ends with two zeros
            var list = System.Text.Encoding.Unicode.GetBytes(path + "\0\0");
            var memory = Marshal.AllocHGlobal(list.Length);
            try
            {
                Marshal.Copy(list, 0, memory, list.Length);
                var op = new Operation { what = Delete, from = memory, flags = Silent | NoConfirmation | AllowUndo | NoErrorWindow | WarnIfForGood };
                return Run(ref op) == 0 && !op.aborted && !Directory.Exists(path);
            }
            finally { Marshal.FreeHGlobal(memory); }
        }

        /// <summary>A file in there is open, here or in another program.</summary>
        public static bool InUse(string folder)
        {
            foreach (var f in Directory.GetFiles(folder, "*", SearchOption.AllDirectories))
                try { using (File.Open(f, FileMode.Open, FileAccess.Read, FileShare.None)) { } }
                catch (IOException) { return true; }
                catch (UnauthorizedAccessException) { return true; }
            return false;
        }
    }
}
