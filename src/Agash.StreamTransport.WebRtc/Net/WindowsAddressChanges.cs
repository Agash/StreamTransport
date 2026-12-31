#pragma warning disable IDE0380 // The modifier makes the callers vouch for what they pass (see the safety notes); the rule only looks at the body. TODO(dotnet/roslyn#85842): not needed from Roslyn 5.13 on.
using System.ComponentModel;
using System.Runtime.CompilerServices;
using System.Runtime.InteropServices;
using System.Runtime.Versioning;
using System.Threading.Channels;

namespace Agash.StreamTransport.WebRtc.Net;

/// <summary>Windows' announcements that an interface or an address came, went or became usable (netioapi.h).</summary>
[SupportedOSPlatform("windows")]
internal sealed partial class WindowsAddressChanges : IDisposable
{
    // SAFETY: the context of the callbacks is a handle on this object, freed only after both notifications have been
    // cancelled, and cancelling waits for the callbacks that run.
    private const ushort AnyFamily = 0; // AF_UNSPEC

    // One change waiting stands for any number: they are all answered by reading the addresses once.
    private readonly Channel<bool> _pending = Channel.CreateBounded<bool>(
        new BoundedChannelOptions(1)
        {
            FullMode = BoundedChannelFullMode.DropWrite,
            SingleReader = true,
        }
    );

    private readonly GCHandle<WindowsAddressChanges> _self;
    private readonly nint _addresses;
    private readonly nint _interfaces;
    private int _disposed;

    /// <summary>Initializes a new instance of the <see cref="WindowsAddressChanges"/> class: it listens until it is disposed.</summary>
    /// <param name="changed">Called after each change, one call at a time.</param>
    /// <exception cref="Win32Exception">The system refuses.</exception>
    public WindowsAddressChanges(Action changed)
    {
        _self = unsafe(new GCHandle<WindowsAddressChanges>(this));
        try
        {
            unsafe
            {
                nint context = GCHandle<WindowsAddressChanges>.ToIntPtr(_self);
                Check(NotifyAddresses(AnyFamily, &OnChange, context, initial: 0, out _addresses));
                Check(NotifyInterfaces(AnyFamily, &OnChange, context, initial: 0, out _interfaces));
            }
        }
        catch
        {
            Dispose();
            throw;
        }

        _ = AnswerAsync(changed);
    }

    /// <inheritdoc/>
    public void Dispose()
    {
        if (Interlocked.Exchange(ref _disposed, 1) != 0)
        {
            return;
        }

        foreach (nint notification in (ReadOnlySpan<nint>)[_addresses, _interfaces])
        {
            if (notification != 0)
            {
                _ = Cancel(notification);
            }
        }

        _self.Dispose();
        _pending.Writer.Complete();
    }

    private static void Check(int error)
    {
        if (error != 0)
        {
            throw new Win32Exception(error);
        }
    }

    /// <summary>Notes the change. Cancelling waits for this to return, and whoever cancels may hold a lock that the answer needs.</summary>
    /// <safety><paramref name="context"/> is the handle given with the callback.</safety>
    [UnmanagedCallersOnly(CallConvs = [typeof(CallConvStdcall)])]
    private static unsafe void OnChange(nint context, void* row, int kind) =>
        unsafe(GCHandle<WindowsAddressChanges>.FromIntPtr(context)).Target._pending.Writer.TryWrite(
            item: true
        );

    /// <safety><paramref name="context"/> stays valid until the notification is cancelled.</safety>
    [LibraryImport("iphlpapi.dll", EntryPoint = "NotifyUnicastIpAddressChange")]
    private static unsafe partial int NotifyAddresses(
        ushort family,
        delegate* unmanaged[Stdcall]<nint, void*, int, void> callback,
        nint context,
        byte initial,
        out nint notification
    );

    /// <safety><paramref name="context"/> stays valid until the notification is cancelled.</safety>
    [LibraryImport("iphlpapi.dll", EntryPoint = "NotifyIpInterfaceChange")]
    private static unsafe partial int NotifyInterfaces(
        ushort family,
        delegate* unmanaged[Stdcall]<nint, void*, int, void> callback,
        nint context,
        byte initial,
        out nint notification
    );

    /// <safety>Callers pass a notification they registered, once; it waits for a callback that is running.</safety>
    [LibraryImport("iphlpapi.dll", EntryPoint = "CancelMibChangeNotify2")]
    private static safe partial int Cancel(nint notification);

    private async Task AnswerAsync(Action changed)
    {
        await foreach (bool _ in _pending.Reader.ReadAllAsync().ConfigureAwait(false))
        {
            changed();
        }
    }
}
