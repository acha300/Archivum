<img src="OrganizadorArchivos/Assets/logo.png" width="96" alt="Archivum logo">

# Archivum

A file organizer for Windows, built with C# and WPF (.NET 8). It stores your files in folders that you name yourself and helps you find them with tags, notes and search.

## Features

- Main folders with any name you like, each showing its total size.
- Colored tags that you can apply to many files at once.
- Suggested tags based on the file type (can be turned off).
- Favorites, short notes and archiving.
- Preview of images, videos, PDFs and documents.
- Detection of duplicate files and similar images.
- Ideas: a board where you connect ideas as nodes, link files to them, add notes and photo thumbnails, and keep several boards in tabs.
- Moving the main folder to another drive, with every file verified.
- Light and dark mode.
- Available in English (default) and Spanish; change it in Settings > Language.

## Download

Download the `.zip` file from the [latest release](https://github.com/acha300/Archivum/releases/latest), extract it and open `Archivum.exe`. You don't need to install .NET.

## Update

1. Download the `.zip` file from the [latest release](https://github.com/acha300/Archivum/releases/latest) and extract it.
2. Close Archivum.
3. Copy the new `Archivum.exe` over the old one, in the same folder, and choose **Replace the file in the destination**.
4. Open Archivum again.

Your files, tags, notes and settings are kept, because they are not stored inside `Archivum.exe`. A desktop shortcut keeps working, because the program stays in the same place.

## Build

You need Windows and the [.NET 8 SDK](https://dotnet.microsoft.com/download/dotnet/8.0).

```powershell
dotnet publish OrganizadorArchivos -c Release -o App
```

The program is created at `App/Archivum.exe`.
