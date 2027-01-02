using System.Collections.Immutable;
using Agash.StreamTransport.Media;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Logging.Abstractions;

namespace Agash.StreamTransport;

/// <summary>
/// Every input and output the registered providers offer: cameras, shared application outputs, audio
/// devices, and whatever a host adds (NDI, a game capture) by registering its own providers. Inputs are
/// named by spec, <c>provider:name</c> or just <c>name</c>. An input more than one provider reaches (a
/// camera through its native API and through FFmpeg) is listed once, by its best provider, and opening it
/// falls back to the next provider that has it when the first fails. Devices this process writes video to are
/// not listed as inputs.
/// </summary>
public sealed partial class MediaDevices
{
    private readonly ImmutableArray<IVideoInputProvider> _videoInputs;
    private readonly ImmutableArray<IAudioInputProvider> _audioInputs;
    private readonly ImmutableArray<IVideoOutputProvider> _videoOutputs;
    private readonly ImmutableArray<IAudioOutputProvider> _audioOutputs;
    private readonly Dictionary<IVideoInputProvider, DeviceListing<VideoInputInfo>> _videoListings;
    private readonly Dictionary<IAudioInputProvider, DeviceListing<AudioInputInfo>> _audioListings;
    private readonly Dictionary<
        IAudioOutputProvider,
        DeviceListing<AudioOutputInfo>
    > _outputListings;
    private readonly Dictionary<
        IVideoOutputProvider,
        DeviceListing<VideoOutputInfo>
    > _videoOutputListings;
    private readonly Dictionary<
        IVideoOutputProvider,
        DeviceListing<VideoOutputState>
    > _videoOutputStates;
    private readonly ILogger _logger;

    /// <summary>Initializes a new instance of the <see cref="MediaDevices"/> class: the devices of the given providers.</summary>
    /// <param name="videoInputs">Video input providers.</param>
    /// <param name="audioInputs">Audio input providers.</param>
    /// <param name="videoOutputs">Video output providers.</param>
    /// <param name="audioOutputs">Audio output providers.</param>
    /// <param name="logger">The logger.</param>
    /// <param name="timeProvider">The clock that limits how long a provider may take to list its devices.</param>
    public MediaDevices(
        IEnumerable<IVideoInputProvider> videoInputs,
        IEnumerable<IAudioInputProvider> audioInputs,
        IEnumerable<IVideoOutputProvider> videoOutputs,
        IEnumerable<IAudioOutputProvider> audioOutputs,
        ILogger<MediaDevices>? logger = null,
        TimeProvider? timeProvider = null
    )
    {
        ArgumentNullException.ThrowIfNull(videoInputs);
        ArgumentNullException.ThrowIfNull(audioInputs);
        ArgumentNullException.ThrowIfNull(videoOutputs);
        ArgumentNullException.ThrowIfNull(audioOutputs);
        _videoInputs = [.. videoInputs.OrderByDescending(static p => p.Rank)];
        _audioInputs = [.. audioInputs.OrderByDescending(static p => p.Rank)];
        _videoOutputs = [.. videoOutputs];
        _audioOutputs = [.. audioOutputs];
        _logger = logger ?? NullLogger<MediaDevices>.Instance;
        TimeProvider time = timeProvider ?? TimeProvider.System;
        _videoListings = _videoInputs.ToDictionary(
            static provider => provider,
            provider => new DeviceListing<VideoInputInfo>(provider.GetInputsAsync, time)
        );
        _audioListings = _audioInputs.ToDictionary(
            static provider => provider,
            provider => new DeviceListing<AudioInputInfo>(provider.GetInputsAsync, time)
        );
        _outputListings = _audioOutputs.ToDictionary(
            static provider => provider,
            provider => new DeviceListing<AudioOutputInfo>(provider.GetOutputsAsync, time)
        );
        _videoOutputListings = _videoOutputs.ToDictionary(
            static provider => provider,
            provider => new DeviceListing<VideoOutputInfo>(provider.GetOutputsAsync, time)
        );
        _videoOutputStates = _videoOutputs.ToDictionary(
            static provider => provider,
            provider => new DeviceListing<VideoOutputState>(
                async cancellationToken =>
                    [await provider.GetStateAsync(cancellationToken).ConfigureAwait(false)],
                time
            )
        );
    }

