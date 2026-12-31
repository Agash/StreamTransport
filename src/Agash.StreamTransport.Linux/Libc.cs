#pragma warning disable IDE0380 // The modifier makes the callers vouch for what they pass (see the safety notes); the rule only looks at the body. TODO(dotnet/roslyn#85842): not needed from Roslyn 5.13 on.
using System.Runtime.InteropServices;

namespace Agash.StreamTransport.Linux;

// The C library calls the Linux devices go through: descriptors, ioctl, memory maps, poll and eventfd.
internal static partial class Libc
{
    public const int EIntr = 4;
    public const short PollIn = 1;
    public const short PollOut = 4;

    /// <safety>The path is passed as a string that ends, and only read.</safety>
    [LibraryImport(
        "libc",
        EntryPoint = "open",
        SetLastError = true,
        StringMarshalling = StringMarshalling.Utf8
    )]
    public static safe partial int Open(string path, int flags);

    /// <safety>Takes numbers: a descriptor that is not open is an error the call returns.</safety>
    [LibraryImport("libc", EntryPoint = "close", SetLastError = true)]
    public static safe partial int Close(int fd);

    /// <safety>Takes numbers: a descriptor that is not open is an error the call returns.</safety>
    [LibraryImport("libc", EntryPoint = "dup", SetLastError = true)]
    public static safe partial int Dup(int fd);

    /// <safety>The argument is the one the request takes, and of its size.</safety>
    [LibraryImport("libc", EntryPoint = "ioctl", SetLastError = true)]
    public static unsafe partial int Ioctl(int fd, nuint request, void* argument);

    /// <safety>An address, when one is given, is of a mapping that may be replaced.</safety>
    [LibraryImport("libc", EntryPoint = "mmap", SetLastError = true)]
    public static unsafe partial nint Mmap(
        nint address,
        nuint length,
        int protection,
        int flags,
        int fd,
        long offset
    );

    /// <safety>The mapping is the caller's, and nothing reads it any more.</safety>
    [LibraryImport("libc", EntryPoint = "munmap", SetLastError = true)]
    public static unsafe partial int Munmap(nint address, nuint length);

    /// <safety>The descriptors are as many as stated.</safety>
    [LibraryImport("libc", EntryPoint = "poll", SetLastError = true)]
    public static unsafe partial int Poll(PollFd* fds, nuint count, int timeout);

    /// <safety>Takes numbers and returns a new descriptor.</safety>
    [LibraryImport("libc", EntryPoint = "eventfd", SetLastError = true)]
    public static safe partial int EventFd(uint initial, int flags);

    /// <safety>The buffer has room for the bytes stated.</safety>
    [LibraryImport("libc", EntryPoint = "read", SetLastError = true)]
    public static unsafe partial nint Read(int fd, void* buffer, nuint count);

    /// <safety>The buffer holds the bytes stated.</safety>
    [LibraryImport("libc", EntryPoint = "write", SetLastError = true)]
    public static unsafe partial nint Write(int fd, void* buffer, nuint count);

    // struct pollfd (poll(2)).
    [StructLayout(LayoutKind.Sequential)]
    public struct PollFd
    {
        public int Fd;
        public short Events;
        public short ReturnedEvents;
    }
}
