using System.Collections.ObjectModel;
using System.Diagnostics;
using System.IO;
using System.Windows.Media;
using Constantino.App.Paginas;
using Constantino.App.Servicios;
using Constantino.Core.Doblaje;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using Microsoft.VisualBasic.FileIO;
using Microsoft.Win32;
using Wpf.Ui;
using Wpf.Ui.Controls;
using static Constantino.Core.Idioma;

namespace Constantino.App.ViewModels;

/// <summary>Una frase del doblaje en la lista: quién la dice, el original, la traducción (editable) y si cabe en su tiempo.</summary>
public sealed partial class FilaFrase(FraseDoblaje f, string archivo, Brush color, Action<FilaFrase> alCambiar,
    Action<FilaFrase> alCambiarHablante) : ObservableObject
{
    public int Id { get; } = f.Id;
    public string Tiempo { get; } = TimeSpan.FromSeconds(f.Inicio).ToString(@"m\:ss");
    public string Original { get; } = f.Original;
    public string Archivo { get; } = archivo;

    [ObservableProperty] public partial string Traduccion { get; set; } = f.Traduccion;
    [ObservableProperty] public partial int Hablante { get; set; } = f.Hablante;
    [ObservableProperty] public partial Brush Color { get; set; } = color;
    [ObservableProperty] public partial string Estado { get; set; } = TextoEncaje(f);
    [ObservableProperty] public partial ControlAppearance Apariencia { get; set; } = AparienciaDe(f.Encaje);
    [ObservableProperty] public partial bool Generada { get; set; } = f.Encaje != EncajeFrase.SinGenerar && File.Exists(archivo);

    partial void OnTraduccionChanged(string value) => alCambiar(this);

    partial void OnHablanteChanged(int value) => alCambiarHablante(this);

    public void Actualizar(FraseDoblaje f)
    {
        Estado = TextoEncaje(f);
        Apariencia = AparienciaDe(f.Encaje);
        Generada = f.Encaje != EncajeFrase.SinGenerar && File.Exists(Archivo);
    }

    private static string TextoEncaje(FraseDoblaje f) => f.Encaje switch
    {
        EncajeFrase.Cabe => T("Cabe"),
        EncajeFrase.Justa => T("Justa ({0:0.00}×)", f.Tempo),
        EncajeFrase.NoCabe => T("No cabe"),
        _ => T("Sin doblar"),
    };

    private static ControlAppearance AparienciaDe(EncajeFrase e) => e switch
    {
        EncajeFrase.Cabe => ControlAppearance.Success,
        EncajeFrase.Justa => ControlAppearance.Caution,
        EncajeFrase.NoCabe => ControlAppearance.Danger,
        _ => ControlAppearance.Secondary,
    };
}

/// <summary>Una persona del vídeo: su nombre, su voz original, la voz que le da la pronunciación y «unir con…».</summary>
public sealed partial class FilaHablante(HablanteDoblaje h, string referencia, Brush color, Action<FilaHablante> alCambiar,
    Action<FilaHablante, FilaHablante> alUnir) : ObservableObject
{
    public int Id { get; } = h.Id;
    public string Referencia { get; } = referencia;
    public Brush Color { get; } = color;

    /// <summary>Las demás personas, para «unir con…».</summary>
    public ObservableCollection<FilaHablante> Otras { get; } = [];

    [ObservableProperty] public partial string Nombre { get; set; } = h.Nombre;
    [ObservableProperty] public partial string? VozPronunciacion { get; set; } = h.VozPronunciacion;
    [ObservableProperty] public partial string Detalle { get; set; } = "";
    [ObservableProperty] public partial FilaHablante? UnirCon { get; set; }

    partial void OnNombreChanged(string value) => alCambiar(this);

    partial void OnVozPronunciacionChanged(string? value) => alCambiar(this);

    partial void OnUnirConChanged(FilaHablante? value)
    {
        if (value is not null)
            alUnir(this, value);
    }
}

