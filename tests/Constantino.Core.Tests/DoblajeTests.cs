using Constantino.Core.Doblaje;
using Constantino.Core.Instalaciones;
using Constantino.Core.Motores;

namespace Constantino.Core.Tests;

public sealed class DoblajeTests : IDisposable
{
    private readonly string _carpeta = Path.Combine(Path.GetTempPath(), "constantino-doblaje-" + Guid.NewGuid().ToString("N"));
    private readonly AlmacenDoblajes _almacen;
    private readonly MotoresFalsos _motores = new();
    private readonly TraductorFalso _traductor = new();
    private readonly AudioFalso _audio = new();
    private static readonly IProgress<EventoDoblaje> Sin = new ProgresoSincrono<EventoDoblaje>(_ => { });

    public DoblajeTests()
    {
        _almacen = new AlmacenDoblajes(Path.Combine(_carpeta, "Mis doblajes"));
        // El vídeo original tiene que existir para exportar (los falsos no lo leen).
        Directory.CreateDirectory(_carpeta);
        File.WriteAllText(Path.Combine(_carpeta, "v.mp4"), "");
    }

    private static void APapelera(string ruta)
    {
        if (Directory.Exists(ruta))
            Directory.Delete(ruta, recursive: true);
        else
            File.Delete(ruta);
    }

    public void Dispose()
    {
        try { Directory.Delete(_carpeta, recursive: true); } catch (IOException) { }
    }

    private Doblador Doblador() => new(_almacen, _motores, _traductor, _audio);

    private string RutaVoz(string? _) => Path.Combine(_carpeta, "mi-voz.wav");

    [Theory]
    [InlineData(2.0, 3.0, 1.0, EncajeFrase.Cabe)]
    [InlineData(3.6, 3.0, 1.2, EncajeFrase.Justa)]
    [InlineData(4.5, 3.0, 1.25, EncajeFrase.NoCabe)]
    public void Encaja_acelerando_hasta_un_maximo(double duracion, double hueco, double tempo, EncajeFrase encaje)
    {
        var r = Doblaje.Doblador.Encajar(duracion, hueco);

        Assert.Equal(tempo, r.Tempo, 3);
        Assert.Equal(encaje, r.Encaje);
    }

    [Fact]
    public void El_hueco_llega_hasta_la_frase_siguiente_o_el_final()
    {
        var p = new ProyectoDoblaje("p", "p", "v.mp4", 20, DateTimeOffset.Now, Frases:
        [
            new FraseDoblaje(1, 1, 1.0, 3.0, "a"),
            new FraseDoblaje(2, 1, 5.0, 6.0, "b"),
        ]);

        Assert.Equal(3.9, Doblaje.Doblador.HuecoDisponible(p, p.ListaFrases[0]), 3);
        Assert.Equal(14.9, Doblaje.Doblador.HuecoDisponible(p, p.ListaFrases[1]), 3);
    }

    [Fact]
    public void La_referencia_es_el_tramo_seguido_mas_largo_hasta_12_segundos()
    {
        var frases = new List<FraseDoblaje>
        {
            new(1, 1, 0, 2, "a"), new(2, 1, 10, 14, "b"), new(3, 1, 14.3, 18, "c"), new(4, 1, 18.2, 25, "d"), new(5, 1, 30, 33, "e"),
        };

        var (inicio, fin) = Doblaje.Doblador.ElegirReferencia(frases);

        // 14,3–25: el tramo seguido más largo que no pasa de 12 s (10–18 también es seguido, pero más corto).
        Assert.Equal(14.3, inicio, 3);
        Assert.Equal(25, fin, 3);
    }

    [Fact]
    public void La_referencia_de_una_persona_no_se_alarga_con_frases_de_otra()
    {
        var frases = new List<FraseDoblaje>
        {
            new(1, 1, 0, 3, "a"), new(2, 2, 3.2, 9, "b"), new(3, 1, 9.2, 11, "c"), new(4, 1, 11.2, 13, "d"),
        };

        Assert.Equal((9.2, 13.0), Doblaje.Doblador.ElegirReferencia(frases, 1));
        Assert.Equal((3.2, 9.0), Doblaje.Doblador.ElegirReferencia(frases, 2));
    }

