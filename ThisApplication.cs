// Revit 2025 · Módulo de aplicación EJE en C#
//
// Reemplaza el contenido de ThisApplication.cs con este archivo completo.
// Conserva ThisApplication.Designer.cs, que contiene la otra parte de la clase.
// Si agregaste AsignarEjes.cs de la versión anterior al módulo, retíralo.
//
// En EJE.csproj, comprueba que el PropertyGroup tenga estas propiedades:
// <TargetFramework>net8.0-windows</TargetFramework>
// <UseWPF>true</UseWPF>
// Conserva las demás propiedades y referencias que generó Revit.
//
// Compila el módulo y ejecuta EJE → AsignarEjes en el Administrador de macros.
//
// Para calcular, elige al menos dos ejes rectos en cada una de dos direcciones.
// La vista previa usa la caja envolvente del elemento en planta. Si no cabe
// dentro de la retícula elegida, indica la celda más cercana a su centro.

#nullable enable

using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Interop;
using R = Autodesk.Revit.DB;
using UI = Autodesk.Revit.UI;

namespace EJE;

[Autodesk.Revit.Attributes.Transaction(Autodesk.Revit.Attributes.TransactionMode.Manual)]
[R.Macros.AddInId("CE1FBC39-FE17-4402-A4BF-91460FE0233A")]
public partial class ThisApplication
{
    private void Module_Startup(object? sender, EventArgs e)
    {
    }

    private void Module_Shutdown(object? sender, EventArgs e)
    {
    }

    public void AsignarEjes()
    {
        MacroEjes2025.Ejecutar(ActiveUIDocument, MainWindowHandle);
    }
}

internal static class MacroEjes2025
{
    private const string NombreParametro = "EJES";
    private const double Tolerancia = 0.001; // Pies internos (≈ 0,3 mm).
    private static readonly double SenoParalelo = Math.Sin(Math.PI / 3600); // 0,05°.

    internal static void Ejecutar(UI.UIDocument? documentoUi, IntPtr ventanaRevit)
    {
        if (documentoUi == null || documentoUi.Document is not R.Document documento ||
            documento.IsFamilyDocument || documento.IsReadOnly)
        {
            UI.TaskDialog.Show(NombreParametro, "Abre un proyecto editable de Revit.");
            return;
        }

        try
        {
            var categorias = ObtenerCategorias(documento);
            if (categorias.Count == 0)
            {
                UI.TaskDialog.Show(NombreParametro, "El proyecto no contiene categorías de modelo con elementos y parámetros de proyecto.");
                return;
            }

            var ejes = new List<Eje>();
            ObtenerEjes(documento, R.Transform.Identity, "Modelo activo", ejes, new HashSet<R.Document>());
            var ventana = new Ventana(categorias, ejes, documentoUi.Selection.GetElementIds());
            if (ventanaRevit != IntPtr.Zero)
                new WindowInteropHelper(ventana).Owner = ventanaRevit;

            if (ventana.ShowDialog() == true && ventana.Categoria is CategoriaElementos elegida)
                Guardar(documento, elegida.Categoria, ventana.Resultados);
        }
        catch (Exception error)
        {
            UI.TaskDialog.Show(NombreParametro, error.Message);
        }
    }

    private static List<CategoriaElementos> ObtenerCategorias(R.Document documento)
    {
        using var recolectorInstancias = new R.FilteredElementCollector(documento);
        using var recolectorTipos = new R.FilteredElementCollector(documento);
        var instancias = recolectorInstancias.WhereElementIsNotElementType()
            .Where(CategoriaCompatible).ToLookup(elemento => elemento.Category.Id);
        var tipos = recolectorTipos.WhereElementIsElementType().Cast<R.ElementType>()
            .Where(CategoriaCompatible).ToLookup(tipo => tipo.Category.Id);
        var categorias = new List<CategoriaElementos>();

        foreach (R.ElementId id in instancias.Select(grupo => grupo.Key).Union(tipos.Select(grupo => grupo.Key)))
        {
            var porTipo = instancias[id].ToLookup(elemento => elemento.GetTypeId());
            var filas = new List<TipoElementos>();
            foreach (R.ElementId idTipo in tipos[id].Select(tipo => tipo.Id).Union(porTipo.Select(grupo => grupo.Key)))
            {
                var tipo = idTipo == R.ElementId.InvalidElementId ? null : documento.GetElement(idTipo) as R.ElementType;
                filas.Add(new TipoElementos(tipo, porTipo[idTipo]));
            }

            R.Category categoria = (instancias[id].FirstOrDefault() ?? tipos[id].First()).Category;
            categorias.Add(new CategoriaElementos(categoria,
                filas.OrderBy(tipo => tipo.Etiqueta, StringComparer.CurrentCultureIgnoreCase).ToList()));
        }

        return categorias.OrderBy(categoria => categoria.Categoria.Name, StringComparer.CurrentCultureIgnoreCase).ToList();

        static bool CategoriaCompatible(R.Element elemento) => elemento.Category is R.Category categoria &&
            categoria.CategoryType == R.CategoryType.Model && categoria.AllowsBoundParameters;
    }

