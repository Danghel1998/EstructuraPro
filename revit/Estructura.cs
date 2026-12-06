// EstructuraPro para Revit 2027 · etapa 2: columnas y vigas con su armadura.
// Columnas: familia estructural rectangular, de nivel a nivel; barras longitudinales en su posición real y
//           estribos por zonas (1ª a 5 cm, zona de confinamiento Lo @ so, resto @ s).
// Vigas:    familia de armazón rectangular, cara superior en el nivel del piso; acero corrido superior/inferior con
//           ganchos de 90°, bastones en apoyos y centro con la longitud medida desde la cara, acero lateral y estribos.
using System.Text.Json;
using Autodesk.Revit.Attributes;
using Autodesk.Revit.DB;
using Autodesk.Revit.DB.Structure;
using Autodesk.Revit.UI;

namespace EstructuraProRevit
{
    [Transaction(TransactionMode.Manual)]
    public class CmdColumnas : IExternalCommand
    {
        public Result Execute(ExternalCommandData data, ref string message, ElementSet elements) => Estr.Ejecutar(data.Application.ActiveUIDocument, "columnas.json", true);
    }

    [Transaction(TransactionMode.Manual)]
    public class CmdVigas : IExternalCommand
    {
        public Result Execute(ExternalCommandData data, ref string message, ElementSet elements) => Estr.Ejecutar(data.Application.ActiveUIDocument, "vigas.json", false);
    }

    [Transaction(TransactionMode.Manual)]
    public class CmdVigasCim : IExternalCommand
    {
        public Result Execute(ExternalCommandData data, ref string message, ElementSet elements) => Estr.Ejecutar(data.Application.ActiveUIDocument, "vigas_cimentacion.json", false);
    }

    [Transaction(TransactionMode.Manual)]
    public class CmdLosas : IExternalCommand
    {
        public Result Execute(ExternalCommandData data, ref string message, ElementSet elements) => Losas.Ejecutar(data.Application.ActiveUIDocument);
    }

    static class Estr
    {
        static double M(double m) => UnitUtils.ConvertToInternalUnits(m, UnitTypeId.Meters);
        static double N(JsonElement e, string k, double def = 0) => e.TryGetProperty(k, out var v) && v.ValueKind == JsonValueKind.Number ? v.GetDouble() : def;
        static string T(JsonElement e, string k, string def = "") => e.TryGetProperty(k, out var v) && v.ValueKind == JsonValueKind.String ? v.GetString() : def;
        static readonly string[] NomB = { "b", "Width", "Anchura", "Ancho" }, NomH = { "h", "Depth", "Profundidad", "Canto", "Altura" };
        static Parameter Param(Element e, string[] nombres) { foreach (var n in nombres) { var p = e.LookupParameter(n); if (p != null && !p.IsReadOnly && p.StorageType == StorageType.Double) return p; } return null; }

        public static Result Ejecutar(UIDocument uidoc, string nombre, bool columnas)
        {
            var doc = uidoc.Document; var log = new List<string>(); bool vc = nombre.StartsWith("vigas_cim");
            string f = App.ArchivoEnvio(nombre);
            if (!File.Exists(f)) { Msg.Aviso($"Todavía no hay un envío de {(columnas ? "columnas" : vc ? "vigas de cimentación" : "vigas")}.\n\nEn EstructuraPro pulsa el botón «Enviar … a Revit» correspondiente.\nSe busca en:\n" + f); return Result.Cancelled; }
            JsonElement raiz;
            try { raiz = JsonDocument.Parse(File.ReadAllText(f)).RootElement; }
            catch (Exception ex) { Msg.Aviso("No se pudo leer el archivo:\n" + ex.Message); return Result.Failed; }
            var lista = raiz.GetProperty(columnas ? "columnas" : "vigas");
            anclajes = 0;
            if (columnas) { zMinCol = double.MaxValue; zMaxCol = double.MinValue; foreach (var c0 in lista.EnumerateArray()) { zMinCol = Math.Min(zMinCol, N(c0, "z0")); zMaxCol = Math.Max(zMaxCol, N(c0, "z1")); } }
            int creados = 0, conjuntos = 0;
            using (var t = new Transaction(doc, "EstructuraPro · " + (columnas ? "columnas" : "vigas")))
            {
                t.Start();
                var fo = t.GetFailureHandlingOptions(); fo.SetFailuresPreprocessor(new SinAvisos()); t.SetFailureHandlingOptions(fo);
                var cat = columnas ? BuiltInCategory.OST_StructuralColumns : BuiltInCategory.OST_StructuralFraming;
                var viejos = new FilteredElementCollector(doc).OfCategory(cat).WhereElementIsNotElementType()
                    .Where(e => { var c = e.get_Parameter(BuiltInParameter.ALL_MODEL_INSTANCE_COMMENTS)?.AsString() ?? ""; return c.StartsWith("EPRO:") && !c.StartsWith("EPRO:LOSA") && (columnas || c.StartsWith("EPRO:VC:") == vc); }).Select(e => e.Id).ToList();
                if (viejos.Count > 0) { doc.Delete(viejos); log.Add($"Reemplazados {viejos.Count} elementos del envío anterior."); }

                HookEst = HookEstribo(doc);
                var baseSym = Familia(doc, cat, columnas ? new[] { "column", "columna" } : new[] { "beam", "viga" }, log);
                if (baseSym == null) { t.RollBack(); Msg.Aviso(string.Join("\n", log) + "\n\nCarga una familia rectangular de hormigón (columna o viga) con parámetros b y h y vuelve a intentarlo."); return Result.Failed; }
                if (!baseSym.IsActive) { baseSym.Activate(); doc.Regenerate(); }
                var tipos = new Dictionary<string, FamilySymbol>();
                int enviados = lista.GetArrayLength();
                foreach (var e in lista.EnumerateArray())
                {
                    string lab = T(e, "lab", T(e, "key"));
                    try
                    {
                        double b = N(e, "b"), h = N(e, "h");
                        string tn = columnas ? $"{T(e, "tipo", "C")} ({b * 100:0}x{h * 100:0})" : $"{(vc ? "VC" : "V")} ({b * 100:0}x{h * 100:0})";
                        if (!tipos.TryGetValue(tn, out var sym)) { sym = TipoSeccion(doc, baseSym, tn, b, h); tipos[tn] = sym; }
                        FamilyInstance fi = columnas ? CrearColumna(doc, sym, e) : CrearViga(doc, sym, e);
                        fi.get_Parameter(BuiltInParameter.ALL_MODEL_INSTANCE_COMMENTS)?.Set("EPRO:" + T(e, "key"));
                        fi.get_Parameter(BuiltInParameter.ALL_MODEL_MARK)?.Set(lab);
                        doc.Regenerate();
                        creados++;
                        conjuntos += columnas ? ArmarColumna(doc, fi, e, log) : ArmarViga(doc, fi, e, log);
                    }
                    catch (Exception ex) { log.Add($"{lab}: {ex.Message}"); }
                }
                t.Commit();
            }
            Msg.Aviso($"Listo: {creados} {(columnas ? "columnas" : vc ? "vigas de cimentación" : "vigas")} y {conjuntos} conjuntos de acero.\n" +
                (columnas ? $"Varillas ancladas hasta la parrilla de la zapata: {anclajes} (si dice 0, el complemento o el envío son antiguos).\n" : "") +
                (columnas ? "Después pulsa «Vigas (último envío)»." : "") + (log.Count > 0 ? "\n\n" + string.Join("\n", log.Select(l => l.Length > 160 ? l.Substring(0, 160) : l).Distinct().Take(8)) : ""));
            VistaAceros.Preparar(uidoc, false);
            return Result.Succeeded;
        }