    [Fact]
    public void Los_cambios_de_persona_cortan_y_cada_tramo_es_de_quien_mas_habla()
    {
        TurnoHablante[] turnos = [new(0, 4, 1), new(4.2, 6, 1), new(6.4, 9, 2), new(9.5, 12, 1)];

        Assert.Equal([6.2, 9.25], Doblaje.Doblador.CambiosDeHablante(turnos));
        Assert.Equal(2, Doblaje.Doblador.HablanteDe(turnos, 5.5, 8));
        Assert.Equal(1, Doblaje.Doblador.HablanteDe(turnos, 3, 6.6));
        // En un hueco sin nadie, la del turno más cercano.
        Assert.Equal(1, Doblaje.Doblador.HablanteDe(turnos, 12.5, 13));
        Assert.Equal(1, Doblaje.Doblador.HablanteDe([], 0, 1));
    }

    [Fact]
    public void Las_personas_se_numeran_por_orden_de_aparicion_y_solo_las_que_hablan()
    {
        var (frases, hablantes) = Doblaje.Doblador.Numerar(
            [new FraseDoblaje(1, 3, 0, 2, "a"), new FraseDoblaje(2, 1, 2.5, 4, "b"), new FraseDoblaje(3, 3, 5, 6, "c")], "voz");

        Assert.Equal([1, 2, 1], frases.Select(f => f.Hablante));
        Assert.Equal(["Persona 1", "Persona 2"], hablantes.Select(h => h.Nombre));
        Assert.All(hablantes, h => Assert.Equal("voz", h.VozPronunciacion));
        Assert.Equal((2.5, 4.0), (hablantes[1].ReferenciaInicio, hablantes[1].ReferenciaFin));
    }

    [Fact]
    public async Task Con_dos_personas_cada_frase_se_dobla_con_el_timbre_de_quien_la_dice()
    {
        _motores.Turnos = [new(0.4, 2.6, 1), new(2.9, 5.1, 2), new(5.9, 7.1, 1)];

        var p = await Doblador().PrepararAsync(_almacen.Crear(Path.Combine(_carpeta, "v.mp4"), 30), "mi-voz", Sin, CancellationToken.None);

        Assert.Equal([1, 2, 1], p.ListaFrases.Select(f => f.Hablante));
        Assert.Equal(["Persona 1", "Persona 2"], p.ListaHablantes.Select(h => h.Nombre));
        Assert.Equal([2.75, 5.5], _motores.Cortes);
        Assert.Equal([1, 2, 1], _traductor.Hablantes);
        Assert.True(File.Exists(Doblador().Referencia(p, 1)));
        Assert.True(File.Exists(Doblador().Referencia(p, 2)));

        await Doblador().GenerarAsync(p, RutaVoz, null, Sin, CancellationToken.None);
        Assert.Equal(["referencia_1.wav", "referencia_2.wav", "referencia_1.wav"], _motores.Sintesis.Select(s => Path.GetFileName(s.Timbre)));
    }