    /// <summary>Gets the names of the registered video output providers.</summary>
    public ImmutableArray<string> VideoOutputProviders =>
        [.. _videoOutputs.Select(static p => p.Name)];

    /// <summary>Gets the names of the registered audio output providers.</summary>
    public ImmutableArray<string> AudioOutputProviders =>
        [.. _audioOutputs.Select(static p => p.Name)];

    /// <summary>The video inputs present now, each by its best provider.</summary>
    /// <param name="cancellationToken">Cancels the enumeration.</param>
    /// <returns>The inputs.</returns>
    public async Task<ImmutableArray<VideoInputInfo>> GetVideoInputsAsync(
        CancellationToken cancellationToken = default
    )
    {
        List<VideoInputInfo> inputs = [];
        foreach (IVideoInputProvider provider in _videoInputs)
        {
            foreach (
                VideoInputInfo input in await EnumerateAsync(provider, cancellationToken)
                    .ConfigureAwait(false)
            )
            {
                if (!inputs.Exists(i => Same(i, input)))
                {
                    inputs.Add(input);
                }
            }
        }

        return [.. inputs];
    }

    /// <summary>Whether the named provider can create a video output now, and what is missing when it cannot.</summary>
    /// <param name="provider">The provider, one of <see cref="VideoOutputProviders"/>.</param>
    /// <param name="cancellationToken">Cancels the question.</param>
    /// <returns>The state; <see cref="VideoOutputReason.NoAnswer"/> when the provider failed or took too long.</returns>
    /// <exception cref="InvalidOperationException">No such provider is registered.</exception>
    public async Task<VideoOutputState> GetVideoOutputStateAsync(
        string provider,
        CancellationToken cancellationToken = default
    )
    {
        ArgumentNullException.ThrowIfNull(provider);
        IVideoOutputProvider asked = VideoOutput(provider);
        ImmutableArray<VideoOutputState> states = await ListAsync(
                asked.Name,
                _videoOutputStates[asked],
                cancellationToken
            )
            .ConfigureAwait(false);
        return states is [var state]
            ? state
            : VideoOutputState.NeedsSetup(VideoOutputReason.NoAnswer);
    }

    /// <summary>The devices the providers write video to, those in use or out of reach included.</summary>
    /// <param name="cancellationToken">Cancels the enumeration.</param>
    /// <returns>The devices.</returns>
    public async Task<ImmutableArray<VideoOutputInfo>> GetVideoOutputsAsync(
        CancellationToken cancellationToken = default
    )
    {
        List<VideoOutputInfo> outputs = [];
        foreach (IVideoOutputProvider provider in _videoOutputs)
        {
            outputs.AddRange(
                await ListAsync(provider.Name, _videoOutputListings[provider], cancellationToken)
                    .ConfigureAwait(false)
            );
        }

        return [.. outputs];
    }

