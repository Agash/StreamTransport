#!/usr/bin/env dotnet
// Has the tests and samples load an FFmpeg other than the FFmpeg.Interop.Native packages'.
//
//   dotnet run eng/UseFFmpeg.cs -- <folder> [rid …]
//
// The folder is what FFmpeg.Interop's native build writes: one folder per runtime identifier. This machine's is taken
// when none is named. The libraries go to native/ffmpeg/<rid>; delete that folder to return to the packages.

#:property PublishAot=false
#:property GenerateDocumentationFile=false

using System.Runtime.InteropServices;
using System.Text.RegularExpressions;

if (args.Length == 0)
{
    Console.Error.WriteLine("Name the folder with the FFmpeg builds.");
    return 2;
}

var scripts = (string)AppContext.GetData("EntryPointFileDirectoryPath")!;
foreach (string rid in args.Length > 1 ? args[1..] : [RuntimeInformation.RuntimeIdentifier])
{
    string build = Path.Combine(args[0], rid);
    if (!Directory.Exists(build))
    {
        Console.Error.WriteLine($"There is no build for {rid} in {args[0]}.");
        return 1;
    }

    // Each library under the one name the loader opens it by; the other names are links to it.
    (string folder, string name) = rid.Split('-')[0] switch
    {
        "win" => ("bin", @"\.dll$"),
        "linux" => ("lib", @"^lib.+\.so\.\d+$"),
        _ => ("lib", @"^lib[a-z0-9_]+\.\d+\.dylib$"),
    };
    string target = Path.Combine(scripts, "..", "native", "ffmpeg", rid);
    if (Directory.Exists(target))
    {
        Directory.Delete(target, recursive: true);
    }

    _ = Directory.CreateDirectory(target);
    string[] libraries =
    [
        .. Directory
            .EnumerateFiles(Path.Combine(build, folder))
            .Where(file => Regex.IsMatch(Path.GetFileName(file), name)),
    ];
    foreach (string file in (string[])[.. libraries, Path.Combine(build, "LICENSE.ffmpeg.txt")])
    {
        File.Copy(file, Path.Combine(target, Path.GetFileName(file)));
    }

    Console.WriteLine($"{rid}: {libraries.Length} libraries in {Path.GetFullPath(target)}");
}

return 0;