    [Fact]
    public async Task Se_puede_cambiar_la_persona_de_una_frase_y_unir_dos_personas()
    {
        _motores.Turnos = [new(0.4, 2.6, 1), new(2.9, 5.1, 2), new(5.9, 7.1, 1)];
        var d = Doblador();
        var p = await d.GenerarAsync(await d.PrepararAsync(_almacen.Crear(Path.Combine(_carpeta, "v.mp4"), 30), "mi-voz", Sin,
            CancellationToken.None), RutaVoz, null, Sin, CancellationToken.None);

        p = d.CambiarHablante(p, 3, 2);
        Assert.Equal(2, p.ListaFrases[2].Hablante);
        Assert.Equal(EncajeFrase.SinGenerar, p.ListaFrases[2].Encaje);
        p = await d.GenerarAsync(p, RutaVoz, null, Sin, CancellationToken.None);
        Assert.Equal("referencia_2.wav", Path.GetFileName(_motores.Sintesis[^1].Timbre));
        Assert.Equal(4, _motores.Sintesis.Count);

        // Eran la misma persona: todo pasa a la 1 y la referencia de la 2 sobra.
        p = d.UnirHablantes(p, 2, 1);
        Assert.Equal(1, Assert.Single(p.ListaHablantes).Id);
        Assert.All(p.ListaFrases, f => Assert.Equal(1, f.Hablante));
        Assert.False(File.Exists(d.Referencia(p, 2)));
        Assert.Single(_almacen.Abrir(p.Id)!.ListaHablantes);
        p = await d.GenerarAsync(p, RutaVoz, null, Sin, CancellationToken.None);
        Assert.Equal(6, _motores.Sintesis.Count);
    }

    [Fact]
    public async Task Un_doblaje_de_una_persona_puede_volver_a_distinguir_a_las_personas_sin_perder_la_traduccion()
    {
        var d = Doblador();
        var p = await d.PrepararAsync(_almacen.Crear(Path.Combine(_carpeta, "v.mp4"), 30), "mi-voz", Sin, CancellationToken.None);
        Assert.Single(p.ListaHablantes);
        p = _almacen.Guardar(p with { Hablantes = [p.ListaHablantes[0] with { Nombre = "Ana" }] });

        _motores.Turnos = [new(0, 2.6, 1), new(2.9, 5.1, 2), new(5.9, 7.1, 1)];
        p = await d.DetectarHablantesAsync(p, null, Sin, CancellationToken.None);

        Assert.Equal([1, 2, 1], p.ListaFrases.Select(f => f.Hablante));
        Assert.Equal(["es: Hello there.", "es: How are you?", "es: Bye."], p.ListaFrases.Select(f => f.Traduccion));
        Assert.Equal(2, p.ListaHablantes.Count);
        Assert.Equal("mi-voz", p.ListaHablantes[1].VozPronunciacion);
        Assert.True(File.Exists(d.Referencia(p, 2)));
        Assert.Equal(1, _motores.Transcripciones);
    }

    [Fact]
    public void Los_subtitulos_tienen_numero_tiempos_y_traduccion()
    {
        var srt = Doblaje.Doblador.Subtitulos([new FraseDoblaje(1, 1, 61.5, 64, "Hello", "Hola", EncajeFrase.Cabe, Duracion: 1.25)]);

        Assert.Equal("1\r\n00:01:01,500 --> 00:01:02,750\r\nHola\r\n\r\n", srt);
    }

    [Fact]
    public void No_admite_videos_de_mas_de_treinta_minutos()
    {
        var e = Assert.Throws<InvalidOperationException>(() => _almacen.Crear(Path.Combine(_carpeta, "largo.mp4"), 3905));
        Assert.Contains("65:05", e.Message);
        Assert.Equal("doce-minutos", _almacen.Crear(Path.Combine(_carpeta, "Doce minutos.mp4"), 741.9).Id);
        var p = _almacen.Crear(Path.Combine(_carpeta, "Mi vídeo.mp4"), 120);
        Assert.Equal(p, _almacen.Abrir(p.Id));
        Assert.Equal("mi-video", p.Id);
    }

    [Fact]
    public async Task Prepara_el_guion_traducido_y_lo_reanuda_sin_repetir()
    {
        var p = _almacen.Crear(Path.Combine(_carpeta, "v.mp4"), 30);

        p = await Doblador().PrepararAsync(p, "mi-voz", Sin, CancellationToken.None);

        Assert.Equal(FaseDoblaje.Traducido, p.Fase);
        Assert.Equal(["es: Hello there.", "es: How are you?", "es: Bye."], p.ListaFrases.Select(f => f.Traduccion));
        Assert.Equal("mi-voz", Assert.Single(p.ListaHablantes).VozPronunciacion);
        Assert.True(File.Exists(Doblador().Referencia(p, 1)));
        Assert.Equal(1, _motores.Separaciones);

        await Doblador().PrepararAsync(p, "mi-voz", Sin, CancellationToken.None);
        Assert.Equal(1, _motores.Separaciones);
        Assert.Equal(1, _motores.Transcripciones);
        Assert.Equal(1, _traductor.Tandas);
    }

