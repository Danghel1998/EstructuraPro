"""
EstructuraPro · Puente con ETABS
Lee las tablas del modelo abierto en ETABS (CSI OAPI) y las entrega a la app web.
Uso: con ETABS abierto y el análisis corrido, ejecuta iniciar.bat (o: python etabs_puente.py).
Se abre la app en http://localhost:8765 y el botón "Leer de ETABS en vivo" trae los datos.
Requisitos: Windows, ETABS v18 o superior, Python 3.9+ y el paquete comtypes.
"""
import json
import os
import sys
import threading
import webbrowser
from http.server import BaseHTTPRequestHandler, HTTPServer, ThreadingHTTPServer

PUERTO = 8765
BASE = getattr(sys, "_MEIPASS", os.path.dirname(os.path.abspath(__file__)))
CARPETA = os.path.join(BASE, "docs") if os.path.isdir(os.path.join(BASE, "docs")) else BASE
TON_M_C = 12  # eUnits.Ton_m_C
TIPOS = {".html": "text/html", ".js": "text/javascript", ".css": "text/css", ".json": "application/json", ".png": "image/png", ".jpg": "image/jpeg", ".svg": "image/svg+xml"}

# Palabras clave de las tablas que usa la app (se buscan entre las tablas disponibles del modelo)
TABLAS = [
    ("element forces", "beam"), ("element forces", "column"), ("joint reactions",), ("pier forces",),
    ("pier section",), ("frame assignments", "section"), ("frame assignments", "summary"), ("concrete rectangular",), ("section property definitions", "summary"),
    ("point object connectivity",), ("beam object connectivity",), ("column object connectivity",),
    ("story definitions",), ("wall object connectivity",), ("floor object connectivity",),
    ("area assignments", "pier"), ("area assignments", "section"), ("wall property definitions",),
]


def conectar():
    import glob
    import comtypes.client
    etabs = None
    try:  # ETABS hasta v21: objeto registrado en la ROT
        etabs = comtypes.client.GetActiveObject("CSI.ETABS.API.ETABSObject")
    except Exception:
        etabs = None
    if etabs is None:  # ETABS 22 o superior: a traves del Helper
        for tlb in sorted(glob.glob(r"C:\Program Files\Computers and Structures\ETABS*\ETABSv1.tlb"), reverse=True):
            try:
                comtypes.client.GetModule(tlb)
                break
            except Exception:
                pass
        helper = comtypes.client.CreateObject("ETABSv1.Helper")
        import comtypes.gen.ETABSv1 as E
        helper = helper.QueryInterface(E.cHelper)
        etabs = helper.GetObject("CSI.ETABS.API.ETABSObject")
    if etabs is None:
        raise RuntimeError("No hay una instancia de ETABS abierta.")
    return etabs.SapModel


def _listas(res):
    """comtypes devuelve los parámetros ByRef como una tupla; separa listas y enteros."""
    res = list(res) if isinstance(res, (list, tuple)) else [res]
    listas = [list(x) for x in res if isinstance(x, (list, tuple))]
    return listas, res


def nombres(func):
    listas, _ = _listas(func())
    return max(listas, key=len) if listas else []


def tablas_disponibles(m):
    listas, _ = _listas(m.DatabaseTables.GetAvailableTables())
    claves = [l for l in listas if l and isinstance(l[0], str)]
    return claves[0] if claves else []


def leer_tabla(m, clave):
    res = m.DatabaseTables.GetTableForDisplayArray(clave, [], "All", 0, [], 0, [])
    listas, crudo = _listas(res)
    if crudo and isinstance(crudo[-1], int) and crudo[-1] != 0:
        return None
    datos = max(listas, key=len) if listas else []
    campos = None
    for l in reversed(listas):
        if l is not datos and l and len(datos) % len(l) == 0:
            campos = l
            break
    if not campos:
        return None
    n = len(campos)
    filas = [datos[i:i + n] for i in range(0, len(datos), n)]
    return {"campos": campos, "filas": filas}


def leer_modelo():
    import comtypes
    comtypes.CoInitialize()  # cada lectura registra su hilo en COM (ETABS lo exige)
    try:
        return _leer_modelo()
    finally:
        try:
            comtypes.CoUninitialize()
        except Exception:
            pass


