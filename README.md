# XCI Explorer

Look inside a Nintendo Switch game card (XCI) or eShop container (NSP, NSZ):
metadata, partitions, files, hashes, the game icon and the game card
certificate. One window, no install, nothing written while you look.

<table>
  <tr>
    <td><img src="docs/main.png" width="230" alt="The main tab with the metadata of a loaded game card"></td>
    <td><img src="docs/partitions.png" width="230" alt="The partitions tab with a partition selected and its hashes"></td>
    <td><img src="docs/certificate.png" width="360" alt="The certificate window with a hex dump"></td>
  </tr>
</table>

## Download

From the [releases page](https://github.com/StudentBlake/XCI-Explorer/releases).
Each release carries two archives, both win-x64:

| Archive | Size | Needs |
|---|---|---|
| `XciExplorer-<version>-win-x64-Portable.zip` | about 52 MB | nothing else; the runtime is inside |
| `XciExplorer-<version>-win-x64-FrameworkDependent.zip` | about 210 KB | the [.NET 11 Windows Desktop runtime](https://dotnet.microsoft.com/download/dotnet/11.0) |

Windows 10 (version 1607 or newer) or Windows 11, 64-bit. Unzip, put the key
files next to `XciExplorer.exe`, run it.

## Keys, needed before anything opens

| File | Required | Used for |
|---|---|---|
| `prod.keys` | yes | everything encrypted; without `header_key` no NCA can be opened |
| `title.keys` | only for title-key content | sections encrypted with a per-title key |

They are the standard `name = hex` files dumped from your own modded console,
for example with [Lockpick_RCM](https://github.com/impeeza/Lockpick_RCMDecScots).
A missing key is named in the status bar when the container is opened; partition
tables, file sizes and the hashes stored in the headers stay readable without
one.

The newest system version this build can name is
[23.5.0](https://switchbrew.org/wiki/System_Versions), whose NCAs need
`master_key_16`. A key file dumped before that reports the newest containers as
needing a key you do not have.

## Using it

* **Open a container** by dragging it onto the window, pressing **Load Game**,
  or passing the file as the first command line argument.
* **Main** shows the title id, the master key revision with the system versions
  that use it, the contents of the container as `n BASE, n UPD, n DLC` with each
  entry listed (`EMPTY` where the container has none), the card capacity, the
  SDK version, the product code, the file size and the space the card reports as
  used, both in rounded and exact bytes. Below that are the icon, name, language
  and developer, with **Save Icon** (PNG) and **Rename File**, which names the
  opened file after its own metadata:
  `Name [01009BB00AD62800][v65536].xci`.
* **Partitions** lists the HFS0 partitions of a card or the NCAs and files of an
  eShop container. Selecting an entry shows its offset, its size in hex and in
  human units, the size of its hashed region, the hash stored in the header and
  the hash computed from the data: green when they match, red when they do not.
  **Extract** writes the selected NCA, partition image or section table where
  you point it, reporting progress in percent.
* **Cert** reads the 512 bytes at offset `0x7000` of a game card. **View Cert**
  opens a window with its size, SHA-256, any readable text inside it and a hex
  dump; **Export Cert** and **Import Cert** move it as a `.dat` file; **Clear
  Cert** zeroes it. Import and Clear rewrite the file and ask first, as does
  **Trim XCI**, which cuts a padded card down to the space it reports as used
  and is disabled when there is nothing to cut.

Everything else reports in the status bar, including which key was missing or
which byte count was written. The ring at the right end of the status bar marks
work in progress.

## Format support

Everything is parsed in managed C#: no hactool, no shell calls, no temporary
files. An NSZ is decompressed in memory and the sections of an NCA are decrypted
on demand.

| Container | Read | Notes |
|---|---|---|
| XCI | header, capacity, used size, HFS0 partitions, per entry hashes, certificate | the section table of the largest program NCA is listed as `boot` |
| NSP | PFS0 file table, content metadata (xml or `.cnmt.nca`), control NCA, icon | a container that only carries the `.nsz` extension is opened as an NSP |
| NSZ | NCZ section table and zstd data, both `NCZSECTN` and the `NCZBLOCK` block layout | sections are re-encrypted with the key and counter of the section table |

## Build

Requires the [.NET 11 SDK](https://dotnet.microsoft.com/download/dotnet/11.0)
with the Windows Desktop workload.

```
dotnet build XciExplorer.sln -c Release
```

The executable lands in `XciExplorer/bin/Release/net11.0-windows/`; put the key
files in that folder to run it from there.

## Publish

```
dotnet publish XciExplorer/XciExplorer.csproj -c Release /p:PublishProfile=FrameworkDependent
dotnet publish XciExplorer/XciExplorer.csproj -c Release /p:PublishProfile=SelfContained
```

Both profiles publish one single-file executable and neither publishes debug
symbols. The self contained build compresses its runtime, which is the
difference between 52 MB and 117 MB.

## Release

The version lives in one place, `<Version>` in `XciExplorer/XciExplorer.csproj`;
the file version, the assembly version, the window title and the release tag all
follow it. Bump it, then run the **Release** workflow from the Actions tab: it
builds both profiles, checks the archives contain no debug symbols, no key files
and no path from the build machine, writes a change log from the commits since
the previous tag and opens a **draft** release with both archives attached,
ready to inspect and publish by hand. Pass the `version` input to build a version
that is not in the project file yet.

## Tests

```
dotnet test XciExplorer.sln
```

The unit tests (crypto primitives, PFS0, CNMT, NACP, NCZ, the metadata file name,
the master key table) run on synthetic data and need nothing but the repository.
The integration tests walk real containers, which are local dumps that never get
committed: point `XCI_TEST_FILES` at a folder of containers and `XCI_PROD_KEYS`
at a `prod.keys`, or keep them in `_temp/test_files` and `_temp/keys`. With
neither present the integration tests report nothing, and with samples present
every assertion has to hold for one container.

## Source layout

`XciExplorer/Crypto` holds the formats and the math: keys, AES-ECB, AES-CTR,
XTS, key area and title key derivation, NCA, NcaFileSystem, IVFC, RomFS, NCZ and
NACP. `XciExplorer/Content` holds the containers behind one interface
(`IContentSource`, with `XciContent`, `NspContent` and `NszContent`, opened
through `ContentFactory`), so the window only ever asks for a file table, a
stream and a hash. `XciExplorer/Util.cs` carries the master key table with the
switchbrew pages it came from and how to extend it; `XciExplorer/Helpers` holds
the status bar ring and the tree node.

## Special Thanks

* klks - CARD2, hash validation and bug fixes
* garoxas - Game revision, QoL changes and bug fixes
* CodingKoopa, zzpong, and everyone else that's helped this project!
* A local AI assistant, for the .NET 11 rewrite

## Disclaimers

* This is not my original work
* Please use at your own risk!