    [Fact]
    public async Task Genera_encaja_y_solo_rehace_lo_que_cambia()
    {
        var p = await Doblador().PrepararAsync(_almacen.Crear(Path.Combine(_carpeta, "v.mp4"), 30), "mi-voz", Sin, CancellationToken.None);

        p = await Doblador().GenerarAsync(p, RutaVoz, null, Sin, CancellationToken.None);

        Assert.All(p.ListaFrases, f => Assert.NotEqual(EncajeFrase.SinGenerar, f.Encaje));
        Assert.All(p.ListaFrases, f => Assert.True(File.Exists(Doblador().ArchivoFrase(p, f.Id))));
        Assert.Equal(3, _motores.Sintesis.Count);
        Assert.All(_motores.Sintesis, s => Assert.EndsWith("referencia_1.wav", s.Timbre, StringComparison.Ordinal));

        // Sin cambios no se regenera nada; al cambiar una traducción, solo esa.
        await Doblador().GenerarAsync(p, RutaVoz, null, Sin, CancellationToken.None);
        Assert.Equal(3, _motores.Sintesis.Count);
        p = p.ConFrase(p.ListaFrases[1] with { Traduccion = "Otra" });
        await Doblador().GenerarAsync(p, RutaVoz, null, Sin, CancellationToken.None);
        Assert.Equal(4, _motores.Sintesis.Count);
        Assert.Equal("Otra", _motores.Sintesis[^1].Texto);
    }

    [Fact]
    public async Task Si_no_cabe_ni_acelerando_pide_una_frase_mas_corta()
    {
        var p = _almacen.Crear(Path.Combine(_carpeta, "v.mp4"), 30);
        p = _almacen.Guardar(p with
        {
            Fase = FaseDoblaje.Traducido,
            Hablantes = [new HablanteDoblaje(1, "H", null, 0, 1)],
            // La frase siguiente empieza en 1 s: el hueco de la primera es 0,9 s.
            Frases = [new FraseDoblaje(1, 1, 0, 0.8, "Hello", new string('x', 60)), new FraseDoblaje(2, 1, 1.0, 2.0, "Bye", "Adiós")],
        });
        Directory.CreateDirectory(_almacen.Trabajo(p.Id));
        File.WriteAllText(Doblador().Referencia(p, 1), "");

        p = await Doblador().GenerarAsync(p, RutaVoz, null, Sin, CancellationToken.None);

        Assert.Equal(2, _traductor.Acortadas);
        Assert.Equal(new string('x', 15), p.ListaFrases[0].Traduccion);
        Assert.Contains(_audio.Llamadas, l => l.StartsWith("tempo", StringComparison.Ordinal));
    }

    [Fact]
    public async Task Exporta_video_audio_y_subtitulos_con_la_voz_original_si_se_pide()
    {
        var p = await Doblador().PrepararAsync(_almacen.Crear(Path.Combine(_carpeta, "v.mp4"), 30), null, Sin, CancellationToken.None);
        p = await Doblador().GenerarAsync(p, RutaVoz, null, Sin, CancellationToken.None);
        p = _almacen.Guardar(p with { VozOriginalDeFondo = true });

        var r = await Doblador().ExportarAsync(p, Sin, CancellationToken.None);

        Assert.True(File.Exists(r.Subtitulos));
        Assert.Contains(_audio.Llamadas, l => l == "montar 3 con original");
        Assert.Contains(_audio.Llamadas, l => l.StartsWith("unir", StringComparison.Ordinal));
        Assert.EndsWith("(castellano).mp4", r.Video, StringComparison.Ordinal);
    }

