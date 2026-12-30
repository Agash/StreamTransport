using Agash.StreamTransport.Media;
using FF = FFmpeg.Interop;

namespace StreamTransport.Cli;

/// <summary>
/// A recording's video, read into memory first so that the decoders are timed and not the disk.
/// </summary>
/// <param name="Codec">Its codec.</param>
/// <param name="Size">The picture's size.</param>
/// <param name="FramesPerSecond">Its frame rate.</param>
/// <param name="Units">Its access units.</param>
internal sealed record Recording(
    VideoCodecId Codec,
    VideoSize Size,
    double FramesPerSecond,
    IReadOnlyList<(byte[] Data, bool Keyframe)> Units
)
{
    /// <summary>Reads a file.</summary>
    /// <param name="file">The file: an elementary stream, or any container FFmpeg reads.</param>
    /// <returns>The recording.</returns>
    public static Recording Read(string file)
    {
        string? format = Path.GetExtension(file).ToUpperInvariant() switch
        {
            ".H264" or ".264" => "h264",
            ".H265" or ".265" or ".HEVC" => "hevc",
            ".OBU" => "obu",
            _ => null,
        };
        using var reader = FF.MediaReader.Open(file, format: format);
        FF.MediaStream video = reader.FindBestStream(FF.MediaType.Video)
            ?? throw new FormatException($"{file} has no video.");
        List<(byte[], bool)> units = [];
        foreach (FF.Packet packet in reader.ReadPackets())
        {
            if (packet.StreamIndex == video.Index)
            {
                units.Add((packet.Data.ToArray(), packet.IsKeyFrame));
            }
        }

        return new Recording(
            CodecOf(file, video.CodecId),
            new VideoSize(video.Width, video.Height),
            video.FrameRate.Numerator > 0 ? video.FrameRate.ToDouble() : 60,
            units
        );
    }

    /// <summary>An access unit as a transport hands it to a decoder.</summary>
    /// <param name="index">Which one.</param>
    /// <returns>The unit.</returns>
    public EncodedVideoFrame Unit(int index) =>
        new(
            Units[index].Data,
            Codec,
            Units[index].Keyframe,
            MediaTimestamp.Observed(new MediaTime((long)(index * 1e9 / FramesPerSecond)))
        );

    private static VideoCodecId CodecOf(string file, FF.CodecId id)
    {
        if (id == FF.CodecId.H264)
        {
            return VideoCodecId.H264;
        }

        if (id == FF.CodecId.Hevc)
        {
            return VideoCodecId.H265;
        }

        return id == FF.CodecId.Av1
            ? VideoCodecId.AV1
            : throw new FormatException($"{file} is {id}.");
    }
}
