# Assets — how data files ship, and how code reads them

Pictures, fonts, words, a country database and a whole web page all reach the app the same way: as a
zip placed beside it by MSBuild, read through one interface.

## What ships as a zip

| Placed at | Built by | Named in `AppOptions` as | Holds |
| --- | --- | --- | --- |
| `assets/ui.zip` | `VpnHood.AppUi.Assets.Classic` | `UiZipAssets` | images, country flags, fonts, content documents, the words of every language, country names, each theme's colours for the OS chrome and the launch screen |
| `assets/web-root.zip` | `VpnHood.AppUi.Avalonia.Classic.Browser`, into the UI's own package `VpnHood.AppUi.Avalonia.Classic` | `WebRootZipAsset` | the page the app's web host serves to a paired device |
| `iplocations/IpLocations.zip` | `VpnHood.Net.IpLocations.Assets.Ip2LocationLite` | `IpLocationZipAsset` | the IP-to-country ranges |

The country ranges are IP2Location LITE DB1 data under CC BY-SA 4.0, so an app that ships them owes
IP2Location a credit. The Classic UI shows it on the menu's Credits page (`CreditsView`); a UI of
your own shows it itself. Its wording and where it may go are in the
[package's README](https://github.com/vpnhood/VpnHood.Net.IpLocations.Assets.Ip2LocationLite#licensing--read-this-before-you-ship).

One zip rather than loose files, because packaging is one item per platform: one `AndroidAsset`,
one `BundleResource`, one copy-to-output item — instead of a rule per file, per platform, that
misses whatever is added later.

The zip carries its own version, in front of it: a stamp, `VHSTAMP:`, 16 hex digits and a newline -
the first 16 hex digits of the SHA-256 of the whole file, taken while the digits were still zero.
Its packing tool writes it (`_zip-assets.ps1`, the page's `_publish.ps1`, `StampedZipArchive` for
`Ip2LocationDbParser`), the zip right after it in the same file, so the zip's offsets count it and
every zip tool still opens it. `ZipAssetProvider` names the extracted copy after it (`ZipStamp`), so
nothing travels beside the zip, a start reads 25 bytes of it - an Android asset can only be read
forward, and reaching the zip's own directory at its end would mean reading it all - and an
unchanged zip is never extracted twice. A zip without a stamp, a fork's packed by its own tool, is
read whole and hashed instead, with a warning in the log.

The copy gets a marker, `.complete`, about ten seconds after it is extracted, once its files have
reached the disk. A start that finds none compares the files with the zip and writes what is missing
or differs: a slow phone's extraction that was cut short goes on where it ended, and a file that a
power loss left damaged is written again.

## How a zip is placed

Each producer owns a targets file that places its own file — a package's in `buildTransitive/`
(rule 4 below) — and each owns a distinct folder in the consuming app. The placement is one item
per platform:

```text
AndroidAsset     Link="assets\assets\ui.zip"    the folder name twice on purpose: .NET for Android
                                                 treats a leading assets\ as the package's asset
                                                 root and drops it
BundleResource   Link="assets\ui.zip"           iOS, tvOS: a file of the app bundle, read in place
None + copy      Link="assets\ui.zip"           Windows, Linux: a file beside the executable
```

## How code reads one

Two small types in `VpnHood.Net.Toolkit` carry all of it.

`IAssetProvider` answers a stream by name, asynchronously, and nothing else:

```csharp
Task<Stream> OpenReadAsync(string assetPath, CancellationToken cancellationToken);
```

`Asset` is a provider plus a path as one value, which is what a product's options builder
(`ClientAppOptions`, `ConnectAppOptions`, or a fork's own) hands to `AppOptions`. The provider is
the one the platform gives it, `AppOptionsContext.PackagedAssetProvider`:

```csharp
UiZipAssets     = [new Asset(context.PackagedAssetProvider, "assets/ui.zip")],
WebRootZipAsset = new Asset(context.PackagedAssetProvider, "assets/web-root.zip"),
```

There is one implementation per **platform**, not per set of files, so a new set of files is a new
path and nothing else:

| Provider | Where it reads |
| --- | --- |
| `FolderAssetProvider` | beside the executable, or inside an app bundle — Windows, Linux, iOS, tvOS |
| `AndroidAssetProvider` | out of the `.apk` through `AssetManager` |
| `ZipAssetProvider` | inside a zip, by extracting it once under the app's storage |
| `HttpAssetProvider` | over HTTP, for a page that has nothing placed beside it |
| `CompositeAssetProvider` | several providers in order, first hit wins — how a fork overrides single files |

A missing asset throws `AssetNotFoundException` and that type exactly, so a caller that is *asking*
rather than requiring — a language falling back to another, a picture that may not exist — uses
`TryOpenReadAsync` and gets null.

### What the build produces, and where it lands

```mermaid
graph LR
    W["the look, a submodule:<br/>src/libs/AppUi/VpnHood.AppUi.Assets.Classic"] --> UZ["ui.zip"]
    CA["Classic.Avalonia<br/>compiled to WebAssembly"] --> BZ["web-root.zip"]
    IP["Ip2Location package"] --> IZ["IpLocations.zip"]

    UZ --> P
    BZ --> P
    IZ --> P

    subgraph P["placed in the app's package by each package's own targets"]
        A1["assets/ui.zip"]
        A2["assets/web-root.zip"]
        A3["iplocations/IpLocations.zip"]
    end
```

### How a read reaches the bytes

```mermaid
graph TD
    Z["assets/ui.zip<br/>a file in the package, never a resource in a .dll"]
    Z --> F["FolderAssetProvider<br/>win, linux, apple"]
    Z --> N["AndroidAssetProvider<br/>out of the .apk"]
    F --> ZP
    N --> ZP
    ZP["ZipAssetProvider<br/>extracts once, into a folder under the app's<br/>storage named by the zip's stamp, or its hash without one"]
    ZP --> ONE["the app's ONE ui asset provider"]
    ONE --> UI["the app's own UI, in process"]
    ONE --> WH["the web host<br/>serves the same entries under /assets/"]
    WH -->|HTTP| PG["a paired phone's page<br/>nothing placed beside it, so HttpAssetProvider<br/>reads the very same paths"]
```

The app builds **one** provider over all the UI zips a head names. Because the page reads the same
paths the in-process UI reads, `AppAssets`, the fonts and `Strings` are identical in both places and
only the provider underneath differs.

## The page a paired device opens

The app's web host serves a page to a phone paired with a TV, and to the app's own web view. That
page is the same Avalonia UI the app itself draws, compiled to WebAssembly — one UI codebase, one
set of pages, one store of images and words, rather than a second front end in HTML that would have
to be changed for every feature.

What follows from that:

- **AOT, not interpreted.** A touch on the page is CPU on its one thread, and in .NET's interpreter
  a phone waits for it. AOT roughly doubles the bundle, which travels only over the LAN, and adds
  minutes to a publish; the page's start does not change.
- **Trimmed in full.** The app's own assemblies are referenced for their DTOs alone, so
  `TrimMode=full` is affordable; the reflection JSON path stays on for the few places shared code
  needs it.
- **The assets are fetched, not bundled.** They already exist on the server that sent the page.
- **Shipped in the UI's own package**, not an asset package of its own: the page is that UI's code
  and calls the app's API, so every app that uses the UI has it, at the UI's version. The look, by
  contrast, is the head's choice.
- **Built with the `wasm-tools` workload**, under the .NET 11 SDK the repo's `global.json` names.
- **Cache headers follow the bundle's own fingerprints.** `dotnet.native.<hash>.wasm` is immutable;
  `index.html`, `main.js` and `dotnet.js` are no-cache.
- **Sent compressed.** The zip holds each file as the gzip twin the SDK writes beside it,
  `name.gz`, which the host sends as it lies with `Content-Encoding: gzip`, and unpacks for a
  browser that takes no gzip. Not brotli: browsers take it only over HTTPS, and the host is plain
  HTTP. `index.html` stays plain, since the host writes the app's name, logo and colours into it.
- **A loading screen in the app's look, with no words.** The app's logo over a bar of the files
  loaded so far (`dotnet.js`'s `onDownloadResourceProgress`), on the theme's window background and in
  its progress bar's colour (`themes/<theme>/manifest.json`), which the host writes in; a page that
  fails shows the error there instead.

The bundle is 15.4 MB zipped and 15.4 MB on the wire: 73 files, 50.8 MB unpacked.

## Adding a set of files

1. Put them in a package of the shape described in
   [`src/libs/AppUi/VpnHood.AppUi.Assets.Classic/README.md`](../src/libs/AppUi/VpnHood.AppUi.Assets.Classic/README.md), which has the id
   convention.
2. Give it a folder of its own in the consuming app. Never `assets/`, which is taken.
3. Place it with targets in `buildTransitive/`, the zip beside them, and nothing in `build/`.
4. Have the product's options builder name it in `AppOptions` as an `Asset` of the platform's
   packaged files. Nothing below the product knows the path, and an asset it does not name is off.

## What not to do

Every one of these has cost us a release cycle, and every one of them fails **silently** — green
build, working app, wrong result.

1. **Never `EmbeddedResource` for data.** Android keeps one assembly store per CPU architecture, so
   bytes inside a `.dll` ship once per ABI. An identical, architecture-neutral blob is carried three
   times; on one Android bundle that was 44 MiB of 64. Only the download size ever shows it.
2. **Never decide "is this an app?" from `OutputType` alone.** The .NET for Android SDK rewrites an
   app's `Exe` to `Library`, so that test places nothing on the one platform where the per-ABI cost
   is worst. Test `AndroidApplication == 'true'` as well. Found by unzipping the APK, never by a
   build error.
3. **Never rename an asset package without renaming its targets file.** NuGet imports
   `buildTransitive/<PackageId>.targets` by name and by name only. A mismatch imports nothing and
   places nothing. Verify inside the packed `.nupkg`, not in the source folder.
4. **Never put the placement in `build/`.** That reaches a direct `PackageReference` and nothing
   deeper. Put it in `buildTransitive/`, which reaches every depth, a direct reference included.
   Nor add a `build/` file that forwards to it: NuGet 5.0 and later ignore a `build/` file named
   like a `buildTransitive/` one, so such a copy serves only legacy NuGet (before 5.0, 2019), which
   we don't support. Note also that
   `PrivateAssets="all"` or `ExcludeAssets="build"` anywhere on the path stops the flow, and a
   `ProjectReference` never flows targets at all — which is why heads in this repo import the
   targets directly.
5. **Never give two packages the same folder.** A `ZipAssetProvider` owns its extraction folder and
   deletes everything in it that is not the version in hand. `CompositeAssetProvider.FromZips` gives
   each of several zips a folder of its own.
6. **Never publish the browser page under an SDK newer than its target framework.** The .NET 11 SDK
   published the `net10.0-browser` page without its native relink, saying only "Publishing without
   optimizations", and the result was a bundle with no Skia in it that did not draw. The page's
   target moves with the SDK.
7. **Never build a second provider over a zip another one already owns.** It extracts the same bytes
   a second time into a second folder.
8. **Never ship the words as `.resx`.** Satellite assemblies are assemblies, so they land back in
   the per-ABI store this whole page exists to avoid, and a third party cannot add one to our
   signed assembly. The words are JSON files in the store, and a fork lays its own over ours with
   `IStringSource`.
9. **Never assume a stream can seek.** An Android asset and an HTTP body cannot. A reader that needs
   two passes opens the asset twice, or buys it into memory with
   `ToMemoryStreamIfNotSeekableAsync` — so the cost is paid where it is decided.

## A language of a fork's own

A fork names a zip of its own before ours in `UiZipAssets`. The first zip that holds a file is the one
it is read from, so everything else still comes from the store. A desktop head names the same zips, in
the same order, in `DesktopInitParams.UiZipAssetPaths` too, as its window is a process of its own. No
code changes:

1. `locales/vi.json` holds the words.
2. `locales/index.json` lists the languages to offer. It replaces ours, so it names every language
   the fork wants.
3. `countries/vi.json` holds the country names, by code: `{ "DE": "Đức" }`. The store has them in 49
   languages, so this file is only for a language it lacks, such as Vietnamese.

Start that file from the store's `countries/en.json`. A country left out shows in English, so a fork
can translate only the countries it serves. To change a name in a language the store has, copy the
store's file and edit it: the fork's file replaces it whole.

## See also

- [source-layout.md](source-layout.md) — where these projects live and what a head is made of
- [`src/libs/AppUi/VpnHood.AppUi.Assets.Classic/README.md`](../src/libs/AppUi/VpnHood.AppUi.Assets.Classic/README.md) — the asset package
  itself: what is in it, and how to make another
