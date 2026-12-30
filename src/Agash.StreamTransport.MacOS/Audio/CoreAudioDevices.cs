using System.Runtime.InteropServices;
using CoreFoundation;
using ObjCRuntime;

namespace Agash.StreamTransport.MacOS.Audio;

/// <summary>
/// The Core Audio hardware's output devices, read through the HAL's property API: each by its UID, which
/// stays the same across reboots, where the numeric device ID does not.
/// </summary>
internal static partial class CoreAudioDevices
{
    private const string CoreAudio = "/System/Library/Frameworks/CoreAudio.framework/CoreAudio";

    private const uint SystemObject = 1;
    private const uint ScopeGlobal = 0x676C6F62; // 'glob'
    private const uint ScopeOutput = 0x6F757470; // 'outp'
    private const uint ElementMain = 0;
    private const uint Devices = 0x64657623; // 'dev#'
    private const uint DefaultOutputDevice = 0x644F7574; // 'dOut'
    private const uint DeviceUid = 0x75696420; // 'uid '
    private const uint DeviceName = 0x6C6E616D; // 'lnam'
    private const uint Streams = 0x73746D23; // 'stm#'
    private const uint TranslateUidToDevice = 0x75696464; // 'uidd'

    /// <summary>The devices that play audio, the default one flagged.</summary>
    /// <returns>Each device's UID and name.</returns>
    public static List<(string Uid, string Name, bool IsDefault)> ListOutputs()
    {
        List<(string, string, bool)> outputs = [];
        _ = TryGetUInt32(SystemObject, DefaultOutputDevice, ScopeGlobal, out uint defaultDevice);

        PropertyAddress address = new(Devices, ScopeGlobal, ElementMain);
        uint[] ids = new uint[SizeOf(SystemObject, in address) / sizeof(uint)];
        if (ids.Length == 0 || !TryRead(SystemObject, in address, 0, ids, out int read))
        {
            return outputs;
        }

        foreach (uint id in ids.AsSpan(0, read))
        {
            if (!HasOutputStreams(id) || GetString(id, DeviceUid) is not { } uid)
            {
                continue;
            }

            string? name = GetString(id, DeviceName);
            outputs.Add((uid, string.IsNullOrWhiteSpace(name) ? uid : name, id == defaultDevice));
        }

        return outputs;
    }

    /// <summary>The device a UID names now, or null when it is not connected.</summary>
    /// <param name="uid">The device's UID.</param>
    /// <returns>Its device ID.</returns>
    public static uint? DeviceFor(string uid)
    {
        using CFString text = new(uid);
        PropertyAddress address = new(TranslateUidToDevice, ScopeGlobal, ElementMain);
        uint device = 0;
        return
            TryRead(SystemObject, in address, text.Handle, new Span<uint>(ref device), out _)
            && device != 0
            ? device
            : null;
    }

    private static bool HasOutputStreams(uint device) =>
        SizeOf(device, new PropertyAddress(Streams, ScopeOutput, ElementMain)) > 0;

    private static bool TryGetUInt32(uint target, uint selector, uint scope, out uint value)
    {
        value = 0;
        PropertyAddress address = new(selector, scope, ElementMain);
        return TryRead(target, in address, 0, new Span<uint>(ref value), out _);
    }

    private static string? GetString(uint device, uint selector)
    {
        nint text = 0;
        PropertyAddress address = new(selector, ScopeGlobal, ElementMain);
        if (!TryRead(device, in address, 0, new Span<nint>(ref text), out _) || text == 0)
        {
            return null;
        }

        // The HAL hands over a retained CFString; this takes ownership of it.
        using CFString owned = Runtime.GetINativeObject<CFString>(text, owns: true)!;
        return owned.ToString();
    }

    // The bytes a property takes; none when the object does not have it.
    private static uint SizeOf(uint target, in PropertyAddress address) =>
        // SAFETY: without a qualifier the call reads the address and writes the size.
        unsafe(AudioObjectGetPropertyDataSize(target, in address, 0, null, out uint size))
        == 0
            ? size
            : 0;

    // Reads a property's values, with a Core Foundation object as the qualifier when it takes one.
    private static bool TryRead<T>(
        uint target,
        in PropertyAddress address,
        nint qualifier,
        Span<T> values,
        out int read
    )
        where T : unmanaged
    {
        uint size = (uint)(values.Length * sizeof(T));
        fixed (T* data = values)
        {
            // SAFETY: the qualifier and the values are as long as the sizes given with them.
            int status =
                unsafe(
                AudioObjectGetPropertyData(
                    target,
                    in address,
                    qualifier == 0 ? 0 : (uint)sizeof(nint),
                    qualifier == 0 ? null : &qualifier,
                    ref size,
                    data
                )
            );
            read = status == 0 ? (int)size / sizeof(T) : 0;
            return status == 0;
        }
    }

    /// <safety>The qualifier is null, or as long as its size says.</safety>
    [LibraryImport(CoreAudio)]
    private static unsafe partial int AudioObjectGetPropertyDataSize(
        uint objectId,
        in PropertyAddress address,
        uint qualifierSize,
        void* qualifier,
        out uint dataSize
    );

    /// <safety>The qualifier is null or as long as its size says, and so is the data.</safety>
    [LibraryImport(CoreAudio)]
    private static unsafe partial int AudioObjectGetPropertyData(
        uint objectId,
        in PropertyAddress address,
        uint qualifierSize,
        void* qualifier,
        ref uint dataSize,
        void* data
    );

    [StructLayout(LayoutKind.Sequential)]
    private readonly struct PropertyAddress(uint selector, uint scope, uint element)
    {
        public readonly uint Selector = selector;
        public readonly uint Scope = scope;
        public readonly uint Element = element;
    }
}
