using System.Collections.Concurrent;

namespace Agash.StreamTransport.Media;

/// <summary>
/// The devices this process writes video to, such as a webcam it feeds. Every provider of inputs lists such a device as any
/// other camera, and a picture that came back as its own source would feed itself, so they are not offered as inputs.
/// </summary>
/// <remarks>It holds for the whole process, as the devices do: whoever opens one and whoever lists inputs need not know each other.</remarks>
public static class WrittenDevices
{
    private static readonly ConcurrentDictionary<string, int> _writers = new(
        StringComparer.Ordinal
    );

    /// <summary>Notes a device for as long as it is written to.</summary>
    /// <param name="deviceKey">The device, as inputs name it in <see cref="VideoInputInfo.DeviceKey"/>.</param>
    /// <returns>A handle that ends the note when disposed.</returns>
    public static IDisposable Add(string deviceKey)
    {
        ArgumentException.ThrowIfNullOrEmpty(deviceKey);
        _ = _writers.AddOrUpdate(deviceKey, 1, static (_, writers) => writers + 1);
        return new Writer(deviceKey);
    }

    /// <summary>Whether this process writes to a device.</summary>
    /// <param name="deviceKey">The device; null for an input without one.</param>
    /// <returns>Whether it does.</returns>
    public static bool Contains(string? deviceKey) =>
        deviceKey is not null && _writers.ContainsKey(deviceKey);

    private sealed class Writer(string deviceKey) : IDisposable
    {
        private string? _deviceKey = deviceKey;

        public void Dispose()
        {
            if (Interlocked.Exchange(ref _deviceKey, value: null) is not { } written)
            {
                return;
            }

            int left = _writers.AddOrUpdate(written, addValue: 0, static (_, writers) =>
                writers - 1
            );
            if (left == 0)
            {
                _ = _writers.TryRemove(new KeyValuePair<string, int>(written, 0));
            }
        }
    }
}
