# Changelog

## Unreleased

### What to change

| Before | Now |
|---|---|
| Events as `Action<T>`: `StateChanged += state => …` | `EventHandler<T>`: `StateChanged += (_, state) => …` |
| `RtpReceived` with a header and a payload | one `ReceivedRtpPacket`; likewise `CircuitBreakerChange`, `ReceivedSenderReport` and `LocalSsrcChange` |
| A signaling transport that raises an event per message | `IDuplexSignalingTransport.ReceiveAsync`, an `IAsyncEnumerable` that ends with the connection |
| An own `ISignalingChannel` handing messages over by itself | `SignalingInbox` for the receiving half, or `DirectSignalingChannel` within one process |
| `new D3D11Image(…)`, `new IOSurfaceImage(…)` and the other images of raw handles | the same in an `unsafe` context: the caller vouches for the handle |
| ICE, SRTP, SDP and RTP internals that were public | internal; `PeerConnection` and its options are the API |
| `PipeWireVideoSourceOptions.StayWithTheSource` | `EndsWithTarget` |
| Command-line options that were not known were ignored | they are refused |

### Added

- `VideoFrameLease.TryPinPlane` holds a kept frame's memory at its address. Software encoders and uploads read frames of
  every camera where the driver put them.
- H.264, H.265 and AV1 encoders take opaque GPU pictures for the packed alpha layout, and the alpha is unpacked on the
  GPU on every system.
- Counters of the FEC repairs, and of the late video a keyframe replaced.
- `PeerConnection.RequestKeyframeAsync`, which tells whether the request was sent.
- `PeerConnection.ForgetMissing`, `DiscardQueuedVideo` and `VideoQueueDelay`.
- `PixelFormat.HasAlpha`, `PlaneLayout.Origin` and `VideoFrame.CopyVisibleTo`.
- `VideoConsumers` and `AudioConsumers` for sources that serve several consumers.
- The test signal can carry film grain (`test:grain`), and its measurement states when each peak happened.
- `AddStreamTransport` registers the system clock when the host has none.

### Changed

- Everything is built with C# 15's memory safety rules.
- A connection closes when its peer closes it, and stays closed.
- After an outage, video that would arrive too late is dropped and replaced by a keyframe.
- Packets are numbered when they leave, and lost ones are asked for only while they can still be played.
- Paced packets leave in bursts of at most 2 ms, which halves the processor time of sending.
- Loss lowers the rate at most once per round trip, and the circuit breaker averages over the same reports.
- Media relayed through TURN keeps its DSCP and ECN marks, and Windows sets the exact DSCP per packet.
- Encoders are kept at the target rate when it moves with every frame.
- Signaling messages are limited to 1 MiB, and a room nobody joins closes after an hour.
- The relay container ends when its TURN server does and runs without root.
- Audio rate conversion and the packing of alpha in memory are vectorised.

### Fixed

- WebRTC
  - An ICE restart offer had no BUNDLE group and dropped the video.
  - A restart was missed, and packets were given to the wrong media section, when the peer's first section is not the
    bundled one.
  - Trickled candidates named the wrong media section and could overtake their description.
  - Direction and end-of-candidates at session level were ignored.
  - Renewing the DTLS association twice before an answer lost the certificate in use.
  - A connection could be made, or come back, after it had been closed.
  - ECN marking stayed off for two minutes after a loss burst.
  - Repairs too large for a path whose MTU had shrunk used up the encoder's rate.
- Sessions and signaling
  - A session closed while connecting left its streams running.
  - Joining a room whose link closed before the welcome waited forever.
  - Peers that joined at the same moment could miss each other.
  - WHIP and WHEP sessions stayed open when starting them failed.
- Sources
  - A source that had ended with an error never started again.
  - The same consumer connected twice lost the wrong connection.
  - Disconnecting while a frame was delivered could wait for itself (V4L2, AVFoundation).
- Linux
  - Vulkan ignored the visible rectangle, and a lost GPU ended the process.
  - Kept V4L2 frames were unmapped when the camera closed.
  - Up to half of the GPU frames published to PipeWire were lost.
- macOS
  - H.265 with alpha was never encoded from GPU frames, and lost frames at low or falling rates.
  - Metal ignored the visible rectangle, and camera frames were stamped with the device's own clock.
  - The first list of Syphon servers was empty.
