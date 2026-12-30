using Agash.StreamTransport.Windows.Native;

namespace Agash.StreamTransport.Windows.Wasapi;

/// <summary>An output device.</summary>
/// <param name="Id">Its identifier, which opens it.</param>
/// <param name="Name">Its name, as Windows shows it.</param>
/// <param name="IsDefault">Whether it is the default output.</param>
internal readonly record struct WasapiOutput(string Id, string Name, bool IsDefault);
