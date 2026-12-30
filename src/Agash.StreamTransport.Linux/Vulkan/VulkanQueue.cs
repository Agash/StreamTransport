using System.Collections.Concurrent;
using Agash.StreamTransport.Media;
using Vortice.Vulkan;

namespace Agash.StreamTransport.Linux.Vulkan;

/// <summary>
/// An engine's compute queue. Recording is serialised, and nothing waits for the GPU: each batch signals the
/// queue's timeline, which is exported as a DRM syncobj so frames carry the point their pictures are ready at.
/// What a batch held is let go by a completion thread once its point is reached.
/// </summary>
internal sealed class VulkanQueue
{
    // Command buffers in flight at most; a batch beyond them waits for the oldest.
    private const int MaxInFlight = 8;

    private readonly VulkanEngine _engine;
    private readonly VkDeviceApi _api;
    private readonly VkQueue _queue;
    private readonly VkCommandPool _commandPool;
    private readonly VkSemaphore _timeline;
    private readonly List<BatchSlot> _slots = [];
    private readonly BlockingCollection<(ulong Value, BatchRelease Release)> _pending = [];
    private readonly Lock _gate = new();
    private ulong _submitted;
    private volatile bool _lost;

    // The batch being recorded; read and written only by the thread holding the gate.
    private BatchSlot? _recording;

    /// <summary>Initializes a new instance of the <see cref="VulkanQueue"/> class: the queue of a new device.</summary>
    /// <param name="engine">The engine.</param>
    public VulkanQueue(VulkanEngine engine)
    {
        _engine = engine;
        _api = engine.Api;
        _api.vkGetDeviceQueue(engine.Gpu.QueueFamily, 0, out _queue);
        _api.vkCreateCommandPool(
                VkCommandPoolCreateFlags.ResetCommandBuffer,
                engine.Gpu.QueueFamily,
                out _commandPool
            )
            .CheckResult();
        _timeline = VulkanSemaphores.CreateTimeline(_api, out int syncobj);
        TimelineSyncobj = syncobj;
        Thread completion = new(LetGoOfFinished)
        {
            IsBackground = true,
            Name = $"Vulkan completion {engine.Identity}",
        };
        completion.Start();
    }

    /// <summary>Gets the queue's timeline as a DRM syncobj, which frames' sync points are on.</summary>
    public int TimelineSyncobj { get; }

    /// <summary>Gets a value indicating whether the GPU was lost (a reset, a driver update): nothing runs on this device any more.</summary>
    public bool IsLost => _lost;

    /// <summary>Gets the batch being recorded; only for the thread that began it.</summary>
    /// <exception cref="InvalidOperationException">The batch has ended.</exception>
    public BatchSlot Recording =>
        _recording ?? throw new InvalidOperationException("The batch has ended.");

    /// <summary>The sync point a frame written by a batch is ready at.</summary>
    /// <param name="value">What submitting the batch returned.</param>
    /// <returns>The sync point.</returns>
    public DrmSyncTimeline Ready(ulong value) => new(TimelineSyncobj, value, -1, 0);

    /// <summary>Blocks until the GPU reaches a value: for a reader on the CPU.</summary>
    /// <param name="value">The value; one already reached returns at once.</param>
    /// <exception cref="VkException">The GPU was lost.</exception>
    public void Wait(ulong value) => Observe(WaitFor(value)).CheckResult();

    /// <summary>
    /// Starts one batch of GPU work. The batch holds the queue until it is submitted or disposed.
    /// </summary>
    /// <returns>The batch.</returns>
    public VulkanBatch Begin()
    {
        _gate.Enter();
        try
        {
            BatchSlot slot = FreeSlot();
            _api.vkResetCommandBuffer(slot.Commands, VkCommandBufferResetFlags.None).CheckResult();
            _api.vkBeginCommandBuffer(slot.Commands, VkCommandBufferUsageFlags.OneTimeSubmit)
                .CheckResult();
            _recording = slot;
            return new VulkanBatch(_engine);
        }
        catch
        {
            _gate.Exit();
            throw;
        }
    }

    /// <summary>
    /// Starts one batch that lets go of something once it has run, or once it ends without running.
    /// </summary>
    /// <param name="held">What the batch reads or writes; let go of too when no batch can start.</param>
    /// <returns>The batch.</returns>
    public VulkanBatch BeginWith(IDisposable held)
    {
        VulkanBatch batch;
        try
        {
            batch = Begin();
        }
        catch
        {
            held.Dispose();
            throw;
        }

        batch.Then(held);
        return batch;
    }

    /// <summary>Runs the batch being recorded without waiting for it, and ends it.</summary>
    /// <returns>The timeline value the batch signals when it has run.</returns>
    public ulong Submit()
    {
        BatchSlot slot = Recording;
        try
        {
            Observe(_api.vkEndCommandBuffer(slot.Commands)).CheckResult();
            Observe(Execute(slot, _submitted + 1)).CheckResult();
            slot.Value = ++_submitted;

            // Semaphores imported for this batch are destroyed once it has run, like what it holds.
            slot.ReleaseSemaphores();
            foreach (BatchRelease release in slot.Releases)
            {
                _pending.Add((slot.Value, release));
            }

            slot.Releases.Clear();
            _recording = null;
            _gate.Exit();
            return slot.Value;
        }
        catch
        {
            Abandon();
            throw;
        }
    }

