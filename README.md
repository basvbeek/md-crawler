# md-crawler

A tiny .NET 11 CLI that merges a Markdown file and its locally linked Markdown
documents. Requires the .NET 11 SDK to build.

Run the commands below from the project root.

## Run

```powershell
dotnet run --project .\src\MdCrawler -- .\docs\index.md
dotnet run --project .\src\MdCrawler -- .\docs\index.md -o .\combined.md
dotnet run --project .\src\MdCrawler -- https://example.com/docs/index.md --allow-parent
```

Or install as a global .NET tool:

```powershell
dotnet pack .\src\MdCrawler -c Release -o .\artifacts
dotnet tool install --global MdCrawler --add-source .\artifacts
md-crawler .\docs\index.md --output .\combined.md
```

```text
md-crawler <file.md|https://host/path/file.md> [-o <file>] [--allow-parent]
```

## Build a standalone executable

Choose either a trimmed, self-contained single-file build (non-AOT) or a Native
AOT build. Neither requires .NET to be installed on the target machine.

Non-AOT publishing requires only the .NET SDK, without an additional native
compiler toolchain. Native AOT compiles directly to native code, enables trimming
automatically, and can produce a smaller executable. `IlcOptimizationPreference=Size`
favors size over speed, while `StripSymbols=true` keeps debug symbols out of the
executable where supported.

These options apply only to the publish commands below; normal builds and .NET
tool packaging are unchanged. The examples assume building on the target OS.
Native AOT requires this: Windows for Windows, Linux for Linux. See the
[Native AOT prerequisites](https://learn.microsoft.com/dotnet/core/deploying/native-aot/#prerequisites).

### Windows

#### Non-AOT (SDK only, with trimming)

Publish a self-contained, single-file executable for Windows x64:

```powershell
dotnet publish .\src\MdCrawler -c Release -r win-x64 --self-contained true -p:PackAsTool=false -p:PublishSingleFile=true -p:PublishTrimmed=true -p:IncludeNativeLibrariesForSelfExtract=true -o .\publish
```

#### Native AOT

Install Visual Studio 2022 or later (or Build Tools) with the **Desktop
development with C++** workload, including the MSVC x64/x86 build tools and
Windows SDK. Then publish a native, self-contained executable for Windows x64:

```powershell
dotnet publish .\src\MdCrawler -c Release -r win-x64 -p:PackAsTool=false -p:PublishAot=true -p:IlcOptimizationPreference=Size -p:StripSymbols=true -o .\publish
```

#### Run either build

Run it directly without `dotnet run` or tool installation:

```powershell
.\publish\MdCrawler.exe .\docs\index.md -o combined.md
```

You can copy the executable to another Windows x64 machine without installing
.NET. Any generated `.pdb` file is optional for running the application.

### Linux

#### Non-AOT (SDK only, with trimming)

On Linux, publish a self-contained, single-file executable for Linux x64:

```bash
dotnet publish ./src/MdCrawler -c Release -r linux-x64 --self-contained true -p:PackAsTool=false -p:PublishSingleFile=true -p:PublishTrimmed=true -p:IncludeNativeLibrariesForSelfExtract=true -o ./publish
```

#### Native AOT

On Linux, install the native compiler and development libraries required by your
distribution. For example, on Ubuntu/Debian:

```bash
sudo apt-get update
sudo apt-get install clang zlib1g-dev
```

Then publish a native, self-contained executable for Linux x64:

```bash
dotnet publish ./src/MdCrawler -c Release -r linux-x64 -p:PackAsTool=false -p:PublishAot=true -p:IlcOptimizationPreference=Size -p:StripSymbols=true -o ./publish
```

#### Run either build

Run it directly:

```bash
./publish/MdCrawler ./docs/index.md -o combined.md
```

You can also copy `publish/MdCrawler` to another Linux x64 machine. If
the executable permission is lost during transfer, restore it with
`chmod +x ./MdCrawler`. No .NET installation is needed on the target machine,
but native OS dependencies must be available. Any generated `.dbg` or `.pdb` file
is optional for running the application. For Native AOT, build on the oldest
Linux distribution version you intend to support; the resulting binary may not
run on older distributions than the build host.
Use `linux-arm64` instead of `linux-x64` when building on Linux ARM64, or
`linux-musl-x64` when building on Alpine Linux x64 with its native build tools.

## Behavior

- Writes only combined Markdown to stdout by default. `-o` / `--output` writes
  UTF-8 to a file instead. Parent directories for the output must already exist.
- Includes the input first, then linked documents recursively in depth-first,
  link appearance order. Each document is included once; cycles are safe.
  Documents are separated by a Markdown horizontal rule.
- Follows normal and reference-style Markdown links to `.md` / `.markdown`
  (case-insensitive). Ignores images, code examples, HTML links, fragment-only
  links, and other file types. Links and document content are preserved as-is:
  no heading renumbering, link rebasing, anchor rewriting, or asset copying.
- For disk input, follows relative and absolute local file links. The default
  boundary is the input's directory and its descendants. `../` is permitted
  within that boundary, including from a child back to a sibling. Symlinks and
  junctions are resolved before checking the boundary and deduplicating files.
- For URL input, follows relative document links, resolved against each fetched
  document's URL. Absolute and protocol-relative links are not crawled, even
  when they name the same host. Root-relative links are subject to the same
  directory boundary. Query strings are preserved and distinguish documents;
  fragments do not. Local disk files are never read from a URL crawl.
- `--allow-parent` widens the boundary to the same drive (or UNC share) for disk
  input, or the same URL origin (scheme, hostname, and port) for URL input.
  Without it, parent/root links outside the input directory are skipped.
- HTTP redirects are followed only within the configured boundary (maximum nine
  redirects). Relative links use the final URL. An out-of-bound redirect is a
  warning for a linked document (an error for the input), never a way to leave
  the boundary.
- Broken/unreadable in-scope Markdown links, HTTP failures, and timeouts for
  linked documents produce warnings on stderr identifying the target and reason.
  The crawler skips those documents and continues, exiting with code 0 if
  otherwise successful. Each resolved target is attempted at most once.
  Out-of-scope links and ignored file types are not checked for broken links.
- An unreadable input document, invalid arguments, or output failures report to
  stderr and exit with code 1. Success/help exits with code 0. Crawling finishes
  before any output is written, so fatal crawl errors do not replace an existing
  output file. Output cannot overwrite any included local document.

Only crawl trusted documents/sites. There is no document-count or combined-size
limit; the combined result is held in memory.

## Test

```powershell
dotnet test .\MdCrawler.slnx
```

## License

MdCrawler is licensed under the [MIT License](./LICENSE). It uses
[Markdig](https://github.com/xoofx/markdig) 1.6.0, which is licensed under
BSD-2-Clause; see [third-party notices](./THIRD-PARTY-NOTICES.md).
