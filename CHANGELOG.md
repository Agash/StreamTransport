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
| An own `IVideoOutputProvider` | it also answers `GetStateAsync`; `VideoOutputState.Ready` when nothing can be missing |
| A camera the user has not allowed fails to open with `InvalidOperationException`, after every provider was tried | `UnauthorizedAccessException`, and no other provider is tried |
| A v4l2loopback output that cannot be opened throws `IOException` or `InvalidOperationException` | `VideoOutputUnavailableException` with a reason; it derives from `InvalidOperationException` |

### Added

- Windows asks for cameras per application. Cameras the user has not allowed yet are listed without their modes, listing
  never causes the question, and opening one does. The default microphone fails to open when the user refused microphones.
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
- `NetworkPathInfo.Addresses`, and a network change for each address that comes or goes.
- `streamtransport --restart-after` restarts ICE after a time.
- `CircuitBreaker.ResumableAt`.
- `MediaDevices.GetVideoOutputStateAsync` tells whether an output can be made and, with a `VideoOutputReason`, what is
  missing. `GetVideoOutputsAsync` lists the devices outputs write to, with the state of each.
- `MediaDevices.GetMicrophone` gives the audio output other applications see as a microphone. On Linux it is a PipeWire
  source; `PipeWireAudioOptions.Microphone` makes one directly.
- `VideoConstraints.Canvas` for a sink that shows one size whatever it is sent.
- `WrittenDevices`: devices the process writes video to are not listed as inputs.

### Changed

- Everything is built with C# 15's memory safety rules.
- A connection closes when its peer closes it, and stays closed.
- After an outage, video that would arrive too late is dropped and replaced by a keyframe.
- Without a path nothing is encoded or sent and the session is `Disconnected`. A keyframe starts the next path.
- The order of `LocalAddressPreferences` is the order of preference: the connection takes the first entry that works and
  comes back to it. Before, it only chose which addresses were used.
- A path that goes silent or turns slow is left for another that works.
- Every path has its own circuit breaker, so losses on one modem do not stop the stream on the next.
- `ScreamOptions.ReduceJitter` is off by default. It held links whose delay varies, as most cellular ones do, at a
  fraction of their capacity.
- Packets are numbered when they leave, and lost ones are asked for only while they can still be played.
- Paced packets leave in bursts of at most 2 ms, which halves the processor time of sending.
- Loss lowers the rate at most once per round trip, and the circuit breaker averages over the same reports.
- Every link of the host that may be used and reaches a TURN server gets a relay there, over UDP, TCP and TLS. The
  system's own choice goes first. Before, only that one had a relay, also when it was not among the allowed links.
- Media relayed through TURN keeps its DSCP and ECN marks, and Windows sets the exact DSCP per packet.
- Encoders are kept at the target rate when it moves with every frame.
- Signaling messages are limited to 1 MiB, and a room nobody joins closes after an hour.
- The relay container ends when its TURN server does and runs without root.
- Audio rate conversion and the packing of alpha in memory are vectorised.

### Fixed

- A v4l2loopback webcam keeps one size, 1920x1080 or what a reader settled on, and shows other pictures in the middle of
  it. Before, a picture that changed its size during a call was written in a size the readers did not expect.
- A camera driver that hangs no longer holds up the list of devices. `MediaDevices` gives each provider ten seconds and
  lists what the others have.
- WebRTC
  - Wall times in sender reports and capture times were off by the pause of a busy machine as a connection started.
  - On macOS, IPv6 from the address of a second link was lost.
  - An ICE restart offer had no BUNDLE group and dropped the video.
  - A restart was missed, and packets were given to the wrong media section, when the peer's first section is not the
    bundled one.
  - Trickled candidates named the wrong media section and could overtake their description.
  - Direction and end-of-candidates at session level were ignored.
  - A new IPv6 address could be missed on every system, so a stream whose only address changed never came back.
  - On Linux everything left through the default route's interface, whichever address it was sent from.
  - Video that had waited out an outage could be shown seconds late.
  - After a switch to another network, video already packed for the old one was thrown away when its packets were larger
    than the new path had confirmed, so the picture stood still until the next keyframe.
  - A packet dropped from the send queue left a note of its timing behind, and 65,536 packets later two bytes of
    another packet were overwritten: a picture the viewer could not decode, long after the network trouble.
  - A decoder that skipped damaged frames went unnoticed, so the picture stood still until the next regular keyframe.
    Now a keyframe is asked for after three frames, and at once for a picture decoded with errors.
  - A keyframe was asked for when a lost packet was not repaired within 100 ms, however long the round trip: on a
    mobile link most repairs came too late to prevent it. The wait follows the round trip.
  - After a move to another path, repairs went over the slow one that media had just left.
  - Transport-wide feedback left out a lost packet that came first in its report, so a sender could miss most of the
    loss.
  - An FEC group could take longer to fill than the agreed repair window, and then no repair was ever sent.
  - The first frame after a pause without a path could be one that needs an earlier frame.
  - A stream whose only address went, as when a modem dials in again, never came back when signaling had the same
    address.
  - A relay was kept after the address it was allocated from had gone.
  - One slow first answer on a new path set the start rate and the pace of repairs.
  - After a gap, packets from before it were repaired, and one late frame raised the playout delay to its maximum.
  - Renewing the DTLS association twice before an answer lost the certificate in use.
  - A connection could be made, or come back, after it had been closed.
  - ECN marking stayed off for two minutes after a loss burst.
  - Repairs too large for a path whose MTU had shrunk used up the encoder's rate.
- Sessions and signaling
  - A session closed while connecting left its streams running.
  - Joining a room whose link closed before the welcome waited forever.
  - Peers that joined at the same moment could miss each other.
  - WHIP and WHEP sessions stayed open when starting them failed.
- Test signal
  - A flash drawn late by a busy source counted as an offset between audio and video.
  - The first click was never counted.
  - A generator made on a busy machine could stamp every picture with a wrong wall time.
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