public sealed record OpcionDoblaje(string Id, string Nombre);

/// <summary>Una parte de los archivos del doblaje: qué es, cuánto ocupa y qué pasa si se quita.</summary>
public sealed record FilaArchivos(string Nombre, string Tamano, string Explicacion);

public sealed partial class DoblarViewModel(ServicioDoblaje doblaje, ServicioVoces voces, ServicioReproductor reproductor,
    INavigationService navegacion, ServicioAjustes ajustes) : ObservableObject
{
    /// <summary>Un color por persona, en la lista de frases y en el panel de personas.</summary>
    private static readonly Brush[] Colores = new[] { "#2B88D8", "#E3008C", "#10893E", "#F7630C", "#8764B8", "#C19C00" }
        .Select(c => { var b = new SolidColorBrush((Color)ColorConverter.ConvertFromString(c)); b.Freeze(); return (Brush)b; })
        .ToArray();

    private ProyectoDoblaje? _proyecto;
    private AlmacenDoblajes? _almacen;
    private CancellationTokenSource? _cancelacion;
    private bool _cargando;

    public ServicioReproductor Reproductor { get; } = reproductor;
    public ObservableCollection<OpcionDoblaje> Proyectos { get; } = [];
    public ObservableCollection<OpcionVoz> Voces { get; } = [];
    public ObservableCollection<FilaFrase> Frases { get; } = [];
    public ObservableCollection<FilaHablante> Hablantes { get; } = [];

    [ObservableProperty] public partial string? Faltan { get; set; }

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(HayProyecto))]
    public partial OpcionDoblaje? ProyectoSeleccionado { get; set; }

    public bool HayProyecto => ProyectoSeleccionado is not null;

    [ObservableProperty] public partial bool VozOriginalDeFondo { get; set; }
    [ObservableProperty] public partial string? ResumenHablantes { get; set; }

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(Libre), nameof(PuedeLiberar), nameof(PuedeQuitarSeparado), nameof(PuedeEmpezar))]
    public partial bool Ocupado { get; set; }

    /// <summary>«Guardar en»: la carpeta donde se exporta (vacía = «Audio» dentro del proyecto).</summary>
    [ObservableProperty] public partial string? CarpetaSalida { get; set; }
    [ObservableProperty] public partial string? TextoSalida { get; set; }

    public ObservableCollection<FilaArchivos> Archivos { get; } = [];

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(PuedeLiberar), nameof(PuedeQuitarSeparado), nameof(PuedeEmpezar))]
    public partial EspacioDoblaje? Espacio { get; set; }

    [ObservableProperty] public partial string? TituloArchivos { get; set; }
    [ObservableProperty] public partial string? AvisoVideo { get; set; }

    public bool PuedeLiberar => Libre && Espacio is { Prescindible: > 0 };
    public bool PuedeQuitarSeparado => Libre && Espacio is { Separado: > 0, HayVideo: true };
    public bool PuedeEmpezar => Libre && Espacio is { HayVideo: true } e && _proyecto is { } p
                                && (p.Fase > FaseDoblaje.Nuevo || e.Frases + e.Separado + e.Prescindible > 0);

    public bool Libre => !Ocupado;

    [ObservableProperty] public partial string? Mensaje { get; set; }
    [ObservableProperty] public partial double Fraccion { get; set; }
    [ObservableProperty] public partial string? Error { get; set; }
    [ObservableProperty] public partial string? Resumen { get; set; }
    [ObservableProperty] public partial string? VideoExportado { get; set; }

    /// <summary>La voz de «Mis voces» que da la pronunciación a las personas nuevas: la predeterminada.</summary>
    private string? VozPorDefecto => voces.Predeterminada ?? Voces.FirstOrDefault()?.Id;

    public async Task CargarAsync()
    {
        var faltan = await doblaje.FaltanAsync();
        Faltan = faltan.Count == 0 ? null : T("Para doblar vídeos falta instalar: {0}.", string.Join(", ", faltan));
        _almacen = await doblaje.AlmacenAsync();

        var biblioteca = await voces.BibliotecaAsync();
        Voces.Clear();
        foreach (var v in biblioteca.Listar().Where(v => v.Idioma == "Spanish"))
            Voces.Add(new OpcionVoz(v.Id, v.Nombre));

        var actual = ProyectoSeleccionado?.Id;
        Proyectos.Clear();
        foreach (var p in _almacen.Listar())
            Proyectos.Add(new OpcionDoblaje(p.Id, p.Nombre));
        ProyectoSeleccionado = Proyectos.FirstOrDefault(p => p.Id == actual) ?? Proyectos.FirstOrDefault();
    }

    partial void OnProyectoSeleccionadoChanged(OpcionDoblaje? value) => Mostrar(value is null ? null : _almacen?.Abrir(value.Id));

    private static Brush ColorDe(int hablante) => Colores[(Math.Max(hablante, 1) - 1) % Colores.Length];

    private void Mostrar(ProyectoDoblaje? p)
    {
        _cargando = true;
        _proyecto = p;
        Frases.Clear();
        Hablantes.Clear();
        if (p is not null && _almacen is not null)
        {
            foreach (var h in p.ListaHablantes)
            {
                Hablantes.Add(new FilaHablante(h, Path.Combine(_almacen.Trabajo(p.Id), $"referencia_{h.Id}.wav"), ColorDe(h.Id),
                    HablanteCambiado, (origen, destino) => _ = UnirAsync(origen, destino)));
            }
            foreach (var h in Hablantes)
            {
                foreach (var otra in Hablantes.Where(o => o != h))
                    h.Otras.Add(otra);
            }
            foreach (var f in p.ListaFrases)
            {
                Frases.Add(new FilaFrase(f, Path.Combine(_almacen.Frases(p.Id), $"{f.Id:000}.wav"), ColorDe(f.Hablante),
                    TraduccionCambiada, HablanteDeFraseCambiado));
            }
            VozOriginalDeFondo = p.VozOriginalDeFondo;
            CarpetaSalida = _almacen.SalidaDe(p);
        }
        else
        {
            CarpetaSalida = null;
        }
        ActualizarResumen();
        ActualizarSalida();
        ActualizarArchivos();
        _cargando = false;
    }

    /// <summary>El nombre con que se exporta y el botón «Ver el vídeo doblado» (siempre que exista, también al volver a abrirlo).</summary>
    private void ActualizarSalida()
    {
        if (_proyecto is not { } p || _almacen is null)
        {
            TextoSalida = VideoExportado = null;
            return;
        }
        TextoSalida = T("Se guarda como «{0} ({1})» en vídeo (.mp4), audio (.wav) y subtítulos (.srt).",
            Core.Textos.NombreDeArchivo(p.Nombre, "doblaje"), T("castellano"));
        VideoExportado = File.Exists(_almacen.Exportado(p, "mp4")) ? _almacen.Exportado(p, "mp4") : null;
    }

    /// <summary>Lo que ocupa cada parte del doblaje (tarjeta «Archivos del proyecto»).</summary>
    private void ActualizarArchivos()
    {
        Archivos.Clear();
        if (_proyecto is not { } p || _almacen is null)
        {
            Espacio = null;
            TituloArchivos = AvisoVideo = null;
            return;
        }
        var e = new ArchivosDoblaje(_almacen).Medir(p);
        Espacio = e;
        TituloArchivos = T("Archivos del proyecto · {0}", EspacioViewModel.Tamano(e.Total));
        Archivos.Add(new FilaArchivos(T("Lo exportado"), EspacioViewModel.Tamano(e.Exportado),
            T("El vídeo, el audio y los subtítulos en castellano, en «Guardar en». Desde aquí no se borran nunca.")));
        Archivos.Add(new FilaArchivos(T("Frases dobladas"), EspacioViewModel.Tamano(e.Frases),
            T("Cada frase con su voz nueva y la voz original de cada persona. Rehacerlas es lo que más tarda.")));
        Archivos.Add(new FilaArchivos(T("Voz y fondo separados"), EspacioViewModel.Tamano(e.Separado),
            T("Hacen falta para exportar y retocar. Si los quitas, se vuelven a sacar del vídeo original (unos minutos).")));
        Archivos.Add(new FilaArchivos(T("Audio sacado del vídeo"), EspacioViewModel.Tamano(e.Prescindible),
            T("Ya no hace falta una vez separada la voz: se puede quitar sin perder nada.")));
        AvisoVideo = e.HayVideo
            ? null
            : T("No se encuentra el vídeo original ({0}). Sin él no se puede volver a exportar ni rehacer lo que se quite. Si lo has movido, vuelve a ponerlo en su sitio.", p.Video);
    }

    partial void OnCarpetaSalidaChanged(string? value)
    {
        if (_cargando || _proyecto is null || _almacen is null)
            return;
        var ruta = value?.Trim().Trim('"');
        if (!string.IsNullOrEmpty(ruta) && !Path.IsPathFullyQualified(ruta))
        {
            Error = T("«{0}» no es una carpeta completa (por ejemplo, D:\\Vídeos\\Doblados). Usa «Examinar…» para elegirla.", ruta);
            Recolocar();
            return;
        }
        ruta = string.IsNullOrEmpty(ruta) ? null : Path.TrimEndingDirectorySeparator(ruta);
        // La carpeta de dentro del proyecto se guarda como «ninguna»: así sigue al proyecto si cambia la carpeta de datos.
        var elegida = ruta is null || string.Equals(ruta, _almacen.Salida(_proyecto.Id), StringComparison.OrdinalIgnoreCase) ? null : ruta;
        Error = null;
        _proyecto = _almacen.Guardar(_proyecto with { CarpetaSalida = elegida });
        if (elegida is not null)
            ajustes.Guardar(ajustes.Actual with { CarpetaDoblajes = elegida });
        if (ruta is null)
            Recolocar();
        ActualizarSalida();
        ActualizarArchivos();

        void Recolocar()
        {
            _cargando = true;
            CarpetaSalida = _almacen.SalidaDe(_proyecto);
            _cargando = false;
        }
    }

    [RelayCommand]
    private void ExaminarSalida()
    {
        if (_proyecto is null || _almacen is null)
            return;
        var actual = _almacen.SalidaDe(_proyecto);
        var dialogo = new OpenFolderDialog
        {
            Title = T("¿Dónde guardo el vídeo doblado?"),
            InitialDirectory = Directory.Exists(actual) ? actual : Environment.GetFolderPath(Environment.SpecialFolder.MyVideos),
        };
        if (dialogo.ShowDialog() == true)
            CarpetaSalida = dialogo.FolderName;
    }

    /// <summary>Quita el audio sacado del vídeo y los restos: no se pierde nada.</summary>
    [RelayCommand]
    private Task LiberarEspacioAsync() => LimpiarAsync(null, (a, p) =>
        (p, T("Liberado: {0}. Está en la papelera de Windows.", EspacioViewModel.Tamano(a.LiberarEspacio(p, APapelera)))));

    [RelayCommand]
    private Task QuitarSeparadoAsync() => LimpiarAsync(
        (T("Quitar la voz y el fondo separados"),
         T("Se liberan {0}. El guion, las frases dobladas y lo exportado se quedan. Si luego retocas una frase o vuelves a exportar, Calíope separará otra vez la voz del vídeo original (unos minutos).",
             EspacioViewModel.Tamano((Espacio?.Separado ?? 0) + (Espacio?.Prescindible ?? 0))),
         T("Quitar")),
        (a, p) => (p, T("Liberado: {0}. Está en la papelera de Windows.", EspacioViewModel.Tamano(a.QuitarSeparado(p, APapelera)))));

    [RelayCommand]
    private Task VolverAEmpezarAsync() => LimpiarAsync(
        (T("Volver a empezar"),
         T("Se quitará todo lo hecho en «{0}»: el guion, la traducción, las personas y las frases dobladas. Lo exportado y el vídeo original se quedan. Doblarlo otra vez tardará lo mismo que la primera.",
             _proyecto?.Nombre ?? ""),
         T("Volver a empezar")),
        (a, p) => (a.VolverAEmpezar(p, APapelera), T("Todo lo hecho está en la papelera de Windows. Pulsa «Doblar vídeo» para empezar de nuevo.")));

    private async Task LimpiarAsync((string Titulo, string Texto, string Boton)? confirmar,
        Func<ArchivosDoblaje, ProyectoDoblaje, (ProyectoDoblaje Proyecto, string Mensaje)> accion)
    {
        if (_proyecto is not { } p || _almacen is not { } almacen || Ocupado)
            return;
        if (confirmar is { } c)
        {
            var caja = new Wpf.Ui.Controls.MessageBox
            {
                Title = c.Titulo,
                Content = c.Texto,
                PrimaryButtonText = c.Boton,
                CloseButtonText = T("Cancelar"),
            };
            if (await caja.ShowDialogAsync() != Wpf.Ui.Controls.MessageBoxResult.Primary)
                return;
        }
        Reproductor.Detener();
        Error = null;
        Ocupado = true;
        try
        {
            var r = await Task.Run(() => accion(new ArchivosDoblaje(almacen), p));
            Mensaje = r.Mensaje;
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException or InvalidOperationException or OperationCanceledException)
        {
            Error = e.Message;
        }
        finally
        {
            Ocupado = false;
            Mostrar(almacen.Abrir(p.Id));
        }
    }

    /// <summary>A la papelera de Windows (archivo o carpeta), como en la página Espacio.</summary>
    private static void APapelera(string ruta)
    {
        if (Directory.Exists(ruta))
            FileSystem.DeleteDirectory(ruta, UIOption.OnlyErrorDialogs, RecycleOption.SendToRecycleBin);
        else if (File.Exists(ruta))
            FileSystem.DeleteFile(ruta, UIOption.OnlyErrorDialogs, RecycleOption.SendToRecycleBin);
    }

    private void ActualizarResumen()
    {
        if (_proyecto is not { } p)
        {
            Resumen = ResumenHablantes = null;
            return;
        }
        foreach (var h in Hablantes)
        {
            var suyas = p.ListaFrases.Where(f => f.Hablante == h.Id).ToList();
            h.Detalle = T("{0} frases · {1} de voz", suyas.Count, TimeSpan.FromSeconds(suyas.Sum(f => f.Hueco)).ToString(@"m\:ss"));
        }
        ResumenHablantes = Hablantes.Count switch
        {
            0 => null,
            1 => T("Calíope ha encontrado una persona en el vídeo. Si hablan varias y no las ha distinguido, pulsa «Volver a distinguir a las personas»."),
            _ => T("Calíope ha distinguido {0} personas: cada una se dobla con su propia voz. Ponles nombre, escucha su voz original y, si dos son la misma, únelas.", Hablantes.Count),
        };
        if (p.ListaFrases.Count == 0)
        {
            Resumen = T("Vídeo de {0}. Pulsa «Doblar vídeo» para empezar.", TimeSpan.FromSeconds(p.Duracion).ToString(@"m\:ss"));
            return;
        }
        var f = p.ListaFrases;
        Resumen = T("{0} frases · {1} caben · {2} justas · {3} no caben · {4} sin doblar", f.Count,
            f.Count(x => x.Encaje == EncajeFrase.Cabe), f.Count(x => x.Encaje == EncajeFrase.Justa),
            f.Count(x => x.Encaje == EncajeFrase.NoCabe), f.Count(x => x.Encaje == EncajeFrase.SinGenerar));
    }

    private void TraduccionCambiada(FilaFrase fila)
    {
        if (_cargando || _proyecto is null || _almacen is null)
            return;
        var f = _proyecto.ListaFrases.First(x => x.Id == fila.Id);
        if (f.Traduccion == fila.Traduccion)
            return;
        // Cambiar el texto deja la frase pendiente de volver a doblar (su huella ya no coincide).
        _proyecto = _almacen.Guardar(_proyecto.ConFrase(f with { Traduccion = fila.Traduccion, Encaje = EncajeFrase.SinGenerar }));
        fila.Actualizar(_proyecto.ListaFrases.First(x => x.Id == fila.Id));
        ActualizarResumen();
    }

    /// <summary>La frase pasa a otra persona: se doblará con su voz.</summary>
    private void HablanteDeFraseCambiado(FilaFrase fila)
    {
        if (_cargando || _proyecto is null || _almacen is null)
            return;
        var f = _proyecto.ListaFrases.First(x => x.Id == fila.Id);
        if (f.Hablante == fila.Hablante)
            return;
        _proyecto = _almacen.Guardar(_proyecto.ConFrase(f with { Hablante = fila.Hablante, Encaje = EncajeFrase.SinGenerar }));
        fila.Color = ColorDe(fila.Hablante);
        fila.Actualizar(_proyecto.ListaFrases.First(x => x.Id == fila.Id));
        ActualizarResumen();
    }

    /// <summary>Nombre o voz de pronunciación de una persona. Otra voz deja sus frases pendientes de volver a doblar.</summary>
    private void HablanteCambiado(FilaHablante fila)
    {
        if (_cargando || _proyecto is null || _almacen is null)
            return;
        var antes = _proyecto.ListaHablantes.First(h => h.Id == fila.Id);
        var ahora = antes with { Nombre = string.IsNullOrWhiteSpace(fila.Nombre) ? antes.Nombre : fila.Nombre.Trim(), VozPronunciacion = fila.VozPronunciacion };
        var p = _proyecto with { Hablantes = _proyecto.ListaHablantes.Select(h => h.Id == fila.Id ? ahora : h).ToList() };
        if (ahora.VozPronunciacion != antes.VozPronunciacion)
        {
            p = p with { Frases = p.ListaFrases.Select(f => f.Hablante == fila.Id ? f with { Encaje = EncajeFrase.SinGenerar } : f).ToList() };
            foreach (var f in Frases.Where(x => x.Hablante == fila.Id))
                f.Actualizar(p.ListaFrases.First(x => x.Id == f.Id));
        }
        _proyecto = _almacen.Guardar(p);
        // Los desplegables de las frases muestran el nombre: se refrescan.
        if (ahora.Nombre != antes.Nombre)
            Mostrar(_proyecto);
        else
            ActualizarResumen();
    }

    private async Task UnirAsync(FilaHablante origen, FilaHablante destino)
    {
        if (_cargando || _proyecto is null || Ocupado)
            return;
        var caja = new Wpf.Ui.Controls.MessageBox
        {
            Title = T("Unir personas"),
            Content = T("Las frases de «{0}» pasarán a «{1}» y se doblarán con su voz. ¿Son la misma persona?", origen.Nombre, destino.Nombre),
            PrimaryButtonText = T("Unir"),
            CloseButtonText = T("Cancelar"),
        };
        if (await caja.ShowDialogAsync() != Wpf.Ui.Controls.MessageBoxResult.Primary)
        {
            origen.UnirCon = null;
            return;
        }
        await using var sesion = await doblaje.AbrirAsync();
        Mostrar(sesion.Doblador.UnirHablantes(_proyecto, origen.Id, destino.Id));
        Mensaje = T("Unidas. Pulsa «Doblar vídeo» para rehacer sus frases con la misma voz.");
    }

    partial void OnVozOriginalDeFondoChanged(bool value)
    {
        if (!_cargando && _proyecto is not null && _almacen is not null)
            _proyecto = _almacen.Guardar(_proyecto with { VozOriginalDeFondo = value });
    }

    [RelayCommand]
    private void IrAComponentes() => navegacion.Navigate(typeof(PaginaComponentes));

    [RelayCommand]
    private async Task NuevoAsync()
    {
        var dialogo = new OpenFileDialog
        {
            Title = T("Elige el vídeo que quieres doblar"),
            Filter = T("Vídeos") + "|*.mp4;*.mov;*.mkv;*.webm;*.avi;*.m4v",
        };
        if (dialogo.ShowDialog() != true)
            return;
        Error = null;
        ErrorNuevo = null;
        try
        {
            var almacen = _almacen ??= await doblaje.AlmacenAsync();
            var duracion = await doblaje.DuracionAsync(dialogo.FileName);
            // Como en HandBrake: los doblajes nuevos se guardan donde el último (si esa carpeta sigue existiendo).
            var salida = ajustes.Actual.CarpetaDoblajes is { } c && Directory.Exists(c) ? c : null;
            var p = almacen.Crear(dialogo.FileName, duracion, salida);
            Proyectos.Insert(0, new OpcionDoblaje(p.Id, p.Nombre));
            ProyectoSeleccionado = Proyectos[0];
        }
        catch (Exception e) when (e is InvalidOperationException or IOException or System.ComponentModel.Win32Exception)
        {
            ErrorNuevo = e.Message;
        }
    }

    /// <summary>Por qué no se ha podido empezar un doblaje con el vídeo elegido (se ve aunque no haya ninguno abierto).</summary>
    [ObservableProperty] public partial string? ErrorNuevo { get; set; }

    /// <summary>Todo de una vez: guion, frases (solo las que falten o hayan cambiado) y exportación.</summary>
    [RelayCommand]
    private Task DoblarAsync() => TrabajarAsync(async (sesion, progreso, ct) =>
    {
        var p = await sesion.Doblador.PrepararAsync(_proyecto!, VozPorDefecto, progreso, ct);
        EnPantalla(() => Mostrar(p));
        p = await sesion.Doblador.GenerarAsync(p, RutaVoz, null, progreso, ct);
        EnPantalla(() => Mostrar(p));
        var r = await sesion.Doblador.ExportarAsync(p, progreso, ct);
        EnPantalla(() =>
        {
            VideoExportado = r.Video;
            Mensaje = T("Listo: el vídeo doblado está en {0}.", Path.GetDirectoryName(r.Video));
        });
    });

    /// <summary>Solo hasta el guion traducido, para revisarlo antes de generar las voces.</summary>
    [RelayCommand]
    private Task PrepararAsync() => TrabajarAsync(async (sesion, progreso, ct) =>
    {
        var p = await sesion.Doblador.PrepararAsync(_proyecto!, VozPorDefecto, progreso, ct);
        EnPantalla(() =>
        {
            Mostrar(p);
            Mensaje = T("Guion listo: revisa la traducción y las personas, y pulsa «Doblar vídeo».");
        });
    });

    /// <summary>Vuelve a distinguir quién habla (las traducciones se conservan).</summary>
    [RelayCommand]
    private Task DistinguirPersonasAsync() => TrabajarAsync(async (sesion, progreso, ct) =>
    {
        var p = await sesion.Doblador.DetectarHablantesAsync(_proyecto!, VozPorDefecto, progreso, ct);
        EnPantalla(() =>
        {
            Mostrar(p);
            Mensaje = p.ListaHablantes.Count == 1
                ? T("Solo se oye a una persona.")
                : T("Distinguidas {0} personas. Revisa sus nombres y pulsa «Doblar vídeo».", p.ListaHablantes.Count);
        });
    });

    [RelayCommand]
    private Task RegenerarAsync(FilaFrase fila) => TrabajarAsync(async (sesion, progreso, ct) =>
    {
        var p = await sesion.Doblador.GenerarAsync(_proyecto!, RutaVoz, [fila.Id], progreso, ct);
        EnPantalla(() =>
        {
            Mostrar(p);
            Mensaje = T("Frase rehecha. Pulsa «Doblar vídeo» para volver a exportar.");
        });
    });

    [RelayCommand]
    private void Escuchar(FilaFrase fila) => Alternar(fila.Archivo);

    /// <summary>La voz original de una persona (el tramo del que se clona su timbre).</summary>
    [RelayCommand]
    private void EscucharHablante(FilaHablante fila) => Alternar(fila.Referencia);

    private void Alternar(string archivo)
    {
        if (Reproductor.Sonando == archivo)
            Reproductor.Detener();
        else if (File.Exists(archivo))
            Reproductor.Reproducir(archivo);
    }

    [RelayCommand]
    private void Cancelar() => _cancelacion?.Cancel();

    [RelayCommand]
    private void AbrirCarpeta()
    {
        if (_proyecto is not null && _almacen is not null)
        {
            var carpeta = Directory.Exists(_almacen.SalidaDe(_proyecto)) ? _almacen.SalidaDe(_proyecto) : _almacen.CarpetaDe(_proyecto.Id);
            Process.Start(new ProcessStartInfo(carpeta) { UseShellExecute = true });
        }
    }

    [RelayCommand]
    private void AbrirVideo()
    {
        if (VideoExportado is not null && File.Exists(VideoExportado))
            Process.Start(new ProcessStartInfo(VideoExportado) { UseShellExecute = true });
    }

    [RelayCommand]
    private async Task BorrarAsync()
    {
        if (_proyecto is null || _almacen is null)
            return;
        var caja = new Wpf.Ui.Controls.MessageBox
        {
            Title = T("Borrar el doblaje"),
            Content = string.IsNullOrEmpty(_proyecto.CarpetaSalida)
                ? T("Se borrará el proyecto «{0}» con sus frases dobladas y lo exportado. El vídeo original no se toca.", _proyecto.Nombre)
                : T("Se borrará el proyecto «{0}» con sus frases dobladas. Lo exportado en {1} y el vídeo original no se tocan.", _proyecto.Nombre, _proyecto.CarpetaSalida),
            PrimaryButtonText = T("Borrar"),
            CloseButtonText = T("Cancelar"),
        };
        if (await caja.ShowDialogAsync() != Wpf.Ui.Controls.MessageBoxResult.Primary)
            return;
        Reproductor.Detener();
        _almacen.Borrar(_proyecto.Id);
        await CargarAsync();
    }

    /// <summary>El trabajo va en segundo plano; la lista de frases solo se toca desde la ventana.</summary>
    private static void EnPantalla(Action accion) => System.Windows.Application.Current.Dispatcher.Invoke(accion);

    private string RutaVoz(string? id) => doblaje.RutaVozAsync(id).GetAwaiter().GetResult();

    private async Task TrabajarAsync(Func<ServicioDoblaje.Sesion, IProgress<EventoDoblaje>, CancellationToken, Task> trabajo)
    {
        if (_proyecto is null || Ocupado)
            return;
        if (Faltan is not null)
        {
            Error = Faltan;
            return;
        }
        Reproductor.Detener();
        Error = null;
        Ocupado = true;
        Fraccion = 0;
        _cancelacion = new CancellationTokenSource();
        var progreso = new Progress<EventoDoblaje>(e =>
        {
            Mensaje = e.Mensaje;
            if (e.Fraccion is { } f)
                Fraccion = f;
        });
        try
        {
            await using var sesion = await doblaje.AbrirAsync();
            await Task.Run(() => trabajo(sesion, progreso, _cancelacion.Token));
        }
        catch (OperationCanceledException)
        {
            Mensaje = T("Cancelado. Lo hecho se conserva: puedes seguir cuando quieras.");
        }
        catch (Exception e)
        {
            Error = ServicioMotor.Explicar(e);
        }
        finally
        {
            Ocupado = false;
            _cancelacion.Dispose();
            _cancelacion = null;
            if (_proyecto is not null && _almacen?.Abrir(_proyecto.Id) is { } actual)
                Mostrar(actual);
        }
    }
}
