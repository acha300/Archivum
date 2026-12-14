using System.Globalization;
using System.Windows.Markup;

namespace OrganizadorArchivos;

/// <summary>
/// Idioma de la app: inglés (el principal) o español. Cada texto se escribe en los dos idiomas, uno junto al otro.
/// Se lee de la configuración al abrir; para cambiarlo, la app se vuelve a abrir.
/// </summary>
public static class L
{
    public static readonly bool Spanish = AppConfig.Load().Language == "es";

    public static string T(string en, string es) => Spanish ? es : en;

    public static string Day(DateTime d) =>
        Spanish ? d.ToString("dd/MM/yyyy") : d.ToString("MMM d, yyyy", CultureInfo.InvariantCulture);

    public static string DayTime(DateTime d) =>
        Spanish ? d.ToString("dd/MM/yyyy HH:mm") : d.ToString("MMM d, yyyy HH:mm", CultureInfo.InvariantCulture);
}

/// <summary>Texto en los dos idiomas para XAML: {local:T 'Open', 'Abrir'}.</summary>
[MarkupExtensionReturnType(typeof(string))]
public class T : MarkupExtension
{
    readonly string en, es;
    public T(string en, string es) { this.en = en; this.es = es; }
    public override object ProvideValue(IServiceProvider serviceProvider) => L.T(en, es);
}
