using System.Runtime.CompilerServices;
using System.Runtime.InteropServices;
using Agash.StreamTransport.Media;
using FF = FFmpeg.Interop;

namespace Agash.StreamTransport.Codecs.FFmpeg.Tests;

internal static class Natives
{
    // An FFmpeg build eng/fetch-ffmpeg.ps1 put under native/ffmpeg/<rid>, in place of the packaged one. Set when the
    // assembly loads, before discovery: test rows are made from the backends FFmpeg has, which loads it.
    [ModuleInitializer]
    public static void Load()
    {
        string? directory = AppContext.BaseDirectory;
        while (
            directory is not null && !File.Exists(Path.Combine(directory, "StreamTransport.slnx"))
        )
        {
            directory = Path.GetDirectoryName(directory);
        }

        string natives = Path.Combine(
            directory ?? throw new InvalidOperationException("The repository root was not found."),
            "native",
            "ffmpeg",
            RuntimeInformation.RuntimeIdentifier
        );
        if (Directory.Exists(natives))
        {
            FF.FFmpegLibraries.SearchDirectory = natives;
        }
    }
}
