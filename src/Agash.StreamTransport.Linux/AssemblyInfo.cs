using System.Runtime.InteropServices;
using System.Runtime.Versioning;

// The C library is the system's, which the loader finds.
[assembly: DefaultDllImportSearchPaths(DllImportSearchPath.System32)]
[assembly: SupportedOSPlatform("linux")]
