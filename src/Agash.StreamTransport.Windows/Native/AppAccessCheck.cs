using System.Runtime.InteropServices;

namespace Agash.StreamTransport.Windows.Native;

/// <summary>Reads what Windows lets this application use, without asking the user.</summary>
/// <remarks>
/// <c>Windows.Security.Authorization.AppCapabilityAccess.AppCapability</c>, called through its vtable: the package
/// targets no Windows SDK projection.
/// </remarks>
internal static partial class AppAccessCheck
{
    private const string AppCapability =
        "Windows.Security.Authorization.AppCapabilityAccess.AppCapability";

    // IAppCapabilityStatics.Create and IAppCapability.CheckAccess, after the six methods of IInspectable.
    private const int Create = 8;
    private const int CheckAccess = 9;

    private static readonly Guid _statics = new(
        0x7c353e2a,
        0x46ee,
        0x44e5,
        0xaf,
        0x3d,
        0x6a,
        0xd3,
        0xfc,
        0x49,
        0xbd,
        0x22
    );

    /// <summary>Gets a value indicating whether the user has yet to let this application use cameras.</summary>
    public static bool CamerasAwaitTheUser => AwaitsTheUser("webcam");

    /// <summary>Gets what Windows lets this application do with microphones.</summary>
    public static AppAccess Microphone => Of("microphone");

    private static bool AwaitsTheUser(string capability) =>
        Of(capability) is AppAccess.DeniedBySystem or AppAccess.DeniedByUser or AppAccess.NotAsked;

    private static AppAccess Of(string capability)
    {
        using ComPtr<IInspectable> statics = Statics();
        WindowsCreateString(capability, (uint)capability.Length, out nint name).ThrowIfFailed();

        // SAFETY: the string is freed after its last use, the object comes with a reference, and the slots are those
        // of the interfaces' declarations.
        unsafe
        {
            try
            {
                nint access;
                new HResult(
                    ((delegate* unmanaged<nint, nint, nint*, int>)Slot(statics, Create))(
                        statics.Address,
                        name,
                        &access
                    )
                ).ThrowIfFailed();
                using ComPtr<IInspectable> held = new(access);
                int status;
                new HResult(
                    ((delegate* unmanaged<nint, int*, int>)Slot(held, CheckAccess))(
                        held.Address,
                        &status
                    )
                ).ThrowIfFailed();
                return (AppAccess)status;
            }
            finally
            {
                _ = WindowsDeleteString(name);
            }
        }
    }

    private static ComPtr<IInspectable> Statics()
    {
        WindowsCreateString(AppCapability, (uint)AppCapability.Length, out nint name)
            .ThrowIfFailed();

        // SAFETY: the string is freed after its last use, and the object comes with a reference.
        unsafe
        {
            try
            {
                Guid id = _statics;
                RoGetActivationFactory(name, &id, out nint statics).ThrowIfFailed();
                return new ComPtr<IInspectable>(statics);
            }
            finally
            {
                _ = WindowsDeleteString(name);
            }
        }
    }

    // A method of an object, by its place in the interface.
    private static void* Slot(ComPtr<IInspectable> held, int method) =>
        // SAFETY: the object is alive, and its first field is its table of methods.
        unsafe(held.Object.Methods[method]);

    [LibraryImport("combase.dll", StringMarshalling = StringMarshalling.Utf16)]
    private static safe partial HResult WindowsCreateString(
        string text,
        uint length,
        out nint made
    );

    // TODO(dotnet/roslyn#85842): the rule only looks at the body.
#pragma warning disable IDE0380 // The modifier makes the callers vouch for what they pass.
    /// <safety>The text is one WindowsCreateString made, and is not used again.</safety>
    [LibraryImport("combase.dll")]
    private static unsafe partial HResult WindowsDeleteString(nint text);

    /// <safety>The class name is a live string, and the id is read during the call.</safety>
    [LibraryImport("combase.dll")]
    private static unsafe partial HResult RoGetActivationFactory(
        nint className,
        Guid* id,
        out nint factory
    );
#pragma warning restore IDE0380

    // Any WinRT object.
    [StructLayout(LayoutKind.Sequential)]
    private readonly struct IInspectable
    {
        public readonly void** Methods;
    }
}
