// EstructuraPro para Revit 2027 · etapa 1: zapatas aisladas con su acero.
// Lee el diseño que manda EstructuraPro (JSON en metros) y crea en Revit:
//   · un tipo de zapata por cada tipo del cuadro (Z-1, Z-2…) con L, B y hz,
//   · cada zapata en su eje (centro de columna + excentricidad), en el nivel más bajo,
//   · la parrilla inferior: barras // L y // B con gancho, espaciamiento y diámetro del diseño,
//   · el cuadro de zapatas (tabla de planificación).
// Reimportar reemplaza lo creado antes por EstructuraPro (se reconoce por el comentario "EPRO:").
using System.Text.Json;
using Autodesk.Revit.Attributes;
using Autodesk.Revit.DB;
using Autodesk.Revit.DB.Structure;
using Autodesk.Revit.UI;

namespace EstructuraProRevit
{
    public class App : IExternalApplication
    {
        public Result OnStartup(UIControlledApplication app)
        {
            const string tab = "EstructuraPro";
            try { app.CreateRibbonTab(tab); } catch { }
            // paneles en el orden en que se construye: zapatas → vigas de cimentación → columnas → vigas → losas
            var panel = app.CreateRibbonPanel(tab, "1 · Cimentación");
            string dll = typeof(App).Assembly.Location;
            panel.AddItem(new PushButtonData("epZapatas", "Zapatas y solado\n(último envío)", dll, "EstructuraProRevit.CmdZapatas")
            { ToolTip = "Crea las zapatas con su parrilla y el solado de 10 cm desde el último diseño enviado por EstructuraPro." });
            panel.AddItem(new PushButtonData("epZapatasArchivo", "Zapatas\ndesde archivo…", dll, "EstructuraProRevit.CmdZapatasArchivo")
            { ToolTip = "Elige un archivo .json exportado por EstructuraPro." });
            panel.AddItem(new PushButtonData("epVigasCim", "Vigas de\ncimentación", dll, "EstructuraProRevit.CmdVigasCim")
            { ToolTip = "Crea las vigas de cimentación (conexión entre zapatas) con su acero desde el último envío." });
            var p2 = app.CreateRibbonPanel(tab, "2 · Superestructura");
            p2.AddItem(new PushButtonData("epColumnas", "Columnas\n(último envío)", dll, "EstructuraProRevit.CmdColumnas")
            { ToolTip = "Crea las columnas con varillas ancladas a la zapata y estribos desde el último envío." });
            p2.AddItem(new PushButtonData("epVigas", "Vigas\n(último envío)", dll, "EstructuraProRevit.CmdVigas")
            { ToolTip = "Crea las vigas con acero corrido, bastones, lateral y estribos desde el último envío." });
            p2.AddItem(new PushButtonData("epLosas", "Losas\n(último envío)", dll, "EstructuraProRevit.CmdLosas")
            { ToolTip = "Crea las losas por piso (aligeradas con viguetas y ladrillos, o macizas) con su acero." });
            var p3 = app.CreateRibbonPanel(tab, "3 · Vistas y todo");
            p3.AddItem(new PushButtonData("epTodo", "Construir todo\nen orden", dll, "EstructuraProRevit.CmdTodo")
            { ToolTip = "Zapatas → vigas de cimentación → columnas → vigas → losas → vistas, usando los últimos envíos." });
            p3.AddItem(new PushButtonData("epVistaAceros", "Vista 3D\naceros", dll, "EstructuraProRevit.CmdVistaAceros")
            { ToolTip = "Crea o actualiza la vista 3D-Aceros: hormigón translúcido y acero macizo y visible." });
            p3.AddItem(new PushButtonData("epDetalles", "Detalles\nde nudo", dll, "EstructuraProRevit.CmdDetalles")
            { ToolTip = "Una vista 3D por columna de la base: zapata, columna y vigas con su acero y etiquetas." });
            return Result.Succeeded;
        }
        public Result OnShutdown(UIControlledApplication app) => Result.Succeeded;

