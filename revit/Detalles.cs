// Orden constructivo y vistas de detalle por nudo.
using System.Text.Json;
using Autodesk.Revit.Attributes;
using Autodesk.Revit.DB;
using Autodesk.Revit.DB.Structure;
using Autodesk.Revit.UI;

namespace EstructuraProRevit
{
    // Mensajes: en «Construir todo» se juntan y se muestran una sola vez al final
    static class Msg
    {
        public static bool Silencio; public static readonly List<string> Resumen = new();
        public static void Aviso(string texto) { if (Silencio) Resumen.Add(texto); else TaskDialog.Show("EstructuraPro", texto); }
    }

    [Transaction(TransactionMode.Manual)]
    public class CmdTodo : IExternalCommand
    {
        public Result Execute(ExternalCommandData data, ref string message, ElementSet elements)
        {
            var uidoc = data.Application.ActiveUIDocument; Msg.Silencio = true; Msg.Resumen.Clear();
            var paso = new List<string>();
            try
            {
                string zap = App.ArchivoEnvio("zapatas.json");
                if (File.Exists(zap)) { Importador.Zapatas(uidoc, zap); paso.Add("1. Zapatas y solados"); }
                if (File.Exists(App.ArchivoEnvio("vigas_cimentacion.json"))) { Estr.Ejecutar(uidoc, "vigas_cimentacion.json", false); paso.Add("2. Vigas de cimentación"); }
                if (File.Exists(App.ArchivoEnvio("columnas.json"))) { Estr.Ejecutar(uidoc, "columnas.json", true); paso.Add("3. Columnas"); }
                if (File.Exists(App.ArchivoEnvio("vigas.json"))) { Estr.Ejecutar(uidoc, "vigas.json", false); paso.Add("4. Vigas"); }
                if (File.Exists(App.ArchivoEnvio("losas.json"))) { Losas.Ejecutar(uidoc); paso.Add("5. Losas"); }
                VistaAceros.Preparar(uidoc, false); paso.Add("6. Vista 3D-Aceros");
                int n = Detalles.Crear(uidoc, Msg.Resumen); paso.Add($"7. Detalles de nudo ({n} vistas)");
            }
            finally { Msg.Silencio = false; }
            TaskDialog.Show("EstructuraPro", "Construido en orden de obra:\n" + string.Join("\n", paso) +
                "\n\nSe omiten los pasos cuyo envío no existe todavía (botones «Enviar … a Revit» del programa).\n\n" +
                string.Join("\n— ", Msg.Resumen.Select(r => r.Length > 300 ? r.Substring(0, 300) : r).Take(12)));
            return Result.Succeeded;
        }
    }

    [Transaction(TransactionMode.Manual)]
    public class CmdDetalles : IExternalCommand
    {
        public Result Execute(ExternalCommandData data, ref string message, ElementSet elements)
        {
            var log = new List<string>(); int n = Detalles.Crear(data.Application.ActiveUIDocument, log);
            TaskDialog.Show("EstructuraPro", $"{n} vistas de detalle de nudo creadas (carpeta Vistas 3D: «Detalle-Nudo …»)." + (log.Count > 0 ? "\n\n" + string.Join("\n", log.Take(10)) : ""));
            return Result.Succeeded;
        }
    }

    // Una vista 3D por columna de la base: zapata + columna + vigas que llegan, hormigón translúcido y acero visible, con etiquetas
    static class Detalles
    {
        static double M(double m) => UnitUtils.ConvertToInternalUnits(m, UnitTypeId.Meters);
        static double N(JsonElement e, string k, double def = 0) => e.TryGetProperty(k, out var v) && v.ValueKind == JsonValueKind.Number ? v.GetDouble() : def;

