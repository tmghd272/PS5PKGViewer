<p align="center">
  <img src="PS5PKGReader/Assets/app.ico" width="96"/>
</p>

<h1 align="center">PS5 PKG Viewer</h1>

<h3 align="center">View and extract PS5 PKG files.</h3>

---

## Preview
<p align="center">
  <img src="assets/preview.png" width="800"/>
</p>

---

Improved by TMGHD272. Based on [PS5PKGReader](https://github.com/SvenGDK/PS5PKGReader) by SvenGDK.

## Added in this fork

### Packages
- Reads files inside fake PKGs (fPKG), including compressed files
- Passcodes: built-in defaults plus your own saved list
- Option to turn off reading of encrypted contents

### Browsing
- Multiple tabs, with a right-click tab menu
- Drag and drop
- Recent files
- Folder tree, file list and search
- Source column: Inner PFS image or PKG entry
- Properties: package details, passcode used, uncompressed size, SHA-256, SHA-1, MD5
- Optional view of PKG internal entries and raw regions

### Preview
- PNG and DDS images, with a full-size window on double-click
- Transparent images shown as transparent
- AT9 and WAV audio playback
- Text files (JSON, XML, TXT and more)

### Trophies
- Trophy list with icons, names, descriptions and grades
- Hidden trophies stay covered until clicked, or show them all at once
- Shown in English when available

### Extraction
- Extract a single file, a folder, all files, or the full PKG contents
- Free space check before extracting more than one file
- Progress and Cancel

### Other
- Remove all app data from the File menu

## Limits
- Retail PKGs: game files inside the encrypted image cannot be read
- Some files can be listed but not extracted
- Trophies cannot be read when the trophy file is encrypted, as in retail PKGs
- The Entries, Scenarios, Chunks, Outers and image views need a package with configuration XML (built with the Sony SDK)

## Build

Requires the .NET 10 SDK.

```
dotnet publish PS5PKGReader/PS5PKGReader.csproj -c Release -o publish
```

## Credits
- [SvenGDK](https://github.com/SvenGDK): PS5PKGReader and [LibProsperoPKG](https://github.com/SvenGDK/LibProsperoPKG) (GPL-3.0-or-later)
- [Pfim](https://github.com/nickbabcock/Pfim) by nickbabcock (MIT): DDS decoding
- [VGAudio](https://github.com/Thealexbarney/VGAudio) by Alex Barney (MIT): ATRAC9 decoding
- [Avalonia](https://github.com/AvaloniaUI/Avalonia), NAudio, MessageBox.Avalonia, Newtonsoft.Json, IronSoftware.System.Drawing

## LibProsperoPKG changes
The copy in `external/LibProsperoPKG` is modified to read more fPKG layouts and to report extraction progress. Its license is in that folder.