    private static void ObtenerEjes(R.Document documento, R.Transform aModelo, string origen,
        List<Eje> resultado, HashSet<R.Document> recorrido)
    {
        if (!recorrido.Add(documento))
            return;

        try
        {
            using var multisegmento = new R.FilteredElementCollector(documento);
            var segmentos = new HashSet<R.ElementId>();
            foreach (var eje in multisegmento.OfClass(typeof(R.MultiSegmentGrid)).Cast<R.MultiSegmentGrid>())
            {
                segmentos.UnionWith(eje.GetGridIds());
                resultado.Add(new Eje(eje.Name, origen, "multisegmento"));
            }

            using var ejes = new R.FilteredElementCollector(documento);
            foreach (var eje in ejes.OfClass(typeof(R.Grid)).Cast<R.Grid>())
            {
                if (segmentos.Contains(eje.Id))
                    continue;

                if (eje.Curve is R.Line linea)
                {
                    var punto = new Vector(aModelo.OfPoint(linea.Origin));
                    var direccion = new Vector(aModelo.OfVector(linea.Direction));

                    if (direccion.LongitudCuadrada > 1e-12)
                    {
                        resultado.Add(new Eje(eje.Name, origen, punto, direccion.Unitario()));
                        continue;
                    }
                }

                resultado.Add(new Eje(eje.Name, origen, "sin traza recta en planta"));
            }

            using var vinculos = new R.FilteredElementCollector(documento);
            foreach (var vinculo in vinculos.OfClass(typeof(R.RevitLinkInstance)).Cast<R.RevitLinkInstance>())
            {
                R.Document? vinculado = vinculo.GetLinkDocument();
                if (vinculado == null)
                    continue;

                var tipo = documento.GetElement(vinculo.GetTypeId()) as R.RevitLinkType;
                if (recorrido.Count > 1 && tipo?.AttachmentType != R.AttachmentType.Attachment)
                    continue;

                string ruta = $"{origen} › {vinculado.Title} [{vinculo.Id.Value}]";
                ObtenerEjes(vinculado, aModelo.Multiply(vinculo.GetTotalTransform()), ruta, resultado, recorrido);
            }
        }
        finally
        {
            recorrido.Remove(documento);
        }
    }

    private static void Guardar(R.Document documento, R.Category categoria, IReadOnlyList<Resultado> resultados)
    {
        var calculados = resultados.Where(fila => fila.Valor != null).ToList();
        using var transaccion = new R.Transaction(documento, "Asignar ejes a elementos");
        if (transaccion.Start() != R.TransactionStatus.Started)
            throw new InvalidOperationException("No se pudo iniciar la transacción de EJES.");

        int guardados = 0;
        int omitidos = resultados.Count - calculados.Count;

        try
        {
            R.InternalDefinition definicion = PrepararParametro(documento, categoria);
            foreach (Resultado fila in calculados)
            {
                R.Element elemento = fila.Elemento.Elemento;
                R.Parameter? parametro = elemento.get_Parameter(definicion);
                bool grupoFijo = elemento.GroupId != R.ElementId.InvalidElementId && !definicion.VariesAcrossGroups;

                if (parametro == null || parametro.IsReadOnly || grupoFijo ||
                    elemento.GetParameters(NombreParametro).Count != 1)
                {
                    omitidos++;
                    continue;
                }

                if (parametro.AsString() != fila.Valor && !parametro.Set(fila.Valor))
                    throw new InvalidOperationException($"Revit rechazó el valor de EJES para el elemento {elemento.Id.Value}.");

                guardados++;
            }

            if (guardados == 0)
            {
                transaccion.RollBack();
                UI.TaskDialog.Show(NombreParametro, "No hubo elementos editables con un resultado y un parámetro EJES inequívoco.");
                return;
            }

            if (transaccion.Commit() != R.TransactionStatus.Committed)
                throw new InvalidOperationException("Revit no confirmó la transacción de EJES.");
        }
        catch
        {
            if (transaccion.GetStatus() == R.TransactionStatus.Started)
                transaccion.RollBack();
            throw;
        }

        UI.TaskDialog.Show(NombreParametro, $"Elementos con EJES asignado: {guardados}\nOmitidos: {omitidos}");
    }