        // ------------------------------------------------------------ familias, niveles
        internal static FamilySymbol Familia(Document doc, BuiltInCategory cat, string[] palabras, List<string> log)
        {
            FamilySymbol Buscar() => new FilteredElementCollector(doc).OfClass(typeof(FamilySymbol)).OfCategory(cat).Cast<FamilySymbol>()
                .Where(s => Param(s, NomB) != null && Param(s, NomH) != null)
                .OrderByDescending(s => (s.Family.Name.Contains("Concrete", StringComparison.OrdinalIgnoreCase) || s.Family.Name.Contains("hormig", StringComparison.OrdinalIgnoreCase) ? 2 : 0)
                                      + (s.Family.Name.Contains("Rect", StringComparison.OrdinalIgnoreCase) ? 1 : 0)).FirstOrDefault();
            var sym = Buscar(); if (sym != null) return sym;
            foreach (var raizLib in new[] { @"C:\ProgramData\Autodesk\RVT 2027\Libraries", @"C:\ProgramData\Autodesk\RVT 2027" })
            {
                if (!Directory.Exists(raizLib)) continue;
                var rfa = Directory.EnumerateFiles(raizLib, "*.rfa", SearchOption.AllDirectories)
                    .Where(x => { var n = Path.GetFileNameWithoutExtension(x).ToLowerInvariant(); return palabras.Any(n.Contains) && n.Contains("rect") && (n.Contains("concrete") || n.Contains("hormig")); })
                    .OrderBy(x => Path.GetFileName(x).StartsWith("M_", StringComparison.OrdinalIgnoreCase) ? 0 : 1).FirstOrDefault();
                if (rfa != null && doc.LoadFamily(rfa, out _)) { log.Add("Familia cargada: " + Path.GetFileName(rfa)); sym = Buscar(); if (sym != null) return sym; }
            }
            log.Add("No hay familia rectangular de hormigón cargada ni en la biblioteca de Revit 2027.");
            return null;
        }

        internal static FamilySymbol TipoSeccion(Document doc, FamilySymbol baseSym, string nombre, double b, double h)
        {
            var sym = new FilteredElementCollector(doc).OfClass(typeof(FamilySymbol)).Cast<FamilySymbol>().FirstOrDefault(s => s.Family.Id == baseSym.Family.Id && s.Name == nombre)
                      ?? (FamilySymbol)baseSym.Duplicate(nombre);
            Param(sym, NomB).Set(M(b)); Param(sym, NomH).Set(M(h));
            if (!sym.IsActive) sym.Activate();
            return sym;
        }

        static Level Nivel(Document doc, double zM)
        {
            double z = M(zM);
            var todos = new FilteredElementCollector(doc).OfClass(typeof(Level)).Cast<Level>().ToList();
            var l = todos.FirstOrDefault(v => Math.Abs(v.Elevation - z) < M(0.01)); if (l != null) return l;
            l = Level.Create(doc, z);
            try { l.Name = $"EP {zM:0.00} m"; } catch { }
            return l;
        }

        // ------------------------------------------------------------ creación
        static FamilyInstance CrearColumna(Document doc, FamilySymbol sym, JsonElement e)
        {
            double z0 = N(e, "z0"), z1 = N(e, "z1");
            var nb = Nivel(doc, z0); var nt = Nivel(doc, z1);
            var fi = doc.Create.NewFamilyInstance(new XYZ(M(N(e, "x")), M(N(e, "y")), M(z0)), sym, nb, StructuralType.Column);
            fi.get_Parameter(BuiltInParameter.FAMILY_TOP_LEVEL_PARAM)?.Set(nt.Id);
            fi.get_Parameter(BuiltInParameter.FAMILY_BASE_LEVEL_OFFSET_PARAM)?.Set(0.0);
            fi.get_Parameter(BuiltInParameter.FAMILY_TOP_LEVEL_OFFSET_PARAM)?.Set(0.0);
            return fi;
        }

        static FamilyInstance CrearViga(Document doc, FamilySymbol sym, JsonElement e)
        {
            double z = N(e, "z"); var nv = Nivel(doc, z);
            var c = Line.CreateBound(new XYZ(M(N(e, "x1")), M(N(e, "y1")), M(z)), new XYZ(M(N(e, "x2")), M(N(e, "y2")), M(z)));
            var fi = doc.Create.NewFamilyInstance(c, sym, nv, StructuralType.Beam);
            var zj = fi.get_Parameter(BuiltInParameter.Z_JUSTIFICATION); if (zj != null && !zj.IsReadOnly) zj.Set(0); // arriba
            var zo = fi.get_Parameter(BuiltInParameter.Z_OFFSET_VALUE); if (zo != null && !zo.IsReadOnly) zo.Set(0.0);
            return fi;
        }

        // ------------------------------------------------------------ acero
        static RebarHookType Gancho(Document doc, int angulo)
        {
            foreach (var g in new FilteredElementCollector(doc).OfClass(typeof(RebarHookType)).Cast<RebarHookType>())
                if (Math.Abs(g.HookAngle - angulo) < 1) return g;
            return null;
        }

