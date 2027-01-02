using System.Globalization;
using Agash.StreamTransport.Linux.V4l2;

namespace Agash.StreamTransport.Linux.Tests;

/// <summary>A directory laid out as the system's own, with the video devices and kernel modules a test puts there.</summary>
internal sealed class FakeNodes : IV4l2NodeReader, IDisposable
{
    public const string Loopback = "v4l2 loopback";
    public const uint Output = 0x2;
    public const uint Capture = 0x1;

    private const string Release = "7.0.0-test";

    private readonly DirectoryInfo _root = Directory.CreateTempSubdirectory("v4l2-nodes-");
    private readonly Dictionary<string, V4l2Node> _nodes = [with(StringComparer.Ordinal)];

    public string Root => _root.FullName;

    public string PathOf(int number) => Path.Combine(Root, "dev", Name(number));

    public void AddDevice(
        int number,
        V4l2Node node,
        params (string Attribute, string Value)[] attributes
    )
    {
        Write(string.Empty, "dev", Name(number));
        foreach ((string attribute, string value) in attributes)
        {
            Write($"{value}\n", "sys", "class", "video4linux", Name(number), attribute);
        }

        _nodes[PathOf(number)] = node;
    }

    public void InstallModules(params string[] files)
    {
        Write($"{Release}\n", "proc", "sys", "kernel", "osrelease");
        Write(
            string.Join(
                '\n',
                files.Select(static file => $"{file}: kernel/drivers/media/videodev.ko")
            ),
            "lib",
            "modules",
            Release,
            "modules.dep"
        );
    }

    public void LoadModule() =>
        Directory.CreateDirectory(Path.Combine(Root, "sys", "module", "v4l2loopback"));

    public V4l2Node Read(string path) => _nodes[path];

    public void Dispose() => _root.Delete(recursive: true);

    private static string Name(int number) =>
        string.Create(CultureInfo.InvariantCulture, $"video{number}");

    private void Write(string text, params string[] path)
    {
        string file = Path.Combine([Root, .. path]);
        // ! Every file here lies in a directory.
        _ = Directory.CreateDirectory(Path.GetDirectoryName(file)!);
        File.WriteAllLines(file, text.Split('\n'));
    }
}