def _leer_modelo():
    m = conectar()
    if not m.GetModelIsLocked():
        return {"error": "El modelo no tiene resultados. Corre el análisis en ETABS y vuelve a intentar."}
    m.SetPresentUnits(TON_M_C)
    casos = nombres(m.LoadCases.GetNameList)
    m.DatabaseTables.SetLoadCasesSelectedForDisplay(casos)
    m.DatabaseTables.SetLoadCombinationsSelectedForDisplay([])
    disponibles = tablas_disponibles(m)
    salida = {}
    for claves in TABLAS:
        for t in disponibles:
            if all(k in t.lower() for k in claves) and t not in salida:
                tabla = leer_tabla(m, t)
                if tabla:
                    salida[t] = tabla
                break
    return {"modelo": os.path.basename(m.GetModelFilename() or ""), "unidades": "tonf-m", "tablas": salida}


def carpeta_revit():
    return os.path.join(os.path.expanduser("~"), "Documents", "EstructuraPro", "revit")


def guardar_revit(datos):
    """Guarda el diseño para el complemento de Revit (botón «Zapatas (último envío)» en la pestaña EstructuraPro)."""
    d = carpeta_revit()
    os.makedirs(d, exist_ok=True)
    nombre = os.path.basename(str(datos.get("archivo") or "zapatas.json"))
    ruta = os.path.join(d, nombre)
    with open(ruta, "w", encoding="utf-8") as f:
        json.dump(datos, f, ensure_ascii=False, indent=1)
    return {"ok": True, "ruta": ruta, "n": len(datos.get("zapatas") or [])}


class Manejador(BaseHTTPRequestHandler):
    def _cabeceras(self, tipo="application/json"):
        self.send_header("Content-Type", tipo + "; charset=utf-8")
        self.send_header("Access-Control-Allow-Origin", "*")
        self.send_header("Access-Control-Allow-Private-Network", "true")
        self.send_header("Cache-Control", "no-store")

    def do_OPTIONS(self):
        self.send_response(204)
        self._cabeceras()
        self.send_header("Access-Control-Allow-Methods", "GET, POST, OPTIONS")
        self.send_header("Access-Control-Allow-Headers", "*")
        self.end_headers()

    def do_POST(self):
        if not (self.path.startswith("/api/cad") or self.path.startswith("/api/revit")):
            self.send_response(404)
            self.end_headers()
            return
        try:
            n = int(self.headers.get("Content-Length") or 0)
            datos = json.loads(self.rfile.read(n) or b"{}")
            if self.path.startswith("/api/revit"):
                cuerpo = guardar_revit(datos)
            else:
                import autocad_puente
                cuerpo = autocad_puente.dibujar(datos)
        except Exception as e:  # noqa: BLE001
            cuerpo = {"error": f"No se pudo completar: {e}"}
        out = json.dumps(cuerpo, default=str).encode("utf-8")
        self.send_response(200)
        self._cabeceras()
        self.end_headers()
        self.wfile.write(out)

    def do_GET(self):
        if self.path.startswith("/api/tablas"):
            try:
                cuerpo = leer_modelo()
            except Exception as e:  # noqa: BLE001
                cuerpo = {"error": f"No se pudo leer ETABS: {e}"}
            datos = json.dumps(cuerpo, default=str).encode("utf-8")
            self.send_response(200)
            self._cabeceras()
            self.end_headers()
            self.wfile.write(datos)
            return
        rel = self.path.split("?")[0].lstrip("/") or "index.html"
        ruta = os.path.realpath(os.path.join(CARPETA, rel))
        if ruta.startswith(os.path.realpath(CARPETA)) and os.path.isfile(ruta):
            with open(ruta, "rb") as f:
                datos = f.read()
            self.send_response(200)
            self._cabeceras(TIPOS.get(os.path.splitext(ruta)[1].lower(), "application/octet-stream"))
            self.end_headers()
            self.wfile.write(datos)
            return
        self.send_response(404)
        self.end_headers()

    def log_message(self, *args):
        pass


def main():
    servidor = HTTPServer(("127.0.0.1", PUERTO), Manejador)  # un solo hilo: ETABS no admite lecturas simultaneas
    url = f"http://localhost:{PUERTO}"
    print(f"EstructuraPro · puente con ETABS activo en {url}")
    print("Deja esta ventana abierta mientras trabajas. Ctrl+C para cerrar.")
    threading.Timer(1.0, lambda: webbrowser.open(url)).start()
    try:
        servidor.serve_forever()
    except KeyboardInterrupt:
        sys.exit(0)


if __name__ == "__main__":
    main()