        static Rebar Barra(Document doc, Element host, RebarBarType bt, IList<Curve> curvas, XYZ normal, RebarStyle estilo, ElementId gancho = null)
        {
            var td = new BarTerminationsData(doc);
            if (gancho != null && gancho != ElementId.InvalidElementId) { td.HookTypeIdAtStart = gancho; td.HookTypeIdAtEnd = gancho; }
            return Rebar.CreateFromCurves(doc, estilo, bt, host, normal, curvas, td, true, true);
        }

        // posiciones (m, ordenadas) → conjuntos de igual separación; crea un estribo por conjunto con su arreglo
        static int Estribos(Document doc, Element host, RebarBarType bt, IList<double> pos, Func<double, IList<Curve>> lazo, XYZ eje, string marca, List<string> log)
        {
            var p = pos.OrderBy(v => v).ToList(); int n = 0, i = 0;
            while (i < p.Count)
            {
                int j = i;
                if (i + 1 < p.Count)
                {
                    double s = p[i + 1] - p[i]; j = i + 1;
                    while (j + 1 < p.Count && Math.Abs((p[j + 1] - p[j]) - s) < 0.006) j++;
                }
                int cant = j - i + 1;
                try
                {
                    Rebar rb = null;
                    if (HookEst != null)
                    {
                        try { rb = Barra(doc, host, bt, lazo(p[i]), eje, RebarStyle.StirrupTie, HookEst); }
                        catch (Exception exh) { log.Add($"{marca}: gancho nativo no aplicado ({exh.Message}); se dibujan colas."); HookEst = null; }
                    }
                    if (rb == null) rb = Barra(doc, host, bt, lazo(p[i]), eje, RebarStyle.StirrupTie);
                    if (rb != null)
                    {
                        if (cant > 1) rb.GetShapeDrivenAccessor().SetLayoutAsNumberWithSpacing(cant, M((p[j] - p[i]) / (cant - 1)), true, true, true);
                        rb.get_Parameter(BuiltInParameter.ALL_MODEL_INSTANCE_COMMENTS)?.Set(marca + ":est");
                        n++;
                    }
                }
                catch (Exception ex) { log.Add($"{marca} estribos: {ex.Message}"); break; }
                i = j + 1;
            }
            return n;
        }

        // Estribo cerrado con ganchos de 135° (E.060 7.1: extensión 6db, mínimo 7.5 cm). pt(u,v) lleva coordenadas locales de la sección al modelo.
        // Gancho nativo de Revit (tipo «Stirrup/Tie - 135 deg.», como en las plantillas de obra): el estribo es el rectángulo cerrado y el gancho lo pone el tipo
        internal static ElementId HookEst;
        static ElementId HookEstribo(Document doc)
        {
            var tipos = new FilteredElementCollector(doc).OfClass(typeof(RebarHookType)).Cast<RebarHookType>().ToList();
            var h = tipos.FirstOrDefault(x => x.Name.Contains("135") && (x.Name.Contains("Stirrup", StringComparison.OrdinalIgnoreCase) || x.Name.Contains("Estribo", StringComparison.OrdinalIgnoreCase) || x.Name.Contains("Tie", StringComparison.OrdinalIgnoreCase)));
            if (h == null) { try { h = RebarHookType.Create(doc, 3 * Math.PI / 4, 6); h.Name = "Estribo 135° (6db)"; } catch { return null; } }
            return h.Id;
        }

        static IList<Curve> LazoGancho(Func<double, double, XYZ> pt, double ex, double ey, double dbe)
        {
            if (HookEst != null)
            {
                var r = new[] { (-ex, ey), (-ex, -ey), (ex, -ey), (ex, ey), (-ex, ey) }; var rc = new List<Curve>();
                for (int i = 0; i + 1 < r.Length; i++) rc.Add(Line.CreateBound(pt(r[i].Item1, r[i].Item2), pt(r[i + 1].Item1, r[i + 1].Item2)));
                return rc;
            }
            double L = Math.Max(6 * dbe, 0.075), c45 = L * Math.Sqrt(0.5), sep = 1.5 * dbe;
            var p4 = (-ex, ey); var p1 = (-ex, -ey); var p2 = (ex, -ey); var p3 = (ex, ey); var q = (-ex + sep, ey);
            var S = (p4.Item1 + c45, p4.Item2 - c45); var Tt = (q.Item1 + c45, q.Item2 - c45);
            var pts = new[] { S, p4, p1, p2, p3, q, Tt };
            var cs = new List<Curve>();
            for (int i = 0; i + 1 < pts.Length; i++) cs.Add(Line.CreateBound(pt(pts[i].Item1, pts[i].Item2), pt(pts[i + 1].Item1, pts[i + 1].Item2)));
            return cs;
        }

        static int anclajes = 0;
        static double zMinCol = double.MaxValue, zMaxCol = double.MinValue;

        static string IdBarra(double mm) => mm < 8.5 ? "8mm" : mm < 11 ? "3/8" : mm < 14 ? "1/2" : mm < 17.5 ? "5/8" : mm < 22 ? "3/4" : mm < 30 ? "1" : "1-3/8";

