# StreamTransport

[![NuGet](https://img.shields.io/nuget/v/Agash.StreamTransport.svg)](https://www.nuget.org/packages/Agash.StreamTransport)
[![CI](https://github.com/Agash/StreamTransport/actions/workflows/ci.yml/badge.svg)](https://github.com/Agash/StreamTransport/actions/workflows/ci.yml)
[![License: MIT](https://img.shields.io/badge/License-MIT-blue.svg)](LICENSE)

Peer-to-peer real-time media for .NET over WebRTC: video in H.264, H.265 or AV1 and Opus audio between
machines, on a first-party WebRTC stack (ICE, STUN, TURN, DTLS-SRTP, RTP/RTCP, SDP) built on the BCL and
NativeAOT-friendly.

```
source (camera, screen, Spout, Syphon, PipeWire) -> encoder -> WebRTC -> decoder -> sink
```

> ### Alpha
> The APIs are still changing. The core is exercised by tests on Windows, Linux and macOS; try it and file
> issues, and keep it out of production for now.

## What you get

- **Inputs and outputs** through one registry, `MediaDevices`: cameras (V4L2, Media Foundation,
  AVFoundation, and FFmpeg's devices as the fallback), shared application outputs (Spout, Syphon,
  PipeWire), audio devices (WASAPI, Core Audio, PipeWire), webcams and microphones out (v4l2loopback,
  PipeWire) and a test signal.
  Providers are registered in DI; a host adds its own (NDI, a game capture) the same way, and a device two
  providers reach is listed once and falls back to the next provider when the first cannot open it.

- **Sessions** with a peer over any signaling channel: `IMediaSessionFactory` makes an `IMediaSession` from
  sources to send and sinks to receive into. Rooms (`MediaPublisher`, `MediaSubscriber`) run sessions per
  peer over a relay.
- **Codecs as plug-ins**: encoders, decoders and video processors come from factories registered in DI,
  chosen by what they can do and by rank, with runtime fallback when a driver refuses. `Codecs.FFmpeg`
  brings H.264, H.265 and AV1 on every hardware API FFmpeg 9 has (Direct3D 12, NVENC, AMF, QSV, Vulkan
  Video, VA-API, VideoToolbox) and in software; `Codecs.Opus` brings Opus. A host adds its own codec by
  registering its factories and an RTP payload format.
- **Zero-copy frames**: sources push frames in GPU memory (Direct3D 12 and 11 textures, DMA-BUFs,
  IOSurfaces) or system memory, and the pipeline converts only where an encoder or sink cannot take them.
- **Real links**: SCReAM congestion control (RFC 8298, RFC 8888), a pacer, sequence-aware frame assembly,
  NACK/RTX and FlexFEC, Opus in-band FEC and concealment, IPv6-first candidates, TURN over UDP, TCP and
  TLS with a relay-only policy, and SRTP with AES-GCM (AES-CM for peers that offer no GCM profile) and replay protection.
  Rate control plans for the source's measured frame rate, and a receiver that falls behind resyncs at a
  keyframe instead of building latency.
- **Mobility**: a path that goes silent is left for a warm standby pair within seconds; a network change
  re-checks every pair while media keeps flowing; congestion control starts over on new addresses and
  keeps its state across NAT rebinding (RFC 9000 section 9.4).
- **Lip sync**: capture times come from the producer where it reports them (V4L2, Media Foundation,
  AVFoundation, PipeWire) and travel as abs-capture-time; synced playout holds audio and video in one
  adaptive buffer and releases them by capture time. `TestSignalAnalyzer` measures the A/V offset and
  end-to-end latency of a received test signal.
  What is measured and what is assumed past playout: audio sinks report their device latency (WASAPI
  stream latency, AVAudioEngine's presentation and output latency, PipeWire's graph delay), and the PipeWire video
  sink reports the graph's delay to its consumer. Spout and Syphon hand a texture to another application
  that decides when it shows, so they report nothing and count as zero, as do the display and any
  compositor. A host that knows that downstream delay (OBS's buffering, a capture card) sets
  `IMediaSession.AudioOutputOffset`.
- **Profiles**: `InteractiveP2P`, `ScreenShare`, `IrlContribution` and `AvatarTransparent` set codec
  preference, rate control, repair and playout in one choice. `AvatarTransparent` carries alpha as the
  H.265 alpha layer where both peers code it and side by side through any codec otherwise, packed and
  unpacked by compute shaders.

## Use it

```csharp
services.AddStreamTransport().AddStreamTransportWebRtc().AddFFmpegCodecs().AddOpusCodecs();

IMediaSessionFactory sessions = provider.GetRequiredService<IMediaSessionFactory>();
await using IMediaSession session = sessions.Create(
    signaling,                         // any ISignalingChannel
    MediaSessionRole.Offerer,
    new MediaEndpoints { VideoSource = camera, AudioSource = microphone },
    MediaSessionOptions.For(MediaProfile.InteractiveP2P)
);
await session.StartAsync();
await session.Connected;
```

Inputs and outputs come from `MediaDevices`, by spec (`provider:name`, a name, or a kind such as
`camera`):

```csharp
MediaDevices devices = provider.GetRequiredService<MediaDevices>();
using IVideoInput camera = await devices.OpenVideoInputAsync("camera", new VideoInputRequest { Size = new(1920, 1080) });
using IAudioInput microphone = await devices.OpenAudioInputAsync("default");
using IVideoOutput spout = await devices.CreateVideoOutputAsync("spout", "Guest");
```

Sources implement `IVideoSource`/`IAudioSource` and push frames; sinks implement `IVideoSink`/`IAudioSink`
and say what they accept. A provider (`IVideoInputProvider`, `IVideoOutputProvider` and the audio pair)
makes them reachable through `MediaDevices`; `VideoInput`, `VideoOutput`, `AudioInput` and `AudioOutput`
wrap any source or sink for one.

## Diagnostics

Logging goes through `ILogger` with source-generated messages and an event id per message; ids are
allocated per package (see `CONTRIBUTING.md`). Metrics and traces cost nothing until something listens.
With DI the meters come from the host's `IMeterFactory`. The macOS SDK turns metrics off in optimised apps; set
`<MetricsSupport>true</MetricsSupport>` in the app's project to keep them.

| Meter and activity source | Package |
|---|---|
| `Agash.StreamTransport` | sessions, streams, playout |
| `Agash.StreamTransport.Codecs.FFmpeg` | encoder opens and their reasons, codec probes |
| `Agash.StreamTransport.WebRtc` | connections, ICE paths, TURN, RTP, NACK and RTX |
| `Dtls.Core` | DTLS handshakes, retransmissions, dropped records |
| `Agash.StreamTransport.Signaling` | rooms and peers open, refused joins, messages routed and dropped |
| `Agash.StreamTransport.Stun` | binding requests answered, ignored or failed |

Instruments on `Agash.StreamTransport`, tagged with `streamtransport.codec` and, where it applies,
`streamtransport.implementation`, `streamtransport.session.role`, `streamtransport.outcome`,
`streamtransport.reason` or `streamtransport.direction`:

| Instrument | Unit | What |
|---|---|---|
| `streamtransport.sessions.active` | `{session}` | sessions created and not yet disposed |
| `streamtransport.session.connect.duration` | `s` | start to media flowing, or to failure |
| `streamtransport.video.frames.sent` | `{frame}` | encoded frames handed to the link |
| `streamtransport.video.frames.dropped` | `{frame}` | source frames not encoded (`encoder_busy`, `frame_rate_cap`, `no_path`) |
| `streamtransport.video.encode.duration` | `s` | one frame's encode, by encoder |
| `streamtransport.video.encoder.failures` | `{failure}` | encoders passed over before their first frame |
| `streamtransport.video.target_bitrate` | `bit/s` | the latest rate congestion control asked for |
| `streamtransport.video.frames.decoded` / `.failed` / `.skipped` | `{frame}` | received frames by fate |
| `streamtransport.video.decode.duration` | `s` | one frame's decode |
| `streamtransport.video.keyframe_requests` | `{request}` | sent to or received from the peer |
| `streamtransport.audio.frames.sent` / `.decoded` | `{frame}` | audio frames |
| `streamtransport.audio.frames.repaired` | `{frame}` | lost audio, `concealed` or `recovered` |
| `streamtransport.playout.delay` | `s` | synced playout depth per video frame |

The activity `streamtransport.session.connect` spans a session from `StartAsync` to media flowing,
with the role and the outcome.

## Packages

| Package | What it is |
|---|---|
| `Agash.StreamTransport` | Transport-agnostic sessions, streams, playout and sync, rooms, codec registry, `MediaDevices`, the test signal, DI. |
| `Agash.StreamTransport.Adaptation` | Transport-independent adaptation: the congestion-controller contract and the SCReAM controller, delivery tracking with a reordering window, pacing by traffic class, and the media-rate allocator that leaves room for retransmission and FEC. |
| `Agash.StreamTransport.Media` | Frames, storages, time, and the codec, processor, input, output, source and sink contracts. |
| `Agash.StreamTransport.Codecs.FFmpeg` | H.264, H.265 and AV1 encoders, decoders and a CPU processor on FFmpeg 9, FFmpeg capture devices, with natives. |
| `Agash.StreamTransport.Codecs.Opus` | Opus on libopus (LibOpus.Interop). |
| `Agash.StreamTransport.Windows` | Direct3D 12 processors, Media Foundation cameras, Spout, WASAPI. |
| `Agash.StreamTransport.MacOS` | Metal processors on IOSurfaces, AVFoundation cameras, Syphon, Core Audio. |
| `Agash.StreamTransport.Linux` | Vulkan processors on DMA-BUFs, V4L2 cameras and v4l2loopback output, PipeWire video and audio. |
| `Agash.StreamTransport.Abstractions` | The frame-level media transport contract (`IMediaTransport`), rooms and signaling. |
| `Agash.StreamTransport.WebRtc` | ICE, STUN, TURN, SRTP, RTP/RTCP with sender and receiver reports, SDP, RTP payload formats, `PeerConnection` (paces media, RTX and FEC through one budget), and the WebRTC media transport. |
| `Agash.StreamTransport.WebRtc.Abstractions` | ICE and DTLS roles, network change monitoring, transport health and loss statistics. |
| `Agash.StreamTransport.WebRtc.DependencyInjection` | `AddStreamTransportWebRtc()`: registers the WebRTC transport sessions run over. |
| `Agash.StreamTransport.Signaling` | Room router and a WebSocket signaling transport. |
| `Agash.StreamTransport.Stun` | STUN binding server and ICE server providers. |
| `Agash.StreamTransport.AspNetCore` | WHIP and WHEP endpoints (`MapWhip`, `MapWhep`) mapped onto an ASP.NET Core application's routing. |

## Build

Needs the .NET 11 SDK pinned in `global.json`; FFmpeg comes with the FFmpeg.Interop.Native packages.
`dotnet run eng/UseFFmpeg.cs -- <folder>` puts a local FFmpeg.Interop build in their place for the tests.

```bash
dotnet build StreamTransport.slnx -c Release
dotnet test  StreamTransport.slnx -c Release --filter "TestCategory!=Integration"
```

## Command line

`samples/StreamTransport.Cli` publishes and subscribes through a relay, and doubles as a test tool:

```bash
streamtransport list                                         # every input and output here
streamtransport publish --relay ws://host:8080/ws --room r --video camera --audio default
streamtransport publish ... --video test --audio test        # the measurement signal
streamtransport subscribe ... --measure                      # A/V offset and latency of it
streamtransport feed test v4l2:/dev/video42                  # a webcam showing the test signal
```

`--turn turns:host --turn-user u --turn-password p --ice-policy relay` sends only through TURN. `streamtransport bench` measures
the encoders and decoders of this machine.

## Relay

A self-hostable signaling relay with a STUN server is in `samples/StreamTransport.Relay`:

```bash
dotnet run --project samples/StreamTransport.Relay     # WebSocket :8080/ws, STUN :3478
```

## License

MIT. See [LICENSE](LICENSE).