    private static R.InternalDefinition PrepararParametro(R.Document documento, R.Category categoria)
    {
        R.BindingMap mapa = documento.ParameterBindings;
        R.InternalDefinition? existente = null;
        var categorias = new Dictionary<R.ElementId, R.Category>();
        using (R.DefinitionBindingMapIterator iterador = mapa.ForwardIterator())
        {
            while (iterador.MoveNext())
            {
                if (!string.Equals(iterador.Key.Name, NombreParametro, StringComparison.OrdinalIgnoreCase))
                    continue;

                if (iterador.Key is not R.InternalDefinition actual ||
                    actual.Name != NombreParametro ||
                    !actual.GetDataType().Equals(R.SpecTypeId.String.Text) ||
                    iterador.Current is not R.InstanceBinding asociacion ||
                    (existente != null && existente.Id != actual.Id))
                {
                    throw new InvalidOperationException("Ya existe un parámetro de proyecto EJES incompatible o ambiguo. Se requiere uno de texto y de instancia.");
                }

                existente = actual;
                foreach (R.Category asociada in asociacion.Categories)
                    categorias[asociada.Id] = asociada;
            }
        }

        if (existente != null && categorias.ContainsKey(categoria.Id))
            return existente;

        var aplicacion = documento.Application;
        R.CategorySet conjunto = aplicacion.Create.NewCategorySet();
        foreach (R.Category asociada in categorias.Values)
            conjunto.Insert(asociada);
        conjunto.Insert(categoria);
        R.InstanceBinding vinculo = aplicacion.Create.NewInstanceBinding(conjunto);

        if (existente == null)
        {
            Guid guid = CrearParametro(documento, vinculo);
            documento.Regenerate();
            R.InternalDefinition? nueva = R.SharedParameterElement.Lookup(documento, guid)?.GetDefinition();
            if (nueva == null)
                throw new InvalidOperationException("No se encontró el parámetro EJES después de crearlo.");
            nueva.SetAllowVaryBetweenGroups(documento, true);
            return nueva;
        }

        // ReInsert reconstruye la asociación. Guarda los textos previos por si Revit los borra.
        var valoresPrevios = new Dictionary<R.ElementId, string>();
        if (categorias.Count > 0)
        {
            using var recolector = new R.FilteredElementCollector(documento);
            var filtro = new R.ElementMulticategoryFilter(categorias.Keys.ToList());
            foreach (R.Element elemento in recolector.WhereElementIsNotElementType().WherePasses(filtro))
            {
                string? texto = elemento.get_Parameter(existente)?.AsString();
                if (!string.IsNullOrEmpty(texto))
                    valoresPrevios.Add(elemento.Id, texto);
            }
        }

        bool variaba = existente.VariesAcrossGroups;
        R.ElementId id = existente.Id;
        if (!mapa.ReInsert(existente, vinculo, existente.GetGroupTypeId()))
            throw new InvalidOperationException("Revit no pudo agregar esta categoría al parámetro EJES.");

        documento.Regenerate();
        var actualizado = (documento.GetElement(id) as R.ParameterElement)?.GetDefinition();
        if (actualizado == null)
            throw new InvalidOperationException("No se pudo conservar la definición existente de EJES.");

        if (actualizado.VariesAcrossGroups != variaba)
            actualizado.SetAllowVaryBetweenGroups(documento, variaba);

        foreach (var previo in valoresPrevios)
        {
            R.Parameter? parametro = documento.GetElement(previo.Key)?.get_Parameter(actualizado);
            if (parametro?.AsString() == previo.Value)
                continue;

            if (parametro == null || parametro.IsReadOnly || !parametro.Set(previo.Value))
                throw new InvalidOperationException($"No se pudo conservar EJES en el elemento {previo.Key.Value}.");
        }

        return actualizado;
    }

