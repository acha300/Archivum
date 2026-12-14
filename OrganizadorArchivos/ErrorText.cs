using System.ComponentModel;

namespace OrganizadorArchivos;

/// <summary>Mensajes de error claros en el idioma de la app (los de Windows son muy técnicos).</summary>
public static class ErrorText
{
    const int FacilityWin32 = unchecked((int)0x80070000);

    public static string Explain(this Exception ex)
    {
        // Solo los errores de Windows; los que escribe la propia app ya están en su idioma
        if (ex is not (IOException or UnauthorizedAccessException) || (ex.HResult & unchecked((int)0xFFFF0000)) != FacilityWin32)
            return ex.Message;
        int code = ex.HResult & 0xFFFF;
        return code switch
        {
            2 or 3 => L.T("The file or folder cannot be found.", "No se encuentra el archivo o la carpeta."),
            5 => L.T("Windows does not allow access.", "Windows no da permiso para acceder."),
            19 => L.T("The disk is write-protected.", "El disco está protegido contra escritura."),
            21 => L.T("The disk is not ready or was disconnected.", "El disco no está listo o se desconectó."),
            32 or 33 => L.T("Another program is using it. Close it and try again.", "Otro programa lo está usando. Ciérralo y vuelve a intentarlo."),
            39 or 112 => L.T("There is not enough space on the disk.", "No hay espacio suficiente en el disco."),
            80 or 183 => L.T("A file or folder with that name already exists.", "Ya existe un archivo o una carpeta con ese nombre."),
            206 => L.T("The path is too long.", "La ruta es demasiado larga."),
            _ => L.T($"Windows error {code}.", new Win32Exception(code).Message), // Windows lo explica en el idioma del sistema
        };
    }
}