    [Fact]
    public async Task Exporta_en_la_carpeta_elegida_en_guardar_en()
    {
        var salida = Path.Combine(_carpeta, "Mis vídeos doblados");
        var p = _almacen.Crear(Path.Combine(_carpeta, "v.mp4"), 30, salida);
        p = await Doblador().PrepararAsync(p, null, Sin, CancellationToken.None);
        p = await Doblador().GenerarAsync(p, RutaVoz, null, Sin, CancellationToken.None);

        var r = await Doblador().ExportarAsync(p, Sin, CancellationToken.None);

        Assert.Equal(salida, Path.GetDirectoryName(r.Video));
        Assert.True(File.Exists(r.Video));
        Assert.False(Directory.Exists(_almacen.Salida(p.Id)));
        Assert.Equal(salida, _almacen.Abrir(p.Id)!.CarpetaSalida);
        // Sin carpeta elegida, dentro del proyecto como siempre.
        Assert.Equal(_almacen.Salida("x"), _almacen.SalidaDe(_almacen.Crear(Path.Combine(_carpeta, "x.mp4"), 30, " ")));
    }

    [Fact]
    public async Task Liberar_espacio_conserva_guion_y_frases_y_lo_separado_se_rehace_al_exportar()
    {
        var p = await Doblador().PrepararAsync(_almacen.Crear(Path.Combine(_carpeta, "v.mp4"), 30), null, Sin, CancellationToken.None);
        p = await Doblador().GenerarAsync(p, RutaVoz, null, Sin, CancellationToken.None);
        await Doblador().ExportarAsync(p, Sin, CancellationToken.None);
        File.WriteAllText(Path.Combine(_almacen.Frases(p.Id), "002_bruto.wav"), "resto");
        var archivos = new ArchivosDoblaje(_almacen);
        var antes = archivos.Medir(p);
        Assert.True(antes.Prescindible > 0 && antes.Separado > 0 && antes.Frases > 0 && antes.Exportado > 0 && antes.HayVideo);

        // Liberar espacio: el audio sacado del vídeo y los restos; nada más.
        Assert.Equal(antes.Prescindible, archivos.LiberarEspacio(p, APapelera));
        Assert.False(File.Exists(Doblador().AudioOriginal(p)));
        Assert.True(File.Exists(Doblador().Voces(p)));
        Assert.Equal(0, archivos.Medir(p).Prescindible);

        // Quitar lo separado: se conservan el guion, las frases y las referencias.
        Assert.Equal(antes.Separado, archivos.QuitarSeparado(p, APapelera));
        Assert.False(File.Exists(Doblador().Voces(p)) || File.Exists(Doblador().Fondo(p)));
        Assert.True(File.Exists(Doblador().Referencia(p, 1)));
        Assert.Equal(antes.Frases, archivos.Medir(p).Frases);

        // Retocar y exportar después: vuelve a separar sin perder la traducción ni rehacer frases.
        p = await Doblador().GenerarAsync(_almacen.Abrir(p.Id)!, RutaVoz, null, Sin, CancellationToken.None);
        Assert.Equal(3, _motores.Sintesis.Count);
        await Doblador().ExportarAsync(p, Sin, CancellationToken.None);
        Assert.Equal(2, _motores.Separaciones);
        p = _almacen.Abrir(p.Id)!;
        Assert.Equal(FaseDoblaje.Traducido, p.Fase);
        Assert.All(p.ListaFrases, f => Assert.StartsWith("es: ", f.Traduccion, StringComparison.Ordinal));
        Assert.Equal(1, _motores.Transcripciones);
    }

