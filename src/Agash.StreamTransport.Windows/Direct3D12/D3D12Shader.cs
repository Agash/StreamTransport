using System.Runtime.InteropServices;
using Agash.StreamTransport.Windows.Native;
using static Agash.StreamTransport.Windows.Native.D3D12_DESCRIPTOR_HEAP_TYPE;

namespace Agash.StreamTransport.Windows.Direct3D12;

/// <summary>The compute shaders an engine runs.</summary>
internal enum D3D12Shader
{
    /// <summary>RGB to NV12 planes, optionally packing alpha side by side.</summary>
    RgbToYuv,

    /// <summary>NV12 planes to RGB, optionally unpacking side-by-side alpha.</summary>
    YuvToRgb,
}