        static int ArmarColumna(Document doc, FamilyInstance fi, JsonElement e, List<string> log)
        {
            string key = T(e, "key"), marca = "EPRO:" + key; int n = 0;
            double cx = N(e, "x"), cy = N(e, "y"), z0 = N(e, "z0"), z1 = N(e, "z1"), b = N(e, "b"), h = N(e, "h"), rec = N(e, "rec", 0.04);
            double dbe = N(e, "dbeMm", 9.5) / 1000.0;
            var bte = Importador.Barra(doc, T(e, "dbe", "3/8"), N(e, "dbeMm", 9.5));
            // longitudinales
            var tipos = new Dictionary<string, RebarBarType>();
            if (e.TryGetProperty("barras", out var barras))
                foreach (var v in barras.EnumerateArray())
                {
                    double mm = N(v, "dbmm", 15.9); string id = IdBarra(mm);
                    if (!tipos.TryGetValue(id, out var bt)) { bt = Importador.Barra(doc, id, mm); tipos[id] = bt; }
                    double vx = N(v, "dx"), vy = N(v, "dy"), leg = 12 * mm / 1000.0;   // gancho a 90°: extensión 12db (E.060 7.1)
                    bool alX = Math.Abs(vx) >= Math.Abs(vy);                              // el gancho se dobla hacia el centro de la sección
                    double sg = alX ? (vx > 0 ? -1 : 1) : (vy > 0 ? -1 : 1);
                    XYZ Q(double zz, double off) => new XYZ(M(cx + vx + (alX ? sg * off : 0)), M(cy + vy + (alX ? 0 : sg * off)), M(zz));
                    var cv = new List<Curve>();
                    bool gBase = Math.Abs(z0 - zMinCol) < 0.01, gTope = Math.Abs(z1 - zMaxCol) < 0.01;
                    double prof = N(e, "prof", 0), zb = (gBase && prof > 0) ? z0 - prof + mm / 2000.0 : z0 + rec;   // anclaje hasta la parrilla de la zapata
                    if (gBase) { cv.Add(Line.CreateBound(Q(zb, leg), Q(zb, 0))); if (prof > 0) anclajes++; }
                    cv.Add(Line.CreateBound(Q(zb, 0), Q(z1 - rec, 0)));
                    if (gTope) cv.Add(Line.CreateBound(Q(z1 - rec, 0), Q(z1 - rec, leg)));
                    try
                    {
                        var rb = Barra(doc, fi, bt, cv, alX ? XYZ.BasisY : XYZ.BasisX, RebarStyle.Standard);
                        if (rb != null) { rb.get_Parameter(BuiltInParameter.ALL_MODEL_INSTANCE_COMMENTS)?.Set(marca + ":long"); n++; }
                    }
                    catch (Exception ex) { log.Add($"{T(e, "lab")} varilla: {ex.Message}"); break; }
                }
            // estribos por zonas desde la base
            double H = z1 - z0, lo = Math.Max(N(e, "lo"), Math.Max(Math.Max(b, h), H / 6)), so = Math.Max(N(e, "so", 10), 5) / 100.0, sf = Math.Max(N(e, "sf", 20), 8) / 100.0;
            lo = Math.Min(lo, H / 2);
            // zona de confinamiento: 1.er estribo a 5 cm, luego @so hasta Lo; zona central @sf repartida uniforme; zona superior = espejo de la inferior
            var baja = new List<double> { 0.05 };
            while (baja[baja.Count - 1] + so <= lo + 1e-6) baja.Add(Math.Round(baja[baja.Count - 1] + so, 3));
            double zi = baja[baja.Count - 1], zs = H - zi, hueco = zs - zi;
            int nc = Math.Max(1, (int)Math.Ceiling(hueco / sf - 1e-6));
            var pos = new SortedSet<double>(baja);
            for (int k = 1; k < nc; k++) pos.Add(Math.Round(zi + hueco * k / nc, 3));
            foreach (var q in baja) pos.Add(Math.Round(H - q, 3));
            double exr = b / 2 - rec, eyr = h / 2 - rec;           // eje del estribo = cara menos recubrimiento
            IList<Curve> Lazo(double zz) => LazoGancho((u, w) => new XYZ(M(cx + u), M(cy + w), M(z0 + zz)), exr, eyr, dbe);
            n += Estribos(doc, fi, bte, pos.ToList(), Lazo, XYZ.BasisZ, marca, log);
            return n;
        }

