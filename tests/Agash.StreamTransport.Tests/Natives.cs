using System.Collections.Immutable;
using System.Diagnostics.Metrics;
using System.Runtime.CompilerServices;
using System.Runtime.InteropServices;
using Agash.StreamTransport.Codecs.FFmpeg;
using Agash.StreamTransport.Codecs.Opus;
using Agash.StreamTransport.Media;
using Agash.StreamTransport.WebRtc.Transport;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;
using FF = FFmpeg.Interop;

namespace Agash.StreamTransport.Tests;

internal static class Natives
{
    // An FFmpeg build eng/fetch-ffmpeg.ps1 put under native/ffmpeg/<rid>, in place of the packaged one, set when the
    // assembly loads: before anything, discovery included, can load FFmpeg from elsewhere.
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