    /// <summary>
    /// The audio output other applications see as a microphone of this name while it is open, from the first provider that
    /// can make one.
    /// </summary>
    /// <param name="name">The name the microphone gets.</param>
    /// <returns>The output, or null when no provider can.</returns>
    public AudioOutputInfo? GetMicrophone(string name)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(name);
        return _audioOutputs
            .Select(provider => provider.GetMicrophone(name))
            .FirstOrDefault(static microphone => microphone is not null);
    }

    /// <summary>The audio output devices every provider can play on now.</summary>
    /// <param name="cancellationToken">Cancels the enumeration.</param>
    /// <returns>The devices.</returns>
    public async Task<ImmutableArray<AudioOutputInfo>> GetAudioOutputsAsync(
        CancellationToken cancellationToken = default
    )
    {
        List<AudioOutputInfo> outputs = [];
        foreach (IAudioOutputProvider provider in _audioOutputs)
        {
            outputs.AddRange(
                await ListAsync(provider.Name, _outputListings[provider], cancellationToken)
                    .ConfigureAwait(false)
            );
        }

        return [.. outputs];
    }

    /// <summary>The audio inputs present now, each by its best provider.</summary>
    /// <param name="cancellationToken">Cancels the enumeration.</param>
    /// <returns>The inputs.</returns>
    public async Task<ImmutableArray<AudioInputInfo>> GetAudioInputsAsync(
        CancellationToken cancellationToken = default
    )
    {
        List<AudioInputInfo> inputs = [];
        foreach (IAudioInputProvider provider in _audioInputs)
        {
            foreach (
                AudioInputInfo input in await EnumerateAsync(provider, cancellationToken)
                    .ConfigureAwait(false)
            )
            {
                if (
                    !inputs.Exists(i =>
                        i.Provider != input.Provider && Same(i.Kind, i.Name, input.Kind, input.Name)
                    )
                )
                {
                    inputs.Add(input);
                }
            }
        }

        return [.. inputs];
    }

    /// <summary>
    /// Opens a video input by spec: <c>provider:name</c>, <c>provider</c> for its first input, <c>name</c>
    /// for the first input of that name, published name or id, or a kind (<c>camera</c>, <c>application</c>, ...) for the
    /// first input of it. An empty name part matches the provider's first input.
    /// </summary>
    /// <param name="spec">Which input.</param>
    /// <param name="request">What to capture; the input's best mode when null.</param>
    /// <param name="cancellationToken">Cancels opening.</param>
    /// <returns>The open input.</returns>
    /// <exception cref="InvalidOperationException">No provider has the input, or every one that has it failed.</exception>
    /// <exception cref="UnauthorizedAccessException">The user or the system does not let this application use it.</exception>
    public async Task<IVideoInput> OpenVideoInputAsync(
        string spec,
        VideoInputRequest? request = null,
        CancellationToken cancellationToken = default
    )
    {
        ArgumentNullException.ThrowIfNull(spec);
        request ??= new VideoInputRequest();
        (string? providerName, string? name) = Split(spec, _videoInputs.Select(static p => p.Name));
        MediaInputKind? kind = providerName is null ? Kind(name) : null;
        List<Exception> failures = [];
        VideoInputInfo? chosen = null;
        foreach (IVideoInputProvider provider in _videoInputs)
        {
            if (providerName is not null && !Is(provider.Name, providerName) && chosen is null)
            {
                continue;
            }

            ImmutableArray<VideoInputInfo> inputs = await EnumerateAsync(
                    provider,
                    cancellationToken
                )
                .ConfigureAwait(false);
            // ! A name was asked for when nothing was chosen before.
            VideoInputInfo? input = chosen is { } first
                // A fallback provider must have the same input.
                ? inputs.FirstOrDefault(i => Same(i, first))
                : inputs.FirstOrDefault(i =>
                    Matches(i.Id, i.Name, i.Kind, name, kind)
                    || (i.PublishedName is { } published && Is(published, name!))
                );
            if (input is null)
            {
                continue;
            }

            chosen ??= input;
            try
            {
                IVideoInput opened = await provider
                    .OpenAsync(input, request, cancellationToken)
                    .ConfigureAwait(false);
                LogOpened(
                    input.Name,
                    provider.Name,
                    opened.Mode?.ToString() ?? "the producer's format"
                );
                return opened;
            }
            catch (Exception exception) when (IsProviderFailure(exception))
            {
                LogOpenFailed(exception, input.Name, provider.Name);
                failures.Add(exception);
            }
        }

        throw chosen is null
            ? new InvalidOperationException($"There is no video input '{spec}'.")
            : new InvalidOperationException(
                $"No provider could open the video input '{spec}'.",
                new AggregateException(failures)
            );
    }

    /// <summary>Opens an audio input by spec, as <see cref="OpenVideoInputAsync"/> names video inputs.</summary>
    /// <param name="spec">Which input; <see langword="default"/> for the default microphone.</param>
    /// <param name="cancellationToken">Cancels opening.</param>
    /// <returns>The open input.</returns>
    /// <exception cref="InvalidOperationException">No provider has the input, or every one that has it failed.</exception>
    /// <exception cref="UnauthorizedAccessException">The user or the system does not let this application use it.</exception>
    public async Task<IAudioInput> OpenAudioInputAsync(
        string spec,
        CancellationToken cancellationToken = default
    )
    {
        ArgumentNullException.ThrowIfNull(spec);
        (string? providerName, string? name) = Split(spec, _audioInputs.Select(static p => p.Name));
        // A bare provider means its first input; no spec or "default" the default microphone.
        bool wantsDefault = name is null ? providerName is null : Is(name, "default");
        MediaInputKind? kind;
        if (wantsDefault)
        {
            kind = MediaInputKind.Microphone;
        }
        else
        {
            kind = providerName is null ? Kind(name) : null;
        }

        List<Exception> failures = [];
        AudioInputInfo? chosen = null;
        foreach (IAudioInputProvider provider in _audioInputs)
        {
            if (providerName is not null && !Is(provider.Name, providerName) && chosen is null)
            {
                continue;
            }

            ImmutableArray<AudioInputInfo> inputs = await EnumerateAsync(
                    provider,
                    cancellationToken
                )
                .ConfigureAwait(false);
            AudioInputInfo? input;
            if (chosen is { } first)
            {
                input = inputs.FirstOrDefault(i => Same(i.Kind, i.Name, first.Kind, first.Name));
            }
            else
            {
                input = wantsDefault
                    ? inputs.FirstOrDefault(i => i.Kind == kind && i.IsDefault)
                        ?? inputs.FirstOrDefault(i => i.Kind == kind)
                    : inputs.FirstOrDefault(i => Matches(i.Id, i.Name, i.Kind, name, kind));
            }

            if (input is null)
            {
                continue;
            }

            chosen ??= input;
            try
            {
                IAudioInput opened = await provider
                    .OpenAsync(input, cancellationToken)
                    .ConfigureAwait(false);
                LogOpened(input.Name, provider.Name, opened.Format.ToString());
                return opened;
            }
            catch (Exception exception) when (IsProviderFailure(exception))
            {
                LogOpenFailed(exception, input.Name, provider.Name);
                failures.Add(exception);
            }
        }

        throw chosen is null
            ? new InvalidOperationException($"There is no audio input '{spec}'.")
            : new InvalidOperationException(
                $"No provider could open the audio input '{spec}'.",
                new AggregateException(failures)
            );
    }

    /// <summary>Publishes a video output through the named provider.</summary>
    /// <param name="provider">The provider, such as <c>spout</c>; null for the first registered.</param>
    /// <param name="name">The name other software sees.</param>
    /// <param name="cancellationToken">Cancels creation.</param>
    /// <returns>The output.</returns>
    /// <exception cref="InvalidOperationException">No such provider is registered.</exception>
    public async Task<IVideoOutput> CreateVideoOutputAsync(
        string? provider,
        string name,
        CancellationToken cancellationToken = default
    )
    {
        return await VideoOutput(provider)
            .CreateAsync(name, cancellationToken)
            .ConfigureAwait(false);
    }

    /// <summary>Makes an audio output through the named provider.</summary>
    /// <param name="provider">The provider; null for the first registered.</param>
    /// <param name="name">The device or published name; null for the default device.</param>
    /// <param name="cancellationToken">Cancels creation.</param>
    /// <returns>The output.</returns>
    /// <exception cref="InvalidOperationException">No such provider is registered.</exception>
    public async Task<IAudioOutput> CreateAudioOutputAsync(
        string? provider,
        string? name = null,
        CancellationToken cancellationToken = default
    )
    {
        IAudioOutputProvider chosen = _audioOutputs.FirstOrDefault(p =>
            provider is null || Is(p.Name, provider)
        )
            ?? throw new InvalidOperationException(
                $"There is no audio output provider '{provider}'."
            );
        return await chosen.CreateAsync(name, cancellationToken).ConfigureAwait(false);
    }

    // provider:name, provider, or name; a leading part is a provider only when one is registered by it.
    private static (string? Provider, string? Name) Split(
        string spec,
        IEnumerable<string> providers
    )
    {
        int colon = spec.IndexOf(':', StringComparison.Ordinal);
        string head = colon < 0 ? spec : spec[..colon];
        if (providers.Any(p => Is(p, head)))
        {
            string? rest = colon < 0 ? null : spec[(colon + 1)..];
            return (head, string.IsNullOrEmpty(rest) ? null : rest);
        }

        return (null, spec);
    }

    private static MediaInputKind? Kind(string? name) =>
        Enum.TryParse(name, ignoreCase: true, out MediaInputKind kind) && !int.TryParse(name, out _)
            ? kind
            : null;

    private static bool Matches(
        string id,
        string inputName,
        MediaInputKind inputKind,
        string? name,
        MediaInputKind? kind
    ) =>
        name is null
        || (kind is { } k && inputKind == k)
        || string.Equals(id, name, StringComparison.Ordinal)
        || string.Equals(inputName, name, StringComparison.OrdinalIgnoreCase);

    // One device as two providers see it: by its hardware key when both have one, else by kind and name.
    private static bool Same(VideoInputInfo a, VideoInputInfo b) =>
        a.Provider != b.Provider
        && (
            a.DeviceKey is { } key && b.DeviceKey is { } other
                ? string.Equals(key, other, StringComparison.Ordinal)
                : Same(a.Kind, a.Name, b.Kind, b.Name)
        );

    private static bool Same(MediaInputKind a, string aName, MediaInputKind b, string bName) =>
        a == b && string.Equals(aName, bName, StringComparison.OrdinalIgnoreCase);

    private static bool Is(string a, string b) =>
        string.Equals(a, b, StringComparison.OrdinalIgnoreCase);

    private static bool IsOpenFailure(Exception exception) =>
        exception
            is IOException
                or InvalidOperationException
                or NotSupportedException
                or UnauthorizedAccessException
                or PlatformNotSupportedException
                or TimeoutException;

    // What the next provider may do better. A refusal by the user is theirs to change, and no provider goes around it.
    private static bool IsProviderFailure(Exception exception) =>
        IsOpenFailure(exception) && exception is not UnauthorizedAccessException;

    private static bool IsEnumerationFailure(Exception exception) =>
        IsOpenFailure(exception)
        || exception is DllNotFoundException or EntryPointNotFoundException;

    private IVideoOutputProvider VideoOutput(string? provider) =>
        _videoOutputs.FirstOrDefault(p => provider is null || Is(p.Name, provider))
        ?? throw new InvalidOperationException($"There is no video output provider '{provider}'.");

    // Without the devices this process writes to, whose picture would come back as its own source.
    private async Task<ImmutableArray<VideoInputInfo>> EnumerateAsync(
        IVideoInputProvider provider,
        CancellationToken cancellationToken
    )
    {
        ImmutableArray<VideoInputInfo> inputs = await ListAsync(
                provider.Name,
                _videoListings[provider],
                cancellationToken
            )
            .ConfigureAwait(false);
        return inputs.RemoveAll(static input => WrittenDevices.Contains(input.DeviceKey));
    }

    private Task<ImmutableArray<AudioInputInfo>> EnumerateAsync(
        IAudioInputProvider provider,
        CancellationToken cancellationToken
    ) => ListAsync(provider.Name, _audioListings[provider], cancellationToken);

    // A provider that fails or hangs lists nothing, and the others' devices still show.
    private async Task<ImmutableArray<T>> ListAsync<T>(
        string provider,
        DeviceListing<T> listing,
        CancellationToken cancellationToken
    )
    {
        try
        {
            return await listing.ListAsync(cancellationToken).ConfigureAwait(false);
        }
        catch (Exception exception) when (IsEnumerationFailure(exception))
        {
            LogEnumerationFailed(exception, provider);
            return [];
        }
    }

    [LoggerMessage(2900, LogLevel.Information, "Opened {Input} through {Provider}: {Mode}.")]
    private partial void LogOpened(string input, string provider, string mode);

    [LoggerMessage(
        2901,
        LogLevel.Warning,
        "{Provider} could not open {Input}; trying the next provider that has it."
    )]
    private partial void LogOpenFailed(Exception exception, string input, string provider);

    [LoggerMessage(2902, LogLevel.Warning, "{Provider} could not list its devices.")]
    private partial void LogEnumerationFailed(Exception exception, string provider);
}