        static int ArmarViga(Document doc, FamilyInstance fi, JsonElement e, List<string> log)
        {
            string key = T(e, "key"), marca = "EPRO:" + key; int n = 0;
            double x1 = N(e, "x1"), y1 = N(e, "y1"), x2 = N(e, "x2"), y2 = N(e, "y2"), z = N(e, "z");
            double b = N(e, "b"), h = N(e, "h"), rec = N(e, "rec", 0.04), dbe = N(e, "dbeMm", 9.5) / 1000.0;
            double Lc = Math.Sqrt((x2 - x1) * (x2 - x1) + (y2 - y1) * (y2 - y1));
            double dx = (x2 - x1) / Lc, dy = (y2 - y1) / Lc;
            var d = new XYZ(dx, dy, 0); var nl = new XYZ(-dy, dx, 0);    // eje de la viga y su perpendicular horizontal
            double lnE = N(e, "ln"), sa = N(e, "apIzq", 0.15), sb = Lc - N(e, "apDer", 0.15);
            if (lnE > 0.3 && lnE < Lc) { sa = (Lc - lnE) / 2; sb = Lc - sa; }   // caras de apoyo reales: luz libre del diseño centrada entre ejes
            double ln = Math.Max(sb - sa, 0.5);
            XYZ P(double s, double t, double zz) => new XYZ(M(x1 + dx * s + nl.X * t), M(y1 + dy * s + nl.Y * t), M(zz));
            double zSup = z - rec - dbe, zInf = z - h + rec + dbe;
            double tmax = b / 2 - rec - dbe;
            var tipos = new Dictionary<string, RebarBarType>();
            RebarBarType Tipo(double mm) { string id = IdBarra(mm); if (!tipos.TryGetValue(id, out var bt)) { bt = Importador.Barra(doc, id, mm); tipos[id] = bt; } return bt; }

            // n posiciones laterales repartidas en el ancho
            IEnumerable<double> Lat(int k, double dmm)
            {
                double r = dmm / 2000.0, a = -(tmax - r), c = tmax - r;
                if (k <= 1) return new[] { 0.0 };
                return Enumerable.Range(0, k).Select(i => a + (c - a) * i / (k - 1));
            }
            void Recta(double s0, double s1, double t, double zz, double mm, int gancho0, int gancho1, string que)
            {
                // gancho0/1: +1 hacia arriba, -1 hacia abajo, 0 sin gancho
                double leg = 12 * mm / 1000.0;   // E.060 7.1: gancho a 90° con extensión 12db
                if (key.StartsWith("VC:")) { gancho0 = 0; gancho1 = 0; }   // VC: el gancho colgaba bajo la parrilla en el nudo y se veía como varilla suelta
                var c = new List<Curve>(); var a0 = P(s0, t, zz); var a1 = P(s1, t, zz);
                if (gancho0 != 0) c.Add(Line.CreateBound(P(s0, t, zz + gancho0 * leg), a0));
                c.Add(Line.CreateBound(a0, a1));
                if (gancho1 != 0) c.Add(Line.CreateBound(a1, P(s1, t, zz + gancho1 * leg)));
                string errG = null;
                try
                {
                    var rb = Barra(doc, fi, Tipo(mm), c, nl, RebarStyle.Standard);
                    if (rb != null) { rb.get_Parameter(BuiltInParameter.ALL_MODEL_INSTANCE_COMMENTS)?.Set(marca + ":" + que); n++; return; }
                    errG = "Revit no devolvió la barra";
                }
                catch (Exception ex) { errG = ex.Message; }
                try   // reintento sin ganchos
                {
                    var rb = Barra(doc, fi, Tipo(mm), new List<Curve> { Line.CreateBound(a0, a1) }, nl, RebarStyle.Standard);
                    if (rb != null) { rb.get_Parameter(BuiltInParameter.ALL_MODEL_INSTANCE_COMMENTS)?.Set(marca + ":" + que); n++; log.Add($"{que}: sin ganchos ({errG})"); }
                }
                catch (Exception ex2) { log.Add($"{que}: {errG} / {ex2.Message}"); }
            }

            // corridas (con gancho de 90° dentro de las columnas)
            foreach (var (cara, zz, sg) in new[] { ("sup", zSup, -1), ("inf", zInf, +1) })
            {
                var g = e.GetProperty(cara); int k = (int)N(g, "n"); double mm = N(g, "dbmm", 15.9);
                if (k <= 0) continue;
                int pc = (int)N(e, "porCapa", 0); if (pc <= 0) pc = k;
                int resto = k, capa = 0;
                while (resto > 0 && capa < 4)
                {
                    int m = Math.Min(pc, resto);
                    foreach (var t in Lat(m, mm)) Recta(0.05, Lc - 0.05, t, zz + sg * capa * (mm / 1000.0 + 0.025), mm, sg, sg, "corrida" + cara);   // capas sucesivas hacia el interior de la sección
                    resto -= m; capa++;
                }
            }
            // bastones (segunda fila, hacia el interior de la sección)
            if (e.TryGetProperty("bastones", out var bas))
                foreach (var g in bas.EnumerateArray())
                {
                    string cara = T(g, "cara"), pos = T(g, "pos"); int k = (int)N(g, "n"); double mm = N(g, "dbmm", 15.9);
                    double fila = mm / 1000.0 + 0.03;
                    double zz = cara == "sup" ? zSup - fila : zInf + fila;
                    double s0, s1;
                    if (pos == "izq") { s0 = sa; s1 = Math.Min(sa + N(e, "Lb1", ln / 3), Lc - 0.05); }
                    else if (pos == "der") { s1 = sb; s0 = Math.Max(sb - N(e, "Lb2", ln / 3), 0.05); }
                    else { s0 = sa + ln / 4 - 0.15; s1 = sb - ln / 4 + 0.15; }
                    foreach (var t in Lat(k, mm)) Recta(s0, s1, t, zz, mm, 0, 0, $"baston{cara}{pos}");
                }
            // acero lateral: n por cara, repartido en la altura
            if (e.TryGetProperty("lat", out var lat) && lat.ValueKind == JsonValueKind.Object)
            {
                int k = (int)N(lat, "n"); double mm = N(lat, "dbmm", 12.7);
                for (int i = 1; i <= k; i++)
                {
                    double zz = zInf + (zSup - zInf) * i / (k + 1);
                    foreach (var t in new[] { -(tmax - mm / 2000.0), tmax - mm / 2000.0 }) Recta(0.05, Lc - 0.05, t, zz, mm, 0, 0, "lateral");
                }
            }
            // estribos: posiciones desde la cara izquierda
            if (e.TryGetProperty("estribos", out var est))
            {
                var pos = est.EnumerateArray().Select(v => sa + v.GetDouble()).ToList();
                double tx = b / 2 - rec, za = z - rec, zb = z - h + rec;
                double zc = (za + zb) / 2, ey2 = (za - zb) / 2;
                IList<Curve> Lazo(double s) => LazoGancho((u, w) => P(s, u, zc + w), tx, ey2, dbe);
                n += Estribos(doc, fi, Importador.Barra(doc, IdBarra(N(e, "dbeMm", 9.5)), N(e, "dbeMm", 9.5)), pos, Lazo, d, marca, log);
            }
            return n;
        }
    }

    static class Losas
    {
        static double M(double m) => UnitUtils.ConvertToInternalUnits(m, UnitTypeId.Meters);
        static double N(JsonElement e, string k, double def = 0) => e.TryGetProperty(k, out var v) && v.ValueKind == JsonValueKind.Number ? v.GetDouble() : def;
        static string IdB(double mm) => mm < 5 ? "1/4" : mm < 7 ? "1/4" : mm < 8.5 ? "8mm" : mm < 11 ? "3/8" : mm < 14 ? "1/2" : mm < 17.5 ? "5/8" : mm < 22 ? "3/4" : "1";

