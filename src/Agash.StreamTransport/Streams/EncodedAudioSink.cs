using Agash.StreamTransport.Media;

namespace Agash.StreamTransport.Streams;

/// <summary>Takes an encoded audio packet for the transport; the packet is borrowed for the call.</summary>
/// <param name="frame">The packet.</param>
internal delegate void EncodedAudioSink(in EncodedAudioFrame frame);
