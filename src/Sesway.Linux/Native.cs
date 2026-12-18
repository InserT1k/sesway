using System.Runtime.InteropServices;

namespace Sesway.Linux;

internal static class Native
{
    // struct stat on x86_64 glibc (2.33+ exports stat); only the owner is read.
    [StructLayout(LayoutKind.Sequential)]
    public struct Status
    {
        public ulong Device, Inode;
        public ulong Links;
        public uint Mode, Owner, Group;
        public int Padding;
        public ulong Special;
        public long Size, BlockSize, Blocks;
        public long AccessSeconds, AccessNanoseconds, ModifySeconds, ModifyNanoseconds, ChangeSeconds, ChangeNanoseconds;
        public long Reserved1, Reserved2, Reserved3;
    }

    [DllImport("libc", SetLastError = true)]
    public static extern int stat(string path, out Status status);
}
