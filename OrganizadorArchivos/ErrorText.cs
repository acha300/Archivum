using System.ComponentModel;

namespace OrganizadorArchivos;

/// <summary>Mensajes de error en español (los de .NET llegan en inglés).</summary>
public static class ErrorText
{
    const int FacilityWin32 = unchecked((int)0x80070000);

    public static string Explain(this Exception ex)
    {
        // Solo los errores de Windows; los que escribe la propia app ya están en español
        if (ex is not (IOException or UnauthorizedAccessException) || (ex.HResult & unchecked((int)0xFFFF0000)) != FacilityWin32)
            return ex.Message;
        int code = ex.HResult & 0xFFFF;
        return code switch
        {
            2 or 3 => "No se encuentra el archivo o la carpeta.",
            5 => "Windows no da permiso para acceder.",
            19 => "El disco está protegido contra escritura.",
            21 => "El disco no está listo o se desconectó.",
            32 or 33 => "Otro programa lo está usando. Ciérralo y vuelve a intentarlo.",
            39 or 112 => "No hay espacio suficiente en el disco.",
            80 or 183 => "Ya existe un archivo o una carpeta con ese nombre.",
            206 => "La ruta es demasiado larga.",
            _ => new Win32Exception(code).Message, // Windows lo explica en el idioma del sistema
        };
    }
}