        public static Result Ejecutar(UIDocument uidoc)
        {
            var doc = uidoc.Document; var log = new List<string>(); string f = App.ArchivoEnvio("losas.json");
            if (!File.Exists(f)) { Msg.Aviso("Todavía no hay un envío de losas.\n\nEn EstructuraPro pulsa «Enviar losas a Revit».\nSe busca en:\n" + f); return Result.Cancelled; }
            JsonElement lista;
            try { lista = JsonDocument.Parse(File.ReadAllText(f)).RootElement.GetProperty("losas"); }
            catch (Exception ex) { Msg.Aviso("No se pudo leer el archivo:\n" + ex.Message); return Result.Failed; }
            int pisos = 0, barras = 0;
            using (var t = new Transaction(doc, "EstructuraPro · losas"))
            {
                t.Start();
                var fo = t.GetFailureHandlingOptions(); fo.SetFailuresPreprocessor(new SinAvisos()); t.SetFailureHandlingOptions(fo);
                var viejos = new List<ElementId>();
                foreach (var cat in new[] { BuiltInCategory.OST_Floors, BuiltInCategory.OST_StructuralFraming, BuiltInCategory.OST_GenericModel })
                    viejos.AddRange(new FilteredElementCollector(doc).OfCategory(cat).WhereElementIsNotElementType()
                        .Where(e => (e.get_Parameter(BuiltInParameter.ALL_MODEL_INSTANCE_COMMENTS)?.AsString() ?? "").StartsWith("EPRO:LOSA")).Select(e => e.Id));
                if (viejos.Count > 0) { doc.Delete(viejos); log.Add($"Reemplazados {viejos.Count} elementos de losas del envío anterior."); }
                var baseTipo = new FilteredElementCollector(doc).OfClass(typeof(FloorType)).Cast<FloorType>().FirstOrDefault(x => !x.IsFoundationSlab);
                if (baseTipo == null) { t.RollBack(); Msg.Aviso("El proyecto no tiene ningún tipo de losa (suelo). Crea uno y vuelve a intentarlo."); return Result.Failed; }
                foreach (var e in lista.EnumerateArray())
                {
                    string st = e.TryGetProperty("story", out var sv) ? sv.GetString() : "";
                    double h = N(e, "h", 0.20), z = N(e, "z"), ins = N(e, "bViga", 0.25) / 2;
                    bool al = e.TryGetProperty("aligerada", out var av) && av.GetBoolean();
                    // paños entre vigas (menos los vacíos); si el envío no los trae se usa el rectángulo completo del piso
                    var rects = new List<(double x0, double x1, double y0, double y1, bool[] cont, string n)>();
                    if (e.TryGetProperty("panos", out var pn) && pn.ValueKind == JsonValueKind.Array && pn.GetArrayLength() > 0)
                        foreach (var q in pn.EnumerateArray())
                        {
                            bool B(string k) => q.TryGetProperty(k, out var v) && v.ValueKind == JsonValueKind.True;
                            rects.Add((N(q, "x0") + ins, N(q, "x1") - ins, N(q, "y0") + ins, N(q, "y1") - ins, new[] { B("cx0"), B("cx1"), B("cy0"), B("cy1") }, q.TryGetProperty("n", out var nv) ? nv.GetString() : ""));
                        }
                    else rects.Add((N(e, "x0"), N(e, "x1"), N(e, "y0"), N(e, "y1"), new[] { false, false, false, false }, ""));
                    foreach (var (x0, x1, y0, y1, cont, pnom) in rects)
                    {
                        if (x1 - x0 < 0.5 || y1 - y0 < 0.5) continue;
                        try
                        {
                            double hf = al ? 0.05 : h; string nom = al ? "Losa aligerada tope 5 cm" : $"Losa maciza h={h * 100:0}";
                            var tipo = new FilteredElementCollector(doc).OfClass(typeof(FloorType)).Cast<FloorType>().FirstOrDefault(x => x.Name == nom) ?? (FloorType)baseTipo.Duplicate(nom);
                            var cs = CompoundStructure.CreateSimpleCompoundStructure(new List<CompoundStructureLayer> { new CompoundStructureLayer(M(hf), MaterialFunctionAssignment.Structure, ElementId.InvalidElementId) });
                            tipo.SetCompoundStructure(cs);
                            var lvl = Nivel(doc, z);
                            var lazo = new CurveLoop();
                            var p = new[] { new XYZ(M(x0), M(y0), M(z)), new XYZ(M(x1), M(y0), M(z)), new XYZ(M(x1), M(y1), M(z)), new XYZ(M(x0), M(y1), M(z)) };
                            for (int i = 0; i < 4; i++) lazo.Append(Line.CreateBound(p[i], p[(i + 1) % 4]));
                            var fl = Floor.Create(doc, new List<CurveLoop> { lazo }, tipo.Id, lvl.Id);
                            fl.get_Parameter(BuiltInParameter.ALL_MODEL_INSTANCE_COMMENTS)?.Set("EPRO:LOSA:" + st);
                            fl.get_Parameter(BuiltInParameter.FLOOR_PARAM_IS_STRUCTURAL)?.Set(1);
                            fl.get_Parameter(BuiltInParameter.FLOOR_HEIGHTABOVELEVEL_PARAM)?.Set(0.0);
                            doc.Regenerate(); pisos++; Cont = cont;
                            barras += al ? Aligerada(doc, fl, e, x0, x1, y0, y1, z, h, lvl, log, st) : Acero(doc, fl, e, x0, x1, y0, y1, z, h, log, st);
                        }
                        catch (Exception ex) { log.Add($"{st} {pnom}: {ex.Message}"); }
                    }
                }
                t.Commit();
            }
            Msg.Aviso($"Listo: {pisos} losas y {barras} conjuntos de acero.\nAligerada = tope de 5 cm + viguetas de 10 cm cada 40 cm + ladrillos de 30x30. Cada paño entre vigas lleva su propia losa; las viguetas van en la dirección más corta y el acero negativo en apoyos es ln/3 (paño continuo) o ln/4 (borde)." + (log.Count > 0 ? "\n\n" + string.Join("\n", log.Select(l => l.Length > 160 ? l.Substring(0, 160) : l).Distinct().Take(8)) : ""));
            return Result.Succeeded;
        }

        static Level Nivel(Document doc, double zM)
        {
            double z = M(zM);
            var l = new FilteredElementCollector(doc).OfClass(typeof(Level)).Cast<Level>().FirstOrDefault(v => Math.Abs(v.Elevation - z) < M(0.01)); if (l != null) return l;
            l = Level.Create(doc, z); try { l.Name = $"EP {zM:0.00} m"; } catch { } return l;
        }

        // barras a lo largo de «alongX» repartidas a lo ancho (normal perpendicular); un conjunto por barra de la fila
        static int Malla(Document doc, Floor fl, RebarBarType bt, bool alongX, double a0, double a1, double c0, double c1, double zz, double sep, int filas, double sepFila, string marca, List<string> log)
        {
            int n = 0;
            for (int k = 0; k < filas; k++)
            {
                double off = c0 + 0.05 + k * sepFila, ext = Math.Max(c1 - c0 - 0.10 - (filas - 1) * sepFila, 0.1);
                var pa = alongX ? new XYZ(M(a0), M(off), M(zz)) : new XYZ(M(off), M(a0), M(zz));
                var pb = alongX ? new XYZ(M(a1), M(off), M(zz)) : new XYZ(M(off), M(a1), M(zz));
                try
                {
                    var rb = Rebar.CreateFromCurves(doc, RebarStyle.Standard, bt, fl, alongX ? XYZ.BasisY : XYZ.BasisX, new List<Curve> { Line.CreateBound(pa, pb) }, new BarTerminationsData(doc), true, true);
                    rb.GetShapeDrivenAccessor().SetLayoutAsMaximumSpacing(M(sep), M(ext), true, true, true);
                    rb.get_Parameter(BuiltInParameter.ALL_MODEL_INSTANCE_COMMENTS)?.Set(marca); n++;
                }
                catch (Exception ex) { log.Add($"{marca}: {ex.Message}"); break; }
            }
            return n;
        }

