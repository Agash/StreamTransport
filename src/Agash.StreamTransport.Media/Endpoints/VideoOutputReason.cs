namespace Agash.StreamTransport.Media;

/// <summary>Why a video output cannot be created as things are.</summary>
public enum VideoOutputReason
{
    /// <summary>Nothing stands in the way.</summary>
    None,

    /// <summary>The operating system is not one the provider works on.</summary>
    SystemNotSupported,

    /// <summary>A driver has to be installed.</summary>
    DriverNotInstalled,

    /// <summary>The driver is installed and has to be loaded.</summary>
    DriverNotLoaded,

    /// <summary>The driver is loaded and has no device.</summary>
    NoDevice,

    /// <summary>This user may not open the device.</summary>
    NoAccess,

    /// <summary>The device takes one writer, and another program or another output is writing to it.</summary>
    InUse,

    /// <summary>A service of the system the output is published through does not run or cannot be reached.</summary>
    ServiceUnavailable,

    /// <summary>The provider did not answer.</summary>
    NoAnswer,
}
