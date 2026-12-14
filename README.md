<img src="OrganizadorArchivos/Assets/logo.png" width="96" alt="Logo de Archivum">

# Archivum

Organizador de archivos para Windows, hecho con C# y WPF (.NET 8). Guarda los archivos por año y permite encontrarlos con etiquetas, notas y búsqueda.

## Qué hace

- Etiquetas con colores, aplicables a muchos archivos a la vez.
- Etiquetas sugeridas según el tipo de archivo (se pueden desactivar).
- Favoritos, notas cortas y archivado.
- Vista previa de imágenes, videos, PDF y documentos.
- Detección de archivos duplicados y de imágenes parecidas.
- Traslado de la carpeta principal a otro disco, con verificación de cada archivo.
- Modo claro y modo oscuro.
- En inglés (idioma principal) o español; se cambia en Settings > Language.

## Descargar

Baja el archivo `.zip` de la [última versión](https://github.com/acha300/Archivum/releases/latest), extráelo y abre `Archivum.exe`. No hace falta instalar .NET.

## Compilar

Necesitas Windows y el [SDK de .NET 8](https://dotnet.microsoft.com/download/dotnet/8.0).

```powershell
dotnet publish OrganizadorArchivos -c Release -o App
```

El programa queda en `App/Archivum.exe`.