        static bool[] Cont = { false, false, false, false };
        static int Aligerada(Document doc, Floor fl, JsonElement e, double x0, double x1, double y0, double y1, double z, double h, Level lvl, List<string> log, string st)
        {
            int n = 0; bool dirY = e.TryGetProperty("dir", out var dv) && dv.GetString() == "y";
            string marca = "EPRO:LOSA:" + st, tag = null;
            var log2 = new List<string>();
            var baseSym = Estr.Familia(doc, BuiltInCategory.OST_StructuralFraming, new[] { "beam", "viga" }, log2);
            if (baseSym == null) { log.AddRange(log2); return 0; }
            double hr = h - 0.05, bw = 0.10, paso = 0.40, marg = 0.15, ladr = 0.30;
            var sym = Estr.TipoSeccion(doc, baseSym, $"Vigueta ({bw * 100:0}x{hr * 100:0})", bw, hr);
            if (!sym.IsActive) { sym.Activate(); doc.Regenerate(); }
            double c0 = dirY ? x0 : y0, c1 = dirY ? x1 : y1, a0 = (dirY ? y0 : x0) + marg, a1 = (dirY ? y1 : x1) - marg;
            int nv = Math.Max(2, (int)Math.Floor((c1 - c0 - 2 * marg - bw) / paso) + 1);
            var cents = Enumerable.Range(0, nv).Select(i => c0 + marg + bw / 2 + i * paso).Where(c => c <= c1 - marg).ToList();
            XYZ Pt(double a, double c, double zz) => dirY ? new XYZ(M(c), M(a), M(zz)) : new XYZ(M(a), M(c), M(zz));
            // armadura de la vigueta
            RebarBarType bt = null; int filas = 1; double mm = 12.7;
            if (e.TryGetProperty("inf", out var inf) && inf.ValueKind == JsonValueKind.Object) { mm = N(inf, "dbmm", 12.7); filas = Math.Max(1, (int)N(inf, "n", 1)); bt = Importador.Barra(doc, IdB(mm), mm); }
            foreach (var c in cents)
            {
                try
                {
                    var fi = doc.Create.NewFamilyInstance(Line.CreateBound(Pt(a0, c, z), Pt(a1, c, z)), sym, lvl, Autodesk.Revit.DB.Structure.StructuralType.Beam);
                    fi.get_Parameter(BuiltInParameter.ALL_MODEL_INSTANCE_COMMENTS)?.Set(marca + ":vigueta");
                    var zj = fi.get_Parameter(BuiltInParameter.Z_JUSTIFICATION); if (zj != null && !zj.IsReadOnly) zj.Set(0);
                    var zo = fi.get_Parameter(BuiltInParameter.Z_OFFSET_VALUE); if (zo != null && !zo.IsReadOnly) zo.Set(M(-0.05));
                    doc.Regenerate(); n++;
                    if (bt != null)
                        for (int k = 0; k < filas; k++)
                        {
                            double off = filas == 1 ? 0 : (k - (filas - 1) / 2.0) * 0.045, zb = z - h + 0.03 + mm / 2000.0;
                            var norm = dirY ? XYZ.BasisX : XYZ.BasisY;
                            var rb = Rebar.CreateFromCurves(doc, RebarStyle.Standard, bt, fi, norm, new List<Curve> { Line.CreateBound(Pt(a0 + 0.03, c + off, zb), Pt(a1 - 0.03, c + off, zb)) }, new BarTerminationsData(doc), true, true);
                            rb?.get_Parameter(BuiltInParameter.ALL_MODEL_INSTANCE_COMMENTS)?.Set(marca + ":acero"); n++;
                        }
                    // acero negativo sobre los apoyos: ln/3 donde el paño continúa, ln/4 en el borde (como en las plantillas de obra)
                    if (bt != null)
                    {
                        double lnp = a1 - a0, zt = z - 0.025;
                        for (int ext = 0; ext < 2; ext++)
                        {
                            bool cn = dirY ? Cont[2 + ext] : Cont[ext];
                            double L = Math.Round(cn ? lnp / 3 : lnp / 4, 2);
                            double s0 = ext == 0 ? a0 : a1 - L, s1 = ext == 0 ? a0 + L : a1;
                            try
                            {
                                var rn = Rebar.CreateFromCurves(doc, RebarStyle.Standard, bt, fl, dirY ? XYZ.BasisX : XYZ.BasisY, new List<Curve> { Line.CreateBound(Pt(s0, c, zt), Pt(s1, c, zt)) }, new BarTerminationsData(doc), true, true);
                                rn?.get_Parameter(BuiltInParameter.ALL_MODEL_INSTANCE_COMMENTS)?.Set(marca + ":negativo"); n++;
                            }
                            catch (Exception exn) { log.Add("negativo: " + exn.Message); break; }
                        }
                    }
                }
                catch (Exception ex) { log.Add("vigueta: " + ex.Message); break; }
            }
            // ladrillos 30x30 entre viguetas (un DirectShape por fila)
            try
            {
                var cat = new ElementId(BuiltInCategory.OST_GenericModel);
                for (int i = 0; i + 1 < cents.Count; i++)
                {
                    double cl = cents[i] + bw / 2, cr = cents[i + 1] - bw / 2; if (cr - cl < 0.05) continue;
                    var solidos = new List<GeometryObject>();
                    for (double a = a0; a < a1 - 1e-6; a += ladr)
                    {
                        double b2 = Math.Min(a + ladr, a1);
                        var lp = new CurveLoop(); var q = new[] { Pt(a, cl, z - h), Pt(b2, cl, z - h), Pt(b2, cr, z - h), Pt(a, cr, z - h) };
                        for (int k = 0; k < 4; k++) lp.Append(Line.CreateBound(q[k], q[(k + 1) % 4]));
                        solidos.Add(GeometryCreationUtilities.CreateExtrusionGeometry(new List<CurveLoop> { lp }, XYZ.BasisZ, M(hr)));
                    }
                    var ds = DirectShape.CreateElement(doc, cat); ds.SetShape(solidos);
                    ds.get_Parameter(BuiltInParameter.ALL_MODEL_INSTANCE_COMMENTS)?.Set(marca + ":ladrillo"); ds.Name = "Ladrillo de techo";
                }
            }
            catch (Exception ex) { log.Add("ladrillos: " + ex.Message); }
            // temperatura en el tope (perpendicular a las viguetas)
            if (e.TryGetProperty("temp", out var tp) && tp.ValueKind == JsonValueKind.Object)
            {
                double tm = N(tp, "dbmm", 6.4), sep = Math.Max(N(tp, "sep", 0.25), 0.1), rec = 0.02;
                var bt2 = Importador.Barra(doc, "1/4", tm); double zz = z - 0.025;
                n += dirY ? Malla(doc, fl, bt2, true, x0 + rec, x1 - rec, y0, y1, zz, sep, 1, 0, marca + ":temp", log)
                          : Malla(doc, fl, bt2, false, y0 + rec, y1 - rec, x0, x1, zz, sep, 1, 0, marca + ":temp", log);
            }
            return n;
        }