        static string EjeCercano(Document doc, double x, double y, bool horizontales)
        {
            string mejor = null; double dm = double.MaxValue; var p = new XYZ(M(x), M(y), 0);
            foreach (var g in new FilteredElementCollector(doc).OfClass(typeof(Grid)).Cast<Grid>())
            {
                if (g.Curve is not Line l) continue;
                bool horiz = Math.Abs(l.Direction.X) > Math.Abs(l.Direction.Y); if (horiz != horizontales) continue;
                var q = new XYZ(l.Origin.X, l.Origin.Y, 0); var d = Math.Abs((p - q).DotProduct(new XYZ(-l.Direction.Y, l.Direction.X, 0)));
                if (d < dm) { dm = d; mejor = g.Name; }
            }
            return mejor;
        }

        public static int Crear(UIDocument uidoc, List<string> log)
        {
            var doc = uidoc.Document; string f = App.ArchivoEnvio("columnas.json");
            if (!File.Exists(f)) { log.Add("Detalles: no hay envío de columnas."); return 0; }
            JsonElement raiz = JsonDocument.Parse(File.ReadAllText(f)).RootElement;
            if (!raiz.TryGetProperty("columnas", out var cols)) return 0;
            double zMin = cols.EnumerateArray().Min(c => N(c, "z0"));
            double hz = 0.6;
            string fz = App.ArchivoEnvio("zapatas.json");
            if (File.Exists(fz)) try { var zr = JsonDocument.Parse(File.ReadAllText(fz)).RootElement; hz = zr.GetProperty("zapatas").EnumerateArray().Max(z => N(z, "hz", 0.6)); } catch { }
            int n = 0;
            var vft = new FilteredElementCollector(doc).OfClass(typeof(ViewFamilyType)).Cast<ViewFamilyType>().FirstOrDefault(x => x.ViewFamily == ViewFamily.ThreeDimensional);
            if (vft == null) return 0;
            var solido = new FilteredElementCollector(doc).OfClass(typeof(FillPatternElement)).Cast<FillPatternElement>().FirstOrDefault(p => p.GetFillPattern().IsSolidFill);
            using (var t = new Transaction(doc, "EstructuraPro · detalles de nudo"))
            {
                t.Start();
                var fo = t.GetFailureHandlingOptions(); fo.SetFailuresPreprocessor(new SinAvisos()); t.SetFailureHandlingOptions(fo);
                foreach (var v in new FilteredElementCollector(doc).OfClass(typeof(View3D)).Cast<View3D>().Where(x => !x.IsTemplate && x.Name.StartsWith("Detalle-Nudo")).ToList())
                    try { if (v.Id != doc.ActiveView.Id) doc.Delete(v.Id); } catch { }
                foreach (var c in cols.EnumerateArray())
                {
                    if (Math.Abs(N(c, "z0") - zMin) > 0.01) continue;
                    string lab = c.TryGetProperty("lab", out var lv) ? lv.GetString() : "C", tipo = c.TryGetProperty("tipo", out var tv) ? tv.GetString() : lab;
                    double x = N(c, "x"), y = N(c, "y"), b = N(c, "b"), h = N(c, "h"), z0 = N(c, "z0"), z1 = N(c, "z1");
                    try
                    {
                        var v = View3D.CreateIsometric(doc, vft.Id);
                        string ejeY = EjeCercano(doc, x, y, true), ejeX = EjeCercano(doc, x, y, false);
                        string eje = (ejeY != null && ejeX != null) ? $"Eje {ejeY}; Eje {ejeX}" : $"X={x:0.00} Y={y:0.00}";
                        string nombre = $"Detalle-Nudo {lab} ({eje})", baseN = nombre; int k = 2;
                        while (new FilteredElementCollector(doc).OfClass(typeof(View)).Cast<View>().Any(q => q.Name == nombre)) nombre = baseN + " " + k++;
                        v.Name = nombre;
                        try { v.DetailLevel = ViewDetailLevel.Fine; v.DisplayStyle = DisplayStyle.Shading; } catch { }
                        var gris = new OverrideGraphicSettings(); gris.SetSurfaceTransparency(85); gris.SetProjectionLineColor(new Color(170, 170, 170));
                        foreach (var cat in new[] { BuiltInCategory.OST_StructuralColumns, BuiltInCategory.OST_StructuralFraming, BuiltInCategory.OST_StructuralFoundation, BuiltInCategory.OST_Floors })
                            try { v.SetCategoryOverrides(new ElementId(cat), gris); } catch { }
                        var verde = new OverrideGraphicSettings(); verde.SetProjectionLineColor(new Color(40, 140, 140));
                        if (solido != null) { verde.SetSurfaceForegroundPatternId(solido.Id); verde.SetSurfaceForegroundPatternColor(new Color(60, 150, 150)); }
                        try { v.SetCategoryOverrides(new ElementId(BuiltInCategory.OST_Rebar), verde); v.SetCategoryHidden(new ElementId(BuiltInCategory.OST_Rebar), false); } catch { }
                        // caja de sección: zapata + primer tramo de columna + vigas que llegan
                        double r = Math.Max(1.4, Math.Max(b, h) + 1.0), zt = Math.Min(z1, z0 + 1.6);
                        var box = new BoundingBoxXYZ { Min = new XYZ(M(x - r), M(y - r), M(z0 - hz - 0.15)), Max = new XYZ(M(x + r), M(y + r), M(zt)) };
                        v.SetSectionBox(box);
                        var fwd = new XYZ(-1, 1, -0.9).Normalize(); var up = (XYZ.BasisZ - fwd * fwd.Z).Normalize();
                        var centro = new XYZ(M(x), M(y), M((z0 - hz + zt) / 2));
                        v.SetOrientation(new ViewOrientation3D(centro - fwd * M(30), up, fwd));
                        try { v.Scale = 50; } catch { }
                        // el acero queda visible aunque esté dentro del hormigón
                        foreach (var rb in new FilteredElementCollector(doc, v.Id).OfClass(typeof(Rebar)).Cast<Rebar>()) try { rb.SetUnobscuredInView(v, true); } catch { }
                        // etiquetas: columna, zapata y vigas del nudo (si el proyecto tiene familias de etiqueta)
                        try
                        {
                            v.SaveOrientationAndLock();
                            var bb = new Outline(new XYZ(M(x - r), M(y - r), M(z0 - hz - 0.1)), new XYZ(M(x + r), M(y + r), M(zt)));
                            foreach (var cat in new[] { (BuiltInCategory.OST_StructuralColumns, BuiltInCategory.OST_StructuralColumnTags), (BuiltInCategory.OST_StructuralFoundation, BuiltInCategory.OST_StructuralFoundationTags), (BuiltInCategory.OST_StructuralFraming, BuiltInCategory.OST_StructuralFramingTags) })
                            {
                                var tagTipo = doc.GetDefaultFamilyTypeId(new ElementId(cat.Item2)); if (tagTipo == ElementId.InvalidElementId) continue;
                                foreach (var el in new FilteredElementCollector(doc, v.Id).OfCategory(cat.Item1).WhereElementIsNotElementType().ToList())
                                {
                                    var eb = el.get_BoundingBox(v); if (eb == null) continue; var cc = (eb.Min + eb.Max) / 2;
                                    if (!bb.Contains(cc, 1e-6)) continue;
                                    string com = el.get_Parameter(BuiltInParameter.ALL_MODEL_INSTANCE_COMMENTS)?.AsString() ?? ""; if (!com.StartsWith("EPRO:")) continue;
                                    try { IndependentTag.Create(doc, tagTipo, v.Id, new Reference(el), true, TagOrientation.Horizontal, new XYZ(cc.X, cc.Y, eb.Max.Z + M(0.3))); } catch { }
                                }
                            }
                        }
                        catch (Exception ex) { log.Add($"Etiquetas {lab}: {ex.Message}"); }
                        n++;
                    }
                    catch (Exception ex) { log.Add($"Detalle {lab}: {ex.Message}"); }
                }
                t.Commit();
            }
            return n;
        }
    }
}