    private static Guid CrearParametro(R.Document documento, R.InstanceBinding vinculo)
    {
        var aplicacion = documento.Application;
        string anterior = aplicacion.SharedParametersFilename;
        string temporal = Path.GetTempFileName();

        try
        {
            File.WriteAllText(temporal,
                "# This is a Revit shared parameter file.\r\n" +
                "# Do not edit manually.\r\n" +
                "*META\tVERSION\tMINVERSION\r\nMETA\t2\t1\r\n" +
                "*GROUP\tID\tNAME\r\n" +
                "*PARAM\tGUID\tNAME\tDATATYPE\tDATACATEGORY\tGROUP\tVISIBLE\tDESCRIPTION\tUSERMODIFIABLE\tHIDEWHENNOVALUE\r\n");

            aplicacion.SharedParametersFilename = temporal;
            R.DefinitionFile archivo = aplicacion.OpenSharedParameterFile();
            if (archivo == null)
                throw new InvalidOperationException("Revit no pudo abrir el archivo temporal de parámetros compartidos.");

            R.DefinitionGroup grupo = archivo.Groups.Create("Macro EJES");
            using var opciones = new R.ExternalDefinitionCreationOptions(NombreParametro, R.SpecTypeId.String.Text);
            var definicion = (R.ExternalDefinition)grupo.Definitions.Create(opciones);
            if (!documento.ParameterBindings.Insert(definicion, vinculo, R.GroupTypeId.IdentityData))
                throw new InvalidOperationException("Revit no pudo asociar EJES con la categoría elegida.");

            return definicion.GUID;
        }
        finally
        {
            aplicacion.SharedParametersFilename = anterior ?? string.Empty;
            File.Delete(temporal);
        }
    }

    private sealed class Ventana : Window
    {
        private readonly ComboBox _categorias = new();
        private readonly ListBox _tipos = ListaMultiple();
        private readonly ListBox _elementos = ListaMultiple();
        private readonly ListBox _ejes = ListaMultiple();
        private readonly ListBox _vistaPrevia = new();
        private readonly TextBlock _estado = new() { TextWrapping = TextWrapping.Wrap };
        private readonly Button _aplicar = new() { Content = "Guardar en EJES", IsEnabled = false, Padding = new Thickness(16, 7, 16, 7) };
        private readonly HashSet<R.ElementId> _preseleccion;
        private bool _actualizandoTipos;

        public CategoriaElementos? Categoria => _categorias.SelectedItem as CategoriaElementos;
        public IReadOnlyList<Resultado> Resultados { get; private set; } = Array.Empty<Resultado>();

