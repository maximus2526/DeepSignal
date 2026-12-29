using System;
using System.Diagnostics;
using System.IO;

namespace DeepSignalLauncher
{
    /// <summary>Lets the test build (build.ps1 -Test) pretend that a disk is full. In the normal build all of this is empty.</summary>
    internal static class TestHooks
    {
#if TEST
        public static string ShownFolder;                                  // pictures for the public show no folder of this computer
        public static long? FreeSpace;
        public static long WriteLimit = long.MaxValue;
#endif
        [Conditional("TEST")]
        public static void BeforeWrite(int count)
        {
#if TEST
            if ((WriteLimit -= count) < 0) throw new IOException("test: the disk is full", unchecked((int)0x80070070));
#endif
        }
    }
}
