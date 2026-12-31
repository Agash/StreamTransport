#!/usr/bin/env dotnet
// Runs every test on this machine with coverage. GitHub's runners have no GPU, so the hardware paths are covered only
// here; tests skip what the machine cannot do.
//
//   dotnet run eng/TestMachine.cs [-- <configuration>]
//
// The report is artifacts/coverage/<machine>.cobertura.xml. Put it beside the reports GitHub made and merge them with
// eng/MergeCoverage.cs.

#:property PublishAot=false
#:property GenerateDocumentationFile=false

using System.Diagnostics;

string configuration = args.Length > 0 ? args[0] : "Release";
Directory.SetCurrentDirectory(
    Path.Combine((string)AppContext.GetData("EntryPointFileDirectoryPath")!, "..")
);
if (
    await RunAsync("build", "StreamTransport.slnx", "-c", configuration, "-v", "q")
    is not 0
        and var failed
)
{
    return failed;
}

string reports = Path.Combine("artifacts", "coverage", "projects");
if (Directory.Exists(reports))
{
    Directory.Delete(reports, recursive: true);
}

int tested = await RunAsync(
    "test",
    "--solution",
    "StreamTransport.slnx",
    "--no-build",
    "-c",
    configuration,
    "--results-directory",
    Path.GetFullPath(reports),
    "--filter",
    "TestCategory!=Integration",
    "--",
    "--coverage",
    "--coverage-settings",
    Path.GetFullPath("coverage.settings.xml"),
    "--coverage-output-format",
    "cobertura"
);
string machine = Environment.MachineName.ToLowerInvariant();
int merged = await RunAsync(
    "run",
    "eng/MergeCoverage.cs",
    "--",
    reports,
    Path.Combine("artifacts", "coverage", $"{machine}.cobertura.xml")
);
return tested != 0 ? tested : merged;

static async Task<int> RunAsync(params string[] arguments)
{
    using Process process = Process.Start("dotnet", arguments);
    await process.WaitForExitAsync();
    return process.ExitCode;
}
