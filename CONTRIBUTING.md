# Contributing to StreamTransport

Thanks for your interest. Bug reports, reproductions, and small focused pull requests are all
welcome. Please open an issue before starting anything large, so we can agree on the shape before
you spend time on it.

## Getting set up

You need the .NET SDK pinned in [`global.json`](global.json). `dotnet` will tell you if the
installed SDK does not match.

```bash
dotnet restore StreamTransport.slnx
dotnet build StreamTransport.slnx
dotnet test StreamTransport.slnx
```

Live-network tests are marked `[TestCategory("Integration")]` and are excluded from the default
gate. Run everything except those the way CI does:

```bash
dotnet test StreamTransport.slnx --filter "TestCategory!=Integration"
```

## House rules

- **Warnings are errors.** Fix the diagnostic. Where a rule does not apply, suppress it on that line, member or
  file with the reason beside it, never for a project.
- **The C# 15 memory safety rules are on.** Mark each unsafe operation where it happens, with a `SAFETY:` note saying
  what keeps it sound; a method that relies on its caller for that is `unsafe` and says so in `<safety>`.
- **Nullable reference types are enabled** everywhere. No `!` without a reason.
- **All I/O is async**, with a `CancellationToken` accepted and propagated. No `.Result`,
  `.GetAwaiter().GetResult()`, or `Thread.Sleep`.
- **Public API carries XML documentation.** The build generates a documentation file and will fail
  on missing comments.
- **The package is trim- and AOT-clean.** `IsAotCompatible` is set, so the trim and AOT analyzers
  run on every build. Serialization goes through the source-generated `JsonSerializerContext`, never
  the reflection-based `JsonSerializer` overloads.

## Generated code

The Windows bindings in `Native/Generated` come from the Windows SDK's headers. Change `generate/Bindings.cs`, then on
Windows with the SDK and LLVM versions `generate/Generate.cs` names:

```bash
dotnet tool restore
dotnet run generate/Generate.cs
```

Commit the result; CI generates it again and compares.

## Logging

Log through `[LoggerMessage]` methods with an explicit event id. Each package owns a block, and ids
are unique across the library; `LoggingTests` checks both.

| Block | Package |
| --- | --- |
| 1000-1099 | `Codecs.FFmpeg` |
| 1100-1299 | `WebRtc` |
| 2000-2299 | `StreamTransport` (registry, streams, sessions, rooms) |
| 2300-2399 | `Windows` |
| 2400-2499 | `MacOS` |
| 2500-2599 | `Linux` |
| 2600-2699 | `Adaptation` |
| 2700-2709 | `StreamTransport` (WHIP and WHEP clients) |
| 2710-2719 | `AspNetCore` |
| 2800-2849 | `Signaling` |
| 2850-2899 | `Stun` |
| 2900-2999 | `StreamTransport` (media devices) |

## Tests

- Name tests `{Method}_{Scenario}_{ExpectedResult}`.
- Prefer the purpose-built MSTest assertions (`Assert.HasCount`, `Assert.Contains`,
  `Assert.AreSequenceEqual`) over hand-rolled equality checks: the analyzers will point you at them.
- No `Thread.Sleep`. Use `TaskCompletionSource`, channels, or a fake clock.
- New behaviour needs a test. Bug fixes need a test that fails before the fix.

## Commits and pull requests

Commit messages follow [Conventional Commits](https://www.conventionalcommits.org/en/v1.0.0/):

```
fix(webrtc): name the tagged section in candidates
```

Keep the subject under 50 characters and in the imperative mood. Add a body only when the reason
for the change would not be obvious to the next reader, and explain *why*.

One logical change per commit. Rebase rather than merge when updating a branch.

## Reporting security issues

Please do not open a public issue. See [SECURITY.md](SECURITY.md).