        static int Acero(Document doc, Floor fl, JsonElement e, double x0, double x1, double y0, double y1, double z, double h, List<string> log, string st)
        {
            int n = 0; bool dirY = e.TryGetProperty("dir", out var dv) && dv.GetString() == "y";
            if (e.TryGetProperty("inf", out var inf) && inf.ValueKind == JsonValueKind.Object)
            {
                double mm = N(inf, "dbmm", 12.7), sep = Math.Max(N(inf, "sep", 0.4), 0.1); int filas = Math.Max(1, (int)N(inf, "n", 1));
                var bt = Importador.Barra(doc, IdB(mm), mm);
                double zz = z - h + 0.03 + mm / 2000.0, rec = 0.03;
                // viguetas a lo largo de la dirección corta: barras paralelas a ella, repartidas en la otra
                n += dirY ? Malla(doc, fl, bt, false, y0 + rec, y1 - rec, x0, x1, zz, sep, filas, 0.06, "EPRO:LOSA:" + st + ":inf", log)
                          : Malla(doc, fl, bt, true, x0 + rec, x1 - rec, y0, y1, zz, sep, filas, 0.06, "EPRO:LOSA:" + st + ":inf", log);
            }
            if (e.TryGetProperty("temp", out var tp) && tp.ValueKind == JsonValueKind.Object)
            {
                double mm = N(tp, "dbmm", 6.4), sep = Math.Max(N(tp, "sep", 0.25), 0.1);
                var bt = Importador.Barra(doc, "1/4", mm); double zz = z - 0.03 - mm / 2000.0, rec = 0.03;
                n += dirY ? Malla(doc, fl, bt, true, x0 + rec, x1 - rec, y0, y1, zz, sep, 1, 0, "EPRO:LOSA:" + st + ":temp", log)
                          : Malla(doc, fl, bt, false, y0 + rec, y1 - rec, x0, x1, zz, sep, 1, 0, "EPRO:LOSA:" + st + ":temp", log);
            }
            return n;
        }
    }

    [Transaction(TransactionMode.Manual)]
    public class CmdVistaAceros : IExternalCommand
    {
        public Result Execute(ExternalCommandData data, ref string message, ElementSet elements) => VistaAceros.Preparar(data.Application.ActiveUIDocument, true);
    }

    // Vista 3D «3D-Aceros»: hormigón translúcido, acero macizo y visible aunque quede dentro del elemento
    static class VistaAceros
    {
        public static Result Preparar(UIDocument uidoc, bool avisar)
        {
            var doc = uidoc.Document; View3D v = null;
            try
            {
                using (var t = new Transaction(doc, "EstructuraPro · vista 3D-Aceros"))
                {
                    t.Start();
                    var fo = t.GetFailureHandlingOptions(); fo.SetFailuresPreprocessor(new SinAvisos()); t.SetFailureHandlingOptions(fo);
                    v = new FilteredElementCollector(doc).OfClass(typeof(View3D)).Cast<View3D>().FirstOrDefault(x => !x.IsTemplate && x.Name == "3D-Aceros");
                    if (v == null)
                    {
                        var vft = new FilteredElementCollector(doc).OfClass(typeof(ViewFamilyType)).Cast<ViewFamilyType>().First(x => x.ViewFamily == ViewFamily.ThreeDimensional);
                        v = View3D.CreateIsometric(doc, vft.Id); v.Name = "3D-Aceros";
                    }
                    try { v.DetailLevel = ViewDetailLevel.Fine; } catch { }
                    try { v.DisplayStyle = DisplayStyle.Shading; } catch { }
                    var solido = new FilteredElementCollector(doc).OfClass(typeof(FillPatternElement)).Cast<FillPatternElement>().FirstOrDefault(f => f.GetFillPattern().IsSolidFill);
                    var gris = new OverrideGraphicSettings(); gris.SetSurfaceTransparency(80); gris.SetProjectionLineColor(new Color(150, 150, 150));
                    foreach (var c in new[] { BuiltInCategory.OST_StructuralColumns, BuiltInCategory.OST_StructuralFraming, BuiltInCategory.OST_StructuralFoundation, BuiltInCategory.OST_Floors })
                        try { v.SetCategoryOverrides(new ElementId(c), gris); } catch { }
                    var verde = new OverrideGraphicSettings(); verde.SetProjectionLineColor(new Color(40, 140, 140));
                    if (solido != null) { verde.SetSurfaceForegroundPatternId(solido.Id); verde.SetSurfaceForegroundPatternColor(new Color(60, 150, 150)); }
                    try { v.SetCategoryOverrides(new ElementId(BuiltInCategory.OST_Rebar), verde); v.SetCategoryHidden(new ElementId(BuiltInCategory.OST_Rebar), false); } catch { }
                    foreach (var rb in new FilteredElementCollector(doc).OfClass(typeof(Autodesk.Revit.DB.Structure.Rebar)).Cast<Autodesk.Revit.DB.Structure.Rebar>())
                    {
                        try { rb.SetUnobscuredInView(v, true); } catch { }
                    }
                    t.Commit();
                }
                uidoc.ActiveView = v;
                if (avisar) Msg.Aviso("Vista «3D-Aceros» lista: hormigón translúcido y acero macizo.");
                return Result.Succeeded;
            }
            catch (Exception ex) { if (avisar) Msg.Aviso("No se pudo preparar la vista 3D-Aceros:\n" + ex.Message); return Result.Failed; }
        }
    }
}
