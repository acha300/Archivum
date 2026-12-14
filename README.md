<img src="OrganizadorArchivos/Assets/logo.png" width="96" alt="Archivum logo">

# Archivum

A file organizer for Windows, built with C# and WPF (.NET 8). It stores your files by year and helps you find them with tags, notes and search.

## Features

- Colored tags that you can apply to many files at once.
- Suggested tags based on the file type (can be turned off).
- Favorites, short notes and archiving.
- Preview of images, videos, PDFs and documents.
- Detection of duplicate files and similar images.
- Moving the main folder to another drive, with every file verified.
- Light and dark mode.
- Available in English (default) and Spanish; change it in Settings > Language.

## Download

Download the `.zip` file from the [latest release](https://github.com/acha300/Archivum/releases/latest), extract it and open `Archivum.exe`. You don't need to install .NET.

## Build

You need Windows and the [.NET 8 SDK](https://dotnet.microsoft.com/download/dotnet/8.0).

```powershell
dotnet publish OrganizadorArchivos -c Release -o App
```

The program is created at `App/Archivum.exe`.
