namespace Agash.StreamTransport;

/// <summary>
/// The receiving half of an <see cref="ISignalingChannel"/>, for its implementations: delivers what arrives to the one
/// connected receiver, in order and one at a time, and keeps what arrives before there is one. The remote offer often
/// comes before the media session is set up, since a publisher offers the moment a subscriber joins.
/// </summary>
public sealed class SignalingInbox
{
    // More than a peer gathers; the rest come from a peer that misbehaves.
    private const int MostWaiting = 128;

    private readonly Lock _gate = new();
    private readonly Queue<Delivery> _waiting = new();
    private bool _descriptionWaits;
    private ISignalingReceiver? _receiver;
    private Task _last = Task.CompletedTask;

    private delegate ValueTask Delivery(
        ISignalingReceiver receiver,
        CancellationToken cancellationToken
    );

    /// <summary>Connects the receiver and hands it what arrived before it.</summary>
    /// <param name="receiver">The receiver.</param>
    /// <param name="cancellationToken">Cancels handing over what arrived before.</param>
    /// <returns>The connection; disposing it disconnects the receiver.</returns>
    /// <exception cref="InvalidOperationException">Another receiver is connected.</exception>
    public async ValueTask<IDisposable> ConnectAsync(
        ISignalingReceiver receiver,
        CancellationToken cancellationToken = default
    )
    {
        ArgumentNullException.ThrowIfNull(receiver);
        Task handedOver;
        lock (_gate)
        {
            if (_receiver is not null)
            {
                throw new InvalidOperationException("The channel already has a receiver.");
            }

            _receiver = receiver;
            Delivery[] waiting = [.. _waiting];
            _waiting.Clear();
            _descriptionWaits = false;
            handedOver = InTurnAsync(receiver, waiting, cancellationToken);
        }

        Connection connection = new(this, receiver);
        try
        {
            await handedOver.ConfigureAwait(false);
            return connection;
        }
        catch
        {
            connection.Dispose();
            throw;
        }
    }

    /// <summary>Delivers a session description, or keeps it until a receiver connects.</summary>
    /// <param name="description">The description that arrived.</param>
    /// <param name="cancellationToken">Cancels handling it.</param>
    /// <returns>A task that completes when the receiver handled it.</returns>
    public ValueTask DeliverAsync(
        SessionDescription description,
        CancellationToken cancellationToken = default
    ) =>
        DeliverAsync(
            (receiver, token) => receiver.OnDescriptionAsync(description, token),
            isDescription: true,
            cancellationToken
        );

    /// <summary>Delivers an ICE candidate, or keeps it until a receiver connects.</summary>
    /// <param name="candidate">The candidate that arrived.</param>
    /// <param name="cancellationToken">Cancels handling it.</param>
    /// <returns>A task that completes when the receiver handled it.</returns>
    public ValueTask DeliverAsync(
        IceCandidateInit candidate,
        CancellationToken cancellationToken = default
    ) =>
        DeliverAsync(
            (receiver, token) => receiver.OnCandidateAsync(candidate, token),
            isDescription: false,
            cancellationToken
        );

    private ValueTask DeliverAsync(
        Delivery delivery,
        bool isDescription,
        CancellationToken cancellationToken
    )
    {
        lock (_gate)
        {
            if (_receiver is { } receiver)
            {
                return new ValueTask(InTurnAsync(receiver, [delivery], cancellationToken));
            }

            // A second description starts the negotiation over, with candidates of its own. Those that came before
            // the first are kept: a peer that does not wait for its description to be sent means that one.
            if (isDescription)
            {
                if (_descriptionWaits)
                {
                    _waiting.Clear();
                }

                _descriptionWaits = true;
            }

            if (_waiting.Count < MostWaiting)
            {
                _waiting.Enqueue(delivery);
            }

            return ValueTask.CompletedTask;
        }
    }

    // Under _gate: after everything delivered before.
    private Task InTurnAsync(
        ISignalingReceiver receiver,
        Delivery[] deliveries,
        CancellationToken cancellationToken
    )
    {
        return _last = RunAsync(_last);

        async Task RunAsync(Task previous)
        {
            // Yields, so the receiver runs outside the lock; what failed before reached its own sender.
            await previous.ConfigureAwait(
                ConfigureAwaitOptions.ForceYielding | ConfigureAwaitOptions.SuppressThrowing
            );
            foreach (Delivery delivery in deliveries)
            {
                if (!ReferenceEquals(Volatile.Read(ref _receiver), receiver))
                {
                    return;
                }

                await delivery(receiver, cancellationToken).ConfigureAwait(false);
            }
        }
    }

    private sealed class Connection(SignalingInbox inbox, ISignalingReceiver receiver) : IDisposable
    {
        public void Dispose()
        {
            lock (inbox._gate)
            {
                if (ReferenceEquals(inbox._receiver, receiver))
                {
                    inbox._receiver = null;
                }
            }
        }
    }
}
