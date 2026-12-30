// Small pieces of modern .NET that .NET Framework 4.8 (the one included in Windows) does not have.
global using ElevedBench.Core;
using System.ComponentModel;
using System.IO;
using System.Runtime.InteropServices;
using System.Security.Cryptography;

namespace System.Runtime.CompilerServices
{
    internal static class IsExternalInit;
}

namespace System
{
    internal readonly struct Index(int value, bool fromEnd = false)
    {
        public int GetOffset(int length) => fromEnd ? length - value : value;
        public static implicit operator Index(int value) => new(value);
    }

    internal readonly struct Range(Index start, Index end)
    {
        public Index Start => start;
        public Index End => end;
    }
}

namespace ElevedBench.Core
{
    internal static class Compat
    {
        extension(Math)
        {
            public static double Clamp(double v, double min, double max) => v < min ? min : v > max ? max : v;
        }

        extension(double)
        {
            public static bool IsFinite(double v) => !double.IsNaN(v) && !double.IsInfinity(v);
        }

        extension(Convert)
        {
            public static string ToHexString(byte[] bytes) => BitConverter.ToString(bytes).Replace("-", "");
        }

        extension(SHA1)
        {
            public static byte[] HashData(byte[] bytes) { using SHA1 sha = SHA1.Create(); return sha.ComputeHash(bytes); }
        }

        extension(File)
        {
            /// <summary>Atomic replace, as File.Move(from, to, true).</summary>
            public static void Move(string from, string to, bool overwrite)
            {
                const int replace = 1, copyAllowed = 2;
                if (MoveFileExW(from, to, copyAllowed | (overwrite ? replace : 0))) return;
                var error = new Win32Exception();
                throw error.NativeErrorCode == 5 ? new UnauthorizedAccessException(error.Message) : new IOException(error.Message);
            }
        }

        public static TValue? GetValueOrDefault<TKey, TValue>(this Dictionary<TKey, TValue> map, TKey key) => map.TryGetValue(key, out TValue v) ? v : default;

        public static bool TryAdd<TKey, TValue>(this Dictionary<TKey, TValue> map, TKey key, TValue value)
        {
            if (map.ContainsKey(key)) return false;
            map.Add(key, value);
            return true;
        }

        [DllImport("kernel32.dll", CharSet = CharSet.Unicode, SetLastError = true)] private static extern bool MoveFileExW(string from, string to, int flags);
    }
}