    /// <summary>Ends a batch that was not submitted, letting go of what it held; nothing once it has ended.</summary>
    public void Abandon()
    {
        if (!_gate.IsHeldByCurrentThread || _recording is not { } slot)
        {
            return;
        }

        _recording = null;
        try
        {
            slot.ReleaseSemaphores();
            foreach (BatchRelease release in slot.Releases)
            {
                release.Run(_api);
            }
        }
        finally
        {
            slot.Releases.Clear();
            _gate.Exit();
        }
    }

    // A command buffer the GPU is done with, a new one while fewer than the cap are in flight, or the oldest once
    // it completes. Called holding the gate.
    private BatchSlot FreeSlot()
    {
        ulong completed = Completed();
        BatchSlot? oldest = null;
        foreach (BatchSlot slot in _slots)
        {
            if (slot.Value <= completed)
            {
                return slot;
            }

            if (oldest is null || slot.Value < oldest.Value)
            {
                oldest = slot;
            }
        }

        if (oldest is not null && _slots.Count == MaxInFlight)
        {
            Wait(oldest.Value);
            return oldest;
        }

        BatchSlot added = new(AllocateCommands());
        _slots.Add(added);
        return added;
    }

    // Lets go of what batches held, in the order the GPU reaches them; a dedicated thread blocked in the driver,
    // the Vulkan counterpart of Metal's completion handlers. On a lost GPU nothing runs any more, so everything is
    // let go of at once.
    private void LetGoOfFinished()
    {
        ulong reached = 0;
        foreach ((ulong value, BatchRelease release) in _pending.GetConsumingEnumerable())
        {
            if (value > reached)
            {
                _ = Observe(WaitFor(value));
                reached = value;
            }

            release.Run(_api);
        }
    }

    private VkResult Observe(VkResult result)
    {
        if (result == VkResult.ErrorDeviceLost)
        {
            _lost = true;
        }

        return result;
    }

    // Submits a batch: waits on what it named, then signals the queue's timeline and the points it was asked to
    // signal on others'.
    private VkResult Execute(BatchSlot slot, ulong value)
    {
        int waits = slot.Waits.Count;
        int signals = slot.Signals.Count + 1;
        Span<VkSemaphore> semaphores = stackalloc VkSemaphore[waits + signals];
        Span<ulong> values = stackalloc ulong[waits + signals];
        Span<VkPipelineStageFlags> stages = stackalloc VkPipelineStageFlags[waits + 1];
        stages.Fill(VkPipelineStageFlags.AllCommands);
        for (int i = 0; i < waits; i++)
        {
            (semaphores[i], values[i]) = slot.Waits[i];
        }

        (semaphores[waits], values[waits]) = (_timeline, value);
        for (int i = 1; i < signals; i++)
        {
            (semaphores[waits + i], values[waits + i]) = slot.Signals[i - 1];
        }

        // SAFETY: the waits come first in both lists and the signals after them, each as many as stated; the lists
        // are pinned and the structures are locals, and all outlive the call.
        unsafe
        {
            fixed (VkSemaphore* semaphore = semaphores)
            fixed (ulong* point = values)
            fixed (VkPipelineStageFlags* stage = stages)
            {
                VkCommandBuffer commands = slot.Commands;
                VkTimelineSemaphoreSubmitInfo points = new()
                {
                    waitSemaphoreValueCount = (uint)waits,
                    pWaitSemaphoreValues = point,
                    signalSemaphoreValueCount = (uint)signals,
                    pSignalSemaphoreValues = point + waits,
                };
                VkSubmitInfo submit = new()
                {
                    pNext = &points,
                    waitSemaphoreCount = (uint)waits,
                    pWaitSemaphores = semaphore,
                    pWaitDstStageMask = stage,
                    commandBufferCount = 1,
                    pCommandBuffers = &commands,
                    signalSemaphoreCount = (uint)signals,
                    pSignalSemaphores = semaphore + waits,
                };
                return _api.vkQueueSubmit(_queue, 1, &submit, VkFence.Null);
            }
        }
    }

    // The value the GPU has reached.
    private ulong Completed()
    {
        // SAFETY: the value is a local that outlives the call.
        unsafe
        {
            ulong value;
            Observe(_api.vkGetSemaphoreCounterValue(_timeline, &value)).CheckResult();
            return value;
        }
    }

    private VkResult WaitFor(ulong value)
    {
        // SAFETY: the semaphore and the value are locals that outlive the call.
        unsafe
        {
            VkSemaphore timeline = _timeline;
            VkSemaphoreWaitInfo info = new()
            {
                semaphoreCount = 1,
                pSemaphores = &timeline,
                pValues = &value,
            };
            return _api.vkWaitSemaphores(&info, ulong.MaxValue);
        }
    }

    private VkCommandBuffer AllocateCommands()
    {
        // SAFETY: one command buffer is asked for, into a local that outlives the call.
        unsafe
        {
            VkCommandBufferAllocateInfo info = new()
            {
                commandPool = _commandPool,
                level = VkCommandBufferLevel.Primary,
                commandBufferCount = 1,
            };
            VkCommandBuffer commands;
            _api.vkAllocateCommandBuffers(&info, &commands).CheckResult();
            return commands;
        }
    }
}
