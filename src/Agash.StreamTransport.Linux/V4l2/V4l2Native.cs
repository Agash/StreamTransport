using System.Runtime.CompilerServices;
using System.Runtime.InteropServices;
using System.Text;

namespace Agash.StreamTransport.Linux.V4l2;

// The V4L2 uAPI (linux/videodev2.h) as the 64-bit kernel lays it out. Every field that shares its bytes with another
// is a plain number or pointer, of which any bits are a value.
internal static class V4l2Native
{
    public const uint BufTypeVideoCapture = 1;
    public const uint BufTypeVideoCaptureMplane = 9;
    public const uint BufTypeVideoOutput = 2;
    public const uint MemoryMmap = 1;

    public const uint CapVideoCapture = 0x0000_0001;
    public const uint CapVideoCaptureMplane = 0x0000_1000;
    public const uint CapVideoOutput = 0x0000_0002;
    public const uint CapStreaming = 0x0400_0000;
    public const uint CapDeviceCaps = 0x8000_0000;

    public const uint FieldNone = 1;

    public const uint FmtFlagCompressed = 0x1;
    public const uint FrmSizeDiscrete = 1;
    public const uint FrmIvalDiscrete = 1;

    public const uint BufFlagTimestampMask = 0xE000;
    public const uint BufFlagTimestampMonotonic = 0x2000;
    public const uint BufFlagError = 0x0040;

    public const int ORdWr = 2;
    public const int ONonBlock = 0x800;
    public const int OCloExec = 0x80000;
    public const int ProtRead = 1;
    public const int MapShared = 1;
    public const int EAgain = 11;
    public const int EInvalid = 22;

    // VIDEO_MAX_PLANES.
    public const int MaxPlanes = 8;

    public static readonly nuint QueryCap = Ior(0, sizeof(Capability));
    public static readonly nuint EnumFmt = Iowr(2, sizeof(FmtDesc));
    public static readonly nuint GetFmt = Iowr(4, sizeof(Format));
    public static readonly nuint SetFmt = Iowr(5, sizeof(Format));
    public static readonly nuint ReqBufs = Iowr(8, sizeof(RequestBuffers));
    public static readonly nuint QueryBuf = Iowr(9, sizeof(V4l2Buffer));
    public static readonly nuint QBuf = Iowr(15, sizeof(V4l2Buffer));
    public static readonly nuint ExpBuf = Iowr(16, sizeof(ExportBuffer));
    public static readonly nuint DqBuf = Iowr(17, sizeof(V4l2Buffer));
    public static readonly nuint StreamOn = Iow(18, sizeof(int));
    public static readonly nuint StreamOff = Iow(19, sizeof(int));
    public static readonly nuint GetParm = Iowr(21, sizeof(StreamParm));
    public static readonly nuint SetParm = Iowr(22, sizeof(StreamParm));
    public static readonly nuint EnumFrameSizes = Iowr(74, sizeof(FrmSizeEnum));
    public static readonly nuint EnumFrameIntervals = Iowr(75, sizeof(FrmIvalEnum));

    // The layouts the kernel expects, checked by the tests.
    internal static ReadOnlySpan<(string Name, int Size, int Expected)> Layouts =>
        new (string, int, int)[]
        {
            (nameof(Capability), Unsafe.SizeOf<Capability>(), 104),
            (nameof(FmtDesc), Unsafe.SizeOf<FmtDesc>(), 64),
            (nameof(PixFormat), Unsafe.SizeOf<PixFormat>(), 48),
            (nameof(PixFormatMplane), Unsafe.SizeOf<PixFormatMplane>(), 192),
            (nameof(Format), Unsafe.SizeOf<Format>(), 208),
            (nameof(RequestBuffers), Unsafe.SizeOf<RequestBuffers>(), 20),
            (nameof(Plane), Unsafe.SizeOf<Plane>(), 64),
            (nameof(V4l2Buffer), Unsafe.SizeOf<V4l2Buffer>(), 88),
            (nameof(ExportBuffer), Unsafe.SizeOf<ExportBuffer>(), 64),
            (nameof(StreamParm), Unsafe.SizeOf<StreamParm>(), 204),
            (nameof(FrmSizeEnum), Unsafe.SizeOf<FrmSizeEnum>(), 44),
            (nameof(FrmIvalEnum), Unsafe.SizeOf<FrmIvalEnum>(), 52),
        };

