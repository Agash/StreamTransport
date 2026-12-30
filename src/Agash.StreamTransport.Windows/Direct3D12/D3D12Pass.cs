using Agash.StreamTransport.Windows.Native;

namespace Agash.StreamTransport.Windows.Direct3D12;

/// <summary>One run of a shader in an engine's next submission.</summary>
/// <param name="shaders">The shaders.</param>
/// <param name="commands">The commands being recorded.</param>
/// <param name="slot">The submission's slot of views.</param>
internal readonly ref struct D3D12Pass(D3D12Shaders shaders, D3D12Recording commands, int slot)
{
    /// <summary>Gets the commands being recorded.</summary>
    public D3D12Recording Commands { get; } = commands;

    /// <summary>Points an input of the shader at a texture.</summary>
    /// <param name="index">0 or 1, for t0 or t1.</param>
    /// <param name="texture">The texture; none reads zeros.</param>
    /// <param name="format">The format it is read in.</param>
    /// <param name="arraySlice">The array slice.</param>
    /// <param name="plane">The plane.</param>
    public void Read(
        int index,
        ComPtr<ID3D12Resource> texture,
        DXGI_FORMAT format,
        uint arraySlice = 0,
        uint plane = 0
    ) => shaders.Read(slot, index, texture, format, arraySlice, plane);

    /// <summary>Points an output of the shader at a texture.</summary>
    /// <param name="index">0 or 1, for u0 or u1.</param>
    /// <param name="texture">The texture; none drops what is written.</param>
    /// <param name="format">The format it is written in.</param>
    /// <param name="plane">The plane of a planar texture: 0 for NV12's luma, 1 for its chroma.</param>
    public void Write(
        int index,
        ComPtr<ID3D12Resource> texture,
        DXGI_FORMAT format,
        uint plane = 0
    ) => shaders.Write(slot, index, texture, format, plane);

    /// <summary>Runs the shader.</summary>
    /// <typeparam name="TConstants">Its constants, as its buffer at b0 lays them out.</typeparam>
    /// <param name="constants">The constants.</param>
    /// <param name="width">The threads across.</param>
    /// <param name="height">The threads down.</param>
    public void Run<TConstants>(TConstants constants, int width, int height)
        where TConstants : unmanaged => D3D12Shaders.Run(Commands, constants, width, height);
}
