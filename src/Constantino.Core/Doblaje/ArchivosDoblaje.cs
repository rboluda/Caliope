using static Constantino.Core.Idioma;

namespace Constantino.Core.Doblaje;

/// <summary>Lo que ocupa un doblaje, por partes (en bytes).</summary>
/// <param name="Prescindible">El audio sacado del vídeo y restos: ya no hace falta una vez separada la voz.</param>
/// <param name="Separado">La voz y el fondo separados: se pueden volver a sacar del vídeo original (unos minutos).</param>
/// <param name="Frases">Las frases dobladas y las voces de referencia: rehacerlas es lo que más tarda.</param>
/// <param name="Exportado">El vídeo, el audio y los subtítulos en castellano.</param>
/// <param name="HayVideo">Si el vídeo original sigue donde estaba.</param>
public sealed record EspacioDoblaje(long Prescindible, long Separado, long Frases, long Exportado, bool HayVideo)
{
    public long Total => Prescindible + Separado + Frases + Exportado;
}

/// <summary>
/// Medir y limpiar los archivos que genera un doblaje. Lo exportado nunca se toca. Lo que se borra pasa por
/// <c>aPapelera</c> (en la app, la papelera de Windows), que recibe archivos o carpetas.
/// </summary>
public sealed class ArchivosDoblaje(AlmacenDoblajes almacen)
{
    private string Audio(ProyectoDoblaje p) => Path.Combine(almacen.Trabajo(p.Id), "audio.wav");
    private string Voces(ProyectoDoblaje p) => Path.Combine(almacen.Trabajo(p.Id), "voces.wav");
    private string Fondo(ProyectoDoblaje p) => Path.Combine(almacen.Trabajo(p.Id), "fondo.wav");

    /// <summary>Restos de frases a medio generar (si se canceló justo entonces).</summary>
    private IEnumerable<string> Brutos(ProyectoDoblaje p) => Directory.Exists(almacen.Frases(p.Id))
        ? Directory.EnumerateFiles(almacen.Frases(p.Id), "*_bruto.wav")
        : [];

    public EspacioDoblaje Medir(ProyectoDoblaje p)
    {
        var prescindible = Tamano(Audio(p)) + Brutos(p).Sum(Tamano);
        var separado = Tamano(Voces(p)) + Tamano(Fondo(p));
        var trabajo = Tamano(almacen.Trabajo(p.Id));
        var frases = Tamano(almacen.Frases(p.Id)) - Brutos(p).Sum(Tamano)
                     + (trabajo - Tamano(Audio(p)) - separado); // las referencias de cada persona
        var exportado = new[] { "mp4", "wav", "srt" }.Sum(e => Tamano(almacen.Exportado(p, e)));
        return new EspacioDoblaje(prescindible, separado, frases, exportado, File.Exists(p.Video));
    }

    /// <summary>
    /// Quita lo que ya no hace falta y no cuesta nada rehacer: el audio sacado del vídeo (si la voz y el fondo ya están
    /// separados o el vídeo sigue en su sitio) y los restos de frases a medias. Devuelve los bytes liberados.
    /// </summary>
    public long LiberarEspacio(ProyectoDoblaje p, Action<string> aPapelera)
    {
        var quitar = Brutos(p).ToList();
        if (File.Exists(Audio(p)) && ((File.Exists(Voces(p)) && File.Exists(Fondo(p))) || File.Exists(p.Video)))
            quitar.Add(Audio(p));
        return Quitar(quitar, aPapelera);
    }

    /// <summary>
    /// Quita además la voz y el fondo separados; se conservan el guion, las frases dobladas y las voces de referencia.
    /// Si luego hace falta (retocar una frase, volver a exportar), Calíope los vuelve a sacar del vídeo original.
    /// </summary>
    public long QuitarSeparado(ProyectoDoblaje p, Action<string> aPapelera)
    {
        ComprobarVideo(p, T("sin él no se podrían volver a separar la voz y el fondo"));
        return Quitar([.. Brutos(p), Audio(p), Voces(p), Fondo(p)], aPapelera);
    }

    /// <summary>Quita todo lo generado (guion incluido) y deja el proyecto como recién creado. Lo exportado se queda.</summary>
    public ProyectoDoblaje VolverAEmpezar(ProyectoDoblaje p, Action<string> aPapelera)
    {
        ComprobarVideo(p, T("sin él no se podría volver a doblar"));
        foreach (var carpeta in new[] { almacen.Trabajo(p.Id), almacen.Frases(p.Id) }.Where(Directory.Exists))
            aPapelera(carpeta);
        return almacen.Guardar(p with { Fase = FaseDoblaje.Nuevo, Hablantes = null, Frases = null });
    }

    private static void ComprobarVideo(ProyectoDoblaje p, string porque)
    {
        if (!File.Exists(p.Video))
            throw new InvalidOperationException(T("No se encuentra el vídeo original ({0}) y {1}. Vuelve a ponerlo en su sitio.", p.Video, porque));
    }

    private static long Quitar(IEnumerable<string> archivos, Action<string> aPapelera)
    {
        long liberado = 0;
        foreach (var a in archivos.Where(File.Exists).Distinct())
        {
            var tamano = Tamano(a);
            aPapelera(a);
            liberado += tamano;
        }
        return liberado;
    }

    private static long Tamano(string ruta) =>
        File.Exists(ruta) ? new FileInfo(ruta).Length
        : Directory.Exists(ruta) ? Directory.EnumerateFiles(ruta, "*", SearchOption.AllDirectories).Sum(a => new FileInfo(a).Length)
        : 0;
}