    public static uint FourCc(string code) =>
        (uint)(code[0] | (code[1] << 8) | (code[2] << 16) | (code[3] << 24));

    public static string FourCcName(uint code) => string.Create(4, code, static (span, c) =>
        {
            for (int i = 0; i < 4; i++)
            {
                span[i] = (char)((c >> (8 * i)) & 0xFF);
            }
        });

    // A char array of the kernel: UTF-8, ended by a zero when it is shorter than the array.
    public static string Text(ReadOnlySpan<byte> bytes)
    {
        int end = bytes.IndexOf((byte)0);
        return Encoding.UTF8.GetString(end < 0 ? bytes : bytes[..end]);
    }

    // An ioctl that retries when a signal interrupts it.
    public static int Control<T>(int fd, nuint request, ref T argument)
        where T : unmanaged
    {
        int result;
        fixed (T* pointer = &argument)
        {
            do
            {
                // SAFETY: the argument is pinned, and each request here is made for the size of its structure.
                result = unsafe(Libc.Ioctl(fd, request, pointer));
            } while (result < 0 && Marshal.GetLastPInvokeError() == Libc.EIntr);
        }

        return result;
    }

    private static nuint Ior(uint nr, int size) => Ioc(2, nr, size);

    private static nuint Iow(uint nr, int size) => Ioc(1, nr, size);

    private static nuint Iowr(uint nr, int size) => Ioc(3, nr, size);

    private static nuint Ioc(uint direction, uint nr, int size) =>
        (direction << 30) | ((uint)size << 16) | ((uint)'V' << 8) | nr;

    [StructLayout(LayoutKind.Sequential)]
    public struct Capability
    {
        public InlineArray16<byte> Driver;
        public CardName Card;
        public Bytes32 BusInfo;
        public uint Version;
        public uint Capabilities;
        public uint DeviceCaps;
        public InlineArray3<uint> Reserved;

        public readonly uint Effective =>
            (Capabilities & CapDeviceCaps) != 0 ? DeviceCaps : Capabilities;
    }

    [InlineArray(32)]
    public struct Bytes32
    {
        private byte _first;
    }

    // char card[32].
    [InlineArray(32)]
    public struct CardName
    {
        private byte _first;

        public override readonly string ToString() => Text(this);
    }

    [StructLayout(LayoutKind.Sequential)]
    public struct FmtDesc
    {
        public uint Index;
        public uint Type;
        public uint Flags;
        public Bytes32 Description;
        public uint PixelFormat;
        public uint MbusCode;
        public InlineArray3<uint> Reserved;
    }

    [StructLayout(LayoutKind.Sequential)]
    public struct PixFormat
    {
        public uint Width;
        public uint Height;
        public uint PixelFormat;
        public uint Field;
        public uint BytesPerLine;
        public uint SizeImage;
        public uint Colorspace;
        public uint Private;
        public uint Flags;
        public uint YcbcrEncoding;
        public uint Quantization;
        public uint TransferFunction;
    }

    [StructLayout(LayoutKind.Sequential, Pack = 1)]
    public struct PlanePixFormat
    {
        public safe uint SizeImage;
        public safe uint BytesPerLine;
        public safe InlineArray6<ushort> Reserved;
    }

    [InlineArray(MaxPlanes)]
    public struct PlanePixFormats
    {
        private PlanePixFormat _first;
    }

