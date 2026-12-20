// BA: on .NET 8 (and NativeAOT) the OpenSSL 3 libraries are looked up at run time under the names the
// platform uses, so one build works with the official Windows build (libssl-3-x64.dll), the OpenSSL that
// ships with CPython (libssl-3.dll), Linux (libssl.so.3) and macOS (libssl.3.dylib).
// S7PLUS_OPENSSL_DIR = folder searched first. On .NET Framework the names fixed at build time are used.
using System;
using System.Collections.Generic;
using System.IO;
#if NET
using System.Reflection;
using System.Runtime.InteropServices;
#endif

namespace OpenSsl
{
    public static class Resolver
    {
        private static readonly object s_lock = new object();
        private static bool s_registered;

        /// <summary>Folder searched first for the OpenSSL libraries (null = environment S7PLUS_OPENSSL_DIR).</summary>
        public static string Directory;

        public static IEnumerable<string> Candidates(string libraryName)
        {
            bool ssl = libraryName.StartsWith("libssl", StringComparison.OrdinalIgnoreCase);
            string stem = ssl ? "libssl" : "libcrypto";
            var names = new List<string> { libraryName };
            foreach (string n in new[] { stem + "-3-x64.dll", stem + "-3.dll", stem + ".so.3", stem + ".3.dylib" })
            {
                if (!names.Contains(n)) names.Add(n);
            }
            var dirs = new List<string>();
            string dir = Directory ?? Environment.GetEnvironmentVariable("S7PLUS_OPENSSL_DIR");
            if (!string.IsNullOrEmpty(dir)) dirs.Add(dir);
            var result = new List<string>();
            foreach (string d in dirs)
            {
                foreach (string n in names) result.Add(Path.Combine(d, n));
            }
            result.AddRange(names);
            return result;
        }

        public static void Register()
        {
#if NET
            lock (s_lock)
            {
                if (s_registered) return;
                try
                {
                    NativeLibrary.SetDllImportResolver(typeof(Resolver).Assembly, Resolve);
                }
                catch (InvalidOperationException)
                {
                    // the application has set its own resolver for this assembly; it wins
                }
                s_registered = true;
            }
#endif
        }

#if NET
        private static IntPtr Resolve(string libraryName, Assembly assembly, DllImportSearchPath? searchPath)
        {
            if (!libraryName.StartsWith("libssl", StringComparison.OrdinalIgnoreCase)
                && !libraryName.StartsWith("libcrypto", StringComparison.OrdinalIgnoreCase))
            {
                return IntPtr.Zero;
            }
            foreach (string candidate in Candidates(libraryName))
            {
                if (NativeLibrary.TryLoad(candidate, out IntPtr handle)) return handle;
            }
            return IntPtr.Zero;
        }
#endif
    }
}
