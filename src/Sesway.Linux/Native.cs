using System.Runtime.InteropServices;

namespace Sesway.Linux;

internal static class Native
{
    // struct statx has the same layout on every Linux architecture (glibc 2.28+), unlike struct stat.
    // Only the owner is read; the rest of the 256-byte buffer is left alone.
    [StructLayout(LayoutKind.Sequential, Size = 256)]
    public struct Status
    {
        public uint Mask, BlockSize;
        public ulong Attributes;
        public uint Links, Owner, Group;
    }

    private const int CurrentDirectory = -100;
    public const uint OwnerField = 0x8;

    [DllImport("libc", SetLastError = true)]
    private static extern int statx(int directory, string path, int flags, uint mask, out Status status);

    // The owner of the file (after symbolic links, like stat and File.GetUnixFileMode), or uint.MaxValue when unknown.
    public static uint Owner(string path) =>
        statx(CurrentDirectory,path,0,OwnerField,out var status) == 0 && (status.Mask & OwnerField) != 0 ? status.Owner : uint.MaxValue;
}