        public Ventana(List<CategoriaElementos> categorias, List<Eje> ejes, ICollection<R.ElementId> preseleccion)
        {
            _preseleccion = new HashSet<R.ElementId>(preseleccion);
            Title = "Asignar ejes en Revit";
            Width = 1120;
            Height = 700;
            MinWidth = 750;
            MinHeight = 500;
            WindowStartupLocation = WindowStartupLocation.CenterOwner;

            var contenido = new System.Windows.Controls.Grid { Margin = new Thickness(16) };
            contenido.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });
            contenido.RowDefinitions.Add(new RowDefinition { Height = new GridLength(3, GridUnitType.Star) });
            contenido.RowDefinitions.Add(new RowDefinition { Height = new GridLength(2, GridUnitType.Star) });
            contenido.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });
            for (int columna = 0; columna < 3; columna++)
                contenido.ColumnDefinitions.Add(new ColumnDefinition());

            var categoria = new DockPanel { Margin = new Thickness(0, 0, 0, 10) };
            var titulo = new TextBlock { Text = "Categoría", Margin = new Thickness(0, 4, 12, 0) };
            DockPanel.SetDock(titulo, Dock.Left);
            categoria.Children.Add(titulo);
            categoria.Children.Add(_categorias);
            Ubicar(contenido, categoria, 0, 0, 3);
            Ubicar(contenido, PanelLista("Tipos", _tipos, true), 1, 0);
            Ubicar(contenido, PanelLista("Elementos del modelo activo", _elementos, true), 1, 1);
            Ubicar(contenido, PanelLista("Ejes del modelo y de vínculos cargados", _ejes, false), 1, 2);
            Ubicar(contenido, PanelLista("Vista previa de EJES", _vistaPrevia, false), 2, 0, 3);

            var previsualizar = new Button { Content = "Calcular vista previa", Padding = new Thickness(16, 7, 16, 7) };
            var cancelar = new Button { Content = "Cerrar", IsCancel = true, Padding = new Thickness(16, 7, 16, 7) };
            var acciones = new StackPanel { Orientation = Orientation.Horizontal, HorizontalAlignment = HorizontalAlignment.Right };
            acciones.Children.Add(previsualizar);
            _aplicar.Margin = new Thickness(8, 0, 8, 0);
            acciones.Children.Add(_aplicar);
            acciones.Children.Add(cancelar);
            var pie = new DockPanel { Margin = new Thickness(0, 8, 0, 0) };
            DockPanel.SetDock(acciones, Dock.Right);
            pie.Children.Add(acciones);
            _estado.Margin = new Thickness(0, 4, 12, 0);
            pie.Children.Add(_estado);
            Ubicar(contenido, pie, 3, 0, 3);
            Content = contenido;

            var estilo = new Style(typeof(ListBoxItem));
            estilo.Setters.Add(new Setter(IsEnabledProperty,
                new System.Windows.Data.Binding(nameof(Eje.Seleccionable))));
            _ejes.ItemContainerStyle = estilo;
            _ejes.ItemsSource = ejes.OrderBy(eje => eje.Origen, StringComparer.CurrentCultureIgnoreCase)
                .ThenBy(eje => eje.Nombre, StringComparer.CurrentCultureIgnoreCase).ToList();

            _categorias.SelectionChanged += (_, _) => CambiarCategoria();
            _tipos.SelectionChanged += (_, _) =>
            {
                if (!_actualizandoTipos)
                    ActualizarElementos(false);
            };
            _elementos.SelectionChanged += (_, _) => Invalidar();
            _ejes.SelectionChanged += (_, _) => Invalidar();
            previsualizar.Click += (_, _) => Calcular();
            _aplicar.Click += (_, _) => DialogResult = true;

            _categorias.ItemsSource = categorias;
            _categorias.SelectedItem = categorias.FirstOrDefault(c => c.Tipos.Any(t =>
                t.Instancias.Any(e => _preseleccion.Contains(e.Elemento.Id)))) ?? categorias[0];
        }

        private void CambiarCategoria()
        {
            _actualizandoTipos = true;
            _tipos.ItemsSource = Categoria?.Tipos;
            _tipos.SelectAll();
            _actualizandoTipos = false;
            ActualizarElementos(true);
        }

        private void ActualizarElementos(bool cambioCategoria)
        {
            var elegidos = cambioCategoria
                ? _preseleccion
                : new HashSet<R.ElementId>(_elementos.SelectedItems.Cast<ElementoFila>().Select(e => e.Elemento.Id));

            var visibles = _tipos.SelectedItems.Cast<TipoElementos>().SelectMany(tipo => tipo.Instancias).ToList();
            _elementos.ItemsSource = visibles;
            foreach (ElementoFila fila in visibles)
            {
                if (elegidos.Contains(fila.Elemento.Id))
                    _elementos.SelectedItems.Add(fila);
            }
            Invalidar();
        }

        private void Invalidar()
        {
            Resultados = Array.Empty<Resultado>();
            _vistaPrevia.ItemsSource = null;
            _aplicar.IsEnabled = false;
            _estado.Text = $"{_elementos.SelectedItems.Count} elementos y {_ejes.SelectedItems.Count} ejes seleccionados. " +
                "Elige dos direcciones de ejes rectos paralelos.";
        }

        private void Calcular()
        {
            Invalidar();
            if (_elementos.SelectedItems.Count == 0)
            {
                _estado.Text = "Selecciona al menos un elemento.";
                return;
            }

            try
            {
                var reticula = new Reticula(_ejes.SelectedItems.Cast<Eje>());
                Resultados = _elementos.SelectedItems.Cast<ElementoFila>()
                    .Select(elemento => new Resultado(elemento, reticula.Clasificar(elemento.Elemento)))
                    .ToList();
                _vistaPrevia.ItemsSource = Resultados;
                int calculados = Resultados.Count(fila => fila.Valor != null);
                _aplicar.IsEnabled = calculados > 0;
                _estado.Text = $"{calculados} resultados calculados de {Resultados.Count} elementos.";
            }
            catch (Exception error)
            {
                _estado.Text = error.Message;
            }
        }

        private static ListBox ListaMultiple()
        {
            return new ListBox { SelectionMode = SelectionMode.Multiple };
        }

        private static DockPanel PanelLista(string titulo, ListBox lista, bool permiteSeleccionMasiva)
        {
            var panel = new DockPanel { Margin = new Thickness(0, 0, 8, 8) };
            var encabezado = new TextBlock { Text = titulo, Margin = new Thickness(0, 0, 0, 5), TextWrapping = TextWrapping.Wrap };
            DockPanel.SetDock(encabezado, Dock.Top);
            panel.Children.Add(encabezado);

            if (permiteSeleccionMasiva)
            {
                var botones = new StackPanel { Orientation = Orientation.Horizontal, Margin = new Thickness(0, 4, 0, 0) };
                var todos = new Button { Content = "Todos", Padding = new Thickness(8, 2, 8, 2) };
                var ninguno = new Button { Content = "Ninguno", Margin = new Thickness(6, 0, 0, 0), Padding = new Thickness(8, 2, 8, 2) };
                todos.Click += (_, _) =>
                {
                    if (lista.Items.Count > 0)
                        lista.SelectAll();
                };
                ninguno.Click += (_, _) => lista.UnselectAll();
                botones.Children.Add(todos);
                botones.Children.Add(ninguno);
                DockPanel.SetDock(botones, Dock.Bottom);
                panel.Children.Add(botones);
            }

            panel.Children.Add(lista);
            return panel;
        }

        private static void Ubicar(System.Windows.Controls.Grid contenedor, UIElement control, int fila, int columna, int ancho = 1)
        {
            System.Windows.Controls.Grid.SetRow(control, fila);
            System.Windows.Controls.Grid.SetColumn(control, columna);
            System.Windows.Controls.Grid.SetColumnSpan(control, ancho);
            contenedor.Children.Add(control);
        }
    }

    private sealed class CategoriaElementos
    {
        public R.Category Categoria { get; }
        public List<TipoElementos> Tipos { get; }

        public CategoriaElementos(R.Category categoria, List<TipoElementos> tipos)
        {
            Categoria = categoria;
            Tipos = tipos;
        }

        public override string ToString() => Categoria.Name;
    }

    private sealed class TipoElementos
    {
        public string Etiqueta { get; }
        public List<ElementoFila> Instancias { get; }

        public TipoElementos(R.ElementType? tipo, IEnumerable<R.Element> instancias)
        {
            Etiqueta = tipo == null ? "Sin tipo" : $"{tipo.FamilyName} · {tipo.Name} [{tipo.Id.Value}]";
            Instancias = instancias.OrderBy(elemento => elemento.Id.Value)
                .Select(elemento => new ElementoFila(elemento, Etiqueta)).ToList();
        }

        public override string ToString() => $"{Etiqueta} ({Instancias.Count})";
    }

    private sealed class ElementoFila
    {
        public R.Element Elemento { get; }
        private readonly string _etiqueta;

        public ElementoFila(R.Element elemento, string tipo)
        {
            Elemento = elemento;
            _etiqueta = $"[{elemento.Id.Value}] {elemento.Name} · {tipo}";
        }

        public override string ToString() => _etiqueta;
    }

    private sealed class Resultado
    {
        public ElementoFila Elemento { get; }
        public string? Valor { get; }

        public Resultado(ElementoFila elemento, string? valor)
        {
            Elemento = elemento;
            Valor = valor;
        }

        public override string ToString() => $"{Elemento} → {Valor ?? "Sin extensión en planta. Se omitirá."}";
    }

    private sealed class Eje
    {
        public string Nombre { get; }
        public string Origen { get; }
        public Vector Punto { get; }
        public Vector Direccion { get; }
        public bool Seleccionable => _limitacion == null;
        private readonly string? _limitacion;

        public Eje(string nombre, string origen, Vector punto, Vector direccion)
        {
            Nombre = nombre;
            Origen = origen;
            Punto = punto;
            Direccion = direccion;
        }

        public Eje(string nombre, string origen, string limitacion)
        {
            Nombre = nombre;
            Origen = origen;
            _limitacion = limitacion;
        }

        public override string ToString()
        {
            return Seleccionable ? $"{Nombre} · {Origen}" : $"{Nombre} · {Origen} ({_limitacion})";
        }
    }

    private readonly struct Vector
    {
        public readonly double X;
        public readonly double Y;

        public Vector(double x, double y) { X = x; Y = y; }
        public Vector(R.XYZ punto) : this(punto.X, punto.Y) { }

        public double LongitudCuadrada => Producto(this);
        public double Producto(Vector otro) => X * otro.X + Y * otro.Y;
        public double Cruz(Vector otro) => X * otro.Y - Y * otro.X;
        public Vector Unitario() => this * (1 / Math.Sqrt(LongitudCuadrada));
        public Vector Normal() => new(-Y, X);

        public static Vector operator +(Vector a, Vector b) => new(a.X + b.X, a.Y + b.Y);
        public static Vector operator -(Vector a, Vector b) => new(a.X - b.X, a.Y - b.Y);
        public static Vector operator *(Vector a, double factor) => new(a.X * factor, a.Y * factor);
    }

    private sealed class FamiliaEjes
    {
        private readonly List<Eje> _ejes = new();
        private readonly List<Limite> _limites = new();

        public Vector Direccion => _ejes[0].Direccion;
        public Vector Normal { get; }
        public bool TieneCeldas => _limites.Count >= 2;
        public double Minimo => _limites[0].Posicion;
        public double Maximo => _limites[^1].Posicion;

        public FamiliaEjes(Eje eje)
        {
            _ejes.Add(eje);
            Vector normal = eje.Direccion.Normal();
            double signo = Math.Abs(normal.X) <= SenoParalelo ? normal.Y : normal.X;
            Normal = signo < 0 ? normal * -1 : normal;
        }

        public void Agregar(Eje eje) => _ejes.Add(eje);

        public void CrearLimites(Vector origen, HashSet<string> nombresRepetidos)
        {
            Vector normal = Normal;
            foreach (Eje eje in _ejes.OrderBy(e => normal.Producto(e.Punto - origen)))
            {
                double posicion = normal.Producto(eje.Punto - origen);
                if (_limites.Count == 0 || posicion - _limites[^1].Posicion > Tolerancia)
                    _limites.Add(new Limite(posicion));

                string etiqueta = nombresRepetidos.Contains(eje.Nombre) ? $"{eje.Nombre} [{eje.Origen}]" : eje.Nombre;
                _limites[^1].Nombres.Add(etiqueta);
            }
        }

        public string Describir(double minimo, double maximo)
        {
            int primero = BuscarCelda(minimo + Tolerancia);
            int ultimo = Math.Max(primero, BuscarCelda(maximo - Tolerancia));
            return $"{_limites[primero].Etiqueta} – {_limites[ultimo + 1].Etiqueta}";
        }

        private int BuscarCelda(double posicion)
        {
            int izquierda = 0;
            int derecha = _limites.Count - 1;
            while (derecha - izquierda > 1)
            {
                int medio = izquierda + (derecha - izquierda) / 2;
                if (_limites[medio].Posicion <= posicion)
                    izquierda = medio;
                else
                    derecha = medio;
            }
            return izquierda;
        }

        private sealed class Limite
        {
            public double Posicion { get; }
            public SortedSet<string> Nombres { get; } = new(StringComparer.CurrentCultureIgnoreCase);
            public string Etiqueta => string.Join(" = ", Nombres);

            public Limite(double posicion) => Posicion = posicion;
        }
    }

    private sealed class Reticula
    {
        private readonly FamiliaEjes _a;
        private readonly FamiliaEjes _b;
        private readonly Vector _origen;
        private readonly Vector[] _contorno;

        public Reticula(IEnumerable<Eje> seleccion)
        {
            var ejes = seleccion.Where(eje => eje.Seleccionable)
                .OrderBy(eje => eje.Origen, StringComparer.Ordinal)
                .ThenBy(eje => eje.Nombre, StringComparer.Ordinal).ToList();
            var familias = new List<FamiliaEjes>();
            foreach (Eje eje in ejes)
            {
                FamiliaEjes? familia = familias.FirstOrDefault(candidata => Math.Abs(candidata.Direccion.Cruz(eje.Direccion)) <= SenoParalelo);
                if (familia == null)
                    familias.Add(new FamiliaEjes(eje));
                else
                    familia.Agregar(eje);
            }

            if (familias.Count != 2)
                throw new InvalidOperationException("Selecciona ejes de dos direcciones. Dentro de cada dirección, los ejes deben ser paralelos.");

            var ordenadas = familias.OrderBy(familia => Math.Atan2(familia.Normal.Y, familia.Normal.X)).ToArray();
            _a = ordenadas[0];
            _b = ordenadas[1];
            if (Math.Abs(_a.Direccion.Cruz(_b.Direccion)) < Math.Sin(Math.PI / 180))
                throw new InvalidOperationException("Las dos direcciones deben cruzarse con un ángulo de al menos 1°.");

            _origen = ejes[0].Punto;
            var repetidos = new HashSet<string>(ejes.GroupBy(eje => eje.Nombre, StringComparer.OrdinalIgnoreCase)
                .Where(grupo => grupo.Count() > 1).Select(grupo => grupo.Key), StringComparer.OrdinalIgnoreCase);
            _a.CrearLimites(_origen, repetidos);
            _b.CrearLimites(_origen, repetidos);

            if (!_a.TieneCeldas || !_b.TieneCeldas)
                throw new InvalidOperationException("Selecciona dos ejes de posiciones distintas por cada dirección.");

            _contorno = new[]
            {
                Interseccion(_a.Minimo, _b.Minimo), Interseccion(_a.Maximo, _b.Minimo),
                Interseccion(_a.Maximo, _b.Maximo), Interseccion(_a.Minimo, _b.Maximo)
            };
        }

        public string? Clasificar(R.Element elemento)
        {
            R.BoundingBoxXYZ? caja = elemento.get_BoundingBox(null);
            if (caja == null || !caja.Enabled)
                return null;

            R.XYZ minimo = caja.Min;
            R.XYZ maximo = caja.Max;
            R.Transform transformacion = caja.Transform;
            var esquinas = new List<Vector>(8);
            foreach (double x in new[] { minimo.X, maximo.X })
            foreach (double y in new[] { minimo.Y, maximo.Y })
            foreach (double z in new[] { minimo.Z, maximo.Z })
                esquinas.Add(new Vector(transformacion.OfPoint(new R.XYZ(x, y, z))) - _origen);

            return Clasificar(esquinas);
        }

        private string? Clasificar(IReadOnlyList<Vector> esquinas)
        {
            if (esquinas.Any(punto => !double.IsFinite(punto.X) || !double.IsFinite(punto.Y)))
                return null;

            Vector normalA = _a.Normal;
            Vector normalB = _b.Normal;
            double[] sobreA = esquinas.Select(normalA.Producto).ToArray();
            double[] sobreB = esquinas.Select(normalB.Producto).ToArray();
            double minA = sobreA.Min(), maxA = sobreA.Max();
            double minB = sobreB.Min(), maxB = sobreB.Max();

            if (minA >= _a.Minimo - Tolerancia && maxA <= _a.Maximo + Tolerancia &&
                minB >= _b.Minimo - Tolerancia && maxB <= _b.Maximo + Tolerancia)
            {
                return $"{_a.Describir(minA, maxA)} / {_b.Describir(minB, maxB)}";
            }

            // El centro es el promedio de las esquinas. Si está fuera, su proyección
            // euclidiana sobre el contorno encuentra una celda exterior incluso en retículas oblicuas.
            double centroA = (minA + maxA) / 2;
            double centroB = (minB + maxB) / 2;
            Vector cercano = Interseccion(centroA, centroB);
            if (centroA < _a.Minimo || centroA > _a.Maximo || centroB < _b.Minimo || centroB > _b.Maximo)
                cercano = ProyectarAlContorno(cercano);

            double posicionA = normalA.Producto(cercano);
            double posicionB = normalB.Producto(cercano);
            return $"{_a.Describir(posicionA, posicionA)} / {_b.Describir(posicionB, posicionB)} (más cercano)";
        }

        private Vector Interseccion(double posicionA, double posicionB)
        {
            Vector a = _a.Normal;
            Vector b = _b.Normal;
            double determinante = a.Cruz(b);
            return new Vector((posicionA * b.Y - a.Y * posicionB) / determinante,
                (a.X * posicionB - posicionA * b.X) / determinante);
        }

        private Vector ProyectarAlContorno(Vector centro)
        {
            Vector cercano = _contorno[0];
            double mejorDistancia = double.PositiveInfinity;
            for (int i = 0; i < _contorno.Length; i++)
            {
                Vector inicio = _contorno[i];
                Vector lado = _contorno[(i + 1) % _contorno.Length] - inicio;
                double factor = Math.Clamp((centro - inicio).Producto(lado) / lado.LongitudCuadrada, 0, 1);
                Vector candidato = inicio + lado * factor;
                double distancia = (centro - candidato).LongitudCuadrada;
                if (distancia < mejorDistancia)
                {
                    mejorDistancia = distancia;
                    cercano = candidato;
                }
            }
            return cercano;
        }
    }
}