        // «Documentos» puede estar redirigido a OneDrive: se revisan las dos ubicaciones y se usa el envío más reciente
        public static string CarpetaEnvios => Path.GetDirectoryName(ArchivoEnvio());
        public static string ArchivoEnvio(string nombre = "zapatas.json")
        {
            var cand = new[]
            {
                Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.MyDocuments), "EstructuraPro", "revit", nombre),
                Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.UserProfile), "Documents", "EstructuraPro", "revit", nombre),
                Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.UserProfile), "OneDrive", "Documents", "EstructuraPro", "revit", nombre),
                Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.UserProfile), "OneDrive", "Documentos", "EstructuraPro", "revit", nombre),
            };
            var hay = cand.Where(File.Exists).OrderByDescending(File.GetLastWriteTimeUtc).FirstOrDefault();
            return hay ?? cand[0];
        }
    }

    [Transaction(TransactionMode.Manual)]
    public class CmdZapatas : IExternalCommand
    {
        public Result Execute(ExternalCommandData data, ref string message, ElementSet elements)
        {
            string f = App.ArchivoEnvio();
            if (!File.Exists(f))
            {
                Msg.Aviso("Todavía no hay un envío.\n\nEn EstructuraPro (programa de escritorio) abre Zapatas y pulsa «Enviar a Revit».\nSe busca en:\n" + f);
                return Result.Cancelled;
            }
            return Importador.Zapatas(data.Application.ActiveUIDocument, f);
        }
    }

    [Transaction(TransactionMode.Manual)]
    public class CmdZapatasArchivo : IExternalCommand
    {
        public Result Execute(ExternalCommandData data, ref string message, ElementSet elements)
        {
            var d = new FileOpenDialog("Diseño de EstructuraPro (*.json)|*.json") { Title = "Zapatas de EstructuraPro" };
            if (d.Show() != ItemSelectionDialogResult.Confirmed) return Result.Cancelled;
            string f = ModelPathUtils.ConvertModelPathToUserVisiblePath(d.GetSelectedModelPath());
            return Importador.Zapatas(data.Application.ActiveUIDocument, f);
        }
    }

    // ------------------------------------------------------------------ importación
    static class Importador
    {
        static double M(double m) => UnitUtils.ConvertToInternalUnits(m, UnitTypeId.Meters);
        static double D(JsonElement e, string k, double def = 0) => e.TryGetProperty(k, out var v) && v.ValueKind == JsonValueKind.Number ? v.GetDouble() : def;
        static string S(JsonElement e, string k, string def = "") => e.TryGetProperty(k, out var v) && v.ValueKind == JsonValueKind.String ? v.GetString() : def;

        public static Result Zapatas(UIDocument uidoc, string archivo)
        {
            var doc = uidoc.Document; var log = new List<string>();
            JsonElement raiz;
            try { raiz = JsonDocument.Parse(File.ReadAllText(archivo)).RootElement; }
            catch (Exception ex) { Msg.Aviso("No se pudo leer el archivo:\n" + ex.Message); return Result.Failed; }
            if (!raiz.TryGetProperty("zapatas", out var lista) || lista.GetArrayLength() == 0) { Msg.Aviso("El archivo no trae zapatas."); return Result.Cancelled; }
            double rec = D(raiz, "rec", 0.075), gancho = D(raiz, "gancho", 0.15), offTop = D(raiz, "nivelSuperior", 0);

            int creadas = 0, barras = 0;
            using (var t = new Transaction(doc, "EstructuraPro · zapatas"))
            {
                t.Start();
                var fo = t.GetFailureHandlingOptions(); fo.SetFailuresPreprocessor(new SinAvisos()); t.SetFailureHandlingOptions(fo);

                // 1. borrar lo de un envío anterior
                var viejas = new FilteredElementCollector(doc).OfCategory(BuiltInCategory.OST_StructuralFoundation).WhereElementIsNotElementType()
                    .Where(e => (e.get_Parameter(BuiltInParameter.ALL_MODEL_INSTANCE_COMMENTS)?.AsString() ?? "").StartsWith("EPRO:")).Select(e => e.Id).ToList();
                var solViejos = new FilteredElementCollector(doc).OfCategory(BuiltInCategory.OST_Floors).WhereElementIsNotElementType()
                    .Where(e => (e.get_Parameter(BuiltInParameter.ALL_MODEL_INSTANCE_COMMENTS)?.AsString() ?? "").StartsWith("EPRO:SOLADO")).Select(e => e.Id).ToList();
                if (solViejos.Count > 0) doc.Delete(solViejos);
                if (viejas.Count > 0) { doc.Delete(viejas); log.Add($"Reemplazadas {viejas.Count} zapatas del envío anterior."); }

                // 2. familia de zapata rectangular y nivel
                var baseSym = FamiliaZapata(doc, log);
                if (baseSym == null) { t.RollBack(); Msg.Aviso(string.Join("\n", log) + "\n\nCarga una familia de zapata aislada rectangular (Insertar → Cargar familia → Cimentación estructural) y vuelve a intentarlo."); return Result.Failed; }
                if (!baseSym.IsActive) { baseSym.Activate(); doc.Regenerate(); }
                var nivel = new FilteredElementCollector(doc).OfClass(typeof(Level)).Cast<Level>().OrderBy(l => l.Elevation).FirstOrDefault();
                if (nivel == null) { t.RollBack(); Msg.Aviso("El modelo no tiene niveles."); return Result.Failed; }

                // 3. tipos (uno por tipo del cuadro) y zapatas
                var tipos = new Dictionary<string, FamilySymbol>();
                foreach (var z in lista.EnumerateArray())
                {
                    string tipo = S(z, "tipo", "Z"), key = S(z, "key", tipo);
                    double L = D(z, "L"), B = D(z, "B"), hz = D(z, "hz", 0.6);
                    try
                    {
                        if (!tipos.TryGetValue(tipo, out var sym)) { sym = TipoZapata(doc, baseSym, tipo, L, B, hz, log); tipos[tipo] = sym; }
                        var p = new XYZ(M(D(z, "x") + D(z, "ox")), M(D(z, "y") + D(z, "oy")), nivel.Elevation);
                        var fi = doc.Create.NewFamilyInstance(p, sym, nivel, StructuralType.Footing);
                        fi.get_Parameter(BuiltInParameter.ALL_MODEL_INSTANCE_COMMENTS)?.Set("EPRO:" + key);
                        fi.get_Parameter(BuiltInParameter.ALL_MODEL_MARK)?.Set(S(z, "lab", tipo));
                        if (Math.Abs(offTop) > 1e-6) foreach (var bip in new[] { BuiltInParameter.INSTANCE_FREE_HOST_OFFSET_PARAM, BuiltInParameter.FLOOR_HEIGHTABOVELEVEL_PARAM })
                            { var pr = fi.get_Parameter(bip); if (pr != null && !pr.IsReadOnly) { pr.Set(M(offTop)); break; } }
                        doc.Regenerate();
                        // si la familia tiene L y B al revés respecto a X/Y, se gira 90°
                        var bb = fi.get_BoundingBox(null);
                        if (bb != null && Math.Abs((bb.Max.X - bb.Min.X) - M(L)) > M(0.01) && Math.Abs((bb.Max.X - bb.Min.X) - M(B)) < M(0.01) && Math.Abs(L - B) > 0.01)
                        { ElementTransformUtils.RotateElement(doc, fi.Id, Line.CreateBound(p, p + XYZ.BasisZ), Math.PI / 2); doc.Regenerate(); }
                        creadas++;
                        try { Solado(doc, z, nivel, L, B, hz, offTop, key, log); } catch (Exception ex) { log.Add($"Solado {S(z, "lab", key)}: {ex.Message}"); }
                        barras += Parrilla(doc, fi, z, rec, gancho, log);
                    }
                    catch (Exception ex) { log.Add($"{S(z, "lab", key)}: {ex.Message}"); }
                }

                // 4. cuadro de zapatas
                try { CuadroZapatas(doc); } catch (Exception ex) { log.Add("Cuadro de zapatas: " + ex.Message); }
                t.Commit();
            }
            Msg.Aviso($"Listo: {creadas} zapatas y {barras} conjuntos de barras en el nivel más bajo.\n" +
                "Cada zapata lleva su tipo (Z-1, Z-2…) y su parrilla inferior; el «Cuadro de zapatas» quedó en Tablas de planificación." +
                (log.Count > 0 ? "\n\n" + string.Join("\n", log.Take(15)) : ""));
            return Result.Succeeded;
        }

        // solado (concreto pobre) e=10 cm bajo la zapata, 10 cm de vuelo por lado, con su cara superior en el fondo de la zapata
        static void Solado(Document doc, JsonElement z, Level nivel, double L, double B, double hz, double offTop, string key, List<string> log)
        {
            const string nom = "Solado e=10 cm";
            var baseTipo = new FilteredElementCollector(doc).OfClass(typeof(FloorType)).Cast<FloorType>().FirstOrDefault(x => !x.IsFoundationSlab);
            if (baseTipo == null) { log.Add("Solado: no hay ningún tipo de suelo para duplicar."); return; }
            var tipo = new FilteredElementCollector(doc).OfClass(typeof(FloorType)).Cast<FloorType>().FirstOrDefault(x => x.Name == nom) ?? (FloorType)baseTipo.Duplicate(nom);
            tipo.SetCompoundStructure(CompoundStructure.CreateSimpleCompoundStructure(new List<CompoundStructureLayer> { new CompoundStructureLayer(M(0.10), MaterialFunctionAssignment.Structure, ElementId.InvalidElementId) }));
            double cx = D(z, "x") + D(z, "ox"), cy = D(z, "y") + D(z, "oy"), x0 = cx - L / 2 - 0.10, x1 = cx + L / 2 + 0.10, y0 = cy - B / 2 - 0.10, y1 = cy + B / 2 + 0.10;
            var lazo = new CurveLoop(); double zz = nivel.Elevation;
            var p = new[] { new XYZ(M(x0), M(y0), zz), new XYZ(M(x1), M(y0), zz), new XYZ(M(x1), M(y1), zz), new XYZ(M(x0), M(y1), zz) };
            for (int i = 0; i < 4; i++) lazo.Append(Line.CreateBound(p[i], p[(i + 1) % 4]));
            var fl = Floor.Create(doc, new List<CurveLoop> { lazo }, tipo.Id, nivel.Id);
            fl.get_Parameter(BuiltInParameter.ALL_MODEL_INSTANCE_COMMENTS)?.Set("EPRO:SOLADO:" + key);
            fl.get_Parameter(BuiltInParameter.FLOOR_PARAM_IS_STRUCTURAL)?.Set(0);
            fl.get_Parameter(BuiltInParameter.FLOOR_HEIGHTABOVELEVEL_PARAM)?.Set(M(offTop - hz));   // cara superior = fondo de zapata
        }

        static readonly string[] NomAncho = { "Width", "Anchura", "Ancho", "B" }, NomLargo = { "Length", "Longitud", "Largo", "L" },
            NomEspesor = { "Foundation Thickness", "Grosor de cimentación", "Espesor de cimentación", "Grosor de la cimentación", "Thickness", "Espesor", "Grosor", "hz" };
        static Parameter Param(Element e, string[] nombres) { foreach (var n in nombres) { var p = e.LookupParameter(n); if (p != null && !p.IsReadOnly && p.StorageType == StorageType.Double) return p; } return null; }

        static FamilySymbol FamiliaZapata(Document doc, List<string> log)
        {
            FamilySymbol Buscar() => new FilteredElementCollector(doc).OfClass(typeof(FamilySymbol)).OfCategory(BuiltInCategory.OST_StructuralFoundation).Cast<FamilySymbol>()
                .Where(s => s.Family.FamilyPlacementType == FamilyPlacementType.OneLevelBased && Param(s, NomAncho) != null && Param(s, NomLargo) != null && Param(s, NomEspesor) != null)
                .OrderByDescending(s => s.Family.Name.Contains("Rect", StringComparison.OrdinalIgnoreCase)).FirstOrDefault();
            var sym = Buscar(); if (sym != null) return sym;
            // cargar desde la biblioteca de Revit 2027
            foreach (var raizLib in new[] { @"C:\ProgramData\Autodesk\RVT 2027\Libraries", @"C:\ProgramData\Autodesk\RVT 2027" })
            {
                if (!Directory.Exists(raizLib)) continue;
                var rfa = Directory.EnumerateFiles(raizLib, "*.rfa", SearchOption.AllDirectories)
                    .Where(f => { var n = Path.GetFileNameWithoutExtension(f).ToLowerInvariant(); return (n.Contains("footing") || n.Contains("zapata")) && n.Contains("rect"); })
                    .OrderBy(f => Path.GetFileName(f).StartsWith("M_", StringComparison.OrdinalIgnoreCase) ? 0 : 1).FirstOrDefault();
                if (rfa != null && doc.LoadFamily(rfa, out _)) { log.Add("Familia cargada: " + Path.GetFileName(rfa)); sym = Buscar(); if (sym != null) return sym; }
            }
            log.Add("No hay una familia de zapata rectangular cargada ni en la biblioteca de Revit 2027.");
            return null;
        }

        static FamilySymbol TipoZapata(Document doc, FamilySymbol baseSym, string tipo, double L, double B, double hz, List<string> log)
        {
            string nombre = $"{tipo} ({L:0.00}x{B:0.00}x{hz:0.00})";
            var sym = new FilteredElementCollector(doc).OfClass(typeof(FamilySymbol)).Cast<FamilySymbol>().FirstOrDefault(s => s.Family.Id == baseSym.Family.Id && s.Name == nombre)
                      ?? (FamilySymbol)baseSym.Duplicate(nombre);
            Param(sym, NomAncho).Set(M(L)); Param(sym, NomLargo).Set(M(B)); Param(sym, NomEspesor).Set(M(hz));
            sym.get_Parameter(BuiltInParameter.WINDOW_TYPE_ID)?.Set(tipo);   // Marca de tipo
            if (!sym.IsActive) sym.Activate();
            return sym;
        }

        // barras: tipo por diámetro (se crea si no existe, copiando uno del proyecto)
        internal static RebarBarType Barra(Document doc, string id, double dmm)
        {
            string nombre = $"Ø{id}\"";
            var todas = new FilteredElementCollector(doc).OfClass(typeof(RebarBarType)).Cast<RebarBarType>().ToList();
            var t = todas.FirstOrDefault(b => b.Name == nombre); if (t != null) return t;
            if (todas.Count == 0) throw new Exception("el proyecto no tiene tipos de barra (usa una plantilla estructural).");
            double d = UnitUtils.ConvertToInternalUnits(dmm, UnitTypeId.Millimeters);
            var parecida = todas.OrderBy(b => Math.Abs(b.BarNominalDiameter - d)).First();
            t = (RebarBarType)parecida.Duplicate(nombre);
            t.BarNominalDiameter = d; t.BarModelDiameter = d;
            return t;
        }

        static int Parrilla(Document doc, FamilyInstance fi, JsonElement z, double rec, double gancho, List<string> log)
        {
            var bb = fi.get_BoundingBox(null); if (bb == null) return 0;
            string id = S(z, "db", "5/8"); double dmm = D(z, "dbmm", 15.9), db = dmm / 1000.0;
            var bt = Barra(doc, id, dmm);
            double r = M(rec), d = M(db), hz = bb.Max.Z - bb.Min.Z, leg = Math.Min(hz - 2 * r, M(Math.Max(gancho, 0)));
            double x0 = bb.Min.X + r, x1 = bb.Max.X - r, y0 = bb.Min.Y + r, y1 = bb.Max.Y - r, z0 = bb.Min.Z + r + d / 2, z1 = z0 + d;
            int n = 0;
            IList<Curve> U(XYZ a, XYZ b, XYZ up)
            {
                var c = new List<Curve>();
                if (leg > d) c.Add(Line.CreateBound(a + up * leg, a));
                c.Add(Line.CreateBound(a, b));
                if (leg > d) c.Add(Line.CreateBound(b, b + up * leg));
                return c;
            }
            void Crear(IList<Curve> cs, XYZ normal, double largoArreglo, double s, string que)
            {
                try
                {
                    var rb = Rebar.CreateFromCurves(doc, RebarStyle.Standard, bt, fi, normal, cs, new BarTerminationsData(doc), true, true);
                    if (rb == null) { log.Add($"{S(z, "lab")}: no se pudo crear el acero {que}."); return; }
                    if (s > 0 && largoArreglo > M(s)) rb.GetShapeDrivenAccessor().SetLayoutAsMaximumSpacing(M(s), largoArreglo, true, true, true);
                    rb.get_Parameter(BuiltInParameter.ALL_MODEL_INSTANCE_COMMENTS)?.Set($"EPRO:{S(z, "key")}:{que}");
                    n++;
                }
                catch (Exception ex) { log.Add($"{S(z, "lab")} acero {que}: {ex.Message}"); }
            }
            // barras // L (eje X) abajo, repartidas en Y; barras // B (eje Y) encima, repartidas en X
            Crear(U(new XYZ(x0, y0 + d / 2, z0), new XYZ(x1, y0 + d / 2, z0), XYZ.BasisZ), XYZ.BasisY, (y1 - y0) - d, D(z, "sL") / 100.0, "//L");
            Crear(U(new XYZ(x0 + d / 2, y0, z1), new XYZ(x0 + d / 2, y1, z1), XYZ.BasisZ), XYZ.BasisX, (x1 - x0) - d, D(z, "sB") / 100.0, "//B");
            return n;
        }

        static void CuadroZapatas(Document doc)
        {
            const string nombre = "Cuadro de zapatas (EstructuraPro)";
            var vieja = new FilteredElementCollector(doc).OfClass(typeof(ViewSchedule)).Cast<ViewSchedule>().FirstOrDefault(v => v.Name == nombre);
            if (vieja != null) return; // ya existe: se actualiza sola
            var vs = ViewSchedule.CreateSchedule(doc, new ElementId(BuiltInCategory.OST_StructuralFoundation));
            vs.Name = nombre;
            var def = vs.Definition;
            var campos = def.GetSchedulableFields();
            ScheduleField Agregar(Func<SchedulableField, bool> cond) { var sf = campos.FirstOrDefault(cond); return sf == null ? null : def.AddField(sf); }
            var marca = Agregar(f => f.ParameterId == new ElementId(BuiltInParameter.WINDOW_TYPE_ID));
            Agregar(f => f.ParameterId == new ElementId(BuiltInParameter.ELEM_FAMILY_AND_TYPE_PARAM));
            foreach (var n in NomAncho.Concat(NomLargo).Concat(NomEspesor)) { if (def.GetFieldOrder().Count >= 5) break; var f = Agregar(sf => sf.GetName(doc) == n); }
            Agregar(f => f.FieldType == ScheduleFieldType.Count);
            var com = Agregar(f => f.ParameterId == new ElementId(BuiltInParameter.ALL_MODEL_INSTANCE_COMMENTS));
            if (com != null) { com.IsHidden = true; def.AddFilter(new ScheduleFilter(com.FieldId, ScheduleFilterType.BeginsWith, "EPRO:")); }
            if (marca != null) def.AddSortGroupField(new ScheduleSortGroupField(marca.FieldId));
            def.IsItemized = false;
        }
    }

    class SinAvisos : IFailuresPreprocessor
    {
        public FailureProcessingResult PreprocessFailures(FailuresAccessor fa)
        {
            foreach (var f in fa.GetFailureMessages()) if (f.GetSeverity() == FailureSeverity.Warning) fa.DeleteWarning(f);
            return FailureProcessingResult.Continue;
        }
    }
}