    [Fact]
    public async Task Volver_a_empezar_deja_el_proyecto_nuevo_y_conserva_lo_exportado()
    {
        var p = await Doblador().PrepararAsync(_almacen.Crear(Path.Combine(_carpeta, "v.mp4"), 30), null, Sin, CancellationToken.None);
        p = await Doblador().GenerarAsync(p, RutaVoz, null, Sin, CancellationToken.None);
        var r = await Doblador().ExportarAsync(p, Sin, CancellationToken.None);

        p = new ArchivosDoblaje(_almacen).VolverAEmpezar(p, APapelera);

        Assert.Equal(FaseDoblaje.Nuevo, p.Fase);
        Assert.Empty(p.ListaFrases);
        Assert.Empty(p.ListaHablantes);
        Assert.Equal(p, _almacen.Abrir(p.Id));
        Assert.False(Directory.Exists(_almacen.Trabajo(p.Id)) || Directory.Exists(_almacen.Frases(p.Id)));
        Assert.True(File.Exists(r.Video));
    }

    [Fact]
    public async Task Sin_el_video_original_no_se_quita_lo_que_haria_falta_para_rehacerlo()
    {
        var video = Path.Combine(_carpeta, "movido.mp4");
        File.WriteAllText(video, "");
        var p = await Doblador().PrepararAsync(_almacen.Crear(video, 30), null, Sin, CancellationToken.None);
        File.Delete(video);
        var archivos = new ArchivosDoblaje(_almacen);

        Assert.False(archivos.Medir(p).HayVideo);
        Assert.Throws<InvalidOperationException>(() => archivos.QuitarSeparado(p, APapelera));
        Assert.Throws<InvalidOperationException>(() => archivos.VolverAEmpezar(p, APapelera));
        Assert.True(File.Exists(Doblador().Voces(p)));
        // El audio sacado sí sobra: la voz y el fondo ya están separados.
        Assert.True(archivos.LiberarEspacio(p, APapelera) > 0);
        p = await Doblador().GenerarAsync(p, RutaVoz, null, Sin, CancellationToken.None);
        var e = await Assert.ThrowsAsync<InvalidOperationException>(() => Doblador().ExportarAsync(p, Sin, CancellationToken.None));
        Assert.Contains("movido.mp4", e.Message);
    }

    [Fact]
    public void El_traductor_lee_ids_numericos_y_de_texto()
    {
        var f = TraductorLocal.LeerFrases("""{"frases": [{"id": 1, "es": "Hola"}, {"id": "2", "es": "Adiós"}, {"es": "sin id"}]}""");

        Assert.Equal(new Dictionary<int, string> { [1] = "Hola", [2] = "Adiós" }, f);
    }

    [Fact]
    public void La_intensidad_copia_la_expresion_del_original_respecto_a_su_misma_persona()
    {
        var frases = new List<FraseDoblaje>
        {
            new(1, 1, 0, 2, "normal"), new(2, 1, 2, 4, "gritando"), new(3, 1, 4, 6, "en voz baja"), new(4, 1, 6, 8, "susurrando"),
            new(5, 2, 8, 10, "otra persona, más alta de por sí"),
        };
        var prosodia = new List<ProsodiaTramo>
        {
            new(-20, 120, 5, 0.7), new(-12, 160, 9, 0.7), new(-27, 110, 3, 0.7), new(-30, 0, 0, 0.1), new(-10, 200, 5, 0.7),
        };
        var i = Constantino.Core.Doblaje.Doblador.Intensidades(frases, prosodia);
        Assert.Equal(Constantino.Core.Doblaje.Doblador.IntensidadNormal, i[0], 2);
        Assert.True(i[1] > 0.7);
        Assert.True(i[2] < 0.4);
        Assert.Equal(0.3, i[3], 2);
        // Comparada con su propia media, no con la de los demás: la única frase de la persona 2 es «normal».
        Assert.Equal(Constantino.Core.Doblaje.Doblador.IntensidadNormal, i[4], 2);
    }

    private sealed class MotoresFalsos : IMotoresDoblaje
    {
        public int Separaciones, Transcripciones;
        public List<(string Texto, string Pronunciacion, string Timbre)> Sintesis { get; } = [];
        /// <summary>Por defecto habla una sola persona todo el rato.</summary>
        public IReadOnlyList<TurnoHablante> Turnos { get; set; } = [new(0, 30, 1)];
        public IReadOnlyList<double> Cortes { get; private set; } = [];