    [StructLayout(LayoutKind.Sequential, Pack = 1)]
    public struct PixFormatMplane
    {
        public safe uint Width;
        public safe uint Height;
        public safe uint PixelFormat;
        public safe uint Field;
        public safe uint Colorspace;
        public safe PlanePixFormats Planes;
        public safe byte PlaneCount;
        public safe byte Flags;
        public safe byte YcbcrEncoding;
        public safe byte Quantization;
        public safe byte TransferFunction;
        public safe InlineArray7<byte> Reserved;
    }

    [StructLayout(LayoutKind.Explicit, Size = 208)]
    public struct Format
    {
        [FieldOffset(0)]
        public safe uint Type;

        [FieldOffset(8)]
        public safe PixFormat Pix;

        [FieldOffset(8)]
        public safe PixFormatMplane PixMp;
    }

    [StructLayout(LayoutKind.Sequential)]
    public struct RequestBuffers
    {
        public uint Count;
        public uint Type;
        public uint Memory;
        public uint Capabilities;
        public byte Flags;
        public InlineArray3<byte> Reserved;
    }

    [StructLayout(LayoutKind.Explicit, Size = 64)]
    public struct Plane
    {
        [FieldOffset(0)]
        public safe uint BytesUsed;

        [FieldOffset(4)]
        public safe uint Length;

        [FieldOffset(8)]
        public safe uint MemOffset;

        [FieldOffset(16)]
        public safe uint DataOffset;
    }

    [StructLayout(LayoutKind.Explicit, Size = 88)]
    public struct V4l2Buffer
    {
        [FieldOffset(0)]
        public safe uint Index;

        [FieldOffset(4)]
        public safe uint Type;

        [FieldOffset(8)]
        public safe uint BytesUsed;

        [FieldOffset(12)]
        public safe uint Flags;

        [FieldOffset(16)]
        public safe uint Field;

        [FieldOffset(24)]
        public safe long TimestampSeconds;

        [FieldOffset(32)]
        public safe long TimestampMicroseconds;

        [FieldOffset(56)]
        public safe uint Sequence;

        [FieldOffset(60)]
        public safe uint Memory;

        [FieldOffset(64)]
        public safe uint Offset;

        [FieldOffset(64)]
        public safe Plane* Planes;

        [FieldOffset(72)]
        public safe uint Length;
    }

    [StructLayout(LayoutKind.Sequential)]
    public struct ExportBuffer
    {
        public uint Type;
        public uint Index;
        public uint Plane;
        public uint Flags;
        public int Fd;
        public InlineArray11<uint> Reserved;
    }

    [StructLayout(LayoutKind.Explicit, Size = 204)]
    public struct StreamParm
    {
        [FieldOffset(0)]
        public safe uint Type;

        [FieldOffset(4)]
        public safe uint Capability;

        [FieldOffset(8)]
        public safe uint CaptureMode;

        [FieldOffset(12)]
        public safe uint TimePerFrameNumerator;

        [FieldOffset(16)]
        public safe uint TimePerFrameDenominator;
    }

    [StructLayout(LayoutKind.Explicit, Size = 44)]
    public struct FrmSizeEnum
    {
        [FieldOffset(0)]
        public safe uint Index;

        [FieldOffset(4)]
        public safe uint PixelFormat;

        [FieldOffset(8)]
        public safe uint Type;

        [FieldOffset(12)]
        public safe uint Width;

        [FieldOffset(16)]
        public safe uint Height;

        // Stepwise: min width at 12, max width 16, step width 20, min height 24, max height 28, step 32.
        [FieldOffset(16)]
        public safe uint MaxWidth;

        [FieldOffset(28)]
        public safe uint MaxHeight;
    }

    [StructLayout(LayoutKind.Explicit, Size = 52)]
    public struct FrmIvalEnum
    {
        [FieldOffset(0)]
        public safe uint Index;

        [FieldOffset(4)]
        public safe uint PixelFormat;

        [FieldOffset(8)]
        public safe uint Width;

        [FieldOffset(12)]
        public safe uint Height;

        [FieldOffset(16)]
        public safe uint Type;

        [FieldOffset(20)]
        public safe uint Numerator;

        [FieldOffset(24)]
        public safe uint Denominator;
    }
}