        public Task<IReadOnlyList<TurnoHablante>> DetectarHablantesAsync(string voces, CancellationToken ct) => Task.FromResult(Turnos);

        public Task SepararAsync(string audio, string voces, string fondo, CancellationToken ct)
        {
            Separaciones++;
            File.WriteAllText(voces, "v");
            File.WriteAllText(fondo, "f");
            return Task.CompletedTask;
        }

        public Task<IReadOnlyList<TramoTranscrito>> TranscribirAsync(string voces, string idioma, IReadOnlyList<double> cortes, CancellationToken ct)
        {
            Transcripciones++;
            Cortes = cortes;
            return Task.FromResult<IReadOnlyList<TramoTranscrito>>(
                [new(0.5, 2.5, "Hello there."), new(3.0, 5.0, "How are you?"), new(6.0, 7.0, "Bye.")]);
        }

        public List<double?> Intensidades { get; } = [];

        public Task<IReadOnlyList<ProsodiaTramo>> ProsodiaAsync(string audio, IReadOnlyList<TramoAudio> tramos, CancellationToken ct) =>
            Task.FromResult<IReadOnlyList<ProsodiaTramo>>([.. tramos.Select((t, i) => new ProsodiaTramo(i == 0 ? -10 : -20, 120, 5, 0.7))]);

        public Task<double> SintetizarAsync(string texto, string pronunciacion, string timbre, string salida, int semilla, double? intensidad,
            CancellationToken ct)
        {
            Intensidades.Add(intensidad);
            Sintesis.Add((texto, pronunciacion, timbre));
            File.WriteAllText(salida, texto);
            return Task.FromResult(texto.Length / 14.0);
        }
    }

    private sealed class TraductorFalso : ITraductorDoblaje
    {
        public int Tandas, Acortadas;
        public List<int> Hablantes { get; } = [];

        public Task<IReadOnlyDictionary<int, string>> TraducirAsync(IReadOnlyList<FraseATraducir> frases, CancellationToken ct,
            Action<IReadOnlyDictionary<int, string>>? alTerminarTanda = null)
        {
            Tandas++;
            Hablantes.AddRange(frases.Select(f => f.Hablante));
            return Task.FromResult<IReadOnlyDictionary<int, string>>(frases.ToDictionary(f => f.Id, f => "es: " + f.Original));
        }

        public Task<string> AcortarAsync(string original, string traduccion, int maxCaracteres, CancellationToken ct)
        {
            Acortadas++;
            return Task.FromResult(traduccion[..(traduccion.Length / 2)]);
        }
    }

    private sealed class AudioFalso : IAudioDoblaje
    {
        public List<string> Llamadas { get; } = [];

        public Task ExtraerAudioAsync(string video, string wav, CancellationToken ct) => Escribir(wav, "extraer");
        public Task RecortarAsync(string wav, double inicio, double fin, string salida, CancellationToken ct) => Escribir(salida, $"recortar {inicio}-{fin}");
        public Task CambiarTempoAsync(string wav, string salida, double tempo, CancellationToken ct) => Escribir(salida, $"tempo {tempo:0.00}");

        public Task MontarAsync(string fondo, string? vozOriginal, IReadOnlyList<(double Inicio, string Archivo)> frases, double duracion,
            string salida, CancellationToken ct) =>
            Escribir(salida, $"montar {frases.Count}{(vozOriginal is null ? "" : " con original")}");

        public Task UnirAsync(string video, string audio, string salida, CancellationToken ct) => Escribir(salida, "unir");

        private Task Escribir(string ruta, string llamada)
        {
            Llamadas.Add(llamada);
            Directory.CreateDirectory(Path.GetDirectoryName(ruta)!);
            File.WriteAllText(ruta, llamada);
            return Task.CompletedTask;
        }
    }
}
